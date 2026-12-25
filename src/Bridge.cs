using System.Text.Json;
using System.Text.Json.Nodes;

namespace CamraClient;

/// <summary>JSON-RPC bridge between the WebView UI and the .NET backend. The window itself is MainForm: src/Program.cs and
/// src/Native.cs on Windows, desktop/Program.cs on macOS and Linux.</summary>
public sealed class Bridge : IAgentHost
{
    readonly MainForm _form;
    Action<string>? _pages;          // sends to the other pages, once opened (QuickWindow.cs, DictateWindow.cs: Windows only)
    readonly Agent _agent;
    readonly Compare _compare;
    readonly Scheduler _scheduler;
    readonly SyncService _sync;
    readonly RemoteService _remote;
    public static string Version => typeof(Bridge).Assembly.GetName().Version?.ToString(3) ?? "0.1.0";

    public Bridge(MainForm form)
    {
        _form = form;
        Tools.OnProc = (ev, data) => Emit(ev, data);
        Documents.Emit = Emit;
        Reverse.OnSaved = id => Emit("reverse.saved", id);
        Mcp.Instance.OnStatus = st => Emit("mcp.status", st);
        McpConfig.OnChanged = () => { Mcp.Instance.StopChanged(); Emit("mcp.config", SettingsJson()); };
        McpConfig.Start();
        Plugins.CleanUp();
        _agent = new Agent(this);
        _compare = new Compare(this);
        _scheduler = new Scheduler(this, (sess, text, remote) => { _agent.Send(sess, text, null, remote); return true; }, _agent.IsRunning);
        _sync = new SyncService(Emit, id => _agent.IsRunning(id));
        _remote = new RemoteService(this, _agent, _scheduler, _sync);
        form.OnMessage = json => Receive(json, form.PostJson);
    }

    void Receive(string json, Action<string> from)
    {
        JsonNode? msg;
        try { msg = JsonNode.Parse(json); } catch { return; }
        // the calls run side by side, but one that saves something is finished before the next ones start:
        // the last title typed, or the model chosen just before sending, is the one that counts
        lock (_order)
        {
            var before = _saves;
            var call = Task.Run(async () => { await before; await Handle(msg, from); });
            if ((msg as JsonObject)?["method"]?.ToString() is "settings.save" or "session.update" or "tasks.save") _saves = call;
        }
    }

    readonly object _order = new();
    Task _saves = Task.CompletedTask;

    /// <summary>Another page: it gets every event too, and the answers to its own calls. Returns what to call with its messages.</summary>
    public Action<string> Attach(Action<string> post)
    {
        _pages += post;
        return json => Receive(json, post);
    }

    /// <param name="to">null = an event, for every page.</param>
    void Post(JsonNode n, Action<string>? to = null)
    {
        var json = n.ToJsonString();
        if (to != null) { to(json); return; }
        _form.PostJson(json);
        _pages?.Invoke(json);
    }

    /// <summary>Upload soon after a conversation changed (debounced by the sync gate).</summary>
    public void SyncSoon() => _ = Task.Delay(3000).ContinueWith(_ => _sync.Run(false));

    public void Emit(string ev, JsonNode? data)
    {
        if (ev is "turn.start" or "turn.end" or "tool.running") Journal.Add($"{ev} {data?["name"]}".TrimEnd());
        _remote?.OnEmit(ev, data);
        Post(new JsonObject { ["event"] = ev, ["data"] = data });
    }

    async Task Handle(JsonNode? msg, Action<string> from)
    {
        var id = msg?["id"]?.DeepClone();
        var method = msg?["method"]?.GetValue<string>() ?? "";
        var p = msg?["params"] as JsonObject ?? new JsonObject();
        try
        {
            var result = await Dispatch(method, p);
            if (result?.Parent != null) result = result.DeepClone(); // a node already used elsewhere (e.g. also emitted)
            Post(new JsonObject { ["id"] = id?.DeepClone(), ["result"] = result }, from);
        }
        catch (Exception ex)
        {
            if (method != "crash.js") Journal.Add("erreur " + method + " " + ex.GetType().Name, ex.Message);
            // fresh id node: the one above may already be attached to the failed reply
            Post(new JsonObject { ["id"] = msg?["id"]?.DeepClone(), ["error"] = ex.Message }, from);
        }
    }

    /// <summary>Puts a value first in a list of recent ones.</summary>
    static void First(List<string> list, string value, int max)
    {
        list.Remove(value); list.Insert(0, value);
        if (list.Count > max) list.RemoveRange(max, list.Count - max);
    }

    static string S(JsonObject p, string k) => p[k]?.ToString() ?? "";

    public static JsonObject TasksJson()
    {
        var now = DateTime.Now;
        var arr = new JsonArray();
        foreach (var t in Store.Instance.Settings.Tasks.ToList())
        {
            var o = JsonSerializer.SerializeToNode(t, Store.Json)!.AsObject();
            var n = Scheduler.Next(t, now);
            o["next"] = n.HasValue ? new DateTimeOffset(n.Value).ToUnixTimeMilliseconds() : null;
            arr.Add(o);
        }
        return new JsonObject { ["tasks"] = arr };
    }

    Session Sess(JsonObject p) => Store.Instance.GetSession(S(p, "id")) ?? throw new Exception("Session introuvable.");

    static JsonNode SettingsJson()
    {
        var o = Store.Instance.SettingsNode();
        o.Remove("apiKeyProtected");
        var key = Store.Instance.ApiKey;
        o["hasKey"] = key != "";
        o["pcAvailable"] = Pc.Available;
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
                    ["windows"] = OperatingSystem.IsWindows(),
                    ["home"] = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                };

            case "app.started": return UpdateGuard.Started(); // the page is ready

            case "settings.get": return SettingsJson();

            case "settings.save":
            {
                store.ChangeSettings(p);
                // the MCP switch of "rea" and REA's activation are the same thing
                if (p.ContainsKey("mcpServers"))
                    store.ChangeSettings(st =>
                    {
                        if (st.McpServers.FirstOrDefault(m => m.Name == Rea.Name) is not { } rea) return;
                        if (!rea.Enabled) st.ReaMode = "off";
                        else if (st.ReaMode == "off") { st.ReaMode = "auto"; rea.Env = Rea.EnvFor("auto", st.ReaFamilies, rea.Env); }
                    });
                if (p.ContainsKey("mcpServers")) McpConfig.Save();
                _remote.Apply();
                return SettingsJson();
            }

