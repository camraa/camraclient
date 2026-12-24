using System.Text.Json.Nodes;

namespace CamraClient.Tests;

using Answers = Queue<(string, JsonObject)[]>;

/// <summary>Guided jobs (Guided.cs): reproduce a bug then fix it, translate code. Real files and real programs (node).</summary>
[Collection("settings")]
public sealed class GuidedTests : IDisposable
{
    readonly string _dir = Directory.CreateDirectory(Path.Combine(TestSetup.DataDir, "guided-" + Guid.NewGuid().ToString("N")[..8])).FullName;
    static Settings St => Store.Instance.Settings;

    public GuidedTests() => Reset();
    public void Dispose() => Reset();
    static void Reset() { St.AutoTest = true; St.AutoAccept = false; St.ProjectTests.Clear(); St.CommandRules.Clear(); }

    void Put(string file, string text)
    {
        var p = Path.Combine(_dir, file);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllText(p, text);
    }
    string Read(string file) => File.ReadAllText(Path.Combine(_dir, file));

    static (string, JsonObject) Write(string path, string content) => ("write_file", new JsonObject { ["path"] = path, ["content"] = content });
    static List<JsonObject> Results(Session s) => s.Messages.OfType<JsonObject>().Where(m => m["role"]?.ToString() == "tool").ToList();
    static List<string> States(Session s) => Results(s).Where(m => m["guided"] != null).Select(m => m["guided"]!["state"]!.ToString()).ToList();

    Task<(Session S, List<string> Approvals, int Calls)> Play(Answers answers, JsonObject? job, Func<string, string>? approve = null, Session? again = null, Action<JsonObject>? request = null, int? max = null) =>
        FakeModel.Play(_dir, answers, approve, request: request, again: again, setup: s =>
        {
            if (job != null) Guided.Start(s, job);
            if (max is int m) s.Guided!.MaxCalls = m;
        });

    // ------------------------------------------------------------------ a bug

    const string Bad = "module.exports = (a, b) => a - b;\n", Good = "module.exports = (a, b) => a + b;\n";
    const string BugTest = "const add = require('../add.js');\nif (add(2, 2) !== 4) { console.error('attendu 4, obtenu ' + add(2, 2)); process.exit(1); }\nconsole.log('ok');\n";
    static JsonObject Bug => new() { ["kind"] = "bug" };
    static (string, JsonObject) Check(string expect = "attendu 4") => (Guided.BugTool, new JsonObject { ["command"] = "node test/bug.test.js", ["expected_failure"] = expect, ["test_files"] = new JsonArray("test/bug.test.js") });

    [Fact]
    public async Task The_bug_is_proved_by_a_test_before_anything_is_fixed()
    {
        Put("add.js", Bad);
        var (s, asked, calls) = await Play(new([
            [Write("add.js", Good)],                    // too early: refused, not even asked
            [Write("test/bug.test.js", BugTest)],
            [Check()],
            [Write("add.js", Good)],
            [],                                         // done: the app runs the same test again by itself
        ]), Bug);
        Assert.StartsWith("Refusé", Results(s)[0]["content"]!.ToString());
        Assert.Equal(["reproduced", "fixed"], States(s));
        Assert.Equal(["write_file", Guided.BugTool, "write_file"], asked);  // one yes for the command is enough
        Assert.Equal(5, calls);
        Assert.Equal("done", s.Guided!.Phase);
        Assert.Equal(Good, Read("add.js"));
    }

    [Fact]
    public async Task A_test_that_passes_or_fails_for_another_reason_proves_nothing()
    {
        Put("add.js", Good);
        St.AutoAccept = true;
        var (s, _, _) = await Play(new([[Write("test/bug.test.js", BugTest)], [Check()], [Write("test/bug.test.js", "require('./absent.js')")], [Check()], []]), Bug);
        Assert.Equal(["passes", "other"], States(s));
        Assert.Equal("test", s.Guided!.Phase);
    }

