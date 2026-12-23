using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace CamraClient;

/// <summary>
/// The MCP configuration file (%USERPROFILE%\.config\camra\mcp.json, format { "mcpServers": { name: { command, args, env } or { url, headers } } }),
/// the same format as the other desktop MCP clients, so a server's own docs can be followed as is.
/// The file holds the server definitions; whether a server is on lives in the app (the MCP switch), never in the file.
/// </summary>
public static class McpConfig
{
    static string Home => Environment.GetEnvironmentVariable("CAMRA_HOME") is { Length: > 0 } h ? h : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    public static string Dir => Path.Combine(Home, ".config", "camra");
    public static string FilePath => Path.Combine(Dir, "mcp.json");

    static readonly object Lock = new();
    static DateTime _seen = DateTime.MinValue;
    static FileSystemWatcher? _watcher;
    public static string LastError { get; private set; } = "";
    /// <summary>Raised when the file changed the server list (another program or the agent edited it).</summary>
    public static Action? OnChanged;

    static readonly JsonSerializerOptions Pretty = new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>Creates the file from the app's servers if missing, reads it, then follows its changes.</summary>
    public static void Start()
    {
        try
        {
            Ensure();
            Sync();
            _watcher = new FileSystemWatcher(Dir, "mcp.json") { NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size };
            FileSystemEventHandler h = (_, _) => Debounce();
            _watcher.Changed += h; _watcher.Created += h;
            _watcher.Renamed += (_, _) => Debounce();
            _watcher.EnableRaisingEvents = true;
        }
        catch (Exception ex) { LastError = ex.Message; }
    }

    static CancellationTokenSource? _deb;
    static void Debounce()
    {
        _deb?.Cancel();
        var cts = _deb = new CancellationTokenSource();
        _ = Task.Delay(400, cts.Token).ContinueWith(t => { if (!t.IsCanceled && Sync()) OnChanged?.Invoke(); }, TaskScheduler.Default);
    }

    /// <summary>Makes sure the folder and the file exist (written from the app's current servers).</summary>
    public static void Ensure()
    {
        lock (Lock)
        {
            Directory.CreateDirectory(Dir);
            if (!File.Exists(FilePath)) WriteLocked(null);
        }
    }

    /// <summary>Reads the file if it changed since last time and applies it to the app's servers. Returns true if the list changed.</summary>
    public static bool Sync(bool force = false)
    {
        lock (Lock)
        {
            if (!File.Exists(FilePath)) return false;
            var mtime = File.GetLastWriteTimeUtc(FilePath);
            if (!force && mtime == _seen) return false;
            string text;
            try { text = File.ReadAllText(FilePath); }
            catch (Exception ex) { LastError = ex.Message; return false; } // still being written: the watcher fires again
            _seen = mtime;
            List<McpServerConfig> parsed;
            try { parsed = Parse(text); LastError = ""; }
            catch (Exception ex) { LastError = "mcp.json illisible : " + ex.Message; return false; } // keep the current servers
            var settings = Store.Instance.Settings;
            var old = settings.McpServers;
            foreach (var s in parsed)
                s.Enabled = old.FirstOrDefault(o => o.Name == s.Name)?.Enabled ?? false; // a new server stays off until switched on
            if (Same(old, parsed)) return false;
            settings.McpServers = parsed;
            Store.Instance.SaveSettings();
            return true;
        }
    }

    static bool Same(List<McpServerConfig> a, List<McpServerConfig> b) =>
        a.Count == b.Count && a.Zip(b).All(p => p.First.Name == p.Second.Name && p.First.Command == p.Second.Command && p.First.Enabled == p.Second.Enabled
            && p.First.Url == p.Second.Url && p.First.Scope == p.Second.Scope && p.First.Headers.OrderBy(k => k.Key).SequenceEqual(p.Second.Headers.OrderBy(k => k.Key))
            && p.First.Args.SequenceEqual(p.Second.Args) && p.First.Env.OrderBy(k => k.Key).SequenceEqual(p.Second.Env.OrderBy(k => k.Key)));

    /// <summary>Parses { "mcpServers": { … } } (also accepts { "servers": { … } }). An entry with a url is a remote server.</summary>
    public static List<McpServerConfig> Parse(string text)
    {
        var list = new List<McpServerConfig>();
        if (string.IsNullOrWhiteSpace(text)) return list;
        var root = JsonNode.Parse(text, documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) as JsonObject
            ?? throw new FormatException("un objet JSON est attendu");
        var servers = (root["mcpServers"] ?? root["servers"]) as JsonObject;
        if (servers == null) return list;
        foreach (var (name, v) in servers)
        {
            if (v is not JsonObject o) continue;
            var cmd = o["command"]?.ToString() ?? "";
            var url = cmd == "" ? (o["url"] ?? o["serverUrl"])?.ToString().Trim() ?? "" : "";
            if (cmd == "" && url == "") continue;
            var cfg = new McpServerConfig { Name = name, Command = cmd, Url = url };
            if (url != "")
            {
                cfg.Scope = o["scope"]?.ToString() ?? "";
                if (o["headers"] is JsonObject hs) foreach (var (k, hv) in hs) cfg.Headers[k] = hv?.ToString() ?? "";
            }
            if (o["args"] is JsonArray a) cfg.Args = a.Select(x => x?.ToString() ?? "").ToList();
            if (o["env"] is JsonObject e) foreach (var (k, ev) in e) cfg.Env[k] = ev?.ToString() ?? "";
            list.Add(cfg);
        }
        return list;
    }

