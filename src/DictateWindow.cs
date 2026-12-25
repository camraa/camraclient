using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace CamraClient;

/// <summary>
/// Dictation into any application (wwwroot/dictate.html): a strip at the bottom of the screen, opened by the global shortcut
/// without taking the keyboard from the application in front. The page records and transcribes; the text is typed here (Typing).
/// The strip is on screen as long as the microphone is open.
/// </summary>
public sealed class DictateWindow : Form
{
    const int W = 560, H = 96, EscapeId = 1;
    static readonly TimeSpan Hold = TimeSpan.FromMilliseconds(600); // longer = the shortcut is held while speaking

    readonly WebView2 _web = new() { Dock = DockStyle.Fill, DefaultBackgroundColor = Welcome.ColorOf(Store.Instance.Settings.WindowColor) };
    readonly Func<Action<string>, Action<string>> _attach;
    readonly Action<string, JsonNode?> _emit;
    readonly TaskCompletionSource _ready = new();
    readonly System.Windows.Forms.Timer _held = new() { Interval = 40 };
    Task? _page;     // set once: the shortcut can be pressed again while it loads
    bool _started;   // the page has been told to listen
    DateTime _pressed;
    IntPtr _target;

    /// <summary>From the shortcut until the text is typed or the dictation cancelled.</summary>
    public bool Busy { get; private set; }

    /// <summary>The page has crashed: another window is needed.</summary>
    public bool Failed { get; private set; }

