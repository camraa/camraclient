using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace CamraClient;

/// <summary>
/// Sign-in to a remote MCP server (OAuth 2.1 as the MCP specification asks): the server says where to sign in, the app registers
/// itself (or uses the client id the user typed), the browser opens, and the answer comes back on 127.0.0.1 with PKCE and state.
/// Tokens are encrypted for this Windows user (DPAPI) in mcp-auth.dat, tied to the exact server address, and never leave this PC
/// except to that server. mcp.json never holds them.
/// </summary>
public static class McpAuth
{
    sealed class Entry
    {
        public string Issuer { get; set; } = "";
        public string TokenUrl { get; set; } = "";
        public string Resource { get; set; } = "";
        public string ClientId { get; set; } = "";
        public string ClientSecret { get; set; } = "";
        public string TokenAuth { get; set; } = "";      // "basic" | "" (in the body)
        public bool OwnClient { get; set; }              // client id typed by the user, never replaced
        public int Port { get; set; }                    // the loopback port registered for this client
        public string Scope { get; set; } = "";
        public string Access { get; set; } = "";
        public string Refresh { get; set; } = "";
        public long Expires { get; set; }                // unix seconds, 0 = unknown
    }

    static readonly HttpClient Http = new(new SocketsHttpHandler { ConnectCallback = Net.Connect, AllowAutoRedirect = false, AutomaticDecompression = DecompressionMethods.All }) { Timeout = TimeSpan.FromSeconds(20) };
    static readonly object Lock = new();
    static readonly SemaphoreSlim RefreshGate = new(1, 1);
    static Dictionary<string, Entry>? _all;
    static string FilePath => Path.Combine(Store.Instance.DataDir, "mcp-auth.dat");

    static Dictionary<string, Entry> All()
    {
        if (_all != null) return _all;
        try { _all = JsonSerializer.Deserialize<Dictionary<string, Entry>>(ProtectedData.Unprotect(File.ReadAllBytes(FilePath), null, DataProtectionScope.CurrentUser), Store.Json); }
        catch { }
        return _all ??= new();
    }

