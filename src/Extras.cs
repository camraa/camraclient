using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json.Nodes;
#if WINDOWS
using Microsoft.Win32;
#endif

namespace CamraClient;

/// <summary>Side-by-side model comparison: the same prompt streamed to several models at once.</summary>
public sealed class Compare(Bridge bridge)
{
    readonly ConcurrentDictionary<string, CancellationTokenSource> _runs = new();

    public string Start(JsonArray models, string text, JsonArray? images)
    {
        var runId = Guid.NewGuid().ToString("N")[..10];
        var cts = new CancellationTokenSource(TimeSpan.FromMinutes(10));
        _runs[runId] = cts;
        var list = models.Select(m => m!.ToString()).Where(m => m != "").Distinct().Take(4).ToList();
        if (list.Count == 0) throw new Exception("Choisis au moins un modèle.");
        var system = "Tu es un assistant IA. Réponds dans la langue de l'utilisateur. Utilise le Markdown pour formater.";
        var st = Store.Instance.Settings;
        if (!string.IsNullOrWhiteSpace(st.CustomInstructions)) system += "\n\nInstructions de l'utilisateur :\n" + st.CustomInstructions.Trim();
        JsonNode content = text;
        if (images is { Count: > 0 })
        {
            var parts = new JsonArray { new JsonObject { ["type"] = "text", ["text"] = text } };
            foreach (var img in images) parts.Add(new JsonObject { ["type"] = "image_url", ["image_url"] = new JsonObject { ["url"] = img!.ToString() } });
            content = parts;
        }
        var tasks = list.Select(model => Task.Run(async () =>
        {
            var sw = Stopwatch.StartNew();
            long firstMs = -1;
            try
            {
                var payload = new JsonObject
                {
                    ["model"] = Store.Sold(model),
                    ["messages"] = new JsonArray(new JsonObject { ["role"] = "system", ["content"] = system }, new JsonObject { ["role"] = "user", ["content"] = content.DeepClone() }),
                };
                var r = await ApiClient.StreamChat(payload,
                    t => { if (firstMs < 0) firstMs = sw.ElapsedMilliseconds; bridge.Emit("cmp.delta", new JsonObject { ["runId"] = runId, ["model"] = model, ["text"] = t }); },
                    t => bridge.Emit("cmp.reasoning", new JsonObject { ["runId"] = runId, ["model"] = model, ["text"] = t }),
                    cts.Token);
                bridge.Emit("cmp.done", new JsonObject
                {
                    ["runId"] = runId, ["model"] = model, ["content"] = r.Content, ["ms"] = sw.ElapsedMilliseconds, ["firstMs"] = firstMs,
                    ["prompt"] = r.PromptTokens, ["completion"] = r.CompletionTokens,
                });
            }
            catch (Exception ex)
            {
                bridge.Emit("cmp.done", new JsonObject { ["runId"] = runId, ["model"] = model, ["error"] = ex is OperationCanceledException ? "Arrêté." : ex.Message, ["ms"] = sw.ElapsedMilliseconds });
            }
        })).ToArray();
        _ = Task.WhenAll(tasks).ContinueWith(_ => { _runs.TryRemove(runId, out var c); c?.Dispose(); });
        return runId;
    }

    /// <summary>The question and the answer chosen become a conversation: nothing is asked (or paid) again.</summary>
    public static Session Keep(string model, string text, string answer, long prompt, long completion, string? cwd)
    {
        if (text.Trim() == "" || answer.Trim() == "") throw new Exception("Aucune réponse à garder.");
        var s = Store.Instance.CreateSession(cwd);
        s.Model = Store.Sold(model);
        s.Title = Agent.TitleOf(text);
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        s.Messages.Add(new JsonObject { ["role"] = "user", ["content"] = text, ["ts"] = now });
        s.Messages.Add(new JsonObject { ["role"] = "assistant", ["content"] = answer, ["model"] = s.Model, ["ts"] = now, ["usage"] = new JsonObject { ["prompt"] = prompt, ["completion"] = completion } });
        Store.Instance.SaveSession(s);
        return s;
    }

    public void Stop(string runId) { if (_runs.TryGetValue(runId, out var c)) c.Cancel(); }
}

