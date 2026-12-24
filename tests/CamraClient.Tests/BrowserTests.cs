using System.Text.Json.Nodes;

namespace CamraClient.Tests;

/// <summary>Rules of the agent's browser that need no page (Browser.cs). With real pages: BrowserPageTests.cs.</summary>
[Collection("settings")]
public class BrowserTests
{
    static Session Agent(params JsonObject[] messages)
    {
        var s = new Session { Id = Guid.NewGuid().ToString("N"), Mode = "agent" };
        foreach (var m in messages) s.Messages.Add(m);
        return s;
    }

    static string[] Offered(Session s) { var d = new JsonArray(); Browser.AddTools(d, s); return d.Select(x => x!["function"]!["name"]!.ToString()).ToArray(); }

    [Fact]
    public void Offered_only_when_switched_on_and_when_someone_can_answer()
    {
        var st = Store.Instance.Settings;
        Assert.False(new Settings().BrowserControl);
        try
        {
            st.BrowserControl = false;
            Assert.Empty(Offered(Agent()));
            Assert.Equal("", Browser.Prompt(Agent()));
            st.BrowserControl = true;
            var names = Offered(Agent());
            if (!Browser.Available) { Assert.Empty(names); return; } // macOS, Linux
            Assert.Equal(new[] { "browser_open", "browser_read", "browser_click", "browser_type" }, names);
            Assert.All(names, n => Assert.True(Browser.Handles(n)));
            Assert.Empty(Offered(new Session { Mode = "chat" }));
            Assert.Empty(Offered(new Session { Mode = "plan" }));
            Assert.Empty(Offered(new Session { Mode = "agent", AutoApprove = true })); // scheduled task running on its own
            Assert.DoesNotContain(Tools.SubAgentDefinitions(), d => Browser.Handles(d!["function"]!["name"]!.ToString()));
        }
        finally { st.BrowserControl = false; }
    }

    [Theory]
    [InlineData("example.com", "https://example.com/")]
    [InlineData("localhost:3000/a", "http://localhost:3000/a")]
    [InlineData("127.0.0.1:8080", "http://127.0.0.1:8080/")]
    [InlineData(" https://example.com/a?b=1 ", "https://example.com/a?b=1")]
    public void Web_addresses_are_accepted(string url, string expected) => Assert.Equal(expected, Browser.Check(url).Uri!.AbsoluteUri);

    [Theory]
    [InlineData("file:///C:/Users/a/.ssh/id_rsa")]
    [InlineData("javascript:alert(1)")]
    [InlineData("data:text/html,<b>x")]
    [InlineData("edge://settings")]
    [InlineData("chrome-extension://abc/x.html")]
    [InlineData("view-source:https://example.com")]
    [InlineData("https://google.com@evil.test/")]
    [InlineData("C:\\Users\\a")]
    [InlineData("")]
    public void Everything_else_is_refused(string url) => Assert.Null(Browser.Check(url).Uri);

    [Fact]
    public void A_host_is_exact()
    {
        Assert.Equal("example.com", Browser.HostOf("https://EXAMPLE.com:443/a"));
        Assert.Equal("example.com:8443", Browser.HostOf("https://example.com:8443/a"));
        Assert.NotEqual(Browser.HostOf("https://github.io"), Browser.HostOf("https://evil.github.io"));
        Assert.StartsWith("xn--", Browser.HostOf("https://аpple.com")); // a Cyrillic "а": the look-alike shows
        Assert.True(Browser.IsLocal("http://localhost:3000"));
        Assert.True(Browser.IsLocal("http://[::1]:3000"));
        Assert.False(Browser.IsLocal("http://localhost.evil.test"));
        Assert.False(Browser.IsLocal("http://192.168.1.1"));
    }

    static JsonObject Info(string label, string kind = "bouton") => new() { ["kind"] = kind, ["label"] = label, ["words"] = label };

    [Theory]
    [InlineData("Payer 20 €")]
    [InlineData("Buy now")]
    [InlineData("Supprimer le compte")]
    [InlineData("Jetzt kaufen")]
    [InlineData("立即购买")]
    [InlineData("Оплатить")]
    [InlineData("btn-delete")]
    public void Paying_sending_and_deleting_are_sensitive(string label) => Assert.True(Browser.IsSensitive(Info(label), false));

    [Theory]
    [InlineData("Suivant")]
    [InlineData("Voir le panier")]
    [InlineData("Display")]
    [InlineData("Postal code")]
    public void Ordinary_buttons_are_not(string label) => Assert.False(Browser.IsSensitive(Info(label), false));

