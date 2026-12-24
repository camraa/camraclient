using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;

namespace CamraClient.Tests;

/// <summary>
/// Conversation sync (Sync.cs) against an in-memory copy of the camra.fr sync routes (docs/SITE_INTEGRATION.md §6).
/// The two cases that lost data or hammered the Pi before v0.11.1.
/// </summary>
[Collection("settings")] // shares Store.Instance.Settings with RemoteCallsTests
public class SyncTests : IDisposable
{
    sealed class Row { public long Rev, UpdatedAt; public bool Deleted; public JsonNode? Data; }

    readonly HttpListener _http = new();
    readonly string _account = "acc-" + Guid.NewGuid().ToString("N")[..8];
    readonly Dictionary<string, Row> _rows = new();
    long _rev;
    public int Puts;
    public int Allowed = int.MaxValue; // answer 429 to the uploads after this many
    public bool Full; // answer 413 to every upload (account storage full)

    public SyncTests()
    {
        var l = new TcpListener(IPAddress.Loopback, 0); l.Start();
        var port = ((IPEndPoint)l.LocalEndpoint).Port; l.Stop();
        var site = $"http://127.0.0.1:{port}";
        _http.Prefixes.Add(site + "/");
        _http.Start();
        Environment.SetEnvironmentVariable("CAMRA_SITE_URL", site);
        Environment.SetEnvironmentVariable("CAMRA_API_KEY", "test-key");
        _ = Task.Run(Serve);
    }

    public void Dispose()
    {
        try { _http.Stop(); } catch { }
        Environment.SetEnvironmentVariable("CAMRA_SITE_URL", null);
        Environment.SetEnvironmentVariable("CAMRA_API_KEY", null);
    }

    async Task Serve()
    {
        while (_http.IsListening)
        {
            HttpListenerContext ctx;
            try { ctx = await _http.GetContextAsync(); } catch { return; }
            JsonNode? body = null;
            if (ctx.Request.HasEntityBody) using (var r = new StreamReader(ctx.Request.InputStream)) body = JsonNode.Parse(await r.ReadToEndAsync());
            var (code, json) = Route(ctx.Request.HttpMethod, ctx.Request.Url!, body);
            var bytes = Encoding.UTF8.GetBytes(json.ToJsonString());
            ctx.Response.StatusCode = code;
            ctx.Response.ContentType = "application/json";
            await ctx.Response.OutputStream.WriteAsync(bytes);
            ctx.Response.Close();
        }
    }

    (int, JsonNode) Route(string method, Uri url, JsonNode? body)
    {
        lock (_rows)
        {
            var path = url.AbsolutePath;
            if (path == "/api/app/sync/status")
                return (200, new JsonObject { ["account"] = _account, ["total"] = _rows.Values.Count(r => !r.Deleted), ["rev"] = _rev });
            if (path == "/api/app/sync/changes")
            {
                var since = long.Parse(System.Web.HttpUtility.ParseQueryString(url.Query)["since"] ?? "0");
                var items = _rows.Where(kv => kv.Value.Rev > since).OrderBy(kv => kv.Value.Rev).Select(kv => (JsonNode)new JsonObject
                {
                    ["id"] = kv.Key, ["rev"] = kv.Value.Rev, ["updated_at"] = kv.Value.UpdatedAt, ["deleted"] = kv.Value.Deleted,
                }).ToArray();
                return (200, new JsonObject { ["items"] = new JsonArray(items), ["rev"] = items.Length > 0 ? (long)items[^1]!["rev"]! : since, ["more"] = false, ["total"] = _rows.Count });
            }
            const string prefix = "/api/app/sync/sessions/";
            if (!path.StartsWith(prefix)) return (404, new JsonObject { ["error"] = "not found" });
            var id = path[prefix.Length..];
            if (method == "GET")
                return _rows.TryGetValue(id, out var g) && !g.Deleted
                    ? (200, new JsonObject { ["id"] = id, ["updated_at"] = g.UpdatedAt, ["rev"] = g.Rev, ["data"] = g.Data!.DeepClone() })
                    : (404, new JsonObject { ["error"] = "not found" });
            if (method == "PUT")
            {
                Puts++;
                if (Allowed-- <= 0) return (429, new JsonObject { ["error"] = "Trop de requêtes" });
                if (Full) return (413, new JsonObject { ["error"] = "Espace de synchronisation plein (200 Mo) : supprime d'anciennes conversations." });
                var upd = (long)body!["updated_at"]!;
                if (_rows.TryGetValue(id, out var cur) && cur.UpdatedAt > upd) return (200, new JsonObject { ["ok"] = true, ["stored"] = false, ["rev"] = cur.Rev, ["deleted"] = cur.Deleted });
                _rows[id] = new Row { Rev = ++_rev, UpdatedAt = upd, Data = body["data"]!.DeepClone() };
                return (200, new JsonObject { ["ok"] = true, ["stored"] = true, ["rev"] = _rev });
            }
            return (405, new JsonObject { ["error"] = "method" });
        }
    }

