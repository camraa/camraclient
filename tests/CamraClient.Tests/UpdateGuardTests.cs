using System.Text.Json.Nodes;

namespace CamraClient.Tests;

/// <summary>Who gets a new version first. The return to the previous version needs real programs: tests/update-e2e.py.</summary>
public class UpdateGuardTests
{
    static JsonObject Manifest(string next) => JsonNode.Parse($$"""{ "version": "1.0.0", "url": "https://x/1.exe", "source": "camra", "next": {{next}} }""")!.AsObject();
    static string Offered(string next, bool early = false, string failed = "", string? rid = null, string id = "a") => Updater.Offer(Manifest(next), rid, early, id, failed)["version"]!.ToString();
    static string Next(int percent, string version = "1.1.0") => $$"""{ "version": "{{version}}", "url": "https://x/2.exe", "percent": {{percent}}, "platforms": { "linux-x64": { "url": "https://x/l.tgz" } } }""";

    [Fact]
    public void The_share_of_the_computers_follows_the_percentage()
    {
        int Count(int percent) => Enumerable.Range(0, 2000).Count(i => Offered(Next(percent), id: "pc" + i) == "1.1.0");
        Assert.Equal(0, Count(0));
        Assert.InRange(Count(20), 320, 480);
        Assert.InRange(Count(50), 900, 1100);
        Assert.Equal(2000, Count(100));
    }

    [Fact]
    public void A_computer_keeps_its_place_while_the_percentage_grows_and_changes_place_at_the_next_version()
    {
        var first = Enumerable.Range(0, 500).Where(i => Offered(Next(20), id: "pc" + i) == "1.1.0").ToList();
        Assert.All(first, i => Assert.Equal("1.1.0", Offered(Next(50), id: "pc" + i)));
        Assert.Contains(first, i => Updater.Group("pc" + i, "1.2.0") >= 20);
    }

    [Fact]
    public void Who_asked_to_be_first_gets_it_unless_it_is_on_hold()
    {
        Assert.Equal("1.1.0", Offered(Next(1), early: true));
        Assert.Equal("1.0.0", Offered(Next(0), early: true));
    }

    [Theory]
    [InlineData("""{ "version": "0.9.0", "url": "https://x", "percent": 100 }""")]       // older than the one for everybody
    [InlineData("""{ "version": "1.1.0", "percent": 100 }""")]                           // no file
    [InlineData("""{ "version": "1.1.0", "url": "https://x" }""")]
    [InlineData("""{ "version": "1.1.0", "url": "https://x", "percent": "beaucoup" }""")]
    [InlineData("[]")]
    [InlineData("null")]
    public void A_wrong_next_version_never_blocks_the_normal_updates(string next) => Assert.Equal("1.0.0", Offered(next));

    [Fact]
    public void The_version_that_did_not_open_is_not_offered_again_and_a_later_one_is()
    {
        Assert.Equal("1.0.0", Offered(Next(100), failed: "1.1.0"));
        Assert.Equal("1.2.0", Offered(Next(100, "1.2.0"), failed: "1.1.0"));
    }

    [Fact]
    public void Each_system_needs_its_own_file()
    {
        Assert.Equal("1.0.0", Offered(Next(100), rid: "osx-arm64"));
        var o = Updater.ForSystem(Updater.Offer(Manifest(Next(100)), "linux-x64", false, "a", ""), "linux-x64");
        Assert.Equal("https://x/l.tgz", o["url"]!.ToString());
        Assert.True(o["staged"]!.GetValue<bool>());
    }
}
