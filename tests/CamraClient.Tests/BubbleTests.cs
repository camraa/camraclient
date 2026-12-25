using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace CamraClient.Tests;

/// <summary>The floating bubble and the screen capture (Bubble.cs): real windows and a real mouse, so Windows only.</summary>
[Collection("settings")]
public class BubbleTests
{
    static readonly Rectangle Left = new(-1920, 0, 1920, 1040), Main = new(0, 0, 2560, 1400);

    [Fact]
    public void It_stays_against_the_nearest_side_and_inside_the_screen()
    {
        Assert.Equal(new Point(6, 300), BubbleWindow.Snap(new(900, 300, 60, 60), Main, 6));
        Assert.Equal(new Point(2560 - 66, 6), BubbleWindow.Snap(new(1800, -40, 60, 60), Main, 6));
        Assert.Equal(new Point(-66, 1040 - 66), BubbleWindow.Snap(new(-300, 5000, 60, 60), Left, 6));
    }

    [Fact]
    public void Only_a_window_without_a_title_bar_that_covers_the_screen_is_full_screen()
    {
        const int caption = 0xC00000, popup = unchecked((int)0x80000000);
        var screen = new Rectangle(0, 0, 1920, 1080);
        Assert.True(BubbleWindow.Covers(screen, screen, popup));
        Assert.False(BubbleWindow.Covers(new(-8, -8, 1936, 1096), screen, caption));       // maximized, the taskbar hides itself
        Assert.False(BubbleWindow.Covers(new(0, 0, 1920, 1040), screen, popup));
        Assert.False(BubbleWindow.Covers(new(1920, 0, 1920, 1080), screen, popup));       // a game on the other screen
    }

    [Fact]
    public void The_question_opens_beside_the_bubble_with_room_for_the_answer()
    {
        var size = new Size(680, 620);
        Assert.Equal(new Point(2494 - 8 - 680, 300), QuickWindow.Beside(new(2494, 300, 60, 60), Main, size, 8));
        Assert.Equal(new Point(66 + 8, 1400 - 8 - 620), QuickWindow.Beside(new(6, 1300, 60, 60), Main, size, 8));
        var tiny = new Rectangle(0, 0, 640, 480);
        Assert.Equal(new Point(0, 8), QuickWindow.Beside(new(574, 400, 60, 60), tiny, size, 8));
    }

    [Fact]
    public void A_drawing_keeps_that_part_and_a_click_the_screen_under_it()
    {
        var all = new Rectangle(-1920, 0, 4480, 1440);
        Rectangle[] screens = [new(0, 0, 2560, 1440), new(-1920, 0, 1920, 1080)];
        Assert.Equal(new Rectangle(100, 50, 300, 200), CaptureWindow.Pick(new(400, 250), new(100, 50), all, screens)); // drawn backwards
        Assert.Equal(new Rectangle(0, 0, 1920, 1080), CaptureWindow.Pick(new(10, 10), new(12, 11), all, screens));
        Assert.Equal(new Rectangle(1920, 0, 2560, 1440), CaptureWindow.Pick(new(3000, 10), new(3000, 10), all, screens));
        Assert.Equal(new Rectangle(Point.Empty, all.Size), CaptureWindow.Pick(new(10, 1300), new(10, 1300), all, screens)); // below the small screen
    }

    [Fact]
    public void A_picture_is_reduced_to_what_the_models_read()
    {
        using var big = new Bitmap(3600, 900);
        using var small = Read(QuickWindow.Encode(big));
        Assert.Equal(new Size(1800, 450), small.Size);
    }

    static Bitmap Read(System.Text.Json.Nodes.JsonObject o) => new(new MemoryStream(Convert.FromBase64String(o["image"]!.ToString().Split(',')[1])));

    // ------------------------------------------------------------------ the whole way

