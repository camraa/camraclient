using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Web;

namespace CamraClient.Tests;

/// <summary>A small MCP server over HTTP with its own sign-in service, on this machine.</summary>
sealed class FakeRemote : IDisposable
{
    readonly HttpListener _l = new();
    public readonly string Root;
    public string Url => Root + "/mcp";
    public string Token = "tok1";
    public string Session = "s1";
    public bool Pkce = true, Sse = true;
    public string Resource;
    public readonly List<string> Log = new();
    string _challenge = "";

    public FakeRemote()
    {
        var t = new TcpListener(IPAddress.Loopback, 0); t.Start();
        Root = "http://127.0.0.1:" + ((IPEndPoint)t.LocalEndpoint).Port; t.Stop();
        Resource = Url;
        _l.Prefixes.Add(Root + "/"); _l.Start();
        _ = Task.Run(async () => { while (_l.IsListening) { try { var c = await _l.GetContextAsync(); _ = Task.Run(() => { try { Handle(c); } catch { c.Response.Abort(); } }); } catch { return; } } });
    }

    static void Send(HttpListenerContext c, int code, string body, string type = "application/json")
    {
        c.Response.StatusCode = code; c.Response.ContentType = type;
        var b = Encoding.UTF8.GetBytes(body);
        c.Response.OutputStream.Write(b); c.Response.Close();
    }

    void Handle(HttpListenerContext c)
    {
        var path = c.Request.Url!.AbsolutePath;
        var body = new StreamReader(c.Request.InputStream).ReadToEnd();
        switch (path)
        {
            case "/.well-known/oauth-protected-resource/mcp":
                Send(c, 200, new JsonObject { ["resource"] = Resource, ["authorization_servers"] = new JsonArray(Root), ["scopes_supported"] = new JsonArray("read") }.ToJsonString()); return;
            case "/.well-known/oauth-authorization-server":
                Send(c, 200, new JsonObject
                {
                    ["issuer"] = Root, ["authorization_endpoint"] = Root + "/authorize", ["token_endpoint"] = Root + "/token", ["registration_endpoint"] = Root + "/register",
                    ["code_challenge_methods_supported"] = Pkce ? new JsonArray("S256") : new JsonArray("plain"),
                }.ToJsonString()); return;
            case "/register":
                lock (Log) Log.Add("register"); Send(c, 201, "{\"client_id\":\"cid\"}"); return;
            case "/token":
            {
                var f = HttpUtility.ParseQueryString(body);
                lock (Log) Log.Add("token:" + f["grant_type"]);
                if (f["grant_type"] == "refresh_token")
                {
                    if (f["refresh_token"] != "ref") { Send(c, 400, "{\"error\":\"invalid_grant\"}"); return; }
                    Token = "tok2";
                    Send(c, 200, "{\"access_token\":\"tok2\",\"token_type\":\"Bearer\",\"expires_in\":3600}"); return;
                }
                var ok = f["code"] == "abc" && f["client_id"] == "cid" && f["resource"] == Url &&
                    Convert.ToBase64String(SHA256.HashData(Encoding.ASCII.GetBytes(f["code_verifier"]!))).TrimEnd('=').Replace('+', '-').Replace('/', '_') == _challenge;
                Send(c, ok ? 200 : 400, ok ? "{\"access_token\":\"tok1\",\"token_type\":\"bearer\",\"refresh_token\":\"ref\",\"expires_in\":3600}" : "{\"error\":\"invalid_grant\"}"); return;
            }
            case "/mcp": Rpc(c, body); return;
            default: Send(c, 404, ""); return;
        }
    }

    void Rpc(HttpListenerContext c, string body)
    {
        if (Token != "" && c.Request.Headers["Authorization"] != "Bearer " + Token)
        { c.Response.AddHeader("WWW-Authenticate", "Bearer error=\"invalid_token\""); Send(c, 401, ""); return; }
        if (c.Request.HttpMethod == "DELETE") { Send(c, 204, ""); return; }
        var m = JsonNode.Parse(body)!;
        var method = m["method"]?.ToString();
        lock (Log) Log.Add(method + " " + c.Request.Headers["Mcp-Session-Id"]);
        if (method == "initialize") c.Response.AddHeader("Mcp-Session-Id", Session);
        else if (c.Request.Headers["Mcp-Session-Id"] != Session) { Send(c, 404, ""); return; }
        if (m["id"] == null) { c.Response.StatusCode = 202; c.Response.Close(); return; }
        JsonNode result = method switch
        {
            "initialize" => new JsonObject { ["protocolVersion"] = "2025-06-18", ["capabilities"] = new JsonObject() },
            "tools/list" => new JsonObject { ["tools"] = new JsonArray(new JsonObject { ["name"] = "hello", ["annotations"] = new JsonObject { ["readOnlyHint"] = true }, ["inputSchema"] = new JsonObject { ["type"] = "object" } }, new JsonObject { ["name"] = "send" }) },
            _ => new JsonObject { ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = "salut " + m["params"]!["arguments"]!["who"] }) },
        };
        var answer = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = m["id"]!.DeepClone(), ["result"] = result }.ToJsonString();
        if (Sse) Send(c, 200, ": ping\n\nevent: message\ndata: {\"jsonrpc\":\"2.0\",\"method\":\"notifications/progress\"}\n\nid: 1\ndata: " + answer + "\n\n", "text/event-stream");
        else Send(c, 200, answer);
    }

    /// <summary>Plays the browser: a wrong answer first, then the right one.</summary>
    public void Browser(string url)
    {
        var q = HttpUtility.ParseQueryString(new Uri(url).Query);
        _challenge = q["code_challenge"]!;
        Assert.Equal("read", q["scope"]);
        _ = Task.Run(async () =>
        {
            using var h = new HttpClient();
            Assert.Equal(HttpStatusCode.BadRequest, (await h.GetAsync(q["redirect_uri"] + "?code=evil&state=nope")).StatusCode);
            await h.GetAsync(q["redirect_uri"] + "?code=abc&state=" + Uri.EscapeDataString(q["state"]!));
        });
    }

    public void Dispose() => _l.Close();
}

