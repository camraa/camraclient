using System.Text.Json.Nodes;

namespace CamraClient.Tests;

public class UndoTests
{
    readonly string _dir = Directory.CreateDirectory(Path.Combine(TestSetup.DataDir, "undo-" + Guid.NewGuid().ToString("N")[..6])).FullName;
    readonly Session _s = new();

    string F(string name) => Path.Combine(_dir, name);

    int Ask(string text)
    {
        _s.Messages.Add(new JsonObject { ["role"] = "user", ["content"] = text });
        _s.Messages.Add(new JsonObject { ["role"] = "assistant", ["content"] = "" });
        return _s.Messages.Count - 2;
    }

    // what Tools.Execute does around a write
    void Write(string path, string text)
    {
        Changes.Record(_s, path, "write_file");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        Changes.Done(_s.Id, path);
    }

    List<JsonNode> Listed() => Changes.List(_s.Id).Select(x => x!).ToList();
    string RedoId() => Listed().Where(x => (bool)x["canRedo"]!).Select(x => (string)x["undo"]!).Distinct().Single();
    static int N(JsonObject r, string k) => ((JsonArray)r[k]!).Count;

    [Fact]
    public void An_answer_is_undone_then_put_back()
    {
        File.WriteAllText(F("a.txt"), "v0");
        Ask("un");
        Write(F("a.txt"), "v1");
        var second = Ask("deux");
        Write(F("a.txt"), "v2");
        Write(F("a.txt"), "v3");
        Write(F("new/sub/b.txt"), "b");

        var r = Changes.UndoAfter(_s.Id, second);
        Assert.Equal(2, (int)r["files"]!);
        Assert.Equal("v1", File.ReadAllText(F("a.txt")));      // the first answer stays
        Assert.False(Directory.Exists(F("new")));                // created by the agent and empty again
        Assert.Contains("a.txt", Changes.Prompt(_s.Id));

        r = Changes.Redo(_s.Id, RedoId(), false);
        Assert.Equal(2, (int)r["files"]!);
        Assert.Equal("v3", File.ReadAllText(F("a.txt")));
        Assert.Equal("b", File.ReadAllText(F("new/sub/b.txt")));
        Assert.Equal("", Changes.Prompt(_s.Id));

        Changes.UndoAfter(_s.Id, second);                         // and undone again
        Assert.Equal("v1", File.ReadAllText(F("a.txt")));
    }

    [Fact]
    public void A_folder_that_holds_something_else_is_kept()
    {
        var i = Ask("un");
        Write(F("new/b.txt"), "b");
        File.WriteAllText(F("new/mine.txt"), "à moi");
        Changes.UndoAfter(_s.Id, i);
        Assert.False(File.Exists(F("new/b.txt")));
        Assert.Equal("à moi", File.ReadAllText(F("new/mine.txt")));
    }

    [Fact]
    public void Two_undos_are_redone_in_the_order_of_the_conversation()
    {
        File.WriteAllText(F("a.txt"), "v0");
        var one = Ask("un");
        Write(F("a.txt"), "v1");
        var two = Ask("deux");
        Write(F("a.txt"), "v2");
        Changes.UndoAfter(_s.Id, two);
        var last = RedoId();
        Changes.UndoAfter(_s.Id, one);
        Assert.Equal("v0", File.ReadAllText(F("a.txt")));
        Assert.ThrowsAny<Exception>(() => Changes.Redo(_s.Id, last, false));
        Changes.Redo(_s.Id, RedoId(), false);
        Assert.Equal("v1", File.ReadAllText(F("a.txt")));
        Assert.Equal(last, RedoId());
        Changes.Redo(_s.Id, last, false);
        Assert.Equal("v2", File.ReadAllText(F("a.txt")));
    }

