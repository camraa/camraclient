using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;

namespace CamraClient;

/// <summary>
/// The floating bubble: a small round button above the other applications, off until the user turns it on (Settings.Bubble).
/// A click opens the quick question next to it (QuickWindow.cs), a right click also captures the screen (CaptureWindow).
/// It never takes the keyboard, and leaves the screen while an application is in full screen: a game must not have anything drawn over it.
/// </summary>
public sealed class BubbleWindow : Form
{
    const int Css = 60, Disc = 46, Margin_ = 6; // the window, the disc inside (the rest is its shadow), the space left at the edge of the screen
    readonly MainForm _app;
    readonly Image? _icon;
    readonly ContextMenuStrip _menu = new();
    readonly System.Windows.Forms.Timer _watch = new() { Interval = 700 };
    Point _down;         // where the button was pressed, on the screen
    Point _from;         // where the bubble was then
    bool _pressed, _dragged, _hover, _away;
    IntPtr _before;      // the window that had the keyboard before the menu

    /// <summary>Off the screen while it is being captured.</summary>
    public void StepAside(bool away) { _away = away; Look(); }

    public BubbleWindow(MainForm app)
    {
        _app = app;
        Text = AccessibleName = "CAMRA";
        AccessibleRole = AccessibleRole.PushButton;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        Cursor = Cursors.Hand;
        SetStyle(ControlStyles.Selectable, false); // or a press would give it the keyboard, NOACTIVATE or not
        using (var s = Resources.Open("icon.png")) if (s != null) { using var i = Image.FromStream(s); _icon = new Bitmap(i); }
        _menu.Items.Add(L.T("Question rapide"), null, (_, _) => _ = _app.ShowQuick(Bounds));
        _menu.Items.Add(L.T("Capturer l'écran"), null, (_, _) => _ = _app.CaptureAndAsk(Bounds, _before));
        _menu.Items.Add(L.T("Ouvrir CAMRA"), null, (_, _) => _app.ShowFromTray());
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(L.T("Masquer la bulle"), null, (_, _) => { DictateWindow.SetForegroundWindow(_before); _app.HideBubble(); });
        _menu.Closed += (_, e) =>
        {
            // back to the application the user was in, unless an item opens something
            if (e.CloseReason != ToolStripDropDownCloseReason.ItemClicked && DictateWindow.GetForegroundWindow() == Handle) DictateWindow.SetForegroundWindow(_before);
        };
        FormClosing += (_, e) => { if (e.CloseReason == CloseReason.UserClosing) e.Cancel = true; };
        _watch.Tick += (_, _) => Look();
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        // LAYERED: smooth round edges. TOPMOST, NOACTIVATE, TOOLWINDOW: see DictateWindow.cs
        get { var p = base.CreateParams; p.ExStyle |= 0x80000 | 0x8 | 0x08000000 | 0x80; return p; }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _watch.Dispose(); _menu.Dispose(); _icon?.Dispose(); }
        base.Dispose(disposing);
    }

    int Px(int css) => (int)Math.Round(css * DeviceDpi / 96.0);

    // ------------------------------------------------------------------ place

    public void Start()
    {
        var st = Store.Instance.Settings;
        var main = Screen.PrimaryScreen!.WorkingArea;
        Location = st.BubbleX is { } x && st.BubbleY is { } y ? new Point(x, y) : new Point(main.Right - 1, main.Top + main.Height * 2 / 3);
        _ = Handle;
        Settle();
        Look();
        _watch.Start();
    }

    /// <summary>Against the nearest side of its screen, which may have changed or be gone.</summary>
    void Settle()
    {
        Size = new Size(Px(Css), Px(Css));
        Location = Snap(Bounds, Screen.FromRectangle(Bounds).WorkingArea, Px(Margin_));
        if (Size.Width != Px(Css)) Size = new Size(Px(Css), Px(Css)); // the other screen has another scale
        Paint_();
    }

    internal static Point Snap(Rectangle b, Rectangle area, int margin) => new(
        b.X + b.Width / 2 < area.X + area.Width / 2 ? area.Left + margin : area.Right - margin - b.Width,
        Math.Clamp(b.Y, area.Top + margin, Math.Max(area.Top + margin, area.Bottom - margin - b.Height)));

    /// <summary>Shown or not, and still on a screen.</summary>
    void Look()
    {
        if (IsDisposed) return;
        if (_pressed)
        {
            // the button was released without OnMouseUp: a prompt of Windows came in front
            if (Control.MouseButtons != MouseButtons.None) return;
            _pressed = false;
            if (_dragged) Drop();
        }
        var show = !_away && !FullScreen(Screen.FromRectangle(Bounds).Bounds);
        if (show && !Screen.AllScreens.Any(s => s.WorkingArea.Contains(Bounds))) Settle();
        if (show == Visible) return;
        if (show) { Show(); Paint_(); } else Hide();
    }

    /// <summary>The application in front covers the whole screen of the bubble: a game, a film, a presentation.</summary>
    static bool FullScreen(Rectangle screen)
    {
        var h = DictateWindow.GetForegroundWindow();
        if (h == IntPtr.Zero || h == GetShellWindow() || !GetWindowRect(h, out var r)) return false;
        var name = new System.Text.StringBuilder(64);
        GetClassName(h, name, name.Capacity);
        if (name.ToString() is "WorkerW" or "Progman") return false; // the desktop itself
        return Covers(Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom), screen, GetWindowLong(h, -16));
    }

    /// <summary>A maximized window can be as large when the taskbar hides itself: it still has its title bar (WS_CAPTION).</summary>
    internal static bool Covers(Rectangle window, Rectangle screen, int style) => (style & 0xC00000) != 0xC00000 && window.Contains(screen);

    // ------------------------------------------------------------------ look

    void Paint_()
    {
        if (!IsHandleCreated) return;
        int size = Px(Css), disc = Px(Disc), at = (size - disc) / 2;
        using var bmp = new Bitmap(size, size, PixelFormat.Format32bppPArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            for (var i = at; i > 0; i--) // shadow
            {
                using var b = new SolidBrush(Color.FromArgb(9, 0, 0, 0));
                g.FillEllipse(b, at - i, at - i + 1, disc + 2 * i, disc + 2 * i - 1);
            }
            using (var b = new SolidBrush(Color.FromArgb(11, 10, 16))) g.FillEllipse(b, at, at, disc, disc);
            if (_icon != null) { var k = Px(4); g.DrawImage(_icon, at + k, at + k, disc - 2 * k, disc - 2 * k); }
            var accent = Color.FromArgb(139, 92, 246);
            try { accent = ColorTranslator.FromHtml(Store.Instance.Settings.Accent); } catch { }
            using var pen = new Pen(Color.FromArgb(_hover ? 255 : 130, accent), Px(_hover ? 2 : 1));
            g.DrawEllipse(pen, at + pen.Width / 2, at + pen.Width / 2, disc - pen.Width, disc - pen.Width);
        }
        IntPtr screen = GetDC(IntPtr.Zero), dc = CreateCompatibleDC(screen), hbmp = bmp.GetHbitmap(Color.FromArgb(0)), old = SelectObject(dc, hbmp);
        try
        {
            Point to = Location, zero = default;
            var s = new Size(size, size);
            var blend = new Blend { Alpha = 255, Format = 1 }; // AC_SRC_ALPHA
            UpdateLayeredWindow(Handle, screen, ref to, ref s, dc, ref zero, 0, ref blend, 2);
        }
        finally { SelectObject(dc, old); DeleteObject(hbmp); DeleteDC(dc); ReleaseDC(IntPtr.Zero, screen); }
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x0021) { m.Result = 3; return; } // WM_MOUSEACTIVATE: MA_NOACTIVATE, the press still counts
        base.WndProc(ref m);
        if (m.Msg == 0x02E0) { if (_pressed) Paint_(); else Settle(); } // WM_DPICHANGED
    }

    // ------------------------------------------------------------------ mouse

    protected override void OnMouseEnter(EventArgs e) { _hover = true; Paint_(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hover = false; Paint_(); base.OnMouseLeave(e); }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left) (_pressed, _dragged, _down, _from) = (true, false, Cursor.Position, Location);
        base.OnMouseDown(e);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (_pressed)
        {
            var d = Cursor.Position - (Size)_down;
            if (!_dragged && Math.Abs(d.X) < Px(5) && Math.Abs(d.Y) < Px(5)) return;
            _dragged = true;
            Location = _from + (Size)d;
        }
        base.OnMouseMove(e);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button == MouseButtons.Right)
        {
            _before = DictateWindow.GetForegroundWindow();
            DictateWindow.SetForegroundWindow(Handle); // or the menu would stay open after a click elsewhere
            _menu.Show(Cursor.Position);
            return;
        }
        if (e.Button != MouseButtons.Left || !_pressed) return;
        _pressed = false;
        if (!_dragged) { _app.ToggleQuick(Bounds); return; }
        Drop();
    }

    void Drop()
    {
        Settle();
        var at = Location;
        Store.Instance.ChangeSettings(st => (st.BubbleX, st.BubbleY) = (at.X, at.Y));
    }

    [StructLayout(LayoutKind.Sequential)] struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential, Pack = 1)] struct Blend { public byte Op, Flags, Alpha, Format; }
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out Rect r);
    [DllImport("user32.dll")] static extern IntPtr GetShellWindow();
    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int index);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, System.Text.StringBuilder name, int max);
    [DllImport("user32.dll")] static extern bool UpdateLayeredWindow(IntPtr h, IntPtr screen, ref Point to, ref Size size, IntPtr dc, ref Point from, int key, ref Blend blend, int flags);
    [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr h);
    [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr h, IntPtr dc);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr obj);
}

