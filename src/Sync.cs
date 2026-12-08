using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace CamraClient;

/// <summary>Local bookkeeping of the conversation sync (kept apart from settings.json so a settings save never clobbers it).</summary>
public sealed class SyncState
{
    public long Rev { get; set; }                                   // server revision cursor already pulled
    public Dictionary<string, long> Synced { get; set; } = new();   // session id -> UpdatedAt known to be on the server
    public List<string> PendingDeletes { get; set; } = new();
    public string Device { get; set; } = Guid.NewGuid().ToString("N")[..12];
    public long LastRun { get; set; }
    public string LastError { get; set; } = "";
    public string Account { get; set; } = "";                       // account id the state belongs to
    public int Remote { get; set; }                                 // conversations stored on the account
}

/// <summary>
/// Synchronises conversations with the customer's camra.fr account so they show up on every device (and on the website).
/// Server = source of truth for the revision order; conflicts are resolved per conversation: the most recent UpdatedAt wins.
/// Endpoints (Bearer = the customer's CAMRA API key): see docs/SITE_INTEGRATION.md §6.
/// </summary>
public sealed class SyncService
{
    const long MaxBytes = 8 * 1024 * 1024;
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(60) };

    readonly Bridge _bridge;
    readonly Func<string, bool> _isRunning;
    readonly SemaphoreSlim _gate = new(1, 1);
    readonly System.Threading.Timer _timer;
    SyncState _st;
    bool _unavailable;   // site answered 404: feature not deployed yet, retry rarely
    DateTime _nextTry = DateTime.MinValue;

    public SyncService(Bridge bridge, Func<string, bool> isRunning)
    {
        _bridge = bridge;
        _isRunning = isRunning;
        _st = LoadState();
        _timer = new System.Threading.Timer(_ => _ = Run(false), null, TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(45));
    }

    static SyncState LoadState()
    {
        try
        {
            var p = Store.Instance.SyncStatePath;
            if (File.Exists(p)) return JsonSerializer.Deserialize<SyncState>(File.ReadAllText(p), Store.Json) ?? new();
        }
        catch { }
        return new SyncState();
    }

    void SaveState()
    {
        try
        {
            var p = Store.Instance.SyncStatePath;
            File.WriteAllText(p + ".tmp", JsonSerializer.Serialize(_st, Store.Json), new UTF8Encoding(false));
            File.Move(p + ".tmp", p, true);
        }
        catch { }
    }

    /// <summary>The camra.fr account is a reseller or admin: remote control is on by default (Remote.cs).</summary>
    public static bool RemoteDefault { get; private set; }

    public bool Active => Store.Instance.Settings.SyncEnabled && Store.Instance.ApiKey != "";

    public JsonObject Status() => new()
    {
        ["enabled"] = Store.Instance.Settings.SyncEnabled,
        ["available"] = Store.Instance.ApiKey != "",
        ["unavailable"] = _unavailable,
        ["lastRun"] = _st.LastRun,
        ["error"] = _st.LastError,
        ["remote"] = _st.Remote,
        ["device"] = _st.Device,
        ["pending"] = PendingCount(),
        ["running"] = _gate.CurrentCount == 0,
    };

    int PendingCount()
    {
        int n = _st.PendingDeletes.Count;
        foreach (var id in Store.Instance.SessionIds())
        {
            var s = Store.Instance.GetSession(id);
            if (s != null && (!_st.Synced.TryGetValue(s.Id, out var v) || v < s.UpdatedAt)) n++;
        }
        return n;
    }

    /// <summary>Called when the user deletes a conversation locally.</summary>
    public void MarkDeleted(string id)
    {
        if (!_st.Synced.ContainsKey(id)) return; // never uploaded
        _st.Synced.Remove(id);
        if (!_st.PendingDeletes.Contains(id)) _st.PendingDeletes.Add(id);
        SaveState();
        _ = Run(false);
    }

    /// <summary>Forget the server state (after logging out / switching account).</summary>
    public void Reset()
    {
        var device = _st.Device;
        _st = new SyncState { Device = device };
        _unavailable = false;
        SaveState();
    }

    // ------------------------------------------------------------------ http
    HttpRequestMessage Req(HttpMethod m, string path, JsonNode? body = null)
    {
        var r = new HttpRequestMessage(m, SiteClient.Site + path);
        r.Headers.UserAgent.ParseAdd("CamraClient/" + Bridge.Version);
        r.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Store.Instance.ApiKey);
        r.Headers.Add("X-Camra-Device", _st.Device);
        if (body != null) r.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        return r;
    }

    async Task<JsonNode?> Send(HttpMethod m, string path, JsonNode? body, CancellationToken ct)
    {
        using var req = Req(m, path, body);
        using var res = await Http.SendAsync(req, ct);
        var text = await res.Content.ReadAsStringAsync(ct);
        JsonNode? json = null;
        try { json = text.Length > 0 ? JsonNode.Parse(text) : null; } catch { }
        if (res.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed && json?["error"] == null)
            throw new SyncUnavailable();
        if (!res.IsSuccessStatusCode)
            throw new ApiException((int)res.StatusCode, json?["error"]?.ToString() ?? json?["message"]?.ToString() ?? $"Erreur {(int)res.StatusCode} du site.");
        return json;
    }

    sealed class SyncUnavailable : Exception { }

    // ------------------------------------------------------------------ run
    public async Task<JsonObject> Run(bool manual)
    {
        if (!Active) return Status();
        if (!manual && _unavailable && DateTime.UtcNow < _nextTry) return Status();
        if (!await _gate.WaitAsync(manual ? 30000 : 0)) return Status();
        int pulled = 0, pushed = 0, deleted = 0;
        try
        {
            _bridge.Emit("sync.status", Status());
            using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(5));
            var ct = cts.Token;

            // 0. account check: a different account => start from scratch (never mix two accounts' conversations)
            var me = await Send(HttpMethod.Get, "/api/app/sync/status", null, ct);
            var account = me?["account"]?.ToString() ?? "";
            RemoteDefault = me?["remote_default"]?.GetValue<bool>() ?? false;
            if (_st.Account != "" && account != "" && _st.Account != account) { var d = _st.Device; _st = new SyncState { Device = d }; }
            _st.Account = account;

            // 1. deletions made here
            foreach (var id in _st.PendingDeletes.ToList())
            {
                await Send(HttpMethod.Delete, "/api/app/sync/sessions/" + Uri.EscapeDataString(id), null, ct);
                _st.PendingDeletes.Remove(id);
                deleted++;
            }

            // 2. pull everything that changed on the server since our cursor
            var changed = new List<string>();
            while (true)
            {
                var page = await Send(HttpMethod.Get, $"/api/app/sync/changes?since={_st.Rev}&limit=200", null, ct);
                var items = page?["items"]?.AsArray() ?? new JsonArray();
                foreach (var it in items)
                {
                    if (it == null) continue;
                    var id = it["id"]?.ToString() ?? "";
                    if (id == "" || id.Any(c => !char.IsLetterOrDigit(c))) continue;
                    var upd = it["updated_at"]?.GetValue<long>() ?? 0;
                    var del = it["deleted"]?.GetValue<bool>() ?? false;
                    var local = Store.Instance.GetSession(id);
                    if (_isRunning(id)) continue; // will be reconciled on a later pass
                    if (del)
                    {
                        if (local != null && local.UpdatedAt <= upd)
                        {
                            Store.Instance.DeleteSession(id);
                            _bridge.Emit("session.removed", new JsonObject { ["id"] = id });
                            pulled++;
                        }
                        _st.Synced.Remove(id);
                        continue;
                    }
                    if (local != null && local.UpdatedAt >= upd) { if (local.UpdatedAt == upd) _st.Synced[id] = upd; continue; }
                    var full = await Send(HttpMethod.Get, "/api/app/sync/sessions/" + Uri.EscapeDataString(id), null, ct);
                    var data = full?["data"];
                    if (data == null) continue;
                    var s = data.Deserialize<Session>(Store.Json);
                    if (s == null) continue;
                    s.Id = id;
                    s.SyncAccount = account;
                    s.UpdatedAt = full?["updated_at"]?.GetValue<long>() ?? upd;
                    Localize(s, local);
                    Store.Instance.ImportSession(s);
                    _st.Synced[id] = s.UpdatedAt;
                    changed.Add(id);
                    pulled++;
                }
                var rev = page?["rev"]?.GetValue<long>() ?? _st.Rev;
                _st.Rev = Math.Max(_st.Rev, rev);
                _st.Remote = page?["total"]?.GetValue<int>() ?? _st.Remote;
                SaveState();
                if (!(page?["more"]?.GetValue<bool>() ?? false) || items.Count == 0) break;
            }
            foreach (var id in changed)
                if (Store.Instance.GetSession(id) is { } s) _bridge.Emit("session.updated", Store.Summary(s));

            // 3. push conversations changed here (not while the agent is still writing them)
            foreach (var id in Store.Instance.SessionIds())
            {
                var s = Store.Instance.GetSession(id);
                if (s == null || _isRunning(s.Id) || s.Messages.Count == 0) continue;
                // never upload a conversation that belongs to another camra account used on this PC before
                if (s.SyncAccount != "" && account != "" && s.SyncAccount != account) continue;
                if (_st.Synced.TryGetValue(s.Id, out var known) && known >= s.UpdatedAt) continue;
                if (s.SyncAccount == "" && account != "") { s.SyncAccount = account; Store.Instance.ImportSession(s); }
                JsonNode data;
                lock (s) data = JsonSerializer.SerializeToNode(s, Store.Json)!;
                Portable(data.AsObject());
                var body = new JsonObject
                {
                    ["updated_at"] = s.UpdatedAt,
                    ["title"] = s.Title,
                    ["model"] = s.Model,
                    ["device"] = Environment.MachineName,
                    ["data"] = data,
                };
                if (Encoding.UTF8.GetByteCount(body.ToJsonString()) > MaxBytes) StripImages(data);
                if (Encoding.UTF8.GetByteCount(body.ToJsonString()) > MaxBytes) continue; // too big even without images
                var r = await Send(HttpMethod.Put, "/api/app/sync/sessions/" + Uri.EscapeDataString(s.Id), body, ct);
                _st.Synced[s.Id] = s.UpdatedAt;
                if (r?["rev"] is JsonNode rv && rv.GetValue<long>() == _st.Rev + 1) _st.Rev = rv.GetValue<long>(); // our own write: skip it on next pull
                pushed++;
                SaveState();
            }

            if (pushed > 0 || deleted > 0)
                _st.Remote = (await Send(HttpMethod.Get, "/api/app/sync/status", null, ct))?["total"]?.GetValue<int>() ?? _st.Remote;
            _st.LastRun = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            _st.LastError = "";
            _unavailable = false;
        }
        catch (SyncUnavailable)
        {
            _unavailable = true;
            _nextTry = DateTime.UtcNow.AddMinutes(30);
            _st.LastError = "La synchronisation n'est pas encore disponible sur camra.fr.";
        }
        catch (ApiException ex) when (ex.Status == 401)
        {
            _st.LastError = "Clé refusée par camra.fr : reconnecte-toi.";
        }
        catch (Exception ex)
        {
            _st.LastError = ex is OperationCanceledException ? "Délai dépassé." : ex.Message;
        }
        finally
        {
            SaveState();
            _gate.Release();
        }
        var st = Status();
        st["pulled"] = pulled; st["pushed"] = pushed; st["deleted"] = deleted;
        _bridge.Emit("sync.status", st.DeepClone());
        return st;
    }

    /// <summary>Device-specific fields are not meaningful elsewhere.</summary>
    static void Portable(JsonObject d)
    {
        d["autoApprove"] = false;
        d["prepSummary"] = "";
        d["prepUpTo"] = 0;
        d["prepBase"] = -1;
    }

    /// <summary>Adapts a session received from another device to this PC.</summary>
    static void Localize(Session s, Session? local)
    {
        if (local != null)
        {
            // keep this PC's folder/worktree when the conversation already existed here
            s.Cwd = local.Cwd; s.Worktree = local.Worktree; s.WorktreeBranch = local.WorktreeBranch; s.WorktreeRoot = local.WorktreeRoot;
            s.TaskId = local.TaskId;
            // "unread" is per device: only new messages make it unread here
            s.Unread = local.Unread || s.Messages.Count > local.Messages.Count;
        }
        else
        {
            if (s.Cwd != "" && !Directory.Exists(s.Cwd)) s.Cwd = "";
            s.Worktree = s.WorktreeBranch = s.WorktreeRoot = s.TaskId = "";
            s.Unread = true;
        }
        s.AutoApprove = false;
    }

    /// <summary>Replaces inline base64 images by a placeholder to fit the upload limit.</summary>
    static void StripImages(JsonNode n)
    {
        switch (n)
        {
            case JsonObject o:
                foreach (var k in o.Select(kv => kv.Key).ToList())
                {
                    var v = o[k];
                    if (v is JsonValue jv && jv.TryGetValue<string>(out var str) && str.StartsWith("data:image/") && str.Length > 4096)
                        o[k] = "data:image/svg+xml;base64,PHN2ZyB4bWxucz0naHR0cDovL3d3dy53My5vcmcvMjAwMC9zdmcnLz4=";
                    else if (v != null) StripImages(v);
                }
                break;
            case JsonArray a:
                foreach (var x in a) if (x != null) StripImages(x);
                break;
        }
    }
}
