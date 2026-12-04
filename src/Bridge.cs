using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Web.WebView2.Core;

namespace CamraClient;

/// <summary>JSON-RPC bridge between the WebView UI and the .NET backend.</summary>
public sealed class Bridge
{
    readonly Form _form;
    readonly CoreWebView2 _core;
    readonly Agent _agent;
    public static string Version => typeof(Bridge).Assembly.GetName().Version?.ToString(3) ?? "0.1.0";

    public Bridge(Form form, CoreWebView2 core)
    {
        _form = form;
        _core = core;
        _agent = new Agent(this);
        core.WebMessageReceived += (_, e) =>
        {
            JsonNode? msg;
            try { msg = JsonNode.Parse(e.WebMessageAsJson); } catch { return; }
            _ = Task.Run(() => Handle(msg));
        };
    }

    void Post(JsonNode n)
    {
        var json = n.ToJsonString();
        if (_form.IsDisposed) return;
        try { _form.BeginInvoke(() => { try { _core.PostWebMessageAsJson(json); } catch { } }); } catch { }
    }

    public void Emit(string ev, JsonNode? data) => Post(new JsonObject { ["event"] = ev, ["data"] = data });

    async Task Handle(JsonNode? msg)
    {
        var id = msg?["id"]?.DeepClone();
        var method = msg?["method"]?.GetValue<string>() ?? "";
        var p = msg?["params"] as JsonObject ?? new JsonObject();
        try
        {
            var result = await Dispatch(method, p);
            Post(new JsonObject { ["id"] = id, ["result"] = result });
        }
        catch (Exception ex)
        {
            Post(new JsonObject { ["id"] = id, ["error"] = ex.Message });
        }
    }

    static string S(JsonObject p, string k) => p[k]?.ToString() ?? "";

    Session Sess(JsonObject p) => Store.Instance.GetSession(S(p, "id")) ?? throw new Exception("Session introuvable.");

    static JsonNode SettingsJson()
    {
        var st = Store.Instance.Settings;
        var o = JsonSerializer.SerializeToNode(st, Store.Json)!.AsObject();
        o.Remove("apiKeyProtected");
        var key = Store.Instance.ApiKey;
        o["hasKey"] = key != "";
        o["keyMasked"] = key.Length > 10 ? key[..6] + "…" + key[^4..] : (key != "" ? "••••" : "");
        return o;
    }

    async Task<JsonNode?> Dispatch(string method, JsonObject p)
    {
        var store = Store.Instance;
        switch (method)
        {
            case "init":
                return new JsonObject
                {
                    ["version"] = Version,
                    ["settings"] = SettingsJson(),
                    ["sessions"] = new JsonArray(store.ListSessions().Select(x => (JsonNode)x).ToArray()),
                    ["dataDir"] = store.DataDir,
                    ["home"] = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                };

            case "settings.get": return SettingsJson();

            case "settings.save":
            {
                var cur = JsonSerializer.SerializeToNode(store.Settings, Store.Json)!.AsObject();
                foreach (var kv in p)
                    if (kv.Key != "apiKeyProtected" && cur.ContainsKey(kv.Key)) cur[kv.Key] = kv.Value?.DeepClone();
                var next = cur.Deserialize<Settings>(Store.Json)!;
                next.ApiKeyProtected = store.Settings.ApiKeyProtected;
                store.Settings = next;
                store.SaveSettings();
                return SettingsJson();
            }

            case "key.set":
            {
                var key = S(p, "key").Trim();
                if (key == "") { store.ApiKey = ""; return new JsonObject { ["ok"] = true }; }
                var acct = await ApiClient.Account(key); // validates
                store.ApiKey = key;
                return new JsonObject { ["ok"] = true, ["account"] = acct?.DeepClone() };
            }

            case "link.start":
            {
                _linkCts?.Cancel();
                _linkCts = new CancellationTokenSource(TimeSpan.FromMinutes(15));
                var ct = _linkCts.Token;
                var r = await SiteClient.StartLink(ct) ?? throw new Exception("Réponse vide du site.");
                var code = r["code"]?.ToString() ?? throw new Exception("Réponse du site invalide (code manquant).");
                var url = r["verify_url"]?.ToString() ?? $"{SiteClient.Site}/app/link?code={Uri.EscapeDataString(r["user_code"]?.ToString() ?? code)}";
                var interval = Math.Clamp(r["interval"]?.GetValue<int>() ?? 3, 1, 30);
                if (url.StartsWith("https://") || url.StartsWith("http://"))
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });
                _ = Task.Run(() => PollLink(code, interval, ct));
                return new JsonObject { ["linkId"] = code, ["userCode"] = r["user_code"]?.DeepClone(), ["url"] = url };
            }

