using System.Collections.Concurrent;
using System.Text;
using System.Text.Json.Nodes;

namespace CamraClient;

public sealed class Agent(Bridge bridge)
{
    readonly ConcurrentDictionary<string, CancellationTokenSource> _running = new();
    readonly ConcurrentDictionary<string, TaskCompletionSource<string>> _approvals = new();
    readonly ConcurrentDictionary<string, bool> _alwaysAllow = new(); // sessionId:tool
    readonly ConcurrentDictionary<string, bool> _remote = new();      // turns asked from camra.fr: every write/command needs an explicit "allow"

    /// <summary>The turn running in this session was asked from camra.fr (Remote.cs).</summary>
    public bool IsRemote(string id) => _remote.ContainsKey(id);

    public bool AnyRunning => !_running.IsEmpty;

    public bool IsRunning(string id) => _running.ContainsKey(id);

    public void Stop(string id)
    {
        if (_running.TryGetValue(id, out var cts)) cts.Cancel();
        foreach (var kv in _approvals.Where(k => k.Key.StartsWith(id + ":")))
            kv.Value.TrySetResult("deny");
    }

    public void Approve(string sessionId, string callId, string decision)
    {
        if (_approvals.TryRemove(sessionId + ":" + callId, out var tcs)) tcs.TrySetResult(decision);
    }

    static void AddMsg(Session s, JsonObject m) { lock (s) s.Messages.Add(m); }

    static long Now => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    /// <param name="remote">Asked from camra.fr: every write/command waits for "allow", web downloads too, and files are limited to the remote-control folder.</param>
    public void Send(Session s, string text, JsonArray? images, bool remote = false)
    {
        if (IsRunning(s.Id)) throw new InvalidOperationException("Une réponse est déjà en cours dans cette session.");
        if (remote) _remote[s.Id] = true;
        JsonNode content;
        if (images is { Count: > 0 })
        {
            var parts = new JsonArray();
            if (text != "") parts.Add(new JsonObject { ["type"] = "text", ["text"] = text });
            foreach (var img in images)
                parts.Add(new JsonObject { ["type"] = "image_url", ["image_url"] = new JsonObject { ["url"] = img!.GetValue<string>() } });
            content = parts;
        }
        else content = text;

        var msg = new JsonObject { ["role"] = "user", ["content"] = content, ["ts"] = Now };
        AddMsg(s, msg);
        if (s.Title == "New conversation" && text.Trim() != "")
        {
            var t = text;
            foreach (var cut in new[] { "\n\n[Skill «", "\n\nFichier joint :" })
                if (t.IndexOf(cut, StringComparison.Ordinal) is var ci and > 0) t = t[..ci];
            t = t.Trim().Replace('\n', ' ');
            s.Title = t.Length > 48 ? t[..48].TrimEnd() + "…" : t;
        }
        Store.Instance.SaveSession(s);
        bridge.Emit("msg.append", new JsonObject { ["sessionId"] = s.Id, ["index"] = s.Messages.Count - 1, ["message"] = msg.DeepClone() });
        bridge.Emit("session.updated", Store.Summary(s));
        _ = RunTurn(s);
    }

