using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;

namespace CamraClient.Tests;

[Collection("settings")]
public sealed class AutoTestTests : IDisposable
{
    readonly string _dir = Directory.CreateDirectory(Path.Combine(TestSetup.DataDir, "auto-" + Guid.NewGuid().ToString("N")[..8])).FullName;
    static Settings St => Store.Instance.Settings;

    public AutoTestTests() => Reset();
    public void Dispose() => Reset();
    static void Reset() { St.AutoTest = true; St.AutoAccept = false; St.ProjectTests.Clear(); St.CommandRules.Clear(); }

    void Put(string file, string text)
    {
        var p = Path.Combine(_dir, file);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllText(p, text);
    }

    [Theory]
    [InlineData("package.json", """{"scripts":{"test":"vitest"}}""", "npm test")]
    [InlineData("package.json", """{"scripts":{"test":"echo \"Error: no test specified\" && exit 1"}}""", "")]
    [InlineData("package.json", """{"scripts":{"build":"x"}}""", "")]
    [InlineData("package.json", "{ pas du json", "")]
    [InlineData("package.json", "[]", "")]
    [InlineData("Cargo.toml", "", "cargo test")]
    [InlineData("go.mod", "", "go test ./...")]
    [InlineData("pyproject.toml", "[tool.pytest.ini_options]", "python -m pytest -q")]
    [InlineData("pyproject.toml", "[project]", "")]
    [InlineData("composer.json", """{"scripts":{"test":["phpunit"]}}""", "composer test")]
    [InlineData("tests/App.Tests/App.Tests.csproj", "<PackageReference Include=\"Microsoft.NET.Test.Sdk\"/>", "dotnet test tests/App.Tests/App.Tests.csproj")]
    [InlineData("tests/A;calc/A.csproj", "<PackageReference Include=\"Microsoft.NET.Test.Sdk\"/>", "")]
    [InlineData("App.csproj", "<Project/>", "")]
    [InlineData("readme.md", "", "")]
    public void The_command_is_found_only_when_there_are_tests(string file, string text, string expected)
    {
        Put(file, text);
        var found = AutoTest.Detect(_dir).Replace('\\', '/');
        Assert.True(found == expected || AutoTest.Same(found, expected), found);
    }

    [Fact]
    public void The_lock_file_says_which_tool()
    {
        Put("package.json", """{"scripts":{"test":"vitest"}}""");
        Put("pnpm-lock.yaml", "");
        Assert.True(AutoTest.Same("pnpm test", AutoTest.Detect(_dir)));
    }

    [Fact]
    public void The_users_choice_wins_and_can_switch_it_off()
    {
        Put("go.mod", "");
        var s = new Session { Cwd = _dir, Mode = "agent" };
        Assert.Equal("go test ./...", AutoTest.Command(s));
        AutoTest.Save(_dir + Path.DirectorySeparatorChar, "make check", false);
        Assert.Equal("make check", AutoTest.Command(s));
        // a parallel agent works in a copy: the choice made for the project holds
        Assert.Equal("make check", AutoTest.Command(new Session { Cwd = TestSetup.DataDir, WorktreeRoot = _dir, Mode = "agent" }));
        AutoTest.Save(_dir, "", true);
        Assert.Equal("", AutoTest.Command(s));
        AutoTest.Save(_dir, "", false);
        Assert.Empty(St.ProjectTests);
        s.Mode = "plan";
        Assert.Equal("", AutoTest.Command(s));
        s.Mode = "agent";
        St.AutoTest = false;
        Assert.Equal("", AutoTest.Command(s));
    }

