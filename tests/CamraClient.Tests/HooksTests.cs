using System.Text.Json.Nodes;

namespace CamraClient.Tests;

[Collection("settings")]
public sealed class HooksTests : IDisposable
{
    readonly string _dir = Directory.CreateDirectory(Path.Combine(TestSetup.DataDir, "hooks-" + Guid.NewGuid().ToString("N")[..8])).FullName;
    static Settings St => Store.Instance.Settings;
    static bool Win => OperatingSystem.IsWindows();

    public HooksTests() => Reset();
    public void Dispose() => Reset();
    static void Reset() { St.Hooks = new(); St.Plugins = new(); St.AutoAccept = false; St.AutoTest = false; St.CommandRules.Clear(); }

    static (string, JsonObject)[] Write(string path, string content = "x") => [("write_file", new JsonObject { ["path"] = path, ["content"] = content })];
    static (string, JsonObject)[] Cmd(string c) => [("run_command", new JsonObject { ["command"] = c })];
    static List<JsonObject> Results(Session s) => s.Messages.OfType<JsonObject>().Where(m => m["role"]!.ToString() == "tool").ToList();
    static Hook H(string when, string on, string win, string unix, string files = "") => new() { Name = "essai", When = when, On = on, Files = files, Command = Win ? win : unix };

    [Fact]
    public async Task An_after_hook_gets_the_file_and_a_name_never_becomes_code()
    {
        St.AutoAccept = true;
        St.Hooks = [H("after", "files", "Add-Content journal.txt $env:CAMRA_FILE; Add-Content journal.txt $env:CAMRA_TOOL", "printf '%s\\n%s\\n' \"$CAMRA_FILE\" \"$CAMRA_TOOL\" >> journal.txt", "*.js")];
        var name = "a$(echo pirate).js";
        var (s, _, _) = await FakeModel.Play(_dir, new([Write(name), Write("notes.md"), []]));
        Assert.Equal([Path.Combine(_dir, name), "write_file"], File.ReadAllLines(Path.Combine(_dir, "journal.txt")));   // not for notes.md
        var r = Results(s);
        Assert.True((bool)r[0]["hooks"]![0]!["ok"]!);
        Assert.DoesNotContain("Hook", r[0]["content"]!.ToString());     // a success costs no token
        Assert.Null(r[1]["hooks"]);
    }

    [Fact]
    public async Task A_failure_is_told_to_the_agent()
    {
        St.AutoAccept = true;
        St.Hooks = [H("after", "commands", "Write-Output 'pas bon'; exit 3", "echo 'pas bon'; exit 3")];
        var (s, _, _) = await FakeModel.Play(_dir, new([Cmd("echo ok"), []]));
        var text = Results(s)[0]["content"]!.ToString();
        Assert.Contains("essai", text);
        Assert.Contains("pas bon", text);
        Assert.Contains("[code de sortie 3]", text);
    }

    [Fact]
    public async Task A_before_hook_refuses_without_asking_the_user()
    {
        St.Hooks = [H("before", "files", "if ($env:CAMRA_FILE -like '*.env') { Write-Output 'secret'; exit 1 }", "case \"$CAMRA_FILE\" in *.env) echo secret; exit 1;; esac")];
        var (s, asked, _) = await FakeModel.Play(_dir, new([Write(".env"), Write("a.txt"), []]));
        Assert.Equal(["write_file"], asked);            // only for a.txt
        Assert.False(File.Exists(Path.Combine(_dir, ".env")));
        Assert.True(File.Exists(Path.Combine(_dir, "a.txt")));
        Assert.StartsWith("Refusé", Results(s)[0]["content"]!.ToString());
    }

    [Fact]
    public async Task A_before_hook_also_protects_a_file_from_being_moved_or_made_as_a_document()
    {
        St.Hooks = [H("before", "files", "if ($env:CAMRA_FILE -like '*secret*') { exit 1 }", "case \"$CAMRA_FILE\" in *secret*) exit 1;; esac")];
        File.WriteAllText(Path.Combine(_dir, "secret.txt"), "x");
        var s = new Session { Cwd = _dir, Mode = "agent", Work = true };
        JsonObject Move(string from, string to) => new() { ["moves"] = new JsonArray(new JsonObject { ["from"] = "ok.txt", ["to"] = "ok2.txt" }, new JsonObject { ["from"] = from, ["to"] = to }) };
        Assert.StartsWith("Refusé", (await Hooks.Before(s, Work.Organize, Move("secret.txt", "a.txt"), default)).Refused);
        Assert.StartsWith("Refusé", (await Hooks.Before(s, Documents.Create, new JsonObject { ["path"] = "secret.docx" }, default)).Refused);
        Assert.Null((await Hooks.Before(s, Work.Organize, Move("b.txt", "c.txt"), default)).Refused);
    }

