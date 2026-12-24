using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace CamraClient;

/// <summary>
/// Crash reports, opt-in. An unexpected error is written to %APPDATA%\CamraClient\crashes (version, Windows version,
/// error type, message and stack, with paths, user name, keys and e-mails masked: never any conversation content).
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
        try { Write(kind, ex.GetType().FullName + ": " + ex.Message, ex.ToString()); } catch { /* never throw from a crash handler */ }
    }

    /// <summary>Unhandled JavaScript errors of the interface (a few per run, the app keeps going).</summary>
    public static void CaptureJs(string message, string stack)
    {
        if (Interlocked.Increment(ref _js) > MaxJsPerRun) return;
        try { Write("js", message, stack); } catch { }
    }

    static void Write(string kind, string message, string stack)
    {
        Directory.CreateDirectory(Dir);
        if (Directory.GetFiles(Dir, "*.json").Length >= MaxPending) return;
        var report = new JsonObject
        {
            ["version"] = Bridge.Version,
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
        if (profile.Length > 3) t = t.Replace(profile, "%USERPROFILE%", StringComparison.OrdinalIgnoreCase);
        t = Regex.Replace(t, @"(?i)([a-z]:\\users\\)[^\\/\s""']+", "$1<user>");                       // other profiles, any drive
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
        foreach (var f in Files().Take(5))
        {
            try
            {
                var r = JsonNode.Parse(File.ReadAllText(f))!;
                items.Add(new JsonObject { ["kind"] = r["kind"]?.ToString(), ["message"] = r["message"]?.ToString(), ["at"] = r["at"]?.GetValue<long>() ?? 0 });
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
            var key = Store.Instance.ApiKey;
            if (key != "") req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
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
