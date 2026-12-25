using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Photino.NET;

namespace CamraClient;

/// <summary>macOS and Linux: same steps as src/Program.cs on Windows, without the update window (the app offers the update itself).</summary>
internal static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        if (UpdateGuard.Watch(args)) return; // this process only watched the first start of a new version
        // conversations and keys: closed to the other users of the computer
#pragma warning disable CA1416 // never built for Windows
        File.SetUnixFileMode(Store.Instance.DataDir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
#pragma warning restore CA1416
        if (!SingleInstance.Acquire(args.Contains(SingleInstance.AfterUpdate) ? TimeSpan.FromSeconds(15) : TimeSpan.Zero)) return;
        if (UpdateGuard.HandOver(args)) return; // new version not accepted yet: the previous one starts it again and watches it
        AppDomain.CurrentDomain.UnhandledException += (_, e) => { if (e.ExceptionObject is Exception ex) Crash.Capture(ex, "fatal"); };
        TaskScheduler.UnobservedTaskException += (_, e) => Crash.Capture(e.Exception, "task");
        LastRun.Start();
        Journal.Add($"démarrage {Bridge.Version}", BugReport.Os);
        AppFolder.CleanupOld();
        Platform.LoadUserPath();
        try { new MainForm(args.Contains("--hidden")).Run(); }
        catch (DllNotFoundException ex) when (OperatingSystem.IsLinux())
        {
            Console.Error.WriteLine("CAMRA : il manque WebKitGTK 4.1 ou libnotify (Debian, Ubuntu : libwebkit2gtk-4.1-0 libnotify4 ; Fedora : webkit2gtk4.1 libnotify ; Arch : webkit2gtk-4.1 libnotify).\n" + ex.Message);
            Environment.ExitCode = 1;
        }
    }
}

