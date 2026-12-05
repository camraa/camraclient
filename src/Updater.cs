using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace CamraClient;

/// <summary>Self-update from the GitHub repository (version.json + release/CamraClient.exe).</summary>
public static class Updater
{
    static string ManifestUrl => Environment.GetEnvironmentVariable("CAMRA_UPDATE_URL") is { Length: > 0 } u ? u
        : "https://raw.githubusercontent.com/camraa/camraclient/main/version.json";

    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(10) };

    public static void CleanupOld()
    {
        try
        {
            var dir = Path.GetDirectoryName(Environment.ProcessPath)!;
            foreach (var f in Directory.GetFiles(dir, "*.old.exe")) try { File.Delete(f); } catch { }
            foreach (var f in Directory.GetFiles(dir, "*.new.exe")) try { File.Delete(f); } catch { }
        }
        catch { }
    }

    public static async Task<JsonObject> Check()
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, ManifestUrl + "?t=" + DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        req.Headers.UserAgent.ParseAdd("CamraClient/" + Bridge.Version);
        using var res = await Http.SendAsync(req);
        res.EnsureSuccessStatusCode();
        var m = JsonNode.Parse(await res.Content.ReadAsStringAsync())!.AsObject();
        var latest = m["version"]?.ToString() ?? "0.0.0";
        var newer = Version.TryParse(latest, out var lv) && Version.TryParse(Bridge.Version, out var cv) && lv > cv;
        return new JsonObject
        {
            ["current"] = Bridge.Version,
            ["latest"] = latest,
            ["available"] = newer,
            ["notes"] = m["notes"]?.DeepClone(),
            ["url"] = m["url"]?.DeepClone(),
            ["sha256"] = m["sha256"]?.DeepClone(),
        };
    }

    /// <summary>Downloads, verifies and swaps the exe, then restarts. Returns false if nothing to do.</summary>
    public static async Task<bool> Install(Action<double>? progress)
    {
        var info = await Check();
        if (info["available"]?.GetValue<bool>() != true) return false;
        var url = info["url"]?.ToString() ?? throw new Exception("URL de mise à jour manquante.");
        var expected = info["sha256"]?.ToString()?.ToLowerInvariant() ?? "";
        var exe = Environment.ProcessPath!;
        var dir = Path.GetDirectoryName(exe)!;
        var tmp = Path.Combine(dir, Path.GetFileNameWithoutExtension(exe) + ".new.exe");

        using (var res = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead))
        {
            res.EnsureSuccessStatusCode();
            var total = res.Content.Headers.ContentLength ?? 0;
            await using var src = await res.Content.ReadAsStreamAsync();
            await using var dst = File.Create(tmp);
            var buf = new byte[1 << 16];
            long done = 0; int n;
            while ((n = await src.ReadAsync(buf)) > 0)
            {
                await dst.WriteAsync(buf.AsMemory(0, n));
                done += n;
                if (total > 0) progress?.Invoke((double)done / total);
            }
        }
        if (expected != "")
        {
            await using var fs = File.OpenRead(tmp);
            var hash = Convert.ToHexString(await SHA256.HashDataAsync(fs)).ToLowerInvariant();
            if (hash != expected) { File.Delete(tmp); throw new Exception("Le fichier téléchargé ne correspond pas (SHA-256). Mise à jour annulée."); }
        }
        var old = Path.Combine(dir, Path.GetFileNameWithoutExtension(exe) + ".old.exe");
        if (File.Exists(old)) File.Delete(old);
        File.Move(exe, old);        // a running exe can be renamed on Windows
        File.Move(tmp, exe);
        Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true });
        return true;
    }
}