            case "key.set":
            {
                var key = S(p, "key").Trim();
                if (key == "") { store.ApiKey = ""; return new JsonObject { ["ok"] = true }; }
                var acct = await ApiClient.Account(key); // validates
                store.ApiKey = key;
                _ = _sync.Run(true);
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
                _sync.Reset();
                return SettingsJson();

            case "site.open":
            {
                var path = S(p, "path");
                if (!path.StartsWith('/')) path = "/" + path;
                var url = SiteClient.Site + path;
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });
                return true;
            }

            // ---------------- v0.2 ----------------
            case "files.list":
            {
                var cwd = S(p, "cwd");
                return Tools.ListFiles(cwd, S(p, "query"));
            }
            case "files.read":
            {
                var cwd = S(p, "cwd");
                var res = new JsonObject();
                foreach (var f in (p["paths"] as JsonArray ?? new JsonArray()))
                    res[f!.ToString()] = Tools.ReadForMention(cwd, f.ToString());
                return res;
            }
            case "proc.list": return Tools.ProcList();
            case "proc.kill": return Tools.Kill(S(p, "id"));
            case "terminal.run":
            {
                var cwd = S(p, "cwd");
                if (!Directory.Exists(cwd)) cwd = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                return await Tools.Run(S(p, "command"), cwd, 600, CancellationToken.None, null, "terminal");
            }
            case "terminal.open":
            {
                var cwd = S(p, "cwd");
                if (!Directory.Exists(cwd)) cwd = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                Platform.OpenTerminal(cwd);
                return true;
            }
            case "changes.list": return Changes.List(S(p, "id"));
            case "changes.diff": return Changes.Diff(S(p, "id"), S(p, "changeId"));
            case "history.list": return await Task.Run(() => FileHistory.List(S(p, "kind"), S(p, "q"), p["project"]?.ToString(), p["offset"]?.GetValue<int>() ?? 0));
            case "history.open": return await Task.Run(() => FileHistory.Open(S(p, "conversation"), S(p, "change"), p["reveal"]?.GetValue<bool>() == true));
            case "changes.undoInfo": return Changes.UndoInfo(S(p, "id"), p["index"]!.GetValue<int>());
            case "changes.revert": case "changes.undo": case "changes.redo":
                if (_agent.IsRunning(S(p, "id"))) throw new Exception("Arrête d'abord la réponse en cours.");
                return method switch
                {
                    "changes.revert" => Changes.RevertFrom(S(p, "id"), S(p, "changeId")),
                    "changes.undo" => Changes.UndoAfter(S(p, "id"), p["index"]!.GetValue<int>()),
                    _ => Changes.Redo(S(p, "id"), S(p, "undo"), p["force"]?.GetValue<bool>() == true),
                };

            case "rea.status": return Rea.Status();
            case "rea.check": return await Rea.Check();
            case "rea.mode":
            {
                var fams = p["families"] is JsonArray fa ? fa.Select(x => x?.ToString() ?? "").ToList() : null;
                await Rea.SetMode(S(p, "mode"), fams);
                return new JsonObject { ["rea"] = Rea.Status(), ["settings"] = SettingsJson(), ["mcp"] = Mcp.Instance.Status() };
            }
            case "rea.install":
            {
                await Rea.Install(msg => Emit("rea.progress", msg), CancellationToken.None);
                return new JsonObject { ["rea"] = Rea.Status(), ["settings"] = SettingsJson(), ["mcp"] = Mcp.Instance.Status() };
            }

            case "reverse.status": return ReverseTools.Status();
            case "reverse.set": await ReverseTools.Set(S(p, "id"), p["on"]?.GetValue<bool>() == true); return ReverseTools.Status();
            case "reverse.refresh": await ReverseTools.Refresh(); return ReverseTools.Status();
            case "reverse.install": await ReverseTools.Install(S(p, "id"), CancellationToken.None); return ReverseTools.Status();
            case "frida.processes": return Frida.Processes();
            case "frida.recipe": return Frida.Recipe(S(p, "recipe"), S(p, "module"), S(p, "function"), p["arguments"]?.GetValue<int>() ?? 4);
            case "frida.observe": return await Frida.Observe(p, CancellationToken.None);

            case "mcp.status": return Mcp.Instance.Status();
            case "mcp.restart": await Mcp.Instance.Restart(p["name"]?.ToString()); return Mcp.Instance.Status();
            case "mcp.login":
                _mcpLogin?.Cancel();
                _mcpLogin = new CancellationTokenSource();
                await Mcp.Instance.Login(S(p, "name"), OpenUrl, _mcpLogin.Token);
                return Mcp.Instance.Status();
            case "mcp.login.cancel": _mcpLogin?.Cancel(); return true;
            case "mcp.logout":
            {
                var srv = store.Settings.McpServers.FirstOrDefault(m => m.Name == S(p, "name"));
                if (srv is { Url.Length: > 0 }) McpAuth.Forget(srv.Url, p["all"]?.GetValue<bool>() == true);
                await Mcp.Instance.Restart(S(p, "name"));
                return Mcp.Instance.Status();
            }
            case "mcp.client": // client id created by the user at the service (Google…): kept encrypted, never in mcp.json
            {
                var srv = store.Settings.McpServers.FirstOrDefault(m => m.Name == S(p, "name") && m.Url != "") ?? throw new Exception("Serveur MCP introuvable.");
                McpAuth.SetClient(srv, S(p, "clientId"), S(p, "clientSecret"));
                return true;
            }
            case "mcp.rules": return McpRules.List(S(p, "cwd"));
            case "mcp.allow":
                McpRules.Set(S(p, "cwd"), S(p, "server"), (p["tools"] as JsonArray)?.Select(x => x!.ToString()).ToList(), p["on"]?.GetValue<bool>() == true);
                return McpRules.List(S(p, "for") is { Length: > 0 } shownFor ? shownFor : S(p, "cwd"));
            case "mcp.config": McpConfig.Ensure(); McpConfig.Sync(); return McpConfig.Info();
            case "mcp.config.reload":
                McpConfig.Ensure();
                if (McpConfig.Sync(true)) Mcp.Instance.StopChanged();
                return new JsonObject { ["info"] = McpConfig.Info(), ["settings"] = SettingsJson() };
            case "mcp.config.open":
            {
                McpConfig.Ensure();
                var file = McpConfig.FilePath;
                if (p["folder"]?.GetValue<bool>() == true)
                    Platform.RevealFile(file);
                else Platform.EditFile(file);
                return file;
            }

            case "hooks.try":
                return await Hooks.Try(Hooks.Clean([p["hook"].Deserialize<Hook>(Store.Json)!])[0], S(p, "cwd"), S(p, "file"));
            case "plugins.catalog": return Plugins.Catalog();
            case "plugins.read": return await Plugins.Read(S(p, "from"), CancellationToken.None);
            case "plugins.choose": return Plugins.Describe(S(p, "token"), S(p, "folder"));
            case "plugins.cancel": Plugins.Cancel(S(p, "token")); return true;
            case "plugins.install":
                Plugins.Install(S(p, "token"), (p["hooks"] as JsonArray ?? new()).Select(x => x!.GetValue<int>()).ToHashSet(),
                    (p["servers"] as JsonArray ?? new()).Select(x => x!.ToString()).ToHashSet(),
                    (p["values"] as JsonObject ?? new()).ToDictionary(x => x.Key, x => x.Value?.ToString().Trim() ?? ""));
                return SettingsJson();
            case "plugins.source": return Plugins.Source(S(p, "id"));
            case "plugins.write": return await Plugins.Write(S(p, "id"), p["plugin"] as JsonObject ?? new(), CancellationToken.None);
            case "plugins.enable": Plugins.Enable(S(p, "id"), p["on"]?.GetValue<bool>() == true); return SettingsJson();
            case "plugins.hook": Plugins.EnableHook(S(p, "id"), S(p, "hook"), p["on"]?.GetValue<bool>() == true); return SettingsJson();
            case "plugins.remove": Plugins.Remove(S(p, "id")); return SettingsJson();

            case "integrations.status": return Integrations.Status();
            case "integrations.preview": return Integrations.Preview(S(p, "target"));
            case "integrations.apply": Integrations.Apply(S(p, "target")); return Integrations.Status();
            case "integrations.remove": Integrations.Remove(S(p, "target")); return Integrations.Status();

            case "update.check": return await Updater.Check();
            case "update.install":
            {
                var ok = await Updater.Install(pr => Emit("update.progress", pr));
                if (ok) await Quit();
                return ok;
            }

            case "session.export":
            {
                var s = Sess(p);
                var md = S(p, "markdown");                              // the page itself for html and pdf
                var ext = S(p, "ext") is "html" or "pdf" or "docx" ? S(p, "ext") : "md";
                var name = string.Concat(s.Title.Select(ch => Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch));
                var path = await OnUi(() =>
                {
                    return _form.AskSave(name + "." + ext, "", ext switch
                        { "html" => L.T("Page web") + "|*.html", "pdf" => "PDF|*.pdf", "docx" => "Word|*.docx", _ => "Markdown|*.md|" + L.T("Texte") + "|*.txt" }, L.T("Exporter la conversation"));
                });
                if (path == null) return false;
#if WINDOWS
                if (ext == "pdf") await await OnUi(() => _form.SavePdf(md, path)); else
#endif
                if (ext == "docx") await File.WriteAllBytesAsync(path, Convert.FromBase64String(S(p, "data")));
                else await File.WriteAllTextAsync(path, md, new System.Text.UTF8Encoding(false));
                return path;
            }

            case "artifact.save":
            {
                var file = Artifacts.FileName(S(p, "name"));
                var ext = Path.GetExtension(file);
                var path = await OnUi(() => _form.AskSave(file, ext, ext == ".svg" ? "SVG|*.svg" : L.T("Page web") + "|*.html", ""));
                if (path == null) return false;
                await File.WriteAllTextAsync(path, S(p, "text"), new System.Text.UTF8Encoding(false));
                return path;
            }

            case "docs.save":                                               // a document or a chart, made by files.js
            {
                if (Documents.Kind(S(p, "name")) is not { } kind) throw new Exception("Type de fichier refusé.");
                var data = Convert.FromBase64String(S(p, "data"));
                var stem = string.Concat(Path.GetFileNameWithoutExtension(S(p, "name")).Select(ch => Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch));
                var path = await OnUi(() => _form.AskSave(stem + kind.Ext, kind.Ext, kind.Filter, ""));
                if (path == null) return false;
                await File.WriteAllBytesAsync(path, data);
                return path;
            }
            case "docs.done": return Documents.Answer(S(p, "id"), p);
            case "docs.read": return Documents.Read(S(p, "name"), S(p, "job"), store.GetSession(S(p, "session"))) is { } table ? Convert.ToBase64String(table) : null;
            case "docs.font":
            {
                using var font = Resources.Open("fonts/doc/doc-" + S(p, "name") + ".ttf") ?? throw new Exception("Police introuvable.");
                using var ms = new MemoryStream();
                await font.CopyToAsync(ms);
                return Convert.ToBase64String(ms.ToArray());
            }

            case "artifact.edit":                                          // a version edited by hand (artifact-edit.js)
            {
                var s = Sess(p);
                if (_agent.IsRunning(s.Id)) throw new Exception("Arrête d'abord la réponse en cours.");
                var r = Artifacts.Edit(s, p["artifact"]);
                store.SaveSession(s);
                Emit("session.updated", Store.Summary(s));
                SyncSoon();
                return r;
            }
            case "artifact.data":                                          // what an artifact keeps (its localStorage), on the account
                return await SiteClient.ArtifactData(S(p, "conversation"), S(p, "ref"), p["data"] as JsonObject, CancellationToken.None);
            case "artifact.ask":
            {
                var ask = S(p, "ask");
                return await Artifacts.Ask(ask, S(p, "model"), S(p, "system"), p["messages"] as JsonArray, t => Emit("artifact.delta", new JsonObject { ["ask"] = ask, ["text"] = t }));
            }
            case "artifact.stop": return Artifacts.Stop(S(p, "ask"));
            case "items.list": return await Task.Run(() => Items.List(S(p, "kind"), S(p, "q"), p["offset"]?.GetValue<int>() ?? 0, p["extra"] as JsonArray));
            case "items.get": return await Task.Run(() => Items.Get(S(p, "conversation"), p["index"]?.GetValue<int>() ?? -1, S(p, "kind"), p["n"]?.GetValue<int>() ?? 0));

            case "window.zoom":
            {
                var z = p["zoom"]?.GetValue<double>() ?? 1.0;
                await OnUi(() => { _form.SetZoom(z); return true; });
                return true;
            }
            case "window.topmost":
                return await OnUi(() => { _form.TopMost = !_form.TopMost; return _form.TopMost; });
            case "window.fullscreen":
                await OnUi(() => { _form.ToggleFullscreen(); return true; });
                return true;
            case "window.minimize":
                await OnUi(() => { _form.Minimize(); return true; });
                return true;
            case "window.hotkey":
                return await OnUi(() => _form.ApplyHotkey());
