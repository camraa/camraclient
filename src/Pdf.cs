using Microsoft.Web.WebView2.Core;

namespace CamraClient;

/// <summary>A web page saved as PDF by a second, invisible WebView2: no script runs in it and it loads nothing from the network.</summary>
public static class Pdf
{
    /// <summary>To call on the interface thread. <paramref name="parent"/>: a window of the app.</summary>
    public static async Task Save(CoreWebView2Environment env, IntPtr parent, string html, string path)
    {
        var page = Path.Combine(Path.GetTempPath(), "camra-" + Guid.NewGuid().ToString("N") + ".html");
        var view = await env.CreateCoreWebView2ControllerAsync(parent);
        try
        {
            view.IsVisible = false;
            var core = view.CoreWebView2;
            core.Settings.IsScriptEnabled = false;
            core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
            core.WebResourceRequested += (_, e) =>
            {
                if (e.Request.Uri.StartsWith("http", StringComparison.OrdinalIgnoreCase)) e.Response = env.CreateWebResourceResponse(null, 403, "Blocked", "");
            };
            await File.WriteAllTextAsync(page, html, new System.Text.UTF8Encoding(false));
            var ready = new TaskCompletionSource<bool>();
            core.NavigationCompleted += (_, e) => ready.TrySetResult(e.IsSuccess);
            core.Navigate(new Uri(page).AbsoluteUri);
            if (!await ready.Task.WaitAsync(TimeSpan.FromSeconds(30))) throw new IOException("La page à exporter ne s'est pas ouverte.");
            var o = env.CreatePrintSettings();
            o.ShouldPrintBackgrounds = true;
            o.ShouldPrintHeaderAndFooter = false;
            (o.PageWidth, o.PageHeight) = (8.27, 11.69);                     // A4, in inches like the margins
            o.MarginTop = o.MarginBottom = o.MarginLeft = o.MarginRight = 0.6;
            if (!await core.PrintToPdfAsync(path, o)) throw new IOException("Le PDF n'a pas pu être écrit : ferme-le s'il est ouvert, puis recommence.");
        }
        finally
        {
            view.Close();
            try { File.Delete(page); } catch { }
        }
    }
}
