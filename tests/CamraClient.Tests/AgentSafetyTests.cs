using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;

namespace CamraClient.Tests;

/// <summary>What the agent asks before acting, what leaves for camra.fr, and what is kept of a cut answer.</summary>
[Collection("settings")]
public class AgentSafetyTests
{
    static Settings St => Store.Instance.Settings;

    [Theory]
    [InlineData("agent")]
    [InlineData("plan")]
    public void Opening_a_page_waits_for_the_user_unless_the_site_is_allowed(string mode)
    {
        var s = new Session { Mode = mode };
        Assert.True(Agent.MustAsk(s, "web_fetch", remote: false, always: false));
        Assert.False(Agent.MustAsk(s, "web_fetch", remote: false, always: true));
        Assert.True(Agent.MustAsk(s, "web_fetch", remote: true, always: true));
        Assert.False(Agent.MustAsk(s, "read_file", remote: false, always: false));
    }

    [Fact]
    public void The_users_standing_choices_still_apply()
    {
        Assert.False(Agent.MustAsk(new Session { Mode = "agent", AutoApprove = true }, "web_fetch", false, false));
        Assert.True(Agent.MustAsk(new Session { Mode = "agent", AutoApprove = true }, "write_file", true, false));
        Assert.True(Agent.MustAsk(new Session { Mode = "agent" }, "write_file", false, false));
        St.AutoAccept = true;
        try { Assert.False(Agent.MustAsk(new Session { Mode = "agent" }, "web_fetch", false, false)); }
        finally { St.AutoAccept = false; }
    }

    [Theory]
    [InlineData("https://www.Camra.fr/guide?x=1", "camra.fr")]
    [InlineData("https://camra.fr@evil.example/x", "evil.example")]
    [InlineData("https://camra.fr.evil.example/", "camra.fr.evil.example")]
    [InlineData("http://localhost:3000/", "localhost:3000")]
    [InlineData("file:///C:/secret.txt", "")]
    [InlineData("camra.fr", "")]
    public void The_site_is_the_one_that_gets_the_request(string url, string site) => Assert.Equal(site, Features.Site(url));

    /// <summary>A server that answers <paramref name="answer"/>(path) and keeps the paths it was asked for.</summary>
    static (int Port, List<string> Paths, TcpListener Listener) Serve(Func<string, string> answer)
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var paths = new List<string>();
        _ = Task.Run(async () =>
        {
            while (true)
            {
                using var c = await l.AcceptTcpClientAsync();
                var stream = c.GetStream();
                var buf = new byte[8192];
                var path = Encoding.ASCII.GetString(buf, 0, await stream.ReadAsync(buf)).Split(' ')[1];
                lock (paths) paths.Add(path);
                await stream.WriteAsync(Encoding.UTF8.GetBytes(answer(path)));
            }
        });
        return (((IPEndPoint)l.LocalEndpoint).Port, paths, l);
    }

    static string Ok(string body) => $"HTTP/1.1 200 OK\r\nContent-Type: text/plain\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n{body}";
    static string To(string url) => $"HTTP/1.1 302 Found\r\nLocation: {url}\r\nContent-Length: 0\r\nConnection: close\r\n\r\n";

    [Fact]
    public async Task A_redirect_is_followed_on_the_same_site_only()
    {
        var other = Serve(_ => Ok("other site"));
        var first = Serve(p => p == "/in" ? To("/page") : p == "/out" ? To($"http://127.0.0.1:{other.Port}/leak") : Ok("same site"));
        try
        {
            Assert.Contains("same site", await Features.WebFetch($"http://127.0.0.1:{first.Port}/in", CancellationToken.None));
            var r = await Features.WebFetch($"http://127.0.0.1:{first.Port}/out", CancellationToken.None);
            Assert.Contains($"http://127.0.0.1:{other.Port}/leak", r); // the agent gets the address and has to ask for it
            Assert.Empty(other.Paths);
        }
        finally { first.Listener.Stop(); other.Listener.Stop(); }
    }

    [Fact]
    public void Clearing_a_conversation_forgets_its_summaries_and_its_file_changes()
    {
        var f = Path.Combine(TestSetup.DataDir, "clear-" + Guid.NewGuid().ToString("N")[..6] + ".txt");
        File.WriteAllText(f, "avant");
        var s = new Session { Summary = "vieux", SummaryUpTo = 1, PrepSummary = "vieux aussi", PrepUpTo = 2, PrepBase = 1 };
        s.Messages.Add(new JsonObject { ["role"] = "user", ["content"] = "un" });
        s.Messages.Add(new JsonObject { ["role"] = "assistant", ["content"] = "" });
        Changes.Record(s, f, "write_file");
        File.WriteAllText(f, "après");

        Rewind.Clear(s);
        Assert.Empty(s.Messages);
        Assert.Equal(("", 0, "", 0, -1), (s.Summary, s.SummaryUpTo, s.PrepSummary, s.PrepUpTo, s.PrepBase));

        s.Messages.Add(new JsonObject { ["role"] = "user", ["content"] = "nouvelle" });
        Assert.Equal(0, Rewind.To(s, 0, restoreFiles: true)["restored"]!.GetValue<int>());
        Assert.Equal("après", File.ReadAllText(f));
    }

    [Fact]
    public void A_cut_answer_is_kept_and_marked()
    {
        var m = Agent.CutAnswer("Voici le dé", "je réfléchis", "camra-gpt")!;
        Assert.Equal("Voici le dé", (string)m["content"]!);
        Assert.True((bool)m["interrupted"]!);
        Assert.Equal("je réfléchis", (string)m["reasoning"]!);
        Assert.Null(Agent.CutAnswer(" \n", "je réfléchis", "camra-gpt")); // an empty answer would be refused by the model
    }

    [Fact]
    public void Only_the_conversations_of_the_remote_folder_go_to_the_web()
    {
        var root = Directory.CreateDirectory(Path.Combine(TestSetup.DataDir, "remote-" + Guid.NewGuid().ToString("N")[..6])).FullName;
        var elsewhere = Directory.CreateDirectory(root + "-other").FullName;
        var (folder, sync) = (St.RemoteFolder, St.SyncEnabled);
        Session Make(string mode, string cwd) { var s = new Session { Mode = mode, Cwd = cwd }; Store.Instance.ImportSession(s); return s; }
        static JsonObject Ev(Session s) => new() { ["sessionId"] = s.Id };
        try
        {
            St.RemoteFolder = root;
            St.SyncEnabled = false;
            var chat = Make("chat", elsewhere);
            Assert.True(RemoteService.Forwarded(Ev(Make("agent", root))));
            Assert.False(RemoteService.Forwarded(Ev(Make("agent", elsewhere))));
            Assert.False(RemoteService.Forwarded(Store.Summary(Make("agent", elsewhere)))); // session.updated: "id"
            Assert.False(RemoteService.Forwarded(Ev(chat)));
            Assert.False(RemoteService.Forwarded(Ev(new Session())));                          // unknown here
            St.SyncEnabled = true;
            Assert.True(RemoteService.Forwarded(Ev(chat)));                                    // the account already sees it
        }
        finally { St.RemoteFolder = folder; St.SyncEnabled = sync; }
    }
}
