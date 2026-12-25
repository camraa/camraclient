using System.Text.Json.Nodes;

namespace CamraClient;

/// <summary>
/// Sees the crashes that no handler can catch (memory fault, stack overflow, killed process): a file written at the start and
/// removed when the app closes. Still there at the next start, the app stopped without closing. Called once this window is the
/// only one (after SingleInstance.Acquire), so the file is never the one of an app still open.
/// </summary>
public static class LastRun
{
    static string? _file;

    public static void Start(string? dir = null)
    {
        try
        {
            var file = Path.Combine(dir ?? Store.Instance.DataDir, "running.json");
            if (File.Exists(file))
            {
                JsonNode? last = null;
                try { last = JsonNode.Parse(File.ReadAllText(file)); } catch { /* cut while it was being written */ }
                var at = last?["at"]?.GetValue<long>() ?? 0;
                // the PC was restarted or lost its power since: not a crash of the app
                var boot = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - Environment.TickCount64;
                if (at > boot) Crash.Abrupt(last?["version"]?.ToString() ?? "");
            }
            File.WriteAllText(file, new JsonObject { ["version"] = Bridge.Version, ["at"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() }.ToJsonString());
            _file = file;
            AppDomain.CurrentDomain.ProcessExit += (_, _) => End();   // also when the system asks the app to stop (SIGTERM)
        }
        catch { }
    }

    /// <summary>The app is closing, or its crash is already reported.</summary>
    public static void End()
    {
        try { if (_file != null) File.Delete(_file); } catch { }
    }
}