/// <summary>
/// The screen, frozen and darkened, on which the user draws the part to show to CAMRA; a click without drawing takes the whole screen
/// under the mouse. Escape or a right click cancels. Nothing is saved or sent here: the picture goes to the quick question, where it is seen first.
/// </summary>
public sealed class CaptureWindow : Form
{
    readonly Bitmap _shot, _dark;
    readonly Rectangle _all;
    readonly Label _hint;
    readonly TaskCompletionSource<Rectangle?> _done = new();
    Point? _start;
    Point _now;

    CaptureWindow(Bitmap shot, Rectangle all)
    {
        (_shot, _all) = (shot, all);
        _dark = new Bitmap(shot.Width, shot.Height, PixelFormat.Format32bppPArgb);
        using (var g = Graphics.FromImage(_dark))
        {
            g.DrawImage(shot, new Rectangle(Point.Empty, shot.Size), new Rectangle(Point.Empty, shot.Size), GraphicsUnit.Pixel);
            using var b = new SolidBrush(Color.FromArgb(120, 0, 0, 0));
            g.FillRectangle(b, 0, 0, shot.Width, shot.Height);
        }
        Text = "CAMRA";
        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        KeyPreview = true;
        Cursor = Cursors.Cross;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.Opaque, true); // each pixel is drawn once: no flicker, no third copy of the screen
        Bounds = all;
        _hint = new Label { AutoSize = true, Text = L.T("Entoure la zone à montrer, ou clique pour tout l'écran. Échap : annuler."), ForeColor = Color.White, BackColor = Color.FromArgb(28, 26, 38), Padding = new(14, 9, 14, 9) };
        _hint.MouseEnter += (_, _) => _hint.Hide(); // never in the way
        Controls.Add(_hint);
        KeyDown += (_, e) => { if (e.KeyCode == Keys.Escape) _done.TrySetResult(null); };
        FormClosing += (_, _) => _done.TrySetResult(null); // Alt+F4
    }

    /// <returns>null: cancelled.</returns>
    public static async Task<Bitmap?> Ask()
    {
        var all = SystemInformation.VirtualScreen;
        using var shot = new Bitmap(all.Width, all.Height, PixelFormat.Format32bppRgb);
        using (var g = Graphics.FromImage(shot)) g.CopyFromScreen(all.Location, Point.Empty, all.Size);
        using var w = new CaptureWindow(shot, all);
        w.Show();
        w.Bounds = all; // the scale of the screens must not change it
        w.Activate();
        var screen = Screen.FromPoint(Cursor.Position).Bounds;
        w._hint.Font = new Font("Segoe UI", 11f * w.DeviceDpi / 96f, GraphicsUnit.Point);
        w._hint.Location = new Point(screen.X - all.X + (screen.Width - w._hint.Width) / 2, screen.Y - all.Y + screen.Height / 24);
        var area = await w._done.Task;
        return area is { } a ? shot.Clone(a, PixelFormat.Format32bppRgb) : null;
    }

    /// <summary>What to keep, in the picture: the part drawn, or the screen where the click was.</summary>
    internal static Rectangle Pick(Point a, Point b, Rectangle all, IEnumerable<Rectangle> screens)
    {
        var drawn = Between(a, b);
        if (drawn.Width < 8 || drawn.Height < 8)
        {
            var at = b + (Size)all.Location;
            drawn = screens.FirstOrDefault(s => s.Contains(at), all);
            drawn.Offset(-all.X, -all.Y);
        }
        return Rectangle.Intersect(drawn, new Rectangle(Point.Empty, all.Size));
    }

    static Rectangle Between(Point a, Point b) => Rectangle.FromLTRB(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Max(a.X, b.X), Math.Max(a.Y, b.Y));

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x02E0) return; // WM_DPICHANGED: this window is in real pixels, whatever the screen
        base.WndProc(ref m);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button == MouseButtons.Right) { _done.TrySetResult(null); return; }
        if (e.Button != MouseButtons.Left) return;
        _hint.Hide();
        _start = _now = e.Location;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_start is not { } s) return;
        Rectangle old = Between(s, _now), now = Between(s, e.Location), both = Rectangle.Intersect(old, now);
        _now = e.Location;
        using var r = new Region(Rectangle.Inflate(old, 3, 3));
        r.Union(Rectangle.Inflate(now, 3, 3));
        if (both is { Width: > 6, Height: > 6 }) r.Exclude(Rectangle.Inflate(both, -3, -3)); // already bright
        Invalidate(r);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button == MouseButtons.Left && _start is { } s) _done.TrySetResult(Pick(s, e.Location, _all, Screen.AllScreens.Select(x => x.Bounds)));
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        var clip = e.ClipRectangle;
        g.CompositingMode = CompositingMode.SourceCopy;
        var on = _start is { } s ? Between(s, _now) : Rectangle.Empty;
        var bright = Rectangle.Intersect(on, clip);
        if (!bright.IsEmpty)
        {
            g.DrawImage(_shot, bright, bright, GraphicsUnit.Pixel);
            g.ExcludeClip(bright);
        }
        g.DrawImage(_dark, clip, clip, GraphicsUnit.Pixel);
        if (on.IsEmpty) return;
        using var pen = new Pen(Color.FromArgb(139, 92, 246), 2);
        g.DrawRectangle(pen, Rectangle.Inflate(on, 1, 1)); // outside the part kept
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _dark.Dispose();
        base.Dispose(disposing);
    }
}

