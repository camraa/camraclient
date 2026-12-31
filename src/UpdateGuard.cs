using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;

namespace CamraClient;

/// <summary>
/// Puts the previous version back when a new one does not open. An update keeps the previous version aside, and it is that one
/// (started with --watch-update, no window) that starts the new version and watches it. The new version is accepted once its page
/// is ready and has reached the program (Bridge "app.started"): a window that opens but stays frozen, as in 0.20.0, does not count.
/// If it crashes, cannot start or is still not ready after <see cref="Wait"/> seconds, the previous version takes its place again,
/// says so, and never installs that version by itself again. Works from the version that contains this file: the old one does the watching.
/// Files, in the data folder: update.json while a version is on trial, update-failed.json after a return, update-report.json (see Send).
/// </summary>
public static class UpdateGuard
{
    const string WatchArg = "--watch-update", WatchedArg = "--watched";
    const int MaxTries = 2; // closed that many times before it was ready: given up at the next start

    static string Trial => Path.Combine(Store.Instance.DataDir, "update.json");
    static string Failed => Path.Combine(Store.Instance.DataDir, "update-failed.json");
    static string Report => Path.Combine(Store.Instance.DataDir, "update-report.json");
    static int Wait => int.TryParse(Environment.GetEnvironmentVariable("CAMRA_UPDATE_WAIT"), out var s) ? s : 120;

    static readonly HttpClient Http = new(Net.Handler()) { Timeout = TimeSpan.FromSeconds(15) };

    /// <summary>This process is a new version not accepted yet.</summary>
    public static bool OnTrial { get; private set; }

    /// <summary>A trial is under way: the previous version must stay on the disk.</summary>
    public static bool Pending => File.Exists(Trial);

    /// <summary>The version that did not open on this computer, "" if none.</summary>
    public static string FailedVersion => Read(Failed)?["version"]?.ToString() ?? "";

    // ---------------- the version that has just installed another one

    /// <summary>After the swap: starts the new version under watch. The caller quits.</summary>
    /// <param name="exe">The new version, at its usual place.</param>
    /// <param name="kept">The previous one, put aside.</param>
    public static void Restart(JsonObject info, string exe, string kept, IEnumerable<string> args)
    {
        try
        {
            Write(Trial, new JsonObject
            {
                ["from"] = Bridge.Version, ["to"] = info["latest"]?.ToString(), ["exe"] = exe, ["kept"] = kept,
                ["staged"] = info["staged"]?.GetValue<bool>() == true, ["tries"] = 0,
            });
            StartWatcher(kept, args);
        }
        catch (Exception ex)
        {
            Crash.Capture(ex, "update");
            Delete(Trial);
            StartApp(exe, args, false); // not watched, as before
        }
    }

