using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;

namespace CamraClient.Tests;

/// <summary>What the app does when something around it fails: network that goes silent, disk that refuses, server that never answers, git hook that stays.</summary>
[Collection("settings")]
public sealed class FailureTests : IDisposable
{
    static Settings St => Store.Instance.Settings;
    readonly (int, bool, long, List<McpServerConfig>, string) _old = (St.SummaryAt, St.AutoCompact, St.MessageCap, St.McpServers, St.SiteUrl);
    readonly (string?, string?) _env = (Environment.GetEnvironmentVariable("CAMRA_BASE_URL"), Environment.GetEnvironmentVariable("CAMRA_API_KEY"));
    readonly TimeSpan _idle = Net.Idle;
    readonly string _dir = Directory.CreateDirectory(Path.Combine(TestSetup.DataDir, "fail-" + Guid.NewGuid().ToString("N")[..8])).FullName;
    readonly string _language = St.Language;
    HttpListener? _http;

    public FailureTests() => St.Language = "fr";

    public void Dispose()
    {
        St.Language = _language;
        (St.SummaryAt, St.AutoCompact, St.MessageCap, St.McpServers, St.SiteUrl) = _old;
        Environment.SetEnvironmentVariable("CAMRA_BASE_URL", _env.Item1);
        Environment.SetEnvironmentVariable("CAMRA_API_KEY", _env.Item2);
        Net.Idle = _idle;
        _http?.Close();
    }

    sealed class Host : IAgentHost
    {
        public readonly ConcurrentQueue<(string Name, JsonNode? Data)> Events = new();
        public void Emit(string ev, JsonNode? data) => Events.Enqueue((ev, data?.DeepClone()));
        public void SyncSoon() { }
        public JsonNode? End => Events.LastOrDefault(e => e.Name == "turn.end").Data;
    }

    /// <summary>A fake model; <paramref name="answer"/> receives the request and closes the response.</summary>
    void Serve(Action<HttpListenerContext, JsonObject> answer)
    {
        _http = FreePort.Listen(out var port);
        var http = _http;
        _ = Task.Run(async () =>
        {
            while (true)
            {
                HttpListenerContext c;
                try { c = await http.GetContextAsync(); } catch { return; }
                if (!c.Request.Url!.AbsolutePath.EndsWith("/chat/completions")) { c.Response.StatusCode = 404; c.Response.Close(); continue; }
                using var r = new StreamReader(c.Request.InputStream, Encoding.UTF8);
                answer(c, JsonNode.Parse(await r.ReadToEndAsync())!.AsObject());
            }
        });
        Environment.SetEnvironmentVariable("CAMRA_BASE_URL", $"http://127.0.0.1:{port}/v1");
        Environment.SetEnvironmentVariable("CAMRA_API_KEY", "test");
        St.SiteUrl = $"http://127.0.0.1:{port}";
    }

    static void Say(HttpListenerContext c, string text, string end = "data: [DONE]\n\n")
    {
        var line = new JsonObject { ["choices"] = new JsonArray(new JsonObject { ["index"] = 0, ["delta"] = new JsonObject { ["content"] = text }, ["finish_reason"] = null }) };
        c.Response.ContentType = "text/event-stream";
        c.Response.OutputStream.Write(Encoding.UTF8.GetBytes($"data: {line.ToJsonString()}\n\n{end}"));
        c.Response.Close();
    }

    static bool IsSummary(JsonObject request) => request["messages"]![0]!["content"]!.ToString().StartsWith("Tu résumes");
    static JsonObject Msg(string role, string text) => new() { ["role"] = role, ["content"] = text };

    static async Task<bool> Until(Func<bool> done, double seconds)
    {
        for (var t = Stopwatch.StartNew(); t.Elapsed.TotalSeconds < seconds; await Task.Delay(25)) if (done()) return true;
        return done();
    }

    async Task<(Session S, Host Host, Agent Agent)> Turn(string mode = "chat", Action<Session>? setup = null, bool wait = true)
    {
        var host = new Host();
        var agent = new Agent(host);
        var s = Store.Instance.CreateSession(_dir);
        s.Mode = mode;
        setup?.Invoke(s);
        agent.Send(s, "Ma question", null);
        if (wait) await Until(() => !agent.IsRunning(s.Id) && host.End != null, 15);
        return (s, host, agent);
    }

    // ------------------------------------------------------------------ network