    [Fact]
    public async Task After_three_tries_the_agent_must_stop_and_explain()
    {
        Put("add.js", Good);
        St.AutoAccept = true;
        var (s, _, _) = await Play(new([[Write("test/bug.test.js", BugTest)], [Check()], [Check()], [Check()], [Check()], [Write("test/autre.test.js", "x")], []]), Bug);
        Assert.Equal(3, States(s).Count);
        Assert.Contains("Ne modifie plus rien", Results(s)[3]["content"]!.ToString());
        Assert.StartsWith("Refusé", Results(s)[4]["content"]!.ToString());
        Assert.False(File.Exists(Path.Combine(_dir, "test/autre.test.js")));
    }

    [Fact]
    public async Task The_test_that_proves_the_bug_cannot_be_changed_afterwards()
    {
        Put("add.js", Bad);
        St.AutoAccept = true;
        var trick = OperatingSystem.IsWindows() ? "Set-Content test/bug.test.js 'process.exit(0)'" : "echo 'process.exit(0)' > test/bug.test.js";
        var (s, _, _) = await Play(new([[Write("test/bug.test.js", BugTest)], [Check()], [Write("test/bug.test.js", "")], [("run_command", new JsonObject { ["command"] = trick })], [], []]), Bug);
        Assert.StartsWith("Refusé", Results(s)[2]["content"]!.ToString());
        Assert.Equal(["reproduced", "changed"], States(s));
        Assert.NotEqual("done", s.Guided!.Phase);
    }

    [Fact]
    public async Task Fixes_are_limited_and_the_project_tests_only_run_once_the_bug_is_fixed()
    {
        Put("add.js", Bad);
        St.AutoAccept = true;
        AutoTest.Save(_dir, "node suite.js", false);
        Put("suite.js", "console.log('suite')");
        var answers = new Answers([[Write("test/bug.test.js", BugTest)], [Check()]]);
        for (int i = 0; i < 6; i++) { answers.Enqueue([Write("add.js", Bad + "// " + i)]); answers.Enqueue([]); }
        var (s, _, _) = await Play(answers, Bug);
        Assert.Equal(1 + AutoTest.MaxFixes + 1, States(s).Count);
        Assert.DoesNotContain(Results(s), m => m["tests"] != null);

        // the next message starts again from the proof, with new tries
        (s, _, _) = await Play(new([[Write("add.js", Good)], []]), null, again: s);
        Assert.Equal("fixed", States(s)[^1]);
        Assert.Equal("ok", Results(s)[^1]["tests"]!["state"]!.ToString());
        // and the one after is an ordinary conversation
        (s, _, _) = await Play(new([[]]), null, again: s);
        Assert.Null(s.Guided);
    }

    [Fact]
    public async Task A_change_made_after_the_fix_is_checked_again()
    {
        Put("add.js", Bad);
        St.AutoAccept = true;
        // the project's tests want a file that the first fix forgot
        AutoTest.Save(_dir, "node suite.js", false);
        Put("suite.js", "process.exit(require('fs').existsSync('note.js') ? 0 : 1)");
        var (s, _, _) = await Play(new([[Write("test/bug.test.js", BugTest)], [Check()], [Write("add.js", Good)], [], [Write("note.js", "1")], []]), Bug);
        Assert.Equal(["reproduced", "fixed", "fixed"], States(s));
        Assert.Equal(["fail", "ok"], Results(s).Where(m => m["tests"] != null).Select(m => m["tests"]!["state"]!.ToString()));
        Assert.Equal("done", s.Guided!.Phase);
    }

    [Fact]
    public async Task A_refused_check_ends_the_answer()
    {
        Put("add.js", Bad);
        var checks = 0;
        var (s, _, calls) = await Play(new([[Write("test/bug.test.js", BugTest)], [Check()], []]), Bug, n => n == Guided.BugTool && ++checks > 0 ? "deny" : "allow");
        Assert.Empty(States(s));
        Assert.Equal(3, calls);
        Assert.Equal(1, checks);
    }

