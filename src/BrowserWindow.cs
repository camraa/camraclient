using System.Text.Json.Nodes;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace CamraClient;

/// <summary>
/// The window of the agent's browser (rules: Browser.cs). A WebView2 with its own profile (%APPDATA%\CamraClient\browser): it shares nothing with
/// the user's Edge or Chrome, nor with the interface of the app. The user sees everything, can sign in by hand, and stops the agent from here.
/// The members of <see cref="IBrowserPage"/> can be called from any thread.
/// </summary>
public sealed class BrowserWindow : Form, IBrowserPage
{
    static readonly Color Dark = Color.FromArgb(11, 10, 16), Field = Color.FromArgb(28, 26, 38), Light = Color.FromArgb(232, 230, 240);
    readonly WebView2 _web = new() { Dock = DockStyle.Fill };
    readonly TextBox _address = new() { BorderStyle = BorderStyle.FixedSingle, BackColor = Field, ForeColor = Light, Dock = DockStyle.Fill, Margin = new(4, 7, 4, 4) };
    readonly Label _state = new() { AutoSize = true, ForeColor = Light, Anchor = AnchorStyles.Left, Margin = new(8, 0, 8, 0) };
    readonly Button _stop;
    readonly Action<string> _stopAgent;
    readonly List<string> _notes = new();
    readonly HashSet<string> _refused = new(); // during the last action of the agent
    string _session = "";
    Func<string, bool>? _may;   // set while the agent acts
    volatile bool _loading;
    volatile string _url = "";

    /// <summary>For the tests only: gives made-up names to a local site.</summary>
    internal static string TestArguments = "";
    static string Folder => Path.Combine(Store.Instance.DataDir, "browser");

    BrowserWindow(Action<string> stopAgent)
    {
        _stopAgent = stopAgent;
        Text = "CAMRA — " + L.T("Navigateur de l'agent");
        BackColor = Dark;
        Size = new Size(1180, 820);
        MinimumSize = new Size(560, 400);
        StartPosition = FormStartPosition.CenterScreen;
        try { Icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath!); } catch { }

