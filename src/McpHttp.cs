using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;

namespace CamraClient;

/// <summary>The server wants the user to sign in (or to sign in again).</summary>
public sealed class McpAuthException(string challenge) : Exception("Connexion au compte nécessaire.")
{
    /// <summary>WWW-Authenticate header, where the server says how to sign in.</summary>
    public string Challenge { get; } = challenge;
}

/// <summary>The server forgot this session (it restarted): start a new one.</summary>
public sealed class McpSessionLostException() : Exception("Session du serveur MCP expirée.");

/// <summary>MCP over HTTP ("streamable HTTP"): each message is a POST, answered with JSON or with a short event stream.</summary>
public sealed class McpHttp(McpServerConfig cfg, bool anonymous = false)
{
    // no automatic redirect: the token and the headers of the config must never follow one to another site
    static readonly HttpClient Http = new(new SocketsHttpHandler { ConnectCallback = Net.Connect, AutomaticDecompression = DecompressionMethods.All, AllowAutoRedirect = false, PooledConnectionLifetime = TimeSpan.FromMinutes(5) })
    { Timeout = Timeout.InfiniteTimeSpan };
    const int MaxAnswer = 20_000_000;

    string _session = "";
    public string Protocol = "";
    /// <summary>Messages of the server that are not the answer waited for (e.g. tools/list_changed).</summary>
    public Action<JsonObject>? OnMessage;

    /// <summary>https everywhere; plain http only on this PC.</summary>
    public static bool ValidUrl(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && u.UserInfo == "" && (u.Scheme == "https" || (u.Scheme == "http" && u.IsLoopback));

    async Task<HttpResponseMessage> Post(JsonObject msg, CancellationToken ct, bool renewed = false)
    {
        if (!ValidUrl(cfg.Url)) throw new Exception("Adresse de serveur MCP invalide (https obligatoire).");
        using var req = new HttpRequestMessage(HttpMethod.Post, cfg.Url) { Content = new StringContent(msg.ToJsonString(), Encoding.UTF8, "application/json") };
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        foreach (var (k, v) in cfg.Headers) req.Headers.TryAddWithoutValidation(k, v);
        var token = anonymous ? "" : await McpAuth.Token(cfg, renewed, ct);
        if (token != "") { req.Headers.Remove("Authorization"); req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token); }
        if (_session != "") req.Headers.TryAddWithoutValidation("Mcp-Session-Id", _session);
        if (Protocol != "") req.Headers.TryAddWithoutValidation("MCP-Protocol-Version", Protocol);
        var res = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        if (res.IsSuccessStatusCode)
        {
            if (res.Headers.TryGetValues("Mcp-Session-Id", out var ids)) _session = ids.First();
            return res;
        }
        using (res)
        {
            var status = (int)res.StatusCode;
            var challenge = string.Join(", ", res.Headers.WwwAuthenticate.Select(h => h.ToString()));
            if (status == 401)
            {
                if (token != "" && !renewed && McpAuth.CanRefresh(cfg)) return await Post(msg, ct, true);
                throw new McpAuthException(challenge);
            }
            if (status == 403 && challenge.Contains("insufficient_scope", StringComparison.OrdinalIgnoreCase)) throw new McpAuthException(challenge);
            if (status == 404 && _session != "") throw new McpSessionLostException();
            if (status is >= 300 and < 400) throw new Exception($"Le serveur a changé d'adresse ({status}) : {res.Headers.Location}");
            var body = await ReadAll(res, ct);
            string? why = null;
            try { why = JsonNode.Parse(body)?["error"] is JsonObject e ? e["message"]?.ToString() : null; } catch { }
            throw new Exception($"Le serveur a répondu {status}" + (string.IsNullOrWhiteSpace(why) ? "." : " : " + (why!.Length > 300 ? why[..300] : why)));
        }
    }

    static async Task<string> ReadAll(HttpResponseMessage res, CancellationToken ct)
    {
        await using var s = await res.Content.ReadAsStreamAsync(ct);
        using var ms = new MemoryStream();
        var buf = new byte[32768];
        int n;
        while ((n = await s.ReadAsync(buf, ct)) > 0)
        {
            ms.Write(buf, 0, n);
            if (ms.Length > MaxAnswer) throw new Exception("Réponse du serveur MCP trop longue.");
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    public async Task Notify(JsonObject msg, CancellationToken ct) { using var _ = await Post(msg, ct); }

    public async Task<JsonNode?> Request(int id, string method, JsonObject prms, CancellationToken ct)
    {
        using var res = await Post(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method, ["params"] = prms }, ct);
        if (res.Content.Headers.ContentType?.MediaType != "text/event-stream")
        {
            var node = JsonNode.Parse(await ReadAll(res, ct));
            foreach (var m in node is JsonArray a ? a.OfType<JsonObject>() : node is JsonObject o ? [o] : [])
                if (Answer(m, id, out var r)) return r;
            throw new Exception("Réponse inattendue du serveur MCP.");
        }
        await using var stream = await res.Content.ReadAsStreamAsync(ct);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        var data = new StringBuilder();
        long total = 0;
        while (true)
        {
            var line = await reader.ReadLineAsync(ct);
            if (!string.IsNullOrEmpty(line))
            {
                if ((total += line.Length) > MaxAnswer) throw new Exception("Réponse du serveur MCP trop longue.");
                if (line.StartsWith("data:")) data.Append(line.AsSpan(line.Length > 5 && line[5] == ' ' ? 6 : 5)).Append('\n');
                continue;
            }
            if (data.Length > 0)
            {
                JsonNode? node = null;
                try { node = JsonNode.Parse(data.ToString()); } catch { }
                data.Clear();
                if (node is JsonObject m)
                {
                    if (Answer(m, id, out var r)) return r;
                    if (m["method"] != null && m["id"] is JsonNode rid)   // a question of the server (ping, roots/list): minimal answer
                    {
                        JsonNode result = m["method"]!.ToString() == "roots/list" ? new JsonObject { ["roots"] = new JsonArray() } : new JsonObject();
                        await Notify(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = rid.DeepClone(), ["result"] = result }, ct);
                    }
                    else if (m["method"] != null) OnMessage?.Invoke(m);
                }
            }
            if (line == null) throw new Exception("Le serveur MCP a coupé la connexion avant de répondre.");
        }
    }

    static bool Answer(JsonObject m, int id, out JsonNode? result)
    {
        result = null;
        if (m["method"] != null || m["id"]?.ToString() != id.ToString()) return false;
        if (m["error"] is JsonNode err) throw new Exception((err as JsonObject)?["message"]?.ToString() ?? err.ToJsonString());
        result = m["result"]?.DeepClone();
        return true;
    }

    /// <summary>Tells the server the session is over (best effort).</summary>
    public void Close()
    {
        if (_session == "") return;
        var session = _session;
        _session = "";
        _ = Task.Run(async () =>
        {
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                using var req = new HttpRequestMessage(HttpMethod.Delete, cfg.Url);
                foreach (var (k, v) in cfg.Headers) req.Headers.TryAddWithoutValidation(k, v);
                var token = await McpAuth.Token(cfg, false, cts.Token);
                if (token != "") { req.Headers.Remove("Authorization"); req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token); }
                req.Headers.TryAddWithoutValidation("Mcp-Session-Id", session);
                using var _ = await Http.SendAsync(req, cts.Token);
            }
            catch { }
        });
    }
}