    [Fact]
    public void Forms_and_long_links()
    {
        Assert.False(Browser.IsSensitive(Info("How to buy a second-hand laptop without regrets", "lien"), false));
        Assert.True(Browser.IsSensitive(Info("Delete", "lien"), false));
        var ok = Info("OK"); ok["submits"] = true; ok["post"] = true;
        Assert.True(Browser.IsSensitive(ok, false));
        var search = Info("Rechercher"); search["submits"] = true; search["post"] = false;
        Assert.False(Browser.IsSensitive(search, false));
        var comment = Info("Commentaire", "champ"); comment["formWords"] = "Publier";
        Assert.False(Browser.IsSensitive(comment, false)); // writing the text
        Assert.True(Browser.IsSensitive(comment, true));   // pressing Enter
    }

    [Fact]
    public void A_public_page_marks_the_conversation_for_good()
    {
        Assert.False(Browser.Tainted(Agent(new JsonObject { ["role"] = "tool", ["name"] = "browser_open", ["content"] = "local" })));
        Assert.True(Browser.Tainted(Agent(new JsonObject { ["role"] = "tool", ["name"] = "browser_open", ["site"] = "example.com" }, new JsonObject { ["role"] = "user", ["content"] = "ok" })));
    }

    [Fact]
    public void After_a_public_page_automatic_acceptance_no_longer_covers_the_pc()
    {
        var st = Store.Instance.Settings;
        var before = st.AutoAccept;
        var clean = Agent();
        var read = Agent(new JsonObject { ["role"] = "tool", ["name"] = "browser_open", ["site"] = "example.com" });
        bool Ask(Session s, string tool, bool remote = false, bool always = false) => CamraClient.Agent.MustAsk(s, tool, remote, always);
        try
        {
            st.AutoAccept = true;
            foreach (var tool in new[] { "run_command", "write_file", "edit_file", "mcp__x__y" })
            {
                Assert.False(Ask(clean, tool));
                Assert.True(Ask(read, tool));
            }
            foreach (var tool in new[] { "web_fetch", "remember" })
            {
                Assert.False(Ask(clean, tool));
                Assert.True(Ask(read, tool));
                Assert.False(Ask(read, tool, always: true));
            }
            Assert.False(Ask(read, "read_file"));
            st.AutoAccept = false;
            Assert.True(Ask(clean, "run_command"));
            Assert.False(Ask(clean, "remember"));
            Assert.False(Ask(clean, "write_file", always: true));
            Assert.True(Ask(clean, "write_file", remote: true, always: true));
            Assert.True(Ask(clean, "web_fetch", remote: true));
        }
        finally { st.AutoAccept = before; }
    }

    [Fact]
    public void Writing_in_an_online_service_is_always_asked()
    {
        var st = Store.Instance.Settings;
        var before = st.AutoAccept;
        var clean = Agent();
        var read = Agent(new JsonObject { ["role"] = "tool", ["name"] = "mcp__notion__search", ["site"] = "mcp.notion.com" });
        bool Ask(Session s, string tool, Mcp.Service? to, bool always = false) => CamraClient.Agent.MustAsk(s, tool, false, always, to);
        Mcp.Service reads = new("mcp.notion.com", true), writes = new("mcp.notion.com", false), other = new("mcp.slack.com", true);
        try
        {
            st.AutoAccept = true;
            Assert.False(Ask(clean, "mcp__notion__search", reads));
            Assert.True(Ask(clean, "mcp__notion__update", writes));
            Assert.False(Ask(clean, "mcp__notion__update", writes, always: true));
            Assert.False(Ask(read, "mcp__notion__search", reads));  // more of the same service
            Assert.True(Ask(read, "mcp__slack__search", other));    // what was read could leave for another one
            Assert.True(Ask(read, "run_command", null));
            st.AutoAccept = false;
            Assert.True(Ask(clean, "mcp__notion__search", reads));
        }
        finally { st.AutoAccept = before; }
    }

    [Fact]
    public void Long_pages_are_split_without_losing_text()
    {
        var text = string.Join("\n", Enumerable.Range(0, 5000).Select(i => "ligne " + i));
        var parts = Browser.Split(text);
        Assert.True(parts.Count > 3);
        Assert.All(parts, p => Assert.True(p.Length <= 12000));
        Assert.Equal(text, string.Join("\n", parts));
        Assert.Equal(30000, Browser.Split(new string('x', 30000)).Sum(p => p.Length));
    }
}
