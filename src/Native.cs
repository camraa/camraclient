namespace CamraClient;

/// <summary>What Bridge.cs asks from the window, on Windows. desktop/Program.cs has the same members for macOS and Linux.</summary>
public sealed partial class MainForm
{
    /// <summary>A message from the page, as JSON.</summary>
    public Action<string>? OnMessage;

    public void PostJson(string json)
    {
        if (IsDisposed) return;
        try { BeginInvoke(() => { try { _web.CoreWebView2.PostWebMessageAsJson(json); } catch { } }); } catch { }
    }

    public bool IsActive => Form.ActiveForm == this;
    public bool AppActive => Form.ActiveForm != null;   // any of our windows
    public void Minimize() => WindowState = FormWindowState.Minimized;
    public void Flash() => FlashWindow.Flash(this);
    public void SetClipboard(string text) => Clipboard.SetText(text);
    public void OpenDevTools() => _web.CoreWebView2.OpenDevToolsWindow();

    /// <summary>What the window shows, as a data: address. "" when it cannot be drawn (minimized…).</summary>
    public async Task<string> Picture()
    {
        try
        {
            using var ms = new MemoryStream();
            await _web.CoreWebView2.CapturePreviewAsync(Microsoft.Web.WebView2.Core.CoreWebView2CapturePreviewImageFormat.Jpeg, ms).WaitAsync(TimeSpan.FromSeconds(5));
            return "data:image/jpeg;base64," + Convert.ToBase64String(ms.ToArray());
        }
        catch { return ""; }
    }

    // dialogs: null when the user cancels; filters are written "Name|*.a;*.b|Name|*.c"
    public string? AskSave(string name, string defaultExt, string filter, string title)
    {
        using var d = new SaveFileDialog { FileName = name, DefaultExt = defaultExt, Filter = filter, Title = title };
        return d.ShowDialog(this) == DialogResult.OK ? d.FileName : null;
    }

    public string? AskFolder(string title, string initial)
    {
        using var d = new FolderBrowserDialog { Description = title, UseDescriptionForTitle = true, ShowNewFolderButton = true };
        if (Directory.Exists(initial)) d.InitialDirectory = initial;
        return d.ShowDialog(this) == DialogResult.OK ? d.SelectedPath : null;
    }

    public string[]? AskFiles(string title, string filter, string initial)
    {
        using var d = new OpenFileDialog { Multiselect = true, Title = title };
        if (filter != "") d.Filter = filter;
        if (Directory.Exists(initial)) d.InitialDirectory = initial;
        return d.ShowDialog(this) == DialogResult.OK ? d.FileNames : null;
    }
}

static class FlashWindow
{
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    struct FLASHWINFO { public uint cbSize; public IntPtr hwnd; public uint dwFlags; public uint uCount; public uint dwTimeout; }
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool FlashWindowEx(ref FLASHWINFO pwfi);
    public static void Flash(Form f)
    {
        var fi = new FLASHWINFO { hwnd = f.Handle, dwFlags = 3 | 12, uCount = 3, dwTimeout = 0 };
        fi.cbSize = (uint)System.Runtime.InteropServices.Marshal.SizeOf(fi);
        FlashWindowEx(ref fi);
    }
}
