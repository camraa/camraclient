using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace CamraClient;

public sealed class ApiException(int status, string message) : Exception(message)
{
    public int Status { get; } = status;
}

public sealed class ToolCall
{
    public string Id = "";
    public string Name = "";
    public StringBuilder Args = new();
}

public sealed class ChatResult
{
    public string Content = "";
    public string Reasoning = "";
    public List<ToolCall> ToolCalls = new();
    public string FinishReason = "";
    /// <summary>Stopped by the length limit, in the middle of a sentence or of a file.</summary>
    public bool Cut => FinishReason == "length";
    public long PromptTokens;
    public long CompletionTokens;
}

public static class ApiClient
{
    static readonly HttpClient Http = new(new SocketsHttpHandler
    {
        ConnectCallback = Net.Connect,
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        AutomaticDecompression = System.Net.DecompressionMethods.All,
    })
    { Timeout = Timeout.InfiniteTimeSpan };

    static string Base => (Environment.GetEnvironmentVariable("CAMRA_BASE_URL") is { Length: > 0 } b ? b : Store.Instance.Settings.BaseUrl).TrimEnd('/');

    static HttpRequestMessage Req(HttpMethod m, string path, string? key = null)
    {
        var r = new HttpRequestMessage(m, Base + path);
        var k = key ?? Store.Instance.ApiKey;
        if (!string.IsNullOrEmpty(k)) r.Headers.Authorization = new AuthenticationHeaderValue("Bearer", k);
        r.Headers.UserAgent.ParseAdd("CamraClient/0.1");
        return r;
    }