    /// <summary>Writes the app's servers to the file, keeping its other keys and each entry's extra fields.</summary>
    public static void Save()
    {
        lock (Lock)
        {
            try { Directory.CreateDirectory(Dir); WriteLocked(File.Exists(FilePath) ? File.ReadAllText(FilePath) : null); LastError = ""; }
            catch (Exception ex) { LastError = ex.Message; }
        }
    }

    static void WriteLocked(string? existing)
    {
        JsonObject root;
        try { root = existing == null ? new JsonObject() : JsonNode.Parse(existing, documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) as JsonObject ?? new JsonObject(); }
        catch { File.Copy(FilePath, FilePath + ".bak", true); root = new JsonObject(); }
        var before = root["mcpServers"] as JsonObject ?? new JsonObject();
        var servers = new JsonObject();
        foreach (var s in Store.Instance.Settings.McpServers)
        {
            var o = before[s.Name]?.DeepClone() as JsonObject ?? new JsonObject();
            o.Remove("enabled"); o.Remove("disabled"); // the app's switch decides
            if (s.Url != "")
            {
                foreach (var k in new[] { "command", "args", "env", "serverUrl" }) o.Remove(k);
                o["url"] = s.Url;
                if (s.Scope != "") o["scope"] = s.Scope; else o.Remove("scope");
                if (s.Headers.Count > 0) o["headers"] = new JsonObject(s.Headers.Select(kv => KeyValuePair.Create(kv.Key, (JsonNode?)kv.Value)));
                else o.Remove("headers");
                servers[s.Name] = o;
                continue;
            }
            foreach (var k in new[] { "url", "serverUrl", "headers", "scope" }) o.Remove(k);
            o["command"] = s.Command;
            o["args"] = new JsonArray(s.Args.Select(x => (JsonNode)x).ToArray());
            if (s.Env.Count > 0) o["env"] = new JsonObject(s.Env.Select(kv => KeyValuePair.Create(kv.Key, (JsonNode?)kv.Value)));
            else o.Remove("env");
            servers[s.Name] = o;
        }
        root["mcpServers"] = servers;
        var tmp = FilePath + ".tmp";
        File.WriteAllText(tmp, root.ToJsonString(Pretty) + "\n", new UTF8Encoding(false));
        File.Move(tmp, FilePath, true);
        _seen = File.GetLastWriteTimeUtc(FilePath);
    }

    /// <summary>Is a program installed? Looks in PATH (process and user) and in the usual install folders.</summary>
    public static string? Find(string exe, params string[] extra)
    {
        var path = (Environment.GetEnvironmentVariable("PATH") ?? "") + Path.PathSeparator + (Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.User) ?? "");
        foreach (var dir in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            foreach (var ext in new[] { ".exe", ".cmd", "" })
                try { var p = Path.Combine(Environment.ExpandEnvironmentVariables(dir.Trim()), exe + ext); if (File.Exists(p)) return p; } catch { }
        foreach (var p in extra) if (p != "" && File.Exists(p)) return p;
        return null;
    }

    public static JsonObject Info()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        var bunBin = Path.Combine(Home, ".bun", "bin");
        var chromeEnv = Environment.GetEnvironmentVariable("UC_CHROME_PATH") ?? "";
        return new JsonObject
        {
            ["path"] = FilePath,
            ["dir"] = Dir,
            ["error"] = LastError,
            ["bun"] = Find("bunx", Path.Combine(bunBin, OperatingSystem.IsWindows() ? "bunx.exe" : "bunx")) ?? Find("bun", Path.Combine(bunBin, OperatingSystem.IsWindows() ? "bun.exe" : "bun")),
            ["chrome"] = Find("chrome", chromeEnv,
                Path.Combine(pf, "Google", "Chrome", "Application", "chrome.exe"),
                Path.Combine(pf86, "Google", "Chrome", "Application", "chrome.exe"),
                Path.Combine(local, "Google", "Chrome", "Application", "chrome.exe"),
                "/Applications/Google Chrome.app/Contents/MacOS/Google Chrome", "/usr/bin/google-chrome"),
        };
    }
}
