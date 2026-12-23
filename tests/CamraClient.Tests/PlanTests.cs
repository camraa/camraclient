using System.Text.Json.Nodes;

namespace CamraClient.Tests;

public class PlanTests
{
    static bool Has(Session s, bool remote) { var d = new JsonArray(); Plan.AddTools(d, s, remote); return d.Count == 1; }

    [Fact]
    public void Only_a_plan_mode_turn_started_on_this_PC_can_submit_a_plan()
    {
        Assert.True(Has(new Session { Mode = "plan" }, false));
        Assert.False(Has(new Session { Mode = "plan" }, true));   // camra.fr cannot approve it
        Assert.False(Has(new Session { Mode = "agent" }, false));
        Assert.Contains("submit_plan", Plan.Prompt(new Session { Mode = "plan" }, false));
        Assert.DoesNotContain("submit_plan", Plan.Prompt(new Session { Mode = "plan" }, true));
    }

    [Fact]
    public void An_approved_plan_switches_to_agent_and_a_correction_is_what_the_model_follows()
    {
        var (same, shown) = Plan.Result("1. Lire", new JsonObject { ["decision"] = "approve", ["plan"] = "1. Lire" });
        Assert.Contains("mode AGENT", same);
        Assert.False(shown["edited"]!.GetValue<bool>());

        var (text, edited) = Plan.Result("1. Lire", new JsonObject { ["decision"] = "approve_edits", ["plan"] = "1. Lire\n2. Tester", ["note"] = "vite" });
        Assert.Contains("2. Tester", text);
        Assert.Contains("vite", text);
        Assert.Equal("approve", edited["decision"]!.ToString());
        Assert.True(edited["edited"]!.GetValue<bool>());
    }

    [Theory]
    [InlineData("revise")]
    [InlineData("n'importe quoi")]
    public void Anything_else_is_not_an_approval(string decision)
    {
        var a = new JsonObject { ["decision"] = decision, ["note"] = "sans dépendance", ["plan"] = "autre" };
        Assert.False(Plan.IsApproval(a));
        var (text, shown) = Plan.Result("1. Lire", a);
        Assert.Contains("mode PLAN", text);
        Assert.Contains("sans dépendance", text);
        Assert.Equal("1. Lire", shown["text"]!.ToString());
        Assert.False(Plan.IsApproval(null));
    }

    [Fact]
    public void The_approved_plan_comes_back_in_the_prompt_once_a_checkpoint_has_cut_it_out()
    {
        var s = new Session { Mode = "agent" };
        s.Messages.Add(new JsonObject { ["role"] = "tool", ["plan"] = new JsonObject { ["decision"] = "approve", ["text"] = "Le plan" } });
        s.Messages.Add(new JsonObject { ["role"] = "tool", ["plan"] = new JsonObject { ["decision"] = "revise", ["text"] = "Refusé" } });
        Assert.Equal("", Plan.Prompt(s, false));
        s.SummaryUpTo = 2;
        Assert.Contains("Le plan", Plan.Prompt(s, false));
    }
}