    static async Task<JsonNode?> GetJson(string path, string? key, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(20));
        using var res = await Http.SendAsync(Req(HttpMethod.Get, path, key), cts.Token);
        var body = await res.Content.ReadAsStringAsync(cts.Token);
        if (!res.IsSuccessStatusCode) throw new ApiException((int)res.StatusCode, ErrorMessage((int)res.StatusCode, body));
        return JsonNode.Parse(body);
    }

    public static Task<JsonNode?> Models(string? key = null, CancellationToken ct = default) => GetJson("/models", key, ct);
    public static Task<JsonNode?> Account(string? key = null, CancellationToken ct = default) => GetJson("/account", key, ct);

    // The provider reserves (input + the model's default max output) × rate on the balance BEFORE answering, and
    // answers 429 at once if that reservation doesn't fit. camra-beast's default max output is huge, so a normal
    // balance was refused. An explicit cap keeps the reservation small; it is still far above a normal answer.
    public const int MaxOutputTokens = 32_000;
    /// <summary>Nothing received for this long: the connection is dead (network changed, PC asleep) even if nobody closed it. Long, because a model may think in silence.</summary>
    internal static TimeSpan Silence = TimeSpan.FromMinutes(5);

    public static string ErrorMessage(int status, string body)
    {
        string? msg = null;
        try { msg = JsonNode.Parse(body)?["error"]?["message"]?.GetValue<string>(); } catch { }
        msg ??= body.Length > 300 ? body[..300] : body;
        var hint = status switch
        {
            401 or 403 => "Clé API invalide ou non autorisée.",
            429 => "Limite atteinte ou solde de tokens épuisé.",
            502 or 503 or 504 => "Fournisseur momentanément indisponible, réessaie.",
            _ => ""
        };
        return $"{status} {msg}".Trim() + (hint != "" ? " — " + hint : "");
    }

    /// <summary>Streams a /chat/completions call.</summary>
    public static async Task<ChatResult> StreamChat(JsonObject payload, Action<string> onText, Action<string> onReasoning, CancellationToken ct)
    {
        using var alive = CancellationTokenSource.CreateLinkedTokenSource(ct);
        alive.CancelAfter(Silence);
        try { return await Stream(payload, onText, onReasoning, alive); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new ApiException(504, L.T("Connexion perdue : plus rien reçu depuis {0} minutes. Réessaie.", (int)Silence.TotalMinutes));
        }
    }

    static async Task<ChatResult> Stream(JsonObject payload, Action<string> onText, Action<string> onReasoning, CancellationTokenSource alive)
    {
        var ct = alive.Token;
        if ((string?)payload["model"] == "camra-beast" && payload["max_tokens"] == null) payload["max_tokens"] = MaxOutputTokens;
        payload["stream"] = true;
        payload["stream_options"] = new JsonObject { ["include_usage"] = true };
        var req = Req(HttpMethod.Post, "/chat/completions");
        req.Content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json");
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        using var res = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!res.IsSuccessStatusCode)
        {
            var body = await res.Content.ReadAsStringAsync(ct);
            throw new ApiException((int)res.StatusCode, ErrorMessage((int)res.StatusCode, body));
        }

        var result = new ChatResult();
        var calls = new SortedDictionary<int, ToolCall>();
        var content = new StringBuilder();
        var reasoning = new StringBuilder();
        var mediaType = res.Content.Headers.ContentType?.MediaType ?? "";

        await using var stream = await res.Content.ReadAsStreamAsync(ct);
        using var reader = new StreamReader(stream, Encoding.UTF8);

        if (!mediaType.Contains("event-stream"))
        {
            // Non-streamed fallback
            var json = JsonNode.Parse(await reader.ReadToEndAsync(ct));
            var first = json?["choices"] is JsonArray chs && chs.Count > 0 ? chs[0] : null;
            var msg = first?["message"];
            var text = msg?["content"]?.GetValue<string>() ?? "";
            if (text != "") onText(text);
            content.Append(text);
            if (msg?["tool_calls"] is JsonArray tcs)
                for (int i = 0; i < tcs.Count; i++)
                {
                    var tc = new ToolCall { Id = tcs[i]?["id"]?.GetValue<string>() ?? $"call_{i}", Name = tcs[i]?["function"]?["name"]?.GetValue<string>() ?? "" };
                    tc.Args.Append(tcs[i]?["function"]?["arguments"]?.GetValue<string>() ?? "{}");
                    calls[i] = tc;
                }
            result.FinishReason = first?["finish_reason"]?.GetValue<string>() ?? "";
            ReadUsage(json?["usage"], result);
        }
        else
        {
            string? line;
            while ((line = await reader.ReadLineAsync(ct)) != null)
            {
                alive.CancelAfter(Silence);
                if (!line.StartsWith("data:")) continue;
                var data = line[5..].Trim();
                if (data == "[DONE]") break;
                JsonNode? chunk;
                try { chunk = JsonNode.Parse(data); } catch { continue; }
                if (chunk?["error"] is JsonNode err)
                    throw new ApiException(500, err["message"]?.GetValue<string>() ?? err.ToJsonString());
                ReadUsage(chunk?["usage"], result);
                var choice = chunk?["choices"] is JsonArray ch && ch.Count > 0 ? ch[0] : null;
                if (choice == null) continue;
                var fr = choice["finish_reason"];
                if (fr != null && fr.GetValueKind() == JsonValueKind.String) result.FinishReason = fr.GetValue<string>();
                var delta = choice["delta"];
                if (delta == null) continue;
                var r = Str(delta["reasoning_content"]) ?? Str(delta["reasoning"]);
                if (!string.IsNullOrEmpty(r)) { reasoning.Append(r); onReasoning(r); }
                var t = Str(delta["content"]);
                if (!string.IsNullOrEmpty(t)) { content.Append(t); onText(t); }
                if (delta["tool_calls"] is JsonArray arr)
                    foreach (var tcNode in arr)
                    {
                        var idx = tcNode?["index"]?.GetValue<int>() ?? 0;
                        if (!calls.TryGetValue(idx, out var tc)) calls[idx] = tc = new ToolCall();
                        var id = Str(tcNode?["id"]); if (!string.IsNullOrEmpty(id)) tc.Id = id;
                        var name = Str(tcNode?["function"]?["name"]); if (!string.IsNullOrEmpty(name)) tc.Name += name;
                        var a = Str(tcNode?["function"]?["arguments"]); if (a != null) tc.Args.Append(a);
                    }
            }
        }
        result.Content = content.ToString();
        result.Reasoning = reasoning.ToString();
        int n = 0;
        foreach (var tc in calls.Values)
        {
            if (string.IsNullOrEmpty(tc.Id)) tc.Id = $"call_{Guid.NewGuid():N}"[..20];
            if (tc.Args.Length == 0) tc.Args.Append("{}");
            if (!string.IsNullOrEmpty(tc.Name)) result.ToolCalls.Add(tc);
            n++;
        }
        return result;
    }

    /// <summary>Non-interactive completion (commit messages…): returns the whole text.</summary>
    public static async Task<string> Complete(string model, string system, string user, CancellationToken ct)
    {
        var payload = new JsonObject
        {
            ["model"] = model,
            ["messages"] = new JsonArray(
                new JsonObject { ["role"] = "system", ["content"] = system },
                new JsonObject { ["role"] = "user", ["content"] = user }),
        };
        var r = await StreamChat(payload, _ => { }, _ => { }, ct);
        return r.Content.Trim();
    }

    static string? Str(JsonNode? n) => n != null && n.GetValueKind() == JsonValueKind.String ? n.GetValue<string>() : null;

    static void ReadUsage(JsonNode? u, ChatResult r)
    {
        if (u == null || u.GetValueKind() != JsonValueKind.Object) return;
        r.PromptTokens = u["prompt_tokens"]?.GetValue<long>() ?? r.PromptTokens;
        r.CompletionTokens = u["completion_tokens"]?.GetValue<long>() ?? r.CompletionTokens;
    }
}

