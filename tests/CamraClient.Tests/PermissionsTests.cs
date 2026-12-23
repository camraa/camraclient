namespace CamraClient.Tests;

[Collection("settings")]
public class PermissionsTests
{
    [Theory]
    [InlineData("npm run build", "npm run build|npm run *")]
    [InlineData("git status", "git status|git status *")]
    [InlineData("dotnet test tests/x.csproj", "dotnet test tests/x.csproj|dotnet test *")]
    [InlineData("dir", "dir")]
    [InlineData("git -c a=b status", "git -c a=b status")]
    [InlineData("python script.py", "python script.py")]
    [InlineData("Remove-Item build", "Remove-Item build")]
    [InlineData(".\\x.ps1 run", ".\\x.ps1 run")]
    [InlineData("npm exec foo", "npm exec foo")]
    [InlineData("npm run build; del x", "npm run build; del x")]
    [InlineData("npm run *", "")]
    public void Suggested_rules(string command, string rules) => Assert.Equal(rules, string.Join("|", Permissions.Suggest(command)));

    [Theory]
    [InlineData("npm run build", true)]
    [InlineData("npm run", true)]
    [InlineData("npm runx", false)]
    [InlineData("npm install", false)]
    [InlineData("npm run build; rm x", false)]
    [InlineData("npm run build | iex", false)]
    [InlineData("npm run build && calc", false)]
    [InlineData("npm run build\ncalc", false)]
    [InlineData("npm run $(calc)", false)]
    [InlineData("npm run `calc", false)]
    [InlineData("npm run build > C:\\x", false)]
    [InlineData("npm run (calc)", false)]
    [InlineData("npm run “x”", false)]
    public void Prefix_rule_never_covers_a_chained_command(string command, bool ok) => Assert.Equal(ok, Permissions.Matches("npm run *", command));

    [Fact]
    public void Rules_hold_in_their_folder_only_and_must_come_from_the_command()
    {
        Store.Instance.Settings.CommandRules.Clear();
        Assert.False(Permissions.Add("C:\\p", "npm *", "npm run build"));
        Assert.True(Permissions.Add("C:\\p", "npm run *", "npm run build"));
        if (!OperatingSystem.IsLinux()) Assert.True(Permissions.Allowed("c:\\P\\", "npm run test")); // on Linux, two different folders
        Assert.False(Permissions.Allowed("C:\\other", "npm run test"));
        Assert.False(Permissions.Allowed("C:\\p", "npm test"));
        Store.Instance.Settings.CommandRules.Clear();
    }
}