/// <summary>The bubble and the screen capture, in the main window.</summary>
public sealed partial class MainForm
{
    BubbleWindow? _bubble;
    bool _capturing;
    JsonObject? _shot; // captured from the bubble, until the quick question takes it

    internal BubbleWindow? Bubble => _bubble;

    /// <summary>After the setting changed, or at the start.</summary>
    public bool ApplyBubble()
    {
        if (!Store.Instance.Settings.Bubble) { _bubble?.Dispose(); _bubble = null; }
        else if (_bubble == null) (_bubble = new BubbleWindow(this)).Start();
        return _bubble != null;
    }

    /// <summary>From the tray or from the bubble: the settings page is told.</summary>
    void SetBubble(bool on)
    {
        Store.Instance.ChangeSettings(st => st.Bubble = on);
        _bridge?.Emit("bubble.changed", on);
        BeginInvoke(() => ApplyBubble()); // the bubble may be the one calling, from its own menu
    }

    public void HideBubble()
    {
        SetBubble(false);
        Balloon("CAMRA", L.T("Bulle masquée. Pour la retrouver : clic droit sur l'icône CAMRA près de l'heure."));
    }

    public void ToggleQuick(Rectangle near)
    {
        if (_quick is { Visible: true }) _quick.Hide();
        else _ = ShowQuick(near);
    }