#if WINDOWS
            case "dictate.hotkey":
                return await OnUi(() => _form.ApplyDictateHotkey());
            case "dictate.ready" or "dictate.mark" or "dictate.write" or "dictate.idle" or "dictate.hide":
                return await await OnUi(() => _form.Dictate?.Call(method, S(p, "text")) ?? Task.FromResult<JsonNode?>(null));
            case "quick.show":
                await OnUi(() => { _ = _form.ShowQuick(); return true; });
                return true;
            case "quick.hide":
                return await OnUi(() => { _form.Quick?.Hide(); return true; });
            case "quick.fit":
                return await OnUi(() => { _form.Quick?.Fit(p["height"]?.GetValue<int>() ?? 0); return true; });
            case "quick.clipboard":
                return await OnUi(QuickWindow.ReadClipboard);
            case "quick.capture": // the user draws the part to show (Bubble.cs)
                return await await OnUi(() => _form.AskCapture());
            case "quick.shot":
                return await OnUi(_form.TakeShot);
            case "window.bubble":
                return await OnUi(_form.ApplyBubble);
            case "quick.open": // go on in the main window
                return await OnUi(() =>
                {
                    _form.Quick?.Hide();
                    _form.ShowFromTray();
                    Emit("app.open", new JsonObject { ["id"] = S(p, "id") });
                    return true;
                });
