using System.Speech.Synthesis;
using System.Text.Json.Nodes;

namespace CamraClient.Tests;

/// <summary>Dictation into any application (DictateWindow.cs): real windows and real keys, so Windows only.</summary>
[Collection("settings")]
public class DictateTests
{
    [Fact]
    public void The_two_shortcuts_are_read_and_differ()
    {
        var st = new Settings();
        Assert.Equal((0x4000u | 0x2 | 0x1, Keys.D), MainForm.ParseHotkey(st.DictateHotkey));
        Assert.Equal((0x4000u | 0x2 | 0x1, Keys.Space), MainForm.ParseHotkey(st.Hotkey));
        Assert.Equal(Keys.None, MainForm.ParseHotkey("Ctrl+").Key);
    }

    [Fact]
    public void A_dictation_never_presses_a_real_key()
    {
        Assert.Equal(40, System.Runtime.InteropServices.Marshal.SizeOf<Typing.Input>()); // what SendInput expects on 64-bit Windows
        var keys = Typing.Build("a\r\n\té😀");
        Assert.Equal(2 * 7, keys.Length);
        Assert.All(keys, k => { Assert.Equal(1u, k.Type); Assert.Equal(0, k.Key.Vk); Assert.Equal(4u, k.Key.Flags & 4); });
        Assert.Equal("a   é😀", new string(keys.Where((_, i) => i % 2 == 0).Select(k => (char)k.Key.Scan).ToArray()));
    }

    /// <summary>A window of another "application" with a text field in front, and something in the clipboard.</summary>
    static async Task OnDesktop(Func<Form, TextBox, Func<Func<Task>, Task>, Task> test)
    {
        var ready = new TaskCompletionSource<(Form, TextBox)>();
        var ui = new Thread(() =>
        {
            var box = new TextBox { Multiline = true, Dock = DockStyle.Fill };
            var form = new Form { Text = "Une autre application", Size = new Size(700, 300), StartPosition = FormStartPosition.CenterScreen };
            form.Controls.Add(box);
            form.Shown += (_, _) => { form.Activate(); DictateWindow.SetForegroundWindow(form.Handle); box.Focus(); ready.TrySetResult((form, box)); };
            Application.Run(form);
        }) { IsBackground = true };
        ui.SetApartmentState(ApartmentState.STA);
        ui.Start();
        var (f, b) = await ready.Task.WaitAsync(TimeSpan.FromSeconds(30));
        Task OnUi(Func<Task> run)
        {
            var done = new TaskCompletionSource();
            f.BeginInvoke(async () => { try { await run(); done.SetResult(); } catch (Exception ex) { done.SetException(ex); } });
            return done.Task.WaitAsync(TimeSpan.FromMinutes(3));
        }
        try
        {
            await OnUi(() => { Clipboard.SetText("à garder"); return Task.CompletedTask; });
            await test(f, b, OnUi);
            await OnUi(() => { Assert.Equal("à garder", Clipboard.GetText()); return Task.CompletedTask; });
        }
        finally { f.Invoke(f.Close); }
    }

    [Fact]
    public Task The_text_is_typed_and_the_clipboard_untouched() => OnDesktop((form, box, onUi) => onUi(async () =>
    {
        const string text = "Ça marche : 100 % des cas, « été », l'œuvre (test) 😀 你好 Привет. ";
        Assert.True(Typing.CanReach(form.Handle));
        Assert.Equal("ok", await Typing.Write(text, () => DictateWindow.GetForegroundWindow() == form.Handle));
        for (var i = 0; i < 50 && box.TextLength < text.Length; i++) await Task.Delay(100);
        Assert.Equal(text, box.Text);
        Assert.Equal("moved", await Typing.Write("jamais écrit", () => false));
        await Task.Delay(200);
        Assert.Equal(text, box.Text);
    }));

    /// <summary>The whole way: shortcut, strip, microphone (a recorded voice), Whisper, text in the other window.</summary>
    [Fact]
    public async Task A_spoken_sentence_ends_up_in_the_window_in_front()
    {
        if (Environment.GetEnvironmentVariable("CAMRA_WHISPER_E2E") != "1") return;
        var wav = Path.Combine(TestSetup.DataDir, "voice.wav");
        using (var synth = new SpeechSynthesizer()) { synth.SetOutputToWaveFile(wav); synth.Speak("Hello world. This is a dictation test."); }
        var st = Store.Instance.Settings;
        var (model, lang) = (st.WhisperModel, st.Language);
        (st.WhisperModel, st.Language) = ("base", "en");
        try
        {
            await OnDesktop((form, box, onUi) => onUi(async () =>
            {
                Action<string>? page = null;
                DictateWindow? strip = null;
                void Emit(string ev, JsonNode? data) => page?.Invoke(new JsonObject { ["event"] = ev, ["data"] = data }.ToJsonString());
                async Task Answer(JsonNode m)
                {
                    var (method, p) = (m["method"]!.ToString(), m["params"]!);
                    var o = new JsonObject { ["id"] = m["id"]!.DeepClone() };
                    try
                    {
                        o["result"] = method switch
                        {
                            "settings.get" => new JsonObject { ["language"] = "en" },
                            "dictation.transcribe" => await Features.Transcribe(Convert.FromBase64String(p["wav"]!.ToString().Split(',')[1]), "en", null, p["prompt"]!.ToString(), (bool)p["partial"]!),
                            _ when method.StartsWith("dictate.") => await strip!.Call(method, p["text"]?.ToString() ?? ""),
                            _ => null,
                        };
                    }
                    catch (Exception ex) { o["error"] = ex.Message; }
                    page!(o.ToJsonString());
                }
                var args = $"--use-fake-device-for-media-stream --use-file-for-fake-audio-capture=\"{wav}%noloop\"";
                var env = await Microsoft.Web.WebView2.Core.CoreWebView2Environment.CreateAsync(null, Path.Combine(TestSetup.DataDir, "dictate"), new(args));
                strip = new DictateWindow(post => { page = post; return json => _ = Answer(JsonNode.Parse(json)!); }, Emit);
                using (strip)
                {
                    await strip.Toggle(env);
                    Assert.True(strip.Busy && strip.Visible);
                    Assert.Equal(form.Handle, DictateWindow.GetForegroundWindow()); // the keyboard stays where it was
                    await Task.Delay(6000);
                    Assert.True(strip.Visible);
                    await strip.Toggle(env);
                    for (var i = 0; i < 600 && box.TextLength == 0; i++) await Task.Delay(100);
                    await Task.Delay(1000);
                    Assert.Contains("dictation test", box.Text, StringComparison.OrdinalIgnoreCase);
                    Assert.EndsWith(" ", box.Text);
                    Assert.False(strip.Busy);
                    for (var i = 0; i < 100 && strip.Visible; i++) await Task.Delay(100);
                    Assert.False(strip.Visible); // it leaves by itself
                }
            }));
        }
        finally { (st.WhisperModel, st.Language) = (model, lang); }
    }
}
