using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;
using System.Windows.Automation.Text;

namespace CamraClient;

/// <summary>
/// The windows of the other programs (rules: Pc.cs), read and used through UI Automation. A button is pressed and a field is filled by asking the
/// program itself whenever it allows it: the mouse and the keyboard of the user are left alone. Otherwise a real click or real keys are sent,
/// only while the window of that very program is the one in front. While the agent works, a small bar says so on top of everything.
/// </summary>
public sealed class PcWindows : Form, IPcScreen
{
    const int MaxItems = 1200, MaxDepth = 40, MaxText = 40000;
    readonly Action<string> _stopAgent;
    readonly Label _what = new() { AutoSize = true, ForeColor = Color.FromArgb(232, 230, 240), Anchor = AnchorStyles.Left, Margin = new(10, 0, 6, 0) };
    readonly Dictionary<int, (AutomationElement El, IntPtr Window, string Exe)> _elements = new(); // of the last reading
    readonly Dictionary<string, string> _found = new(StringComparer.CurrentCultureIgnoreCase);     // Start menu name → what starts it
    string _session = "";

    /// <summary>Created on the interface thread.</summary>
    public PcWindows(Action<string> stopAgent)
    {
        _stopAgent = stopAgent;
        Text = "CAMRA";
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        BackColor = Color.FromArgb(28, 26, 38);
        var stop = new Button
        {
            Text = L.T("Arrêter") + "  (Ctrl+Alt+" + L.T("Échap") + ")", AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, FlatStyle = FlatStyle.Flat,
            ForeColor = Color.White, BackColor = Color.FromArgb(150, 40, 60), Margin = new(4),
        };
        stop.FlatAppearance.BorderSize = 0;
        stop.Click += (_, _) => _stopAgent(_session);
        var row = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false, Padding = new(4) };
        row.Controls.Add(_what);
        row.Controls.Add(stop);
        Controls.Add(row);
        _ = Handle; // so that BeginInvoke works before the first time it is shown
    }

    // ------------------------------------------------------------------ the bar

    protected override bool ShowWithoutActivation => true;
    protected override CreateParams CreateParams
    {
        get { var p = base.CreateParams; p.ExStyle |= 0x08000000 | 0x80; return p; } // never takes the focus, not in Alt+Tab
    }

    const int StopKey = 0xCA3B;

    public Task Begin(string sessionId, string app) => Ui(() =>
    {
        _session = sessionId;
        _what.Text = "● " + L.T("CAMRA utilise") + " " + (app.Length > 60 ? app[..60] + "…" : app);
        if (Visible) return;
        var area = Screen.PrimaryScreen!.WorkingArea;
        Show();
        Location = new Point(area.Left + (area.Width - Width) / 2, area.Top + 8);
        RegisterHotKey(Handle, StopKey, 0x4000 | 0x1 | 0x2, (uint)Keys.Escape);
    });

    /// <summary>The turn is over.</summary>
    public void Release(string sessionId) => _ = Ui(() =>
    {
        if (_session != sessionId || !Visible) return;
        UnregisterHotKey(Handle, StopKey);
        Hide();
    });

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x0312 && m.WParam.ToInt32() == StopKey) _stopAgent(_session);
        base.WndProc(ref m);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (e.CloseReason == CloseReason.UserClosing) e.Cancel = true;
        base.OnFormClosing(e);
    }

    Task Ui(Action a)
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        BeginInvoke(() => { try { a(); tcs.SetResult(); } catch (Exception ex) { tcs.SetException(ex); } });
        return tcs.Task;
    }

    // ------------------------------------------------------------------ programs

    sealed record Win(IntPtr Handle, string Title, string Exe, string Path);

    static List<Win> Windows()
    {
        var list = new List<Win>();
        EnumWindows((h, _) =>
        {
            if (!IsWindowVisible(h) || DwmGetWindowAttribute(h, 14, out var cloaked, 4) == 0 && cloaked != 0) return true;
            var path = PathOf(ProgramOf(h));
            var exe = Path.GetFileNameWithoutExtension(path).ToLowerInvariant();
            var title = TitleOf(h);
            // a tooltip or a menu has no title: read with the window it belongs to, not a program by itself
            if (exe != "" && GetWindowRect(h, out var r) && r.Right > r.Left && r.Bottom > r.Top) list.Add(new(h, title, exe, path));
            return true;
        }, IntPtr.Zero);
        return list;
    }

    static string TitleOf(IntPtr h) { var sb = new StringBuilder(512); GetWindowText(h, sb, sb.Capacity); return sb.ToString().Trim(); }

    /// <summary>A Store app is shown by a window of ApplicationFrameHost: the program is the one inside.</summary>
    static uint ProgramOf(IntPtr h)
    {
        GetWindowThreadProcessId(h, out var pid);
        if (!Path.GetFileName(PathOf(pid)).Equals("ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase)) return pid;
        uint inner = 0;
        EnumChildWindows(h, (c, _) => { GetWindowThreadProcessId(c, out var p); if (p != pid) inner = p; return inner == 0; }, IntPtr.Zero);
        return inner; // 0 = an empty frame (closed or suspended app)
    }

    static string PathOf(uint pid)
    {
        if (pid == 0 || OpenProcess(0x1000, false, pid) is var p && p == IntPtr.Zero) return "";
        try
        {
            var sb = new StringBuilder(1024);
            var n = sb.Capacity;
            return QueryFullProcessImageName(p, 0, sb, ref n) ? sb.ToString() : "";
        }
        finally { CloseHandle(p); }
    }

    public List<PcApp> Apps() => Windows().Where(w => w.Title != "").GroupBy(w => w.Exe).Select(g => new PcApp(g.Key, NameOf(g.First()), g.Select(w => w.Title).Distinct().ToArray())).ToList();

    static string NameOf(Win w)
    {
        // the description of a Store app is often its technical name; its title is its name
        if (w.Path.Contains(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase) || w.Path.Contains(@"\SystemApps\", StringComparison.OrdinalIgnoreCase) || w.Exe == "systemsettings")
            return w.Title.Split(" - ")[^1];
        try { if (FileVersionInfo.GetVersionInfo(w.Path).FileDescription?.Trim() is { Length: > 0 } d) return d; } catch { }
        return w.Exe;
    }

    static readonly string[] NotPrograms = ["uninstall", "désinstall", "desinstall", "deinstall", "удал", "卸载", "readme", "website", "site web"];

    public string? Find(string name)
    {
        name = name.Trim();
        if (name == "") return null;
        var all = new Dictionary<string, string>(StringComparer.CurrentCultureIgnoreCase);
        // the folder of all the programs, Store ones included, as in the Start menu
        dynamic shell = Activator.CreateInstance(System.Type.GetTypeFromProgID("Shell.Application")!)!;
        foreach (var item in shell.NameSpace("shell:AppsFolder").Items()) all[(string)item.Name] = (string)item.Path;
        foreach (var n in all.Keys.Where(n => NotPrograms.Any(x => n.Contains(x, StringComparison.CurrentCultureIgnoreCase)) || all[n].StartsWith("http", StringComparison.OrdinalIgnoreCase)).ToList()) all.Remove(n);
        var hit = all.Keys.FirstOrDefault(n => n.Equals(name, StringComparison.CurrentCultureIgnoreCase));
        if (hit == null && name.Length >= 3 && all.Keys.Where(n => n.Contains(name, StringComparison.CurrentCultureIgnoreCase)).ToList() is { Count: 1 } one) hit = one[0];
        if (hit != null) _found[hit] = all[hit];
        return hit;
    }

    public async Task<PcApp?> Launch(string found, CancellationToken ct)
    {
        if (!_found.TryGetValue(found, out var id)) return null;
        var before = Windows().Select(w => w.Handle).ToHashSet();
        Process.Start(new ProcessStartInfo("explorer.exe", "\"shell:AppsFolder\\" + id + "\"") { UseShellExecute = false })?.Dispose();
        for (var i = 0; i < 60; i++)
        {
            await Task.Delay(250, ct);
            if (Windows().Find(w => !before.Contains(w.Handle) && w.Title != "" && w.Exe != "explorer" && !w.Exe.StartsWith("camra")) is not { } w) continue;
            await Task.Delay(700, ct); // its content comes after its frame
            return Apps().Find(a => a.Exe == w.Exe);
        }
        return null;
    }

    // ------------------------------------------------------------------ reading

    static CacheRequest Request()
    {
        var r = new CacheRequest { TreeScope = TreeScope.Element | TreeScope.Children, TreeFilter = Automation.ControlViewCondition, AutomationElementMode = AutomationElementMode.Full };
        foreach (var p in new[] { AutomationElement.NameProperty, AutomationElement.ControlTypeProperty, AutomationElement.AutomationIdProperty, AutomationElement.HelpTextProperty, AutomationElement.IsEnabledProperty,
            AutomationElement.IsPasswordProperty, AutomationElement.IsOffscreenProperty, AutomationElement.IsKeyboardFocusableProperty, AutomationElement.IsInvokePatternAvailableProperty,
            AutomationElement.IsTogglePatternAvailableProperty, AutomationElement.IsSelectionItemPatternAvailableProperty, AutomationElement.IsExpandCollapsePatternAvailableProperty, AutomationElement.IsValuePatternAvailableProperty }) r.Add(p);
        r.Add(ValuePattern.Pattern); r.Add(ValuePattern.ValueProperty); r.Add(ValuePattern.IsReadOnlyProperty);
        r.Add(TogglePattern.Pattern); r.Add(TogglePattern.ToggleStateProperty);
        r.Add(SelectionItemPattern.Pattern); r.Add(SelectionItemPattern.IsSelectedProperty);
        return r;
    }

    static readonly Dictionary<ControlType, string> Kinds = new()
    {
        [ControlType.Button] = "bouton", [ControlType.SplitButton] = "bouton", [ControlType.CheckBox] = "case", [ControlType.RadioButton] = "choix", [ControlType.ComboBox] = "liste", [ControlType.Edit] = "champ",
        [ControlType.Document] = "document", [ControlType.Hyperlink] = "lien", [ControlType.MenuItem] = "menu", [ControlType.TabItem] = "onglet", [ControlType.ListItem] = "élément", [ControlType.TreeItem] = "élément",
        [ControlType.DataItem] = "ligne", [ControlType.Slider] = "curseur", [ControlType.Spinner] = "champ", [ControlType.Window] = "fenêtre", [ControlType.Group] = "groupe", [ControlType.Header] = "en-tête",
        [ControlType.HeaderItem] = "colonne", [ControlType.Image] = "image", [ControlType.ProgressBar] = "progression",
    };

    static PcItem? Item(AutomationElement e, int id, int depth)
    {
        T Get<T>(AutomationProperty p, T none) => e.GetCachedPropertyValue(p, true) is T v ? v : none;
        var type = Get(AutomationElement.ControlTypeProperty, ControlType.Custom);
        var secret = Get(AutomationElement.IsPasswordProperty, false);
        var hasValue = Get(AutomationElement.IsValuePatternAvailableProperty, false);
        var readOnly = hasValue && Get(ValuePattern.IsReadOnlyProperty, false);
        var types = secret || (type == ControlType.Edit || type == ControlType.Document || type == ControlType.ComboBox && hasValue || type == ControlType.Spinner) && !readOnly;
        var toggle = Get(AutomationElement.IsTogglePatternAvailableProperty, false);
        var selects = Get(AutomationElement.IsSelectionItemPatternAvailableProperty, false);
        var acts = toggle || selects || Get(AutomationElement.IsInvokePatternAvailableProperty, false) || type != ControlType.Window && Get(AutomationElement.IsExpandCollapsePatternAvailableProperty, false)
            || type == ControlType.Button || type == ControlType.Hyperlink || type == ControlType.MenuItem;
        var value = secret ? "" : hasValue ? Get(ValuePattern.ValueProperty, "") : "";
        if (toggle) value = Get(TogglePattern.ToggleStateProperty, ToggleState.Off) == ToggleState.On ? "coché" : "non coché";
        else if (selects && Get(SelectionItemPattern.IsSelectedProperty, false)) value = value == "" ? "sélectionné" : value + " (sélectionné)";
        if (type == ControlType.Document && value == "" && !secret) value = DocumentText(e);
        var name = Get(AutomationElement.NameProperty, "");
        if (!acts && !types && name.Trim() == "" && value.Trim() == "") return null;
        if (type == ControlType.Group && name.Trim() == "") return null;
        return new(id, depth, Kinds.GetValueOrDefault(type, "texte"), Cut(name, 2000), Cut(value, 20000), Get(AutomationElement.IsEnabledProperty, true), secret, acts, types,
            Cut(string.Join(" ", new[] { Get(AutomationElement.HelpTextProperty, ""), Get(AutomationElement.AutomationIdProperty, "") }.Where(x => x != "" && !x.All(char.IsDigit))), 200));
    }

    static string Cut(string s, int max) => s.Length <= max ? s : s[..max] + "…";

    static string DocumentText(AutomationElement e)
    {
        try { return e.TryGetCurrentPattern(TextPattern.Pattern, out var p) ? ((TextPattern)p).DocumentRange.GetText(20000) : ""; }
        catch { return ""; }
    }

    // UI Automation talks to another program, which may be stuck: never wait for it on the interface thread, nor for ever
    static async Task<T> Off<T>(Func<T> f, int seconds, CancellationToken ct)
    {
        try { return await Task.Run(f, ct).WaitAsync(TimeSpan.FromSeconds(seconds), ct); }
        catch (TimeoutException) { throw new Exception("ce logiciel ne répond pas."); }
        catch (ElementNotAvailableException) { throw new Exception("la fenêtre a changé ou s'est fermée. Relis-la avec pc_read."); }
    }

    public async Task<List<PcItem>> Read(string exe, CancellationToken ct)
    {
        await Task.Delay(350, ct); // what an action changed has the time to show
        var (items, elements) = await Off(() =>
        {
            var items = new List<PcItem>();
            var elements = new Dictionary<int, (AutomationElement, IntPtr, string)>();
            var request = Request();
            var watch = Stopwatch.StartNew();
            var size = 0;
            void Walk(AutomationElement e, IntPtr window, int depth)
            {
                if (items.Count >= MaxItems || depth > MaxDepth || size > MaxText || watch.ElapsedMilliseconds > 12000 || ct.IsCancellationRequested) return;
                if (e.GetCachedPropertyValue(AutomationElement.IsOffscreenProperty, true) is true) return;
                var type = e.GetCachedPropertyValue(AutomationElement.ControlTypeProperty, true) as ControlType;
                if (type == ControlType.ScrollBar || type == ControlType.TitleBar || type == ControlType.Thumb) return;
                var item = Item(e, items.Count + 1, depth);
                if (item != null)
                {
                    items.Add(item);
                    size += item.Name.Length + item.Value.Length + 12;
                    elements[item.Id] = (e, window, exe);
                    // the text of a document or of a button is already in the line
                    if (type == ControlType.Document && item.Value != "" || type == ControlType.Button && item.Name != "") return;
                }
                AutomationElementCollection children;
                try { children = e.GetUpdatedCache(request).CachedChildren; }
                catch (Exception ex) when (ex is ElementNotAvailableException or COMException or InvalidOperationException) { return; }
                foreach (AutomationElement c in children) Walk(c, window, depth + (item == null ? 0 : 1));
            }
            foreach (var w in Windows().Where(w => w.Exe == exe))
            {
                if (IsIconic(w.Handle)) ShowWindow(w.Handle, 4); // shown again without taking the focus: a minimized window has no content
                try { Walk(AutomationElement.FromHandle(w.Handle).GetUpdatedCache(request), w.Handle, 0); }
                catch (Exception ex) when (ex is ElementNotAvailableException or COMException) { }
            }
            return (items, elements);
        }, 20, ct);
        _elements.Clear();
        foreach (var kv in elements) _elements[kv.Key] = kv.Value;
        return items;
    }

    public PcItem? Now(int id)
    {
        if (!_elements.TryGetValue(id, out var x)) return null;
        try
        {
            // the handle of a closed window can be given to another program
            return IsWindow(x.Window) && ExeOf(x.Window) == x.Exe ? Item(x.El.GetUpdatedCache(Request()), id, 0) : null;
        }
        catch (Exception ex) when (ex is ElementNotAvailableException or COMException or InvalidOperationException) { return null; }
    }

    static string ExeOf(IntPtr h) => Path.GetFileNameWithoutExtension(PathOf(ProgramOf(h))).ToLowerInvariant();

    // ------------------------------------------------------------------ acting

    const string Behind = "Rien n'a été fait : la fenêtre n'a pas pu passer devant. Demande à l'utilisateur de cliquer dessus, puis réessaie.";

    /// <summary>What the program does when it is asked can last (a dialog box opened by a button): not waited for longer than that.</summary>
    static async Task<bool> Ask(Action a, CancellationToken ct)
    {
        var t = Task.Run(a, ct);
        if (await Task.WhenAny(t, Task.Delay(2500, ct)) != t) { ct.ThrowIfCancellationRequested(); _ = t.ContinueWith(x => x.Exception, TaskScheduler.Default); return true; }
        try { await t; return true; }
        catch (Exception ex) when (ex is InvalidOperationException or ElementNotAvailableException or COMException or ArgumentException or NotSupportedException) { return false; }
    }

    public new async Task<string?> Click(int id, bool twice, CancellationToken ct)
    {
        var (e, window, exe) = _elements[id];
        ct.ThrowIfCancellationRequested();
        if (!twice)
        {
            object p;
            // a control drawn by a Windows Forms program says it can be invoked, accepts, and often does nothing: only the mouse is sure
            var drawn = false;
            try { drawn = e.Current.ClassName?.StartsWith("WindowsForms10.Window.", StringComparison.OrdinalIgnoreCase) == true; } catch (ElementNotAvailableException) { }
            if (!drawn && e.TryGetCurrentPattern(InvokePattern.Pattern, out p) && await Ask(((InvokePattern)p).Invoke, ct)) return null;
            if (e.TryGetCurrentPattern(TogglePattern.Pattern, out p) && await Ask(((TogglePattern)p).Toggle, ct)) return null;
            if (e.TryGetCurrentPattern(SelectionItemPattern.Pattern, out p) && await Ask(((SelectionItemPattern)p).Select, ct)) return null;
            if (e.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out p) && p is ExpandCollapsePattern x
                && await Ask(x.Current.ExpandCollapseState == ExpandCollapseState.Collapsed ? x.Expand : x.Collapse, ct)) return null;
        }
        return await Off(() =>
        {
            try { if (e.TryGetCurrentPattern(ScrollItemPattern.Pattern, out var s)) ((ScrollItemPattern)s).ScrollIntoView(); } catch (InvalidOperationException) { }
            if (!Front(window, exe)) return Behind;
            var r = e.Current.BoundingRectangle;
            if (r.IsEmpty || r.Width < 1 || r.Height < 1) return "Rien n'a été fait : cet élément n'est pas visible.";
            var at = new Point((int)(r.X + r.Width / 2), (int)(r.Y + r.Height / 2));
            // what is really there: another window can be on top
            if (ExeOf(GetAncestor(WindowFromPoint(at), 2)) != exe) return "Rien n'a été fait : une autre fenêtre recouvre cet élément.";
            ct.ThrowIfCancellationRequested();
            var back = Cursor.Position;
            Cursor.Position = at;
            for (var i = 0; i < (twice ? 2 : 1); i++) Send(Mouse(0x2), Mouse(0x4));
            Thread.Sleep(60);
            Cursor.Position = back;
            return null;
        }, 10, ct);
    }

    public async Task<string?> Type(int id, string text, bool enter, CancellationToken ct)
    {
        var (e, window, exe) = _elements[id];
        ct.ThrowIfCancellationRequested();
        var document = e.Current.ControlType == ControlType.Document;
        var done = !document && e.TryGetCurrentPattern(ValuePattern.Pattern, out var p) && !((ValuePattern)p).Current.IsReadOnly && await Ask(() => ((ValuePattern)p).SetValue(text), ct);
        if (done && !enter) return null;
        // Enter in the middle of a text would send it, in a chat program
        if (!done && !document && text.Contains('\n')) return "Rien n'a été écrit : ce champ n'accepte qu'une ligne à la fois.";
        return await Off(() =>
        {
            if (!Front(window, exe)) return done ? "Le texte est écrit, mais Entrée n'a pas été pressée : la fenêtre n'a pas pu passer devant." : Behind;
            try { e.SetFocus(); } catch (InvalidOperationException) { return done ? "Le texte est écrit, mais Entrée n'a pas été pressée." : "Rien n'a été écrit : ce champ ne prend pas le clavier."; }
            Thread.Sleep(80);
            if (AutomationElement.FocusedElement is { } f && f.Current.IsPassword) return "Refusé : le clavier est dans un champ de mot de passe.";
            if (!done)
            {
                if (!document) Chord(0x11, 0x41); // Ctrl+A: replaces what is there
                if (text == "" && !document) Chord(0, 0x2E);
                foreach (var ch in text)
                {
                    ct.ThrowIfCancellationRequested();
                    if (ExeOf(GetForegroundWindow()) != exe) return "Arrêté en cours de route : une autre fenêtre est passée devant. Relis la fenêtre pour voir ce qui a été écrit.";
                    if (ch == '\n') Chord(0, 0x0D);
                    else if (!char.IsControl(ch) || ch == '\t') Send(Letter(ch, 0x4), Letter(ch, 0x4 | 0x2));
                    Thread.Sleep(4);
                }
            }
            if (enter)
            {
                ct.ThrowIfCancellationRequested();
                if (ExeOf(GetForegroundWindow()) != exe) return "Le texte est écrit, mais Entrée n'a pas été pressée : une autre fenêtre est passée devant.";
                Chord(0, 0x0D);
            }
            return null;
        }, 180, ct);
    }

    static readonly Dictionary<string, ushort> Codes = new()
    {
        ["Tab"] = 0x09, ["Escape"] = 0x1B, ["Up"] = 0x26, ["Down"] = 0x28, ["Left"] = 0x25, ["Right"] = 0x27, ["PageUp"] = 0x21, ["PageDown"] = 0x22, ["Home"] = 0x24, ["End"] = 0x23,
        ["Space"] = 0x20, ["Enter"] = 0x0D, ["Delete"] = 0x2E, ["Backspace"] = 0x08, ["F2"] = 0x71, ["F5"] = 0x74,
    };

    public Task<string?> Press(string exe, string keys, CancellationToken ct) => Off(() =>
    {
        if (ExeOf(GetForegroundWindow()) != exe && (Windows().Find(w => w.Exe == exe && w.Title != "") is not { } win || !Front(win.Handle, exe))) return Behind;
        var parts = keys.Split('+');
        ct.ThrowIfCancellationRequested();
        Chord(parts.Length == 1 ? (ushort)0 : parts[0] == "Ctrl" ? (ushort)0x11 : (ushort)0x10, Codes.TryGetValue(parts[^1], out var c) ? c : parts[^1][0]);
        return null;
    }, 10, ct);

    /// <summary>Brings the window in front, and checks it: Windows can refuse. A dialog box of the same program may come instead.</summary>
    static bool Front(IntPtr window, string exe)
    {
        if (GetForegroundWindow() == window) return true;
        if (IsIconic(window)) ShowWindow(window, 9);
        SetForegroundWindow(window);
        for (var i = 0; i < 20; i++)
        {
            if (ExeOf(GetForegroundWindow()) == exe) return true;
            Thread.Sleep(25);
        }
        return false;
    }

    static void Chord(ushort modifier, ushort key)
    {
        if (modifier == 0) Send(Vk(key, 0), Vk(key, 2));
        else Send(Vk(modifier, 0), Vk(key, 0), Vk(key, 2), Vk(modifier, 2));
    }

    static void Send(params INPUT[] inputs) => SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
    static INPUT Mouse(uint flags) => new() { type = 0, u = new() { mi = new() { dwFlags = flags } } };
    static INPUT Letter(char c, uint flags) => new() { type = 1, u = new() { ki = new() { wScan = c, dwFlags = flags } } };
    static INPUT Vk(ushort vk, uint flags) => new() { type = 1, u = new() { ki = new() { wVk = vk, dwFlags = flags | (vk is >= 0x21 and <= 0x28 or 0x2E ? 1u : 0) } } }; // arrows and the like are "extended" keys

    // ------------------------------------------------------------------ Windows

    [StructLayout(LayoutKind.Sequential)] struct INPUT { public uint type; public UNION u; }
    [StructLayout(LayoutKind.Explicit)] struct UNION { [FieldOffset(0)] public MOUSEINPUT mi; [FieldOffset(0)] public KEYBDINPUT ki; }
    [StructLayout(LayoutKind.Sequential)] struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr dwExtraInfo; }
    [StructLayout(LayoutKind.Sequential)] struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public IntPtr dwExtraInfo; }
    [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }
    delegate bool EnumProc(IntPtr h, IntPtr p);

    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc f, IntPtr p);
    [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr h, EnumProc f, IntPtr p);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern bool IsWindow(IntPtr h);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder s, int max);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(Point p);
    [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr h, uint flags);
    [DllImport("user32.dll", SetLastError = true)] static extern uint SendInput(uint n, INPUT[] inputs, int size);
    [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr h, int id, uint mods, uint vk);
    [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr h, int id);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int attr, out int value, int size);
    [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool QueryFullProcessImageName(IntPtr p, int flags, StringBuilder s, ref int size);
}