        Button Bar(string text, string tip, Action click)
        {
            var b = new Button { Text = text, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, FlatStyle = FlatStyle.Flat, ForeColor = Light, BackColor = Field, Margin = new(4), AccessibleName = tip };
            b.FlatAppearance.BorderSize = 0;
            b.Click += (_, _) => click();
            return b;
        }
        var bar = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 5, RowCount = 1, BackColor = Dark, Padding = new(4) };
        foreach (var auto in new[] { true, true, false, true, true }) bar.ColumnStyles.Add(auto ? new ColumnStyle(SizeType.AutoSize) : new ColumnStyle(SizeType.Percent, 100));
        bar.Controls.Add(Bar("←", L.T("Page précédente"), () => { if (_web.CoreWebView2?.CanGoBack == true) _web.CoreWebView2.GoBack(); }));
        bar.Controls.Add(Bar("⟳", L.T("Recharger"), () => _web.CoreWebView2?.Reload()));
        bar.Controls.Add(_address);
        bar.Controls.Add(_state);
        bar.Controls.Add(_stop = Bar(L.T("Arrêter l'agent"), L.T("Arrêter l'agent"), () => _stopAgent(_session)));
        _stop.BackColor = Color.FromArgb(150, 40, 60);
        _stop.Visible = false;
        _address.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Enter) return;
            e.SuppressKeyPress = true;
            if (Browser.Check(_address.Text).Uri is { } u) _web.CoreWebView2?.Navigate(u.AbsoluteUri);
        };
        Controls.Add(_web);
        Controls.Add(bar);
        ShowState();
    }

    protected override bool ShowWithoutActivation => true; // it opens while the user may be typing elsewhere

    /// <summary>Called on the interface thread.</summary>
    public static async Task<BrowserWindow> Open(Action<string> stopAgent)
    {
        var w = new BrowserWindow(stopAgent);
        try
        {
            w.Show();
            await w._web.EnsureCoreWebView2Async(await CoreWebView2Environment.CreateAsync(null, Folder, new CoreWebView2EnvironmentOptions(TestArguments)));
            w.Setup(w._web.CoreWebView2);
            await w.GuardRequests(w._web.CoreWebView2);
            return w;
        }
        catch { w.Dispose(); throw; }
    }

    void Setup(CoreWebView2 core)
    {
        var st = core.Settings;
        st.AreHostObjectsAllowed = false;
        st.IsWebMessageEnabled = false;
        st.AreDefaultScriptDialogsEnabled = false;
        st.IsPasswordAutosaveEnabled = false;
        st.IsGeneralAutofillEnabled = false;
        core.SourceChanged += (_, _) => { _url = core.Source; if (!_address.Focused) _address.Text = _url == "about:blank" ? "" : _url; };
        core.NavigationStarting += (_, a) =>
        {
            _loading = true;
            var allowed = _may != null ? _may(a.Uri) : a.Uri == "about:blank" || Browser.Check(a.Uri).Uri != null;
            if (allowed) { if (_may == null) _refused.Remove(a.Uri); return; } // the user may go where the agent may not
            a.Cancel = true;
            _loading = false;
            Refuse(a.Uri);
        };
        core.NavigationCompleted += (_, a) =>
        {
            _loading = false;
            if (!a.IsSuccess && a.HttpStatusCode == 0 && _may != null && a.WebErrorStatus is not (CoreWebView2WebErrorStatus.OperationCanceled or CoreWebView2WebErrorStatus.ConnectionAborted))
                _notes.Add("la page n'a pas pu s'ouvrir : " + a.WebErrorStatus);
        };
        core.NewWindowRequested += (_, a) =>
        {
            if (_may == null && a.IsUserInitiated) return; // the user signs in by hand: "Continue with…" needs its real pop-up
            a.Handled = true;
            if (_may != null) core.Navigate(a.Uri);
        };
        core.PermissionRequested += (_, a) => { a.State = CoreWebView2PermissionState.Deny; a.Handled = true; };
        core.DownloadStarting += (_, a) => { a.Cancel = true; a.Handled = true; Note("téléchargement bloqué : l'utilisateur doit le faire dans son navigateur habituel"); };
        core.LaunchingExternalUriScheme += (_, a) => { a.Cancel = true; Note("la page voulait ouvrir une application : refusé"); };
        core.ScriptDialogOpening += (_, a) =>
        {
            if (a.Kind == CoreWebView2ScriptDialogKind.Beforeunload) { a.Accept(); return; }
            var text = a.Message.Length > 500 ? a.Message[..500] + "…" : a.Message;
            if (_may != null)
            {
                Note(a.Kind == CoreWebView2ScriptDialogKind.Alert ? $"message de la page : « {text} »" : $"la page a demandé une confirmation, refusée : « {text} ». Pour accepter, l'utilisateur doit faire ce clic lui-même dans la fenêtre");
                return;
            }
            var wait = a.GetDeferral();
            BeginInvoke(() =>
            {
                using (wait)
                    if (MessageBox.Show(this, text, Browser.HostOf(a.Uri), a.Kind == CoreWebView2ScriptDialogKind.Alert ? MessageBoxButtons.OK : MessageBoxButtons.OKCancel) == DialogResult.OK) a.Accept();
            });
        };
        core.ProcessFailed += (_, a) => { if (a.ProcessFailedKind == CoreWebView2ProcessFailedKind.BrowserProcessExited) BeginInvoke(Dispose); };
    }

    /// <summary>
    /// Cancelling a navigation is not enough: its request may already be on the way, with whatever its address carries. So the main page's
    /// requests, redirections included, wait for our answer before anything leaves the PC.
    /// </summary>
    async Task GuardRequests(CoreWebView2 core)
    {
        var tree = JsonNode.Parse(await core.CallDevToolsProtocolMethodAsync("Page.getFrameTree", "{}"));
        var main = tree!["frameTree"]!["frame"]!["id"]!.ToString();
        core.GetDevToolsProtocolEventReceiver("Fetch.requestPaused").DevToolsProtocolEventReceived += async (_, e) =>
        {
            var q = JsonNode.Parse(e.ParameterObjectAsJson)!;
            var url = q["request"]!["url"]!.ToString();
            var refused = q["frameId"]?.ToString() == main && (_refused.Contains(url) || (_may != null && !_may(url)));
            if (refused) { _loading = false; Refuse(url); }
            var answer = new JsonObject { ["requestId"] = q["requestId"]!.ToString() };
            if (refused) answer["errorReason"] = "Aborted";
            try { await core.CallDevToolsProtocolMethodAsync(refused ? "Fetch.failRequest" : "Fetch.continueRequest", answer.ToJsonString()); }
            catch { } // the page went away meanwhile
        };
        await core.CallDevToolsProtocolMethodAsync("Fetch.enable", """{"patterns":[{"resourceType":"Document"}]}""");
    }

    /// <summary>Tells the agent once about an address it may not reach.</summary>
    void Refuse(string url)
    {
        if (_may == null || !_refused.Add(url)) return;
        _notes.Add(Browser.HostOf(url) == "" ? "adresse refusée : seules les pages http et https sont ouvertes"
            : $"la page mène à un autre site, pas encore autorisé : {(url.Length > 1000 ? url[..1000] + "…" : url)} — si c'est utile à la demande de l'utilisateur, browser_open lui demandera son accord");
    }

    void Note(string text) { if (_may != null) _notes.Add(text); }

    void ShowState()
    {
        _state.Text = L.T(_session != "" ? "L'agent se sert de cette page" : "Prêt");
        _stop.Visible = _session != "";
    }

    /// <summary>The conversation's answer is over: the window stays, without the agent.</summary>
    public void Release(string sessionId)
    {
        if (!IsDisposed) BeginInvoke(() => { if (_session == sessionId) { _session = ""; ShowState(); } });
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        base.OnFormClosing(e);
        if (e.CloseReason == CloseReason.UserClosing && _session != "") _stopAgent(_session); // closing it means "stop"
    }

    /// <summary>Signs out everywhere: cookies, history, storage. Called on the interface thread.</summary>
    public static async Task Clear(BrowserWindow? open)
    {
        if (open is { IsDisposed: false })
        {
            await open._web.CoreWebView2.Profile.ClearBrowsingDataAsync();
            open._web.CoreWebView2.Navigate("about:blank");
            return;
        }
        for (var i = 0; Directory.Exists(Folder); i++) // its processes take a moment to end after the window closed
            try { Directory.Delete(Folder, true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && i < 15) { await Task.Delay(300); }
    }

    // ------------------------------------------------------------------ IBrowserPage

    Task<T> Ui<T>(Func<Task<T>> f)
    {
        if (IsDisposed) throw new Exception("la fenêtre a été fermée.");
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        EventHandler gone = (_, _) => tcs.TrySetException(new Exception("la fenêtre a été fermée."));
        BeginInvoke(async () =>
        {
            Disposed += gone;
            try { tcs.TrySetResult(await f()); }
            catch (Exception ex) { tcs.TrySetException(ex); }
            finally { Disposed -= gone; }
        });
        return tcs.Task;
    }

    string IBrowserPage.Url => _url == "about:blank" ? "" : _url;

    Task<JsonNode?> IBrowserPage.Cdp(string method, JsonObject? args) =>
        Ui(async () => JsonNode.Parse(await _web.CoreWebView2.CallDevToolsProtocolMethodAsync(method, args?.ToJsonString() ?? "{}")));

    Task IBrowserPage.Begin(string sessionId, Func<string, bool> may) => Ui(() =>
    {
        _session = sessionId;
        _may = may;
        _notes.Clear();
        _refused.Clear();
        ShowState();
        if (!Visible) Show();
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal; // a minimized page stops drawing and cannot be clicked
        return Task.FromResult(true);
    });

    Task IBrowserPage.Go(string url) => Ui(() => { _loading = true; _web.CoreWebView2.Navigate(url); return Task.FromResult(true); });

    async Task IBrowserPage.Settle(CancellationToken ct)
    {
        var end = DateTime.UtcNow.AddSeconds(20);
        for (var calm = 0; calm < 6 && DateTime.UtcNow < end; calm = _loading ? 0 : calm + 1) await Task.Delay(100, ct);
    }

    Task<List<string>> IBrowserPage.End()
    {
        if (IsDisposed) return Task.FromResult(new List<string>());
        return Ui(() => { _may = null; return Task.FromResult(_notes.ToList()); });
    }
}
