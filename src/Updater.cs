using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace CamraClient;

/// <summary>
/// Self-update. The manifest (version.json) and the exe are hosted on camra.fr/download (tools/publish-update.ps1);
/// GitHub is only a fallback when camra.fr does not answer. Manifest: version, url, sha256, notes, date, mirrors[].
/// </summary>
public static class Updater
{
    static string[] ManifestUrls => Environment.GetEnvironmentVariable("CAMRA_UPDATE_URL") is { Length: > 0 } u ? [u]
        : ["https://camra.fr/download/version.json", "https://raw.githubusercontent.com/camraa/camraclient/main/version.json"];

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

    static async Task<JsonObject> Manifest()
    {
        var errors = new List<string>();
        foreach (var url in ManifestUrls)
        {
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, url + "?t=" + DateTimeOffset.UtcNow.ToUnixTimeSeconds());
                req.Headers.UserAgent.ParseAdd("CamraClient/" + Bridge.Version);
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                using var res = await Http.SendAsync(req, cts.Token);
                res.EnsureSuccessStatusCode();
                var m = JsonNode.Parse(await res.Content.ReadAsStringAsync(cts.Token))!.AsObject();
                if (m["version"] == null) throw new Exception("manifeste sans version");
                m["source"] = url;
                return m;
            }
            catch (Exception ex) { errors.Add($"{new Uri(url).Host} : {ex.Message}"); }
        }
        throw new Exception("Vérification des mises à jour impossible (" + string.Join(" ; ", errors) + ").");
    }

    public static async Task<JsonObject> Check()
    {
        var m = await Manifest();
        var latest = m["version"]?.ToString() ?? "0.0.0";
        var newer = Version.TryParse(latest, out var lv) && Version.TryParse(Bridge.Version, out var cv) && lv > cv;
        return new JsonObject
        {
            ["current"] = Bridge.Version,
            ["latest"] = latest,
            ["available"] = newer,
            ["notes"] = m["notes"]?.DeepClone(),
            ["url"] = m["url"]?.DeepClone(),
            ["mirrors"] = m["mirrors"]?.DeepClone(),
            ["sha256"] = m["sha256"]?.DeepClone(),
            ["source"] = m["source"]?.DeepClone(),
        };
    }

    /// <summary>Download URLs in order: url, then mirrors[] (strings), without duplicates.</summary>
    public static List<string> DownloadUrls(JsonObject info)
    {
        var list = new List<string>();
        if (info["url"]?.ToString() is { Length: > 0 } u) list.Add(u);
        if (info["mirrors"] is JsonArray arr)
            foreach (var x in arr)
                if (x?.GetValueKind() == System.Text.Json.JsonValueKind.String && x.ToString() is { Length: > 0 } mu && !list.Contains(mu)) list.Add(mu);
        return list;
    }

    /// <summary>Downloads, verifies and swaps the exe, then restarts. Returns false if nothing to do.</summary>
    public static async Task<bool> Install(Action<double>? progress)
    {
        var info = await Check();
        if (info["available"]?.GetValue<bool>() != true) return false;
        var urls = DownloadUrls(info);
        if (urls.Count == 0) throw new Exception("URL de mise à jour manquante.");
        var expected = info["sha256"]?.ToString()?.ToLowerInvariant() ?? "";
        var exe = Environment.ProcessPath!;
        var dir = Path.GetDirectoryName(exe)!;
        var tmp = Path.Combine(dir, Path.GetFileNameWithoutExtension(exe) + ".new.exe");

        Exception? last = null;
        var ok = false;
        foreach (var url in urls)
        {
            try
            {
                await Download(url, tmp, progress);
                if (expected != "")
                {
                    string hash;
                    await using (var fs = File.OpenRead(tmp))
                        hash = Convert.ToHexString(await SHA256.HashDataAsync(fs)).ToLowerInvariant();
                    if (hash != expected) throw new Exception("le fichier téléchargé ne correspond pas (SHA-256)");
                }
                ok = true;
                break;
            }
            catch (Exception ex)
            {
                last = new Exception($"{new Uri(url).Host} : {ex.Message}");
                try { File.Delete(tmp); } catch { }
            }
        }
        if (!ok) throw new Exception("Mise à jour annulée : " + last?.Message);
        var old = Path.Combine(dir, Path.GetFileNameWithoutExtension(exe) + ".old.exe");
        if (File.Exists(old)) File.Delete(old);
        File.Move(exe, old);        // a running exe can be renamed on Windows
        File.Move(tmp, exe);
        Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true });
        return true;
    }

    static async Task Download(string url, string tmp, Action<double>? progress)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.UserAgent.ParseAdd("CamraClient/" + Bridge.Version);
        using var res = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead);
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
}
