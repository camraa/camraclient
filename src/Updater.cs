using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace CamraClient;

/// <summary>
/// Self-update. The manifest (version.json) and the exe are hosted on camra.fr/download (tools/publish-update.ps1);
/// GitHub is only a fallback when camra.fr does not answer. Manifest: version, url, sha256, notes, notes_en, date, mirrors[].
/// At every start, Launcher.cs uses this to install a newer version before the window opens.
/// </summary>
public static class Updater
{
    static string[] ManifestUrls => Environment.GetEnvironmentVariable("CAMRA_UPDATE_URL") is { Length: > 0 } u ? [u]
        : ["https://camra.fr/download/version.json", "https://raw.githubusercontent.com/camraa/camraclient/main/version.json"];

    static readonly HttpClient Http = new(Net.Handler()) { Timeout = TimeSpan.FromMinutes(10) };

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

    /// <summary>
    /// The part of the manifest for this system. Windows reads the top of it, as always; macOS and Linux read
    /// platforms["osx-arm64" | "osx-x64" | "linux-x64"] { url, sha256, mirrors? } and see no update when theirs is not published.
    /// </summary>
    internal static JsonObject ForSystem(JsonObject m, string? rid)
    {
        if (rid == null) return m;
        var o = m["platforms"]?[rid]?.DeepClone() as JsonObject ?? new JsonObject();
        o["version"] = o["url"] == null ? Bridge.Version : m["version"]?.DeepClone();
        o["notes"] = m["notes"]?.DeepClone();
        o["notes_en"] = m["notes_en"]?.DeepClone();
        o["source"] = m["source"]?.DeepClone();
        return o;
    }

    static string? Rid => OperatingSystem.IsWindows() ? null
        : (OperatingSystem.IsMacOS() ? "osx-" : "linux-") + System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant();