    /// <summary>A change made on the phone / website, newer than the copy on the PC.</summary>
    void EditOnTheWeb(string id, string text)
    {
        lock (_rows)
        {
            var row = _rows[id];
            var data = row.Data!.DeepClone();
            data["messages"]!.AsArray().Add(new JsonObject { ["role"] = "user", ["content"] = text });
            row.UpdatedAt += 1;
            data["updatedAt"] = row.UpdatedAt;
            row.Data = data;
            row.Rev = ++_rev;
        }
    }

    static Session NewConversation(string text)
    {
        var s = Store.Instance.CreateSession("");
        s.Messages.Add(new JsonObject { ["role"] = "user", ["content"] = text });
        Store.Instance.SaveSession(s);
        return s;
    }

    static int Copies(string text) => Store.Instance.SessionIds().Count(id => Has(Store.Instance.Peek(id), text));

    [Fact]
    public async Task Pinning_on_the_pc_while_the_phone_adds_a_message_keeps_one_conversation()
    {
        var sync = new SyncService((_, _) => { }, _ => false, autoRun: false);
        var text = "épingle " + Guid.NewGuid();
        var s = NewConversation(text);
        await sync.Run(true);
        EditOnTheWeb(s.Id, "du téléphone");
        await Task.Delay(20);
        s.Pinned = true;
        s.Title = "Renommée";
        Store.Instance.SaveSession(s);
        await sync.Run(true);

        Assert.Equal(1, Copies(text));
        var here = Store.Instance.Peek(s.Id)!;
        Assert.True(here.Pinned);
        Assert.Equal("Renommée", here.Title);
        Assert.True(Has(here, "du téléphone"));
        var there = _rows[s.Id].Data!;
        Assert.True(there["pinned"]!.GetValue<bool>());
        Assert.Equal(2, there["messages"]!.AsArray().Count);
    }

    [Fact]
    public async Task Pinning_on_the_phone_while_the_pc_adds_a_message_keeps_one_conversation()
    {
        var sync = new SyncService((_, _) => { }, _ => false, autoRun: false);
        var text = "épingle " + Guid.NewGuid();
        var s = NewConversation(text);
        await sync.Run(true);
        lock (_rows)
        {
            var row = _rows[s.Id];
            row.Data!["pinned"] = true;
            row.UpdatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + 5;
            row.Rev = ++_rev;
        }
        await Task.Delay(20);
        s.Messages.Add(new JsonObject { ["role"] = "user", ["content"] = "du PC" });
        Store.Instance.SaveSession(s);
        await sync.Run(true);

        Assert.Equal(1, Copies(text));
        Assert.True(Store.Instance.Peek(s.Id)!.Pinned);
        Assert.Equal(2, _rows[s.Id].Data!["messages"]!.AsArray().Count);
    }

    [Fact]
    public async Task Reading_a_conversation_does_not_send_it_again()
    {
        var sync = new SyncService((_, _) => { }, _ => false, autoRun: false);
        var s = NewConversation("lue");
        await sync.Run(true);
        var (puts, date) = (Puts, s.UpdatedAt);
        await Task.Delay(20);
        s.Unread = false;
        Store.Instance.SaveSession(s, touch: false);
        await sync.Run(true);
        Assert.Equal((puts, date), (Puts, s.UpdatedAt));
    }

    static bool Has(Session? s, string text) => s != null && s.Messages.Any(m => m?["content"]?.ToString() == text);

    [Fact]
    public async Task A_conversation_busy_during_a_pass_keeps_both_the_web_and_the_pc_messages()
    {
        var running = new HashSet<string>();
        var sync = new SyncService((_, _) => { }, id => running.Contains(id), autoRun: false);
        var s = NewConversation("début");
        await sync.Run(true);
        Assert.True(_rows.ContainsKey(s.Id));

        // the agent works on it on the PC while a message is added from the phone
        running.Add(s.Id);
        EditOnTheWeb(s.Id, "depuis le téléphone");
        await Task.Delay(20);
        s.Messages.Add(new JsonObject { ["role"] = "user", ["content"] = "depuis le PC" });
        Store.Instance.SaveSession(s);
        await sync.Run(true); // the busy conversation is skipped (pull and push)

        running.Clear();
        await sync.Run(true); // the skipped change must come back, and nothing may be overwritten

        Assert.True(Has(Store.Instance.Peek(s.Id), "depuis le PC"));
        var copies = Store.Instance.SessionIds().Select(Store.Instance.Peek).Where(x => x != null && x.Id != s.Id && Has(x, "depuis le téléphone")).ToList();
        Assert.Single(copies);
        lock (_rows) Assert.Contains(_rows[s.Id].Data!["messages"]!.AsArray(), m => m?["content"]?.ToString() == "depuis le PC");
    }

