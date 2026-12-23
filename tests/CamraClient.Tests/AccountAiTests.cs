using System.Text.Json.Nodes;

namespace CamraClient.Tests;

[Collection("settings")]
public class AccountAiTests
{
    [Fact]
    public void Prompt_and_tools_follow_the_switches()
    {
        Store.Instance.Settings.Skills = new() { new Skill { Name = "tests", Description = "à moi", Content = "x" } };
        AccountAi.SetBuiltin([new Skill { Name = "tests", Description = "intégré", Content = "y" }, new Skill { Name = "fix", Description = "corriger", Content = "z" }]);
        static JsonNode Mem(bool memory, bool auto) => JsonNode.Parse("{\"memory\":" + (memory ? "true" : "false") + ",\"auto_skills\":" + (auto ? "true" : "false") + ",\"items\":[{\"id\":7,\"content\":\"Code en C++\"}]}")!;
        var skills = JsonNode.Parse("""{"items":[{"name":"audit","description":"auditer"},{"name":"muet","description":""}]}""");
        static string Names(string mode) => string.Join(",", Tools.Definitions(mode).Select(d => d!["function"]!["name"]));

        AccountAi.Load(Mem(true, true), skills);
        Assert.Equal(new[] { "tests:à moi", "audit:auditer", "fix:corriger" }, AccountAi.Index().Select(s => s.Name + ":" + s.Description));
        Assert.Contains("[7] Code en C++", AccountAi.Prompt());
        Assert.Contains("- audit : auditer", AccountAi.Prompt());
        Assert.Equal("remember,forget,use_skill", Names("chat"));
        Assert.Contains("remember", Names("plan"));
        Assert.DoesNotContain("run_command", Names("plan"));

        AccountAi.Load(Mem(false, false), null);
        Assert.Equal("", AccountAi.Prompt());
        Assert.Equal("", Names("chat"));
        Store.Instance.Settings.Skills = new();
        AccountAi.SetBuiltin([]);
    }

    [Fact]
    public void A_sub_agent_only_reads()
    {
        static string Names(bool remote) => string.Join(",", Tools.SubAgentDefinitions(remote).Select(d => d!["function"]!["name"]));
        Assert.Equal("list_dir,read_file,search,project_map,web_search,web_fetch", Names(false));
        Assert.Equal("list_dir,read_file,search,project_map,web_search", Names(true));
        Store.Instance.Settings.WebApproval = true;
        Assert.Equal("list_dir,read_file,search,project_map", Names(false));
        Store.Instance.Settings.WebApproval = false;
    }

    [Fact]
    public async Task Chat_mode_only_runs_account_tools()
    {
        var s = new Session { Mode = "chat", Cwd = Path.GetTempPath() };
        Assert.StartsWith("Refusé", await Tools.Execute("list_dir", new JsonObject(), s, CancellationToken.None));
    }
}