            case "link.cancel":
                _linkCts?.Cancel();
                return true;

            case "link.unlink":
                store.Settings.LinkedName = store.Settings.LinkedAvatar = store.Settings.LinkedKeyName = "";
                store.ApiKey = "";
                return SettingsJson();

            case "site.open":
            {
                var path = S(p, "path");
                if (!path.StartsWith('/')) path = "/" + path;
                var url = SiteClient.Site + path;
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });
                return true;
            }

            case "account.get": return await ApiClient.Account();
            case "models.list": return await ApiClient.Models();

            case "session.list":
                return new JsonArray(store.ListSessions().Select(x => (JsonNode)x).ToArray());

            case "session.get":
            {
                var s = Sess(p);
                JsonNode node;
                lock (s) node = JsonSerializer.SerializeToNode(s, Store.Json)!;
                node["running"] = _agent.IsRunning(s.Id);
                return node;
            }

            case "session.create":
            {
                var cwd = p["cwd"]?.ToString();
                var s = store.CreateSession(cwd);
                if (p["model"]?.ToString() is { Length: > 0 } m) s.Model = m;
                if (p["mode"]?.ToString() is "agent" or "chat") s.Mode = p["mode"]!.ToString();
                store.SaveSession(s);
                return Store.Summary(s);
            }

            case "session.update":
            {
                var s = Sess(p);
                if (p["title"] is JsonNode t) s.Title = t.ToString();
                if (p["model"] is JsonNode m && m.ToString() != "")
                {
                    s.Model = m.ToString();
                    var rec = store.Settings.RecentModels;
                    rec.Remove(s.Model); rec.Insert(0, s.Model);
                    if (rec.Count > 6) rec.RemoveRange(6, rec.Count - 6);
                    store.SaveSettings();
                }
                if (p["mode"] is JsonNode mo && mo.ToString() is "agent" or "chat") s.Mode = mo.ToString();
                if (p["effort"] is JsonNode ef) s.Effort = ef.ToString();
                if (p["cwd"] is JsonNode c)
                {
                    s.Cwd = c.ToString();
                    if (s.Cwd != "")
                    {
                        store.Settings.LastCwd = s.Cwd;
                        var rp = store.Settings.RecentProjects;
                        rp.Remove(s.Cwd); rp.Insert(0, s.Cwd);
                        if (rp.Count > 10) rp.RemoveRange(10, rp.Count - 10);
                        store.SaveSettings();
                    }
                }
                if (p["archived"] is JsonNode a) s.Archived = a.GetValue<bool>();
                if (p["pinned"] is JsonNode pn) s.Pinned = pn.GetValue<bool>();
                store.SaveSession(s);
                var sum = Store.Summary(s);
                Emit("session.updated", sum.DeepClone());
                return sum;
            }

            case "session.clear":
            {
                var s = Sess(p);
                if (_agent.IsRunning(s.Id)) throw new Exception("Arrête d'abord la réponse en cours.");
                lock (s) { s.Messages = new JsonArray(); s.Summary = ""; s.SummaryUpTo = 0; }
                store.SaveSession(s);
                return Store.Summary(s);
            }

            case "session.delete":
                _agent.Stop(S(p, "id"));
                store.DeleteSession(S(p, "id"));
                return true;

            case "session.compact":
            {
                var s = Sess(p);
                if (_agent.IsRunning(s.Id)) throw new Exception("Une réponse est en cours.");
                var done = await _agent.MaybeCompact(s, CancellationToken.None, true);
                return done;
            }

            case "chat.send":
            {
                var s = Sess(p);
                _agent.Send(s, S(p, "text"), p["images"] as JsonArray);
                return true;
            }

            case "chat.stop": _agent.Stop(S(p, "id")); return true;

            case "tool.approve":
                _agent.Approve(S(p, "id"), S(p, "callId"), S(p, "decision"));
                return true;

            case "shell.run":
            {
                var s = Sess(p);
                await _agent.RunShell(s, S(p, "command"));
                return true;
            }

            case "dialog.folder":
                return await OnUi(() =>
                {
                    using var d = new FolderBrowserDialog { Description = "Choisir le dossier du projet", UseDescriptionForTitle = true, ShowNewFolderButton = true };
                    var init = S(p, "initial");
                    if (Directory.Exists(init)) d.InitialDirectory = init;
                    return d.ShowDialog(_form) == DialogResult.OK ? d.SelectedPath : null;
                });

            case "dialog.files":
            {
                var images = p["images"]?.GetValue<bool>() == true;
                var paths = await OnUi(() =>
                {
                    using var d = new OpenFileDialog { Multiselect = true, Title = images ? "Ajouter des images" : "Ajouter des fichiers" };
                    if (images) d.Filter = "Images|*.png;*.jpg;*.jpeg;*.gif;*.webp|Tous les fichiers|*.*";
                    var init = S(p, "initial");
                    if (Directory.Exists(init)) d.InitialDirectory = init;
                    return d.ShowDialog(_form) == DialogResult.OK ? d.FileNames : null;
                });
                var arr = new JsonArray();
                if (paths == null) return arr;
                foreach (var f in paths)
                {
                    var info = new FileInfo(f);
                    var ext = info.Extension.ToLowerInvariant();
                    var isImg = ext is ".png" or ".jpg" or ".jpeg" or ".gif" or ".webp";
                    if (isImg)
                    {
                        if (info.Length > 15_000_000) continue;
                        var mime = ext switch { ".png" => "image/png", ".gif" => "image/gif", ".webp" => "image/webp", _ => "image/jpeg" };
                        arr.Add(new JsonObject { ["name"] = info.Name, ["path"] = f, ["image"] = $"data:{mime};base64," + Convert.ToBase64String(await File.ReadAllBytesAsync(f)) });
                    }
                    else
                    {
                        if (info.Length > 1_000_000) { arr.Add(new JsonObject { ["name"] = info.Name, ["path"] = f, ["error"] = "Fichier trop gros (> 1 Mo)" }); continue; }
                        arr.Add(new JsonObject { ["name"] = info.Name, ["path"] = f, ["text"] = await File.ReadAllTextAsync(f) });
                    }
                }
                return arr;
            }

            case "open.external":
            {
                var url = S(p, "url");
                if (url.StartsWith("https://") || url.StartsWith("http://"))
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });
                return true;
            }

            case "open.folder":
            {
                var path = S(p, "path");
                if (path == "") path = store.DataDir;
                if (Directory.Exists(path)) System.Diagnostics.Process.Start("explorer.exe", $"\"{path}\"");
                return true;
            }

            case "devtools":
                await OnUi(() => { _core.OpenDevToolsWindow(); return true; });
                return true;

            case "window.title":
                await OnUi(() => { _form.Text = S(p, "title"); return true; });
                return true;

            case "notify":
                await OnUi(() => { if (Form.ActiveForm != _form) FlashWindow.Flash(_form); return true; });
                return true;

            default:
                throw new Exception("Méthode inconnue : " + method);
        }
    }

    CancellationTokenSource? _linkCts;

    async Task PollLink(string code, int interval, CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromSeconds(interval), ct);
                JsonNode? r;
                try { r = await SiteClient.PollLink(code, ct); }
                catch (ApiException ex) when (ex.Status is >= 500 or 429) { continue; }
                var status = r?["status"]?.ToString() ?? "pending";
                if (status == "pending") continue;
                if (status == "approved" && r?["api_key"]?.ToString() is { Length: > 0 } key)
                {
                    var st = Store.Instance.Settings;
                    st.LinkedName = r["user"]?["name"]?.ToString() ?? "";
                    st.LinkedAvatar = r["user"]?["avatar"]?.ToString() ?? "";
                    st.LinkedKeyName = r["key_name"]?.ToString() ?? "";
                    Store.Instance.ApiKey = key; // also saves settings
                    Emit("link.status", new JsonObject { ["linkId"] = code, ["status"] = "approved", ["settings"] = SettingsJson() });
                }
                else Emit("link.status", new JsonObject { ["linkId"] = code, ["status"] = status, ["error"] = r?["error"]?.DeepClone() });
                return;
            }
        }
        catch (OperationCanceledException) { Emit("link.status", new JsonObject { ["linkId"] = code, ["status"] = "cancelled" }); }
        catch (Exception ex) { Emit("link.status", new JsonObject { ["linkId"] = code, ["status"] = "error", ["error"] = ex.Message }); }
    }

    Task<T> OnUi<T>(Func<T> f)
    {
        var tcs = new TaskCompletionSource<T>();
        _form.BeginInvoke(() => { try { tcs.SetResult(f()); } catch (Exception ex) { tcs.SetException(ex); } });
        return tcs.Task;
    }
}

static class FlashWindow
{
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    struct FLASHWINFO { public uint cbSize; public IntPtr hwnd; public uint dwFlags; public uint uCount; public uint dwTimeout; }
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool FlashWindowEx(ref FLASHWINFO pwfi);
    public static void Flash(Form f)
    {
        var fi = new FLASHWINFO { hwnd = f.Handle, dwFlags = 3 | 12, uCount = 3, dwTimeout = 0 };
        fi.cbSize = (uint)System.Runtime.InteropServices.Marshal.SizeOf(fi);
        FlashWindowEx(ref fi);
    }
}
