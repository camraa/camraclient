using System.Text.Json.Nodes;

namespace CamraClient;

/// <summary>
/// Runs at every start, before the main window: reads version.json (camra.fr/download, GitHub as fallback) and, when a
/// newer version exists, downloads it, checks its SHA-256, swaps the exe and relaunches it with the same arguments (UpdateGuard.cs
/// puts the previous one back if it does not open).
/// Users never have to download the exe again by hand. Slow network, offline, read-only folder, "Plus tard", any error:
/// the current version starts normally (the in-app check can still offer the update later).
/// Off with Settings → "Mises à jour automatiques", --no-update, CAMRA_NO_UPDATE=1, or for dev builds.
/// </summary>
public static class Launcher
{
    static readonly TimeSpan CheckTimeout = TimeSpan.FromSeconds(4);

    /// <summary>True when an update was installed and the new version started: the caller must exit right away.</summary>
    public static bool UpdateAndRelaunch(string[] args)
    {
        try
        {
            if (!Store.Instance.Settings.AutoUpdate || Installer.IsDevBuild || UpdateGuard.OnTrial || args.Contains("--no-update")
                || Environment.GetEnvironmentVariable("CAMRA_NO_UPDATE") == "1") return false;
            var exe = Environment.ProcessPath!;
            if (!CanWrite(Path.GetDirectoryName(exe)!)) return false;

            JsonObject? updated;
            if (args.Contains("--hidden")) // autostart: no window, just do it
                updated = Run(null, CancellationToken.None).GetAwaiter().GetResult();
            else
            {
                using var splash = new Splash();
                Application.Run(splash);
                updated = splash.Updated;
            }
            if (updated == null) return false;

            SingleInstance.Release(); // otherwise the new process would think another CAMRA is already open
            UpdateGuard.Restart(updated, exe, Updater.Kept(exe), args);
            return true;
        }
        catch (Exception ex)
        {
            Crash.Capture(ex, "update");
            return false;
        }
    }

    /// <summary>Check then install. <paramref name="ui"/> gets status text and progress (null when hidden).</summary>
    /// <returns>The version installed, null if none was.</returns>
    internal static async Task<JsonObject?> Run(Splash? ui, CancellationToken ct)
    {
        JsonObject info;
        try { info = await Updater.Check(CheckTimeout, ct); }
        catch
        {
            // offline or camra.fr slow: start the current version, but say it (otherwise it looks up to date)
            if (ui != null && !ct.IsCancellationRequested) await ui.Failed(L.T("Vérification impossible. La version {0} démarre.", Bridge.Version));
            return null;
        }
        if (info["available"]?.GetValue<bool>() != true || info["failed"]?.GetValue<bool>() == true) return null;

        ui?.Status(L.T("Mise à jour vers la version {0}…", info["latest"]?.ToString() ?? ""), true);
        try
        {
            await Updater.Apply(info, p => ui?.Progress(p), ct);
            return info;
        }
        catch
        {
            // download cut, bad SHA-256: keep the current version, retry next start. "Plus tard": the user knows
            if (ui != null && !ct.IsCancellationRequested) await ui.Failed(L.T("Mise à jour échouée. La version {0} démarre.", Bridge.Version));
            return null;
        }
    }

    static bool CanWrite(string dir)
    {
        try
        {
            var probe = Path.Combine(dir, ".camra-write-test");
            File.WriteAllText(probe, "");
            File.Delete(probe);
            return true;
        }
        catch { return false; }
    }
}

/// <summary>Small start window: "Recherche de mises à jour…", then a progress bar while the new version downloads.</summary>
sealed class Splash : Form
{
    readonly Label _label = new() { AutoSize = false, Dock = DockStyle.Top, Height = 34, TextAlign = ContentAlignment.MiddleLeft, ForeColor = Color.FromArgb(220, 218, 230), Text = L.T("Recherche de mises à jour…") };
    readonly ProgressBar _bar = new() { Dock = DockStyle.Top, Height = 6, Style = ProgressBarStyle.Marquee, MarqueeAnimationSpeed = 25 };
    readonly LinkLabel _later = new() { AutoSize = true, Text = L.T("Plus tard"), Visible = false, LinkColor = Color.FromArgb(160, 140, 230), ActiveLinkColor = Color.White };
    readonly CancellationTokenSource _cts = new();
    public JsonObject? Updated { get; private set; }

    public Splash()
    {
        Text = "CAMRA";
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.CenterScreen;
        ShowInTaskbar = true;
        BackColor = Color.FromArgb(11, 10, 16);
        Size = new Size(420, 132);
        Padding = new Padding(22, 16, 22, 14);
        try { Icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath!); } catch { }
        var title = new Label { Text = "CAMRA", Dock = DockStyle.Top, Height = 34, ForeColor = Color.White, Font = new Font("Segoe UI Semibold", 15f) };
        _label.Font = new Font("Segoe UI", 9.5f);
        _later.Font = new Font("Segoe UI", 9f);
        _later.LinkClicked += (_, _) => { _later.Enabled = false; _label.Text = L.T("Annulation…"); _cts.Cancel(); };
        var bottom = new Panel { Dock = DockStyle.Top, Height = 26 };
        _later.Location = new Point(0, 6);
        bottom.Controls.Add(_later);
        Controls.Add(bottom);
        Controls.Add(_bar);
        Controls.Add(_label);
        Controls.Add(title);
        Shown += async (_, _) =>
        {
            try { Updated = await Launcher.Run(this, _cts.Token); }
            catch { Updated = null; }
            Close();
        };
    }

    public void Status(string text, bool downloading) => Ui(() =>
    {
        _label.Text = text;
        if (downloading) { _bar.Style = ProgressBarStyle.Continuous; _bar.Value = 0; _later.Visible = true; }
    });

    /// <summary>Leaves the time to read why the old version starts.</summary>
    public Task Failed(string text)
    {
        Ui(() => { _label.Text = text; _bar.Visible = _later.Visible = false; });
        return Task.Delay(1800);
    }

    public void Progress(double p) => Ui(() =>
    {
        var v = (int)Math.Clamp(p * 100, 0, 100);
        if (_bar.Value != v) _bar.Value = v;
    });

    void Ui(Action a)
    {
        if (IsDisposed) return;
        if (InvokeRequired) BeginInvoke(a); else a();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _cts.Dispose();
        base.Dispose(disposing);
    }
}
