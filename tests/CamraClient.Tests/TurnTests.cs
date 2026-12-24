using System.Net;
using System.Text;
using System.Text.Json.Nodes;

namespace CamraClient.Tests;

/// <summary>What must hold when a turn is long, cut, or disturbed.</summary>
[Collection("settings")]
public class TurnTests
{
    static string Folder() => Directory.CreateDirectory(Path.Combine(TestSetup.DataDir, "turn-" + Guid.NewGuid().ToString("N")[..6])).FullName;
    static (string, JsonObject) List => ("list_dir", new JsonObject { ["path"] = "." });
    static (string, JsonObject) Shell(string command) => ("run_command", new JsonObject { ["command"] = command });
    static readonly string Wait = OperatingSystem.IsWindows() ? "Start-Sleep 2" : "sleep 2";

    [Fact]
    public async Task A_shell_command_never_lands_between_a_tool_call_and_its_result()
    {
        var (s, _, _) = await FakeModel.Play(Folder(), new([[Shell(Wait)]]), during: (agent, s) => agent.RunShell(s, "echo salut"));
        Assert.Equal("user assistant tool assistant user", string.Join(' ', s.Messages.Select(m => m!["role"]!.ToString())));
        Assert.Contains("salut", s.Messages[^1]!["shellOutput"]!.ToString());
    }

    [Fact]
    public async Task Two_messages_at_once_start_one_answer()
    {
        var (s, _, calls) = await FakeModel.Play(Folder(), new([]), during: (agent, s) =>
        {
            Assert.Throws<InvalidOperationException>(() => agent.Send(s, "encore", null));
            return Task.CompletedTask;
        });
        Assert.Equal((2, 1), (s.Messages.Count, calls));
    }

    [Fact]
    public async Task An_answer_cut_by_its_length_is_marked()
    {
        var (s, _, _) = await FakeModel.Play(Folder(), new([]), write: ("function a() { ret", "length"));
        Assert.Equal("length", s.Messages[^1]!["cut"]!.ToString());
        (s, _, _) = await FakeModel.Play(Folder(), new([]), write: ("Voilà.", "stop"));
        Assert.Null(s.Messages[^1]!["cut"]);
    }

    [Fact]
    public async Task The_limit_of_steps_is_said()
    {
        var (s, _, calls) = await FakeModel.Play(Folder(), new(Enumerable.Repeat(new[] { List }, 80)));
        Assert.Equal(60, calls);
        Assert.Equal(("assistant", "steps"), (s.Messages[^1]!["role"]!.ToString(), s.Messages[^1]!["cut"]!.ToString()));
    }

