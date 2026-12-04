using System.Collections.Concurrent;
using System.Text;
using System.Text.Json.Nodes;

namespace CamraClient;

public sealed class Agent(Bridge bridge)
{
    readonly ConcurrentDictionary<string, CancellationTokenSource> _running = new();
    readonly ConcurrentDictionary<string, TaskCompletionSource<string>> _approvals = new();
    readonly ConcurrentDictionary<string, bool> _alwaysAllow = new(); // sessionId:tool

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

    public void Send(Session s, string text, JsonArray? images)
    {
        if (IsRunning(s.Id)) throw new InvalidOperationException("Une réponse est déjà en cours dans cette session.");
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
            var t = text.Trim().Replace('\n', ' ');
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
        else sb.Append("Mode CHAT : conversation simple, sans accès aux fichiers.\n");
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
        var p = new JsonObject { ["model"] = s.Model, ["messages"] = messages };
        if (tools) p["tools"] = Tools.Definitions();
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
            await MaybeCompact(s, cts.Token, false);
            for (int step = 0; step < 60; step++)
            {
                var useTools = s.Mode == "agent";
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
                        if (Tools.NeedsApproval.Contains(tc.Name) && !Store.Instance.Settings.AutoAccept && !_alwaysAllow.ContainsKey(s.Id + ":" + tc.Name))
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
                            ? await Tools.Execute(tc.Name, args, s.Cwd, cts.Token)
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

    public async Task<bool> MaybeCompact(Session s, CancellationToken ct, bool force)
    {
        var st = Store.Instance.Settings;
        if (!force && !st.AutoCompact) return false;
        int total = Estimate(JsonValue.Create(s.Summary));
        for (int i = s.SummaryUpTo; i < s.Messages.Count; i++) total += Estimate(s.Messages[i]);
        if (!force && total < Threshold()) return false;

        // keep the most recent messages within RetainedTokens, cutting at a user message
        int keepFrom = s.Messages.Count, kept = 0;
        for (int i = s.Messages.Count - 1; i > s.SummaryUpTo; i--)
            if ((string?)s.Messages[i]?["role"] == "user") { keepFrom = i; break; }
        for (int i = s.Messages.Count - 1; i > s.SummaryUpTo; i--)
        {
            kept += Estimate(s.Messages[i]);
            if (kept > st.RetainedTokens) break;
            if ((string?)s.Messages[i]?["role"] == "user" && i < keepFrom) keepFrom = i;
        }
        if (keepFrom <= s.SummaryUpTo) return false;

        bridge.Emit("notice", new JsonObject { ["sessionId"] = s.Id, ["text"] = "Création d'un checkpoint de la conversation…" });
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
        var model = string.IsNullOrEmpty(st.SummaryModel) ? s.Model : st.SummaryModel;
        var payload = new JsonObject
        {
            ["model"] = model,
            ["messages"] = new JsonArray(
                new JsonObject { ["role"] = "system", ["content"] = "Tu résumes des conversations de travail pour qu'un assistant puisse continuer sans perte d'information. Conserve : objectifs, décisions, fichiers touchés, état actuel, prochaines étapes, détails techniques importants. Sois dense et factuel." },
                new JsonObject { ["role"] = "user", ["content"] = "Résume cette conversation :\n\n" + transcript })
        };
        var r = await ApiClient.StreamChat(payload, _ => { }, _ => { }, ct);
        if (string.IsNullOrWhiteSpace(r.Content)) return false;
        s.Summary = r.Content.Trim();
        s.SummaryUpTo = keepFrom;
        Store.Instance.SaveSession(s);
        bridge.Emit("session.compacted", new JsonObject { ["sessionId"] = s.Id, ["upTo"] = keepFrom, ["summary"] = s.Summary });
        return true;
    }
}