    [Fact]
    public async Task A_download_that_goes_silent_is_given_up()
    {
        Net.Idle = TimeSpan.FromSeconds(1);
        using var http = FreePort.Listen(out var port);
        var open = new ConcurrentBag<HttpListenerContext>(); // kept: the garbage collector must not close them
        _ = Task.Run(async () =>
        {
            while (true)
            {
                HttpListenerContext c;
                try { c = await http.GetContextAsync(); } catch { return; }
                open.Add(c);
                c.Response.ContentLength64 = 1_000_000;
                c.Response.OutputStream.Write(new byte[1000]);
                c.Response.OutputStream.Flush();
            }
        });
        var url = $"http://127.0.0.1:{port}/x";
        var update = Updater.Fetch(new JsonObject { ["url"] = url, ["sha256"] = new string('a', 64) }, Path.Combine(_dir, "app.part"), null, CancellationToken.None);
        var tool = ReverseTools.Download(url, new string('a', 64), Path.Combine(_dir, "tool"), CancellationToken.None);
        Assert.True(await Until(() => update.IsCompleted && tool.IsCompleted, 10), "still waiting");
        Assert.Contains("plus rien reçu", (await Assert.ThrowsAsync<Exception>(() => update)).Message);
        await Assert.ThrowsAsync<IOException>(() => tool);
    }

    [Fact]
    public async Task An_answer_cut_before_its_end_is_an_error_and_what_came_is_kept()
    {
        Serve((c, _) => Say(c, "1. Ouvre le", ""));
        var (s, host, _) = await Turn();
        Assert.Contains("coupée", host.End!["error"]!.ToString());
        Assert.Contains(s.Messages, m => m!["content"]?.ToString().Contains("1. Ouvre le") == true);
    }

    [Theory]
    [InlineData("data: [DONE]\n\n")]
    [InlineData("data: {\"choices\":[{\"index\":0,\"delta\":{},\"finish_reason\":\"stop\"}]}\n\n")]
    [InlineData("data: {\"choices\":[],\"usage\":{\"prompt_tokens\":10,\"completion_tokens\":2}}\n\n")]
    public async Task Any_sign_of_the_end_is_enough(string end)
    {
        Serve((c, _) => Say(c, "Complet.", end));
        var (s, host, _) = await Turn();
        Assert.Null(host.End!["error"]);
        Assert.Equal("Complet.", s.Messages[^1]!["content"]!.ToString());
    }

    [Fact]
    public async Task A_failed_summary_does_not_prevent_the_answer()
    {
        (St.SummaryAt, St.AutoCompact, St.MessageCap) = (60_000, true, 0);
        int summaries = 0, asked = 0;
        Serve((c, r) =>
        {
            if (IsSummary(r)) { summaries++; c.Response.StatusCode = 503; c.Response.Close(); }
            else { asked++; Say(c, "Réponse"); }
        });
        var (s, host, _) = await Turn(setup: s => { for (var i = 0; i < 8; i++) { s.Messages.Add(Msg("user", string.Concat(Enumerable.Repeat("mot ", 10_000)))); s.Messages.Add(Msg("assistant", "ok")); } });
        Assert.Null(host.End!["error"]);
        Assert.Equal((1, 1), (summaries, asked));
        Assert.Equal("Réponse", s.Messages[^1]!["content"]!.ToString());
    }

    [Theory]
    [InlineData("Bonjour, j'ai corrigé la fonction qui créait l'erreur à l'écran. ")]
    [InlineData("Привет, я исправил функцию, которая вызывала ошибку на экране. ")]
    [InlineData("<div class=\"a\">L'app & <b>toi</b></div>")]
    public void The_size_of_a_text_does_not_depend_on_how_json_writes_it(string text)
    {
        var real = Encoding.UTF8.GetByteCount(text) / 4;
        Assert.InRange(Agent.Estimate(JsonValue.Create(text)), real, real + 3);
    }

    // ------------------------------------------------------------------ disk

    [Fact]
    public async Task The_answer_ends_even_if_the_conversation_cannot_be_written()
    {
        var blocked = "";
        Serve((c, _) => { Directory.CreateDirectory(blocked); Say(c, "Bonjour"); });
        var (s, host, _) = await Turn(setup: s =>
        {
            Store.Instance.SaveSession(s);
            blocked = Directory.GetFiles(TestSetup.DataDir, s.Id + ".json", SearchOption.AllDirectories)[0] + ".tmp"; // a folder there: writing fails
        });
        Directory.Delete(blocked);
        Assert.NotNull(host.End);
        Assert.Contains("enregistr", host.End["error"]!.ToString());
        Assert.Contains(host.Events, e => e.Name == "msg.append" && e.Data!["message"]!["error"]?.ToString().Contains("enregistr") == true); // seen on screen
    }