    [Fact]
    public async Task A_check_never_carries_a_frida_injection()
    {
        Put("add.js", Bad);
        St.AutoAccept = true;
        var frida = (Guided.BugTool, new JsonObject { ["command"] = "frida -p 1 -l x.js", ["expected_failure"] = "attendu 4", ["test_files"] = new JsonArray("test/bug.test.js") });
        var (s, asked, _) = await Play(new([[Write("test/bug.test.js", BugTest)], [frida], []]), Bug);
        Assert.StartsWith("Refusé", Results(s)[1]["content"]!.ToString());
        Assert.Empty(States(s));
        Assert.Empty(asked);
    }

    [Fact]
    public async Task The_number_of_model_calls_is_limited()
    {
        Put("add.js", Bad);
        St.AutoAccept = true;
        var requests = new List<JsonObject>();
        var (s, _, calls) = await Play(new(Enumerable.Range(0, 10).Select(i => new[] { ("list_dir", new JsonObject()) })), Bug, request: requests.Add, max: 4);
        Assert.Equal(4, calls);
        Assert.NotNull(requests[2]["tools"]);
        Assert.DoesNotContain(requests[2]["tools"]!.AsArray(), t => t!["function"]!["name"]!.ToString() == "run_subagent"); // each one would multiply the cost
        Assert.Null(requests[3]["tools"]);              // the last one is for the explanation
        Assert.Equal("assistant", s.Messages[^1]!["role"]!.ToString());
    }

    [Theory]
    [InlineData("write_file", "src/a.js", false)]           // exists: it would change the program
    [InlineData("write_file", "src/nouveau.js", true)]
    [InlineData("write_file", "tests/a.test.js", true)]
    [InlineData("edit_file", "package.json", true)]         // a test may need the project file
    [InlineData("read_file", "src/a.js", true)]
    public void Before_the_proof_only_tests_change(string tool, string path, bool ok)
    {
        foreach (var f in new[] { "src/a.js", "tests/a.test.js", "package.json" }) Put(f, "x");
        var s = new Session { Cwd = _dir, Mode = "agent" };
        Guided.Start(s, Bug);
        Assert.Equal(ok, new Guided.Turn(s).Refuse(tool, new JsonObject { ["path"] = path }) == null);
    }

    [Fact]
    public void A_rust_test_may_be_added_inside_the_source()
    {
        Put("src/main.rs", "fn main() {}\n");
        var s = new Session { Cwd = _dir, Mode = "agent" };
        Guided.Start(s, Bug);
        string? Edit(string to) => new Guided.Turn(s).Refuse("edit_file", new JsonObject { ["path"] = "src/main.rs", ["old_string"] = "fn main() {}", ["new_string"] = to });
        Assert.Null(Edit("fn main() {}\n#[cfg(test)] mod bug;"));
        Assert.NotNull(Edit("fn main() { fix() }"));
    }

    // ------------------------------------------------------------------ a translation

    const string Old = "const n = Number(require('fs').readFileSync(0, 'utf8'));\nif (n < 0) { console.log('negatif'); process.exit(2); }\nconsole.log(n * 2);\n";
    static JsonObject Translate => new() { ["kind"] = "translate", ["source"] = "old.js", ["target"] = "TypeScript", ["dest"] = "neuf" };
    static JsonArray Cases(int n = 10) => new(Enumerable.Range(-2, n).Select(i => (JsonNode)new JsonObject { ["name"] = "n=" + i, ["input"] = i.ToString() }).ToArray());
    static (string, JsonObject) Compare(JsonArray? cases) =>
        (Guided.CompareTool, cases == null ? new JsonObject { ["original"] = "node old.js", ["translated"] = "node neuf/new.js" } : new JsonObject { ["original"] = "node old.js", ["translated"] = "node neuf/new.js", ["cases"] = cases });