#endif
            case "app.quit":
                await OnUi(() => { _form.Quit(); return true; });
                return true;
            case "app.notify":
            {
                var title = S(p, "title"); var text = S(p, "text");
                await OnUi(() =>
                {
                    if (!_form.AppActive) // not while one of our windows is in use
                    {
                        _form.Balloon(title, text);
                        _form.Flash();
                    }
                    return true;
                });
                return true;
            }

            // ---------------- v0.3 ----------------
            case "stats.usage": return await Task.Run(Features.Stats);

            case "compare.start": return _compare.Start(p["models"] as JsonArray ?? new JsonArray(), S(p, "text"), p["images"] as JsonArray);
            case "compare.keep":
                return Store.Summary(Compare.Keep(S(p, "model"), S(p, "text"), S(p, "answer"), p["prompt"]?.GetValue<long>() ?? 0, p["completion"]?.GetValue<long>() ?? 0, p["cwd"]?.ToString()));
            case "compare.stop": _compare.Stop(S(p, "runId")); return true;

            case "git.status": return await Features.GitStatus(S(p, "cwd"));
            case "git.diff": return await Features.GitDiff(S(p, "cwd"), p["path"]?.ToString());
            case "git.commit": return await Features.GitCommit(S(p, "cwd"), S(p, "message"));
            case "git.branch": return await Features.GitBranch(S(p, "cwd"), S(p, "name"), p["create"]?.GetValue<bool>() == true);
            case "git.branches": return await Features.GitBranches(S(p, "cwd"));
            case "git.message":
            {
                var model = S(p, "model");
                if (model == "") model = store.Settings.DefaultModel;
                return await Features.CommitMessage(S(p, "cwd"), model);
            }
            case "git.init":
            {
                var cwd = S(p, "cwd");
                var (c1, o1) = await Features.Git(cwd, "init");
                if (c1 != 0) throw new Exception(o1.Trim());
                var kept = await GitPublish.Stage(cwd);
                var (c2, o2) = await Features.Git(cwd, "commit", "-m", "Premier commit");
                return (c2 == 0 ? L.T("Dépôt créé.") : o2.Trim()) + GitPublish.LeftOut(kept);
            }

            case "git.publishInfo": return await GitPublish.Info(S(p, "cwd"));
            case "git.draft": return await GitPublish.Draft(S(p, "cwd"), S(p, "model") is { Length: > 0 } gm ? gm : store.Settings.DefaultModel, S(p, "base"));
            case "git.publish": return await GitPublish.Run(S(p, "cwd"), p, x => Emit("git.step", new JsonObject { ["cwd"] = S(p, "cwd"), ["step"] = x }));

            case "parallel.start":
            {
                // the same text for every model, or agents: [{model, text}] with a task each (ParallelAgents.cs)
                var split = p["agents"] is JsonArray;
                var list = split
                    ? ((JsonArray)p["agents"]!).Select(a => (Store.Sold(a?["model"]?.ToString()), a?["text"]?.ToString() ?? "")).ToList()
                    : (p["models"] as JsonArray ?? new JsonArray()).Select(m => (Store.Sold(m?.ToString()), S(p, "text"))).ToList();
                var made = await ParallelAgents.Create(S(p, "cwd"), list, split);
                var created = new JsonArray(made.Select(x => (JsonNode)Store.Summary(x.Session)).ToArray());
                foreach (var (sess, text) in made) _agent.Send(sess, text, null);
                return created;
            }
            case "parallel.status": return await ParallelAgents.Status(S(p, "group"), _agent.IsRunning);
            case "parallel.diff": return await ParallelAgents.Diff(Sess(p));
            case "worktree.keep":
            {
                var s = Sess(p);
                if (_agent.IsRunning(s.Id)) throw new Exception("Attends la fin de la réponse de cet agent.");
                var outp = await Features.WorktreeKeep(s);
                return outp;
            }
            case "worktree.discard":
            {
                var s = Sess(p);
                _agent.Stop(s.Id);
                Swarm.Leave(s);
                await ParallelAgents.Drop(s, s.WorktreeRoot, p["deleteBranch"]?.GetValue<bool>() != false);
                Emit("session.updated", Store.Summary(s));
                return true;
            }

            case "tests.get":
            {
                var cwd = S(p, "cwd");
                if (string.IsNullOrEmpty(cwd) || !Directory.Exists(cwd)) throw new Exception("Choisis d'abord un dossier de projet.");
                var c = AutoTest.Choice(cwd);
                return new JsonObject { ["detected"] = AutoTest.Detect(cwd), ["command"] = c?.Command ?? "", ["off"] = c?.Off == true };
            }
            case "tests.save": AutoTest.Save(S(p, "cwd"), S(p, "command"), p["off"]?.GetValue<bool>() == true); return SettingsJson();

            case var m when m.StartsWith("security."): return await Security.Call(m, p, Emit);

            case "rules.get":
            {
                var cwd = S(p, "cwd");
                if (string.IsNullOrEmpty(cwd) || !Directory.Exists(cwd)) throw new Exception("Choisis d'abord un dossier de projet.");
                var r = Features.Rules(cwd);
                return new JsonObject { ["path"] = r?.path ?? Path.Combine(cwd, "CAMRA.md"), ["exists"] = r != null, ["content"] = r?.text ?? "" };
            }
            case "rules.save":
            {
                var path = S(p, "path");
                var cwd = S(p, "cwd");
                if (string.IsNullOrEmpty(cwd) || !Directory.Exists(cwd)) throw new Exception("Dossier de projet introuvable.");
                if (path == "" || !Path.GetFullPath(path).StartsWith(Path.GetFullPath(cwd), StringComparison.OrdinalIgnoreCase)) path = Path.Combine(cwd, "CAMRA.md");
                await File.WriteAllTextAsync(path, S(p, "content"), new System.Text.UTF8Encoding(false));
                return path;
            }

