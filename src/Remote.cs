using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;

namespace CamraClient;

/// <summary>
/// "Pilotage depuis camra.fr" : drives this app from camra.fr/app/ (the customer's phone or another computer).
/// Off by default. When on, the app keeps one outgoing long-poll open to camra.fr (nothing listens on this PC),
/// runs the messages typed on the web in this PC's agent, and sends the live events back (answer text, tool requests,
/// end of turn). Writes and commands asked from the web always wait for an explicit "allow", on the web or here.
/// New conversations started from the web only work in <see cref="Settings.RemoteFolder"/>.
/// The site refuses the connection unless the camra.fr account has two-factor sign-in on.
/// </summary>
public sealed class RemoteService
{
    static readonly HttpClient Http = new() { Timeout = Timeout.InfiniteTimeSpan };
    static readonly HashSet<string> Forward = new() { "turn.start", "turn.end", "msg.delta", "msg.reasoning", "msg.append", "tool.approval", "tool.question", "tool.running", "notice", "session.updated" };
    const int MaxField = 4000; // characters of a tool result / file content sent to the web

    readonly Bridge _bridge;
    readonly Agent _agent;
    readonly RemoteCalls _calls;
    readonly ConcurrentQueue<JsonObject> _out = new();
    readonly object _gate = new();
    CancellationTokenSource? _cts;
    string _state = "off";   // off | connecting | online | error
    string _error = "";
    long _lastCommand;
    readonly System.Threading.Timer _watch;

    public RemoteService(Bridge bridge, Agent agent, Scheduler scheduler)
    {
        _bridge = bridge;
        _agent = agent;
        _calls = new RemoteCalls(agent, scheduler, bridge);
        Apply();
        // the key can change from several places (sign-in by code, pasted key, sign-out): follow it
        _watch = new System.Threading.Timer(_ => Apply(), null, TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(10));
    }

    static Settings St => Store.Instance.Settings;
    public bool Wanted => St.RemoteEnabled && Store.Instance.ApiKey != "";

    public static string DeviceId
    {
        get
        {
            if (St.RemoteDeviceId is { Length: >= 6 } id) return id;
            St.RemoteDeviceId = "pc-" + Guid.NewGuid().ToString("N")[..16];
            Store.Instance.SaveSettings();
            return St.RemoteDeviceId;
        }
    }

    public JsonObject Status() => new()
    {
        ["enabled"] = St.RemoteEnabled,
        ["available"] = Store.Instance.ApiKey != "",
        ["state"] = _state,
        ["error"] = _error,
        ["folder"] = St.RemoteFolder,
        ["terminal"] = St.RemoteTerminal,
        ["device"] = Environment.MachineName,
        ["lastCommand"] = _lastCommand,
    };

    void SetState(string state, string error = "")
    {
        if (_state == state && _error == error) return;
        _state = state; _error = error;
        _bridge.Emit("remote.status", Status());
    }

    /// <summary>Starts or stops the connection to match the settings (called after settings or key changes).</summary>
    public void Apply()
    {
        lock (_gate)
        {
            if (Wanted && _cts == null)
            {
                _cts = new CancellationTokenSource();
                var ct = _cts.Token;
                SetState("connecting");
                _ = Task.Run(() => PollLoop(ct));
                _ = Task.Run(() => PushLoop(ct));
            }
            else if (!Wanted && _cts != null)
            {
                _cts.Cancel();
                _cts = null;
                while (_out.TryDequeue(out _)) { }
                SetState("off");
            }
        }
    }

    /// <summary>Every event the UI gets; the interesting ones also go to the web while connected.</summary>
    public void OnEmit(string ev, JsonNode? data)
    {
        if (_cts == null || _state != "online" || !Forward.Contains(ev)) return;
        if (!Forwarded(data)) return;
        JsonNode? d;
        try { d = data?.DeepClone(); } catch { return; }
        if (d is JsonObject o) Trim(o);
        _out.Enqueue(new JsonObject { ["ev"] = ev, ["data"] = d });
        if (_out.Count > 5000) _out.TryDequeue(out _);
    }