    [DllImport("user32.dll")] static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] static extern void mouse_event(uint flags, int dx, int dy, uint data, IntPtr extra);

    static async Task Mouse(Point from, Point? to = null)
    {
        SetCursorPos(from.X, from.Y);
        await Task.Delay(80);
        mouse_event(2, 0, 0, 0, 0);
        for (var i = 1; to is { } t && i <= 8; i++) { await Task.Delay(25); SetCursorPos(from.X + (t.X - from.X) * i / 8, from.Y + (t.Y - from.Y) * i / 8); }
        await Task.Delay(80);
        mouse_event(4, 0, 0, 0, 0);
        await Task.Delay(80);
    }

    static Point Centre(Rectangle r) => new(r.X + r.Width / 2, r.Y + r.Height / 2);

    static void Shot(string name)
    {
        if (Environment.GetEnvironmentVariable("CAMRA_SHOTS") is not { Length: > 0 } dir) return;
        Directory.CreateDirectory(dir);
        var b = Screen.PrimaryScreen!.Bounds;
        using var bmp = new Bitmap(b.Width, b.Height);
        using (var g = Graphics.FromImage(bmp)) g.CopyFromScreen(b.Location, Point.Empty, b.Size);
        bmp.Save(Path.Combine(dir, name + ".png"), ImageFormat.Png);
    }

    static async Task Until(string what, Func<Task<bool>> ok)
    {
        for (var i = 0; i < 100; i++) { if (await ok()) return; await Task.Delay(150); }
        Shot("failed");
        Assert.Fail(what);
    }
    static Task Until(string what, Func<bool> ok) => Until(what, () => Task.FromResult(ok()));

    [Fact]
    public async Task Click_drag_capture_and_full_screen_with_a_real_mouse()
    {
        var st = Store.Instance.Settings;
        (st.Bubble, st.BubbleX, st.BubbleY) = (true, null, null);
        var ready = new TaskCompletionSource<MainForm>();
        var ui = new Thread(() =>
        {
            try { var f = new MainForm(); f.Shown += (_, _) => ready.TrySetResult(f); Application.Run(f); }
            catch (Exception ex) { ready.TrySetException(ex); }
        }) { IsBackground = true };
        ui.SetApartmentState(ApartmentState.STA);
        ui.Start();
        var form = await ready.Task.WaitAsync(TimeSpan.FromSeconds(30));
        try
        {
            var done = new TaskCompletionSource();
            form.BeginInvoke(async () => { try { await Steps(form); done.SetResult(); } catch (Exception ex) { Shot("failed"); done.SetException(ex); } });
            await done.Task.WaitAsync(TimeSpan.FromMinutes(3));
        }
        finally
        {
            form.Invoke(() => form.Quit(ask: false));
            (st.Bubble, st.BubbleX, st.BubbleY) = (false, null, null);
        }
    }

    static async Task Steps(MainForm form)
    {
        await Until("no bubble", () => form.Bubble is { Visible: true });
        var bubble = form.Bubble!;
        var screen = Screen.PrimaryScreen!;
        Assert.Equal(screen.WorkingArea.Right - 6 * bubble.DeviceDpi / 96, bubble.Right);

        // another application, with a colour to find again
        using var other = new Form { Text = "Une autre application", FormBorderStyle = FormBorderStyle.None, StartPosition = FormStartPosition.Manual, Bounds = new(screen.Bounds.X + 100, screen.Bounds.Y + 100, 400, 300), BackColor = Color.FromArgb(200, 30, 60), TopMost = true };
        other.Show();
        other.Activate();
        DictateWindow.SetForegroundWindow(other.Handle);
        await Task.Delay(300);
        Assert.Equal(other.Handle, DictateWindow.GetForegroundWindow());

        // dragged: it goes to the other side, the keyboard stays where it was, the place is kept
        await Mouse(Centre(bubble.Bounds), new(screen.WorkingArea.X + 200, screen.WorkingArea.Y + 450));
        await Until("not against the left side", () => bubble.Left == screen.WorkingArea.Left + 6 * bubble.DeviceDpi / 96);
        Assert.Equal((bubble.Left, bubble.Top), (Store.Instance.Settings.BubbleX, Store.Instance.Settings.BubbleY));
        Assert.Equal((other.Handle, false), (DictateWindow.GetForegroundWindow(), Form.ActiveForm == bubble));
        Assert.Null(form.Quick);

        // a click opens the question beside it, another one closes it
        await Mouse(Centre(bubble.Bounds));
        await Until("no question", async () => form.Quick is { Visible: true } q && await q.Eval("!!document.querySelector('#q-model option')") == "true");
        var quick = form.Quick!;
        Assert.True(quick.Left >= bubble.Right);
        await Task.Delay(500);
        Shot("1-question");
        await Mouse(Centre(bubble.Bounds));
        await Until("still open", () => !quick.Visible);

        // captured from the bubble: the picture is in the question, not sent
        var asked = form.CaptureAndAsk(bubble.Bounds, other.Handle);
        await Until("no capture", () => Application.OpenForms.OfType<CaptureWindow>().Any(w => w.Visible));
        await Task.Delay(500);
        Assert.False(bubble.Visible);
        Shot("2-capture");
        var part = new Rectangle(other.Left + 50, other.Top + 40, 200, 120);
        await Mouse(part.Location, new(part.Right, part.Bottom));
        await asked.WaitAsync(TimeSpan.FromSeconds(20));
        await Until("no picture in the question", async () => await quick.Eval("document.querySelectorAll('.q-pic img').length") == "1");
        Assert.Equal("\"200x120\"", await quick.Eval("(i => i.naturalWidth + 'x' + i.naturalHeight)(document.querySelector('.q-pic img'))"));
        Assert.Equal("\"200,30,60\"", await quick.Eval("(() => { const c = document.createElement('canvas'), x = c.getContext('2d'); x.drawImage(document.querySelector('.q-pic img'), 0, 0); return [...x.getImageData(20, 20, 1, 1).data].slice(0, 3).join(); })()"));
        await Until("the bubble is not back", () => bubble.Visible);
        await Task.Delay(500);
        Shot("3-picture");

        // from the question itself: what was typed is still there; a second picture, then Escape changes nothing
        await quick.Eval("document.querySelector('#q-input').value = 'à garder'; document.querySelector('#q-shot').click()");
        await Until("no second capture", () => Application.OpenForms.OfType<CaptureWindow>().Any(w => w.Visible));
        await Task.Delay(500);
        await Mouse(Centre(other.Bounds));
        await Until("no second picture", async () => quick.Visible && await quick.Eval("document.querySelectorAll('.q-pic img').length + document.querySelector('#q-input').value") == "\"2à garder\"");
        var third = form.AskCapture();
        await Until("no third capture", () => Application.OpenForms.OfType<CaptureWindow>().Any(w => w.Visible));
        await Task.Delay(500);
        SendKeys.SendWait("{ESC}");
        Assert.Null(await third.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.True(quick.Visible);
        quick.Hide();

        // a game: nothing over it
        other.Bounds = screen.Bounds;
        other.Activate();
        DictateWindow.SetForegroundWindow(other.Handle);
        await Until("over a full-screen application", () => !bubble.Visible);
        other.Close();
        await Until("not back after the full screen", () => bubble.Visible);

        form.HideBubble();
        await Until("not hidden", () => form.Bubble == null);
        Assert.False(Store.Instance.Settings.Bubble);
    }
}