#if WINDOWS
            case "browser.show":
            {
                var w = await BrowserPage();
                await OnUi(() => { ((Form)w).Activate(); return true; });
                return true;
            }
            case "browser.clear":
                await await OnUi(() => BrowserWindow.Clear(_browser));
                return true;
#endif

            case "preview.detect": return await Features.DetectServers();

            case "dictation.transcribe":
            {
                var b64 = S(p, "wav");
                var i = b64.IndexOf(',');
                var bytes = Convert.FromBase64String(i >= 0 ? b64[(i + 1)..] : b64);
                if (bytes.Length > 25_000_000) throw new Exception("Enregistrement trop long.");
                var lang = S(p, "lang");
                if (lang == "") lang = store.Settings.DictationLang != "" ? store.Settings.DictationLang : store.Settings.Language;
                // partial = live preview while the user is still speaking (faster, never downloads in the foreground);
                // prompt = the text already dictated, so Whisper keeps the same spelling and punctuation style
                var partial = p["partial"]?.GetValue<bool>() == true;
                return await Features.Transcribe(bytes, lang, pr => Emit("dictation.progress", pr), S(p, "prompt"), partial);
            }
            case "dictation.engines":
            {
                var arr = new JsonArray();
#if WINDOWS
                try { foreach (var r in System.Speech.Recognition.SpeechRecognitionEngine.InstalledRecognizers()) arr.Add(r.Culture.Name); } catch { }
#endif
                return new JsonObject { ["windows"] = arr, ["local"] = LocalWhisper.Status(store.Settings.WhisperModel) };
            }
            case "dictation.warmup":
                return store.Settings.DictationEngine == "windows" ? false : await LocalWhisper.Warmup(store.Settings.WhisperModel);
            case "dictation.download":
            {
                await LocalWhisper.EnsureModel(store.Settings.WhisperModel, pr => Emit("dictation.progress", pr), CancellationToken.None);
                return LocalWhisper.Status(store.Settings.WhisperModel);
            }

            case "skills.call":
                return await SiteClient.Skills(S(p, "path"), p["body"] as JsonObject is { } b ? (JsonObject)b.DeepClone() : null, CancellationToken.None);

            case "memory.call":
            {
                var r = await SiteClient.Memory(S(p, "path"), p["body"] as JsonObject is { } mb ? (JsonObject)mb.DeepClone() : null, CancellationToken.None);
                if (p["body"] != null) AccountAi.Invalidate();
                return r;
            }
            case "styles.call":
            {
                var r = await SiteClient.Styles(S(p, "path"), p["body"] as JsonObject is { } stb ? (JsonObject)stb.DeepClone() : null, CancellationToken.None);
                if (p["body"] != null) Styles.Invalidate();
                return r;
            }
            case "spaces.call":
                return await SiteClient.Spaces(S(p, "path"), p["body"] as JsonObject is { } sb ? (JsonObject)sb.DeepClone() : null, CancellationToken.None);
            case "library.call":
                return await SiteClient.Library(S(p, "path"), p["body"] as JsonObject is { } lb ? (JsonObject)lb.DeepClone() : null, CancellationToken.None);
            case "search.sessions":
                return await Task.Run(() => Search.Run(S(p, "q")));
            case "skills.builtin": // the app's own skills live in the page (translated): the agent needs them to pick one by itself
                AccountAi.SetBuiltin((p["items"] as JsonArray ?? new JsonArray()).Deserialize<List<Skill>>(Store.Json) ?? new());
                return true;
            case "doc.extract":
            {
                var b64 = S(p, "data");
                var bytes = Convert.FromBase64String(b64[(b64.IndexOf(',') + 1)..]);
                var (text, cut) = await Task.Run(() => DocText.Attach(S(p, "name"), bytes));
                return new JsonObject { ["text"] = text, ["truncated"] = cut };
            }

            case "share.create":
            {
                var s = Sess(p);
                if (s.Private) throw new Exception("Une conversation privée ne se partage pas.");
                try
                {
                    // an artifact alone, or the messages of the conversation
                    var body = new JsonObject { ["source"] = s.Id, ["model"] = s.Model, ["title"] = p?["artifact"] is JsonObject ? S(p, "title") : s.Title };
                    if (p?["artifact"] is JsonObject art) body["artifact"] = art.DeepClone();
                    else body["messages"] = p?["messages"]?.DeepClone();
                    var r = await SiteClient.Share(body, CancellationToken.None);
                    var url = r?["url"]?.ToString() ?? throw new Exception("Réponse du site invalide.");
                    return new JsonObject { ["url"] = url };
                }
                catch (ApiException ex) when (ex.Status is 404 or 405)
                {
                    throw new Exception("Le partage n'est pas encore disponible sur camra.fr. Utilise « Exporter en page web » en attendant.");
                }
            }
            case "share.list":
                // a site without this route yet: no link to show, the button to make one stays
                try { return await SiteClient.Shares(Sess(p).Id, CancellationToken.None); }
                catch (ApiException ex) when (ex.Status == 404) { return new JsonObject { ["shares"] = new JsonArray() }; }
            case "share.delete":
                return await SiteClient.Unshare(S(p, "id"), CancellationToken.None);
            case "clipboard.set":
                await OnUi(() => { _form.SetClipboard(S(p, "text")); return true; });
                return true;

            case "tasks.list": return TasksJson();
            case "tasks.save":
            {
                // merge: keep LastRun/LastSession from the backend so a stale UI cannot re-trigger a task
                var incoming = (p["tasks"] as JsonArray ?? new JsonArray()).Deserialize<List<ScheduledTask>>(Store.Json) ?? new();
                store.ChangeSettings(st =>
                {
                    foreach (var t in incoming)
                    {
                        var old = st.Tasks.FirstOrDefault(x => x.Id == t.Id);
                        if (old != null) { t.LastRun = old.LastRun; t.LastSession = old.LastSession; t.CreatedAt = old.CreatedAt; }
                    }
                    st.Tasks = incoming;
                });
                return TasksJson();
            }
            case "tasks.run": return _scheduler.Run(S(p, "id"));

            case "install.status": return Installer.Status();
            case "install.run":
            {
                Installer.Install(p["desktop"]?.GetValue<bool>() == true);
                if (Installer.IsInstalled) return true;
                // start the installed copy and close this one
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Installer.Exe) { UseShellExecute = true });
                await Quit();
                return true;
            }
            case "install.autostart":
                Installer.SetAutoStart(p["on"]?.GetValue<bool>() == true);
                store.Settings.AutoStart = Installer.AutoStartEnabled;
                store.SaveSettings();
                return Installer.AutoStartEnabled;
#if WINDOWS
            case "install.office":
                if (p["on"]?.GetValue<bool>() == true) await OfficeAddin.Install(); else OfficeAddin.Remove();
                return OfficeAddin.Installed;
