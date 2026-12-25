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
            for (var i = 0; i < 120; i++) { if (await Eval(js) == "true") return; await Task.Delay(250); }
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

            // bug report: the picture of the window, in the canvas of the dialog
            await Eval("S.settings.hasKey = true; openReport('La fenêtre reste blanche')");
            await Until("no picture of the window in the bug report", "(document.querySelector('.report-shot')?.width ?? 0) > 400 && document.querySelector('.report-part input[type=checkbox]').checked");
        }
        finally { form.Invoke(() => form.Quit(ask: false)); }
    }
}