    static void StartWatcher(string kept, IEnumerable<string> args) =>
        Process.Start(new ProcessStartInfo(kept, [WatchArg, .. args.Where(a => a is not (WatchedArg or SingleInstance.AfterUpdate))]) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(kept)! })?.Dispose();

    /// <summary>--after-update: the previous process may still be closing, the new one waits for it.</summary>
    static Process? StartApp(string exe, IEnumerable<string> args, bool watched)
    {
        string[] all = [.. args.Where(a => a != SingleInstance.AfterUpdate), SingleInstance.AfterUpdate, .. watched ? new[] { WatchedArg } : []];
#if !WINDOWS
        if (OperatingSystem.IsMacOS() && AppFolder.Find(exe) is var app && app.EndsWith(".app", StringComparison.Ordinal)) // as from the Finder, for the permissions
            return Process.Start(new ProcessStartInfo("open", ["-n", .. watched ? new[] { "-W" } : [], app, "--args", .. all]));
#endif
        return Process.Start(new ProcessStartInfo(exe, all) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe)! });
    }

    // ---------------- the previous version, watching

    /// <summary>First thing in Main. True when this process was only there to watch: it must exit.</summary>
    public static bool Watch(string[] args)
    {
        if (args.FirstOrDefault() != WatchArg) return false;
        try { if (Read(Trial) is { } t) Watch(t, args[1..]); }
        catch (Exception ex) { Crash.Capture(ex, "update"); }
        return true;
    }

    static void Watch(JsonObject t, string[] args)
    {
        var to = t["to"]!.ToString();
        var exe = t["exe"]!.ToString();
        string? why = null;
        if (t["tries"]!.GetValue<int>() >= MaxTries) why = "fermée plusieurs fois avant d'être prête";
        else
        {
            t["closed"] = false;
            Write(Trial, t);
            Process? p = null;
            try { p = StartApp(exe, args, true); }
            catch (Exception ex) { why = "impossible à lancer : " + ex.Message; }
            // seconds spent awake: a computer that sleeps meanwhile does not make the version look frozen
            for (var s = 0; why == null; s++)
            {
                Thread.Sleep(1000);
                var gone = p == null || p.HasExited; // before reading: what it wrote when closing is then there
                var now = Read(Trial);
                if (now?["to"]?.ToString() != to) return; // accepted
                if (gone)
                {
                    if (now["closed"]?.GetValue<bool>() == true) return; // closed by the user: watched again at the next start
                    if (Running(now["pid"], exe) is { } other && other != p?.Id) return; // CAMRA was opened twice: the other one is being watched
                    why = "arrêtée toute seule";
                }
                else if (s >= Wait)
                {
                    why = $"toujours pas prête après {Wait} s";
                    try { (OperatingSystem.IsMacOS() ? Process.GetProcessById(now["pid"]!.GetValue<int>()) : p!).Kill(true); } catch { }
                    try { p!.WaitForExit(10_000); } catch { }
                }
            }
        }

        try
        {
            PutBack(exe, t["kept"]!.ToString());
            Write(Failed, new JsonObject { ["version"] = to, ["from"] = t["from"]?.ToString() });
            if (t["staged"]?.GetValue<bool>() == true) Write(Report, new JsonObject { ["version"] = to, ["result"] = "rollback" });
            Crash.Capture(new Exception($"{to} remplacée par {t["from"]} : {why}"), "rollback");
        }
        catch (Exception ex) { Crash.Capture(ex, "update"); }
        Delete(Trial); // even when the files could not be put back: otherwise each start would try the same thing again
        StartApp(exe, args, false)?.Dispose();
    }

    static int? Running(JsonNode? pid, string exe)
    {
        try
        {
            if (pid == null) return null;
            using var p = Process.GetProcessById(pid.GetValue<int>());
            return !p.HasExited && p.ProcessName == Path.GetFileNameWithoutExtension(exe) ? p.Id : null;
        }
        catch { return null; }
    }

    internal static void PutBack(string exe, string kept)
    {
#if WINDOWS
        // a copy: this process runs from the one kept aside, and reads its own file when it needs another assembly
        var tmp = Path.Combine(Path.GetDirectoryName(exe)!, Path.GetFileNameWithoutExtension(exe) + ".new.exe");
        File.Copy(kept, tmp, true);
        Retry(() => File.Move(tmp, exe, true), 60); // the exe stays locked for a moment after its process has ended
#else
        AppFolder.PutBack(AppFolder.Find(exe));
#endif
    }

    // ---------------- the new version, on trial

    /// <summary>
    /// In Main, once this process is the only CAMRA. True when the version is still on trial and was not started by its watcher
    /// (closed too early the last time, computer restarted): the watcher was started, it will start this version again. The caller exits.
    /// </summary>
    public static bool HandOver(string[] args)
    {
        if (Read(Trial) is not { } t || !IsThis(t)) return false;
        if (args.Contains(WatchedArg))
        {
            OnTrial = true;
            t["pid"] = Environment.ProcessId;
            Write(Trial, t);
            return false;
        }
        try { StartWatcher(t["kept"]!.ToString(), args); return true; }
        catch { Delete(Trial); return false; } // the previous version is no longer there: nothing to go back to
    }

    static bool IsThis(JsonObject t) => t["to"]?.ToString() == Bridge.Version && string.Equals(t["exe"]?.ToString(), Environment.ProcessPath, StringComparison.OrdinalIgnoreCase);

    /// <summary>The page is ready: the version is accepted. Returns what the page has to say.</summary>
    public static JsonObject Started()
    {
        var o = new JsonObject();
        try
        {
            if (OnTrial && Read(Trial) is { } t && IsThis(t))
            {
                if (t["staged"]?.GetValue<bool>() == true) Write(Report, new JsonObject { ["version"] = Bridge.Version, ["result"] = "ok" });
                Delete(Trial);
            }
            OnTrial = false;
            if (Read(Failed) is { } f)
            {
                if (!Updater.IsNewer(f["version"]?.ToString(), Bridge.Version)) Delete(Failed); // it, or a newer one, works now
                else if (f["told"] == null)
                {
                    f["told"] = true;
                    Write(Failed, f);
                    o["failed"] = f["version"]!.ToString();
                }
            }
            _ = Send();
        }
        catch (Exception ex) { Crash.Capture(ex, "update"); }
        return o;
    }

    /// <summary>The app closed normally. Before it was ready, that is neither a success nor a crash.</summary>
    public static void Closed()
    {
        if (!OnTrial) return;
        try
        {
            if (Read(Trial) is not { } t) return;
            t["closed"] = true;
            t["tries"] = t["tries"]!.GetValue<int>() + 1;
            Write(Trial, t);
        }
        catch { }
    }

    /// <summary>
    /// Only for a version offered to a part of the customers first (Updater.Offer): tells camra.fr that it opened, or that it had to
    /// be replaced. A version number and "ok" or "rollback", no key and no identifier. Nothing if crash reports are set to "never".
    /// </summary>
    static async Task Send()
    {
        if (Read(Report) is not { } r) return;
        if (Store.Instance.Settings.CrashReports == "never") { Delete(Report); return; }
        try
        {
            using var res = await Http.PostAsync(SiteClient.Site + "/api/app/update-result", new StringContent(r.ToJsonString(), Encoding.UTF8, "application/json"));
            if (res.IsSuccessStatusCode || (int)res.StatusCode == 400) Delete(Report);
        }
        catch { /* offline: at the next start */ }
    }

    // ---------------- files shared by two processes

    static JsonObject? Read(string file)
    {
        JsonObject? o = null;
        try { Retry(() => o = File.Exists(file) ? JsonNode.Parse(File.ReadAllText(file)) as JsonObject : null); } catch { }
        return o;
    }

    static void Write(string file, JsonObject o)
    {
        var tmp = $"{file}.{Environment.ProcessId}.tmp";
        File.WriteAllText(tmp, o.ToJsonString());
        Retry(() => File.Move(tmp, file, true));
    }

    static void Delete(string file) { try { Retry(() => File.Delete(file)); } catch { } }

    internal static void Retry(Action a, int times = 10)
    {
        for (var i = 1; ; i++)
            try { a(); return; }
            catch (Exception ex) when (i < times && ex is IOException or UnauthorizedAccessException) { Thread.Sleep(i < 10 ? 50 : 500); }
    }
}