    /// <summary>Asks what to capture, with our small windows out of the way. The quick question comes back as it was.</summary>
    /// <param name="before">The window that had the keyboard, if it is not the one in front.</param>
    /// <returns>The picture for the page, or null if cancelled.</returns>
    public async Task<JsonObject?> AskCapture(IntPtr before = 0)
    {
        if (_capturing) return null;
        _capturing = true;
        var quick = _quick is { Visible: true } ? _quick : null;
        if (before == 0) before = DictateWindow.GetForegroundWindow();
        try
        {
            quick?.Hide();
            _bubble?.StepAside(true);
            await Task.Delay(180); // they leave the screen with a short animation
            using var picture = await CaptureWindow.Ask();
            return picture == null ? null : QuickWindow.Encode(picture);
        }
        finally
        {
            _capturing = false;
            if (_bubble is { IsDisposed: false }) _bubble.StepAside(false);
            if (quick is { IsDisposed: false }) quick.Back();
            else DictateWindow.SetForegroundWindow(before);
        }
    }

    public async Task CaptureAndAsk(Rectangle near, IntPtr before)
    {
        try
        {
            if (await AskCapture(before) is not { } picture) return;
            _shot = picture;
            await ShowQuick(near);
        }
        catch (Exception ex)
        {
            Crash.Capture(ex, "capture");
            Balloon("CAMRA", L.T("La capture d'écran n'a pas marché."));
        }
    }

    public JsonObject? TakeShot() { var s = _shot; _shot = null; return s; }
}