    [Fact]
    public async Task A_file_held_for_a_moment_is_written_all_the_same()
    {
        var s = Store.Instance.CreateSession(_dir);
        var tmp = Directory.GetFiles(TestSetup.DataDir, s.Id + ".json", SearchOption.AllDirectories)[0] + ".tmp";
        Directory.CreateDirectory(tmp);
        var free = Task.Run(async () => { await Task.Delay(150); Directory.Delete(tmp); });
        s.Title = "après";
        Store.Instance.SaveSession(s);
        await free;
        Assert.Equal("après", JsonNode.Parse(File.ReadAllText(tmp[..^4]))!["title"]!.ToString());
    }

    [Fact]
    public async Task A_few_lines_of_a_huge_log_do_not_load_it_whole()
    {
        var p = Path.Combine(_dir, "gros.log");
        using (var w = new StreamWriter(p, false, Encoding.Latin1)) for (var i = 1; i <= 600_000; i++) w.WriteLine($"2026-12-29 12:00:00 INFO ligne terminée numéro {i}");
        Task<string> Read(int offset) => Tools.Execute("read_file", new JsonObject { ["path"] = p, ["offset"] = offset, ["limit"] = 2 }, new Session { Cwd = _dir, Mode = "agent" }, default);
        var before = GC.GetTotalAllocatedBytes();
        var text = await Read(3);
        Assert.InRange(GC.GetTotalAllocatedBytes() - before, 0, 10_000_000);
        Assert.Equal("3\t2026-12-29 12:00:00 INFO ligne terminée numéro 3\n4\t2026-12-29 12:00:00 INFO ligne terminée numéro 4\n", text);
        Assert.Contains("600000", await Read(700_000));
        File.Delete(p);
        File.WriteAllText(p = Path.Combine(_dir, "petit.txt"), "a\nb\n");
        Assert.Equal("(rien après la ligne 2)", await Read(9));
    }

    // ------------------------------------------------------------------ programs

    [Fact]
    public async Task Stop_works_while_a_tool_server_never_answers_and_the_next_message_does_not_wait()
    {
        var mute = OperatingSystem.IsWindows() ? new McpServerConfig { Name = "muet", Command = "ping", Args = ["-n", "300", "127.0.0.1"], Enabled = true }
            : new McpServerConfig { Name = "muet", Command = "/bin/sleep", Args = ["300"], Enabled = true };
        St.McpServers = [mute];
        McpConfig.Save();
        Mcp.StartLimit = TimeSpan.FromSeconds(3);
        try
        {
            Serve((c, _) => Say(c, "ok"));
            var (s, host, agent) = await Turn("agent", wait: false);
            await Task.Delay(300);
            agent.Stop(s.Id);
            Assert.True(await Until(() => !agent.IsRunning(s.Id), 1.5), "Stop had no effect");
            Assert.True(await Until(() => Mcp.Instance.Status()[0]!["status"]!.ToString() == "error", 10));
            var t = Stopwatch.StartNew();
            var (_, second, _) = await Turn("agent");
            Assert.Null(second.End!["error"]);
            Assert.True(t.Elapsed < TimeSpan.FromSeconds(2.5), "waited again: " + t.Elapsed);
        }
        finally
        {
            Mcp.StartLimit = TimeSpan.FromSeconds(180);
            Mcp.Instance.StopAll();
            St.McpServers = _old.Item4;
            McpConfig.Save();
        }
    }

    async Task<string> G(string cwd, params string[] args)
    {
        var (c, o) = await Features.Git(cwd, args);
        Assert.True(c == 0, string.Join(' ', args) + "\n" + o);
        return o.Trim();
    }

    async Task Repo()
    {
        await G(_dir, "init", "-b", "main");
        await G(_dir, "config", "user.name", "Test");
        await G(_dir, "config", "user.email", "test@example.com");
        File.WriteAllText(Path.Combine(_dir, "a.txt"), "a\n");
        await G(_dir, "add", "-A");
        await G(_dir, "commit", "-m", "Premier");
    }

