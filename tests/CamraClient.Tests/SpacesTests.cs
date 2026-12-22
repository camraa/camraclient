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

    [Theory]
    [InlineData("/api/spaces/tool")]
    [InlineData("/api/spaces/../memory")]
    [InlineData("/api/spaces?x=1")]
    [InlineData("https://exemple.fr/api/spaces")]
    public async Task The_page_only_reaches_the_paths_it_needs(string path) =>
        await Assert.ThrowsAsync<ArgumentException>(() => SiteClient.Spaces(path, null, CancellationToken.None));
}
