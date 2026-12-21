using System.Text.Json.Nodes;

namespace CamraClient.Tests;

/// <summary>What camra.fr/app/ may ask the PC directly (RemoteCalls.cs): never anything outside the remote-control folder.</summary>
[Collection("settings")]
public class RemoteCallsTests : IDisposable
{
    readonly string _base = Path.Combine(Path.GetTempPath(), "camra-calls-" + Guid.NewGuid().ToString("N")[..8]);
    readonly string _root, _outside;
    readonly RemoteCalls _calls;

    public RemoteCallsTests()
    {
        _root = Path.Combine(_base, "projet");
        _outside = Path.Combine(_base, "ailleurs");
        Directory.CreateDirectory(Path.Combine(_root, "src"));
        Directory.CreateDirectory(_outside);
        File.WriteAllText(Path.Combine(_root, "src", "a.txt"), "bonjour");
        File.WriteAllBytes(Path.Combine(_root, "img.bin"), [1, 0, 2]);
        File.WriteAllText(Path.Combine(_outside, "secret.txt"), "SECRET");
        var st = Store.Instance.Settings;
        st.RemoteFolder = _root;
        st.RemoteTerminal = false;
        st.SyncEnabled = true;
        st.Tasks.Clear();
        _calls = new RemoteCalls(new Agent(null!), null, null);
    }