/// <summary>The window. Members with the names of WinForms are the ones Bridge.cs uses; the others are in src/Native.cs on Windows.</summary>
public sealed class MainForm
{
    const string Origin = "camra://app/";
    readonly PhotinoWindow _win;
    readonly BlockingCollection<string> _out = new();
    readonly string _token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)); // see wwwroot/host.js
    bool _active = true, _full, _closed;
    string _title = "CAMRA";

    public Action<string>? OnMessage;

    public MainForm(bool startMinimized)
    {
        var s = Store.Instance.Settings;
        _win = new PhotinoWindow { LogVerbosity = 0 }
            .SetTitle(_title)
            .SetUseOsDefaultSize(false).SetUseOsDefaultLocation(false)
            .SetSize(s.WindowWidth > 0 ? s.WindowWidth : 1440, s.WindowHeight > 0 ? s.WindowHeight : 900)
            .SetMinSize(900, 600)
            .Center()
            .SetMaximized(s.WindowMaximized && !startMinimized)
            .SetMinimized(startMinimized)
            .SetDevToolsEnabled(true)
            .SetGrantBrowserPermissions(true)         // microphone of the dictation; the system still asks on macOS
            .SetNotificationsEnabled(OperatingSystem.IsLinux())
            .RegisterFocusInHandler((_, _) => _active = true)
            .RegisterFocusOutHandler((_, _) => _active = false)
            .RegisterMinimizedHandler((_, _) => _active = false)
            .RegisterWebMessageReceivedHandler((_, m) => { if (m.StartsWith(_token, StringComparison.Ordinal)) OnMessage?.Invoke(m[_token.Length..]); })
#if DEBUG
            .RegisterWebMessageReceivedHandler((_, m) => { if (m.StartsWith("[test] ", StringComparison.Ordinal)) Console.WriteLine(m); })
#endif
            .RegisterCustomSchemeHandler("camra", Serve)
            .RegisterWindowClosingHandler((_, _) => !MayClose());
        var icon = Path.Combine(AppContext.BaseDirectory, "icon.png");
        if (OperatingSystem.IsLinux() && File.Exists(icon)) _win.SetIconFile(icon);
    }

    public void Run()
    {
        _bridge = new Bridge(this);
        // one thread sends to the page, so that the messages stay in order
        new Thread(() => { foreach (var json in _out.GetConsumingEnumerable()) try { _win.Invoke(() => _win.SendWebMessage(json)); } catch { } }) { IsBackground = true }.Start();
        SingleInstance.Listen(() => _win.Invoke(() => { _win.SetMinimized(false); _win.SetTopMost(true); _win.SetTopMost(TopMostWanted); }));
        _win.Load(new Uri(Origin + "index.html"));
        _win.WaitForClose();
        _closed = true;
        try { Mcp.Instance.StopAll(); } catch { }
        try { Background.StopAll(); } catch { }
        Journal.Add("fermeture");
        UpdateGuard.Closed();
        Environment.Exit(0); // threads of the interface may still be waiting
    }

    Stream Serve(object sender, string scheme, string url, out string contentType)
    {
        var path = new Uri(url).AbsolutePath.TrimStart('/');
        if (path == "") path = "index.html";
        contentType = Resources.Mime(path);
        var stream = Resources.Open(path);
        if (stream == null) { contentType = "text/plain"; return new MemoryStream(); }
        if (path != "index.html") return stream;
        using var r = new StreamReader(stream);
        var os = OperatingSystem.IsMacOS() ? "mac" : "linux";
        var html = r.ReadToEnd()
            .Replace("<head>", $"<head><script>window.CAMRA_OS=\"{os}\";window.CAMRA_TOKEN=\"{_token}\"</script><script src=\"host.js\"></script>")
            .Replace("</body>", "<script src=\"os.js\"></script></body>");
#if DEBUG // desktop/smoke.js: a script added to the page, that writes to the terminal with testLog()
        if (Environment.GetEnvironmentVariable("CAMRA_TEST_JS") is { Length: > 0 } js)
            html = html.Replace("</body>", $"<script>const testLog = s => window.external.sendMessage('[test] ' + s);\n{File.ReadAllText(js)}</script></body>");
#endif
        return new MemoryStream(Encoding.UTF8.GetBytes(html));
    }

    Bridge? _bridge;
    bool _ask = true;

    /// <summary>Answers still running: asks first, then stops and saves them.</summary>
    bool MayClose()
    {
        if (_bridge is { Busy: true })
        {
            if (_ask && _win.ShowMessage("CAMRA", Bridge.CloseQuestion, PhotinoDialogButtons.YesNo, PhotinoDialogIcon.Warning) != PhotinoDialogResult.Yes) return false;
            Task.Run(_bridge.Shutdown).Wait(TimeSpan.FromSeconds(4));
        }
        SaveSize();
        return true;
    }

    void SaveSize()
    {
        var st = Store.Instance.Settings;
        st.WindowMaximized = _win.Maximized;
        if (!st.WindowMaximized && !_win.Minimized && !_full) { st.WindowWidth = _win.Width; st.WindowHeight = _win.Height; }
        Store.Instance.SaveSettings();
    }

    // ---------------- used by Bridge.cs
    public void PostJson(string json) { if (!_closed) _out.Add(json); }
    // on its own thread: a dialog keeps the call busy until it is closed, and the answers must go on meanwhile
    public void BeginInvoke(Action a) => Task.Run(() => _win.Invoke(a));
    public void Quit(bool ask = true) { _ask = ask; _win.Close(); }
    public bool IsActive => _active;
    public bool AppActive => _active;
    public bool Visible => true;
    public void SetColor(System.Drawing.Color color) { } // the title bar is the one of the system
    public string Text { get => _title; set => _win.SetTitle(_title = value); }
    bool TopMostWanted { get; set; }
    public bool TopMost { get => TopMostWanted; set => _win.SetTopMost(TopMostWanted = value); }
    public void Minimize() => _win.SetMinimized(true);
    public void ToggleFullscreen() => _win.SetFullScreen(_full = !_full);
    public void SetZoom(double z) => _win.SetZoom((int)Math.Round(Math.Clamp(z, 0.5, 2.0) * 100));
    public Task<string> Picture() => Task.FromResult("");   // no way to draw the page: the user adds a screenshot (report.js)
    public void OpenDevTools() => throw new Exception("Clic droit dans la fenêtre > Inspecter l'élément.");
    public string ApplyHotkey() => "off";              // no global shortcut
    public void Flash() { }                             // the notification is enough

    public void Balloon(string title, string text)
    {
        try
        {
            if (OperatingSystem.IsMacOS())
                Process.Start(new ProcessStartInfo("osascript") { ArgumentList = { "-e", "on run a", "-e", "display notification (item 2 of a) with title (item 1 of a)", "-e", "end run", title, text } })?.Dispose();
            else _win.SendNotification(title, text);
        }
        catch { }
    }

    public void SetClipboard(string text)
    {
        if (OperatingSystem.IsLinux())
        {
            var c = gtk_clipboard_get(gdk_atom_intern("CLIPBOARD", false));
            gtk_clipboard_set_text(c, text, -1);
            gtk_clipboard_store(c);
            return;
        }
        using var p = Process.Start(new ProcessStartInfo("pbcopy") { RedirectStandardInput = true, StandardInputEncoding = new UTF8Encoding(false), Environment = { ["LC_CTYPE"] = "UTF-8" } })!;
        p.StandardInput.Write(text);
        p.StandardInput.Close();
        p.WaitForExit(2000);
    }

    // GTK is already there: it is what the window is made of
    [DllImport("libgdk-3.so.0")] static extern IntPtr gdk_atom_intern([MarshalAs(UnmanagedType.LPUTF8Str)] string name, bool onlyIfExists);
    [DllImport("libgtk-3.so.0")] static extern IntPtr gtk_clipboard_get(IntPtr selection);
    [DllImport("libgtk-3.so.0")] static extern void gtk_clipboard_set_text(IntPtr clipboard, [MarshalAs(UnmanagedType.LPUTF8Str)] string text, int len);
    [DllImport("libgtk-3.so.0")] static extern void gtk_clipboard_store(IntPtr clipboard);

    // ---------------- dialogs
    /// <summary>"Name|*.a;*.b|Name|*.c" as Photino wants it.</summary>
    internal static (string, string[])[] Filters(string filter)
    {
        var p = filter.Split('|');
        return Enumerable.Range(0, p.Length / 2).Select(i => (p[2 * i], p[2 * i + 1].Split(';').Select(x => x == "*.*" ? "*" : x[2..]).ToArray())).ToArray();
    }

    public string? AskSave(string name, string defaultExt, string filter, string title)
    {
        var f = _win.ShowSaveFile(title == "" ? "CAMRA" : title, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), name), Filters(filter));
        if (string.IsNullOrEmpty(f)) return null;
        return Path.HasExtension(f) ? f : f + Path.GetExtension(name);
    }

    public string? AskFolder(string title, string initial) =>
        _win.ShowOpenFolder(title, Directory.Exists(initial) ? initial : null, false)?.FirstOrDefault(x => x != "");

    public string[]? AskFiles(string title, string filter, string initial) =>
        _win.ShowOpenFile(title, Directory.Exists(initial) ? initial : null, true, Filters(filter))?.Where(x => x != "").ToArray() is { Length: > 0 } l ? l : null;
}
