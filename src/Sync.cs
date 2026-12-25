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
    public Dictionary<string, long> Stamps { get; set; } = new();   // session id -> file time when last found in sync (skip unchanged files without reading them)
}

/// <summary>
/// Synchronises conversations with the customer's camra.fr account so they show up on every device (and on the website).
/// Server = source of truth for the revision order; conflicts are resolved per conversation: the most recent UpdatedAt wins.
/// Endpoints (Bearer = the customer's CAMRA API key): see docs/SITE_INTEGRATION.md §6.
/// </summary>
public sealed class SyncService
{
    const long MaxBytes = 8 * 1024 * 1024;
    static readonly HttpClient Http = new(Net.Handler()) { Timeout = TimeSpan.FromSeconds(60) };

    readonly Action<string, JsonNode?> _emit;   // Bridge.Emit (events for the interface)
    readonly Func<string, bool> _isRunning;
    readonly SemaphoreSlim _gate = new(1, 1);
    readonly System.Threading.Timer _timer;
    SyncState _st;
    bool _unavailable;   // site answered 404: feature not deployed yet, retry rarely
    DateTime _nextTry = DateTime.MinValue;
    DateTime _pushPausedUntil = DateTime.MinValue; // account storage full (413): stop re-sending until a manual sync or 1 h later
    string _pausedError = "";