    /// <summary>Only the conversations that the web may open: the others stay on this PC.</summary>
    internal static bool Forwarded(JsonNode? data) =>
        ((string?)data?["sessionId"] ?? (string?)data?["id"]) is { } id && Store.Instance.GetSession(id) is { } s && RemoteCalls.Visible(s.Mode, s.Cwd);

    /// <summary>Keeps the web view light: long tool results and file contents are cut.</summary>
    public static void Trim(JsonObject o)
    {
        if (o["message"] is JsonObject m)
        {
            if (m["content"] is JsonValue v && v.TryGetValue<string>(out var s) && s.Length > MaxField && (string?)m["role"] == "tool")
                m["content"] = s[..MaxField] + "\n…";
            if (m["content"] is JsonArray parts) // images: only the text parts
                m["content"] = string.Join("\n", parts.OfType<JsonObject>().Where(p => (string?)p["type"] == "text").Select(p => (string?)p["text"] ?? ""));
        }
        if (o["args"] is JsonObject a)
            foreach (var k in new[] { "content", "old_string", "new_string", "command" })
                if (a[k] is JsonValue av && av.TryGetValue<string>(out var s) && s.Length > MaxField)
                {
                    a[k] = s[..MaxField] + "\n…";
                    o["truncated"] = true; // the web cannot show all of it: it only lets the PC answer this request
                }
    }