    [Fact]
    public async Task A_git_hook_that_leaves_a_program_running_does_not_hold_the_app()
    {
        await Repo();
        var hook = Path.Combine(_dir, ".git", "hooks", "post-commit");
        File.WriteAllText(hook, "#!/bin/sh\necho fait\nsleep 25 &\n");
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(hook, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        File.WriteAllText(Path.Combine(_dir, "a.txt"), "z");
        var t = Stopwatch.StartNew();
        var (code, text) = await Features.Exec("git", _dir, TimeSpan.FromSeconds(20), "commit", "-am", "m");
        Assert.InRange(t.Elapsed.TotalSeconds, 0, 15);
        Assert.Equal(0, code);
        Assert.Contains("fait", text);
    }

    // ------------------------------------------------------------------ copies of the project

    [Fact]
    public async Task Merging_a_copy_keeps_new_secrets_out_of_git_without_losing_them()
    {
        await Repo();
        File.WriteAllText(Path.Combine(_dir, "server.key"), "du projet");
        var s = await ParallelAgents.InCopy(_dir, "w", "camra-gpt", "t", "g");
        File.WriteAllText(Path.Combine(s.Worktree, ".env"), "API_KEY=secret");
        File.WriteAllText(Path.Combine(s.Worktree, "server.key"), "de l'agent");
        File.WriteAllText(Path.Combine(s.Worktree, "b.txt"), "b");
        Assert.Contains(".env", await Features.WorktreeKeep(s));
        Assert.Equal("a.txt b.txt", (await G(_dir, "ls-files")).Replace("\r", "").Replace("\n", " "));
        Assert.Equal("API_KEY=secret", File.ReadAllText(Path.Combine(_dir, ".env")));
        Assert.Equal("du projet", File.ReadAllText(Path.Combine(_dir, "server.key")));
        Assert.Equal("de l'agent", File.ReadAllText(Path.Combine(_dir, "server.key.agent")));
        Assert.Equal([".env", "server.key", "server.key.agent"], (await GitPublish.Secrets(_dir)).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task A_copy_with_only_a_secret_can_be_merged()
    {
        await Repo();
        var s = await ParallelAgents.InCopy(_dir, "w", "camra-gpt", "t", "g");
        File.WriteAllText(Path.Combine(s.Worktree, ".env"), "API_KEY=secret");
        await Features.WorktreeKeep(s);
        Assert.True(File.Exists(Path.Combine(_dir, ".env")));
    }

    [Fact]
    public async Task Only_a_real_conflict_is_called_a_conflict()
    {
        await Repo();
        var s = await ParallelAgents.InCopy(_dir, "w", "camra-gpt", "t", "g");
        File.WriteAllText(Path.Combine(s.Worktree, "neuf.txt"), "agent");
        File.WriteAllText(Path.Combine(_dir, "neuf.txt"), "pas dans git");     // git refuses to overwrite it: not a conflict
        Assert.StartsWith("Fusion impossible", (await Assert.ThrowsAsync<Exception>(() => Features.WorktreeKeep(s))).Message);
        await G(_dir, "add", "-A");
        await G(_dir, "commit", "-m", "neuf");
        Assert.StartsWith("Conflit", (await Assert.ThrowsAsync<Exception>(() => Features.WorktreeKeep(s))).Message);
        s.WorktreeRoot = Path.Combine(_dir, "parti");
        Assert.Contains("introuvable", (await Assert.ThrowsAsync<Exception>(() => Features.WorktreeKeep(s))).Message);
    }

    [Fact]
    public async Task Agents_of_a_team_started_twice_can_all_be_merged_after_the_lead_is_gone()
    {
        await Repo();
        var lead = await Swarm.Create(_dir, "t", "camra-gpt", "camra-gpt", "camra-gpt", true);
        var first = await Swarm.Worker(lead, 1, "a", "a");
        lead.Swarm!.Workers = [new() { Id = first.Id }];
        File.WriteAllText(Path.Combine(first.Worktree, "un.txt"), "1");
        lead.Swarm.Workers = [];                                                 // stopped, then asked again
        var second = await Swarm.Worker(lead, 2, "b", "b");
        lead.Swarm.Workers.Add(new() { Id = second.Id });
        Swarm.Leave(lead);
        await ParallelAgents.Drop(lead, lead.WorktreeRoot);
        await Features.WorktreeKeep(first);
        Assert.True(File.Exists(Path.Combine(_dir, "un.txt")));
        await ParallelAgents.Drop(first, first.WorktreeRoot);
        await ParallelAgents.Drop(second, second.WorktreeRoot);
    }

    // ------------------------------------------------------------------ settings

    [Fact]
    public void A_list_of_the_settings_is_replaced_never_changed_in_place()
    {
        var (rules, tests) = (St.CommandRules, St.ProjectTests);
        int r = rules.Count, t = tests.Count;
        Assert.True(Permissions.Add(_dir, "git status", "git status"));
        AutoTest.Save(_dir, "npm test", false);
        Assert.Equal((r, t), (rules.Count, tests.Count));                        // a save on another thread may be reading them
        Assert.True(Permissions.Allowed(_dir, "git status"));
        Assert.Equal("npm test", AutoTest.Choice(_dir)!.Command);
        St.CommandRules = rules;
        St.ProjectTests = tests;
    }
}
