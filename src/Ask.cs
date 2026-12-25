using System.Text;
using System.Text.Json.Nodes;

namespace CamraClient;

/// <summary>
/// Two tools that touch nothing on the PC and only talk to the user:
/// ask_user (multiple-choice questions; the turn waits for the answer, given here or on camra.fr/app/) and
/// update_tasks (the list of tasks shown above the input box). The list has no storage of its own: it is always
/// the last update_tasks call of the conversation, so it survives a restart, a sync and a rewind.
/// </summary>
public static class Ask
{
    public const string AskTool = "ask_user", TasksTool = "update_tasks";
    const int MaxQuestions = 4, MaxOptions = 6, MaxTasks = 20;

    /// <summary>Nobody is there to answer a task allowed to run on its own.</summary>
    public static bool CanAsk(Session s) => s.Mode is "agent" or "plan" && !s.AutoApprove;
    public static bool CanList(Session s) => s.Mode == "agent";

    static JsonObject Str(string desc) => new() { ["type"] = "string", ["description"] = desc };
    static JsonObject Obj(JsonObject props, params string[] required) => new()
    {
        ["type"] = "object", ["properties"] = props, ["required"] = new JsonArray(required.Select(r => (JsonNode)r).ToArray()),
    };
    static JsonObject Arr(JsonObject items, string desc) => new() { ["type"] = "array", ["description"] = desc, ["items"] = items };
    static JsonObject Fn(string name, string desc, JsonObject parameters) => new()
    {
        ["type"] = "function", ["function"] = new JsonObject { ["name"] = name, ["description"] = desc, ["parameters"] = parameters },
    };

