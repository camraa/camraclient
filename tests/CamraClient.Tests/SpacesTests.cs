using System.Text.Json.Nodes;

namespace CamraClient.Tests;

/// <summary>Projects of the camra.fr account in a turn of the agent (Spaces.cs).</summary>
public class SpacesTests
{
    static string Names(Session s) { var d = new JsonArray(); Spaces.AddTools(d, s); return string.Join(",", d.Select(x => x!["function"]!["name"])); }

    [Fact]
    public void A_project_adds_its_prompt_and_only_its_own_tools_to_its_conversations()
    {
        Session a = new(), b = new();
        Spaces.Load(a.Id, JsonNode.Parse("""{"space":{"id":"1","name":"Site","prompt":"Consignes : en vers","tools":[{"type":"function","function":{"name":"read_project_file"}},{"type":"function","function":{"name":"run_command"}}]}}"""));
        Assert.Contains("en vers", Spaces.Prompt(a));
        Assert.Equal("read_project_file", Names(a));   // the site cannot bring in a tool that acts on the PC
        Assert.Equal("", Spaces.Prompt(b));
        Assert.Equal("", Names(b));

        Spaces.Load(a.Id, null);                                   // no answer: the last one is kept
        Assert.Contains("en vers", Spaces.Prompt(a));
        Spaces.Load(a.Id, JsonNode.Parse("""{"error":"x"}"""));
        Assert.Contains("en vers", Spaces.Prompt(a));
        Spaces.Load(a.Id, JsonNode.Parse("""{"space":null}"""));   // taken out of the project
        Assert.Equal("", Spaces.Prompt(a) + Names(a));
    }

    [Fact]
    public async Task Somebody_elses_assistant_gets_no_memory_and_asks_before_each_action()
    {
        Session mine = new() { Mode = "agent" }, other = new() { Mode = "agent" };
        Spaces.Load(mine.Id, JsonNode.Parse("""{"space":{"id":"1","name":"Prof","prompt":"p","tools":[],"foreign":false}}"""));
        Spaces.Load(other.Id, JsonNode.Parse("""{"space":{"id":"2","name":"Prof","prompt":"p","tools":[],"foreign":true}}"""));
        Assert.False(Spaces.Foreign(mine));
        Assert.False(Spaces.Foreign(new Session()));
        Assert.True(Spaces.Foreign(other));
        foreach (var tool in new[] { "remember", "forget" })
            Assert.StartsWith("Refusé", await Tools.Execute(tool, JsonNode.Parse("{}"), other, CancellationToken.None));

        // no earlier "always" nor setting of the conversation counts
        other.AutoApprove = true;
        foreach (var tool in new[] { "run_command", "write_file", "edit_file", "mcp__x__y", "web_fetch" }) Assert.True(Agent.MustAsk(other, tool, true, true), tool);
        Assert.False(Agent.MustAsk(other, "read_file", true, false));
    }

    [Fact]
    public void A_skill_of_the_shop_limits_the_whole_conversation()
    {
        const string text = "$doc aide-moi\n\n[Skill « doc »]\n[Boutique Camra : écrit par une autre personne que l'utilisateur.]\nLis la doc.";
        static Session With(params string[] messages) => new() { Messages = JsonNode.Parse("[" + string.Join(",", messages) + "]")!.AsArray() };
        static string Message(string role, JsonNode content) => new JsonObject { ["role"] = role, ["content"] = content }.ToJsonString();

        Assert.True(Spaces.Foreign(With(Message("user", text), Message("assistant", "ok"), Message("user", "et maintenant ?"))));
        Assert.True(Spaces.Foreign(With(Message("user", new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text })))));
        Assert.False(Spaces.Foreign(With(Message("user", "$doc\n\n[Skill « doc »]\nMon skill, pas celui de la boutique."), Message("assistant", text))));
    }

    [Theory]
    [InlineData("/api/skills", true)]
    [InlineData("/api/skills?shared=1", true)]
    [InlineData("/api/skills/item/doc?shared=1", true)]
    [InlineData("/api/shop/install", true)]
    [InlineData("/api/shop/publish", false)]
    [InlineData("/api/skills/mine?shared=1", false)]
    [InlineData("/api/skills?shared=1&x=1", false)]
    public void The_page_reaches_the_skills_and_nothing_else(string path, bool ok) => Assert.Equal(ok, SiteClient.IsSkillPath(path));

    [Fact]
    public void A_copy_of_a_colleagues_conversation_is_limited_and_an_import_is_not()
    {
        static Session From(string via) => new() { Messages = new JsonArray(new JsonObject { ["role"] = "user", ["content"] = "bonjour", ["via"] = via }, new JsonObject { ["role"] = "user", ["content"] = "suite" }) };
        Assert.True(Spaces.Foreign(From("team")));
        Assert.False(Spaces.Foreign(From("claude")));
    }

    [Theory]
    [InlineData("/api/spaces?team=1")]
    [InlineData("/api/spaces/team")]
    [InlineData("/api/team/shared")]
    [InlineData("/api/team/shared/0123456789ab")]
    [InlineData("/api/team/shared/delete")]
    [InlineData("/api/assistants")]
    [InlineData("/api/assistants/share")]
    [InlineData("/api/prompts?lang=fr")]
    [InlineData("/api/prompts/mine/delete")]
    [InlineData("/api/app/share/abcdefghijklmn_-")]
    public void The_page_reaches_assistants_and_prompts(string path) => Assert.True(SiteClient.IsSpacePath(path));

    [Theory]
    [InlineData("/api/spaces/tool")]
    [InlineData("/api/spaces/context")]
    [InlineData("/api/prompts?lang=fr&x=1")]
    [InlineData("/api/assistants/../memory")]
    [InlineData("/api/app/share/court")]
    [InlineData("/api/app/shares/abcdefghijklmnop")]
    [InlineData("/api/spaces/../memory")]
    [InlineData("/api/spaces?x=1")]
    [InlineData("/api/spaces?team=1&x=1")]
    [InlineData("/api/team")]
    [InlineData("/api/team/remove")]
    [InlineData("/api/team/shared/../remove")]
    [InlineData("/api/team/shared/0123456789abc")]
    [InlineData("https://exemple.fr/api/spaces")]
    public async Task The_page_only_reaches_the_paths_it_needs(string path) =>
        await Assert.ThrowsAsync<ArgumentException>(() => SiteClient.Spaces(path, null, CancellationToken.None));
}
