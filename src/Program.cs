using System.Runtime.InteropServices;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace CamraClient;

internal static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        if (args.Contains("--uninstall"))
        {
            Installer.Uninstall(args.Contains("--quiet"));
            return;
        }
        if (UpdateGuard.Watch(args)) return; // this process only watched the first start of a new version
        // after an update from Settings the previous version is still closing: wait for it instead of quitting
        if (!SingleInstance.Acquire(args.Contains(SingleInstance.AfterUpdate) ? TimeSpan.FromSeconds(60) : TimeSpan.Zero)) return; // the running window was brought to the front
        if (UpdateGuard.HandOver(args)) return; // new version not accepted yet: the previous one starts it again and watches it
        // unexpected errors are kept on this PC (Crash.cs); they are only sent with the user's consent
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) =>
        {
            Crash.Capture(e.Exception, "ui");
            using var dlg = new ThreadExceptionDialog(e.Exception);
            if (dlg.ShowDialog() == DialogResult.Abort) Application.Exit();
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) => { if (e.ExceptionObject is Exception ex) Crash.Capture(ex, "fatal"); };
        TaskScheduler.UnobservedTaskException += (_, e) => Crash.Capture(e.Exception, "task");
        Updater.CleanupOld();
        if (Launcher.UpdateAndRelaunch(args)) return; // a newer version was installed and started
        LastRun.Start();
        Journal.Add($"démarrage {Bridge.Version}", BugReport.Os);
        var form = new MainForm(args.Contains("--hidden"));
        SingleInstance.Listen(() => form.BeginInvoke(form.ShowFromTray));
        Application.Run(form);
        UpdateGuard.Closed();
    }
}

public sealed partial class MainForm : Form
{
    internal const string Origin = "https://app.camra.local/";
    WebView2 _web = NewView();
    static WebView2 NewView() => new() { Dock = DockStyle.Fill, DefaultBackgroundColor = Welcome.ColorOf(Store.Instance.Settings.WindowColor) };
    Bridge? _bridge;
    CoreWebView2Environment? _env;
    QuickWindow? _quick;
    DictateWindow? _dictate;

    readonly bool _startHidden;

    public MainForm(bool startHidden = false)
    {
        _startHidden = startHidden;
        Text = "CAMRA";
        BackColor = _web.DefaultBackgroundColor;
        MinimumSize = new Size(900, 600);
        var s = Store.Instance.Settings;
        Size = new Size(s.WindowWidth > 0 ? s.WindowWidth : 1440, s.WindowHeight > 0 ? s.WindowHeight : 900);
        StartPosition = FormStartPosition.CenterScreen;
        if (s.WindowMaximized) WindowState = FormWindowState.Maximized;
        try { Icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath!); } catch { }
        Controls.Add(_web);
        Load += async (_, _) => await InitAsync();
        FormClosing += (_, e) =>
        {
            var st = Store.Instance.Settings;
            if (st.CloseToTray && !_quitting && !_stopped && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                Hide();
                Balloon("CAMRA", "L'application continue dans la zone de notification.");
                return;
            }
            if (!_stopped && _bridge is { Busy: true } bridge)
            {
                if (e.CloseReason == CloseReason.UserClosing)
                {
                    // the window stays open while the answers are being saved, then closes for good
                    e.Cancel = true;
                    if (_ask && MessageBox.Show(this, Bridge.CloseQuestion, "CAMRA", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) { _quitting = false; return; }
                    _stopped = true;
                    BeginInvoke(async () => { try { await bridge.Shutdown(); } catch { } Close(); });
                    return;
                }
                Task.Run(bridge.Shutdown).Wait(TimeSpan.FromSeconds(4)); // Windows is shutting down: no question
            }
            st.WindowMaximized = WindowState == FormWindowState.Maximized;
            if (WindowState == FormWindowState.Normal && FormBorderStyle != FormBorderStyle.None) { st.WindowWidth = Width; st.WindowHeight = Height; }
            Store.Instance.SaveSettings();
        };
        FormClosed += (_, _) =>
        {
            try { Mcp.Instance.StopAll(); } catch { }
            try { Background.StopAll(); } catch { }
            LastRun.End(); // Windows may stop the process right after this
            Journal.Add("fermeture");
            _tray.Visible = false;
            _tray.Dispose();
        };
        BuildTray();
    }

    // ---------------- tray, hotkey, window helpers ----------------
    readonly NotifyIcon _tray = new();
    readonly List<DateTime> _pageCrashes = new(); // the recent ones
    bool _quitting, _stopped, _ask = true;
    bool _fullscreen;
    FormWindowState _prevState;

