using System.Text.Json.Nodes;

namespace CamraClient.Tests;

/// <summary>Conversations of ChatGPT and Claude brought into the app (Import.cs).</summary>
[Collection("settings")] // shares Store.Instance with SyncTests
public class ImportTests
{
    const long Old = 1_700_000_000_000;

    internal static string NewId() => Guid.NewGuid().ToString("N");

    internal static JsonArray One(string id, long updatedAt = Old, params string[] texts) => new(new JsonObject
    {
        ["id"] = id, ["title"] = "Recette", ["createdAt"] = Old - 5000L, ["updatedAt"] = updatedAt,
        ["messages"] = new JsonArray((texts.Length > 0 ? texts : new[] { "question", "réponse" })
            .Select((t, i) => (JsonNode)new JsonObject { ["role"] = i % 2 == 0 ? "user" : "assistant", ["content"] = t, ["ts"] = Old - 4000L + i, ["model"] = "gpt-4o", ["tool_calls"] = "x" }).ToArray()),
    });

    static string Result(JsonObject r, string id) => r["results"]![id]!.ToString();

    [Fact]
    public void An_import_keeps_the_dates_and_only_the_known_fields()
    {
        var id = NewId();
        var r = Import.Add("chatgpt", One(id));
        Assert.Equal("added", Result(r, id));
        Assert.Single(r["sessions"]!.AsArray());
        var s = Store.Instance.Peek(id)!;
        Assert.Equal((Old, Old - 5000, "camra-gpt", "chat", "Recette"), (s.UpdatedAt, s.CreatedAt, s.Model, s.Mode, s.Title));
        Assert.False(s.Unread);
        Assert.All(s.Messages, m => { Assert.Equal("chatgpt", m!["via"]!.ToString()); Assert.Null(m["tool_calls"]); });
        Assert.True(Import.Untouched(s));
    }

    [Fact]
    public void A_copy_from_the_team_keeps_its_mark()
    {
        var id = NewId();
        Assert.Equal("added", Result(Import.Add("team", One(id)), id));
        var s = Store.Instance.Peek(id)!;
        Assert.All(s.Messages, m => Assert.Equal("team", m!["via"]!.ToString()));
        Assert.True(Spaces.Foreign(s));
    }

    [Fact]
    public void Importing_again_makes_no_copy_and_a_newer_archive_updates()
    {
        var id = NewId();
        Import.Add("claude", One(id));
        Assert.Equal("kept", Result(Import.Add("claude", One(id)), id));
        Assert.Equal("updated", Result(Import.Add("claude", One(id, Old + 1000, "a", "b", "c")), id));
        Assert.Equal(3, Store.Instance.Peek(id)!.Messages.Count);
    }

    [Fact]
    public void A_conversation_continued_in_Camra_is_never_replaced()
    {
        var id = NewId();
        Import.Add("claude", One(id));
        var s = Store.Instance.Peek(id)!;
        s.Messages.Add(new JsonObject { ["role"] = "user", ["content"] = "la suite dans Camra" });
        Store.Instance.ImportSession(s, keepInCache: false);
        Assert.Equal("kept", Result(Import.Add("claude", One(id, Old + 1000)), id));
        Assert.Equal(3, Store.Instance.Peek(id)!.Messages.Count);
    }

    [Fact]
    public void Bad_ids_empty_conversations_and_unknown_sources_are_refused()
    {
        Assert.Empty(Import.Add("claude", One("../../x"))["results"]!.AsObject());
        Assert.Empty(Import.Add("claude", One(NewId(), Old, " "))["results"]!.AsObject());
        Assert.Throws<ArgumentException>(() => Import.Add("autre", new JsonArray()));
    }
}
