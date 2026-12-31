using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace CamraClient;

/// <summary>Minimal MCP (Model Context Protocol) client: local servers over stdio, remote ones over HTTP (McpHttp.cs). Tools are exposed to the agent as mcp__server__tool.</summary>
public sealed class Mcp
{
    public static readonly Mcp Instance = new();
    public Action<JsonArray>? OnStatus;

    sealed class Conn
    {
        public McpServerConfig Cfg = new();
        public Process? P;
        public McpHttp? Http;              // remote server: no process
        public string Status = "stopped"; // stopped | starting | ready | auth (sign-in needed) | error
        public string Error = "";
        public long FailedAt;              // did not start: not tried again at every message
        public bool Silent;                // it started but never answered
        public JsonArray Tools = new();
        public readonly StringBuilder Stderr = new();
        public int NextId;
        public readonly ConcurrentDictionary<int, TaskCompletionSource<JsonNode?>> Pending = new();
        public readonly SemaphoreSlim WriteLock = new(1, 1);
        public Task Refresh = Task.CompletedTask; // tools/list after the server said its list changed
    }

    readonly ConcurrentDictionary<string, Conn> _conns = new();
    readonly SemaphoreSlim _startLock = new(1, 1);
    internal static TimeSpan StartLimit = TimeSpan.FromSeconds(180), AgainLimit = TimeSpan.FromSeconds(30);

    internal static string San(string s)
    {
        var t = new string(s.Select(c => char.IsLetterOrDigit(c) || c == '_' || c == '-' ? c : '_').ToArray());
        return t.Length > 0 ? t : "x";
    }

    public JsonArray Status()
    {
        var arr = new JsonArray();
        foreach (var cfg in Store.Instance.Settings.McpServers)
        {
            _conns.TryGetValue(cfg.Name, out var c);
            arr.Add(new JsonObject
            {
                ["name"] = cfg.Name,
                ["enabled"] = cfg.Enabled,
                ["status"] = c?.Status ?? "stopped",
                ["error"] = c?.Error ?? "",
                ["remote"] = cfg.Url != "",
                ["signedIn"] = cfg.Url != "" && McpAuth.SignedIn(cfg),
                ["tools"] = c == null ? new JsonArray() : new JsonArray(c.Tools.Select(t => (JsonNode)(t?["name"]?.ToString() ?? "")).ToArray()),
                ["stderr"] = c == null ? "" : Tail(c.Stderr.ToString(), 2000),
            });
        }
        return arr;
    }

    static string Tail(string s, int n) => s.Length <= n ? s : s[^n..];

    void Notify() { try { OnStatus?.Invoke(Status()); } catch { } }

    /// <summary>Starts every enabled server that is not running; stops removed/disabled ones.</summary>
    public async Task EnsureStarted()
    {
        await _startLock.WaitAsync();
        try
        {
            McpConfig.Sync();
            StopChanged();
            var cfgs = Store.Instance.Settings.McpServers;
            var tasks = cfgs.Where(c => c.Enabled && (c.Url != "" || !string.IsNullOrWhiteSpace(c.Command)))
                .Where(c => !_conns.TryGetValue(c.Name, out var x) || x.Status is "stopped" || (x.Status == "error" && (x.FailedAt == 0 || Environment.TickCount64 - x.FailedAt > 60_000) && x.P?.HasExited != false))
                .Select(StartOne);
            await Task.WhenAll(tasks);
        }
        finally { _startLock.Release(); }
    }

    static bool SameCmd(McpServerConfig a, McpServerConfig b) =>
        a.Command == b.Command && a.Url == b.Url && a.Headers.OrderBy(k => k.Key).SequenceEqual(b.Headers.OrderBy(k => k.Key)) && a.Args.SequenceEqual(b.Args) && a.Env.OrderBy(k => k.Key).SequenceEqual(b.Env.OrderBy(k => k.Key));

    /// <summary>Stops the servers that were removed, switched off or whose command changed (e.g. mcp.json edited).</summary>
    public void StopChanged()
    {
        var cfgs = Store.Instance.Settings.McpServers;
        foreach (var (name, c) in _conns.ToList())
            if (!cfgs.Any(x => x.Name == name && x.Enabled && SameCmd(x, c.Cfg))) StopOne(name);
        Notify();
    }

    public async Task Restart(string? name)
    {
        foreach (var n in _conns.Keys.ToList()) if (name == null || n == name) StopOne(n);
        await EnsureStarted();
    }

