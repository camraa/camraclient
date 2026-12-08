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
    static readonly HashSet<string> Forward = new() { "turn.start", "turn.end", "msg.delta", "msg.reasoning", "msg.append", "tool.approval", "tool.running", "notice", "session.updated" };
    const int MaxField = 4000; // characters of a tool result / file content sent to the web

    readonly Bridge _bridge;
    readonly Agent _agent;
    readonly ConcurrentQueue<JsonObject> _out = new();
    readonly object _gate = new();
    CancellationTokenSource? _cts;
    string _state = "off";   // off | connecting | online | error
    string _error = "";
    long _lastCommand;
    readonly System.Threading.Timer _watch;

    public RemoteService(Bridge bridge, Agent agent)
    {
        _bridge = bridge;
        _agent = agent;
        Apply();
        // the key can change from several places (sign-in by code, pasted key, sign-out): follow it
        _watch = new System.Threading.Timer(_ => { DefaultOn(); Apply(); }, null, TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(10));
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
        ["device"] = Environment.MachineName,
        ["lastCommand"] = _lastCommand,
    };

    void SetState(string state, string error = "")
    {
        if (_state == state && _error == error) return;
        _state = state; _error = error;
        _bridge.Emit("remote.status", Status());
    }

    /// <summary>Resellers and admins have remote control on by default, as long as they never turned it on or off themselves.</summary>
    void DefaultOn()
    {
        if (!SyncService.RemoteDefault || St.RemoteChoice != "" || St.RemoteEnabled || Store.Instance.ApiKey == "") return;
        St.RemoteEnabled = true;
        St.RemoteChoice = "default";
        Store.Instance.SaveSettings();
        _bridge.Emit("remote.defaulted", Status());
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
        JsonNode? d;
        try { d = data?.DeepClone(); } catch { return; }
        if (d is JsonObject o) Trim(o);
        _out.Enqueue(new JsonObject { ["ev"] = ev, ["data"] = d });
        if (_out.Count > 5000) _out.TryDequeue(out _);
    }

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
            foreach (var k in new[] { "content", "old_string", "new_string" })
                if (a[k] is JsonValue av && av.TryGetValue<string>(out var s) && s.Length > MaxField) a[k] = s[..MaxField] + "\n…";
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

    void Ack(string id, string session, bool ok, string error = "") =>
        _out.Enqueue(new JsonObject { ["ev"] = "notice", ["data"] = new JsonObject { ["sessionId"] = session, ["command"] = id, ["ok"] = ok, ["text"] = error } });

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
                case "send":
                {
                    var text = ((string?)c["text"] ?? "").Trim();
                    if (text == "") return;
                    var s = Store.Instance.GetSession(session);
                    if (s == null)
                    {
                        if (St.RemoteFolder == "" || !Directory.Exists(St.RemoteFolder))
                        {
                            Ack(id, session, false, "Aucun dossier de travail choisi pour le pilotage dans l'application (Réglages → Compte).");
                            return;
                        }
                        s = new Session { Id = session, Model = St.DefaultModel, Mode = "agent", Effort = St.Effort, Cwd = St.RemoteFolder };
                        if ((string?)c["model"] is { Length: > 0 } m) s.Model = m;
                        Store.Instance.ImportSession(s);
                    }
                    _agent.MarkRemote(s.Id);
                    _agent.Send(s, text, null);
                    _bridge.Emit("remote.command", new JsonObject { ["sessionId"] = s.Id, ["type"] = "send", ["title"] = s.Title, ["text"] = text.Length > 120 ? text[..120] + "…" : text });
                    break;
                }
                case "stop":
                    _agent.Stop(session);
                    _bridge.Emit("remote.command", new JsonObject { ["sessionId"] = session, ["type"] = "stop" });
                    break;
                case "approve":
                    var decision = (string?)c["decision"] == "allow" ? "allow" : "deny"; // "always" is only given on this PC
                    _agent.Approve(session, (string?)c["call_id"] ?? "", decision);
                    break;
            }
        }
        catch (Exception ex) { Ack(id, session, false, ex.Message); }
    }
}
