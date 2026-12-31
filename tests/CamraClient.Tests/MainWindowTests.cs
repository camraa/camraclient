using System.Text.Json;

namespace CamraClient.Tests;

/// <summary>
/// The app in its real window (WebView2, so Windows only). The previews and the macOS / Linux window use another channel between
/// the page and the program: 0.20.0 and 0.20.1 opened with every button dead on Windows only, and nothing had seen it.
/// </summary>
[Collection("settings")]
public class MainWindowTests
{
    [Fact]
    public async Task The_page_gets_its_answers_and_finishes_starting()
    {
        var ready = new TaskCompletionSource<MainForm>();
        var ui = new Thread(() =>
        {
            try
            {
                var f = new MainForm();
                f.Shown += (_, _) => ready.TrySetResult(f);
                Application.Run(f);
            }
            catch (Exception ex) { ready.TrySetException(ex); }
        }) { IsBackground = true };
        ui.SetApartmentState(ApartmentState.STA);
        ui.Start();
        var form = await ready.Task.WaitAsync(TimeSpan.FromSeconds(30));

        async Task<string> Eval(string js)
        {
            var t = new TaskCompletionSource<string>();
            form.BeginInvoke(async () => { try { t.SetResult(await form.Eval(js)); } catch (Exception ex) { t.SetException(ex); } });
            return await t.Task.WaitAsync(TimeSpan.FromSeconds(30));
        }
        async Task Until(string what, string js)
        {
            // while the view is replaced, asking it fails
            for (var i = 0; i < 120; i++) { try { if (await Eval(js) == "true") return; } catch { } await Task.Delay(250); }
            Assert.Fail(what + " : " + await Eval("document.body ? document.body.innerText.slice(0, 600) : ''"));
        }
        try
        {
            await Until("the page did not finish starting", "!!document.querySelector('#composer') && !!S.version");
            Assert.Equal(JsonSerializer.Serialize(Bridge.Version), await Eval("S.version"));
            Assert.Equal("false", await Eval("!!document.querySelector('#start-problem')"));

            // a button, all the way: the click, the page, the program and back
            await Eval("rpc('update.check').then(() => window.checked = true, () => window.checked = true); document.querySelector('#btn-settings').click()");
            await Until("the settings did not open", "S.view === 'settings'");
            await Until("no answer to the update check", "window.checked === true");

            // a theme: the page, then the title bar and the background of the window; the guide of the first launch opens and closes
            await Eval("saveSettings({ theme: 'light' })");
            await Until("the page is not light", "document.documentElement.dataset.theme === 'light' && Themes.now.bg === '#f4f3f8'");
            for (var i = 0; i < 40 && form.BackColor.R != 0xf4; i++) await Task.Delay(250);
            Assert.Equal(System.Drawing.Color.FromArgb(0xf4, 0xf3, 0xf8), form.BackColor);
            Assert.Equal("#f4f3f8", Store.Instance.Settings.WindowColor);
            await Eval("saveSettings({ theme: 'camra' }); Guide.close?.(); openGuide('folder')");
            await Until("the guide did not open", "document.querySelectorAll('.first-run-card').length >= 2");
            await Eval("Guide.close()");
            // bug report: the picture of the window, in the canvas of the dialog
            await Eval("S.settings.hasKey = true; openReport('La fenêtre reste blanche')");
            await Until("no picture of the window in the bug report", "(document.querySelector('.report-shot')?.width ?? 0) > 400 && document.querySelector('.report-part input[type=checkbox]').checked");

            // the engine of the page stops as a whole: the window opens a new one and works again
            await Eval("window.before = true");
            var engine = (int)(uint)form.Invoke(() => form.BrowserProcess);
            System.Diagnostics.Process.GetProcessById(engine).Kill();
            await Until("the window stayed blank after its engine stopped", "!window.before && !!document.querySelector('#composer') && !!S.version");
            Assert.NotEqual(engine, (int)(uint)form.Invoke(() => form.BrowserProcess));
        }
        finally { form.Invoke(() => form.Quit(ask: false)); }
    }
}
