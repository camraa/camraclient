using System.Text.Json.Nodes;

namespace CamraClient.Tests;

/// <summary>Private conversations stay in memory (Store, RemoteCalls, Agent), and the writing style reaches the model (Styles).</summary>
[Collection("settings")]
public class PrivateAndStylesTests
{
    sealed class Host : IAgentHost
    {
        public void Emit(string ev, JsonNode? data) { }
        public void SyncSoon() { }
    }

    // by name, as Store writes a conversation: other tests hold files of this folder open meanwhile
    static bool OnDisk(string id) => Directory.GetFiles(TestSetup.DataDir, "*" + id + "*", SearchOption.AllDirectories).Length > 0;

    [Fact]
    public void A_private_conversation_is_never_written()
    {
        var store = Store.Instance;
        var normal = store.CreateSession(TestSetup.DataDir);
        Assert.True(OnDisk(normal.Id));
        store.DeleteSession(normal.Id);
        var s = store.CreateSession(TestSetup.DataDir, secret: true);
        Assert.Equal(("chat", ""), (s.Mode, s.Cwd));
        s.Messages.Add(new JsonObject { ["role"] = "user", ["content"] = "secret" });
        store.SaveSession(s);
        var copy = Rewind.Branch(s, 1, false);
        Assert.True(copy.Private);
        Assert.Equal(s.Title, copy.Title);
        foreach (var x in new[] { s, copy })
        {
            Assert.Same(x, store.GetSession(x.Id));
            Assert.False(OnDisk(x.Id));
            Assert.DoesNotContain(x.Id, store.SessionIds());
            Assert.DoesNotContain(store.ListSessions(), o => (string?)o["id"] == x.Id);
            store.DeleteSession(x.Id);
            Assert.Null(store.GetSession(x.Id));
        }
    }

    [Fact]
    public void A_private_conversation_is_not_shown_on_the_web()
    {
        var sync = Store.Instance.Settings.SyncEnabled;
        Store.Instance.Settings.SyncEnabled = true;
        try
        {
            Assert.True(RemoteCalls.Visible(new Session { Mode = "chat" }));
            var s = Store.Instance.CreateSession(null, secret: true);
            Assert.False(RemoteCalls.Visible(s));
            Assert.False(RemoteService.Forwarded(new JsonObject { ["sessionId"] = s.Id }));
            Store.Instance.DeleteSession(s.Id);
        }
        finally { Store.Instance.Settings.SyncEnabled = sync; }
    }

    [Fact]
    public async Task A_private_conversation_has_no_memory()
    {
        AccountAi.Load(JsonNode.Parse("""{"memory":true,"auto_skills":false,"items":[{"id":7,"content":"Code en C++"}]}"""), null);
        try
        {
            var agent = new Agent(new Host());
            Session s = new() { Mode = "chat" }, secret = new() { Mode = "chat", Private = true };
            static string Names(JsonObject p) => string.Join(",", (p["tools"] as JsonArray ?? new()).Select(d => d!["function"]!["name"]));
            Assert.Contains("Code en C++", agent.SystemPrompt(s));
            Assert.DoesNotContain("Code en C++", agent.SystemPrompt(secret));
            Assert.Equal("remember,forget", Names(agent.Payload(s, new(), true)));
            Assert.Equal("", Names(agent.Payload(secret, new(), true)));
            Assert.StartsWith("Refusé", await Tools.Execute("remember", new JsonObject { ["content"] = "x" }, secret, CancellationToken.None));
        }
        finally { AccountAi.Load(JsonNode.Parse("""{"memory":false,"auto_skills":true,"items":[]}"""), null); }
    }

    [Fact]
    public void The_style_is_added_to_the_instructions()
    {
        Styles.Load(JsonNode.Parse("""{"presets":[{"id":"concise","text":"Va à l'essentiel."}],"mine":[{"id":"u3","name":"Moi","text":"Tutoie."}]}"""));
        var agent = new Agent(new Host());
        Assert.Contains("Va à l'essentiel.", agent.SystemPrompt(new Session { Mode = "chat", Style = "concise" }));
        Assert.Contains("Tutoie.", agent.SystemPrompt(new Session { Mode = "agent", Style = "u3" }));
        Assert.Equal("", Styles.Prompt(new Session()));
        Assert.Equal("", Styles.Prompt(new Session { Style = "u99" })); // deleted since
        Styles.Load(new JsonObject());
    }

    [Theory]
    [InlineData("", true)]
    [InlineData("formal", true)]
    [InlineData("u12", true)]
    [InlineData("u0", false)]
    [InlineData("other", false)]
    [InlineData("u1\n", false)]
    public void Only_known_style_ids_are_kept(string id, bool ok) => Assert.Equal(ok, Styles.Valid(id));
}