    [Fact]
    public async Task A_full_account_is_not_sent_the_same_conversation_every_pass()
    {
        var sync = new SyncService((_, _) => { }, _ => false, autoRun: false);
        NewConversation("gros fichier");
        Full = true;
        var first = await sync.Run(false);
        var afterFirst = Puts;
        await sync.Run(false);
        await sync.Run(false);
        Assert.Equal(1, afterFirst);
        Assert.Equal(afterFirst, Puts);
        Assert.Contains("200 Mo", first["error"]!.ToString());

        // a manual "Synchroniser" tries again
        Full = false;
        await sync.Run(true);
        Assert.True(Puts > afterFirst);
    }

    [Fact]
    public async Task A_conversation_started_on_the_web_is_fetched_before_this_pc_continues_it()
    {
        var sync = new SyncService((_, _) => { }, _ => false, autoRun: false);
        var id = Guid.NewGuid().ToString("N")[..12];
        lock (_rows) _rows[id] = new Row { Rev = ++_rev, UpdatedAt = 1000, Data = new JsonObject {
            ["id"] = id, ["mode"] = "chat", ["messages"] = new JsonArray(new JsonObject { ["role"] = "user", ["content"] = "depuis le téléphone" }) } };

        var s = await sync.Fetch(id);
        Assert.True(Has(s, "depuis le téléphone"));
        Assert.Equal("chat", s!.Mode);
        Assert.Same(s, Store.Instance.GetSession(id));

        s.Messages.Add(new JsonObject { ["role"] = "user", ["content"] = "depuis le PC" });
        Store.Instance.SaveSession(s);
        await sync.Run(true);
        lock (_rows) Assert.Equal(2, _rows[id].Data!["messages"]!.AsArray().Count); // the web messages are still there

        Assert.Null(await sync.Fetch("inconnue1234")); // really new
        _http.Stop();
        await Assert.ThrowsAnyAsync<Exception>(() => sync.Fetch("inconnue5678")); // unknown, not new
    }

    [Fact]
    public async Task A_deleted_conversation_does_not_come_back_when_its_answer_ends()
    {
        var sync = new SyncService((_, _) => { }, _ => false, autoRun: false);
        var s = NewConversation("à supprimer");
        Store.Instance.DeleteSession(s.Id);
        sync.MarkDeleted(s.Id);
        Store.Instance.SaveSession(s); // the end of the answer that was stopped
        await sync.Run(true);
        Assert.Null(Store.Instance.GetSession(s.Id));
        lock (_rows) Assert.False(_rows.ContainsKey(s.Id));
    }

    [Fact]
    public async Task A_big_import_goes_on_at_the_next_pass_without_an_error()
    {
        var sync = new SyncService((_, _) => { }, _ => false, autoRun: false);
        await sync.Run(true); // the conversations of the other tests
        var ids = Enumerable.Range(0, 3).Select(_ => ImportTests.NewId()).ToList();
        foreach (var id in ids) Import.Add("chatgpt", ImportTests.One(id));
        Allowed = 1;
        var first = await sync.Run(false);
        Assert.Equal("", first["error"]?.ToString() ?? "");
        lock (_rows) Assert.Single(ids, _rows.ContainsKey);
        Allowed = int.MaxValue;
        await sync.Run(false);
        lock (_rows) Assert.All(ids, id => Assert.True(_rows.ContainsKey(id)));
    }

    [Fact]
    public async Task A_conversation_deleted_then_imported_again_comes_back_on_the_account()
    {
        var sync = new SyncService((_, _) => { }, _ => false, autoRun: false);
        var id = ImportTests.NewId();
        Import.Add("claude", ImportTests.One(id));
        await sync.Run(true);
        lock (_rows) _rows[id] = new Row { Rev = ++_rev, UpdatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - 1, Deleted = true };
        await sync.Run(true);
        Assert.Null(Store.Instance.Peek(id));

        Import.Add("claude", ImportTests.One(id));
        await sync.Run(true); // refused by the account: older than the deletion
        await sync.Run(true);
        Assert.NotNull(Store.Instance.Peek(id));
        lock (_rows) Assert.False(_rows[id].Deleted);
    }

    [Fact]
    public async Task Conversations_imported_on_the_web_do_not_arrive_as_unread()
    {
        var sync = new SyncService((_, _) => { }, _ => false, autoRun: false);
        await sync.Run(true);
        var id = ImportTests.NewId();
        var data = ImportTests.One(id)[0]!.DeepClone();
        foreach (var m in data["messages"]!.AsArray()) m!["via"] = "claude";
        lock (_rows) _rows[id] = new Row { Rev = ++_rev, UpdatedAt = 1_700_000_000_000, Data = data };
        await sync.Run(true);
        Assert.False(Store.Instance.Peek(id)!.Unread);
    }
}