#endif

            case "account.get": return await ApiClient.Account();
            case "models.list": return await ApiClient.Models();

            case "sync.status":
                return _sync.Status();

            case "remote.status":
                _remote.Apply();
                return _remote.Status();

            case "sync.run":
                return await _sync.Run(true);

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
                var s = store.CreateSession(cwd, p["private"]?.GetValue<bool>() == true);
                if (p["model"]?.ToString() is { Length: > 0 } m) s.Model = m;
                if (p["mode"]?.ToString() is "agent" or "chat" or "plan" && !s.Private) s.Mode = p["mode"]!.ToString();
                if (p["style"]?.ToString() is { } style && Styles.Valid(style)) s.Style = style;
                store.SaveSession(s);
                return Store.Summary(s);
            }

            case "work.start": // Work mode (Work.cs): the first message is sent by the page, once the conversation is on screen
            {
                var folder = S(p, "cwd");
                if (!Directory.Exists(folder)) throw new Exception("Dossier introuvable.");
                var s = store.CreateSession(folder);
                if (p["model"]?.ToString() is { Length: > 0 } m) s.Model = m;
                s.Work = true;
                s.Mode = p["plan"]?.GetValue<bool>() == true ? "plan" : "agent";
                store.SaveSession(s);
                var wide = p["files"]?.GetValue<bool>() == true && !_agent.AllowWorkFiles(s);
                return new JsonObject { ["session"] = Store.Summary(s), ["tooWide"] = wide };
            }
            case "work.open": return Work.Open(Sess(p), S(p, "path"), p["reveal"]?.GetValue<bool>() == true);

            case "session.update":
            {
                var s = Sess(p);
                if (p["title"] is JsonNode t) s.Title = t.ToString();
                if (p["model"] is JsonNode m && m.ToString() != "")
                {
                    s.Model = m.ToString();
                    store.ChangeSettings(st => First(st.RecentModels, s.Model, 6));
                }
                if (!s.Private && p["mode"]?.ToString() is "agent" or "chat" or "plan") s.Mode = p["mode"]!.ToString();
                if (p["style"]?.ToString() is { } style && Styles.Valid(style)) s.Style = style;
                if (!s.Private && p["work"] is JsonNode wk) s.Work = wk.GetValue<bool>();
                if (p["effort"] is JsonNode ef) s.Effort = ef.ToString();
                if (p["cwd"] is JsonNode c && !s.Private)
                {
                    s.Cwd = c.ToString();
                    if (s.Cwd != "")
                    {
                        store.ChangeSettings(st => { st.LastCwd = s.Cwd; First(st.RecentProjects, s.Cwd, 10); });
                    }
                }
                if (p["archived"] is JsonNode a) s.Archived = a.GetValue<bool>();
                if (p["pinned"] is JsonNode pn) s.Pinned = pn.GetValue<bool>();
                if (p["unread"] is JsonNode ur) s.Unread = ur.GetValue<bool>();
                store.SaveSession(s, touch: p.Any(x => x.Key is not ("id" or "unread"))); // reading a conversation does not change it
                var sum = Store.Summary(s);
                Emit("session.updated", sum.DeepClone());
                return sum;
            }

            case "session.clear":
            {
                var s = Sess(p);
                if (_agent.IsRunning(s.Id)) throw new Exception("Arrête d'abord la réponse en cours.");
                Rewind.Clear(s);
                store.SaveSession(s);
                return Store.Summary(s);
            }

            case "session.delete":
                _agent.Stop(S(p, "id"));
                for (var i = 0; i < 50 && _agent.IsRunning(S(p, "id")); i++) await Task.Delay(100); // its last events come before the removal
                store.DeleteSession(S(p, "id"));
                _sync.MarkDeleted(S(p, "id"));
                Background.StopSession(S(p, "id"));
                return true;

            case "session.rewindInfo":
            {
                var s = Sess(p);
                return Rewind.Info(s, p["index"]?.GetValue<int>() ?? -1);
            }
            case "session.rewind":
            {
                var s = Sess(p);
                if (_agent.IsRunning(s.Id)) throw new Exception("Arrête d'abord la réponse en cours.");
                var r = Rewind.To(s, p["index"]?.GetValue<int>() ?? -1, p["restoreFiles"]?.GetValue<bool>() == true);
                store.SaveSession(s);
                Emit("session.updated", Store.Summary(s));
                return r;
            }

            case "session.import": // conversations of ChatGPT or Claude (Import.cs)
                return await Task.Run(() => Import.Add(S(p, "from"), p["sessions"] as JsonArray ?? new JsonArray()));

            case "session.branch":
                return Store.Summary(Rewind.Branch(Sess(p), p["index"]?.GetValue<int>() ?? -1, p["edit"]?.GetValue<bool>() == true));

            case "crash.pending": return Crash.Pending();
            case "crash.send": return await Crash.Send(CancellationToken.None);
            case "crash.discard": Crash.Discard(); return true;
            case "crash.js":
                Crash.CaptureJs(S(p, "message"), S(p, "stack"));
                return true;

            // ---------------- bug report (report.js)
            case "bug.open": // the window as it is before the dialog covers it
                return new JsonObject { ["image"] = await await OnUi(_form.Picture), ["journal"] = Journal.Tail() };
            case "bug.send":
                return await BugReport.Send(S(p, "message"), S(p, "image"), S(p, "journal"), CancellationToken.None);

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
                _agent.Send(s, S(p, "text"), p["images"] as JsonArray, research: S(p, "research"));
                return true;
            }

            case "research.estimate": return Research.Estimate(S(p, "model"), long.TryParse(S(p, "chars"), out var chars) ? chars : 0);

            // guided jobs (Guided.cs)
            case "guided.info":
            {
                var cwd = S(p, "cwd");
                if (string.IsNullOrEmpty(cwd) || !Directory.Exists(cwd)) throw new Exception("Choisis d'abord un dossier de projet.");
                var s = S(p, "id") != "" ? Sess(p) : new Session { Cwd = cwd };
                var sized = S(p, "kind") != "translate" || S(p, "source") != "";
                return await Task.Run(() => new JsonObject
                {
                    ["languages"] = Guided.LanguageNames(),
                    ["missing"] = S(p, "target") is { Length: > 0 } lang ? Guided.Missing(lang) : "",
                    ["estimate"] = sized ? Guided.Estimate(s, S(p, "model"), S(p, "kind"), S(p, "source")) : null,
                });
            }
            case "guided.start":
            {
                var s = Sess(p);
                if (_agent.IsRunning(s.Id)) throw new Exception("Une réponse est déjà en cours dans cette session.");
                Guided.Start(s, p["job"] as JsonObject ?? new());
                _agent.Send(s, S(p, "text"), p["images"] as JsonArray);
                return true;
            }
            case "guided.stop":
            {
                var s = Sess(p);
                if (_agent.IsRunning(s.Id)) throw new Exception("Arrête d'abord la réponse en cours.");
                s.Guided = null;
                store.SaveSession(s);
                Emit("session.updated", Store.Summary(s));
                return true;
            }

            // /goal (Goal.cs)
            case "goal.info": return Goals.Estimate(S(p, "id") != "" ? Sess(p) : new Session(), S(p, "model"));
            case "goal.start": case "goal.resume":
            {
                var s = Sess(p);
                if (_agent.IsRunning(s.Id)) throw new Exception("Une réponse est déjà en cours dans cette session.");
                if (method == "goal.start") Goals.Start(s, S(p, "goal"), p["max"]?.GetValue<int>() ?? 0, p["files"]?.GetValue<bool>() == true, p["cap"]?.GetValue<long>() ?? 0);
                else Goals.Resume(s);
                var wide = s.Goal!.Files && !_agent.AllowProjectFiles(s);
                try { _agent.Send(s, S(p, "text"), p["images"] as JsonArray); }
                catch { s.Goal.State = "paused"; throw; }
                return new JsonObject { ["tooWide"] = wide };
            }
            case "goal.clear":
            {
                var s = Sess(p);
                if (_agent.IsRunning(s.Id)) throw new Exception("Arrête d'abord la réponse en cours.");
                s.Goal = null;
                store.SaveSession(s);
                Emit("session.updated", Store.Summary(s));
                return true;
            }

            // /swarm (Swarm.cs)
            case "swarm.info": return Swarm.Estimate(S(p, "lead"), S(p, "worker"), S(p, "audit"));
            case "swarm.start":
            {
                var s = await Swarm.Create(S(p, "cwd"), S(p, "text"), Store.Sold(S(p, "lead")), Store.Sold(S(p, "worker")), Store.Sold(S(p, "audit")), p["files"]?.GetValue<bool>() == true, p["cap"]?.GetValue<long>() ?? 0);
                if (s.Swarm!.Files) _agent.AllowProjectFiles(s);
                var sum = Store.Summary(s);
                _agent.Send(s, S(p, "text"), p["images"] as JsonArray);
                return sum;
            }

            // /todo (Ask.cs)
            case "todo.save":
            {
                var s = Sess(p);
                if (_agent.IsRunning(s.Id)) throw new Exception("Attends la fin de la réponse pour modifier la liste.");
                var r = Ask.SetTasks(s, p["tasks"] as JsonArray ?? new());
                store.SaveSession(s);
                SyncSoon();
                return r;
            }

            case "chat.stop": _agent.Stop(S(p, "id")); return true;

            case "tool.approve":
                _agent.Approve(S(p, "id"), S(p, "callId"), S(p, "decision"), S(p, "rule"));
                return true;

            case "tool.plan":
                _agent.AnswerPlan(S(p, "id"), S(p, "callId"), p["answer"]?.DeepClone() as JsonObject);
                return true;

            // ---------------- crashes, debuggers, drivers (debug.js): all of it stays on this PC
            case "debug.status":
                return await Task.Run(async () => new JsonObject
                {
                    ["windows"] = OperatingSystem.IsWindows(), ["cdb"] = Debugger.Cdb() != "", ["dumps"] = CrashFiles.List(),
                    ["targets"] = new JsonArray(Debugger.Targets().Select(t => (JsonNode)t.ToJson()).ToArray()),
                    ["driver"] = await DriverKit.Status(S(p, "cwd"), CancellationToken.None),
                });
            case "debug.unlock": await CrashFiles.Unlock(); return CrashFiles.List();
            case "debug.pick":
                return (await OnUi(() => _form.AskFiles(L.T("Choisir un fichier de crash"), "Crash (*.dmp)|*.dmp", S(p, "initial"))))?.FirstOrDefault();
            case "debug.open":
            {
                var path = S(p, "path");
                if (S(p, "data") is { Length: > 0 } b64) path = CrashFiles.Keep(S(p, "name"), Convert.FromBase64String(b64[(b64.IndexOf(',') + 1)..]));
                var o = await Task.Run(() => Dump.Open(path).ToJson());
                o["path"] = path;
                o["file"] = Path.GetFileName(path);
                return o;
            }
            case "debug.analyze": return await Debugger.Analyze(S(p, "path"), CancellationToken.None);
            case "debug.process": return await Debugger.ReadProcess(p["pid"]!.GetValue<int>(), p["tid"]?.GetValue<int>() ?? 0, null, CancellationToken.None);
            case "driver.build":
                return await DriverKit.Build(S(p, "cwd"), S(p, "project"), S(p, "configuration"), S(p, "platform"), p["analysis"]?.GetValue<bool>() == true, CancellationToken.None);

            case "tool.answer":
                _agent.Answer(S(p, "id"), S(p, "callId"), p["answers"]?.DeepClone() as JsonArray);
                return true;

            case "shell.run":
            {
                var s = Sess(p);
                await _agent.RunShell(s, S(p, "command"));
                return true;
            }

            case "reverse.pick":
                return new JsonArray((await OnUi(() => _form.AskFiles(L.T("Choisir le fichier à analyser"), "", S(p, "initial"))) ?? []).Select(f => (JsonNode)f).ToArray());
            case "reverse.drop": return p["paths"]?.DeepClone(); // put there by the window (Program.cs)
            case var _ when method.StartsWith("reverse."): return await Task.Run(() => Reverse.Call(method[8..], p));

            case "dialog.folder":
                return await OnUi(() => _form.AskFolder(L.T("Choisir le dossier du projet"), S(p, "initial")));

            case "dialog.files":
            {
                var images = p["images"]?.GetValue<bool>() == true;
                var paths = await OnUi(() => _form.AskFiles(images ? L.T("Ajouter des images") : L.T("Ajouter des fichiers"),
                    images ? "Images|*.png;*.jpg;*.jpeg;*.gif;*.webp|" + L.T("Tous les fichiers") + "|*.*" : "", S(p, "initial")));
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
                        if (info.Length > (DocText.IsDoc(f) || Documents.IsTable(f) ? DocText.MaxFile : 1_000_000)) { arr.Add(new JsonObject { ["name"] = info.Name, ["path"] = f, ["error"] = DocText.IsDoc(f) || Documents.IsTable(f) ? "Fichier trop gros (30 Mo max)." : "Fichier trop gros (> 1 Mo)" }); continue; }
                        try
                        {
                            // a spreadsheet is read by the page, which keeps it for the charts (files.js)
                            if (Documents.IsTable(f)) { arr.Add(new JsonObject { ["name"] = info.Name, ["path"] = f, ["data"] = Convert.ToBase64String(await Task.Run(() => DocText.ReadShared(f))) }); continue; }
                            var (text, cut) = await Task.Run(() => DocText.Attach(f, DocText.IsDoc(f) ? DocText.ReadShared(f) : File.ReadAllBytes(f)));
                            arr.Add(new JsonObject { ["name"] = info.Name, ["path"] = f, ["text"] = text, ["truncated"] = cut });
                        }
                        catch (Exception ex) { arr.Add(new JsonObject { ["name"] = info.Name, ["path"] = f, ["error"] = ex.Message }); }
                    }
                }
                return arr;
            }

            // ---------------- malware sheet, YARA and Sigma rules (Malware.cs, Rules.cs) ----------------
            case "malware.open":
            {
                var picked = S(p, "path") is { Length: > 0 } known ? [known] : await OnUi(() => _form.AskFiles(L.T("Choisir le fichier à étudier"), "", ""));
                if (picked == null) return null;
                return new JsonObject { ["sheet"] = await Task.Run(() => Malware.Json(Malware.Read(picked[0]))), ["file"] = Rules.Add(picked[..1])[0]!.DeepClone() };
            }
            case "malware.save": // in the analysis project shared with Reverse mode, IDA and Ghidra
                await Task.Run(() =>
                {
                    var r = Binary.Read(Rules.PathOf(p["id"]!.GetValue<int>()));
                    if (r.Sha256 != S(p, "sha256")) throw new Exception("Ce fichier a changé depuis l'analyse : rouvre-le.");
                    Analysis.Open(r);
                    Analysis.SetSection(r.Sha256, "malware", S(p, "title"), S(p, "markdown"), p["data"], 50);
                    Reverse.OnSaved?.Invoke(r.Sha256);
                });
                return true;
            case "detect.pick":
            {
                var picked = p["folder"]?.GetValue<bool>() == true
                    ? await OnUi(() => _form.AskFolder(L.T("Choisir un dossier de fichiers"), "")) is { Length: > 0 } dir ? [dir] : null
                    : await OnUi(() => _form.AskFiles(L.T("Ajouter des fichiers"), "", ""));
                return picked == null ? null : await Task.Run(() => Rules.Add(picked));
            }
            case "detect.bytes": return await Task.Run(() => Rules.Bytes(p["id"]!.GetValue<int>()));
            case "detect.sigma": return await Task.Run(() => Rules.TestSigma(S(p, "text"), (p["ids"] as JsonArray ?? []).Select(x => x!.GetValue<int>())));
            case "detect.save":
            {
                var sigma = S(p, "kind") == "sigma";
                var path = await OnUi(() => _form.AskSave(sigma ? "regle.yml" : "regle.yar", sigma ? ".yml" : ".yar", sigma ? "Sigma|*.yml" : "YARA|*.yar", ""));
                if (path == null) return false;
                await File.WriteAllTextAsync(path, S(p, "text"), new System.Text.UTF8Encoding(false));
                return path;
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
                if (Directory.Exists(path)) Platform.OpenFolder(path);
                return true;
            }

            case "devtools":
                await OnUi(() => { _form.OpenDevTools(); return true; });
                return true;

            case "window.theme": // the page has the themes: it says which background is on screen
            {
                var color = Welcome.ColorOf(S(p, "color"));
                store.ChangeSettings(st => st.WindowColor = $"#{color.R:x2}{color.G:x2}{color.B:x2}");
                await OnUi(() => { _form.SetColor(color); return true; });
                return true;
            }
            case "welcome.trial": return await Task.Run(() => Welcome.TrialFolder());
            case "welcome.look": return await Task.Run(() => Welcome.Look(S(p, "path")));

            case "window.title":
                await OnUi(() => { _form.Text = S(p, "title"); return true; });
                return true;

            case "notify":
                await OnUi(() => { if (!_form.IsActive) _form.Flash(); return true; });
                return true;

            default:
                throw new Exception("Méthode inconnue : " + method);
        }
    }