    void StopOne(string name)
    {
        if (_conns.TryRemove(name, out var c))
        {
            c.Status = "stopped";
            c.Http?.Close();
            try { c.P?.Kill(true); } catch { }
            foreach (var t in c.Pending.Values) t.TrySetException(new Exception("Serveur MCP arrêté."));
        }
        Notify();
    }

    public void StopAll() { foreach (var n in _conns.Keys.ToList()) StopOne(n); }

    async Task StartOne(McpServerConfig cfg)
    {
        var silent = _conns.TryGetValue(cfg.Name, out var before) && before.Silent;
        var c = new Conn { Cfg = cfg, Status = "starting" };
        _conns[cfg.Name] = c;
        Notify();
        if (cfg.Url != "") { await StartRemote(c); return; }
        try
        {
            // macOS and Linux start any command directly. On Windows, an absolute .exe (e.g. C:\Users\x\.bun\bin\bunx.exe) runs directly: cmd /c mangles quoted paths
            var direct = !OperatingSystem.IsWindows() || Path.IsPathRooted(cfg.Command) && cfg.Command.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(cfg.Command);
            var psi = new ProcessStartInfo(direct ? cfg.Command : "cmd.exe")
            {
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                StandardOutputEncoding = new UTF8Encoding(false),
                StandardErrorEncoding = new UTF8Encoding(false),
                StandardInputEncoding = new UTF8Encoding(false),
            };
            if (!direct)
            {
                psi.ArgumentList.Add("/d");
                psi.ArgumentList.Add("/c");
                psi.ArgumentList.Add(cfg.Command);
            }
            foreach (var a in cfg.Args) psi.ArgumentList.Add(a);
            foreach (var kv in cfg.Env) psi.Environment[kv.Key] = kv.Value;
            var p = new Process { StartInfo = psi, EnableRaisingEvents = true };
            p.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (c.Stderr) { c.Stderr.Append(e.Data).Append('\n'); if (c.Stderr.Length > 20000) c.Stderr.Remove(0, 10000); } };
            p.Exited += (_, _) =>
            {
                if (c.Status is not ("stopped" or "error")) { c.Status = "error"; c.Error = $"Le serveur s'est arrêté (code {SafeExit(p)})."; }
                foreach (var t in c.Pending.Values) t.TrySetException(new Exception(c.Error));
                Notify();
            };
            p.Start();
            c.P = p;
            p.BeginErrorReadLine();
            _ = Task.Run(() => ReadLoop(c));

            // first start of a bunx/npx server downloads the package: give it time, once
            using var cts = new CancellationTokenSource(silent ? AgainLimit : StartLimit);
            await Request(c, "initialize", InitParams(), cts.Token);
            await Send(c, new JsonObject { ["jsonrpc"] = "2.0", ["method"] = "notifications/initialized" });
            c.Tools = await ListTools(c, cts.Token);
            c.Status = "ready";
            c.Error = "";
        }
        catch (Exception ex)
        {
            c.Silent = ex is OperationCanceledException;
            c.Status = "error";
            c.Error = c.Silent ? "Le serveur ne répond pas." : ex.Message;
            c.FailedAt = Environment.TickCount64;
            try { c.P?.Kill(true); } catch { }
        }
        Notify();
    }

    internal static JsonObject InitParams() => new()
    {
        ["protocolVersion"] = "2025-06-18",
        ["capabilities"] = new JsonObject(),
        ["clientInfo"] = new JsonObject { ["name"] = "camra-client", ["version"] = Bridge.Version },
    };
    internal static JsonObject Initialize(int id) => new() { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = "initialize", ["params"] = InitParams() };

    async Task StartRemote(Conn c)
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await Connect(c, cts.Token);
            c.Status = "ready";
            c.Error = "";
        }
        catch (McpAuthException) { c.Status = "auth"; c.Error = ""; }
        catch (OperationCanceledException) { c.Status = "error"; c.Error = "Le serveur ne répond pas."; }
        catch (Exception ex) { c.Status = "error"; c.Error = ex.Message; }
        c.FailedAt = Environment.TickCount64;
        Notify();
    }

    async Task Connect(Conn c, CancellationToken ct)
    {
        var http = new McpHttp(c.Cfg);
        http.OnMessage = m => { if (m["method"]?.ToString() == "notifications/tools/list_changed" && c.Status == "ready") OnToolsChanged(c); };
        c.Http = http;
        var init = await Request(c, "initialize", InitParams(), ct);
        http.Protocol = init?["protocolVersion"]?.ToString() ?? "2025-06-18";
        await http.Notify(new JsonObject { ["jsonrpc"] = "2.0", ["method"] = "notifications/initialized" }, ct);
        c.Tools = await ListTools(c, ct);
    }

    /// <summary>Opens the browser to sign in to a remote server, then starts it.</summary>
    public async Task Login(string name, Action<string> open, CancellationToken ct)
    {
        var cfg = Store.Instance.Settings.McpServers.FirstOrDefault(s => s.Name == name && s.Url != "") ?? throw new Exception("Serveur MCP introuvable.");
        await McpAuth.Login(cfg, open, ct);
        await Restart(name);
    }

    static async Task<JsonArray> ListTools(Conn c, CancellationToken ct)
    {
        var tools = new JsonArray();
        string? cursor = null;
        do
        {
            var prm = new JsonObject();
            if (cursor != null) prm["cursor"] = cursor;
            var r = await Request(c, "tools/list", prm, ct);
            if (r?["tools"] is JsonArray ta) foreach (var t in ta) tools.Add(t?.DeepClone());
            cursor = r?["nextCursor"]?.ToString();
        } while (!string.IsNullOrEmpty(cursor));
        return tools;
    }

    /// <summary>The server's tool list changed (e.g. REA's discover_tools loaded tools): read it again so the next model step sees them.</summary>
    void OnToolsChanged(Conn c)
    {
        var prev = c.Refresh;
        c.Refresh = Task.Run(async () =>
        {
            try { await prev; } catch { }
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                var tools = await ListTools(c, cts.Token);
                c.Tools = tools;
                Notify();
            }
            catch { }
        });
    }

    static string SafeExit(Process p) { try { return p.ExitCode.ToString(); } catch { return "?"; } }

    async Task ReadLoop(Conn c)
    {
        try
        {
            var reader = c.P!.StandardOutput;
            string? line;
            while ((line = await reader.ReadLineAsync()) != null)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                JsonNode? msg;
                try { msg = JsonNode.Parse(line); } catch { continue; }
                if (msg?["id"] is JsonNode idn && msg["method"] == null)
                {
                    if (int.TryParse(idn.ToString(), out var id) && c.Pending.TryRemove(id, out var tcs))
                    {
                        if (msg["error"] is JsonNode err) tcs.TrySetException(new Exception(err["message"]?.ToString() ?? err.ToJsonString()));
                        else tcs.TrySetResult(msg["result"]?.DeepClone());
                    }
                }
                else if (msg?["id"] == null && msg?["method"]?.ToString() == "notifications/tools/list_changed")
                {
                    if (c.Status == "ready") OnToolsChanged(c); // never awaited here: this loop reads the answer
                }
                else if (msg?["id"] is JsonNode rid && msg["method"] != null)
                {
                    // server -> client request (e.g. ping, roots/list): answer minimally
                    var method = msg["method"]!.ToString();
                    JsonNode result = method == "roots/list" ? new JsonObject { ["roots"] = new JsonArray() } : new JsonObject();
                    await Send(c, new JsonObject { ["jsonrpc"] = "2.0", ["id"] = rid.DeepClone(), ["result"] = result });
                }
            }
        }
        catch { }
    }

    static async Task Send(Conn c, JsonObject msg)
    {
        await c.WriteLock.WaitAsync();
        try
        {
            await c.P!.StandardInput.WriteLineAsync(msg.ToJsonString());
            await c.P.StandardInput.FlushAsync();
        }
        finally { c.WriteLock.Release(); }
    }

    static async Task<JsonNode?> Request(Conn c, string method, JsonObject prms, CancellationToken ct)
    {
        var id = Interlocked.Increment(ref c.NextId);
        if (c.Http != null) return await c.Http.Request(id, method, prms, ct);
        var tcs = new TaskCompletionSource<JsonNode?>(TaskCreationOptions.RunContinuationsAsynchronously);
        c.Pending[id] = tcs;
        await Send(c, new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method, ["params"] = prms });
        using (ct.Register(() => tcs.TrySetCanceled()))
            return await tcs.Task;
    }

    /// <summary>OpenAI-format tool definitions for every ready server.</summary>
    public JsonArray Definitions()
    {
        var arr = new JsonArray();
        foreach (var c in _conns.Values.Where(x => x.Status == "ready"))
            foreach (var t in c.Tools)
            {
                var name = $"mcp__{San(c.Cfg.Name)}__{San(t?["name"]?.ToString() ?? "")}";
                if (name.Length > 64) name = name[..64];
                var schema = t?["inputSchema"]?.DeepClone() as JsonObject ?? new JsonObject { ["type"] = "object", ["properties"] = new JsonObject() };
                if (schema["type"] == null) schema["type"] = "object";
                if (schema["properties"] == null) schema["properties"] = new JsonObject();
                arr.Add(new JsonObject
                {
                    ["type"] = "function",
                    ["function"] = new JsonObject
                    {
                        ["name"] = name,
                        ["description"] = $"[MCP {c.Cfg.Name}] " + (t?["description"]?.ToString() ?? ""),
                        ["parameters"] = schema,
                    }
                });
            }
        return arr;
    }

    /// <summary>The server and the real name of a tool, null when its server is not running.</summary>
    public (McpServerConfig Server, string Tool)? Named(string fullName) => Find(fullName) is { } f ? (f.C.Cfg, f.Tool["name"]!.ToString()) : null;

    public List<string> ToolsOf(string server) =>
        _conns.TryGetValue(server, out var c) && c.Status == "ready" ? c.Tools.Select(t => t?["name"]?.ToString() ?? "").Where(n => n != "").ToList() : [];

    /// <summary>A tool of an online service. Reads: the service says that it changes nothing (readOnlyHint).</summary>
    public sealed record Service(string Host, bool Reads);

    (Conn C, JsonNode Tool)? Find(string fullName)
    {
        static string Cut(string s) => s.Length > 64 ? s[..64] : s;
        foreach (var c in _conns.Values.Where(x => x.Status == "ready"))
        {
            var prefix = $"mcp__{San(c.Cfg.Name)}__";
            if (fullName.StartsWith(prefix) && c.Tools.FirstOrDefault(t => Cut(prefix + San(t?["name"]?.ToString() ?? "")) == fullName) is { } tool) return (c, tool);
        }
        return null;
    }

    /// <summary>null: not a tool of an online service.</summary>
    public Service? Online(string fullName) =>
        Find(fullName) is { } f && f.C.Http != null && Uri.TryCreate(f.C.Cfg.Url, UriKind.Absolute, out var u)
            ? new(u.Host, f.Tool["annotations"]?["readOnlyHint"] is JsonValue v && v.TryGetValue(out bool b) && b) : null;

    public async Task<string> Call(string fullName, JsonNode? args, CancellationToken ct)
    {
        if (Find(fullName) is var (c, tool))
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromMinutes(5));
            JsonObject Prm() => new() { ["name"] = tool["name"]!.ToString(), ["arguments"] = args?.DeepClone() ?? new JsonObject() };
            JsonNode? r;
            try
            {
                try { r = await Request(c, "tools/call", Prm(), cts.Token); }
                catch (McpSessionLostException) { await Connect(c, cts.Token); r = await Request(c, "tools/call", Prm(), cts.Token); }
            }
            catch (McpAuthException)
            {
                c.Status = "auth";
                Notify();
                return $"Erreur : le serveur « {c.Cfg.Name} » demande de se reconnecter. L'utilisateur peut le faire dans Extensions → MCP, bouton « Se connecter ».";
            }
            try { await c.Refresh.WaitAsync(TimeSpan.FromSeconds(30), ct); } catch { } // tools loaded by this call are offered at the next step
            var sb = new StringBuilder();
            if (r?["content"] is JsonArray content)
                foreach (var item in content)
                {
                    var type = item?["type"]?.ToString();
                    if (type == "text") sb.Append(item!["text"]).Append('\n');
                    else if (type == "resource") sb.Append(item!["resource"]?["text"] ?? item["resource"]?["uri"]).Append('\n');
                    else sb.Append('[').Append(type).Append("]\n");
                }
            else if (r?["structuredContent"] is JsonNode sc) sb.Append(sc.ToJsonString());
            var text = sb.ToString().TrimEnd();
            if (text.Length > Tools.MaxOutput) text = text[..Tools.MaxOutput] + "\n… [tronqué]";
            return (r?["isError"]?.GetValue<bool>() == true ? "Erreur : " : "") + (text == "" ? "(résultat vide)" : text);
        }
        return $"Erreur : outil MCP « {fullName} » indisponible.";
    }
}