    void BuildTray()
    {
        try { _tray.Icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath!); } catch { _tray.Icon = SystemIcons.Application; }
        _tray.Text = "CAMRA";
        var menu = new ContextMenuStrip();
        menu.Items.Add(L.T("Ouvrir CAMRA"), null, (_, _) => ShowFromTray());
        menu.Items.Add(L.T("Nouvelle conversation"), null, (_, _) => { ShowFromTray(); _bridge?.Emit("app.quickask", null); });
        menu.Items.Add(L.T("Question rapide"), null, async (_, _) => await ShowQuick());
        var bubble = new ToolStripMenuItem(L.T("Bulle flottante"), null, (_, _) => SetBubble(!Store.Instance.Settings.Bubble));
        menu.Items.Add(bubble);
        menu.Opening += (_, _) => bubble.Checked = Store.Instance.Settings.Bubble;
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(L.T("Quitter"), null, (_, _) => Quit());
        _tray.ContextMenuStrip = menu;
        _tray.DoubleClick += (_, _) => ShowFromTray();
        _tray.BalloonTipClicked += (_, _) => ShowFromTray();
        _tray.Visible = true;
    }

    /// <param name="ask">false: closes even if an answer is running (an update is in place).</param>
    public void Quit(bool ask = true) { _quitting = true; _ask = ask; Close(); }

    public void ShowFromTray()
    {
        if (!Visible) Show();
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Activate();
        BringToFront();
        _web.Focus();
    }

    public void Balloon(string title, string text)
    {
        try { _tray.ShowBalloonTip(5000, title, text, ToolTipIcon.None); } catch { }
    }

    /// <summary>For the tests: the result of a script in the page, as JSON. On the window's thread.</summary>
    internal Task<string> Eval(string js) => _web.CoreWebView2?.ExecuteScriptAsync(js) ?? Task.FromResult("null");

    public void SetZoom(double z) { if (_web.CoreWebView2 != null) _web.ZoomFactor = Math.Clamp(z, 0.5, 2.0); }

    public async Task<bool> SavePdf(string html, string path) { await Pdf.Save(_web.CoreWebView2.Environment, Handle, html, path); return true; }

    public void ToggleFullscreen()
    {
        if (!_fullscreen) { _prevState = WindowState; FormBorderStyle = FormBorderStyle.None; WindowState = FormWindowState.Normal; WindowState = FormWindowState.Maximized; }
        else { FormBorderStyle = FormBorderStyle.Sizable; WindowState = _prevState; }
        _fullscreen = !_fullscreen;
    }

    [DllImport("user32.dll")] internal static extern bool RegisterHotKey(IntPtr hWnd, int id, uint mods, uint vk);
    [DllImport("user32.dll")] internal static extern bool UnregisterHotKey(IntPtr hWnd, int id);
    const int HotkeyId = 0xCA3A, DictateHotkeyId = 0xCA3B;

    public string ApplyHotkey() => ApplyHotkey(HotkeyId, Store.Instance.Settings.HotkeyEnabled, Store.Instance.Settings.Hotkey);
    public string ApplyDictateHotkey() => ApplyHotkey(DictateHotkeyId, Store.Instance.Settings.DictateAnywhere, Store.Instance.Settings.DictateHotkey);

    string ApplyHotkey(int id, bool on, string combo)
    {
        UnregisterHotKey(Handle, id);
        if (!on || string.IsNullOrWhiteSpace(combo)) return "off";
        var (mods, key) = ParseHotkey(combo);
        if (key == Keys.None) return "invalid";
        return RegisterHotKey(Handle, id, mods, (uint)key) ? "ok" : "taken";
    }

    internal static (uint Mods, Keys Key) ParseHotkey(string combo)
    {
        uint mods = 0x4000; // MOD_NOREPEAT
        Keys key = Keys.None;
        foreach (var part in combo.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            switch (part.ToLowerInvariant())
            {
                case "ctrl": case "control": mods |= 0x2; break;
                case "alt": mods |= 0x1; break;
                case "shift": mods |= 0x4; break;
                case "win": mods |= 0x8; break;
                case "space": key = Keys.Space; break;
                default:
                    if (Enum.TryParse<Keys>(part.Length == 1 ? part.ToUpperInvariant() : part, true, out var k)) key = k;
                    break;
            }
        }
        return (mods, key);
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x0312 && m.WParam.ToInt32() == HotkeyId)
        {
            if (Store.Instance.Settings.HotkeyAction != "window")
            {
                if (_quick is { Visible: true } && Form.ActiveForm == _quick) _quick.Hide();
                else _ = ShowQuick();
            }
            else if (Visible && Form.ActiveForm == this && WindowState != FormWindowState.Minimized) { if (Store.Instance.Settings.CloseToTray) Hide(); else WindowState = FormWindowState.Minimized; }
            else { ShowFromTray(); _bridge?.Emit("app.quickask", null); }
        }
        else if (m.Msg == 0x0312 && m.WParam.ToInt32() == DictateHotkeyId) _ = ShowDictate();
        base.WndProc(ref m);
    }

    /// <summary>Dictation into the application in front (DictateWindow.cs). In CAMRA itself: the dictation of the message field.</summary>
    async Task ShowDictate()
    {
        if (_bridge == null || _env == null) return; // still starting
        if (_dictate is not { Busy: true } && Form.ActiveForm == this) { _bridge.Emit("dictate.here", null); return; }
        if (_dictate is { Failed: true }) { _dictate.Dispose(); _dictate = null; }
        try { await (_dictate ??= new DictateWindow(_bridge.Attach, _bridge.Emit)).Toggle(_env); }
        catch (Exception ex)
        {
            Crash.Capture(ex, "dictate");
            _dictate?.Dispose();
            _dictate = null;
            Balloon("CAMRA", L.T("La dictée dans les autres logiciels n'a pas pu s'ouvrir."));
        }
    }
    public DictateWindow? Dictate => _dictate;

    /// <summary>The small question window (QuickWindow.cs). If it cannot open, the main window does the job.</summary>
    /// <param name="near">Opened from the bubble, where it is.</param>
    public async Task ShowQuick(Rectangle? near = null)
    {
        if (_bridge == null || _env == null || _capturing) return; // still starting, or behind the capture
        try { await (_quick ??= new QuickWindow(_bridge)).Open(_env, near); }
        catch (Exception ex)
        {
            Crash.Capture(ex, "quick");
            _quick?.Dispose();
            _quick = null;
            ShowFromTray();
            _bridge.Emit("app.quickask", null);
        }
    }
    public QuickWindow? Quick => _quick;

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        PaintTitleBar();
    }

    void PaintTitleBar()
    {
        int dark = Welcome.IsDark(BackColor) ? 1 : 0; // white or black title and buttons
        DwmSetWindowAttribute(Handle, 20, ref dark, sizeof(int));
        int color = BackColor.B << 16 | BackColor.G << 8 | BackColor.R; // COLORREF
        DwmSetWindowAttribute(Handle, 35, ref color, sizeof(int));
        if (!Visible) return;
        // Windows 10 only draws the title bar again when the window becomes active or inactive
        var active = ActiveForm == this ? 1 : 0;
        SendMessage(Handle, WM_NCACTIVATE, 1 - active, 0);
        SendMessage(Handle, WM_NCACTIVATE, active, 0);
    }

    /// <summary>The background of the theme on screen: title bar, and what is seen before a page is painted.</summary>
    public void SetColor(Color color)
    {
        BackColor = _web.DefaultBackgroundColor = color;
        PaintTitleBar();
        _quick?.SetColor(color);
        _dictate?.SetColor(color);
    }

    const int WM_NCACTIVATE = 0x86;
    [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);
    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    async Task InitAsync()
    {
        var first = _bridge == null;
        try
        {
            var dataDir = Path.Combine(Store.Instance.DataDir, "webview");
            _env = await CoreWebView2Environment.CreateAsync(null, dataDir);
            await _web.EnsureCoreWebView2Async(_env);
        }
        catch (Exception ex)
        {
            MessageBox.Show(L.T("WebView2 Runtime introuvable. Installe-le depuis https://go.microsoft.com/fwlink/p/?LinkId=2124703") + "\n\n" + ex.Message,
                "CAMRA", MessageBoxButtons.OK, MessageBoxIcon.Error);
            Close();
            return;
        }
        var core = _web.CoreWebView2;
        core.Settings.AreDevToolsEnabled = true;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.AreDefaultContextMenusEnabled = true;
        core.Settings.IsZoomControlEnabled = false;
        Serve(core);
        // The frame of the artifacts runs code written by the model. Its page allows no network request; going to another
        // address would be the one way left to send something out or show another site, so that is refused too.
        core.FrameCreated += (_, a) =>
        {
            if (a.Frame.Name != "camra-artifact") return;
            a.Frame.NavigationStarting += (_, n) => { if (!Artifacts.MayLoad(n.Uri, Origin)) n.Cancel = true; };
        };
        AllowMicrophone(core);
        core.ProcessFailed += (_, a) =>
        {
            Crash.Capture(new Exception($"{a.ProcessFailedKind} {a.Reason} 0x{a.ExitCode:X8}"), "webview");
            var whole = a.ProcessFailedKind == CoreWebView2ProcessFailedKind.BrowserProcessExited;
            if (!whole && a.ProcessFailedKind != CoreWebView2ProcessFailedKind.RenderProcessExited) return; // WebView2 starts the others again itself
            // the answers go on in the app, a new page shows them again. Not for ever if it crashes each time
            _pageCrashes.RemoveAll(t => DateTime.UtcNow - t > TimeSpan.FromMinutes(10));
            _pageCrashes.Add(DateTime.UtcNow);
            if (_pageCrashes.Count > 3) BeginInvoke(() => MessageBox.Show(this, L.T("L'affichage de CAMRA s'est arrêté plusieurs fois. Ferme CAMRA et rouvre-le."), "CAMRA", MessageBoxButtons.OK, MessageBoxIcon.Warning));
            else BeginInvoke(whole ? NewPage : core.Reload);
        };
        core.WebMessageReceived += (_, e) => OnMessage?.Invoke(WithPaths(e));
        _bridge ??= new Bridge(this);
        SetZoom(Store.Instance.Settings.Zoom);
        ApplyHotkey();
        ApplyDictateHotkey();
        ApplyBubble();
        core.Navigate(Origin + "index.html");
        if (_startHidden && first) BeginInvoke(Hide);
    }

    /// <summary>The whole engine has stopped, and the views that used it are dead: new ones. The bridge and the answers go on.</summary>
    async void NewPage()
    {
        _quick?.Dispose();
        _dictate?.Dispose();
        (_quick, _dictate) = (null, null);
        Controls.Remove(_web);
        _web.Dispose();
        Controls.Add(_web = NewView());
        await InitAsync();
    }

    /// <summary>For the tests.</summary>
    internal uint BrowserProcess => _web.CoreWebView2.BrowserProcessId;

    /// <summary>Microphone for the dictation, clipboard for paste; only for the app's own pages.</summary>
    internal static void AllowMicrophone(CoreWebView2 core) => core.PermissionRequested += (_, a) =>
    {
        if (a.Uri.StartsWith(Origin, StringComparison.OrdinalIgnoreCase) &&
            a.PermissionKind is CoreWebView2PermissionKind.Microphone or CoreWebView2PermissionKind.ClipboardRead)
        {
            a.State = CoreWebView2PermissionState.Allow;
            a.SavesInProfile = true;
        }
    };

    /// <summary>A message sent with dropped files (wwwroot/reverse.js): the page never knows where they are, the window does.</summary>
    static string WithPaths(CoreWebView2WebMessageReceivedEventArgs e)
    {
        var json = e.WebMessageAsJson;
        // null, not an empty list, for an ordinary message: that is every call of the page
        if (e.AdditionalObjects is not { Count: > 0 } files) return json;
        var paths = files.OfType<CoreWebView2File>().Select(f => (System.Text.Json.Nodes.JsonNode?)f.Path).ToArray();
        if (System.Text.Json.Nodes.JsonNode.Parse(json) is not System.Text.Json.Nodes.JsonObject m || m["params"] is not System.Text.Json.Nodes.JsonObject p) return json;
        p["paths"] = new System.Text.Json.Nodes.JsonArray(paths);
        return m.ToJsonString();
    }

    /// <summary>The pages come from the exe, and nothing else is ever loaded in the window.</summary>
    internal static void Serve(CoreWebView2 core)
    {
        core.AddWebResourceRequestedFilter(Origin + "*", CoreWebView2WebResourceContext.All);
        core.WebResourceRequested += (_, a) =>
        {
            var path = new Uri(a.Request.Uri).AbsolutePath.TrimStart('/');
            if (path == "") path = "index.html";
            var stream = Resources.Open(path);
            a.Response = stream is null
                ? core.Environment.CreateWebResourceResponse(null, 404, "Not Found", "")
                : core.Environment.CreateWebResourceResponse(stream, 200, "OK",
                    "Content-Type: " + Resources.Mime(path) + "\r\nCache-Control: no-store");
        };
        core.NewWindowRequested += (_, a) =>
        {
            a.Handled = true;
            OpenExternal(a.Uri);
        };
        core.NavigationStarting += (_, a) =>
        {
            if (!a.Uri.StartsWith(Origin, StringComparison.OrdinalIgnoreCase))
            {
                a.Cancel = true;
                OpenExternal(a.Uri);
            }
        };
    }

    static void OpenExternal(string uri)
    {
        if (uri.StartsWith("http://") || uri.StartsWith("https://"))
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(uri) { UseShellExecute = true });
    }
}