    /// <param name="autoRun">false in tests: no timer, passes only run when asked.</param>
    public SyncService(Action<string, JsonNode?> emit, Func<string, bool> isRunning, bool autoRun = true)
    {
        _emit = emit;
        _isRunning = isRunning;
        _st = LoadState();
        _timer = new System.Threading.Timer(_ => _ = Run(false), null, autoRun ? TimeSpan.FromSeconds(4) : Timeout.InfiniteTimeSpan, autoRun ? TimeSpan.FromSeconds(45) : Timeout.InfiniteTimeSpan);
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

    /// <summary>Conversations whose file changed since the last sync (by file time: nothing is read or kept in memory).</summary>
    int PendingCount()
    {
        int n = _st.PendingDeletes.Count;
        foreach (var id in Store.Instance.SessionIds())
            if (!_st.Stamps.TryGetValue(id, out var t) || t != Store.Instance.Stamp(id)) n++;
        return n;
    }

    void Seen(string id) => _st.Stamps[id] = Store.Instance.Stamp(id);

    /// <summary>Called when the user deletes a conversation locally.</summary>
    public void MarkDeleted(string id)
    {
        _st.Stamps.Remove(id);
        if (!_st.Synced.ContainsKey(id)) { SaveState(); return; } // never uploaded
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

    /// <summary>
    /// One conversation, now: camra.fr asks this PC to continue it and the regular passes have not brought it here yet.
    /// null = the account has no such conversation (it is a new one).
    /// </summary>
    public async Task<Session?> Fetch(string id)
    {
        if (!await _gate.WaitAsync(30000)) throw new TimeoutException();
        try
        {
            if (Store.Instance.GetSession(id) is { } here) return here; // the pass that just ended brought it
            JsonNode? full;
            try { full = await Send(HttpMethod.Get, "/api/app/sync/sessions/" + Uri.EscapeDataString(id), null, CancellationToken.None); }
            catch (ApiException ex) when (ex.Status == 404) { return null; }
            var s = full?["data"]?.Deserialize<Session>(Store.Json) ?? throw new InvalidDataException();
            s.Id = id;
            s.SyncAccount = ""; // set by the next pass, which knows the account of the current key
            s.UpdatedAt = full!["updated_at"]?.GetValue<long>() ?? s.UpdatedAt;
            Localize(s, null);
            Store.Instance.ImportSession(s);
            _st.Synced[id] = s.UpdatedAt;
            Seen(id);
            SaveState();
            _emit("session.updated", Store.Summary(s));
            return s;
        }
        finally { _gate.Release(); }
    }

    // ------------------------------------------------------------------ run
    public async Task<JsonObject> Run(bool manual)
    {
        if (!Active) return Status();
        if (!manual && _unavailable && DateTime.UtcNow < _nextTry) return Status();
        if (!await _gate.WaitAsync(manual ? 30000 : 0)) return Status();
        int pulled = 0, pushed = 0, deleted = 0;
        string pushError = "";
        var changed = new List<string>();
        void Announce()
        {
            foreach (var id in changed)
                if (Store.Instance.Peek(id) is { } s) _emit("session.updated", Store.Summary(s));
            changed.Clear();
        }
        try
        {
            _emit("sync.status", Status());
            using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(5));
            var ct = cts.Token;

            // 0. account check: a different account => start from scratch (never mix two accounts' conversations)
            var me = await Send(HttpMethod.Get, "/api/app/sync/status", null, ct);
            var account = me?["account"]?.ToString() ?? "";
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
            long cursor = _st.Rev, firstSkipped = long.MaxValue;
            while (true)
            {
                var page = await Send(HttpMethod.Get, $"/api/app/sync/changes?since={cursor}&limit=200", null, ct);
                var items = page?["items"]?.AsArray() ?? new JsonArray();
                foreach (var it in items)
                {
                    if (it == null) continue;
                    var id = it["id"]?.ToString() ?? "";
                    if (id == "" || id.Any(c => !char.IsLetterOrDigit(c))) continue;
                    var upd = it["updated_at"]?.GetValue<long>() ?? 0;
                    var del = it["deleted"]?.GetValue<bool>() ?? false;
                    if (_isRunning(id))
                    {
                        // the agent is writing it: come back to this change on a later pass (the cursor must not skip it)
                        firstSkipped = Math.Min(firstSkipped, it["rev"]?.GetValue<long>() ?? cursor + 1);
                        continue;
                    }
                    var local = Store.Instance.Peek(id);
                    var known = _st.Synced.TryGetValue(id, out var k) ? k : -1;
                    // changed here AND elsewhere since the last sync: keep both, the older one becomes a copy
                    var conflict = local != null && known >= 0 && local.UpdatedAt > known && upd > known && local.UpdatedAt != upd;
                    if (del)
                    {
                        if (local != null && local.UpdatedAt <= upd)
                        {
                            Store.Instance.DeleteSession(id);
                            _emit("session.removed", new JsonObject { ["id"] = id });
                            pulled++;
                        }
                        _st.Synced.Remove(id);
                        _st.Stamps.Remove(id);
                        continue;
                    }
                    if (local != null && local.UpdatedAt >= upd && !conflict) { if (local.UpdatedAt == upd) { _st.Synced[id] = upd; Seen(id); } continue; }
                    var full = await Send(HttpMethod.Get, "/api/app/sync/sessions/" + Uri.EscapeDataString(id), null, ct);
                    var data = full?["data"];
                    if (data == null) continue;
                    var s = data.Deserialize<Session>(Store.Json);
                    if (s == null) continue;
                    s.Id = id;
                    s.SyncAccount = account;
                    s.UpdatedAt = full?["updated_at"]?.GetValue<long>() ?? upd;
                    // only one side has new messages, the other one was just renamed, pinned or archived: nothing to keep apart
                    if (conflict && Continues(s, local!))
                    {
                        var mine = s.Messages.Count > local!.Messages.Count || local.UpdatedAt > s.UpdatedAt;
                        var news = mine && SetLabels(s, local);
                        _st.Synced[id] = s.UpdatedAt;
                        if (news) s.UpdatedAt = Math.Max(s.UpdatedAt, local.UpdatedAt) + 1; // uploaded below
                        Localize(s, local);
                        Store.Instance.ImportSession(s, keepInCache: false);
                        if (!news) Seen(id);
                        changed.Add(id);
                        pulled++;
                        continue;
                    }
                    if (conflict && Continues(local!, s))
                    {
                        SetLabels(local!, s);
                        Store.Instance.SaveSession(local!);
                        _st.Synced[id] = s.UpdatedAt; // uploaded below
                        changed.Add(id);
                        pulled++;
                        continue;
                    }
                    if (conflict && local!.UpdatedAt > s.UpdatedAt)
                    {
                        // this PC's version is newer and will be uploaded: the other device's version is kept as a copy
                        var copy = AsCopy(s, local);
                        Store.Instance.ImportSession(copy, keepInCache: false);
                        changed.Add(copy.Id);
                        _st.Synced[id] = s.UpdatedAt; // so the local version is pushed over it below
                        pulled++;
                        continue;
                    }
                    if (conflict)
                    {
                        // the other device's version is newer: this PC's unsent version is kept as a copy
                        var copy = AsCopy(local!, local!);
                        Store.Instance.ImportSession(copy, keepInCache: false);
                        changed.Add(copy.Id);
                    }
                    Localize(s, local);
                    Store.Instance.ImportSession(s, keepInCache: false);
                    _st.Synced[id] = s.UpdatedAt;
                    Seen(id);
                    changed.Add(id);
                    pulled++;
                }
                cursor = Math.Max(cursor, page?["rev"]?.GetValue<long>() ?? cursor);
                _st.Rev = firstSkipped == long.MaxValue ? cursor : Math.Max(_st.Rev, Math.Min(cursor, firstSkipped - 1));
                _st.Remote = page?["total"]?.GetValue<int>() ?? _st.Remote;
                SaveState();
                if (!(page?["more"]?.GetValue<bool>() ?? false) || items.Count == 0) break;
            }
            Announce();

            // 3. push conversations changed here (not while the agent is still writing them)
            var paused = !manual && DateTime.UtcNow < _pushPausedUntil;
            if (paused) pushError = _pausedError;
            foreach (var id in paused ? new List<string>() : Store.Instance.SessionIds())
            {
                var stamp = Store.Instance.Stamp(id);
                if (_st.Stamps.TryGetValue(id, out var seen) && seen == stamp) continue; // file unchanged since the last pass
                var s = Store.Instance.Peek(id);
                if (s == null || _isRunning(s.Id)) continue;
                // never upload a conversation that belongs to another camra account used on this PC before
                if (s.Messages.Count == 0 || (s.SyncAccount != "" && account != "" && s.SyncAccount != account)) { _st.Stamps[id] = stamp; continue; }
                if (_st.Synced.TryGetValue(s.Id, out var known) && known >= s.UpdatedAt) { _st.Stamps[id] = stamp; continue; }
                if (s.SyncAccount == "" && account != "") Store.Instance.SetSyncAccount(s, account);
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
                if (Encoding.UTF8.GetByteCount(body.ToJsonString()) > MaxBytes) { _st.Stamps[id] = stamp; continue; } // too big even without images
                JsonNode? r;
                try { r = await Send(HttpMethod.Put, "/api/app/sync/sessions/" + Uri.EscapeDataString(s.Id), body, ct); }
                catch (ApiException ex) when (ex.Status == 413)
                {
                    // account storage full (or conversation too big): do not send the same megabytes again every 45 s
                    _pushPausedUntil = DateTime.UtcNow.AddHours(1);
                    pushError = _pausedError = ex.Message;
                    break;
                }
                if (r?["stored"]?.GetValue<bool>() == false)
                {
                    // deleted on the account, then imported again here: it comes back with today's date, or it would never be accepted
                    if (r["deleted"]?.GetValue<bool>() == true && !_st.Synced.ContainsKey(id) && Import.Untouched(s)) Store.Instance.SaveSession(s);
                    // otherwise the server has a newer version made elsewhere: the next pull fetches it and keeps this one as a copy
                    continue;
                }
                if (Store.Instance.Peek(id) == null) { _st.PendingDeletes.Add(id); continue; } // deleted here during the upload
                _st.Synced[s.Id] = s.UpdatedAt;
                Seen(id);
                if (r?["rev"] is JsonNode rv && rv.GetValue<long>() == _st.Rev + 1) _st.Rev = rv.GetValue<long>(); // our own write: skip it on next pull
                pushed++;
                SaveState();
            }

            if (pushed > 0 || deleted > 0)
                _st.Remote = (await Send(HttpMethod.Get, "/api/app/sync/status", null, ct))?["total"]?.GetValue<int>() ?? _st.Remote;
            _st.LastRun = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            _st.LastError = pushError;
            _unavailable = false;
        }
        catch (SyncUnavailable)
        {
            _unavailable = true;
            _nextTry = DateTime.UtcNow.AddMinutes(30);
            _st.LastError = "La synchronisation n'est pas encore disponible sur camra.fr.";
        }
        catch (ApiException ex) when (ex.Status == 429)
        {
            // many conversations at once (an import): the site takes 120 a minute, the next pass goes on from here
            _st.LastRun = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            _st.LastError = pushError;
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
            Announce(); // received before an error: the next pass will not see them as new
            SaveState();
            _gate.Release();
        }
        var st = Status();
        st["pulled"] = pulled; st["pushed"] = pushed; st["deleted"] = deleted;
        _emit("sync.status", st.DeepClone());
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

    /// <summary>True when <paramref name="longer"/> starts with every message of <paramref name="s"/>.</summary>
    static bool Continues(Session longer, Session s)
    {
        lock (longer) lock (s)
            return longer.Messages.Count >= s.Messages.Count && !s.Messages.Where((m, i) => !JsonNode.DeepEquals(m, longer.Messages[i])).Any();
    }

    /// <returns>False when they were already the same.</returns>
    static bool SetLabels(Session to, Session from)
    {
        if ((to.Title, to.Pinned, to.Archived) == (from.Title, from.Pinned, from.Archived)) return false;
        (to.Title, to.Pinned, to.Archived) = (from.Title, from.Pinned, from.Archived);
        return true;
    }

    /// <summary>A conflicting version saved as a new conversation, so no message is lost.</summary>
    static Session AsCopy(Session version, Session local)
    {
        var copy = version.Id == local.Id && ReferenceEquals(version, local)
            ? JsonSerializer.Deserialize<Session>(JsonSerializer.Serialize(local, Store.Json), Store.Json)!
            : version;
        copy.Id = Guid.NewGuid().ToString("N")[..12];
        copy.Title = copy.Title + " " + L.T("(autre version)");
        copy.Cwd = local.Cwd;
        copy.Worktree = copy.WorktreeBranch = copy.WorktreeRoot = copy.TaskId = "";
        copy.AutoApprove = false;
        copy.Unread = true;
        return copy;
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
            s.Unread = !Import.Untouched(s); // years of imported conversations are not news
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
