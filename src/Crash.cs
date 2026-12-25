using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace CamraClient;

/// <summary>
/// Crash reports, anonymous and opt-in. An unexpected error is written to %APPDATA%\CamraClient\crashes (version, Windows version,
/// error type, message and stack, with paths, addresses, user name, keys and e-mails masked: never any conversation content).
/// The API key is not sent with it: camra.fr cannot tell whose report it is. To get an answer: "Signaler un bug" (BugReport.cs).
/// Nothing leaves the PC unless Settings.CrashReports is "always", or the user says yes when asked at the next start.
/// </summary>
public static class Crash
{
    const int MaxPending = 20, MaxJsPerRun = 5;
    static readonly HttpClient Http = new(Net.Handler()) { Timeout = TimeSpan.FromSeconds(15) };
    static int _js;

    static string Dir => Path.Combine(Store.Instance.DataDir, "crashes");

    public static void Capture(Exception ex, string kind)
    {
        Journal.Add("plantage " + kind + " " + ex.GetType().Name, ex.Message);
        try { Write(kind, ex.GetType().FullName + ": " + ex.Message, ex.ToString()); } catch { /* never throw from a crash handler */ }
        if (kind == "fatal") LastRun.End();                     // reported here, not a second time at the next start
    }

    /// <summary>The previous run stopped without closing (LastRun.cs). What it was doing is unknown: only the version counts.</summary>
    internal static void Abrupt(string version)
    {
        Journal.Add("arrêt brutal de la version " + version);
        try { Write("abrupt", "Arrêt sans fermeture : plantage ou processus arrêté de force", "", version); } catch { }
    }

    /// <summary>Unhandled JavaScript errors of the interface (a few per run, the app keeps going).</summary>
    public static void CaptureJs(string message, string stack)
    {
        if (Interlocked.Increment(ref _js) > MaxJsPerRun) return;
        try { Write("js", message, stack); } catch { }
    }

    static void Write(string kind, string message, string stack, string? version = null)
    {
        Directory.CreateDirectory(Dir);
        if (Directory.GetFiles(Dir, "*.json").Length >= MaxPending) return;
        var report = new JsonObject
        {
            ["version"] = version ?? Bridge.Version,
            ["os"] = Environment.OSVersion.VersionString + (Environment.Is64BitOperatingSystem ? " x64" : ""),
            ["kind"] = kind,
            ["message"] = Cut(Scrub(message), 2000),
            ["stack"] = Cut(Scrub(stack), 16000),
            ["at"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
        };
        File.WriteAllText(Path.Combine(Dir, $"{DateTime.UtcNow:yyyyMMdd-HHmmssfff}-{Guid.NewGuid().ToString("N")[..6]}.json"), report.ToJsonString(), new UTF8Encoding(false));
    }

    static string Cut(string s, int max) => s.Length > max ? s[..max] : s;

    /// <summary>Masks what could identify the user or unlock their account. Public so it can be tested.</summary>
    public static string Scrub(string text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var t = text;
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (profile.Length > 3) t = t.Replace(profile, Path.GetPathRoot(profile) + (OperatingSystem.IsWindows() ? "~" : "home/~"), StringComparison.OrdinalIgnoreCase); // its name may hold a space
        // source files of the app in a stack: the name and the line are enough
        t = Regex.Replace(t, @"(?i)(?<= in )(?:[a-z]:)?[\\/][^\r\n]*[\\/]([\w.-]+\.cs:)", "$1");
        // any other path, with its file name: between quotes it may hold spaces, otherwise it stops at the first one
        t = Regex.Replace(t, @"(?i)(?<=(['""«“]\s?))(?:[a-z]:[\\/]|\\\\|/(?=\w))[^'""»”\r\n]*?(?=\s?['""»”])", "<path>");
        t = Regex.Replace(t, @"(?i)(?<![\w/])(?:[a-z]:[\\/](?!/)|\\\\)[^\s'""<>|]*", "<path>");
        t = Regex.Replace(t, @"(?<![\w:/.<])/(?:home|Users|root|mnt|media|Volumes|opt|srv|tmp|var|private|run)/[^\s'""<>|]*", "<path>");
        // servers of the user (MCP, their own API…); an address with its port, not a version number
        t = Regex.Replace(t, @"(?i)\b(?:https?|wss?|file)://(?!(?:[\w-]+\.)*camra\.(?:fr|local)\b)[^\s'""<>)]+", "<url>");
        t = Regex.Replace(t, @"\b(?:\d{1,3}\.){3}\d{1,3}:\d+", "<ip>");
        foreach (var name in new[] { Environment.UserName, Environment.MachineName })
            if (name.Length >= 3) t = Regex.Replace(t, @"(?i)(?<![\w-])" + Regex.Escape(name) + @"(?![\w-])", "<" + (name == Environment.UserName ? "user" : "pc") + ">");
        t = Regex.Replace(t, @"(?i)\b(sk|pk|rk)-[a-z0-9_\-]{8,}", "$1-***");                           // API keys
        t = Regex.Replace(t, @"(?i)\b(bearer|basic)\s+[a-z0-9._~+/=\-]{8,}", "$1 ***");
        t = Regex.Replace(t, @"(?i)\b[a-z0-9._%+\-]+@[a-z0-9.\-]+\.[a-z]{2,}\b", "<email>");
        t = Regex.Replace(t, @"(?i)\b(key|token|secret|password|pwd)=[^&\s""']+", "$1=***");
        return t;
    }

    static string[] Files() => Directory.Exists(Dir) ? Directory.GetFiles(Dir, "*.json").OrderBy(f => f).ToArray() : Array.Empty<string>();

    /// <summary>Reports waiting on this PC, and what the user chose.</summary>
    public static JsonObject Pending()
    {
        var items = new JsonArray();
        foreach (var f in Files())
        {
            try
            {
                var r = JsonNode.Parse(File.ReadAllText(f))!;
                items.Add(r.DeepClone()); // shown as it will be sent
            }
            catch { }
        }
        return new JsonObject { ["count"] = Files().Length, ["mode"] = Store.Instance.Settings.CrashReports, ["items"] = items };
    }

    public static void Discard()
    {
        foreach (var f in Files()) try { File.Delete(f); } catch { }
    }

    /// <summary>Sends the waiting reports to camra.fr. A report is deleted once the site has it (or refused it as invalid).</summary>
    public static async Task<int> Send(CancellationToken ct)
    {
        int sent = 0;
        foreach (var f in Files())
        {
            string body;
            try { body = File.ReadAllText(f); } catch { continue; }
            using var req = new HttpRequestMessage(HttpMethod.Post, SiteClient.Site + "/api/app/crash") { Content = new StringContent(body, Encoding.UTF8, "application/json") };
            req.Headers.UserAgent.ParseAdd("CamraClient/" + Bridge.Version);
            HttpResponseMessage res;
            try { res = await Http.SendAsync(req, ct); }
            catch { break; }                                    // offline: try again next start
            using (res)
            {
                var code = (int)res.StatusCode;
                if (res.IsSuccessStatusCode || code == 400 || code == 413) { try { File.Delete(f); } catch { } if (res.IsSuccessStatusCode) sent++; }
                else break;                                     // 404 (not deployed yet), 429, 5xx: keep for later
            }
        }
        return sent;
    }
}