    /// <param name="attach">Connects the page to the app: see Bridge.Attach.</param>
    /// <param name="emit">Sends an event to the pages: see Bridge.Emit.</param>
    public DictateWindow(Func<Action<string>, Action<string>> attach, Action<string, JsonNode?> emit)
    {
        (_attach, _emit) = (attach, emit);
        Text = "CAMRA";
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        BackColor = _web.DefaultBackgroundColor;
        Controls.Add(_web);
        FormClosing += (_, e) => { if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Tell("dictate.cancel"); } }; // Alt+F4
        _held.Tick += (_, _) =>
        {
            if (Typing.IsDown(MainForm.ParseHotkey(Store.Instance.Settings.DictateHotkey).Key)) return;
            _held.Stop();
            if (Busy && DateTime.UtcNow - _pressed > Hold) Tell("dictate.finish");
        };
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        // TOPMOST here: the TopMost property would activate the window. NOACTIVATE: a click does not either. TOOLWINDOW: not in Alt+Tab.
        get { var p = base.CreateParams; p.ExStyle |= 0x8 | 0x08000000 | 0x80; return p; }
    }

    public void SetColor(Color color) => BackColor = _web.DefaultBackgroundColor = color; // theme changed

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        int round = 2; // rounded corners (Windows 11, ignored before)
        DwmSetWindowAttribute(Handle, 33, ref round, sizeof(int));
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x0312 && m.WParam.ToInt32() == EscapeId) { Tell("dictate.cancel"); return; }
        base.WndProc(ref m);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { if (IsHandleCreated) MainForm.UnregisterHotKey(Handle, EscapeId); _held.Dispose(); }
        base.Dispose(disposing);
    }

    /// <summary>The shortcut: starts a dictation, or ends the one in progress.</summary>
    public async Task Toggle(CoreWebView2Environment env)
    {
        if (Busy) { Tell("dictate.finish"); return; }
        // a full-screen game would hide the strip: the microphone never opens without a visible sign
        if (SHQueryUserNotificationState(out var state) == 0 && state == 3) { System.Media.SystemSounds.Beep.Play(); return; }
        Busy = true;
        _started = false;
        _target = GetForegroundWindow();
        var mine = _pressed = DateTime.UtcNow;
        _held.Start();
        Place();
        Show();
        Place(); // the size depends on the scale of the screen it is now on
        MainForm.RegisterHotKey(Handle, EscapeId, 0x4000, (uint)Keys.Escape); // only while dictating: the keyboard is in the other application
        await (_page ??= LoadPage(env));
        if (!Busy || _pressed != mine) return; // cancelled while the page was loading
        _started = true;
        _emit("dictate.start", new JsonObject { ["blocked"] = !Typing.CanReach(_target), ["shortcut"] = Store.Instance.Settings.DictateHotkey });
    }

    /// <summary>Ends or cancels. Before the page listens, both only close the strip.</summary>
    void Tell(string ev)
    {
        if (_started || !Busy) _emit(ev, null);
        else Idle(true);
    }

    void Idle(bool hide)
    {
        Busy = false;
        _held.Stop();
        MainForm.UnregisterHotKey(Handle, EscapeId);
        if (hide) Hide();
    }

    void Place()
    {
        var area = (_target != IntPtr.Zero ? Screen.FromHandle(_target) : Screen.PrimaryScreen!).WorkingArea;
        int w = Math.Min(Px(W), area.Width), h = Px(H);
        // HWND_TOPMOST, SWP_NOACTIVATE: above the other windows that are always on top too
        SetWindowPos(Handle, -1, area.X + (area.Width - w) / 2, area.Bottom - h - Px(24), w, h, 0x10);
    }
    int Px(int css) => (int)Math.Round(css * DeviceDpi / 96.0);

    async Task LoadPage(CoreWebView2Environment env)
    {
        await _web.EnsureCoreWebView2Async(env);
        var core = _web.CoreWebView2;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.IsZoomControlEnabled = false;
        core.Settings.AreDefaultContextMenusEnabled = false;
        MainForm.Serve(core);
        MainForm.AllowMicrophone(core);
        var receive = _attach(json =>
        {
            if (IsDisposed) return;
            try { BeginInvoke(() => { try { core.PostWebMessageAsJson(json); } catch { } }); } catch { }
        });
        core.WebMessageReceived += (_, e) => receive(e.WebMessageAsJson);
        core.ProcessFailed += (_, _) => { Failed = true; Idle(true); };
        core.Navigate(MainForm.Origin + "dictate.html");
        await _ready.Task.WaitAsync(TimeSpan.FromSeconds(20));
        // a page nobody has clicked in may not process sound: the shortcut counts as that click
        await core.CallDevToolsProtocolMethodAsync("Runtime.evaluate", "{\"expression\":\"0\",\"userGesture\":true}");
    }

    /// <summary>Calls of the page, on the interface thread.</summary>
    public async Task<JsonNode?> Call(string method, string text)
    {
        switch (method)
        {
            case "dictate.ready": _ready.TrySetResult(); break;
            case "dictate.mark": // end of the speech: the text goes to the application in front now
                if (GetForegroundWindow() is var now && now != Handle && now != IntPtr.Zero) _target = now;
                break;
            case "dictate.write":
                Idle(false);
                if (GetForegroundWindow() == Handle) { SetForegroundWindow(_target); await Task.Delay(120); } // a button of the strip was clicked
                return !Typing.CanReach(_target) ? "blocked" : await Typing.Write(text, () => GetForegroundWindow() == _target);
            case "dictate.idle": Idle(false); break;
            case "dictate.hide": Idle(true); break;
        }
        return null;
    }

    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
    [DllImport("shell32.dll")] static extern int SHQueryUserNotificationState(out int state);
    [DllImport("user32.dll")] internal static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] internal static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int w, int h, uint flags);
}