    [Fact]
    public async Task Both_versions_run_on_the_same_cases_until_they_agree()
    {
        Put("old.js", Old);
        var (s, asked, calls) = await Play(new([
            [Write("neuf/new.js", Old.Replace("process.exit(2)", "process.exit(1)"))],
            [Compare(Cases())],
            [Write("old.js", "")],                      // the original is the reference
            [Write("neuf/new.js", Old)],
            [],
        ]), Translate);
        Assert.Equal(["differ", "same"], States(s));
        var first = Results(s)[1];
        Assert.Contains("n=-2", first["content"]!.ToString());
        Assert.Equal(8, first["guided"]!["ok"]!.GetValue<int>());
        Assert.Equal(10, first["guided"]!["total"]!.GetValue<int>());
        Assert.StartsWith("Refusé", Results(s)[2]["content"]!.ToString());
        Assert.Equal(Old, Read("old.js"));
        Assert.Equal(["write_file", Guided.CompareTool, "write_file"], asked);
        Assert.Equal(5, calls);
        Assert.Equal("done", s.Guided!.Phase);
    }

    [Fact]
    public async Task A_translation_without_comparison_is_asked_for_one()
    {
        Put("old.js", Old);
        St.AutoAccept = true;
        var (s, _, calls) = await Play(new([[Write("neuf/new.js", Old)], [], [], []]), Translate);
        Assert.Equal(["none"], States(s));
        Assert.Equal(3, calls);
    }

    [Theory]
    [InlineData("node absent.js", "node old.js", 10, "aucun cas")]            // both would fail in the same way
    [InlineData("node old.js", "node old.js", 10, "la même commande")]
    [InlineData("node old.js", "node ./old.js", 3, "au moins 8")]
    [InlineData("node -p 1", "node ./old.js", 10, "la même réponse")]        // a program that ignores its input
    [InlineData("camra-absent x", "node ./old.js", 10, "introuvable")]
    [InlineData("node old.js | sort", "node ./old.js", 10, "sans shell")]
    public async Task A_comparison_that_proves_nothing_is_refused(string original, string translated, int cases, string why)
    {
        Put("old.js", Old);
        var s = new Session { Cwd = _dir, Mode = "agent" };
        Guided.Start(s, Translate);
        var r = await new Guided.Turn(s).Run(new JsonObject { ["original"] = original, ["translated"] = translated, ["cases"] = Cases(cases) }, false, CancellationToken.None);
        Assert.Contains(why, r.Text);
        Assert.Equal("invalid", r.Shown["state"]!.ToString());
        Assert.False(r.Ok);
    }

    [Fact]
    public async Task Dropping_a_case_that_failed_is_told_to_the_user()
    {
        Put("old.js", Old);
        Put("neuf/new.js", Old.Replace("exit(2)", "exit(1)"));
        var s = new Session { Cwd = _dir, Mode = "agent" };
        Guided.Start(s, Translate);
        var t = new Guided.Turn(s);
        Assert.False((await t.Run(Compare(Cases()).Item2, false, CancellationToken.None)).Ok);
        var easy = new JsonArray(Cases(12).Skip(2).Select(c => c!.DeepClone()).ToArray());
        var r = await t.Run(Compare(easy).Item2, false, CancellationToken.None);
        Assert.True(r.Ok);
        Assert.Equal(["n=-2", "n=-1"], r.Shown["dropped"]!.AsArray().Select(x => x!.ToString()));
    }

    [Fact]
    public async Task A_program_that_never_ends_is_stopped()
    {
        var r = await Guided.Exec("node -e \"setInterval(()=>{},1000)\"", [], "", _dir, 1, "", CancellationToken.None);
        Assert.Null(r.Exit);
    }

