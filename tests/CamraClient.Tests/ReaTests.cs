namespace CamraClient.Tests;

[Collection("settings")] // CAMRA_REA_HOME is shared with ReverseToolsTests and FridaTests
public class ReaTests
{
    [Theory]
    [InlineData("v24.24.0", true)]
    [InlineData("v24.22.1", true)]
    [InlineData("v24.22.0", false)]
    [InlineData("v22.23.4", true)]
    [InlineData("v22.12.0", false)]
    [InlineData("v20.11.0", false)]
    [InlineData("v23.9.0", false)]
    [InlineData("v26.12.1", true)]
    [InlineData("v26.1.0", false)]
    [InlineData("v27.0.0", true)]
    [InlineData("", false)]
    [InlineData("garbage", false)]
    public void NodeOk_follows_the_engines_rule_of_rea(string v, bool ok) => Assert.Equal(ok, Rea.NodeOk(v));

    [Fact]
    public void Auto_uses_the_hot_cold_catalog_and_manual_the_ticked_families()
    {
        var keep = new Dictionary<string, string> { ["GHIDRA_INSTALL_DIR"] = @"C:\ghidra", ["REA_MCP_TOOL_FAMILIES"] = "old" };

        var auto = Rea.EnvFor("auto", new[] { "session" }, keep);
        Assert.Equal("hot-cold", auto["REA_MCP_TOOL_CATALOG_PROFILE"]);
        Assert.False(auto.ContainsKey("REA_MCP_TOOL_FAMILIES"));
        Assert.Equal(@"C:\ghidra", auto["GHIDRA_INSTALL_DIR"]); // the user's own settings stay

        var manual = Rea.EnvFor("manual", new[] { "electron", "nope", "session", "electron" }, keep);
        Assert.Equal("electron,session", manual["REA_MCP_TOOL_FAMILIES"]);
        Assert.False(manual.ContainsKey("REA_MCP_TOOL_CATALOG_PROFILE"));

        var none = Rea.EnvFor("manual", Array.Empty<string>());
        Assert.Equal(string.Join(",", Rea.DefaultFamilies), none["REA_MCP_TOOL_FAMILIES"]);
    }

    [Fact]
    public void Families_match_rea_7_catalog()
    {
        Assert.Equal(19, Rea.Families.Length);
        Assert.Equal(285, Rea.Families.Sum(f => f.Tools));
        Assert.All(Rea.DefaultFamilies, id => Assert.Contains(Rea.Families, f => f.Id == id));
    }

    [Fact]
    public async Task Turning_rea_on_needs_it_installed_first()
    {
        Environment.SetEnvironmentVariable("CAMRA_REA_HOME", Path.Combine(Path.GetTempPath(), "camra-rea-test-" + Guid.NewGuid().ToString("N")));
        try
        {
            await Assert.ThrowsAnyAsync<Exception>(() => Rea.SetMode("auto", null));
            await Assert.ThrowsAnyAsync<Exception>(() => Rea.SetMode("bogus", null));
            var st = Rea.Status();
            Assert.False(st["installed"]!.GetValue<bool>());
            Assert.Equal("7.1.0", st["version"]!.ToString());
        }
        finally { Environment.SetEnvironmentVariable("CAMRA_REA_HOME", null); }
    }
}