    [Fact]
    public void Three_corrections_then_it_stops()
    {
        var t = new AutoTest.Turn();
        Assert.False(t.Due);
        t.Changed("README.md");
        Assert.False(t.Due);
        t.Changed("tests/a.test.js");           // written before any failure: part of the work
        for (int i = 1; i <= AutoTest.MaxFixes; i++)
        {
            Assert.True(t.Due);
            var (text, shown, end) = t.Ran(new("x", 1), true);
            Assert.False(end);
            Assert.Contains("corrige-la", text);
            Assert.Null(shown["edited"]);
            Assert.False(t.Due);                // no change since: running again would say the same
            t.Changed("src/a.js");
        }
        t.Changed("tests/a.test.js");
        var last = t.Ran(new("x", 1), true);
        Assert.Contains("Ne modifie plus rien", last.Text);
        Assert.Equal("tests/a.test.js", last.Shown["edited"]![0]!.ToString());
        t.Changed("src/a.js");
        Assert.False(t.Due);
    }

    [Fact]
    public void Runs_of_the_agent_itself_do_not_count()
    {
        var t = new AutoTest.Turn();
        for (int i = 0; i < 10; i++) { t.Changed("a.js"); Assert.Equal("x", t.Ran(new("x", 1), false).Text); }
        t.Changed("a.js");
        Assert.True(t.Due);
        Assert.True(t.Ran(new("x", null), true).End);
        t.Changed("a.js");
        Assert.False(t.Due);
    }

    // ------------------------------------------------------------------ the whole loop, with a fake API and real commands

    sealed class Host : IAgentHost
    {
        public readonly ConcurrentQueue<JsonNode> Approvals = new();
        public void Emit(string ev, JsonNode? data) { if (ev == "tool.approval") Approvals.Enqueue(data!); }
        public void SyncSoon() { }
    }

    /// <summary>Plays the model: each answer is a list of (tool, args), empty = "Fini.".</summary>
    async Task<(Session S, List<string> Approvals, int Calls)> Play(Queue<(string, JsonObject)[]> answers, Func<string, string>? approve = null, string message = "Corrige add")
    {
        var probe = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        using var http = new HttpListener();
        http.Prefixes.Add($"http://127.0.0.1:{port}/");
        http.Start();
        var calls = 0;
        _ = Task.Run(async () =>
        {
            while (true)
            {
                HttpListenerContext c;
                try { c = await http.GetContextAsync(); } catch { return; }
                if (!c.Request.Url!.AbsolutePath.EndsWith("/chat/completions")) { c.Response.StatusCode = 404; c.Response.Close(); continue; }
                calls++;
                var next = answers.Count > 0 ? answers.Dequeue() : [];
                var delta = new JsonObject { ["role"] = "assistant", ["content"] = next.Length == 0 ? "Fini." : "" };
                if (next.Length > 0) delta["tool_calls"] = new JsonArray(next.Select((x, i) => (JsonNode)new JsonObject
                {
                    ["index"] = i, ["id"] = $"c{calls}_{i}", ["type"] = "function",
                    ["function"] = new JsonObject { ["name"] = x.Item1, ["arguments"] = x.Item2.ToJsonString() },
                }).ToArray());
                var line = new JsonObject { ["choices"] = new JsonArray(new JsonObject { ["index"] = 0, ["delta"] = delta }) };
                c.Response.ContentType = "text/event-stream";
                c.Response.OutputStream.Write(Encoding.UTF8.GetBytes($"data: {line.ToJsonString()}\n\ndata: [DONE]\n\n"));
                c.Response.Close();
            }
        });
        var (oldUrl, oldKey) = (Environment.GetEnvironmentVariable("CAMRA_BASE_URL"), Environment.GetEnvironmentVariable("CAMRA_API_KEY"));
        var (web, mcp) = (St.WebTools, St.McpServers);
        var site = St.SiteUrl;
        Environment.SetEnvironmentVariable("CAMRA_BASE_URL", $"http://127.0.0.1:{port}/v1");
        Environment.SetEnvironmentVariable("CAMRA_API_KEY", "test");
        St.SiteUrl = $"http://127.0.0.1:{port}";
        St.McpServers = new();
        try
        {
            var host = new Host();
            var agent = new Agent(host);
            var s = Store.Instance.CreateSession(_dir);
            s.Mode = "agent";
            var asked = new List<string>();
            agent.Send(s, message, null);
            for (var i = 0; agent.IsRunning(s.Id); i++)
            {
                if (i > 6000) throw new TimeoutException("tour trop long");
                while (host.Approvals.TryDequeue(out var d))
                {
                    var name = d["name"]!.ToString();
                    asked.Add(name);
                    agent.Approve(s.Id, d["callId"]!.ToString(), approve?.Invoke(name) ?? "allow");
                }
                await Task.Delay(20);
            }
            Assert.Null(s.Messages.OfType<JsonObject>().FirstOrDefault(m => m["error"] != null)?["error"]?.ToString());
            return (s, asked, calls);
        }
        finally
        {
            Environment.SetEnvironmentVariable("CAMRA_BASE_URL", oldUrl);
            Environment.SetEnvironmentVariable("CAMRA_API_KEY", oldKey);
            St.SiteUrl = site;
            St.McpServers = mcp;
            http.Stop();
        }
    }

