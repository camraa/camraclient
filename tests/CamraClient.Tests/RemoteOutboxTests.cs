using System.Text.Json.Nodes;

namespace CamraClient.Tests;

/// <summary>Nothing the phone is waiting for may be lost on the way to camra.fr (RemoteOutbox.cs).</summary>
public class RemoteOutboxTests
{
    readonly RemoteOutbox _out = new();

    static JsonObject Data(string session, string call = "") => new() { ["sessionId"] = session, ["callId"] = call };
    static string[] Names(JsonArray? batch) => batch?.Select(e => (string)e!["ev"]!).ToArray() ?? [];
    string[] Running() => _out.Running().Select(x => (string)x!).Order().ToArray();

    [Fact]
    public void An_approval_whose_request_failed_is_sent_again_in_order()
    {
        _out.Add("turn.start", Data("a"));
        _out.Add("msg.delta", Data("a"));
        _out.Add("tool.approval", Data("a", "c1"));
        Assert.Equal(["turn.start", "msg.delta", "tool.approval"], Names(_out.Take(400)));
        _out.Add("tool.running", Data("a", "c2"));
        _out.Retry();
        Assert.Equal(["turn.start", "tool.approval"], Names(_out.Take(2))); // the text is not repeated
        _out.Sent();
        Assert.Equal(["tool.running"], Names(_out.Take(400)));
        _out.Sent();
        Assert.Null(_out.Take(400));
    }

    [Fact]
    public void Offline_the_requests_and_the_end_wait_and_the_text_is_dropped()
    {
        _out.Add("msg.delta", Data("a"), online: false);
        _out.Add("tool.approval", Data("a", "c1"), online: false);
        _out.Add("turn.end", Data("a"), online: false);
        Assert.Equal(["tool.approval", "turn.end"], Names(_out.Take(400)));
    }

    [Fact]
    public void A_turn_counts_as_running_until_the_site_has_its_end()
    {
        _out.Add("turn.start", Data("a"));
        _out.Add("turn.start", Data("b"));
        _out.Add("turn.end", Data("a"));
        Assert.Equal(["a", "b"], Running());
        _out.Take(400);
        Assert.Equal(["a", "b"], Running()); // on its way
        _out.Retry();
        Assert.Equal(["a", "b"], Running());
        _out.Take(400);
        _out.Sent();
        Assert.Equal(["b"], Running());
    }

    [Fact]
    public void A_turn_that_the_web_may_no_longer_see_still_ends()
    {
        _out.Add("turn.start", Data("a"));
        _out.End("a");
        _out.End("never shown");
        Assert.Equal(["turn.start", "turn.end"], Names(_out.Take(400)));
        _out.Sent();
        Assert.Empty(Running());
    }

    [Fact]
    public void A_site_that_restarted_gets_the_turns_and_the_unanswered_requests_again()
    {
        _out.Add("turn.start", Data("done"));
        _out.Add("tool.approval", Data("done", "c0"));
        _out.Add("turn.end", Data("done"));
        _out.Add("turn.start", Data("a"));
        _out.Add("tool.approval", Data("a", "c1"));
        _out.Add("tool.running", Data("a", "c1")); // allowed
        _out.Add("tool.approval", Data("a", "c2"));
        _out.Add("msg.append", new JsonObject { ["sessionId"] = "a", ["message"] = new JsonObject { ["role"] = "tool", ["tool_call_id"] = "c2" } }); // denied
        _out.Add("tool.question", Data("a", "c3"));
        _out.Take(400);
        _out.Sent();

        _out.Resend();
        var again = _out.Take(400);
        Assert.Equal(["turn.start", "tool.question"], Names(again));
        Assert.Equal("c3", (string)again![1]!["data"]!["callId"]!);
    }
}
