using System.Text.Json.Nodes;

namespace CamraClient.Tests;

[Collection("settings")]
public class SettingsTests
{
    [Fact]
    public void Saves_at_the_same_moment_do_not_undo_each_other()
    {
        var store = Store.Instance;
        var live = store.Settings;
        var (accent, width, tabs) = (live.Accent, live.TimelineWidth, live.OpenTabs);
        try
        {
            for (var i = 0; i < 40; i++)
            {
                Parallel.Invoke(
                    () => store.ChangeSettings(new JsonObject { ["accent"] = "#" + i }),
                    () => store.ChangeSettings(new JsonObject { ["timelineWidth"] = "w" + i }),
                    () => store.ChangeSettings(new JsonObject { ["openTabs"] = new JsonArray("t" + i) }));
                Assert.Equal(("#" + i, "w" + i, "t" + i), (store.Settings.Accent, store.Settings.TimelineWidth, store.Settings.OpenTabs.Single()));
            }
            Assert.Same(live, store.Settings); // what the scheduler or the account link is changing is not lost either
        }
        finally { store.ChangeSettings(s => (s.Accent, s.TimelineWidth, s.OpenTabs) = (accent, width, tabs)); }
    }

    [Fact]
    public void A_page_changes_only_what_it_names_and_never_the_key()
    {
        var store = Store.Instance;
        var (key, zoom, plugins) = (store.Settings.ApiKeyProtected, store.Settings.Zoom, store.Settings.Plugins);
        try
        {
            store.ChangeSettings(new JsonObject { ["zoom"] = 1.25, ["apiKeyProtected"] = "x", ["plugins"] = new JsonArray(), ["hasKey"] = true, ["unknown"] = 1 });
            Assert.Equal(1.25, store.Settings.Zoom);
            Assert.Equal(key, store.Settings.ApiKeyProtected);
            Assert.Same(plugins, store.Settings.Plugins);
            Assert.Throws<Exception>(() => store.ChangeSettings(new JsonObject { ["zoom"] = 2, ["hooks"] = new JsonArray(new JsonObject { ["name"] = "" }) }));
            Assert.Equal(1.25, store.Settings.Zoom);
        }
        finally { store.ChangeSettings(s => s.Zoom = zoom); }
    }
}
