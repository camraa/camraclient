using System.Text.Json.Nodes;

namespace CamraClient;

/// <summary>
/// "Revenir ici": go back to one of the user's messages. The conversation is cut just before that message
/// (its text goes back into the input box to edit and resend) and, if asked, the files the agent changed since then
/// are restored from the snapshots in Changes. Commands the agent ran (run_command) cannot be undone: the UI says so.
/// </summary>
public static class Rewind
{
    static JsonNode? UserMessage(Session s, int index)
    {
        JsonNode? m;
        lock (s) m = index >= 0 && index < s.Messages.Count ? s.Messages[index] : null;
        if (m == null) throw new Exception("Message introuvable : recharge la conversation.");
        if (m["role"]?.ToString() != "user" || m["shell"] != null) throw new Exception("On ne peut revenir qu'à un message que tu as envoyé.");
        return m;
    }

    /// <summary>What a rewind to message <paramref name="index"/> would undo.</summary>
    public static JsonObject Info(Session s, int index)
    {
        UserMessage(s, index);
        int messages, commands = 0;
        lock (s)
        {
            messages = s.Messages.Count - index;
            for (int i = index; i < s.Messages.Count; i++)
                if (s.Messages[i]?["tool_calls"] is JsonArray calls)
                    commands += calls.Count(c => c?["function"]?["name"]?.ToString() == "run_command");
        }
        var files = Changes.ActiveAfter(s.Id, index);
        return new JsonObject
        {
            ["messages"] = messages,
            ["files"] = new JsonArray(files.Take(30).Select(f => (JsonNode)f).ToArray()),
            ["fileCount"] = files.Count,
            ["commands"] = commands,
        };
    }

    /// <summary>Cuts the conversation before message <paramref name="index"/>; returns that message's content and the number of files restored.</summary>
    public static JsonObject To(Session s, int index, bool restoreFiles)
    {
        UserMessage(s, index);
        var restored = Changes.RewindAfter(s.Id, index, restoreFiles);
        JsonNode? content;
        lock (s)
        {
            content = s.Messages[index]?["content"]?.DeepClone();
            while (s.Messages.Count > index) s.Messages.RemoveAt(s.Messages.Count - 1);
            // a compaction summary or a background checkpoint that covers removed messages is no longer true
            if (s.SummaryUpTo > index) { s.Summary = ""; s.SummaryUpTo = 0; }
            if (s.PrepUpTo > index || s.PrepBase >= index) { s.PrepSummary = ""; s.PrepUpTo = 0; s.PrepBase = -1; }
            Guided.Rewound(s, index);
            Goals.Rewound(s, index);
        }
        return new JsonObject { ["content"] = content, ["restored"] = restored };
    }

    /// <summary>A new conversation with the messages before <paramref name="index"/>. The original does not change, nor do the files.</summary>
    /// <param name="edit">The message at index is going to be rewritten: it must be one of the user's.</param>
    public static Session Branch(Session s, int index, bool edit)
    {
        if (edit) UserMessage(s, index);
        var messages = new JsonArray();
        lock (s)
        {
            if (index < 0 || index > s.Messages.Count) throw new Exception("Message introuvable : recharge la conversation.");
            // never between a tool call and its result: the API refuses such a conversation
            if (index > 0 && index < s.Messages.Count && s.Messages[index]?["role"]?.ToString() == "tool") throw new Exception("On ne peut pas repartir du milieu d'une étape de l'agent.");
            for (int i = 0; i < index; i++)
            {
                var m = s.Messages[i]?.DeepClone();
                (m as JsonObject)?.Remove("usage"); // paid once, in the original: not counted twice in the usage page
                messages.Add(m);
            }
        }
        var b = Store.Instance.CreateSession(s.Worktree != "" ? s.WorktreeRoot : s.Cwd, s.Private);
        (b.Model, b.Mode, b.Effort, b.Style, b.BranchOf, b.Messages) = (s.Model, s.Mode, s.Effort, s.Style, s.Id, messages);
        if (index > 0 && !s.Private) b.Title = "⑂ " + (s.Title.StartsWith("⑂ ", StringComparison.Ordinal) ? s.Title[2..] : s.Title);
        if (s.Summary != "" && s.SummaryUpTo <= index) (b.Summary, b.SummaryUpTo) = (s.Summary, s.SummaryUpTo);
        Store.Instance.SaveSession(b);
        return b;
    }

    /// <summary>/clear: empties the conversation. Files stay as they are, and a later rewind no longer goes back past this point.</summary>
    public static void Clear(Session s)
    {
        Changes.RewindAfter(s.Id, -1, false);
        lock (s)
        {
            s.Messages = new JsonArray();
            s.Summary = ""; s.SummaryUpTo = 0;
            s.PrepSummary = ""; s.PrepUpTo = 0; s.PrepBase = -1;
            s.Guided = null;
            s.Goal = null;
        }
    }
}
