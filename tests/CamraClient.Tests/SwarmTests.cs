using System.Text.Json.Nodes;

namespace CamraClient.Tests;

/// <summary>/swarm (Swarm.cs): a coordinator, two agents and an auditor, with a fake model and real git.</summary>
[Collection("settings")]
public sealed class SwarmTests : IDisposable
{
    readonly string _dir = Directory.CreateDirectory(Path.Combine(TestSetup.DataDir, "swarm-" + Guid.NewGuid().ToString("N")[..8])).FullName;
    static Settings St => Store.Instance.Settings;

    public SwarmTests() => Reset();
    public void Dispose() => Reset();
    static void Reset() { St.AutoTest = false; St.AutoAccept = false; }

    static async Task<string> G(string cwd, params string[] args)
    {
        var (c, o) = await Features.Git(cwd, args);
        Assert.True(c == 0, string.Join(' ', args) + "\n" + o);
        return o.Trim();
    }

    static (string, JsonObject) Write(string path, string text) => ("write_file", new JsonObject { ["path"] = path, ["content"] = text });
    static (string, JsonObject) Split => (Swarm.StartTool, new JsonObject { ["tasks"] = new JsonArray(
        new JsonObject { ["title"] = "Un", ["instructions"] = "TACHE-UN" }, new JsonObject { ["title"] = "Deux", ["instructions"] = "TACHE-DEUX" }) });

    /// <summary>Everybody talks to the same fake API: the answer depends on who asks.</summary>
    async Task<(Session S, List<string> Asked, List<string> Who)> Play((string, JsonObject)[][] lead, (string, JsonObject)[] one, (string, JsonObject)[] two, string[] verdicts, bool files = true, long cap = 0)
    {
        await G(_dir, "init", "-b", "main");
        await G(_dir, "config", "user.name", "Test");
        await G(_dir, "config", "user.email", "test@example.com");
        File.WriteAllText(Path.Combine(_dir, "base.txt"), "base\n");
        await G(_dir, "add", "-A");
        await G(_dir, "commit", "-m", "Premier");
        var s = await Swarm.Create(_dir, "Fais tout", "camra-gpt", "camra-gpt", "camra-gpt", files, cap);

        var answers = new Queue<(string, JsonObject)[]>();
        var (leads, checks) = (new Queue<(string, JsonObject)[]>(lead), new Queue<string>(verdicts));
        var who = new List<string>();
        void Route(JsonObject r)
        {
            var system = r["messages"]![0]!["content"]!.ToString();
            var first = r["messages"]!.AsArray().Count == 2;
            var part = r["messages"]![1]!["content"]!.ToString();
            if (system.Contains("Tu relis le travail")) { who.Add("audit"); answers.Enqueue([]); _verdict = checks.Dequeue(); }
            else if (part.Contains("TACHE-UN")) { who.Add("un"); answers.Enqueue(first ? one : []); _verdict = "Partie un faite."; }
            else if (part.Contains("TACHE-DEUX")) { who.Add("deux"); answers.Enqueue(first ? two : []); _verdict = "Partie deux faite."; }
            else { who.Add("chef"); answers.Enqueue(leads.Count > 0 ? leads.Dequeue() : []); _verdict = "Fini."; }
        }
        var (x, asked, _) = await FakeModel.Play(_dir, answers, message: "Fais tout", again: s, request: Route, say: () => _verdict,
            during: (a, x) => { if (files) a.AllowProjectFiles(x); return Task.CompletedTask; });
        return (x, asked, who);
    }
    string _verdict = "";

    [Fact]
    public async Task Two_agents_work_then_everything_is_reviewed_and_the_project_is_untouched()
    {
        var (s, asked, who) = await Play([[Split], []], [Write("un.txt", "1")], [Write("deux.txt", "2")], ["Rien à signaler.\nVERDICT : OK"]);
        Assert.Empty(asked);                                                         // files of the copies: accepted at the start
        Assert.Equal(1, who.Count(w => w == "audit"));
        Assert.Equal("chef", who[0]);
        Assert.Equal("done", s.Swarm!.Phase);
        Assert.Equal(["merged", "merged"], s.Swarm.Workers.Select(w => w.State));
        Assert.True(File.Exists(Path.Combine(s.Worktree, "un.txt")) && File.Exists(Path.Combine(s.Worktree, "deux.txt")));
        Assert.False(File.Exists(Path.Combine(_dir, "un.txt")));
        Assert.All(s.Swarm.Workers, w => Assert.Equal("", Store.Instance.GetSession(w.Id)!.Worktree));  // their copies are gone
        var report = s.Messages.OfType<JsonObject>().Single(m => m["name"]?.ToString() == Swarm.StartTool)["content"]!.ToString();
        Assert.Contains("Partie un faite.", report);
        Assert.Contains("Partie deux faite.", report);

        await Features.WorktreeKeep(s);                                              // the user's button
        Assert.True(File.Exists(Path.Combine(_dir, "un.txt")) && File.Exists(Path.Combine(_dir, "deux.txt")));
    }

