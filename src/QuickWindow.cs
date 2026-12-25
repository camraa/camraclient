using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace CamraClient;

/// <summary>
/// The small question window opened over any application by the global shortcut (wwwroot/quick.html).
/// Built at the first use, then hidden between two uses. Escape or the shortcut closes it; it never closes by itself, so the
/// user can go and copy something elsewhere meanwhile.
/// </summary>
public sealed class QuickWindow : Form
{
    const int W = 680, MinH = 118, MaxH = 620;
    readonly WebView2 _web = new() { Dock = DockStyle.Fill, DefaultBackgroundColor = Welcome.ColorOf(Store.Instance.Settings.WindowColor) };
    readonly Bridge _bridge;
    Task? _page; // set once: the shortcut can be pressed again while it loads

    public QuickWindow(Bridge bridge)
    {
        _bridge = bridge;
        Text = "CAMRA";
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        BackColor = _web.DefaultBackgroundColor;
        try { Icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath!); } catch { }
        Controls.Add(_web);
        FormClosing += (_, e) => { if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); } }; // Alt+F4
    }

    public void SetColor(Color color) => BackColor = _web.DefaultBackgroundColor = color; // theme changed

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        int round = 2; // rounded corners and shadow (Windows 11, ignored before)
        DwmSetWindowAttribute(Handle, 33, ref round, sizeof(int));
    }

    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    int Px(int css) => (int)Math.Round(css * DeviceDpi / 96.0);

    /// <param name="near">The bubble (Bubble.cs): the window opens beside it.</param>
    public async Task Open(CoreWebView2Environment env, Rectangle? near = null)
    {
        // on the screen where the mouse is, in its upper part
        var area = (near is { } n ? Screen.FromRectangle(n) : Screen.FromPoint(Cursor.Position)).WorkingArea;
        Location = new Point(area.X, area.Y); // first: the size depends on the scale of that screen
        if (_page == null) Size = new Size(Px(W), Px(MinH));
        Location = near is { } bubble ? Beside(bubble, area, new Size(Width, Px(MaxH)), Px(8)) : new Point(area.X + (area.Width - Width) / 2, area.Y + area.Height / 5);
        Show();
        Activate();
        if (_page == null) await (_page = LoadPage(env)); // the page shows itself once loaded
        else if (_page.IsCompleted) _bridge.Emit("quick.show", null);
        _web.Focus();
    }

    /// <summary>On the side of the bubble where there is room, high enough for a long answer to fit.</summary>
    internal static Point Beside(Rectangle bubble, Rectangle area, Size size, int gap) => new(
        Math.Clamp(bubble.X + bubble.Width / 2 < area.X + area.Width / 2 ? bubble.Right + gap : bubble.Left - gap - size.Width, area.Left, Math.Max(area.Left, area.Right - size.Width)),
        Math.Clamp(bubble.Top, area.Top + gap, Math.Max(area.Top + gap, area.Bottom - gap - size.Height)));

    /// <summary>For the tests: the result of a script in the page, as JSON.</summary>
    internal Task<string> Eval(string js) => _web.CoreWebView2?.ExecuteScriptAsync(js) ?? Task.FromResult("null");

    /// <summary>After a screen capture: where it was, with what was typed.</summary>
    public void Back() { Show(); Activate(); _web.Focus(); }

    async Task LoadPage(CoreWebView2Environment env)
    {
        await _web.EnsureCoreWebView2Async(env);
        _web.CoreWebView2.Settings.IsStatusBarEnabled = false;
        _web.CoreWebView2.Settings.IsZoomControlEnabled = false;
        _web.CoreWebView2.Settings.IsNonClientRegionSupportEnabled = true; // app-region: drag in quick.css
        MainForm.Serve(_web.CoreWebView2);
        var receive = _bridge.Attach(json =>
        {
            if (IsDisposed) return;
            try { BeginInvoke(() => { try { _web.CoreWebView2.PostWebMessageAsJson(json); } catch { } }); } catch { }
        });
        _web.CoreWebView2.WebMessageReceived += (_, e) => receive(e.WebMessageAsJson);
        _web.CoreWebView2.Navigate(MainForm.Origin + "quick.html");
    }

    /// <param name="css">Height the page needs, in its own pixels.</param>
    public void Fit(int css)
    {
        var area = Screen.FromControl(this).WorkingArea;
        Height = Math.Min(Px(Math.Clamp(css, MinH, MaxH)), Math.Max(Px(MinH), area.Bottom - Top - Px(12)));
    }

    /// <summary>What is in the clipboard: shown as a button, only sent if the user clicks it.</summary>
    public static JsonObject? ReadClipboard()
    {
        try
        {
            if (Clipboard.ContainsText())
            {
                var t = Clipboard.GetText().Trim();
                return t == "" ? null : new JsonObject { ["text"] = t.Length > 60000 ? t[..60000] : t };
            }
            if (!Clipboard.ContainsImage()) return null;
            using var img = Clipboard.GetImage();
            return img == null ? null : Encode(img);
        }
        catch { return null; } // held by another program
    }

    /// <summary>A picture for the page and the models, reduced to 1800 pixels at most.</summary>
    internal static JsonObject Encode(Image img)
    {
        var k = Math.Min(1.0, 1800.0 / Math.Max(img.Width, img.Height));
        using var small = new Bitmap(Math.Max(1, (int)(img.Width * k)), Math.Max(1, (int)(img.Height * k)));
        using (var g = Graphics.FromImage(small))
        {
            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic; // small text stays readable
            g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
            g.DrawImage(img, new Rectangle(Point.Empty, small.Size), new Rectangle(Point.Empty, img.Size), GraphicsUnit.Pixel);
        }
        using var ms = new MemoryStream();
        small.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
        return new JsonObject { ["image"] = "data:image/png;base64," + Convert.ToBase64String(ms.ToArray()) };
    }
}
