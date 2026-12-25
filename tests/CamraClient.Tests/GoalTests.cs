using System.Text.Json.Nodes;

namespace CamraClient.Tests;

using Answers = Queue<(string, JsonObject)[]>;

/// <summary>/goal (Goal.cs): whole turns with a fake model and real files.</summary>
[Collection("settings")]
public sealed class GoalTests : IDisposable
{
    readonly string _dir = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, "camra-goal-" + Guid.NewGuid().ToString("N")[..8])).FullName;
    static Settings St => Store.Instance.Settings;

    public GoalTests() => Reset();
    public void Dispose() { Reset(); Directory.Delete(_dir, true); }
    static void Reset() { St.AutoTest = true; St.AutoAccept = false; St.ProjectTests.Clear(); }

    static (string, JsonObject) Write(string path, string text = "x") => ("write_file", new JsonObject { ["path"] = path, ["content"] = text });
    static (string, JsonObject) Say(string status, string note = "") => (Goals.Tool, new JsonObject { ["status"] = status, ["note"] = note });
    static List<JsonObject> Results(Session s) => s.Messages.OfType<JsonObject>().Where(m => m["role"]?.ToString() == "tool").ToList();

    Task<(Session S, List<string> Asked, int Calls)> Play(Answers answers, Session? again = null, bool start = true, bool files = false, int? used = null, Action<JsonObject>? request = null, Func<Agent, Session, Task>? during = null) =>
        FakeModel.Play(_dir, answers, request: request, again: again, during: during, setup: s =>
        {
            if (start) Goals.Start(s, "Écris a.txt", 30, files);
            if (used is int n) s.Goal!.Calls = n;
        });

    [Fact]
    public async Task It_goes_on_until_the_agent_says_the_goal_is_reached()
    {
        var system = "";
        var (s, asked, calls) = await Play(new([[Write("a.txt")], [], [Write("b.txt")], [Say("done", "Les deux fichiers sont là.")], [Write("c.txt")]]),
            request: r => system = r["messages"]![0]!["content"]!.ToString());
        Assert.Equal(4, calls);                                   // [] was sent back to work, and nothing is asked once it is reached
        Assert.Equal(("done", "Les deux fichiers sont là.", 4), (s.Goal!.State, s.Goal.Note, s.Goal.Calls));
        Assert.Equal(["write_file", "write_file"], asked);        // permissions stay the usual ones
        Assert.Contains("Écris a.txt", system);
        Assert.False(File.Exists(Path.Combine(_dir, "c.txt")));

        // the next message is an ordinary one
        var tools = "";
        (s, _, calls) = await Play(new([[]]), again: s, start: false, request: r => tools = r["tools"]!.ToJsonString());
        Assert.Equal(1, calls);
        Assert.DoesNotContain(Goals.Tool, tools);
        Assert.Equal("done", s.Goal!.State);
    }

    [Fact]
    public async Task An_agent_that_does_nothing_is_paused()
    {
        var (s, _, calls) = await Play(new());
        Assert.Equal(3, calls);
        Assert.Equal(("paused", "idle"), (s.Goal!.State, s.Goal.Why));
    }

    [Fact]
    public async Task The_limit_pauses_and_resuming_gives_as_many_calls_again()
    {
        St.AutoAccept = true;
        var (s, _, calls) = await Play(new([[Write("a.txt")], [Write("a.txt", "y")], [Write("a.txt", "z")]]), used: 28);
        Assert.Equal(2, calls);
        Assert.Equal(("paused", "limit"), (s.Goal!.State, s.Goal.Why));
        Goals.Resume(s);
        Assert.Equal(("active", 0), (s.Goal.State, s.Goal.Calls));
        (s, _, _) = await Play(new([[Say("done")]]), again: s, start: false);
        Assert.Equal("done", s.Goal!.State);
        Assert.ThrowsAny<Exception>(() => Goals.Resume(s));
    }

    [Fact]
    public async Task The_spending_limit_pauses_before_it_is_passed_and_resuming_gives_as_much_again()
    {
        St.AutoAccept = true;
        Answers Work() => new(Enumerable.Range(0, 30).Select(i => new[] { Write("a.txt", "v" + i) }));
        var (s, _, calls) = await FakeModel.Play(_dir, Work(), setup: x => Goals.Start(x, "Écris a.txt", 30, false, 600_000));
        Assert.Equal(("paused", "budget"), (s.Goal!.State, s.Goal.Why));
        Assert.InRange(calls, 2, 4);                                       // at least 27,000 × 4.2 tokens of the balance each
        Assert.Equal(calls, s.Goal.Calls);
        Assert.InRange(s.Goal.Cap.Spent, calls * 113_400, 600_000);
        Goals.Resume(s);
        Assert.Equal((0L, 600_000L), (s.Goal.Cap.Spent, s.Goal.Cap.Max));
        Assert.ThrowsAny<Exception>(() => Goals.Start(s, "x", 30, false, 1000));
    }

    [Fact]
    public async Task The_users_answer_unblocks_the_goal()
    {
        var (s, _, calls) = await Play(new([[Say("blocked", "Il me faut la clé.")], [Write("a.txt")]]));
        Assert.Equal((1, "blocked", "Il me faut la clé."), (calls, s.Goal!.State, s.Goal.Note));
        (s, _, calls) = await Play(new([[Write("a.txt")], [Say("done")]]), again: s, start: false);
        Assert.Equal((2, "done"), (calls, s.Goal!.State));
    }

    [Fact]
    public async Task Stopping_is_a_pause()
    {
        // no answer to the card: the stop comes while the agent waits
        var (s, _, _) = await Play(new([[("run_command", new JsonObject { ["command"] = "node -e \"setTimeout(()=>{},30000)\"" })]]), during: async (a, x) =>
        {
            while (!x.Messages.OfType<JsonObject>().Any(m => m["tool_calls"] != null)) await Task.Delay(20);
            a.Stop(x.Id);
        });
        Assert.Equal(("paused", ""), (s.Goal!.State, s.Goal.Why));
    }

    [Fact]
    public async Task The_projects_tests_have_the_last_word()
    {
        St.AutoAccept = true;
        File.WriteAllText(Path.Combine(_dir, "t.js"), "process.exit(require('fs').readFileSync('a.js','utf8').includes('bon') ? 0 : 1)");
        AutoTest.Save(_dir, "node t.js", false);
        var (s, _, calls) = await Play(new([[Write("a.js", "// mauvais")], [Say("done")], [Write("a.js", "// bon")], [Say("done", "ok")]]));
        Assert.Equal(["fail", "ok"], Results(s).Where(m => m["tests"] != null).Select(m => m["tests"]!["state"]!.ToString() == "ok" ? "ok" : "fail"));
        Assert.Equal((4, "done"), (calls, s.Goal!.State));
    }

    [Fact]
    public async Task Project_files_can_be_changed_without_asking_but_nothing_else()
    {
        var up = Path.Combine(_dir, "..", "hors-" + Path.GetFileName(_dir) + ".txt");
        var (_, asked, _) = await Play(new([[Write("a.txt")], [Write(".git/hooks/x")], [Write(up)], [("run_command", new JsonObject { ["command"] = "node -e 1" })], [Say("done")]]),
            files: true, during: (a, s) => { Assert.True(a.AllowProjectFiles(s)); return Task.CompletedTask; });
        Assert.Equal(["write_file", "write_file", "run_command"], asked);
    }

    [Fact]
    public void Going_back_before_the_goal_forgets_it()
    {
        var s = new Session { Mode = "agent", Cwd = _dir };
        for (int i = 0; i < 4; i++) s.Messages.Add(new JsonObject { ["role"] = "user" });
        Goals.Start(s, "x", 30, false);
        Goals.Rewound(s, 6);
        Assert.Equal("paused", s.Goal!.State);
        Goals.Rewound(s, 4);
        Assert.Null(s.Goal);
    }

    [Fact]
    public void What_cannot_have_a_goal()
    {
        Assert.ThrowsAny<Exception>(() => Goals.Start(new Session { Cwd = _dir, Private = true }, "x", 30, false));
        Assert.ThrowsAny<Exception>(() => Goals.Start(new Session { Cwd = _dir, Work = true }, "x", 30, false));
        Assert.ThrowsAny<Exception>(() => Goals.Start(new Session(), "x", 30, false));
        Assert.ThrowsAny<Exception>(() => Goals.Start(new Session { Cwd = _dir }, " ", 30, false));
        Assert.ThrowsAny<Exception>(() => Goals.Start(new Session { Cwd = _dir }, "x", 31, false));
        var e = Goals.Estimate(new Session(), "camra-gpt");
        Assert.True((long)e["30"]! < (long)e["60"]! && (long)e["60"]! < (long)e["120"]!);
    }
}
