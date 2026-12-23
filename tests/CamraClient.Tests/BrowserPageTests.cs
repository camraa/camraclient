namespace CamraClient.Tests;

/// <summary>
/// The agent's browser in its real window (WebView2, so Windows only), on a small site made of traps.
/// *.test names lead to that site: they stand for public sites, since a site on this PC follows softer rules.
/// </summary>
[Collection("browser")]
public class BrowserPageTests
{
    [Fact]
    public async Task The_real_window_reads_acts_and_refuses()
    {
        using var site = new TrapSite();
        // read by WebView2 when it starts its processes
        Environment.SetEnvironmentVariable("WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS", $"--host-resolver-rules=\"MAP *.test 127.0.0.1:{site.Port}\"");
        var ready = new TaskCompletionSource<Control>();
        var ui = new Thread(() =>
        {
            var c = new Control();
            c.CreateControl();
            _ = c.Handle;
            SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
            ready.SetResult(c);
            Application.Run();
        }) { IsBackground = true };
        ui.SetApartmentState(ApartmentState.STA);
        ui.Start();
        var control = await ready.Task;
        BrowserWindow? window = null;
        async Task<IBrowserPage> Page()
        {
            if (window is { IsDisposed: false }) return window;
            var t = new TaskCompletionSource<BrowserWindow>();
            control.BeginInvoke(async () => { try { t.SetResult(await BrowserWindow.Open(_ => { })); } catch (Exception ex) { t.SetException(ex); } });
            return window = await t.Task.WaitAsync(TimeSpan.FromSeconds(60));
        }
        try { await BrowserScenario.Run(Page, site); }
        finally
        {
            control.Invoke(() => { window?.Dispose(); Application.ExitThread(); });
            Environment.SetEnvironmentVariable("WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS", null);
        }
    }
}
