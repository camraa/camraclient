using System.Text.Json.Nodes;

namespace CamraClient.Tests;

public class RewindTests
{
    readonly string _dir = Directory.CreateDirectory(Path.Combine(TestSetup.DataDir, "proj-" + Guid.NewGuid().ToString("N")[..6])).FullName;

    static JsonObject User(string text) => new() { ["role"] = "user", ["content"] = text };
    static JsonObject Assistant(string text, string? tool = null) => tool == null
        ? new JsonObject { ["role"] = "assistant", ["content"] = text }
        : new JsonObject { ["role"] = "assistant", ["content"] = text, ["tool_calls"] = new JsonArray(new JsonObject { ["id"] = "c" + Guid.NewGuid().ToString("N")[..4], ["type"] = "function", ["function"] = new JsonObject { ["name"] = tool, ["arguments"] = "{}" } }) };

    // what the agent does: snapshot (Changes.Record) then write, inside the assistant turn
    static void AgentWrites(Session s, string path, string text)
    {
        Changes.Record(s, path, "write_file");
        File.WriteAllText(path, text);
    }

    [Fact]
    public void Rewind_cuts_the_conversation_and_restores_the_files_changed_since()
    {
        var s = new Session();
        var a = Path.Combine(_dir, "a.txt");
        var b = Path.Combine(_dir, "b.txt");
        File.WriteAllText(a, "original");

        s.Messages.Add(User("première demande"));                // 0
        s.Messages.Add(Assistant("", "write_file"));             // 1
        AgentWrites(s, a, "tour 1");
        s.Messages.Add(Assistant("fait"));                        // 2
        s.Messages.Add(User("deuxième demande"));                 // 3
        s.Messages.Add(Assistant("", "write_file"));             // 4
        AgentWrites(s, a, "tour 2");
        AgentWrites(s, b, "nouveau fichier");
        s.Messages.Add(Assistant("", "run_command"));            // 5
        s.Messages.Add(Assistant("fini"));                        // 6

        var info = Rewind.Info(s, 3);
        Assert.Equal(4, info["messages"]!.GetValue<int>());
        Assert.Equal(2, info["fileCount"]!.GetValue<int>());
        Assert.Equal(1, info["commands"]!.GetValue<int>());

        var r = Rewind.To(s, 3, restoreFiles: true);
        Assert.Equal("deuxième demande", r["content"]!.ToString());
        Assert.Equal(2, r["restored"]!.GetValue<int>());
        Assert.Equal(3, s.Messages.Count);
        Assert.Equal("tour 1", File.ReadAllText(a));              // back to the state before message 3
        Assert.False(File.Exists(b));                             // created after it: removed
        Assert.Equal(1, Rewind.Info(s, 0)["fileCount"]!.GetValue<int>());       // only the first turn's change is left
    }

    [Fact]
    public void Rewind_without_restoring_keeps_the_files_and_a_later_rewind_does_not_touch_them()
    {
        var s = new Session();
        var f = Path.Combine(_dir, "f.txt");
        File.WriteAllText(f, "v0");
        s.Messages.Add(User("un"));                               // 0
        s.Messages.Add(Assistant("", "write_file"));             // 1
        AgentWrites(s, f, "v1");
        s.Messages.Add(User("deux"));                             // 2
        s.Messages.Add(Assistant("", "write_file"));             // 3
        AgentWrites(s, f, "v2");

        Rewind.To(s, 2, restoreFiles: false);
        Assert.Equal("v2", File.ReadAllText(f));                  // kept as asked
        Assert.Equal(2, s.Messages.Count);

        // the conversation goes on from message 2, then the user goes back to message 0
        s.Messages.Add(User("deux bis"));                         // 2
        s.Messages.Add(Assistant("", "write_file"));             // 3
        AgentWrites(s, f, "v3");
        var r = Rewind.To(s, 0, restoreFiles: true);
        Assert.Equal(1, r["restored"]!.GetValue<int>());          // one file (restored twice, counted once)
        Assert.Equal("v0", File.ReadAllText(f));                  // latest first: v3 → v2 (snapshot) … → v0
        Assert.Empty(s.Messages);
    }

    [Fact]
    public void Only_messages_the_user_sent_can_be_rewound_to()
    {
        var s = new Session();
        s.Messages.Add(User("un"));
        s.Messages.Add(Assistant("réponse"));
        s.Messages.Add(new JsonObject { ["role"] = "user", ["shell"] = "dir", ["shellOutput"] = "" });
        Assert.ThrowsAny<Exception>(() => Rewind.To(s, 1, true));
        Assert.ThrowsAny<Exception>(() => Rewind.To(s, 2, true));
        Assert.ThrowsAny<Exception>(() => Rewind.To(s, 9, true));
        Assert.Equal(3, s.Messages.Count);
    }

    [Fact]
    public void A_summary_that_covers_removed_messages_is_dropped()
    {
        var s = new Session { Summary = "résumé", SummaryUpTo = 4, PrepSummary = "prép", PrepUpTo = 4, PrepBase = 2 };
        for (int i = 0; i < 6; i++) s.Messages.Add(i % 2 == 0 ? User("m" + i) : Assistant("r" + i));
        Rewind.To(s, 2, false);
        Assert.Equal("", s.Summary);
        Assert.Equal(0, s.SummaryUpTo);
        Assert.Equal("", s.PrepSummary);
    }
}