    public void Dispose()
    {
        Store.Instance.Settings.RemoteFolder = "";
        Store.Instance.Settings.Tasks.Clear();
        Store.Instance.Settings.RemoteTerminal = false;
        Store.Instance.Settings.SyncEnabled = true;
        try
        {
            foreach (var f in Directory.GetFiles(_base, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal); // git objects are read-only
            Directory.Delete(_base, true);
        }
        catch { }
    }

    static Session New(string cwd, string mode = "agent")
    {
        var s = new Session { Cwd = cwd, Mode = mode, Model = "camra-gpt", Title = "t" };
        Store.Instance.ImportSession(s);
        return s;
    }

    Task<JsonNode?> Call(string method, params (string k, JsonNode? v)[] p)
    {
        var o = new JsonObject();
        foreach (var (k, v) in p) o[k] = v;
        return _calls.Run(method, o);
    }

    [Fact]
    public void Files_are_listed_and_read_in_the_folder_only()
    {
        var top = RemoteCalls.ListFolder(_root, "");
        Assert.Equal(new[] { "src", "img.bin" }, top["items"]!.AsArray().Select(x => (string)x!["name"]!));
        Assert.Equal("", (string)top["path"]!);
        Assert.Equal("bonjour", (string)RemoteCalls.ReadFile(_root, "src/a.txt")["text"]!);
        Assert.True((bool)RemoteCalls.ReadFile(_root, "img.bin")["binary"]!);
        foreach (var bad in new[] { "..", "../ailleurs", "src/../../ailleurs", _outside })
            Assert.Throws<UnauthorizedAccessException>(() => RemoteCalls.ListFolder(_root, bad));
        foreach (var bad in new[] { "../ailleurs/secret.txt", Path.Combine(_outside, "secret.txt"), "src/a.txt:flux" })
            Assert.Throws<UnauthorizedAccessException>(() => RemoteCalls.ReadFile(_root, bad));
    }

    [Fact]
    public void Links_are_neither_listed_nor_followed()
    {
        try { Directory.CreateSymbolicLink(Path.Combine(_root, "lien"), _outside); }
        catch { return; } // creating links needs developer mode / admin on Windows
        Assert.DoesNotContain("lien", RemoteCalls.ListFolder(_root, "")["items"]!.AsArray().Select(x => (string)x!["name"]!));
        Assert.Throws<UnauthorizedAccessException>(() => RemoteCalls.ReadFile(_root, "lien/secret.txt"));
    }

    [Fact]
    public void Changes_outside_the_folder_are_hidden_and_block_an_undo()
    {
        var s = New(_root);
        var a = Path.Combine(_root, "src", "a.txt");
        Changes.Record(s, a, "write_file");
        File.WriteAllText(a, "modifié");
        var list = RemoteCalls.ChangesList(_root, s.Id);
        Assert.Equal("src/a.txt", (string)list[0]!["path"]!);
        var id = (string)list[0]!["id"]!;
        var d = RemoteCalls.ChangesDiff(_root, s.Id, id);
        Assert.Equal("bonjour|modifié", $"{d["before"]}|{d["after"]}");

        var secret = Path.Combine(_outside, "secret.txt");
        Changes.Record(s, secret, "write_file");
        var hidden = (string)Changes.List(s.Id)[1]!["id"]!;
        Assert.Single(RemoteCalls.ChangesList(_root, s.Id));
        Assert.ThrowsAny<Exception>(() => RemoteCalls.ChangesDiff(_root, s.Id, hidden));
        Assert.ThrowsAny<Exception>(() => RemoteCalls.ChangesRevert(_root, s.Id, id)); // would also restore the other one
        Assert.Equal("modifié", File.ReadAllText(a));
    }

    [Fact]
    public void Undo_restores_the_file()
    {
        var s = New(_root);
        var a = Path.Combine(_root, "src", "a.txt");
        Changes.Record(s, a, "write_file");
        File.WriteAllText(a, "modifié");
        Assert.Equal(1, RemoteCalls.ChangesRevert(_root, s.Id, (string)Changes.List(s.Id)[0]!["id"]!));
        Assert.Equal("bonjour", File.ReadAllText(a));
    }

    [Fact]
    public async Task Git_needs_the_whole_repository_in_the_folder()
    {
        Assert.False((bool)(await RemoteCalls.GitStatus(_root, ""))["repo"]!);
        // a repository below: offered, then usable
        var app = Path.Combine(_root, "app");
        Directory.CreateDirectory(Path.Combine(app, "lib"));
        if ((await Features.Git(app, "init")).code != 0) return; // no git here
        Assert.Equal("app", (string)(await RemoteCalls.GitStatus(_root, ""))["repos"]![0]!);
        File.WriteAllText(Path.Combine(app, "x.txt"), "x");
        var st = await RemoteCalls.GitStatus(_root, "app/lib");
        Assert.Equal("app|x.txt", $"{st["path"]}|{st["files"]![0]!["path"]}");
        // a repository that starts above the folder: "git add -A" would take files from outside
        await Features.Git(_base, "init");
        Assert.False((bool)(await RemoteCalls.GitStatus(_root, "src"))["repo"]!);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Call("git.commit", ("path", "src"), ("message", "x")));
        await Assert.ThrowsAnyAsync<Exception>(() => Call("git.branch", ("path", "app"), ("name", "--force")));
    }

    [Fact]
    public async Task Conversations_of_other_folders_stay_on_the_pc()
    {
        var inside = New(Path.Combine(_root, "src"));
        var outside = New(_outside);
        var chat = New(_outside, "chat");
        Assert.Equal(inside.Id, (string)(await Call("session.get", ("id", inside.Id)))!["id"]!);
        await Assert.ThrowsAnyAsync<Exception>(() => Call("session.get", ("id", outside.Id)));
        await Assert.ThrowsAnyAsync<Exception>(() => Call("changes.list", ("id", outside.Id)));
        // a synced chat is visible, but cannot become an agent in its folder
        await Call("session.get", ("id", chat.Id));
        await Assert.ThrowsAnyAsync<Exception>(() => Call("session.update", ("id", chat.Id), ("mode", "agent")));
        Assert.Equal("chat", chat.Mode);
        Store.Instance.Settings.SyncEnabled = false;
        await Assert.ThrowsAnyAsync<Exception>(() => Call("session.get", ("id", chat.Id)));
        // the folder and the automatic approval are not among what can be changed
        await Call("session.update", ("id", inside.Id), ("title", "Nouveau"), ("mode", "plan"), ("cwd", _outside), ("autoApprove", true));
        Assert.Equal($"Nouveau|plan|{Path.Combine(_root, "src")}|False", $"{inside.Title}|{inside.Mode}|{inside.Cwd}|{inside.AutoApprove}");
    }

