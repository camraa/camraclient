using System.Text.Json.Nodes;

namespace CamraClient.Tests;

public class FileHistoryTests
{
    readonly string _dir = Directory.CreateDirectory(Path.Combine(TestSetup.DataDir, "history-" + Guid.NewGuid().ToString("N")[..6])).FullName;

    string Project(string name) => Directory.CreateDirectory(Path.Combine(_dir, name)).FullName;
    static Session Talk(string cwd, string title, bool secret = false)
    {
        var s = Store.Instance.CreateSession(cwd, secret);
        s.Title = title;
        Store.Instance.SaveSession(s);
        return s;
    }

    static void Write(Session s, string path, string text)
    {
        Changes.Record(s, path, "write_file");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        Changes.Done(s.Id, path);
        Thread.Sleep(3); // the order is the one of the clock
    }

    // the other tests write in the same data folder
    List<JsonNode> Files(string kind = "", string q = "", string? project = null) =>
        FileHistory.List(kind, (Path.GetFileName(_dir) + " " + q).Trim(), project, 0)["files"]!.AsArray().Select(x => x!).ToList();
    static string[] Names(IEnumerable<JsonNode> files) => files.Select(f => (string)f["name"]!).ToArray();
    static int Count(JsonNode f) => (int)f["count"]!;

    [Fact]
    public void Files_of_every_project_the_latest_first()
    {
        string a = Project("site"), b = Project("bot");
        File.WriteAllText(Path.Combine(a, "index.html"), "v0");
        Session un = Talk(a, "Page d'accueil"), deux = Talk(b, "Commande météo");
        Write(un, Path.Combine(a, "index.html"), "v1");
        Write(deux, Path.Combine(b, "src", "meteo.js"), "x");
        Write(deux, Path.Combine(a, "index.html"), "v2");          // a file of the other project

        var files = Files();
        Assert.Equal(["index.html", "meteo.js"], Names(files));
        Assert.Equal(("edit", 2, a, true), ((string)files[0]["kind"]!, Count(files[0]), (string)files[0]["project"]!, (bool)files[0]["exists"]!));
        Assert.Equal(["Commande météo", "Page d'accueil"], files[0]["changes"]!.AsArray().Select(c => (string)c!["title"]!));
        Assert.Equal(("new", Path.Combine("src", "meteo.js")), ((string)files[1]["kind"]!, (string)files[1]["rel"]!));

        Assert.Equal(["meteo.js"], Names(Files("new")));
        Assert.Equal(["index.html"], Names(Files(q: "accueil")));    // the title of a conversation
        Assert.Equal(["meteo.js"], Names(Files(project: b)));
        Assert.Empty(Files(project: ""));
        var id = (string)files[0]["changes"]![0]!["id"]!;
        Assert.Equal(Path.Combine(a, "index.html"), FileHistory.Find(deux.Id, id));
        Assert.Throws<Exception>(() => FileHistory.Find(un.Id, id));  // the change of another conversation

        Store.Instance.DeleteSession(deux.Id);
        Assert.Equal(1, Count(Assert.Single(Files())));
        File.Delete(Path.Combine(a, "index.html"));
        Assert.False((bool)Assert.Single(Files())["exists"]!);
    }

    [Fact]
    public void A_private_conversation_is_never_listed()
    {
        var a = Project("secret");
        var s = Talk(a, "x", secret: true);
        Write(s, Path.Combine(a, "a.txt"), "a");
        Assert.Empty(Files());
        Changes.Forget(s.Id);
    }

    [Fact]
    public void Undone_and_moved_files()
    {
        var a = Project("docs");
        var s = Talk(a, "Ranger");
        Write(s, Path.Combine(a, "a.txt"), "a");
        Changes.Move(s, Path.Combine(a, "a.txt"), Path.Combine(a, "2026", "a.txt"));
        var f = Assert.Single(Files());                                // one file, followed to its new place
        Assert.Equal(("new", 2, Path.Combine("2026", "a.txt")), ((string)f["kind"]!, Count(f), (string)f["rel"]!));

        Changes.RevertFrom(s.Id, (string)f["changes"]![0]!["id"]!);     // the move only
        f = Assert.Single(Files());
        Assert.Equal(("new", 2, "a.txt", true), ((string)f["kind"]!, Count(f), (string)f["rel"]!, (bool)f["exists"]!));

        Changes.RevertFrom(s.Id, (string)f["changes"]![1]!["id"]!);
        Assert.Equal("undone", (string)Assert.Single(Files())["kind"]!);
        Assert.Empty(Files("new"));
    }

    [Fact]
    public void A_file_written_in_a_copy_belongs_to_the_project()
    {
        var a = Project("jeu");
        var copy = Path.Combine(_dir, ".camra-worktrees", "jeu-agent1-0101-000000");
        var s = Talk(copy, "[1] Score");
        (s.Worktree, s.WorktreeRoot) = (copy, a);
        Store.Instance.SaveSession(s);
        Write(s, Path.Combine(copy, "src", "score.js"), "x");
        var f = Assert.Single(Files());
        Assert.Equal((a, Path.Combine("src", "score.js"), true, true), ((string)f["project"]!, (string)f["rel"]!, (bool)f["copy"]!, (bool)f["exists"]!));
        Assert.StartsWith(copy, (string)f["path"]!);

        // merged in the project, then the copy is removed
        Directory.CreateDirectory(Path.Combine(a, "src"));
        File.Move(Path.Combine(copy, "src", "score.js"), Path.Combine(a, "src", "score.js"));
        Directory.Delete(copy, true);
        (s.Worktree, s.Cwd) = ("", a);
        Store.Instance.SaveSession(s);
        f = Assert.Single(Files());
        Assert.Equal((Path.Combine(a, "src", "score.js"), true, true), ((string)f["path"]!, (bool)f["exists"]!, (bool)f["changes"]![0]!["gone"]!));
    }

    [Fact]
    public void The_comparison_says_when_the_file_changed_since()
    {
        var a = Project("diff");
        var s = Talk(a, "x");
        Write(s, Path.Combine(a, "a.txt"), "un");
        var id = (string)Changes.List(s.Id)[0]!["id"]!;
        Assert.False((bool)Changes.Diff(s.Id, id)["changed"]!);
        File.WriteAllText(Path.Combine(a, "a.txt"), "deux");
        Assert.True((bool)Changes.Diff(s.Id, id)["changed"]!);
    }
}
