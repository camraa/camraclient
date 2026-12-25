using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace CamraClient.Tests;

/// <summary>Spending limits (Budget.cs) and early summaries (Agent.MaybeCompact), with a fake model.</summary>
[Collection("settings")]
public sealed class BudgetTests : IDisposable
{
    readonly string _dir = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, "camra-budget-" + Guid.NewGuid().ToString("N")[..8])).FullName;
    static Settings St => Store.Instance.Settings;

    public BudgetTests() => Reset();
    public void Dispose() { Reset(); Directory.Delete(_dir, true); }
    static void Reset() => (St.AutoTest, St.AutoAccept, St.MessageCap, St.SummaryAt, St.AutoCompact) = (false, true, 0, 60_000, true);

    static (string, JsonObject) Write(int i) => ("write_file", new JsonObject { ["path"] = "a.txt", ["content"] = "v" + i });
    static JsonObject Msg(string role, int tokens) => new() { ["role"] = role, ["content"] = string.Concat(Enumerable.Range(0, tokens).Select(i => "mot ")) };
    static bool IsSummary(JsonObject r) => r["messages"]![0]!["content"]!.ToString().StartsWith("Tu résumes");

    static string Source(string file, [CallerFilePath] string here = "") => File.ReadAllText(Path.Combine(Path.GetDirectoryName(here)!, "../../src", file));

    [Fact]
    public void Rates_are_those_of_the_page()
    {
        foreach (Match m in Regex.Matches(Source("wwwroot/models.js"), "\"(camra-[a-z]+)\": ([0-9.]+)"))
            Assert.Equal(double.Parse(m.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture), Budget.Rate(m.Groups[1].Value));
    }

    [Fact]
    public void Calls_made_at_the_same_time_cannot_pass_the_limit_together()
    {
        var c = new SpendCap { Max = 100 };
        var held = c.Take(60);
        Assert.Throws<CapReached>(() => c.Take(60));
        c.Give(held, 30);
        c.Renew();
        Assert.Equal(0, c.Spent);
        held = c.Take(40);
        c.Give(held, 80);
        Assert.Equal(80, c.Spent);
        Assert.Throws<CapReached>(() => c.Take(11));     // the last call cost twice what was guessed
        Assert.Equal(20, c.Take(10));
    }

    [Fact]
    public async Task An_ordinary_message_stops_at_the_limit_of_the_settings_and_the_next_one_has_its_own()
    {
        St.MessageCap = 600_000;
        Queue<(string, JsonObject)[]> work = new(Enumerable.Range(0, 30).Select(i => new[] { Write(i) }));
        var (s, _, calls) = await FakeModel.Play(_dir, work);
        Assert.InRange(calls, 2, 4);
        Assert.Equal("budget", s.Messages[^1]!["cut"]!.ToString());
        Assert.Contains(L.Millions(600_000), s.Messages[^1]!["content"]!.ToString());
        (_, _, var again) = await FakeModel.Play(_dir, new(), again: s);
        Assert.Equal(1, again);
    }

    [Fact]
    public async Task Without_a_limit_nothing_changes()
    {
        var (s, _, calls) = await FakeModel.Play(_dir, new(Enumerable.Range(0, 12).Select(i => new[] { Write(i) })));
        Assert.Equal(13, calls);
        Assert.Null(s.Messages[^1]!["cut"]);
    }

    [Theory]
    [InlineData(60_000, 1)]
    [InlineData(0, 0)]      // "late": only near the limit of the model
    public async Task A_long_conversation_is_summarized_once_and_the_question_is_kept(int at, int summaries)
    {
        St.SummaryAt = at;
        var asked = new List<JsonObject>();
        var (s, _, _) = await FakeModel.Play(_dir, new(), message: "Et maintenant ?", request: asked.Add, setup: x =>
        {
            for (int i = 0; i < 4; i++) { x.Messages.Insert(0, Msg("assistant", 10_000)); x.Messages.Insert(0, Msg("user", 10_000)); }
        });
        Assert.Equal(summaries, asked.Count(IsSummary));
        var sent = asked.Last()["messages"]!.AsArray();
        Assert.Equal("Et maintenant ?", sent[^1]!["content"]!.ToString());
        Assert.Equal(summaries == 1, sent.Sum(m => Agent.Estimate(m)) < 40_000);
        Assert.Equal(9 + 1, s.Messages.Count);      // the user still has everything
    }

    [Fact]
    public async Task A_long_answer_gets_one_summary_not_one_before_it_and_one_inside()
    {
        File.WriteAllText(Path.Combine(_dir, "gros.txt"), string.Join("\n", Enumerable.Range(0, 1500).Select(i => $"ligne {i} " + new string('x', 40))));
        var asked = new List<JsonObject>();
        (string, JsonObject) read = ("read_file", new JsonObject { ["path"] = "gros.txt" });
        var answers = new Queue<(string, JsonObject)[]>();
        var reads = 0;
        var (s, _, _) = await FakeModel.Play(_dir, answers, request: r => { asked.Add(r); answers.Enqueue(IsSummary(r) || reads++ >= 10 ? [] : [read]); },
            setup: x => { x.Messages.Insert(0, Msg("assistant", 500)); x.Messages.Insert(0, Msg("user", 500)); });
        Assert.Equal(1, asked.Count(IsSummary));
        Assert.True(s.SummaryUpTo > 3);             // the short exchange before it and the first steps, together
        Assert.All(asked, r => Assert.True(r["messages"]!.AsArray().Sum(m => Agent.Estimate(m)) < 65_000));
        Assert.Contains(asked.Last()["messages"]!.AsArray(), m => m!["content"]!.ToString() == "Corrige add");
    }

    [Fact]
    public void A_summary_that_costs_more_than_it_saves_is_not_made()
    {
        Session With(int old) => new() { Model = "camra-gpt", Messages = new JsonArray(Msg("user", old), Msg("assistant", 10), Msg("user", 70_000)) };
        Assert.False(Agent.Worth(With(500), 2));
        Assert.True(Agent.Worth(With(40_000), 2));
    }
}
