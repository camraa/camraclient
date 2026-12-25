using System.Drawing;
using System.Text.Json.Nodes;

namespace CamraClient.Tests;

[Collection("settings")]
public class WelcomeTests
{
    [Fact]
    public void The_trial_folder_is_made_once_and_keeps_what_is_in_it()
    {
        var docs = Path.Combine(Path.GetTempPath(), "camra-welcome-" + Guid.NewGuid().ToString("N"));
        try
        {
            var first = Welcome.TrialFolder(docs);
            var dir = first["path"]!.ToString();
            Assert.StartsWith(Path.Combine(docs, "Camra"), dir);
            Assert.True(Directory.Exists(dir));
            Assert.True(first["empty"]!.GetValue<bool>());

            File.WriteAllText(Path.Combine(dir, "bienvenue.html"), "x");
            var again = Welcome.TrialFolder(docs);
            Assert.Equal(dir, again["path"]!.ToString());
            Assert.False(again["empty"]!.GetValue<bool>()); // there is now something to explain
            Assert.True(File.Exists(Path.Combine(dir, "bienvenue.html")));
        }
        finally { try { Directory.Delete(docs, true); } catch { } }
        Assert.True(Welcome.Look(docs)["empty"]!.GetValue<bool>()); // a folder that is gone does not stop the guide
    }

    [Theory]
    [InlineData("#f4f3f8", 0xf4, 0xf3, 0xf8, false)]
    [InlineData("#0a101c", 0x0a, 0x10, 0x1c, true)]
    [InlineData("", 0x0b, 0x0a, 0x10, true)]
    [InlineData(null, 0x0b, 0x0a, 0x10, true)]
    [InlineData("#zzzzzz", 0x0b, 0x0a, 0x10, true)]
    [InlineData("url(x)#", 0x0b, 0x0a, 0x10, true)]
    public void The_window_takes_the_colour_of_the_theme(string? hex, int r, int g, int b, bool dark)
    {
        var c = Welcome.ColorOf(hex);
        Assert.Equal(Color.FromArgb(r, g, b), c);
        Assert.Equal(dark, Welcome.IsDark(c));
    }

    [Fact]
    public void Theme_and_step_of_the_guide_are_kept()
    {
        var store = Store.Instance;
        var (theme, step) = (store.Settings.Theme, store.Settings.FirstRun);
        try
        {
            store.ChangeSettings(new JsonObject { ["theme"] = "sand", ["firstRun"] = "folder" });
            Assert.Equal(("sand", "folder"), (store.Settings.Theme, store.Settings.FirstRun));
        }
        finally { store.ChangeSettings(s => (s.Theme, s.FirstRun) = (theme, step)); }
    }
}