/// <summary>Types a text into the application that has the keyboard, as key presses: the clipboard is never used.</summary>
static class Typing
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct Input { public uint Type; public KeyData Key; }
    // the union of INPUT is as large as its mouse member: 32 bytes on 64-bit Windows
    [StructLayout(LayoutKind.Explicit, Size = 32)]
    internal struct KeyData
    {
        [FieldOffset(0)] public ushort Vk;
        [FieldOffset(2)] public ushort Scan;
        [FieldOffset(4)] public uint Flags;
        [FieldOffset(16)] public IntPtr Extra; // never set, but it aligns the union on 8 bytes: INPUT is 40 bytes, or SendInput refuses it
    }

    const uint KeyUp = 2, Unicode = 4;
    const int Batch = 32; // characters sent at once: slow applications lose none, and changing window stops the rest
    static readonly Keys[] Modifiers = [Keys.LControlKey, Keys.RControlKey, Keys.LMenu, Keys.RMenu, Keys.LShiftKey, Keys.RShiftKey, Keys.LWin, Keys.RWin];

    public static bool IsDown(Keys k) => (GetAsyncKeyState((int)k) & 0x8000) != 0;

    /// <summary>One press and one release per UTF-16 unit. Line breaks and tabs become spaces: a dictation never presses Enter.</summary>
    internal static Input[] Build(string text) => text.SelectMany(c =>
    {
        ushort u = char.IsControl(c) ? ' ' : c;
        return new[] { new Input { Type = 1, Key = new() { Scan = u, Flags = Unicode } }, new Input { Type = 1, Key = new() { Scan = u, Flags = Unicode | KeyUp } } };
    }).ToArray();

    /// <returns>ok, moved (another window came in front: the rest is not typed) or blocked (refused by Windows).</returns>
    public static async Task<string> Write(string text, Func<bool> stillThere)
    {
        // with Ctrl or Alt still held from the shortcut, the letters would be commands
        for (var i = 0; i < 30 && Modifiers.Any(IsDown); i++) await Task.Delay(50);
        var held = Modifiers.Where(IsDown).Select(k => new Input { Type = 1, Key = new() { Vk = (ushort)k, Flags = KeyUp } }).ToArray();
        if (!stillThere()) return "moved";
        if (held.Length > 0) Send(held);
        foreach (var part in Build(text).Chunk(Batch * 2))
        {
            if (!stillThere()) return "moved";
            if (!Send(part)) return "blocked";
            await Task.Delay(10);
        }
        return "ok";
    }

    static bool Send(Input[] keys) => SendInput((uint)keys.Length, keys, Marshal.SizeOf<Input>()) == keys.Length;

    /// <summary>Windows silently drops the keys sent to a program with more rights (run as administrator).</summary>
    public static bool CanReach(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return true;
        GetWindowThreadProcessId(hwnd, out var pid);
        return Integrity(pid) is { } level && level <= (Integrity((uint)Environment.ProcessId) ?? 0);
    }

    /// <summary>null = its rights cannot even be read, which only happens with more rights than ours.</summary>
    static uint? Integrity(uint pid)
    {
        IntPtr process = OpenProcess(0x1000, false, pid), token = IntPtr.Zero, label = IntPtr.Zero; // QUERY_LIMITED_INFORMATION
        try
        {
            if (process == IntPtr.Zero || !OpenProcessToken(process, 8, out token)) return null; // TOKEN_QUERY
            GetTokenInformation(token, 25, IntPtr.Zero, 0, out var size); // TokenIntegrityLevel
            if (size == 0) return null;
            label = Marshal.AllocHGlobal(size);
            if (!GetTokenInformation(token, 25, label, size, out _)) return null;
            var sid = Marshal.ReadIntPtr(label);
            return (uint)Marshal.ReadInt32(GetSidSubAuthority(sid, Marshal.ReadByte(GetSidSubAuthorityCount(sid)) - 1u));
        }
        finally
        {
            if (label != IntPtr.Zero) Marshal.FreeHGlobal(label);
            if (token != IntPtr.Zero) CloseHandle(token);
            if (process != IntPtr.Zero) CloseHandle(process);
        }
    }

    [DllImport("user32.dll", SetLastError = true)] static extern uint SendInput(uint count, Input[] inputs, int size);
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vk);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
    [DllImport("advapi32.dll")] static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
    [DllImport("advapi32.dll")] static extern bool GetTokenInformation(IntPtr token, int kind, IntPtr info, int length, out int needed);
    [DllImport("advapi32.dll")] static extern IntPtr GetSidSubAuthority(IntPtr sid, uint index);
    [DllImport("advapi32.dll")] static extern IntPtr GetSidSubAuthorityCount(IntPtr sid);
}