/// <summary>Runs scheduled tasks (daily / weekdays / chosen days / one date / every N hours) while the app is open (or in the tray).</summary>
public sealed class Scheduler
{
    readonly Bridge _bridge;
    readonly Func<Session, string, bool, bool> _send;
    readonly Func<string, bool> _running;
    readonly System.Threading.Timer _timer;
    int _busy;

    public Scheduler(Bridge bridge, Func<Session, string, bool, bool> send, Func<string, bool> running)
    {
        _bridge = bridge;
        _send = send;
        _running = running;
        _timer = new System.Threading.Timer(_ => Tick(), null, TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(30));
    }

    /// <summary>Does a task with a time of day run on that day?</summary>
    static bool RunsOn(ScheduledTask t, DateTime day) => t.Kind switch
    {
        "weekdays" => day.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday),
        "weekly" => t.Days.Contains((int)day.DayOfWeek),
        _ => true,
    };

    static DateTime? Slot(ScheduledTask t) =>
        DateTime.TryParseExact(t.Date, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var d) && TimeSpan.TryParse(t.Time, out var at) ? d + at : null;

    public static DateTime? Due(ScheduledTask t, DateTime now)
    {
        if (!t.Enabled || string.IsNullOrWhiteSpace(t.Prompt)) return null;
        var last = t.LastRun > 0 ? DateTimeOffset.FromUnixTimeMilliseconds(t.LastRun).LocalDateTime : DateTime.MinValue;
        if (t.Kind == "interval")
        {
            var start = last == DateTime.MinValue ? DateTimeOffset.FromUnixTimeMilliseconds(t.CreatedAt).LocalDateTime : last;
            var next = start.AddHours(Math.Clamp(t.EveryHours, 1, 24 * 7));
            return next <= now ? next : null;
        }
        if (t.Kind == "once") // missed because CAMRA was closed: runs at the next start
            return Slot(t) is { } slot && now >= slot && last < slot && DateTimeOffset.FromUnixTimeMilliseconds(t.CreatedAt).LocalDateTime < slot ? slot : null;
        if (!TimeSpan.TryParse(t.Time, out var at)) at = new TimeSpan(8, 0, 0);
        var today = now.Date + at;
        // a task created after today's slot waits for tomorrow (no immediate catch-up run)
        var created = t.CreatedAt > 0 ? DateTimeOffset.FromUnixTimeMilliseconds(t.CreatedAt).LocalDateTime : DateTime.MinValue;
        if (now < today || last >= today || created >= today) return null;
        return RunsOn(t, today) ? today : null;
    }

    public static DateTime? Next(ScheduledTask t, DateTime now)
    {
        if (!t.Enabled) return null;
        if (t.Kind == "interval")
        {
            var last = t.LastRun > 0 ? DateTimeOffset.FromUnixTimeMilliseconds(t.LastRun).LocalDateTime : DateTimeOffset.FromUnixTimeMilliseconds(t.CreatedAt).LocalDateTime;
            var n = last.AddHours(Math.Clamp(t.EveryHours, 1, 24 * 7));
            return n < now ? now : n;
        }
        if (t.Kind == "once") return Slot(t) is { } slot && (slot > now || Due(t, now) != null) ? slot : null;
        if (!TimeSpan.TryParse(t.Time, out var at)) at = new TimeSpan(8, 0, 0);
        for (int d = 0; d < 8; d++)
        {
            var c = now.Date.AddDays(d) + at;
            if (!RunsOn(t, c)) continue;
            var lastRun = t.LastRun > 0 ? DateTimeOffset.FromUnixTimeMilliseconds(t.LastRun).LocalDateTime : DateTime.MinValue;
            if (c > lastRun && (c >= now || Due(t, now) != null)) return c;
        }
        return null;
    }

    void Tick()
    {
        if (Interlocked.Exchange(ref _busy, 1) == 1) return;
        try
        {
            var now = DateTime.Now;
            foreach (var t in Store.Instance.Settings.Tasks.ToList())
            {
                // the previous run is still working or waiting for an answer: no second one on top of it
                if (Due(t, now) == null || (t.LastSession != "" && _running(t.LastSession))) continue;
                if (t.Kind == "once") t.Enabled = false; // saved by Run
                try { Run(t.Id); } catch { }
            }
        }
        catch { }
        finally { Interlocked.Exchange(ref _busy, 0); }
    }

    /// <param name="remote">Started from camra.fr: every write/command asks, even for a task allowed to run on its own.</param>
    public string Run(string taskId, bool remote = false)
    {
        var store = Store.Instance;
        var t = store.Settings.Tasks.FirstOrDefault(x => x.Id == taskId) ?? throw new Exception("Tâche introuvable.");
        t.LastRun = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var s = store.CreateSession(t.Cwd);
        s.Cwd = t.Cwd;
        if (t.Model != "") s.Model = Store.Sold(t.Model);
        s.Mode = t.Mode is "agent" or "chat" or "plan" ? t.Mode : "agent";
        s.Title = "⏰ " + (t.Name != "" ? t.Name : "Tâche programmée");
        s.AutoApprove = !remote && t.AutoApprove && s.Mode == "agent";
        s.TaskId = t.Id;
        t.LastSession = s.Id;
        store.SaveSession(s);
        store.SaveSettings();
        _bridge.Emit("session.updated", Store.Summary(s));
        _bridge.Emit("tasks.updated", Bridge.TasksJson());
        _send(s, t.Prompt, remote);
        return s.Id;
    }
}