/// <summary>camra.fr website endpoints used to link the desktop app to a customer account.</summary>
public static class SiteClient
{
    static readonly HttpClient Http = new(Net.Handler()) { Timeout = TimeSpan.FromSeconds(20) };

    public static string Site => (Environment.GetEnvironmentVariable("CAMRA_SITE_URL") is { Length: > 0 } s ? s : Store.Instance.Settings.SiteUrl).TrimEnd('/');

    static async Task<JsonNode?> Post(string path, JsonObject body, CancellationToken ct, string? bearer = null)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, Site + path)
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json")
        };
        req.Headers.UserAgent.ParseAdd("CamraClient/" + Bridge.Version);
        if (!string.IsNullOrEmpty(bearer)) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        using var res = await Http.SendAsync(req, ct);
        var text = await res.Content.ReadAsStringAsync(ct);
        JsonNode? json = null;
        try { json = JsonNode.Parse(text); } catch { }
        if (!res.IsSuccessStatusCode)
        {
            var msg = json?["error"]?.ToString() ?? json?["message"]?.ToString();
            if ((int)res.StatusCode == 404 && msg == null) msg = "La connexion depuis l'application n'est pas encore disponible sur le site.";
            throw new ApiException((int)res.StatusCode, msg ?? $"Erreur {(int)res.StatusCode} du site.");
        }
        return json;
    }

    // Skills of the customer's account ("$name"): official ones from camra.fr Admin and the account's own. See camra-api skills.js.
    // shared=1: those of the shop too, whose instructions this app limits (Spaces.Foreign). See camra-api shop.js.
    // Only these paths are reachable from the page, always with the linked key.
    static readonly System.Text.RegularExpressions.Regex SkillPath =
        new(@"^/api/(skills(\?shared=1|/item/[a-z0-9_-]{1,40}(\?shared=1)?|/mine|/mine/delete|/import|/libraries|/library/[a-z0-9_-]{1,40})?|shop/install)\z");

    internal static bool IsSkillPath(string path) => SkillPath.IsMatch(path);

    public static async Task<JsonNode?> Skills(string path, JsonObject? body, CancellationToken ct)
    {
        if (!SkillPath.IsMatch(path)) throw new ArgumentException("Chemin de skill invalide.");
        var key = Store.Instance.ApiKey;
        if (string.IsNullOrEmpty(key)) throw new ApiException(401, "Connecte l'app à ton compte camra.fr pour utiliser les skills du compte.");
        return await Account(path, body, ct, key);
    }

    public static async Task<JsonNode?> Bug(JsonObject body, CancellationToken ct)
    {
        var key = Store.Instance.ApiKey;
        if (string.IsNullOrEmpty(key)) throw new ApiException(401, "Connecte l'app à ton compte camra.fr pour signaler un bug.");
        try { return await Account("/api/app/bug", body, ct, key); }
        catch (ApiException ex) when (ex.Status == 404) { throw new ApiException(404, "Le signalement n'est pas encore disponible sur le site."); }
    }

    // Memory between conversations, shared with CAMRA Web. See camra-api memory.js.
    static readonly System.Text.RegularExpressions.Regex MemoryPath = new("^/api/memory(/delete|/prefs)?$");

    public static async Task<JsonNode?> Memory(string path, JsonObject? body, CancellationToken ct)
    {
        if (!MemoryPath.IsMatch(path)) throw new ArgumentException("Chemin de mémoire invalide.");
        var key = Store.Instance.ApiKey;
        if (string.IsNullOrEmpty(key)) throw new ApiException(401, "Connecte l'app à ton compte camra.fr pour utiliser la mémoire.");
        return await Account(path, body, ct, key);
    }

    // Writing styles, shared with CAMRA Web. See camra-api styles.js.
    static readonly System.Text.RegularExpressions.Regex StylePath = new(@"^/api/styles(/delete)?\z");

    public static async Task<JsonNode?> Styles(string path, JsonObject? body, CancellationToken ct)
    {
        if (!StylePath.IsMatch(path)) throw new ArgumentException("Chemin de style invalide.");
        var key = Store.Instance.ApiKey;
        if (string.IsNullOrEmpty(key)) throw new ApiException(401, "Connecte l'app à ton compte camra.fr pour utiliser les styles.");
        return await Account(path, body, ct, key);
    }

    // Projects (instructions, files, conversations), assistants and prompts, shared with CAMRA Web. See camra-api spaces.js,
    // assistants.js and prompts.js; team/shared: the conversations of the customer's team (team-share.js). The last path reads a shared assistant before it is added.
    static readonly System.Text.RegularExpressions.Regex SpacePath = new(@"^/api/(spaces(\?team=1|/delete|/file|/file/delete|/move|/team)?|team/shared(/delete|/[0-9a-f]{12})?|assistants(/delete|/share|/add|/use)?|prompts(\?lang=[a-z]{2}|/mine|/mine/delete)?|app/share/[A-Za-z0-9_-]{16})\z");

    internal static bool IsSpacePath(string path) => SpacePath.IsMatch(path);

    public static async Task<JsonNode?> Spaces(string path, JsonObject? body, CancellationToken ct)
    {
        if (!IsSpacePath(path)) throw new ArgumentException("Chemin de projet invalide.");
        var key = Store.Instance.ApiKey;
        if (string.IsNullOrEmpty(key)) throw new ApiException(401, "Connecte l'app à ton compte camra.fr pour utiliser les projets.");
        return await Account(path, body, ct, key);
    }
    /// <summary>shared=1: this version limits what somebody else's assistant can do (Agent.cs), so the site may send its instructions.</summary>
    public static Task<JsonNode?> SpaceContext(string sessionId, CancellationToken ct) => Account("/api/spaces/context?shared=1&conversation=" + Uri.EscapeDataString(sessionId), null, ct, Store.Instance.ApiKey);
    public static Task<JsonNode?> SpaceTool(JsonObject body, CancellationToken ct) => Account("/api/spaces/tool", body, ct, Store.Instance.ApiKey);

    // Folders, pins and favourites, shared with CAMRA Web. See camra-api library.js. (The search stays on the PC: Search.cs)
    static readonly System.Text.RegularExpressions.Regex LibraryPath = new(@"^/api/library(/folder|/folder/delete|/mark|/file|/item\?space=[a-zA-Z0-9_-]{1,64}&file=[0-9]{1,15})?\z");

    internal static bool IsLibraryPath(string path) => LibraryPath.IsMatch(path);

    public static async Task<JsonNode?> Library(string path, JsonObject? body, CancellationToken ct)
    {
        if (!IsLibraryPath(path)) throw new ArgumentException("Chemin de dossier invalide.");
        var key = Store.Instance.ApiKey;
        if (string.IsNullOrEmpty(key)) throw new ApiException(401, "Connecte l'app à ton compte camra.fr pour utiliser les dossiers et les favoris.");
        return await Account(path, body, ct, key);
    }

    /// <summary>What an artifact keeps, on the account: { data } without `data`, otherwise replaces it ({} erases it). See camra-api artifacts.js.</summary>
    public static async Task<JsonNode?> ArtifactData(string conversation, string reference, JsonObject? data, CancellationToken ct)
    {
        var key = Store.Instance.ApiKey;
        if (string.IsNullOrEmpty(key)) throw new ApiException(401, "Connecte l'app à ton compte camra.fr pour garder les données d'un artifact.");
        return data == null
            ? await Account($"/api/artifacts/data?conversation={Uri.EscapeDataString(conversation)}&ref={Uri.EscapeDataString(reference)}", null, ct, key)
            : await Account("/api/artifacts/data", new JsonObject { ["conversation"] = conversation, ["ref"] = reference, ["data"] = data.DeepClone() }, ct, key);
    }

    /// <summary>A request to camra.fr with the account's key: POST with a body, GET (or `method`) without.</summary>
    static async Task<JsonNode?> Account(string path, JsonObject? body, CancellationToken ct, string key, HttpMethod? method = null)
    {
        if (body != null) return await Post(path, body, ct, key);
        using var req = new HttpRequestMessage(method ?? HttpMethod.Get, Site + path);
        req.Headers.UserAgent.ParseAdd("CamraClient/" + Bridge.Version);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        using var res = await Http.SendAsync(req, ct);
        var text = await res.Content.ReadAsStringAsync(ct);
        JsonNode? json = null;
        try { json = JsonNode.Parse(text); } catch { }
        if (!res.IsSuccessStatusCode) throw new ApiException((int)res.StatusCode, json?["error"]?.ToString() ?? $"Erreur {(int)res.StatusCode} du site.");
        return json;
    }

    public static Task<JsonNode?> StartLink(CancellationToken ct) => Post("/api/app/link/start", new JsonObject
    {
        ["client"] = "camra-desktop",
        ["version"] = Bridge.Version,
        ["device_name"] = Environment.MachineName,
    }, ct);

    public static Task<JsonNode?> PollLink(string code, CancellationToken ct) =>
        Post("/api/app/link/poll", new JsonObject { ["code"] = code }, ct);

    // Public links to a conversation or to one of its artifacts. See camra-api shares.js: sharing again updates the same link,
    // and the server removes the files, skills, tools and their results from what is published.
    static string ShareKey => Store.Instance.ApiKey is { Length: > 0 } k ? k : throw new ApiException(401, "Connecte l'app à ton compte camra.fr pour partager un lien.");

    /// <summary>Creates or updates the link; returns { id, url }.</summary>
    public static Task<JsonNode?> Share(JsonObject body, CancellationToken ct) => Post("/api/app/share", body, ct, ShareKey);

    /// <summary>The links already made from a conversation: { shares: [{ id, kind, ref, url, views, created_at, updated_at }] }.</summary>
    public static Task<JsonNode?> Shares(string sessionId, CancellationToken ct) =>
        Account("/api/app/shares?source=" + Uri.EscapeDataString(sessionId), null, ct, ShareKey);

    public static Task<JsonNode?> Unshare(string id, CancellationToken ct) =>
        Account("/api/app/shares/" + Uri.EscapeDataString(id), null, ct, ShareKey, HttpMethod.Delete);
}