[Collection("settings")]
public class McpHttpTests
{
    static async Task<string> StatusOf(string name)
    {
        await Mcp.Instance.EnsureStarted();
        return Mcp.Instance.Status().First(s => s!["name"]!.ToString() == name)!["status"]!.ToString();
    }

    static McpServerConfig Use(FakeRemote f, string name)
    {
        var cfg = new McpServerConfig { Name = name, Url = f.Url, Enabled = true };
        Store.Instance.Settings.McpServers = new() { cfg };
        McpConfig.Save();
        return cfg;
    }

    [Fact]
    public async Task Sign_in_call_refresh_and_lost_session()
    {
        using var f = new FakeRemote();
        var cfg = Use(f, "notion");
        Assert.Equal("auth", await StatusOf("notion"));

        await Mcp.Instance.Login("notion", f.Browser, CancellationToken.None);
        Assert.Equal("ready", await StatusOf("notion"));
        Assert.Contains("mcp__notion__hello", Mcp.Instance.Definitions().ToJsonString());
        Assert.Equal(new Mcp.Service("127.0.0.1", true), Mcp.Instance.Online("mcp__notion__hello"));
        Assert.Equal(new Mcp.Service("127.0.0.1", false), Mcp.Instance.Online("mcp__notion__send")); // says nothing: may write
        Assert.Null(Mcp.Instance.Online("mcp__notion__other"));
        Assert.Null(Mcp.Instance.Online("run_command"));
        var args = new JsonObject { ["who"] = "toi" };
        Assert.Equal("salut toi", await Mcp.Instance.Call("mcp__notion__hello", args, CancellationToken.None));

        // the token is encrypted on disk and not in mcp.json
        Assert.DoesNotContain("tok1", File.ReadAllText(McpConfig.FilePath));

        f.Token = "expired-on-the-server";                 // 401 → refreshed → the call goes through
        Assert.Equal("salut toi", await Mcp.Instance.Call("mcp__notion__hello", args, CancellationToken.None));
        Assert.Contains("token:refresh_token", f.Log);

        f.Session = "s2"; f.Sse = false;                   // the server restarted, and answers in plain JSON
        Assert.Equal("salut toi", await Mcp.Instance.Call("mcp__notion__hello", args, CancellationToken.None));

        McpAuth.Forget(cfg.Url);
        Assert.Contains("se reconnecter", await Mcp.Instance.Call("mcp__notion__hello", args, CancellationToken.None));
        Assert.Equal("auth", await StatusOf("notion"));
        Store.Instance.Settings.McpServers = new();
        Mcp.Instance.StopAll();
    }

    [Fact]
    public async Task Sign_in_refused_without_pkce_or_for_another_resource()
    {
        using var f = new FakeRemote { Pkce = false };
        var cfg = new McpServerConfig { Name = "x", Url = f.Url };
        Assert.Contains("PKCE", (await Assert.ThrowsAnyAsync<Exception>(() => McpAuth.Login(cfg, _ => Assert.Fail("browser opened"), CancellationToken.None))).Message);
        f.Pkce = true; f.Resource = "https://evil.example/mcp";
        Assert.Contains("autre adresse", (await Assert.ThrowsAnyAsync<Exception>(() => McpAuth.Login(cfg, _ => Assert.Fail("browser opened"), CancellationToken.None))).Message);
    }

    [Fact]
    public void Addresses()
    {
        Assert.True(McpHttp.ValidUrl("https://mcp.notion.com/mcp"));
        Assert.True(McpHttp.ValidUrl("http://localhost:3000/mcp"));
        Assert.False(McpHttp.ValidUrl("http://example.com/mcp"));
        Assert.False(McpHttp.ValidUrl("file:///c:/x"));
        Assert.Equal("https://a.b/meta", McpAuth.Param("Bearer realm=\"x\", resource_metadata=\"https://a.b/meta\", scope=\"a b\"", "resource_metadata"));
        Assert.Equal("a b", McpAuth.Param("Bearer realm=\"x\", scope=\"a b\"", "scope"));
        Assert.Equal(new[] { "https://a.b/.well-known/oauth-authorization-server/t", "https://a.b/.well-known/openid-configuration/t", "https://a.b/t/.well-known/openid-configuration" }, McpAuth.IssuerUrls("https://a.b/t/"));
        Assert.True(McpAuth.SameResource("https://a.b", "https://a.b/mcp"));
        Assert.False(McpAuth.SameResource("https://a.b/mc", "https://a.b/mcp"));
    }
}