    [Fact]
    public async Task A_big_conversation_is_sent_without_its_oldest_messages()
    {
        var s = New(_root);
        for (var i = 0; i < 8; i++) s.Messages.Add(new JsonObject { ["role"] = "assistant", ["content"] = i + new string('x', 100_000) });
        s.Messages.Add(new JsonObject { ["role"] = "tool", ["content"] = new string('y', 50_000) });
        var r = (await Call("session.get", ("id", s.Id)))!;
        Assert.True(r.ToJsonString().Length < 600_000);
        Assert.StartsWith("7x", (string)r["messages"]!.AsArray()[^2]!["content"]!);
        Assert.Equal(9, (int)r["skipped"]! + r["messages"]!.AsArray().Count);
    }

    [Fact]
    public async Task The_terminal_is_off_until_it_is_switched_on_here()
    {
        await Assert.ThrowsAnyAsync<Exception>(() => Call("shell.run", ("command", "echo test")));
        Assert.False((bool)(await Call("state"))!["terminal"]!);
        await Assert.ThrowsAnyAsync<Exception>(() => Call("settings.save", ("remoteTerminal", true)));
        Assert.False(Store.Instance.Settings.RemoteTerminal);
        if (!OperatingSystem.IsWindows()) return;
        Store.Instance.Settings.RemoteTerminal = true;
        Assert.Contains("test-ok", (string)(await Call("shell.run", ("command", "echo test-ok")))!["output"]!);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Call("shell.run", ("command", "echo x"), ("path", "..")));
    }

    [Fact]
    public async Task Tasks_that_act_on_their_own_cannot_be_switched_on_from_the_web()
    {
        var auto = new ScheduledTask { Name = "auto", Prompt = "x", Cwd = _root, Enabled = false, AutoApprove = true };
        var plain = new ScheduledTask { Name = "simple", Prompt = "x", Cwd = _root, Enabled = false };
        var other = new ScheduledTask { Name = "ailleurs", Prompt = "x", Cwd = _outside };
        Store.Instance.Settings.Tasks.AddRange([auto, plain, other]);
        Assert.Equal(new[] { "auto", "simple" }, (await Call("state"))!["tasks"]!.AsArray().Select(t => (string)t!["name"]!));
        await Assert.ThrowsAnyAsync<Exception>(() => Call("tasks.toggle", ("task", auto.Id), ("on", true)));
        await Assert.ThrowsAnyAsync<Exception>(() => Call("tasks.toggle", ("task", other.Id), ("on", false)));
        await Call("tasks.toggle", ("task", plain.Id), ("on", true));
        Assert.True(plain.Enabled);
        Assert.False(auto.Enabled);
        auto.Enabled = true;
        await Call("tasks.toggle", ("task", auto.Id), ("on", false)); // switching off is always fine
        Assert.False(auto.Enabled);
    }

    [Fact]
    public async Task Nothing_works_without_a_valid_folder()
    {
        Store.Instance.Settings.RemoteFolder = "";
        await Assert.ThrowsAnyAsync<Exception>(() => Call("files.list"));
        var st = (await Call("state"))!;
        Assert.NotNull(st["problem"]);
        Assert.Null(st["tasks"]);
    }

    [Fact]
    public void Only_embedded_images_are_accepted()
    {
        Assert.Null(RemoteService.Images(null));
        Assert.Single(RemoteService.Images(new JsonArray("data:image/png;base64,AAAA"))!);
        foreach (var bad in new[] { "https://evil.test/a.png", "file:///C:/x.png", "data:image/svg+xml;base64,AAAA" })
            Assert.ThrowsAny<Exception>(() => RemoteService.Images(new JsonArray(bad)));
        Assert.ThrowsAny<Exception>(() => RemoteService.Images(new JsonArray(1)));
    }
}