    static async Task<JsonObject> Manifest(TimeSpan timeout, CancellationToken ct)
    {
        var errors = new List<string>();
        foreach (var url in ManifestUrls)
        {
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, url + "?t=" + DateTimeOffset.UtcNow.ToUnixTimeSeconds());
                req.Headers.UserAgent.ParseAdd("CamraClient/" + Bridge.Version);
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(timeout);
                using var res = await Http.SendAsync(req, cts.Token);
                res.EnsureSuccessStatusCode();
                var m = JsonNode.Parse(await res.Content.ReadAsStringAsync(cts.Token))!.AsObject();
                if (m["version"] == null) throw new Exception("manifeste sans version");
                m["source"] = url;
                return m;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested) { errors.Add($"{new Uri(url).Host} : {ex.Message}"); }
        }
        ct.ThrowIfCancellationRequested();
        throw new Exception("Vérification des mises à jour impossible (" + string.Join(" ; ", errors) + ").");
    }

    /// <summary>True when <paramref name="latest"/> is strictly newer than <paramref name="current"/>.</summary>
    public static bool IsNewer(string? latest, string? current) =>
        Version.TryParse(latest, out var lv) && Version.TryParse(current, out var cv) && lv > cv;

    public static Task<JsonObject> Check() => Check(TimeSpan.FromSeconds(20), CancellationToken.None);

    public static async Task<JsonObject> Check(TimeSpan timeout, CancellationToken ct)
    {
        var m = ForSystem(await Manifest(timeout, ct), Rid);
        var latest = m["version"]?.ToString() ?? "0.0.0";
        return new JsonObject
        {
            ["current"] = Bridge.Version,
            ["latest"] = latest,
            ["available"] = IsNewer(latest, Bridge.Version),
            ["notes"] = m["notes"]?.DeepClone(),
            ["notes_en"] = m["notes_en"]?.DeepClone(),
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

    /// <summary>From the app (Settings → About): downloads, verifies and swaps the exe, then restarts. False if nothing to do.</summary>
    public static async Task<bool> Install(Action<double>? progress)
    {
        var info = await Check();
        if (info["available"]?.GetValue<bool>() != true) return false;
#if !WINDOWS
        await AppFolder.Update(info, progress, CancellationToken.None); // desktop/System.cs
        AppFolder.Restart();
        return true;
#else
        await Apply(info, progress, CancellationToken.None);
        // this process still holds the single-instance lock: the new one waits for it to quit (Program.Main)
        var psi = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(Environment.ProcessPath)! };
        psi.ArgumentList.Add(SingleInstance.AfterUpdate);
        Process.Start(psi);
        return true;
#endif
    }

    /// <summary>
    /// Downloads the exe described by <paramref name="info"/> (url, then mirrors), checks its SHA-256 and puts it in place of
    /// <paramref name="exe"/> (the running exe by default: Windows lets a running exe be renamed). The previous exe stays as
    /// *.old.exe until the next start (CleanupOld). Restarts nothing. On any failure the current exe is left as it was.
    /// </summary>
    public static async Task Apply(JsonObject info, Action<double>? progress, CancellationToken ct, string? exe = null)
    {
        exe ??= Environment.ProcessPath!;
        var dir = Path.GetDirectoryName(exe)!;
        var tmp = Path.Combine(dir, Path.GetFileNameWithoutExtension(exe) + ".new.exe");
        await Fetch(info, tmp, progress, ct);
        var old = Path.Combine(dir, Path.GetFileNameWithoutExtension(exe) + ".old.exe");
        if (File.Exists(old)) File.Delete(old);
        File.Move(exe, old);
        try { File.Move(tmp, exe); }
        catch
        {
            File.Move(old, exe); // put the working version back
            try { File.Delete(tmp); } catch { }
            throw;
        }
    }

    /// <summary>Downloads the file described by <paramref name="info"/> to <paramref name="tmp"/> and checks its SHA-256.</summary>
    internal static async Task Fetch(JsonObject info, string tmp, Action<double>? progress, CancellationToken ct)
    {
        var urls = DownloadUrls(info);
        if (urls.Count == 0) throw new Exception("URL de mise à jour manquante.");
        var expected = info["sha256"]?.ToString()?.Trim().ToLowerInvariant() ?? "";
        // never install an exe that cannot be checked
        if (expected.Length != 64 || !expected.All(Uri.IsHexDigit)) throw new Exception("Mise à jour refusée : empreinte SHA-256 absente ou invalide dans le manifeste.");

        Exception? last = null;
        var ok = false;
        foreach (var url in urls)
        {
            try
            {
                await Download(url, tmp, progress, ct);
                string hash;
                await using (var fs = File.OpenRead(tmp))
                    hash = Convert.ToHexString(await SHA256.HashDataAsync(fs, ct)).ToLowerInvariant();
                if (hash != expected) throw new Exception("le fichier téléchargé ne correspond pas (SHA-256)");
                ok = true;
                break;
            }
            catch (Exception ex)
            {
                try { File.Delete(tmp); } catch { }
                if (ct.IsCancellationRequested) throw new OperationCanceledException("Mise à jour annulée.", ex, ct);
                last = new Exception($"{new Uri(url).Host} : {ex.Message}");
            }
        }
        if (!ok) throw new Exception("Mise à jour annulée : " + last?.Message);
        LoadAll(typeof(Updater).Assembly, []);
    }

    /// <summary>
    /// Loads every assembly the app can still need, before its exe is replaced. A single-file exe reads its assemblies from
    /// its own path on first use: after the swap that path holds the new version, the load fails, and the old process died
    /// before it could start the new one ("installs but does not restart", up to 0.20.2).
    /// </summary>
    internal static void LoadAll(System.Reflection.Assembly from, HashSet<string> seen)
    {
        foreach (var name in from.GetReferencedAssemblies())
            if (seen.Add(name.Name ?? ""))
                try { LoadAll(System.Reflection.Assembly.Load(name), seen); } catch { /* optional reference, not shipped */ }
    }

    static async Task Download(string url, string tmp, Action<double>? progress, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.UserAgent.ParseAdd("CamraClient/" + Bridge.Version);
        using var res = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        res.EnsureSuccessStatusCode();
        var total = res.Content.Headers.ContentLength ?? 0;
        await using var src = await res.Content.ReadAsStreamAsync(ct);
        await using var dst = File.Create(tmp);
        var buf = new byte[1 << 16];
        long done = 0; int n;
        while ((n = await src.ReadAsync(buf, ct)) > 0)
        {
            await dst.WriteAsync(buf.AsMemory(0, n), ct);
            done += n;
            if (total > 0) progress?.Invoke((double)done / total);
        }
    }
}