    static void Save()
    {
        var tmp = FilePath + ".tmp";
        File.WriteAllBytes(tmp, ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(_all, Store.Json), null, DataProtectionScope.CurrentUser));
        File.Move(tmp, FilePath, true);
    }

    static Entry? Get(McpServerConfig cfg) { lock (Lock) return All().GetValueOrDefault(cfg.Url); }
    static void Set(McpServerConfig cfg, Entry e) { lock (Lock) { All()[cfg.Url] = e; Save(); } }

    public static bool CanRefresh(McpServerConfig cfg) => Get(cfg) is { Refresh.Length: > 0 };
    public static bool SignedIn(McpServerConfig cfg) => Get(cfg) is { Access.Length: > 0 };

    /// <summary>Forgets the sign-in. The client id typed by the user is kept unless <paramref name="all"/>.</summary>
    public static void Forget(string url, bool all = false)
    {
        lock (Lock)
        {
            if (!All().TryGetValue(url, out var e)) return;
            if (all || !e.OwnClient) All().Remove(url);
            else { e.Access = e.Refresh = ""; e.Expires = 0; }
            Save();
        }
    }

    public static void SetClient(McpServerConfig cfg, string id, string secret) =>
        Set(cfg, new Entry { ClientId = id.Trim(), ClientSecret = secret.Trim(), OwnClient = id.Trim() != "" });

    static long Now => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    /// <summary>The access token for this server, renewed when it is about to end. "" = not signed in.</summary>
    public static async Task<string> Token(McpServerConfig cfg, bool force, CancellationToken ct)
    {
        var e = Get(cfg);
        if (e == null || e.Access == "") return "";
        var had = e.Access;
        if (!force && (e.Expires == 0 || e.Expires - 60 > Now)) return e.Access;
        if (e.Refresh == "") return e.Access;
        await RefreshGate.WaitAsync(ct);
        try
        {
            e = Get(cfg);
            if (e == null) return "";
            if (e.Access != had) return e.Access;            // another call renewed it meanwhile
            var form = new Dictionary<string, string> { ["grant_type"] = "refresh_token", ["refresh_token"] = e.Refresh, ["resource"] = e.Resource };
            try { Read(e, await TokenCall(e, form, ct)); Set(cfg, e); }
            catch (OAuthError ex) when (ex.Code is "invalid_grant" or "invalid_client") { Forget(cfg.Url); return ""; }
            return e.Access;
        }
        finally { RefreshGate.Release(); }
    }

    sealed class OAuthError(string code, string text) : Exception(text) { public string Code { get; } = code; }

    static void Read(Entry e, JsonNode r)
    {
        var access = r["access_token"]?.ToString() ?? "";
        if (access == "") throw new Exception("Le service n'a pas renvoyé de jeton.");
        if (r["token_type"]?.ToString() is { Length: > 0 } tt && !tt.Equals("bearer", StringComparison.OrdinalIgnoreCase)) throw new Exception("Type de jeton non pris en charge.");
        e.Access = access;
        if (r["refresh_token"]?.ToString() is { Length: > 0 } rt) e.Refresh = rt;
        e.Expires = long.TryParse(r["expires_in"]?.ToString(), out var s) && s > 0 ? Now + s : 0;
    }

    static async Task<JsonNode> TokenCall(Entry e, Dictionary<string, string> form, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, e.TokenUrl);
        if (e.TokenAuth == "basic" && e.ClientSecret != "")
            req.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(Uri.EscapeDataString(e.ClientId) + ":" + Uri.EscapeDataString(e.ClientSecret))));
        else
        {
            form["client_id"] = e.ClientId;
            if (e.ClientSecret != "") form["client_secret"] = e.ClientSecret;
        }
        req.Content = new FormUrlEncodedContent(form);
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        using var res = await Http.SendAsync(req, ct);
        var text = await res.Content.ReadAsStringAsync(ct);
        JsonNode? json = null;
        try { json = JsonNode.Parse(text); } catch { }
        if (json is JsonObject o && o["error"] != null)
            throw new OAuthError(o["error"]!.ToString(), "Connexion refusée : " + (o["error_description"]?.ToString() ?? o["error"]!.ToString()));
        if (!res.IsSuccessStatusCode || json == null) throw new Exception($"Le service de connexion a répondu {(int)res.StatusCode}.");
        return json;
    }

    // ---------------------------------------------------------------- discovery
    static async Task<JsonObject?> GetJson(string url, CancellationToken ct)
    {
        if (!McpHttp.ValidUrl(url)) return null;
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            using var res = await Http.SendAsync(req, ct);
            return res.IsSuccessStatusCode ? JsonNode.Parse(await res.Content.ReadAsStringAsync(ct)) as JsonObject : null;
        }
        catch (Exception) when (!ct.IsCancellationRequested) { return null; }
    }

    /// <summary>One parameter of a WWW-Authenticate header.</summary>
    internal static string Param(string challenge, string name)
    {
        var m = Regex.Match(challenge, "(?:^|[\\s,])" + name + "\\s*=\\s*(?:\"([^\"]*)\"|([^\\s,]+))", RegexOptions.IgnoreCase);
        return m.Success ? m.Groups[1].Value + m.Groups[2].Value : "";
    }

    /// <summary>Where the "who protects this server" document may be: the header first, then the well-known addresses.</summary>
    internal static List<string> ResourceUrls(string serverUrl, string challenge)
    {
        var list = new List<string>();
        if (Param(challenge, "resource_metadata") is { Length: > 0 } h) list.Add(h);
        var u = new Uri(serverUrl);
        var root = u.GetLeftPart(UriPartial.Authority);
        var path = u.AbsolutePath.TrimEnd('/');
        if (path != "") list.Add(root + "/.well-known/oauth-protected-resource" + path);
        list.Add(root + "/.well-known/oauth-protected-resource");
        return list.Distinct().ToList();
    }

    internal static List<string> IssuerUrls(string issuer)
    {
        var u = new Uri(issuer);
        var root = u.GetLeftPart(UriPartial.Authority);
        var path = u.AbsolutePath.TrimEnd('/');
        return path == ""
            ? [root + "/.well-known/oauth-authorization-server", root + "/.well-known/openid-configuration"]
            : [root + "/.well-known/oauth-authorization-server" + path, root + "/.well-known/openid-configuration" + path, root + path + "/.well-known/openid-configuration"];
    }

    /// <summary>The token is only valid for this server: the resource announced must be the server or one of its parents.</summary>
    internal static bool SameResource(string resource, string serverUrl)
    {
        if (!Uri.TryCreate(resource, UriKind.Absolute, out var r)) return false;
        var s = new Uri(serverUrl);
        if (r.GetLeftPart(UriPartial.Authority) != s.GetLeftPart(UriPartial.Authority)) return false;
        var rp = r.AbsolutePath.TrimEnd('/');
        return rp == "" || s.AbsolutePath.TrimEnd('/') == rp || s.AbsolutePath.StartsWith(rp + "/", StringComparison.Ordinal);
    }

    static async Task<string> Challenge(McpServerConfig cfg, CancellationToken ct)
    {
        try { await new McpHttp(new McpServerConfig { Name = cfg.Name, Url = cfg.Url, Headers = cfg.Headers }, anonymous: true).Notify(Mcp.Initialize(1), ct); return ""; }
        catch (McpAuthException ex) { return ex.Challenge; }
        catch (Exception) when (!ct.IsCancellationRequested) { return ""; }
    }

    // ---------------------------------------------------------------- sign-in
    static readonly SemaphoreSlim LoginGate = new(1, 1);

    /// <summary>Opens the browser and waits for the user (5 minutes). Throws with a message for the user.</summary>
    public static async Task Login(McpServerConfig cfg, Action<string> open, CancellationToken stop)
    {
        if (!McpHttp.ValidUrl(cfg.Url)) throw new Exception("Adresse de serveur MCP invalide (https obligatoire).");
        if (!await LoginGate.WaitAsync(0, stop)) throw new Exception("Une connexion est déjà en cours dans le navigateur.");
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(stop);
        cts.CancelAfter(TimeSpan.FromMinutes(5));
        var ct = cts.Token;
        try
        {
            var old = Get(cfg);
            var challenge = await Challenge(cfg, ct);

            JsonObject? res = null;
            foreach (var url in ResourceUrls(cfg.Url, challenge)) if ((res = await GetJson(url, ct)) != null) break;
            var resource = res?["resource"]?.ToString() ?? cfg.Url;
            if (!SameResource(resource, cfg.Url)) throw new Exception("Ce serveur annonce une autre adresse que la sienne : connexion refusée par sécurité.");
            // servers older than June 2025 are their own sign-in service
            var issuer = (res?["authorization_servers"] as JsonArray)?.FirstOrDefault()?.ToString() ?? new Uri(cfg.Url).GetLeftPart(UriPartial.Authority);
            if (!McpHttp.ValidUrl(issuer)) throw new Exception("Service de connexion invalide (https obligatoire).");
            JsonObject? meta = null;
            foreach (var url in IssuerUrls(issuer)) if ((meta = await GetJson(url, ct)) != null) break;
            if (meta == null) throw new Exception("Ce serveur n'indique pas comment se connecter. S'il fonctionne avec une clé, ajoute-la dans ses en-têtes.");
            if ((meta["issuer"]?.ToString() ?? "").TrimEnd('/') != issuer.TrimEnd('/')) throw new Exception("Le service de connexion ne correspond pas à celui annoncé.");
            string Endpoint(string k) => meta[k]?.ToString() is { } v && McpHttp.ValidUrl(v) ? v : "";
            var authUrl = Endpoint("authorization_endpoint");
            var tokenUrl = Endpoint("token_endpoint");
            if (authUrl == "" || tokenUrl == "") throw new Exception("Service de connexion incomplet.");
            if (meta["code_challenge_methods_supported"] is not JsonArray pk || !pk.Any(x => x?.ToString() == "S256"))
                throw new Exception("Ce service de connexion ne gère pas la protection PKCE : connexion refusée par sécurité.");

            // the permissions chosen for this server first: some services announce every permission they have
            var scope = cfg.Scope;
            if (scope == "") scope = Param(challenge, "scope");
            if (scope == "" && res?["scopes_supported"] is JsonArray sc) scope = string.Join(' ', sc.Select(x => x?.ToString()));

            // the same port as last time: some services only accept the exact address registered
            var listener = Listen(old?.Port ?? 0);
            try
            {
                var port = ((IPEndPoint)listener.LocalEndpoint).Port;
                var redirect = $"http://127.0.0.1:{port}/callback";
                var e = new Entry { Issuer = issuer, TokenUrl = tokenUrl, Resource = resource, Scope = scope, Port = port };
                var methods = (meta["token_endpoint_auth_methods_supported"] as JsonArray)?.Select(x => x?.ToString() ?? "").ToList() ?? new();
                if (old is { OwnClient: true }) { e.ClientId = old.ClientId; e.ClientSecret = old.ClientSecret; e.OwnClient = true; }
                else if (old is { ClientId.Length: > 0 } && old.Issuer == issuer && old.Port == port) { e.ClientId = old.ClientId; e.ClientSecret = old.ClientSecret; }
                else
                {
                    var reg = Endpoint("registration_endpoint");
                    if (reg == "") throw new Exception("Ce service demande un identifiant client : crée-le chez lui, puis saisis-le avec « Identifiant client ».");
                    await Register(e, reg, redirect, methods, ct);
                }
                if (e.ClientSecret != "" && methods.Count > 0 && !methods.Contains("client_secret_post")) e.TokenAuth = "basic";

                var verifier = B64(RandomNumberGenerator.GetBytes(48));
                var state = B64(RandomNumberGenerator.GetBytes(24));
                var q = new List<(string, string)>
                {
                    ("response_type", "code"), ("client_id", e.ClientId), ("redirect_uri", redirect), ("state", state),
                    ("code_challenge", B64(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)))), ("code_challenge_method", "S256"), ("resource", resource),
                };
                if (scope != "") q.Add(("scope", scope));
                if (new Uri(authUrl).Host == "accounts.google.com") { q.Add(("access_type", "offline")); q.Add(("prompt", "consent")); } // else no refresh token
                open(authUrl + (authUrl.Contains('?') ? "&" : "?") + string.Join("&", q.Select(x => x.Item1 + "=" + Uri.EscapeDataString(x.Item2))));

                var back = await WaitCallback(listener, state, ct);
                if (back.TryGetValue("iss", out var iss) && iss.TrimEnd('/') != issuer.TrimEnd('/')) throw new Exception("La réponse vient d'un autre service de connexion.");
                if (back.TryGetValue("error", out var err)) throw new Exception(err == "access_denied" ? "Connexion refusée dans le navigateur." : "Connexion refusée : " + back.GetValueOrDefault("error_description", err));
                if (!back.TryGetValue("code", out var code) || code == "") throw new Exception("Le service n'a pas renvoyé de code.");
                Read(e, await TokenCall(e, new() { ["grant_type"] = "authorization_code", ["code"] = code, ["redirect_uri"] = redirect, ["code_verifier"] = verifier, ["resource"] = resource }, ct));
                Set(cfg, e);
            }
            finally { listener.Stop(); }
        }
        catch (OperationCanceledException) when (!stop.IsCancellationRequested) { throw new Exception("Connexion abandonnée : pas de réponse du navigateur après 5 minutes."); }
        finally { LoginGate.Release(); }
    }

    static async Task Register(Entry e, string url, string redirect, List<string> methods, CancellationToken ct)
    {
        var method = methods.Count == 0 || methods.Contains("none") ? "none" : methods.Contains("client_secret_post") ? "client_secret_post" : "client_secret_basic";
        var body = new JsonObject
        {
            ["client_name"] = "CAMRA Client",
            ["client_uri"] = "https://camra.fr",
            ["redirect_uris"] = new JsonArray(redirect),
            ["grant_types"] = new JsonArray("authorization_code", "refresh_token"),
            ["response_types"] = new JsonArray("code"),
            ["token_endpoint_auth_method"] = method,
            ["application_type"] = "native",
        };
        if (e.Scope != "") body["scope"] = e.Scope;
        using var res = await Http.PostAsync(url, new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"), ct);
        JsonNode? r = null;
        try { r = JsonNode.Parse(await res.Content.ReadAsStringAsync(ct)); } catch { }
        if (!res.IsSuccessStatusCode || r?["client_id"]?.ToString() is not { Length: > 0 } id)
            throw new Exception("Ce service refuse d'enregistrer l'application : " + (r?["error_description"]?.ToString() ?? $"réponse {(int)res.StatusCode}"));
        e.ClientId = id;
        e.ClientSecret = r["client_secret"]?.ToString() ?? "";
    }

    static TcpListener Listen(int port)
    {
        if (port > 0)
            try { var l = new TcpListener(IPAddress.Loopback, port); l.Start(); return l; } catch (SocketException) { }
        var any = new TcpListener(IPAddress.Loopback, 0);
        any.Start();
        return any;
    }

    /// <summary>Waits for the browser on /callback. Requests without the right state are answered 400 and ignored.</summary>
    static async Task<Dictionary<string, string>> WaitCallback(TcpListener listener, string state, CancellationToken ct)
    {
        while (true)
        {
            using var c = await listener.AcceptTcpClientAsync(ct);
            using var one = CancellationTokenSource.CreateLinkedTokenSource(ct);
            one.CancelAfter(TimeSpan.FromSeconds(10));
            try
            {
                await using var s = c.GetStream();
                using var r = new StreamReader(s, Encoding.ASCII, false, 4096, leaveOpen: true);
                var first = await r.ReadLineAsync(one.Token) ?? "";
                for (var i = 0; i < 100 && !string.IsNullOrEmpty(await r.ReadLineAsync(one.Token)); i++) { }
                var target = first.Split(' ') is ["GET", var t, ..] ? t : "";
                var q = new Dictionary<string, string>();
                if (target.StartsWith("/callback?"))
                    foreach (var kv in target[10..].Split('&'))
                        if (kv.IndexOf('=') is var i and > 0) q[Uri.UnescapeDataString(kv[..i])] = Uri.UnescapeDataString(kv[(i + 1)..].Replace('+', ' '));
                var ok = CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(q.GetValueOrDefault("state", "")), Encoding.UTF8.GetBytes(state));
                var text = !ok ? "" : L.T(q.ContainsKey("error") ? "Connexion refusée. Tu peux fermer cet onglet et revenir dans CAMRA." : "C'est connecté. Tu peux fermer cet onglet et revenir dans CAMRA.");
                var html = Encoding.UTF8.GetBytes($"<!doctype html><meta charset=utf-8><title>CAMRA</title><body style=\"font:18px system-ui;background:#0b0a10;color:#eee;display:grid;place-items:center;height:90vh\"><p>{WebUtility.HtmlEncode(text)}");
                await s.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {(ok ? "200 OK" : "400 Bad Request")}\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {html.Length}\r\nCache-Control: no-store\r\nReferrer-Policy: no-referrer\r\nConnection: close\r\n\r\n"), one.Token);
                await s.WriteAsync(html, one.Token);
                if (ok) return q;
            }
            catch (Exception) when (!ct.IsCancellationRequested) { }
        }
    }

    static string B64(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
