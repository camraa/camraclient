using System.Text.RegularExpressions;

namespace CamraClient.Tests;

public class BackgroundTests
{
    [Fact]
    public async Task Start_read_and_stop()
    {
        var dir = Path.GetTempPath();
        var r = await Background.Start("echo un; sleep 60", dir, "s1", CancellationToken.None);
        var id = Regex.Match(r, "id (\\w+)").Groups[1].Value;
        Assert.Contains("toujours en cours", r);
        Assert.Contains(id, Background.List("s1"));
        if (!r.Contains("un\n")) Assert.Contains("un\n", await Background.Output(id, "s1", 10, CancellationToken.None)); // a slow PowerShell start
        Assert.StartsWith("Erreur", await Background.Output(id, "s2", 0, CancellationToken.None));                      // not this conversation's
        Assert.StartsWith("Erreur", await Background.Stop(id, "s2"));
        Assert.Contains("terminée", await Background.Stop(id, "s1"));
        Assert.Equal("", Background.List("s1"));
    }

    [Fact]
    public async Task A_command_that_ends_reports_its_exit_code()
    {
        var r = await Background.Start("exit 3", Path.GetTempPath(), "s3", CancellationToken.None);
        var id = Regex.Match(r, "id (\\w+)").Groups[1].Value;
        if (!r.Contains("code de sortie 3")) r = await Background.Output(id, "s3", 30, CancellationToken.None);
        Assert.Contains("code de sortie 3", r);
    }
}
