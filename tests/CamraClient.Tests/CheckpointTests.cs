using System.Text.Json.Nodes;

namespace CamraClient.Tests;

/// <summary>What a checkpoint (summary of a long conversation) may cut: never the question being answered.</summary>
[Collection("settings")]
public class CheckpointTests
{
    static readonly string Photo = "data:image/jpeg;base64," + new string('A', 2_000_000);
    static JsonObject Msg(string role, string text) => new() { ["role"] = role, ["content"] = text };
    static JsonObject WithPhoto(string text) => new()
    {
        ["role"] = "user",
        ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text },
            new JsonObject { ["type"] = "image_url", ["image_url"] = new JsonObject { ["url"] = Photo } }),
    };
    static JsonObject Call(string id) => new()
    {
        ["role"] = "assistant", ["content"] = "",
        ["tool_calls"] = new JsonArray(new JsonObject { ["id"] = id, ["type"] = "function", ["function"] = new JsonObject { ["name"] = "read_file", ["arguments"] = "{}" } }),
    };
    static JsonObject Result(string id, int size) => new() { ["role"] = "tool", ["tool_call_id"] = id, ["content"] = new string('x', size) };
    static Session With(params JsonNode[] messages) => new() { Messages = new JsonArray(messages) };

    [Fact]
    public void A_photo_does_not_count_as_text()
    {
        Assert.InRange(Agent.Estimate(WithPhoto("que vois-tu ?")), 1500, 1600);
    }

    [Fact]
    public void The_only_question_is_never_summarized()
    {
        var s = With(WithPhoto("que vois-tu ?"));
        Assert.Equal(0, Agent.KeepFrom(s));
        Assert.Equal(0, Agent.KeepFrom(With(Msg("user", new string('x', 1_000_000)))));
    }

    [Fact]
    public void Between_questions_the_last_one_and_what_follows_are_kept()
    {
        var s = With(Msg("user", new string('x', 100_000)), Msg("assistant", "ok"), Msg("user", "suite"), Call("1"), Result("1", 200_000));
        Assert.Equal(2, Agent.KeepFrom(s));
    }

    [Fact]
    public void A_long_answer_is_cut_between_two_steps_and_the_question_is_still_sent()
    {
        var s = With(WithPhoto("corrige tout"), Call("1"), Result("1", 100_000), Call("2"), Result("2", 100_000), Call("3"), Result("3", 1000));
        var from = Agent.KeepFrom(s);
        Assert.Equal(5, from);
        s.Summary = "résumé";
        s.SummaryUpTo = from;
        var sent = Agent.BuildMessages(s, "système");
        Assert.Equal(["system", "user", "assistant", "tool"], sent.Select(m => (string)m!["role"]!));
        Assert.Contains(Photo, sent[1]!["content"]!.ToJsonString().Replace("\\u002B", "+"));
        Assert.Equal("3", (string)sent[3]!["tool_call_id"]!);
        Assert.Equal(from, Agent.KeepFrom(s)); // nothing left to cut
    }

    [Fact]
    public void Once_answered_a_new_question_replaces_the_old_one()
    {
        var s = With(Msg("user", "un"), Msg("assistant", "réponse"), Msg("user", "deux"));
        s.SummaryUpTo = 2;
        Assert.Equal(["système", "deux"], Agent.BuildMessages(s, "système").Select(m => (string)m!["content"]!));
    }
}