#if WINDOWS
    BrowserWindow? _browser;
    readonly SemaphoreSlim _browserGate = new(1, 1);

    /// <summary>The window of the agent's browser, opened when there is none.</summary>
    public async Task<IBrowserPage> BrowserPage()
    {
        await _browserGate.WaitAsync();
        try
        {
            if (_browser is not { IsDisposed: false }) _browser = await await OnUi(() => BrowserWindow.Open(_agent.Stop));
            return _browser;
        }
        finally { _browserGate.Release(); }
    }

    public void BrowserDone(string sessionId) => _browser?.Release(sessionId);

    PcWindows? _pc;

    public async Task<IPcScreen> PcScreen() => _pc ??= await OnUi(() => new PcWindows(_agent.Stop));
    public void PcDone(string sessionId) => _pc?.Release(sessionId);
#endif

    CancellationTokenSource? _linkCts;
    CancellationTokenSource? _mcpLogin;

    static void OpenUrl(string url)
    {
        if (url.StartsWith("https://") || url.StartsWith("http://127.0.0.1") || url.StartsWith("http://localhost"))
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });
    }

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
                catch (HttpRequestException) { continue; } // the network was cut for a moment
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
                    _ = _sync.Run(true); // bring back the conversations of this account
                }
                else Emit("link.status", new JsonObject { ["linkId"] = code, ["status"] = status, ["error"] = r?["error"]?.DeepClone() });
                return;
            }
        }
        catch (OperationCanceledException) { Emit("link.status", new JsonObject { ["linkId"] = code, ["status"] = "cancelled" }); }
        catch (Exception ex) { Emit("link.status", new JsonObject { ["linkId"] = code, ["status"] = "error", ["error"] = ex.Message }); }
    }

    /// <summary>Closes the app without asking (an update is in place, the new version is starting).</summary>
    public Task Quit() => OnUi(() => { _form.Quit(ask: false); return true; });

    /// <summary>Something would be cut by closing the app: an answer or a command.</summary>
    public bool Busy => _agent.AnyRunning || !Tools.Procs.IsEmpty;

    public static string CloseQuestion => L.T("CAMRA travaille encore : une réponse ou une commande est en cours. Fermer quand même ? Ce qui est déjà écrit sera gardé.");

    /// <summary>The app is closing: answers are stopped and saved, then the commands they started.</summary>
    public async Task Shutdown()
    {
        await _agent.StopAll(TimeSpan.FromSeconds(3)).ConfigureAwait(false);
        foreach (var id in Tools.Procs.Keys) Tools.Kill(id);
    }

    Task<T> OnUi<T>(Func<T> f)
    {
        var tcs = new TaskCompletionSource<T>();
        _form.BeginInvoke(() => { try { tcs.SetResult(f()); } catch (Exception ex) { tcs.SetException(ex); } });
        return tcs.Task;
    }
}