#if WINDOWS // macOS and Linux: desktop/System.cs
/// <summary>Per-user install (no admin): %LOCALAPPDATA%\Programs\CAMRA, Start menu shortcut, uninstall entry, autostart.</summary>
public static class Installer
{
    const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\CamraClient";
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    public static string Dir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "CAMRA");
    public static string Exe => Path.Combine(Dir, "CamraClient.exe");
    static string StartMenuLink => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "CAMRA.lnk");
    static string DesktopLink => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "CAMRA.lnk");

    public static bool IsInstalled => string.Equals(Path.GetFullPath(Environment.ProcessPath!), Path.GetFullPath(Exe), StringComparison.OrdinalIgnoreCase);
    public static bool InstalledElsewhere => !IsInstalled && File.Exists(Exe);
    /// <summary>Dev builds (bin\Debug, bin\Release, dist) never offer to install themselves.</summary>
    public static bool IsDevBuild => Environment.ProcessPath!.Contains(@"\bin\", StringComparison.OrdinalIgnoreCase) || Environment.ProcessPath!.Contains(@"\dist\", StringComparison.OrdinalIgnoreCase);

    public static JsonObject Status() => new()
    {
        ["installed"] = IsInstalled,
        ["installedElsewhere"] = InstalledElsewhere,
        ["dev"] = IsDevBuild,
        ["dir"] = Dir,
        ["autostart"] = AutoStartEnabled,
        ["desktopShortcut"] = File.Exists(DesktopLink),
        ["office"] = OfficeAddin.Installed,
    };

    public static void Install(bool desktopShortcut)
    {
        Directory.CreateDirectory(Dir);
        var src = Environment.ProcessPath!;
        if (!IsInstalled) File.Copy(src, Exe, true);
        Shortcut(StartMenuLink, Exe, L.T("CAMRA — les modèles d'IA Camra pour le reverse engineering"));
        if (desktopShortcut) Shortcut(DesktopLink, Exe, "CAMRA");
        using var k = Registry.CurrentUser.CreateSubKey(UninstallKey);
        k.SetValue("DisplayName", "CAMRA");
        k.SetValue("DisplayVersion", Bridge.Version);
        k.SetValue("Publisher", "CAMRA");
        k.SetValue("DisplayIcon", Exe + ",0");
        k.SetValue("InstallLocation", Dir);
        k.SetValue("URLInfoAbout", "https://camra.fr");
        k.SetValue("UninstallString", $"\"{Exe}\" --uninstall");
        k.SetValue("QuietUninstallString", $"\"{Exe}\" --uninstall --quiet");
        k.SetValue("NoModify", 1, RegistryValueKind.DWord);
        k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
        k.SetValue("EstimatedSize", (int)(new FileInfo(Exe).Length / 1024), RegistryValueKind.DWord);
        if (AutoStartEnabled) SetAutoStart(true); // point autostart at the installed copy
    }

    /// <summary>Called with --uninstall (from Windows "Apps" settings).</summary>
    public static void Uninstall(bool quiet)
    {
        if (!quiet && MessageBox.Show(L.T("Désinstaller CAMRA de ce PC ?"), "CAMRA", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        var deleteData = !quiet && MessageBox.Show(L.T("Supprimer aussi tes conversations et réglages (dossier %APPDATA%\\CamraClient) ?\n\nNon = les garder pour une réinstallation."),
            "CAMRA", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes;
        try { File.Delete(StartMenuLink); } catch { }
        try { File.Delete(DesktopLink); } catch { }
        try { Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, false); } catch { }
        SetAutoStart(false);
        try { OfficeAddin.Remove(); } catch { }
        var data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "CamraClient");
        // dictation model, reverse tools: downloaded by the app, useless without it
        var local = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CamraClient");
        var cmd = $"/c timeout /t 2 /nobreak >nul & rmdir /s /q \"{Dir}\" & rmdir /s /q \"{local}\"" + (deleteData ? $" & rmdir /s /q \"{data}\"" : "");
        Process.Start(new ProcessStartInfo("cmd.exe", cmd) { CreateNoWindow = true, UseShellExecute = false, WindowStyle = ProcessWindowStyle.Hidden });
        if (!quiet) MessageBox.Show(L.T("CAMRA a été désinstallé."), "CAMRA", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    public static bool AutoStartEnabled
    {
        get { using var k = Registry.CurrentUser.OpenSubKey(RunKey); return k?.GetValue("CAMRA") != null; }
    }

    public static void SetAutoStart(bool on)
    {
        using var k = Registry.CurrentUser.CreateSubKey(RunKey);
        if (on) k.SetValue("CAMRA", $"\"{(File.Exists(Exe) ? Exe : Environment.ProcessPath)}\" --hidden");
        else k.DeleteValue("CAMRA", false);
    }

    static void Shortcut(string link, string target, string description)
    {
        var t = Type.GetTypeFromProgID("WScript.Shell") ?? throw new Exception("WScript.Shell indisponible.");
        dynamic shell = Activator.CreateInstance(t)!;
        try
        {
            dynamic sc = shell.CreateShortcut(link);
            sc.TargetPath = target;
            sc.WorkingDirectory = Path.GetDirectoryName(target);
            sc.IconLocation = target + ",0";
            sc.Description = description;
            sc.Save();
        }
        finally { System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shell); }
    }
}

/// <summary>One window per data folder: a second launch brings the first one to the front.</summary>
public static class SingleInstance
{
    static Mutex? _mutex;
    static EventWaitHandle? _show;
    static string Name => "CamraClient-" + Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(System.Text.Encoding.UTF8.GetBytes(Store.Instance.DataDir.ToLowerInvariant())))[..16];

    /// <summary>Argument given to the new exe after an update installed from Settings (Updater.Install).</summary>
    public const string AfterUpdate = "--after-update";

    /// <param name="wait">How long to wait for another instance to quit (abandoned locks count as free).</param>
    public static bool Acquire(TimeSpan wait = default)
    {
        _mutex = new Mutex(true, Name, out var created);
        if (created) return true;
        if (wait > TimeSpan.Zero)
            try { if (_mutex.WaitOne(wait)) return true; }
            catch (AbandonedMutexException) { return true; } // the old version exited: the lock is ours
        _mutex.Dispose(); _mutex = null;
        try { EventWaitHandle.OpenExisting(Name + "-show").Set(); } catch { }
        return false;
    }

    /// <summary>Frees the name before relaunching a freshly updated exe (Launcher.cs). Same thread as Acquire.</summary>
    public static void Release()
    {
        try { _mutex?.ReleaseMutex(); } catch { }
        _mutex?.Dispose();
        _mutex = null;
    }

    public static void Listen(Action onShow)
    {
        _show = new EventWaitHandle(false, EventResetMode.AutoReset, Name + "-show");
        new Thread(() => { while (true) { _show.WaitOne(); try { onShow(); } catch { } } }) { IsBackground = true }.Start();
    }
}
#endif
