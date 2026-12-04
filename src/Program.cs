using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace CamraClient;

internal static class Program
{
    [STAThread]
    static void Main()
    {
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.Run(new MainForm());
    }
}

internal sealed class MainForm : Form
{
    const string Origin = "https://app.camra.local/";
    readonly WebView2 _web = new() { Dock = DockStyle.Fill, DefaultBackgroundColor = Color.FromArgb(11, 10, 16) };
    Bridge? _bridge;

    public MainForm()
    {
        Text = "CAMRA";
        BackColor = Color.FromArgb(11, 10, 16);
        MinimumSize = new Size(900, 600);
        var s = Store.Instance.Settings;
        Size = new Size(s.WindowWidth > 0 ? s.WindowWidth : 1440, s.WindowHeight > 0 ? s.WindowHeight : 900);
        StartPosition = FormStartPosition.CenterScreen;
        if (s.WindowMaximized) WindowState = FormWindowState.Maximized;
        try { Icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath!); } catch { }
        Controls.Add(_web);
        Load += async (_, _) => await InitAsync();
        FormClosing += (_, _) =>
        {
            var st = Store.Instance.Settings;
            st.WindowMaximized = WindowState == FormWindowState.Maximized;
            if (WindowState == FormWindowState.Normal) { st.WindowWidth = Width; st.WindowHeight = Height; }
            Store.Instance.SaveSettings();
        };
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        int on = 1; // dark title bar
        DwmSetWindowAttribute(Handle, 20, ref on, sizeof(int));
        int color = 0x00100A0B; // COLORREF BGR of #0b0a10
        DwmSetWindowAttribute(Handle, 35, ref color, sizeof(int));
    }

    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    async Task InitAsync()
    {
        try
        {
            var dataDir = Path.Combine(Store.Instance.DataDir, "webview");
            var env = await CoreWebView2Environment.CreateAsync(null, dataDir);
            await _web.EnsureCoreWebView2Async(env);
        }
        catch (Exception ex)
        {
            MessageBox.Show("WebView2 Runtime introuvable. Installe-le depuis https://go.microsoft.com/fwlink/p/?LinkId=2124703\n\n" + ex.Message,
                "CAMRA", MessageBoxButtons.OK, MessageBoxIcon.Error);
            Close();
            return;
        }
        var core = _web.CoreWebView2;
        core.Settings.AreDevToolsEnabled = true;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.AreDefaultContextMenusEnabled = true;
        core.Settings.IsZoomControlEnabled = false;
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
        _bridge = new Bridge(this, core);
        core.Navigate(Origin + "index.html");
    }

    static void OpenExternal(string uri)
    {
        if (uri.StartsWith("http://") || uri.StartsWith("https://"))
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(uri) { UseShellExecute = true });
    }
}

internal static class Resources
{
    static readonly Assembly Asm = typeof(Resources).Assembly;
    static readonly Dictionary<string, string> Names =
        Asm.GetManifestResourceNames().ToDictionary(n => n.Replace('\\', '/'), n => n, StringComparer.OrdinalIgnoreCase);

    public static Stream? Open(string path) =>
        Names.TryGetValue("wwwroot/" + Uri.UnescapeDataString(path), out var n) ? Asm.GetManifestResourceStream(n) : null;

    public static string Mime(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".html" => "text/html; charset=utf-8",
        ".css" => "text/css; charset=utf-8",
        ".js" => "text/javascript; charset=utf-8",
        ".svg" => "image/svg+xml",
        ".png" => "image/png",
        ".ico" => "image/x-icon",
        ".woff2" => "font/woff2",
        _ => "application/octet-stream"
    };
}