    public async Task RunShell(Session s, string command)
    {
        var output = await Tools.Run(command, string.IsNullOrEmpty(s.Cwd) ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) : s.Cwd, 300, CancellationToken.None);
        var msg = new JsonObject
        {
            ["role"] = "user",
            ["content"] = $"J'ai exécuté une commande shell :\n```\n> {command}\n{output}\n```",
            ["shell"] = command,
            ["shellOutput"] = output,
            ["ts"] = Now,
        };
        AddMsg(s, msg);
        Store.Instance.SaveSession(s);
        bridge.Emit("msg.append", new JsonObject { ["sessionId"] = s.Id, ["index"] = s.Messages.Count - 1, ["message"] = msg.DeepClone() });
    }

    string SystemPrompt(Session s)
    {
        var st = Store.Instance.Settings;
        var sb = new StringBuilder();
        sb.Append("Tu es l'assistant de CAMRA Client, une application de bureau pour travailler avec l'IA. ");
        sb.Append("Réponds dans la langue de l'utilisateur. Utilise le Markdown pour formater.\n");
        sb.Append($"Date : {DateTime.Now:yyyy-MM-dd}. Système : Windows ({Environment.OSVersion.VersionString}). Modèle : {s.Model}.\n");
        if (s.Mode == "agent")
        {
            sb.Append($"Mode AGENT. Dossier du projet : {(string.IsNullOrEmpty(s.Cwd) ? "(aucun, dossier utilisateur)" : s.Cwd)}.\n");
            sb.Append("Tu disposes d'outils pour lister, lire, chercher, écrire et modifier des fichiers et pour exécuter des commandes PowerShell. ");
            sb.Append("Lis avant de modifier, fais des changements ciblés, vérifie ton travail (build, tests) quand c'est pertinent, ");
            sb.Append("et termine par un court résumé de ce que tu as fait. N'exécute pas d'action destructive sans l'accord explicite de l'utilisateur.\n");
        }
        else if (s.Mode == "plan")
        {
            sb.Append($"Mode PLAN. Dossier du projet : {(string.IsNullOrEmpty(s.Cwd) ? "(aucun)" : s.Cwd)}.\n");
            sb.Append("Tu peux seulement lire, lister et chercher (aucune modification, aucune commande). Explore ce qu'il faut, ");
            sb.Append("puis rédige un plan d'action numéroté, concret et vérifiable : fichiers à modifier, changements prévus, commandes de vérification, risques. ");
            sb.Append("Termine par une question si un choix revient à l'utilisateur. N'exécute rien : l'utilisateur validera le plan, puis le fera exécuter en mode Agent.\n");
        }
        else sb.Append("Mode CHAT : conversation simple, sans accès aux fichiers.\n");
        if (s.Mode is "agent" or "plan" && st.WebTools)
            sb.Append("Tu peux chercher sur le web (web_search) et lire des pages (web_fetch) quand une information récente ou une documentation est utile. Cite les URL utilisées.\n");
        if (s.Mode is "agent" or "plan" && Features.Rules(s.Cwd) is var (rulesPath, rules))
            sb.Append($"\nRègles du projet ({Path.GetFileName(rulesPath)}) — à respecter :\n").Append(rules.Trim()).Append('\n');
        if (s.Worktree != "")
            sb.Append($"\nTu travailles dans une copie de travail git isolée (branche {s.WorktreeBranch}). D'autres agents travaillent en parallèle sur la même tâche ; l'utilisateur gardera la meilleure version.\n");
        if (!string.IsNullOrWhiteSpace(st.CustomInstructions))
            sb.Append("\nInstructions personnalisées de l'utilisateur :\n").Append(st.CustomInstructions.Trim()).Append('\n');
        if (!string.IsNullOrEmpty(s.Summary))
            sb.Append("\nRésumé de la partie précédente de la conversation (checkpoint) :\n").Append(s.Summary).Append('\n');
        return sb.ToString();
    }

    static readonly HashSet<string> ApiKeys = new() { "role", "content", "tool_calls", "tool_call_id" };

    static JsonArray BuildMessages(Session s, string system)
    {
        var arr = new JsonArray { new JsonObject { ["role"] = "system", ["content"] = system } };
        for (int i = Math.Min(s.SummaryUpTo, s.Messages.Count); i < s.Messages.Count; i++)
        {
            if (s.Messages[i] is not JsonObject m) continue;
            if (m["error"] != null) continue;
            var o = new JsonObject();
            foreach (var kv in m) if (ApiKeys.Contains(kv.Key) && kv.Value != null) o[kv.Key] = kv.Value.DeepClone();
            if ((string?)m["role"] == "assistant" && o["content"] == null) o["content"] = "";
            arr.Add(o);
        }
        // drop dangling tool calls without results (e.g. after a stop)
        var answered = new HashSet<string>(arr.OfType<JsonObject>().Where(o => (string?)o["role"] == "tool").Select(o => (string)o["tool_call_id"]!));
        foreach (var o in arr.OfType<JsonObject>().Where(o => o["tool_calls"] is JsonArray))
        {
            var tcs = (JsonArray)o["tool_calls"]!;
            for (int i = tcs.Count - 1; i >= 0; i--)
                if (!answered.Contains((string?)tcs[i]?["id"] ?? "")) tcs.RemoveAt(i);
            if (tcs.Count == 0) o.Remove("tool_calls");
        }
        return arr;
    }

    JsonObject Payload(Session s, JsonArray messages, bool tools)
    {
        s.Model = Store.Sold(s.Model); // conversations started before 15/12/2026 move to a model Camra still sells
        var p = new JsonObject { ["model"] = s.Model, ["messages"] = messages };
        ApiClient.CapOutput(p);
        if (tools)
        {
            var defs = Tools.Definitions(s.Mode);
            if (s.Mode == "agent") foreach (var d in Mcp.Instance.Definitions()) defs.Add(d?.DeepClone());
            p["tools"] = defs;
        }
        if (s.Effort is "low" or "medium" or "high") p["reasoning_effort"] = s.Effort;
        return p;
    }

    async Task RunTurn(Session s)
    {
        var cts = new CancellationTokenSource();
        _running[s.Id] = cts;
        bridge.Emit("turn.start", new JsonObject { ["sessionId"] = s.Id });
        string? error = null;
        try
        {
            if (s.Mode == "agent" && Store.Instance.Settings.McpServers.Any(m => m.Enabled))
                try { await Mcp.Instance.EnsureStarted(); } catch { }
            await MaybeCompact(s, cts.Token, false);
            for (int step = 0; step < 60; step++)
            {
                var useTools = s.Mode is "agent" or "plan";
                ChatResult r;
                try
                {
                    r = await ApiClient.StreamChat(Payload(s, BuildMessages(s, SystemPrompt(s)), useTools),
                        t => bridge.Emit("msg.delta", new JsonObject { ["sessionId"] = s.Id, ["text"] = t }),
                        t => bridge.Emit("msg.reasoning", new JsonObject { ["sessionId"] = s.Id, ["text"] = t }),
                        cts.Token);
                }
                catch (ApiException ex) when (useTools && ex.Status == 400 && ex.Message.Contains("tool", StringComparison.OrdinalIgnoreCase))
                {
                    // model does not support tools: fall back to chat
                    s.Mode = "chat";
                    bridge.Emit("session.updated", Store.Summary(s));
                    bridge.Emit("notice", new JsonObject { ["sessionId"] = s.Id, ["text"] = "Ce modèle ne gère pas les outils : passage en mode Chat." });
                    continue;
                }
                s.PromptTokens += r.PromptTokens;
                s.CompletionTokens += r.CompletionTokens;

                var am = new JsonObject { ["role"] = "assistant", ["content"] = r.Content, ["model"] = s.Model, ["ts"] = Now };
                if (r.Reasoning != "") am["reasoning"] = r.Reasoning;
                if (r.PromptTokens + r.CompletionTokens > 0)
                    am["usage"] = new JsonObject { ["prompt"] = r.PromptTokens, ["completion"] = r.CompletionTokens };
                if (r.ToolCalls.Count > 0)
                    am["tool_calls"] = new JsonArray(r.ToolCalls.Select(tc => (JsonNode)new JsonObject
                    {
                        ["id"] = tc.Id,
                        ["type"] = "function",
                        ["function"] = new JsonObject { ["name"] = tc.Name, ["arguments"] = tc.Args.ToString() }
                    }).ToArray());
                AddMsg(s, am);
                Store.Instance.SaveSession(s);
                bridge.Emit("msg.append", new JsonObject { ["sessionId"] = s.Id, ["index"] = s.Messages.Count - 1, ["message"] = am.DeepClone() });

                if (r.ToolCalls.Count == 0) break;

                foreach (var tc in r.ToolCalls)
                {
                    cts.Token.ThrowIfCancellationRequested();
                    JsonNode? args;
                    try { args = JsonNode.Parse(tc.Args.ToString()); } catch { args = null; }
                    string result;
                    if (args == null)
                        result = "Erreur : arguments JSON invalides.";
                    else
                    {
                        var allowed = true;
                        var remote = _remote.ContainsKey(s.Id);
                        var ask = remote
                            ? (Tools.RequiresApproval(tc.Name) && s.Mode != "plan") || tc.Name == "web_fetch"   // from camra.fr: always ask, and a download could send files out
                            : Tools.RequiresApproval(tc.Name) && s.Mode != "plan" && !Store.Instance.Settings.AutoAccept && !s.AutoApprove && !_alwaysAllow.ContainsKey(s.Id + ":" + tc.Name);
                        if (ask)
                        {
                            var tcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
                            _approvals[s.Id + ":" + tc.Id] = tcs;
                            bridge.Emit("tool.approval", new JsonObject
                            {
                                ["sessionId"] = s.Id,
                                ["callId"] = tc.Id,
                                ["name"] = tc.Name,
                                ["summary"] = Tools.Describe(tc.Name, args),
                                ["args"] = args.DeepClone(),
                            });
                            using (cts.Token.Register(() => tcs.TrySetResult("deny")))
                            {
                                var d = await tcs.Task;
                                if (d == "always") _alwaysAllow[s.Id + ":" + tc.Name] = true;
                                allowed = d is "allow" or "always";
                            }
                        }
                        cts.Token.ThrowIfCancellationRequested();
                        bridge.Emit("tool.running", new JsonObject { ["sessionId"] = s.Id, ["callId"] = tc.Id, ["name"] = tc.Name, ["summary"] = Tools.Describe(tc.Name, args) });
                        result = allowed
                            ? await Tools.Execute(tc.Name, args, s, cts.Token, remote ? Store.Instance.Settings.RemoteFolder ?? "" : null)
                            : "L'utilisateur a refusé cette action. Demande-lui comment continuer ou propose une alternative.";
                    }
                    var tm = new JsonObject
                    {
                        ["role"] = "tool",
                        ["tool_call_id"] = tc.Id,
                        ["name"] = tc.Name,
                        ["content"] = result,
                        ["ts"] = Now,
                    };
                    AddMsg(s, tm);
                    Store.Instance.SaveSession(s);
                    bridge.Emit("msg.append", new JsonObject { ["sessionId"] = s.Id, ["index"] = s.Messages.Count - 1, ["message"] = tm.DeepClone() });
                }
                await MaybeCompact(s, cts.Token, false);
            }
        }
        catch (OperationCanceledException) { error = "Arrêté."; }
        catch (Exception ex) { error = ex.Message; }
        finally
        {
            _running.TryRemove(s.Id, out _);
            _remote.TryRemove(s.Id, out _);
            s.Unread = true;
            if (error != null && error != "Arrêté.")
            {
                var em = new JsonObject { ["role"] = "assistant", ["content"] = "", ["error"] = error, ["ts"] = Now };
                AddMsg(s, em);
                bridge.Emit("msg.append", new JsonObject { ["sessionId"] = s.Id, ["index"] = s.Messages.Count - 1, ["message"] = em.DeepClone() });
            }
            Store.Instance.SaveSession(s);
            bridge.Emit("turn.end", new JsonObject
            {
                ["sessionId"] = s.Id,
                ["error"] = error,
                ["promptTokens"] = s.PromptTokens,
                ["completionTokens"] = s.CompletionTokens,
                ["title"] = s.Title,
            });
            bridge.Emit("session.updated", Store.Summary(s));
            bridge.SyncSoon();
            _ = Task.Run(() => Prepare(s));
        }
    }

    // ---------------- compaction ----------------

    static int Estimate(JsonNode? n) => n == null ? 0 : n.ToJsonString().Length / 4;

    int Threshold()
    {
        var st = Store.Instance.Settings;
        var limit = Math.Max(8000, st.ContextLimit);
        var reserve = limit * 15 / 100;
        var r = (st.ContextReserve ?? "").Trim();
        if (r.EndsWith('%') && double.TryParse(r.TrimEnd('%'), System.Globalization.CultureInfo.InvariantCulture, out var pct)) reserve = (int)(limit * pct / 100);
        else if (int.TryParse(r, out var abs)) reserve = abs;
        return Math.Max(4000, limit - reserve);
    }

    int KeepFrom(Session s)
    {
        var st = Store.Instance.Settings;
        int keepFrom = s.Messages.Count, kept = 0;
        for (int i = s.Messages.Count - 1; i > s.SummaryUpTo; i--)
            if ((string?)s.Messages[i]?["role"] == "user") { keepFrom = i; break; }
        for (int i = s.Messages.Count - 1; i > s.SummaryUpTo; i--)
        {
            kept += Estimate(s.Messages[i]);
            if (kept > st.RetainedTokens) break;
            if ((string?)s.Messages[i]?["role"] == "user" && i < keepFrom) keepFrom = i;
        }
        return keepFrom;
    }

    int Total(Session s)
    {
        int total = Estimate(JsonValue.Create(s.Summary));
        lock (s) for (int i = s.SummaryUpTo; i < s.Messages.Count; i++) total += Estimate(s.Messages[i]);
        return total;
    }

    async Task<string> BuildSummary(Session s, int keepFrom, CancellationToken ct)
    {
        var st = Store.Instance.Settings;
        var transcript = new StringBuilder();
        if (s.Summary != "") transcript.Append("Résumé précédent :\n").Append(s.Summary).Append("\n\n");
        for (int i = s.SummaryUpTo; i < keepFrom; i++)
        {
            var m = s.Messages[i];
            var role = (string?)m?["role"];
            var c = m?["content"] is JsonValue v ? v.ToString() : m?["content"]?.ToJsonString() ?? "";
            if (c.Length > 4000) c = c[..4000] + " […]";
            transcript.Append('[').Append(role).Append("] ").Append(c).Append('\n');
            if (m?["tool_calls"] is JsonArray tcs)
                foreach (var tc in tcs) transcript.Append("  → outil ").Append(tc?["function"]?["name"]).Append(' ').Append(tc?["function"]?["arguments"]).Append('\n');
        }
        var model = Store.Sold(string.IsNullOrEmpty(st.SummaryModel) ? s.Model : st.SummaryModel);
        var payload = new JsonObject
        {
            ["model"] = model,
            ["messages"] = new JsonArray(
                new JsonObject { ["role"] = "system", ["content"] = "Tu résumes des conversations de travail pour qu'un assistant puisse continuer sans perte d'information. Conserve : objectifs, décisions, fichiers touchés, état actuel, prochaines étapes, détails techniques importants. Sois dense et factuel." },
                new JsonObject { ["role"] = "user", ["content"] = "Résume cette conversation :\n\n" + transcript })
        };
        ApiClient.CapOutput(payload);
        var r = await ApiClient.StreamChat(payload, _ => { }, _ => { }, ct);
        return r.Content.Trim();
    }

    void Apply(Session s, string summary, int upTo)
    {
        s.Summary = summary;
        s.SummaryUpTo = upTo;
        s.PrepSummary = ""; s.PrepUpTo = 0; s.PrepBase = -1;
        Store.Instance.SaveSession(s);
        bridge.Emit("session.compacted", new JsonObject { ["sessionId"] = s.Id, ["upTo"] = upTo, ["summary"] = s.Summary });
    }

    public async Task<bool> MaybeCompact(Session s, CancellationToken ct, bool force)
    {
        var st = Store.Instance.Settings;
        if (!force && !st.AutoCompact) return false;
        if (!force && Total(s) < Threshold()) return false;
        var keepFrom = KeepFrom(s);
        if (keepFrom <= s.SummaryUpTo) return false;

        // checkpoint prepared in the background and still valid → instant
        if (s.PrepSummary != "" && s.PrepBase == s.SummaryUpTo && s.PrepUpTo > s.SummaryUpTo && s.PrepUpTo <= keepFrom)
        {
            Apply(s, s.PrepSummary, s.PrepUpTo);
            if (!force && Total(s) < Threshold()) return true;
            keepFrom = KeepFrom(s);
            if (keepFrom <= s.SummaryUpTo) return true;
        }

        bridge.Emit("notice", new JsonObject { ["sessionId"] = s.Id, ["text"] = "Création d'un checkpoint de la conversation…" });
        var summary = await BuildSummary(s, keepFrom, ct);
        if (summary == "") return false;
        Apply(s, summary, keepFrom);
        return true;
    }

    /// <summary>Background preparation: once the context passes 70 % of the threshold, pre-compute the next checkpoint.</summary>
    public async Task Prepare(Session s)
    {
        var st = Store.Instance.Settings;
        if (!st.AutoCompact || !st.BgPrepare || IsRunning(s.Id)) return;
        if (Total(s) < Threshold() * 0.7) return;
        var keepFrom = KeepFrom(s);
        if (keepFrom <= s.SummaryUpTo) return;
        if (s.PrepSummary != "" && s.PrepBase == s.SummaryUpTo && s.PrepUpTo == keepFrom) return;
        try
        {
            var baseUpTo = s.SummaryUpTo;
            var summary = await BuildSummary(s, keepFrom, CancellationToken.None);
            if (summary == "" || s.SummaryUpTo != baseUpTo) return;
            s.PrepSummary = summary; s.PrepUpTo = keepFrom; s.PrepBase = baseUpTo;
            Store.Instance.SaveSession(s);
            bridge.Emit("session.prepared", new JsonObject { ["sessionId"] = s.Id, ["upTo"] = keepFrom });
        }
        catch { }
    }
}
