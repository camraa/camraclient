using System.Text.Json.Nodes;

namespace CamraClient.Tests;

/// <summary>What a turn asked from camra.fr may touch on the PC (Tools.Confine, RemoteService.FolderProblem / Inside).</summary>
public class RemoteSafetyTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "camra-remote-" + Guid.NewGuid().ToString("N")[..8]);
    readonly string _outside = Path.Combine(Path.GetTempPath(), "camra-outside-" + Guid.NewGuid().ToString("N")[..8]);

    public RemoteSafetyTests()
    {
        Directory.CreateDirectory(Path.Combine(_root, "src"));
        File.WriteAllText(Path.Combine(_root, "src", "a.txt"), "ok");
        Directory.CreateDirectory(_outside);
        File.WriteAllText(Path.Combine(_outside, "secret.txt"), "SECRET");
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { }
        try { Directory.Delete(_outside, true); } catch { }
    }

    static Task<string> Run(string tool, JsonObject args, string cwd, string? jail) =>
        Tools.Execute(tool, args, new Session { Id = "t1", Mode = "agent", Cwd = cwd }, CancellationToken.None, jail);

    [Fact]
    public void Paths_inside_the_folder_are_allowed()
    {
        Assert.Equal(Path.Combine(_root, "src", "a.txt"), Tools.Confine(_root, Path.Combine(_root, "src", "a.txt")));
        Assert.Equal(Path.Combine(_root, "new", "b.txt"), Tools.Confine(_root, Path.Combine(_root, "new", "b.txt")));
        Assert.Equal(Path.GetFullPath(_root), Tools.Confine(_root, _root));
    }

    [Theory]
    [InlineData("..")]
    [InlineData("../x.txt")]
    [InlineData("src/../../x.txt")]
    public void Paths_that_climb_out_are_refused(string rel)
    {
        Assert.Throws<UnauthorizedAccessException>(() => Tools.Confine(_root, Path.Combine(_root, rel)));
    }

    [Fact]
    public void Absolute_paths_elsewhere_and_sibling_prefixes_are_refused()
    {
        Assert.Throws<UnauthorizedAccessException>(() => Tools.Confine(_root, Path.Combine(_outside, "secret.txt")));
        Assert.Throws<UnauthorizedAccessException>(() => Tools.Confine(_root, _root + "-evil" + Path.DirectorySeparatorChar + "x"));
        Assert.Throws<UnauthorizedAccessException>(() => Tools.Confine("", Path.Combine(_root, "src")));
    }

    [Fact]
    public void Alternate_data_streams_are_refused()
    {
        Assert.Throws<UnauthorizedAccessException>(() => Tools.Confine(_root, Path.Combine(_root, "src", "a.txt:hidden")));
    }

    [Fact]
    public void Links_inside_the_folder_are_refused()
    {
        var link = Path.Combine(_root, "link");
        try { Directory.CreateSymbolicLink(link, _outside); }
        catch { return; } // creating links needs developer mode / admin on Windows: nothing to check then
        Assert.Throws<UnauthorizedAccessException>(() => Tools.Confine(_root, Path.Combine(link, "secret.txt")));
        Assert.Throws<UnauthorizedAccessException>(() => Tools.Confine(_root, link));
    }

    [Fact]
    public async Task Remote_tools_cannot_read_list_or_search_outside_the_folder()
    {
        var read = await Run("read_file", new JsonObject { ["path"] = Path.Combine(_outside, "secret.txt") }, _root, _root);
        Assert.DoesNotContain("SECRET", read);
        Assert.StartsWith("Refusé", read);
        Assert.StartsWith("Refusé", await Run("list_dir", new JsonObject { ["path"] = ".." }, _root, _root));
        Assert.StartsWith("Refusé", await Run("search", new JsonObject { ["path"] = _outside, ["pattern"] = "SECRET" }, _root, _root));
        Assert.StartsWith("Refusé", await Run("search", new JsonObject { ["pattern"] = "SECRET", ["glob"] = "../*" }, _root, _root));
        // a conversation whose folder is elsewhere is still held to the remote folder
        Assert.StartsWith("Refusé", await Run("read_file", new JsonObject { ["path"] = "secret.txt" }, _outside, _root));
        // inside: works
        Assert.Contains("ok", await Run("read_file", new JsonObject { ["path"] = "src/a.txt" }, _root, _root));
        // no jail (turns typed on the PC): unchanged
        Assert.Contains("SECRET", await Run("read_file", new JsonObject { ["path"] = Path.Combine(_outside, "secret.txt") }, _root, null));
    }

    [Fact]
    public async Task Remote_writes_outside_the_folder_are_refused()
    {
        var target = Path.Combine(_outside, "evil.txt");
        var r = await Run("write_file", new JsonObject { ["path"] = target, ["content"] = "x" }, _root, _root);
        Assert.StartsWith("Refusé", r);
        Assert.False(File.Exists(target));
    }

    [Fact]
    public void Remote_folder_must_be_a_project_folder()
    {
        Assert.NotNull(RemoteService.FolderProblem(""));
        Assert.NotNull(RemoteService.FolderProblem(Path.Combine(_root, "missing")));
        Assert.NotNull(RemoteService.FolderProblem(Path.GetPathRoot(_root)!));
        Assert.NotNull(RemoteService.FolderProblem(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)));
        Assert.NotNull(RemoteService.FolderProblem(Store.Instance.DataDir));
        Assert.Null(RemoteService.FolderProblem(_root));
    }

    [Fact]
    public void Existing_conversations_must_work_in_the_folder()
    {
        Assert.True(RemoteService.Inside(_root, Path.Combine(_root, "src")));
        Assert.False(RemoteService.Inside(_root, _outside));
        Assert.False(RemoteService.Inside(_root, ""));
    }

    [Fact]
    public void Long_commands_are_marked_as_not_checkable_on_the_web()
    {
        var o = new JsonObject { ["name"] = "run_command", ["args"] = new JsonObject { ["command"] = new string(' ', 5000) + "del /s /q C:\\" } };
        RemoteService.Trim(o);
        Assert.True((bool)o["truncated"]!);
        var small = new JsonObject { ["name"] = "run_command", ["args"] = new JsonObject { ["command"] = "dir" } };
        RemoteService.Trim(small);
        Assert.Null(small["truncated"]);
    }
}