    HttpRequestMessage Req(string path, JsonObject body)
    {
        var r = new HttpRequestMessage(HttpMethod.Post, SiteClient.Site + path)
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        r.Headers.UserAgent.ParseAdd("CamraClient/" + Bridge.Version);
        r.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Store.Instance.ApiKey);
        return r;
    }

    async Task PollLoop(CancellationToken ct)
    {
        var delay = 2000;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var body = new JsonObject
                {
                    ["device"] = DeviceId,
                    ["name"] = Environment.MachineName,
                    ["version"] = Bridge.Version,
                    ["folder"] = St.RemoteFolder,
                };
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromSeconds(40));
                using var res = await Http.SendAsync(Req("/api/app/remote/poll", body), cts.Token);
                var text = await res.Content.ReadAsStringAsync(cts.Token);
                JsonNode? json = null;
                try { json = text.Length > 0 ? JsonNode.Parse(text) : null; } catch { }
                if (!res.IsSuccessStatusCode)
                {
                    var code = json?["error"]?.ToString() ?? "";
                    var msg = code switch
                    {
                        "ERR_REMOTE_2FA" => "Active la double authentification (2FA) sur camra.fr → Sécurité pour piloter ce PC depuis le web.",
                        "ERR_WEB_LOCKED" => "Réservé aux comptes ayant dépensé au moins 50 € sur camra.fr.",
                        _ when res.StatusCode == HttpStatusCode.Unauthorized => "Clé refusée par camra.fr : reconnecte-toi.",
                        _ when res.StatusCode == HttpStatusCode.NotFound => "Le pilotage n'est pas encore disponible sur camra.fr.",
                        _ => code != "" ? code : $"Erreur {(int)res.StatusCode} du site.",
                    };
                    SetState("error", msg);
                    await Task.Delay(res.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound or HttpStatusCode.Unauthorized ? 60000 : delay, ct);
                    delay = Math.Min(delay * 2, 60000);
                    continue;
                }
                delay = 2000;
                SetState("online");
                foreach (var c in json?["commands"]?.AsArray() ?? new JsonArray())
                    if (c is JsonObject cmd) Handle(cmd);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch (Exception ex)
            {
                SetState("error", ex is OperationCanceledException ? "camra.fr ne répond pas." : "Pas de connexion à camra.fr.");
                try { await Task.Delay(delay, ct); } catch { return; }
                delay = Math.Min(delay * 2, 60000);
            }
        }
    }

    async Task PushLoop(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try { await Task.Delay(400, ct); } catch { return; }
            if (_out.IsEmpty || _state != "online") continue;
            var batch = new JsonArray();
            while (batch.Count < 400 && _out.TryDequeue(out var e)) batch.Add(e);
            Merge(batch);
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromSeconds(20));
                using var res = await Http.SendAsync(Req("/api/app/remote/events", new JsonObject { ["device"] = DeviceId, ["events"] = batch }), cts.Token);
            }
            catch { /* the web view misses these; the conversation itself is saved here and synced */ }
        }
    }

    /// <summary>Consecutive text deltas of one session become one event (fewer requests, same text).</summary>
    public static void Merge(JsonArray batch)
    {
        for (int i = batch.Count - 1; i > 0; i--)
        {
            if (batch[i] is not JsonObject b || batch[i - 1] is not JsonObject a) continue;
            var ev = (string?)b["ev"];
            if (ev is not ("msg.delta" or "msg.reasoning") || (string?)a["ev"] != ev) continue;
            if ((string?)a["data"]?["sessionId"] != (string?)b["data"]?["sessionId"]) continue;
            a["data"]!["text"] = ((string?)a["data"]?["text"] ?? "") + ((string?)b["data"]?["text"] ?? "");
            batch.RemoveAt(i);
        }
    }

    /// <summary>Why this folder cannot be driven from the web (null = fine): it must exist and not be a whole drive, the user folder or a system folder.</summary>
    public static string? FolderProblem(string folder)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
            return "Aucun dossier de travail choisi pour le pilotage dans l'application (Réglages → Compte).";
        string full;
        try { full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)); } catch { return "Dossier de pilotage invalide."; }
        var cmp = StringComparer.OrdinalIgnoreCase;
        if (Path.GetPathRoot(full) is { } root && cmp.Equals(Path.TrimEndingDirectorySeparator(root), full))
            return "Le dossier de pilotage ne peut pas être un disque entier : choisis un dossier de projet dans l'application.";
        foreach (var sf in new[] { Environment.SpecialFolder.UserProfile, Environment.SpecialFolder.Windows, Environment.SpecialFolder.ProgramFiles,
                     Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.ApplicationData, Environment.SpecialFolder.LocalApplicationData,
                     Environment.SpecialFolder.CommonApplicationData, Environment.SpecialFolder.MyDocuments, Environment.SpecialFolder.Desktop })
        {
            var p = Environment.GetFolderPath(sf);
            if (p != "" && Covers(full, p))
                return "Le dossier de pilotage ne peut pas être ton dossier utilisateur, Documents, Bureau, un dossier système ou un dossier qui les contient : choisis un dossier de projet dans l'application.";
        }
        var data = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Store.Instance.DataDir));
        if (Covers(full, data) || Covers(data, full))
            return "Le dossier de pilotage ne peut pas contenir les données de CAMRA Client : choisis un autre dossier.";
        return null;
    }

    /// <summary><paramref name="folder"/> is <paramref name="path"/> or one of its parents.</summary>
    static bool Covers(string folder, string path)
    {
        folder = Path.TrimEndingDirectorySeparator(folder);
        path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        return path.Equals(folder, StringComparison.OrdinalIgnoreCase) || path.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The folder is the remote-control folder or inside it (links and junctions refused).</summary>
    public static bool Inside(string root, string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        try { Tools.Confine(root, path); return true; } catch { return false; }
    }

    void Ack(string id, string session, bool ok, string error = "") =>
        _out.Enqueue(new JsonObject { ["ev"] = "notice", ["data"] = new JsonObject { ["sessionId"] = session, ["command"] = id, ["ok"] = ok, ["text"] = error } });

    /// <summary>The answer to a call goes back on its own (it can be big, and a page is waiting for it).</summary>
    async Task Reply(string id, JsonObject result)
    {
        result["command"] = id;
        for (var i = 0; i < 2; i++)
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                var body = new JsonObject { ["device"] = DeviceId, ["events"] = new JsonArray(new JsonObject { ["ev"] = "remote.result", ["data"] = result.DeepClone() }) };
                using var res = await Http.SendAsync(Req("/api/app/remote/events", body), cts.Token);
                if (res.StatusCode != HttpStatusCode.RequestEntityTooLarge) return;
                result = new JsonObject { ["command"] = id, ["ok"] = false, ["error"] = "Réponse trop volumineuse : regarde-la sur le PC." };
            }
            catch { /* one more try; the page says that the PC did not answer */ }
    }

    async Task Call(string id, string method, JsonObject p)
    {
        // shown on this PC: what the web changes or runs here
        if (method is "changes.revert" or "git.commit" or "git.branch" or "proc.kill" or "tasks.run" or "tasks.toggle" or "shell.run" or "update.install")
            _bridge.Emit("remote.command", new JsonObject { ["type"] = "call", ["method"] = method, ["text"] = method == "shell.run" ? p["command"]?.ToString() ?? "" : method });
        JsonObject r;
        try { r = new JsonObject { ["ok"] = true, ["data"] = await _calls.Run(method, p) }; }
        catch (Exception ex) { r = new JsonObject { ["ok"] = false, ["error"] = ex.Message }; }
        await Reply(id, r);
    }

    /// <summary>Photos sent from the web: at most 3 images, embedded in the message (never an address to load).</summary>
    public static JsonArray? Images(JsonNode? n)
    {
        if (n is not JsonArray { Count: > 0 } a) return null;
        if (a.Count > 3 || a.Any(x => x is not JsonValue v || !v.TryGetValue<string>(out var u) || u.Length > 2_000_000
                || !new[] { "data:image/png;base64,", "data:image/jpeg;base64,", "data:image/webp;base64," }.Any(u.StartsWith)))
            throw new Exception("Image refusée.");
        return (JsonArray)a.DeepClone();
    }

    void Handle(JsonObject c)
    {
        var type = (string?)c["type"] ?? "";
        var id = (string?)c["id"] ?? "";
        var session = (string?)c["session"] ?? "";
        if (session == "" || session.Any(ch => !char.IsLetterOrDigit(ch)) || session.Length > 32) return;
        _lastCommand = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        try
        {
            switch (type)
            {
                case "call":
                    _ = Task.Run(() => Call(id, (string?)c["method"] ?? "", c["params"] as JsonObject ?? new JsonObject()));
                    break;
                case "send":
                {
                    var text = ((string?)c["text"] ?? "").Trim();
                    if (text == "") return;
                    if (FolderProblem(St.RemoteFolder) is { } problem) { Ack(id, session, false, problem); return; }
                    var images = Images(c["images"]);
                    var s = Store.Instance.GetSession(session);
                    if (s == null)
                    {
                        s = new Session { Id = session, Model = St.DefaultModel, Mode = "agent", Effort = St.Effort, Cwd = St.RemoteFolder };
                        if ((string?)c["model"] is { Length: > 0 } m) s.Model = Store.Sold(m);
                        if ((string?)c["mode"] is "agent" or "plan" or "chat") s.Mode = (string)c["mode"]!;
                        if ((string?)c["effort"] is "default" or "low" or "medium" or "high") s.Effort = (string)c["effort"]!;
                        Store.Instance.ImportSession(s);
                    }
                    else if (s.Mode != "chat" && !Inside(St.RemoteFolder, s.Cwd))
                    {
                        // conversations of this PC (or synced from elsewhere) that work in another folder stay on this PC
                        Ack(id, session, false, "Cette conversation travaille hors du dossier de pilotage : continue-la sur le PC, ou commence une nouvelle conversation.");
                        return;
                    }
                    _agent.Send(s, text, images, remote: true);
                    _bridge.Emit("remote.command", new JsonObject { ["sessionId"] = s.Id, ["type"] = "send", ["title"] = s.Title, ["text"] = text.Length > 120 ? text[..120] + "…" : text });
                    break;
                }
                case "stop":
                    _agent.Stop(session);
                    _bridge.Emit("remote.command", new JsonObject { ["sessionId"] = session, ["type"] = "stop" });
                    break;
                case "approve":
                    if (!_agent.IsRemote(session)) return; // only the turns asked from camra.fr can be answered from it
                    var decision = (string?)c["decision"] == "allow" ? "allow" : "deny"; // "always" is only given on this PC
                    _agent.Approve(session, (string?)c["call_id"] ?? "", decision);
                    break;
                case "answer":
                    if (!_agent.IsRemote(session)) return;
                    _agent.Answer(session, (string?)c["call_id"] ?? "", c["answers"]?.DeepClone() as JsonArray);
                    break;
            }
        }
        catch (Exception ex) { Ack(id, session, false, ex.Message); }
    }
}