    [Fact]
    public async Task Arguments_and_accents_reach_the_program()
    {
        var r = await Guided.Exec("node -e \"process.stdout.write(process.argv[1] + require('fs').readFileSync(0,'utf8'))\"", ["a b\"é"], "ligne 1\r\nœ€", _dir, 20, "", CancellationToken.None);
        Assert.Equal("a b\"éligne 1\r\nœ€", r.Output);
    }

    // ------------------------------------------------------------------ start, cost, end

    [Theory]
    [InlineData("""{"kind":"autre"}""")]
    [InlineData("""{"kind":"translate","source":"absent.js","target":"Go","dest":"x"}""")]
    [InlineData("""{"kind":"translate","source":"../","target":"Go","dest":"x"}""")]
    [InlineData("""{"kind":"translate","source":"old.js","target":"","dest":"x"}""")]
    [InlineData("""{"kind":"translate","source":"old.js","target":"Go","dest":"../x"}""")]
    [InlineData("""{"kind":"translate","source":"old.js","target":"Go","dest":"old.js"}""")]
    [InlineData("""{"kind":"translate","source":"old.js","target":"Go","dest":"."}""")]
    public void A_job_that_makes_no_sense_does_not_start(string job)
    {
        Put("old.js", Old);
        var s = new Session { Cwd = _dir, Mode = "agent" };
        Assert.ThrowsAny<Exception>(() => Guided.Start(s, JsonNode.Parse(job)!.AsObject()));
        Assert.Null(s.Guided);
    }

    [Fact]
    public void Private_and_work_conversations_have_no_guided_job()
    {
        Assert.ThrowsAny<Exception>(() => Guided.Start(new Session { Cwd = _dir, Private = true, Mode = "chat" }, Bug));
        Assert.ThrowsAny<Exception>(() => Guided.Start(new Session { Cwd = _dir, Work = true, Mode = "agent" }, Bug));
        Assert.ThrowsAny<Exception>(() => Guided.Start(new Session { Mode = "agent" }, Bug));
    }

    [Fact]
    public void The_estimate_grows_with_the_code_and_never_passes_the_limit()
    {
        var s = new Session { Cwd = _dir };
        Put("petit.c", new string('x', 2_000));
        Put("gros.c", new string('x', 120_000));
        long N(JsonObject o, string k) => o[k]!.GetValue<long>();
        var bug = Guided.Estimate(s, "camra-gpt", "bug", "");
        Assert.True(N(bug, "low") > 200_000 && N(bug, "low") < N(bug, "high") && N(bug, "high") < N(bug, "max"));
        var small = Guided.Estimate(s, "camra-gpt", "translate", "petit.c");
        var big = Guided.Estimate(s, "camra-gpt", "translate", "gros.c");
        Assert.True(N(small, "low") < N(big, "low") && N(small, "high") < N(big, "high"));
        Assert.True(N(big, "high") <= N(big, "max"));
        Assert.True(N(Guided.Estimate(s, "camra-beast", "bug", ""), "low") > N(bug, "low"));
    }

    [Fact]
    public void Going_back_before_the_job_removes_it_and_an_import_never_brings_one()
    {
        var s = Store.Instance.CreateSession(_dir);
        for (int i = 0; i < 3; i++) s.Messages.Add(new JsonObject { ["role"] = "user", ["content"] = "m" + i });
        Guided.Start(s, Bug);
        s.Guided!.Phase = "fix";
        s.Messages.Add(new JsonObject { ["role"] = "user", ["content"] = "le bug" });
        s.Messages.Add(new JsonObject { ["role"] = "user", ["content"] = "encore" });
        Rewind.To(s, 4, false);
        Assert.Equal("test", s.Guided!.Phase);          // the proof may be in what was removed
        Rewind.To(s, 3, false);
        Assert.Null(s.Guided);
        Guided.Start(s, Bug);
        Store.Instance.ImportSession(s);
        Assert.Null(s.Guided);
    }
}
