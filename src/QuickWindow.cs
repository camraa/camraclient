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

    public async Task Open(CoreWebView2Environment env)
    {
        // on the screen where the mouse is, in its upper part
        var area = Screen.FromPoint(Cursor.Position).WorkingArea;
        Location = new Point(area.X, area.Y); // first: the size depends on the scale of that screen
        if (_page == null) Size = new Size(Px(W), Px(MinH));
        Location = new Point(area.X + (area.Width - Width) / 2, area.Y + area.Height / 5);
        Show();
        Activate();
        if (_page == null) await (_page = LoadPage(env)); // the page shows itself once loaded
        else if (_page.IsCompleted) _bridge.Emit("quick.show", null);
        _web.Focus();
    }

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
            if (img == null) return null;
            var k = Math.Min(1.0, 1800.0 / Math.Max(img.Width, img.Height));
            using var small = new Bitmap(img, Math.Max(1, (int)(img.Width * k)), Math.Max(1, (int)(img.Height * k)));
            using var ms = new MemoryStream();
            small.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
            return new JsonObject { ["image"] = "data:image/png;base64," + Convert.ToBase64String(ms.ToArray()) };
        }
        catch { return null; } // held by another program
    }
}