    public static void AddTools(JsonArray defs, Session s)
    {
        if (CanAsk(s))
            defs.Add(Fn(AskTool, "Ask the user one to four multiple-choice questions and wait for the answers. The user can always write another answer, so never add an \"Other\" option.",
                Obj(new JsonObject
                {
                    ["questions"] = Arr(Obj(new JsonObject
                    {
                        ["question"] = Str("The question, short and complete"),
                        ["multiple"] = new JsonObject { ["type"] = "boolean", ["description"] = "true = several options can be chosen (default false)" },
                        ["options"] = Arr(Obj(new JsonObject { ["label"] = Str("A few words"), ["description"] = Str("One sentence: what this choice means") }, "label"),
                            "2 to 4 options, the recommended one first"),
                    }, "question", "options"), "1 to 4 questions"),
                }, "questions")));
        if (CanList(s))
            defs.Add(Fn(TasksTool, "Replace the list of tasks shown to the user while you work. Always send the whole list. An empty list removes it.",
                Obj(new JsonObject
                {
                    ["tasks"] = Arr(Obj(new JsonObject
                    {
                        ["title"] = Str("The task in a few words, in the user's language"),
                        ["status"] = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray("pending", "in_progress", "done") },
                    }, "title", "status"), "The tasks, in order"),
                }, "tasks")));
    }

    /// <summary>When to use them. The list itself is repeated only once a checkpoint has cut it out of the messages.</summary>
    public static string Prompt(Session s)
    {
        var sb = new StringBuilder();
        if (CanAsk(s))
            sb.Append("Quand un choix revient à l'utilisateur et change le résultat (plusieurs lectures possibles de la demande, technologie, style, périmètre), pose-lui la question avec ask_user au lieu de deviner. ")
              .Append("Ne demande pas ce que tu peux vérifier toi-même, ni une autorisation : les modifications et les commandes ont déjà la leur.\n");
        if (CanList(s))
            sb.Append("Pour un travail en trois étapes ou plus, tiens une liste avec update_tasks : crée-la au début, garde une seule tâche in_progress, et passe chaque tâche à done dès qu'elle est vraiment finie. Pas de liste pour une demande simple.\n");
        List<JsonNode?> old;
        lock (s) old = s.Messages.ToList();
        if (CanList(s) && Latest(old, out var at) is { } list && (at < s.SummaryUpTo && list.Count > 0 || ByUser(old[at])))
        {
            sb.Append(!ByUser(old[at]) ? "Ta liste de tâches actuelle :\n" : list.Count == 0 ? "L'utilisateur a vidé la liste de tâches.\n"
                : "Liste de tâches actuelle, modifiée par l'utilisateur lui-même. Garde ses tâches et tiens-la à jour ; ne commence une tâche que s'il te le demande :\n");
            foreach (var t in list) sb.Append("- [").Append(t!["status"]).Append("] ").Append(t["title"]).Append('\n');
        }
        return sb.ToString();
    }

    // ------------------------------------------------------------------ reading what the model sent

    static string Text(JsonNode? n, int max)
    {
        var s = n is JsonValue v ? v.ToString().Trim() : "";
        return s.Length <= max ? s : s[..max].TrimEnd() + "…";
    }

    /// <summary>Some models send a list as text.</summary>
    static JsonArray List(JsonNode? n)
    {
        if (n is JsonArray a) return a;
        if (n is JsonValue v && v.TryGetValue<string>(out var s))
            try { return JsonNode.Parse(s) as JsonArray ?? new(); } catch { }
        return new();
    }

    static bool True(JsonNode? n) => n is JsonValue && n.ToString().Equals("true", StringComparison.OrdinalIgnoreCase);

    /// <summary>The questions as every screen shows them: [{question, multiple, options: [{label, description}]}]. Empty = nothing to ask.</summary>
    public static JsonArray Questions(JsonNode? args)
    {
        var res = new JsonArray();
        if (args is not JsonObject a) return res;
        var asked = a["questions"] != null ? List(a["questions"]) : a["question"] != null ? new JsonArray(a.DeepClone()) : new JsonArray();
        foreach (var q in asked.OfType<JsonObject>().Take(MaxQuestions))
        {
            var text = Text(q["question"], 500);
            if (text == "") continue;
            var options = new JsonArray();
            foreach (var o in List(q["options"]))
            {
                var label = Text(o is JsonObject x ? x["label"] : o, 120);
                if (label != "" && options.Count < MaxOptions)
                    options.Add(new JsonObject { ["label"] = label, ["description"] = Text((o as JsonObject)?["description"], 300) });
            }
            res.Add(new JsonObject { ["question"] = text, ["multiple"] = True(q["multiple"]), ["options"] = options });
        }
        return res;
    }

    /// <summary>
    /// The answers ([{choices: [option index], text}], one per question; null = the user skipped) as text for the model,
    /// and as [{q, a}] for the screens. Answers can come from the web: anything that is not one of the options is ignored.
    /// </summary>
    public static (string Text, JsonArray Asked) Answers(JsonArray questions, JsonArray? answers)
    {
        var asked = new JsonArray();
        for (int i = 0; i < questions.Count; i++)
        {
            var q = questions[i]!;
            var options = q["options"]!.AsArray();
            var a = answers != null && i < answers.Count ? answers[i] as JsonObject : null;
            var picked = (a?["choices"] as JsonArray ?? new()).Select(c => c is JsonValue v && v.TryGetValue<int>(out var n) ? n : -1)
                .Where(n => n >= 0 && n < options.Count).Distinct().OrderBy(n => n).ToList();
            if (!q["multiple"]!.GetValue<bool>()) picked = picked.Take(1).ToList();
            var parts = picked.Select(n => options[n]!["label"]!.ToString()).ToList();
            if (Text(a?["text"], 2000) is { Length: > 0 } own) parts.Add(own);
            asked.Add(new JsonObject { ["q"] = q["question"]!.ToString(), ["a"] = string.Join(", ", parts) });
        }
        if (asked.All(x => x!["a"]!.ToString() == ""))
            return ("L'utilisateur n'a pas répondu. Continue avec le choix le plus raisonnable et dis lequel tu as fait.", asked);
        return ("Réponses de l'utilisateur :\n" + string.Join("\n", asked.Select(x => $"- {x!["q"]} → {(x["a"]!.ToString() is { Length: > 0 } t ? t : "(pas de réponse : à toi de choisir)")}")), asked);
    }

    // ------------------------------------------------------------------ the list of tasks

    public static JsonArray Tasks(JsonNode? args)
    {
        var res = new JsonArray();
        foreach (var t in List((args as JsonObject)?["tasks"]))
        {
            var title = Text(t is JsonObject x ? x["title"] : t, 200);
            if (title == "" || res.Count >= MaxTasks) continue;
            res.Add(new JsonObject
            {
                ["title"] = title,
                ["status"] = Text((t as JsonObject)?["status"], 20) switch { "done" or "completed" => "done", "in_progress" => "in_progress", _ => "pending" },
            });
        }
        return res;
    }

    public static string TasksResult(JsonNode? args)
    {
        var list = Tasks(args);
        return list.Count == 0 ? "Liste de tâches retirée." : $"Liste affichée : {list.Count(t => t!["status"]!.ToString() == "done")}/{list.Count} terminées.";
    }

    // ------------------------------------------------------------------ /todo: the user changes the list

    /// <summary>A list written by the user. Kept like the agent's (camra.fr shows it, a rewind takes it back), but never sent to the model as its own words.</summary>
    public static bool ByUser(JsonNode? message) => (message as JsonObject)?["byUser"] != null;

    /// <summary>Two changes in a row make one. Returns the index of the first message written, and the messages from there.</summary>
    public static JsonObject SetTasks(Session s, JsonArray tasks)
    {
        var args = new JsonObject { ["tasks"] = Tasks(new JsonObject { ["tasks"] = tasks.DeepClone() }) };
        var id = "todo_" + Guid.NewGuid().ToString("N")[..12];
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var added = new JsonArray(
            new JsonObject
            {
                ["role"] = "assistant", ["content"] = "", ["byUser"] = true, ["ts"] = now,
                ["tool_calls"] = new JsonArray(new JsonObject { ["id"] = id, ["type"] = "function", ["function"] = new JsonObject { ["name"] = TasksTool, ["arguments"] = args.ToJsonString() } }),
            },
            new JsonObject { ["role"] = "tool", ["tool_call_id"] = id, ["name"] = TasksTool, ["byUser"] = true, ["ts"] = now, ["content"] = "Liste modifiée par l'utilisateur lui-même." });
        lock (s)
        {
            var at = s.Messages.Count;
            if (at >= 2 && ByUser(s.Messages[at - 1]) && ByUser(s.Messages[at - 2]))
            {
                at -= 2;
                s.Messages.RemoveAt(at + 1);
                s.Messages.RemoveAt(at);
            }
            foreach (var m in added) s.Messages.Add(m!.DeepClone());
            return new JsonObject { ["index"] = at, ["messages"] = added };
        }
    }

    /// <summary>The list of the last update_tasks call, and the message it is in (-1 = none).</summary>
    internal static JsonArray? Latest(IReadOnlyList<JsonNode?> messages, out int index)
    {
        for (index = messages.Count - 1; index >= 0; index--)
            if ((messages[index] as JsonObject)?["tool_calls"] is JsonArray calls)
                foreach (var c in calls.Reverse())
                    if (c?["function"]?["name"]?.ToString() == TasksTool)
                        try { return Tasks(JsonNode.Parse(c["function"]!["arguments"]?.ToString() ?? "")); } catch { }
        return null;
    }
}
