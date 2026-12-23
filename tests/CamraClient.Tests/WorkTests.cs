using System.Text.Json.Nodes;

namespace CamraClient.Tests;

/// <summary>Work mode (Work.cs), and the undo of moved files (Changes.cs).</summary>
[Collection("settings")]
public class WorkTests : IDisposable
{
    // not the temporary folder: on Windows it is in AppData, where nothing is allowed in advance
    readonly string _dir = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, "camra-work-" + Guid.NewGuid().ToString("N"))).FullName;
    readonly Session _s;
    public WorkTests() { _s = new Session { Id = Guid.NewGuid().ToString("N"), Mode = "agent", Work = true, Cwd = _dir }; }
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    string At(string name) => Path.Combine(_dir, name.Replace('/', Path.DirectorySeparatorChar));
    void Put(string name, string text) { Directory.CreateDirectory(Path.GetDirectoryName(At(name))!); File.WriteAllText(At(name), text); }
    string Read(string name) => File.ReadAllText(At(name));
    static JsonObject Moves(params string[] pairs) => new()
    {
        ["moves"] = new JsonArray(pairs.Chunk(2).Select(p => (JsonNode)new JsonObject { ["from"] = p[0], ["to"] = p[1] }).ToArray()),
    };
    static JsonObject PathArg(string path) => new() { ["path"] = path };
    static string[] Offered(Session s) { var d = Tools.Definitions(s.Mode); Work.AddTools(d, s); return d.Select(x => x!["function"]!["name"]!.ToString()).ToArray(); }

    [Fact]
    public void Its_tools_exist_only_in_this_mode()
    {
        Assert.Contains(Work.Deliver, Offered(_s));
        Assert.DoesNotContain(Work.Organize, Offered(new Session { Mode = "agent" }));
        Assert.DoesNotContain(Work.Organize, Offered(new Session { Mode = "plan", Work = true }));
        Assert.Equal("", Work.Prompt(new Session { Mode = "agent" }));
        Assert.Contains("étapes", Work.Prompt(new Session { Mode = "plan", Work = true }));
        Assert.StartsWith("Refusé", Work.OrganizeFiles(new Session { Mode = "agent", Cwd = _dir }, Moves("a.txt", "b.txt")));
    }

    [Theory]
    [InlineData("write_file", "Rapport.docx", true)]
    [InlineData("write_file", "2026/Factures/notes.txt", true)]
    [InlineData("edit_file", "a.csv", true)]
    [InlineData("create_document", "Bilan.xlsx", true)]
    [InlineData("write_file", "../ailleurs.txt", false)]
    [InlineData("write_file", "lance.bat", false)]
    [InlineData("write_file", "LANCE.PS1", false)]
    [InlineData("write_file", "lance.bat ", false)]
    [InlineData("write_file", "lance.bat.", false)]
    [InlineData("create_document", "macro.xlsm", false)]
    [InlineData("write_file", ".git/hooks/pre-commit", false)]
    [InlineData("write_file", "Makefile", false)]
    [InlineData("write_file", "", false)]
    [InlineData("run_command", "a.txt", false)]
    [InlineData("mcp__x__write", "a.txt", false)]
    public void The_authorization_of_the_start_covers_documents_of_the_folder_only(string tool, string path, bool covered) =>
        Assert.Equal(covered, Work.Covers(_dir, _s, tool, PathArg(path)));

    [Fact]
    public void It_is_for_one_folder_and_this_mode()
    {
        Assert.False(Work.Covers("", _s, "write_file", PathArg("a.txt")));
        Assert.True(Work.Covers(_dir, _s, Work.Organize, Moves("a.txt", "b.txt")));
        _s.Cwd = Path.GetTempPath();
        Assert.False(Work.Covers(_dir, _s, "write_file", PathArg("a.txt")));
        _s.Cwd = _dir; _s.Work = false;
        Assert.False(Work.Covers(_dir, _s, "write_file", PathArg("a.txt")));
    }

    [Fact]
    public void A_folder_that_is_too_wide_is_not_covered()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Assert.True(Work.TooWide(""));
        Assert.True(Work.TooWide("Documents"));
        Assert.True(Work.TooWide(Path.GetPathRoot(home)!));
        Assert.True(Work.TooWide(home));
        Assert.True(Work.TooWide(home + Path.DirectorySeparatorChar));
        Assert.True(Work.TooWide(Path.GetDirectoryName(home)!));
        Assert.True(Work.TooWide(Path.Combine(home, ".ssh")));
        Assert.False(Work.TooWide(Path.Combine(home, "Documents", "Factures")));
        if (OperatingSystem.IsWindows()) Assert.True(Work.TooWide(@"C:\Windows\System32"));
    }

    [Fact]
    public void Links_are_not_followed()
    {
        if (OperatingSystem.IsWindows()) return; // creating a link needs a right there; Confine has its own tests
        var outside = Directory.CreateTempSubdirectory("camra-out-").FullName;
        Directory.CreateSymbolicLink(At("lien"), outside);
        Put("a.txt", "a");
        Assert.False(Work.Covers(_dir, _s, "write_file", PathArg("lien/x.txt")));
        Assert.Contains("rien n'a été déplacé", Work.OrganizeFiles(_s, Moves("a.txt", "lien/a.txt")));
        Assert.True(File.Exists(At("a.txt")));
        Directory.Delete(outside, true);
    }

    [Fact]
    public void Files_are_moved_then_put_back()
    {
        Put("a.txt", "A"); Put("b.txt", "B");
        Assert.StartsWith("2 fichier", Work.OrganizeFiles(_s, Moves("a.txt", "Tri/2026/un.txt", "b.txt", "Tri/b.txt")));
        Assert.Equal("A", Read("Tri/2026/un.txt"));
        Assert.False(File.Exists(At("a.txt")));
        File.WriteAllText(At("Tri/b.txt"), "B, relu par l'utilisateur");
        Assert.Empty(Changes.UndoInfo(_s.Id, -1)["touched"]!.AsArray());
        var r = Changes.UndoAfter(_s.Id, -1);
        Assert.Empty(r["failed"]!.AsArray());
        Assert.Equal("A", Read("a.txt"));
        Assert.Equal("B, relu par l'utilisateur", Read("b.txt")); // nothing of theirs is lost
        Assert.False(Directory.Exists(At("Tri")));
        Assert.All(Changes.List(_s.Id), c => Assert.False(c!["canRedo"]!.GetValue<bool>()));
    }

    [Theory]
    [InlineData("a.txt", "b.txt")]              // taken
    [InlineData("absent.txt", "c.txt")]
    [InlineData("a.txt", "../a.txt")]
    [InlineData("a.txt", "a.exe")]
    [InlineData("a.txt", ".cache/a.txt")]
    public void One_bad_move_and_nothing_moves(string from, string to)
    {
        Put("a.txt", "A"); Put("b.txt", "B"); Put("ok.txt", "K");
        Assert.Contains("rien n'a été déplacé", Work.OrganizeFiles(_s, Moves("ok.txt", "Tri/ok.txt", from, to)));
        Assert.True(File.Exists(At("ok.txt")));
        Assert.Equal("B", Read("b.txt"));
        Assert.Empty(Changes.List(_s.Id));
    }

    [Fact]
    public void Names_can_be_swapped_and_the_order_of_the_undo_is_right()
    {
        Put("a.txt", "A"); Put("b.txt", "B");
        void Write(string name, string text) { Changes.Record(_s, At(name), "write_file"); File.WriteAllText(At(name), text); Changes.Done(_s.Id, At(name)); }
        Write("a.txt", "A2");
        Assert.StartsWith("3 fichier", Work.OrganizeFiles(_s, Moves("a.txt", "t.txt", "b.txt", "a.txt", "t.txt", "b.txt")));
        Assert.Equal(("B", "A2"), (Read("a.txt"), Read("b.txt")));
        Write("b.txt", "A3");
        Write("nouveau.txt", "N");
        Assert.Empty(Changes.UndoAfter(_s.Id, -1)["failed"]!.AsArray());
        Assert.Equal(("A", "B"), (Read("a.txt"), Read("b.txt")));
        Assert.False(File.Exists(At("nouveau.txt")));
        Assert.False(File.Exists(At("t.txt")));
    }

    [Fact]
    public void An_undo_never_replaces_a_file_that_took_the_place()
    {
        Put("a.txt", "A");
        Work.OrganizeFiles(_s, Moves("a.txt", "Tri/a.txt"));
        Put("a.txt", "un autre");
        Assert.Single(Changes.UndoAfter(_s.Id, -1)["failed"]!.AsArray());
        Assert.Equal(("un autre", "A"), (Read("a.txt"), Read("Tri/a.txt")));
        File.Delete(At("a.txt"));
        Assert.Empty(Changes.UndoAfter(_s.Id, -1)["failed"]!.AsArray()); // can be tried again
        Assert.Equal("A", Read("a.txt"));
    }

    [Fact]
    public void Finished_files_are_shown_and_only_those_can_be_opened()
    {
        Put("Bilan.csv", "a;b"); Put("secret.txt", "x");
        var (text, files) = Work.DeliverFiles(_s, JsonNode.Parse("""{"files":[{"path":"Bilan.csv","note":"Le bilan"},{"path":"absent.pdf"},{"path":"../x.txt"}]}"""));
        var f = Assert.Single(files!);
        Assert.Equal(("Bilan.csv", "Le bilan", 3L), (f!["name"]!.ToString(), f["note"]!.ToString(), f["size"]!.GetValue<long>()));
        Assert.Contains("absent.pdf n'existe pas", text);
        Assert.Null(Work.DeliverFiles(_s, new JsonObject()).Files);
        Assert.Throws<Exception>(() => Work.Open(_s, At("Bilan.csv"), false)); // not in the conversation yet
        _s.Messages.Add(new JsonObject { ["role"] = "tool", ["files"] = files!.DeepClone() });
        Assert.Throws<Exception>(() => Work.Open(_s, At("secret.txt"), true));
        File.Delete(At("Bilan.csv"));
        Assert.Contains("plus là", Assert.Throws<Exception>(() => Work.Open(_s, At("Bilan.csv"), false)).Message);
    }
}