    [Fact]
    public async Task Closing_the_app_stops_and_keeps_the_answer()
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var (s, _, _) = await FakeModel.Play(Folder(), new([[Shell(OperatingSystem.IsWindows() ? "Start-Sleep 60" : "sleep 60")]]), during: async (agent, s) =>
        {
            while (!Tools.Procs.Values.Any(p => p.SessionId == s.Id)) await Task.Delay(20);
            await agent.StopAll(TimeSpan.FromSeconds(10));
            Assert.False(agent.AnyRunning);
        });
        Assert.True(clock.Elapsed.TotalSeconds < 40);
        Assert.True(Store.Instance.Stamp(s.Id) > 0);
    }

    [Fact]
    public async Task A_search_ignores_looping_links_and_can_be_stopped()
    {
        var dir = Folder();
        File.WriteAllText(Path.Combine(dir, "a.txt"), "trouve-moi");
        try { for (var i = 0; i < 4; i++) Directory.CreateSymbolicLink(Path.Combine(dir, "boucle" + i), dir); }
        catch (IOException) { } // Windows without the right to create links
        try
        {
            Assert.Single(Tools.Walk(dir, "*"));
            var s = Store.Instance.CreateSession(dir);
            var args = new JsonObject { ["pattern"] = "trouve", ["path"] = "." };
            Assert.Contains("a.txt:1", await Tools.Execute("search", args, s, CancellationToken.None));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Tools.Execute("search", args, s, new CancellationToken(true)));
        }
        finally // other tests list the whole data folder and would follow the loop
        {
            foreach (var d in Directory.GetDirectories(dir, "boucle*")) Directory.Delete(d);
        }
    }

    /// <summary>A server that sends the start of an answer, then nothing.</summary>
    static HttpListener Mute(string type, string start, out int port)
    {
        var http = FreePort.Listen(out port);
        _ = Task.Run(async () =>
        {
            while (true)
            {
                HttpListenerContext c;
                try { c = await http.GetContextAsync(); } catch { return; }
                c.Response.ContentType = type;
                c.Response.SendChunked = true;
                await c.Response.OutputStream.WriteAsync(Encoding.UTF8.GetBytes(start));
                await c.Response.OutputStream.FlushAsync();
            }
        });
        return http;
    }

    [Fact]
    public async Task A_dead_connection_ends_the_answer()
    {
        using var http = Mute("text/event-stream", "data: {\"choices\":[{\"delta\":{\"content\":\"Bon\"}}]}\n\n", out var port);
        var (url, key, silence) = (Environment.GetEnvironmentVariable("CAMRA_BASE_URL"), Environment.GetEnvironmentVariable("CAMRA_API_KEY"), ApiClient.Silence);
        Environment.SetEnvironmentVariable("CAMRA_BASE_URL", $"http://127.0.0.1:{port}/v1");
        Environment.SetEnvironmentVariable("CAMRA_API_KEY", "test");
        ApiClient.Silence = TimeSpan.FromSeconds(1);
        try
        {
            var got = "";
            var ex = await Assert.ThrowsAsync<ApiException>(() => ApiClient.StreamChat(new JsonObject { ["model"] = "camra-gpt" }, t => got += t, _ => { }, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(20)));
            Assert.Equal((504, "Bon"), (ex.Status, got));
        }
        finally
        {
            ApiClient.Silence = silence;
            Environment.SetEnvironmentVariable("CAMRA_BASE_URL", url);
            Environment.SetEnvironmentVariable("CAMRA_API_KEY", key);
        }
    }

    [Fact]
    public async Task A_page_that_never_ends_is_given_up()
    {
        using var http = Mute("text/html", "<p>Bon", out var port);
        var limit = Features.PageTimeout;
        Features.PageTimeout = TimeSpan.FromSeconds(1);
        try { Assert.StartsWith("Erreur", await Features.WebFetch($"http://127.0.0.1:{port}/", CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(20))); }
        finally { Features.PageTimeout = limit; }
    }

    [Fact]
    public void A_branch_does_not_count_the_tokens_twice()
    {
        var s = Store.Instance.CreateSession("");
        s.Messages.Add(new JsonObject { ["role"] = "user", ["content"] = "a" });
        s.Messages.Add(new JsonObject { ["role"] = "assistant", ["content"] = "b", ["usage"] = new JsonObject { ["prompt"] = 10, ["completion"] = 5 } });
        var b = Rewind.Branch(s, 2, false);
        Assert.Null(b.Messages[1]!["usage"]);
        Assert.NotNull(s.Messages[1]!["usage"]);
    }

    [Fact]
    public void Deleting_a_conversation_deletes_its_copies_of_files()
    {
        var file = Path.Combine(Folder(), "a.txt");
        File.WriteAllText(file, "avant");
        var s = Store.Instance.CreateSession(Path.GetDirectoryName(file));
        Changes.Record(s, file, "write_file");
        var copies = Path.Combine(Store.Instance.DataDir, "changes", s.Id);
        Assert.True(Directory.Exists(copies));
        Store.Instance.DeleteSession(s.Id);
        Assert.False(Directory.Exists(copies));
        Assert.True(File.Exists(file));
    }
}