    [Fact]
    public void Edits_made_by_the_user_are_reported_and_never_lost()
    {
        File.WriteAllText(F("a.txt"), "v0");
        var i = Ask("un");
        Write(F("a.txt"), "v1");
        Assert.Equal(0, N(Changes.UndoInfo(_s.Id, i), "touched"));
        File.WriteAllText(F("a.txt"), "v1 + moi");
        Assert.Equal(1, N(Changes.UndoInfo(_s.Id, i), "touched"));

        Changes.UndoAfter(_s.Id, i);
        Assert.Equal("v0", File.ReadAllText(F("a.txt")));
        File.WriteAllText(F("a.txt"), "v0 + moi");
        var id = RedoId();
        Assert.Equal(1, N(Changes.Redo(_s.Id, id, false), "touched"));
        Assert.Equal("v0 + moi", File.ReadAllText(F("a.txt")));   // nothing written without a yes
        Changes.Redo(_s.Id, id, true);
        Assert.Equal("v1 + moi", File.ReadAllText(F("a.txt")));
    }

    [Fact]
    public void A_new_change_ends_the_redo_and_a_failed_one_does_not()
    {
        File.WriteAllText(F("a.txt"), "v0");
        var i = Ask("un");
        Write(F("a.txt"), "v1");
        Changes.UndoAfter(_s.Id, i);
        var id = RedoId();
        Ask("deux");
        Changes.Record(_s, F("a.txt"), "edit_file");              // old_string not found: nothing written
        Changes.Done(_s.Id, F("a.txt"));
        Assert.Single(Listed());
        Assert.Equal(id, RedoId());

        Write(F("b.txt"), "b");
        Assert.DoesNotContain(Listed(), x => (bool)x["canRedo"]!);
        Assert.ThrowsAny<Exception>(() => Changes.Redo(_s.Id, id, false));
        Assert.Equal("v0", File.ReadAllText(F("a.txt")));
    }

    [Fact]
    public void Going_back_in_the_conversation_drops_what_was_undone_after()
    {
        File.WriteAllText(F("a.txt"), "v0");
        var i = Ask("un");
        Write(F("a.txt"), "v1");
        Changes.UndoAfter(_s.Id, i);
        Rewind.To(_s, i, restoreFiles: true);
        Assert.All(Listed(), x => { Assert.True((bool)x["dropped"]!); Assert.False((bool)x["canRedo"]!); });
        Assert.Equal("", Changes.Prompt(_s.Id));
        Assert.Equal("v0", File.ReadAllText(F("a.txt")));
    }

    [Fact]
    public void A_file_open_elsewhere_stays_to_undo()
    {
        if (!OperatingSystem.IsWindows()) return;                 // only Windows locks open files
        File.WriteAllText(F("a.txt"), "v0");
        File.WriteAllText(F("b.txt"), "v0");
        var i = Ask("un");
        Write(F("a.txt"), "v1");
        Write(F("b.txt"), "v1");
        using (new FileStream(F("a.txt"), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var r = Changes.UndoAfter(_s.Id, i);
            Assert.Equal(1, N(r, "failed"));
            Assert.Equal("v0", File.ReadAllText(F("b.txt")));
            Assert.Throws<Exception>(() => Rewind.To(_s, i, restoreFiles: true));
            Assert.Equal(2, _s.Messages.Count);                   // the conversation is not cut when a file could not be restored
        }
        Changes.UndoAfter(_s.Id, i);
        Assert.Equal("v0", File.ReadAllText(F("a.txt")));
        Changes.Redo(_s.Id, RedoId(), false);                     // both parts of the undo come back together
        Assert.Equal("v1", File.ReadAllText(F("a.txt")));
        Assert.Equal("v1", File.ReadAllText(F("b.txt")));
    }

    [Fact]
    public async Task The_agents_tools_keep_only_real_changes()
    {
        File.WriteAllText(F("a.txt"), "un deux");
        var s = new Session { Cwd = _dir };
        s.Messages.Add(new JsonObject { ["role"] = "user", ["content"] = "x" });
        s.Messages.Add(new JsonObject { ["role"] = "assistant", ["content"] = "" });
        Task<string> Edit(string old, string now) => Tools.Execute("edit_file", new JsonObject { ["path"] = "a.txt", ["old_string"] = old, ["new_string"] = now }, s, CancellationToken.None);
        Assert.StartsWith("Erreur", await Edit("trois", "3"));
        Assert.Empty(Changes.List(s.Id));
        Assert.StartsWith("Modifié", await Edit("deux", "2"));
        Assert.Single(Changes.List(s.Id));
        Changes.UndoAfter(s.Id, 0);
        Assert.Equal("un deux", File.ReadAllText(F("a.txt")));
    }
}
