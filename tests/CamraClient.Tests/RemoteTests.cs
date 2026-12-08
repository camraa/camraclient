using System.Text.Json.Nodes;

namespace CamraClient.Tests;

/// <summary>What the app sends to camra.fr when it is driven from the web (Remote.cs).</summary>
public class RemoteTests
{
    static JsonObject Ev(string ev, string session, string text) => new() { ["ev"] = ev, ["data"] = new JsonObject { ["sessionId"] = session, ["text"] = text } };

    [Fact]
    public void Consecutive_deltas_of_one_session_are_merged_in_order()
    {
        var batch = new JsonArray(Ev("msg.delta", "a", "Bon"), Ev("msg.delta", "a", "jour"), Ev("msg.delta", "b", "x"),
            Ev("msg.reasoning", "b", "1"), Ev("msg.reasoning", "b", "2"), Ev("msg.delta", "a", " !"),
            new JsonObject { ["ev"] = "turn.end", ["data"] = new JsonObject { ["sessionId"] = "a" } });
        RemoteService.Merge(batch);
        var got = batch.Select(e => $"{e!["ev"]}:{e["data"]!["sessionId"]}:{e["data"]!["text"]}").ToArray();
        Assert.Equal(new[] { "msg.delta:a:Bonjour", "msg.delta:b:x", "msg.reasoning:b:12", "msg.delta:a: !", "turn.end:a:" }, got);
    }

    [Fact]
    public void Long_tool_results_and_file_contents_are_cut_and_images_dropped()
    {
        var big = new string('x', 10000);
        var tool = new JsonObject { ["message"] = new JsonObject { ["role"] = "tool", ["content"] = big } };
        RemoteService.Trim(tool);
        Assert.True(((string)tool["message"]!["content"]!).Length < 4100);

        var answer = new JsonObject { ["message"] = new JsonObject { ["role"] = "assistant", ["content"] = big } };
        RemoteService.Trim(answer);
        Assert.Equal(big, (string)answer["message"]!["content"]!); // the answer itself is never cut

        var img = new JsonObject { ["message"] = new JsonObject { ["role"] = "user", ["content"] = new JsonArray(
            new JsonObject { ["type"] = "text", ["text"] = "regarde" },
            new JsonObject { ["type"] = "image_url", ["image_url"] = new JsonObject { ["url"] = "data:image/png;base64," + big } }) } };
        RemoteService.Trim(img);
        Assert.Equal("regarde", (string)img["message"]!["content"]!);

        var approval = new JsonObject { ["name"] = "write_file", ["args"] = new JsonObject { ["path"] = "a.txt", ["content"] = big } };
        RemoteService.Trim(approval);
        Assert.Equal("a.txt", (string)approval["args"]!["path"]!);
        Assert.True(((string)approval["args"]!["content"]!).Length < 4100);
    }
}