    [Fact]
    public async Task Nothing_runs_after_a_refused_action_and_the_end_needs_an_action()
    {
        St.Hooks = [H("after", "all", "Add-Content apres.txt x", "echo x >> apres.txt"), H("end", "all", "Add-Content fin.txt x", "echo x >> fin.txt")];
        await FakeModel.Play(_dir, new([Write("a.txt"), []]), _ => "deny");
        Assert.Empty(Directory.GetFiles(_dir));
        var (s, _, _) = await FakeModel.Play(_dir, new([Write("a.txt"), Write("b.txt"), []]));
        Assert.Equal(2, File.ReadAllLines(Path.Combine(_dir, "apres.txt")).Length);
        Assert.Single(File.ReadAllLines(Path.Combine(_dir, "fin.txt")));
        Assert.Single(s.Messages[^1]!["hooksEnd"]!.AsArray());
    }

    [Fact]
    public async Task A_formatter_is_part_of_the_agents_change()
    {
        St.AutoAccept = true;
        St.Hooks = [H("after", "files", "Set-Content -LiteralPath $env:CAMRA_FILE 'propre'", "echo propre > \"$CAMRA_FILE\"")];
        var (s, _, _) = await FakeModel.Play(_dir, new([Write("a.js", "sale"), []]));
        Assert.Contains("relis-le", Results(s)[0]["content"]!.ToString());
        Assert.Empty(Changes.UndoInfo(s.Id, 0)["touched"]!.AsArray());  // not taken for somebody else's change
        Changes.UndoAfter(s.Id, 0);
        Assert.False(File.Exists(Path.Combine(_dir, "a.js")));
    }

    [Fact]
    public void A_hook_of_one_project_stays_there()
    {
        St.Hooks = [new Hook { Name = "x", Command = "x", Cwd = _dir }];
        List<(Hook, Plugin?)> In(string cwd, string root = "", string mode = "agent") => Hooks.For("after", new Session { Cwd = cwd, WorktreeRoot = root, Mode = mode }, "commands");
        Assert.Single(In(_dir));
        Assert.Single(In(Path.Combine(_dir, "sous-dossier")));
        Assert.Single(In(TestSetup.DataDir, _dir));     // parallel agent
        Assert.Empty(In(_dir + "-autre"));
        Assert.Empty(In(""));
        Assert.Empty(In(_dir, mode: "plan"));
        St.Hooks[0].Enabled = false;
        Assert.Empty(In(_dir));
    }

    [Fact]
    public async Task A_check_that_never_ends_is_a_refusal()
    {
        var h = H("before", "all", "Start-Sleep 30", "sleep 30");
        h.Timeout = 1;
        St.Hooks = [h];
        var r = await Hooks.Before(new Session { Cwd = _dir, Mode = "agent" }, "run_command", new JsonObject { ["command"] = "echo" }, CancellationToken.None);
        Assert.Contains("délai dépassé", r.Refused);
    }

    [Fact]
    public async Task The_agent_does_not_write_the_settings()
    {
        var s = new Session { Cwd = _dir, Mode = "agent" };
        foreach (var f in new[] { "settings.json", "plugins/x/camra-plugin.json" })
            Assert.StartsWith("Refusé", await Tools.Execute("write_file", new JsonObject { ["path"] = Path.Combine(Store.Instance.DataDir, f), ["content"] = "{}" }, s, CancellationToken.None));
    }

    [Theory]
    [InlineData("", "x", "after")]
    [InlineData("x", " ", "after")]
    [InlineData("x", "x", "jamais")]
    public void An_unusable_hook_is_refused(string name, string command, string when) =>
        Assert.ThrowsAny<Exception>(() => Hooks.Clean([new Hook { Name = name, Command = command, When = when }]));
}