    static (string, JsonObject)[] Write(string path, string content) => [("write_file", new JsonObject { ["path"] = path, ["content"] = content })];
    static List<JsonObject> Tests(Session s) => s.Messages.OfType<JsonObject>().Where(m => m["tests"] != null).ToList();

    /// <summary>The "tests" of the project: they pass once valeur.js holds "bon".</summary>
    void Project() => AutoTest.Save(_dir, OperatingSystem.IsWindows()
        ? "if ((Get-Content valeur.js) -eq 'bon') { echo 'tout passe' } else { echo 'attendu bon'; exit 1 }"
        : "if [ \"$(cat valeur.js)\" = bon ]; then echo 'tout passe'; else echo 'attendu bon'; exit 1; fi", false);

    [Fact]
    public async Task A_failure_goes_back_to_the_agent_until_the_tests_pass()
    {
        Project();
        var (s, asked, calls) = await Play(new([Write("valeur.js", "faux"), [], Write("valeur.js", "bon"), []]));
        var runs = Tests(s);
        Assert.Equal(["fail", "ok"], runs.Select(r => r["tests"]!["state"]!.ToString()));
        Assert.Contains("attendu bon", runs[0]["content"]!.ToString());
        Assert.Equal(1, asked.Count(a => a == "run_command"));      // one yes is enough for the turn
        Assert.Equal(4, calls);                                     // nothing is asked to the model once the tests pass
        Assert.Equal("tool", s.Messages[^1]!["role"]!.ToString());
    }

    [Fact]
    public async Task It_gives_up_after_the_limit_and_says_so()
    {
        Project();
        St.AutoAccept = true;
        var answers = new Queue<(string, JsonObject)[]>();
        for (int i = 0; i < 8; i++) { answers.Enqueue(Write("valeur.js", "faux" + i)); answers.Enqueue([]); }
        var (s, asked, _) = await Play(answers);
        Assert.Empty(asked);
        Assert.Equal(AutoTest.MaxFixes + 1, Tests(s).Count);
        Assert.Contains("Ne modifie plus rien", Tests(s)[^1]["content"]!.ToString());
    }

    [Fact]
    public async Task A_refusal_ends_the_answer_and_nothing_runs()
    {
        Project();
        var (s, asked, calls) = await Play(new([Write("valeur.js", "faux"), []]), n => n == "run_command" ? "deny" : "allow");
        Assert.Equal(["write_file", "run_command"], asked);
        Assert.Empty(Tests(s));
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task Nothing_runs_when_no_code_changed()
    {
        Project();
        St.AutoAccept = true;
        var (s, _, calls) = await Play(new([Write("notes.md", "x"), []]));
        Assert.Empty(Tests(s));
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task The_end_of_a_long_output_is_kept()
    {
        var r = await AutoTest.Run(OperatingSystem.IsWindows()
            ? "1..9000 | ForEach-Object { \"ligne $_ ..............................\" }; exit 3"
            : "for i in $(seq 9000); do echo \"ligne $i ..............................\"; done; exit 3", _dir, "", CancellationToken.None);
        Assert.Equal(3, r.Exit);
        Assert.Contains("ligne 9000 ", r.Text);
        Assert.EndsWith("[code de sortie 3]", r.Text);
        Assert.True(r.Text.Length < 13000);
    }
}