    [Fact]
    public async Task The_whole_team_shares_one_spending_limit()
    {
        var many = Enumerable.Range(0, 20).Select(i => new[] { Write("chef.txt", "v" + i) }).ToArray();
        var (s, _, who) = await Play([[Split], .. many], [Write("un.txt", "1")], [Write("deux.txt", "2")], [], cap: 1_500_000);
        Assert.True(s.Swarm!.Cap.Spent <= 1_500_000 && s.Swarm.Cap.Spent > who.Count * 113_400, s.Swarm.Cap.Spent + " / " + who.Count);
        Assert.Equal(["chef", "un", "deux"], who.Distinct().OrderBy(w => w == "chef" ? 0 : w == "un" ? 1 : 2));
        Assert.Equal("budget", s.Messages[^1]!["cut"]!.ToString());
        Assert.Equal(("check", true, 0), (s.Swarm.Phase, s.Swarm.Cap.Hit, s.Swarm.Audits)); // not said to be finished: nobody reviewed it
    }

    [Fact]
    public async Task What_the_auditor_finds_is_corrected_and_reviewed_once_more()
    {
        var (s, _, who) = await Play([[Split], [], [Write("un.txt", "corrigé")], [], []], [Write("un.txt", "faux")], [Write("deux.txt", "2")], ["un.txt:1 faux.\nVERDICT : À CORRIGER", "VERDICT : À CORRIGER", "VERDICT : OK"]);
        Assert.Equal(2, who.Count(w => w == "audit"));                               // never a third one
        Assert.Equal("done", s.Swarm!.Phase);
        Assert.Equal("corrigé", File.ReadAllText(Path.Combine(s.Worktree, "un.txt")));
        var audits = s.Messages.OfType<JsonObject>().Where(m => m["audit"] != null).Select(m => m["audit"]!).ToList();
        Assert.Equal([false, true], audits.Select(a => (bool)a["last"]!));
    }

    [Fact]
    public async Task A_conflict_is_left_to_the_coordinator()
    {
        var (s, _, _) = await Play([[Split], []], [Write("base.txt", "un\n")], [Write("base.txt", "deux\n")], ["VERDICT : OK", "VERDICT : OK"]);
        Assert.Equal(["merged", "conflict"], s.Swarm!.Workers.Select(w => w.State));
        Assert.Equal("un", File.ReadAllText(Path.Combine(s.Worktree, "base.txt")).Trim());   // git on Windows writes CRLF
        Assert.False((bool)s.Messages.OfType<JsonObject>().First(m => m["audit"] != null)["audit"]!["ok"]!);   // a part is missing: not OK whatever it says
        var kept = Store.Instance.GetSession(s.Swarm.Workers[1].Id)!;
        Assert.True(Directory.Exists(kept.Worktree));
        Swarm.Leave(s);
        Assert.Equal(s.WorktreeRoot, kept.WorktreeRoot);
    }

    [Fact]
    public async Task The_coordinator_changes_nothing_before_and_permissions_still_hold()
    {
        var (s, asked, who) = await Play([[Write("trop-tot.txt", "x")], [Split], []], [("run_command", new JsonObject { ["command"] = "node -e 1" })], [Write("deux.txt", "2")], ["VERDICT : OK"], files: false);
        Assert.StartsWith("Refusé", s.Messages.OfType<JsonObject>().First(m => m["role"]?.ToString() == "tool")["content"]!.ToString());
        Assert.False(File.Exists(Path.Combine(s.Worktree, "trop-tot.txt")));
        Assert.Equal(["run_command", "write_file"], asked.Order());
        Assert.Contains("audit", who);
    }

    [Theory]
    [InlineData("VERDICT : OK", true)]
    [InlineData("Rien.\n**VERDICT : OK**", true)]
    [InlineData("« VERDICT : OK »", true)]
    [InlineData("VERDICT : À CORRIGER", false)]
    [InlineData("VERDICT : OK\nEn fait non.\nVERDICT : À CORRIGER", false)]
    [InlineData("VERDICT : pas OK", false)]
    [InlineData("Tout va bien", false)]
    public void Only_a_clear_yes_counts(string report, bool ok) => Assert.Equal(ok, Swarm.Passed(report));

    [Fact]
    public void Two_whole_tasks_are_needed()
    {
        Assert.Equal("", Swarm.Read(Split.Item2).Error);
        Assert.NotEqual("", Swarm.Read(JsonNode.Parse("""{"tasks":[{"title":"a","instructions":"x"},{"title":"b","instructions":" "}]}""")).Error);
        Assert.NotEqual("", Swarm.Read(new JsonObject()).Error);
    }
}
