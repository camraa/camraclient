using System.Text.Json;
using System.Text.Json.Nodes;

namespace CamraClient;

/// <summary>
/// Conversations brought from ChatGPT or Claude. The page reads the archive (wwwroot/import.js) and sends the ones chosen here;
/// "team": a conversation shared by a colleague (wwwroot/team.js), continued in a copy; its "via" mark limits it (Spaces.Foreign).
/// They are kept on this PC like the others, and the sync sends them to the account. Same rules as CAMRA Web (camra-api, web-routes.js).
/// </summary>
public static class Import
{
    static readonly HashSet<string> Sources = new() { "chatgpt", "claude", "team" };

    /// <summary>Imported and never continued in Camra.</summary>
    public static bool Untouched(Session s)
    {
        lock (s) return s.Messages.Count > 0 && s.Messages.All(m => Sources.Contains(m?["via"]?.ToString() ?? ""));
    }

    /// <summary>{ results: { id: added | updated | kept }, sessions: [summaries of what was written] }. Importing twice makes no copy.</summary>
    public static JsonObject Add(string from, JsonArray sessions)
    {
        if (!Sources.Contains(from)) throw new ArgumentException("Source d'import inconnue.");
        var results = new JsonObject();
        var written = new JsonArray();
        foreach (var x in sessions)
        {
            if (Read(from, x) is not { } s) continue;
            var old = Store.Instance.Peek(s.Id);
            // a more recent archive only replaces what was not continued here
            if (old != null && (old.UpdatedAt >= s.UpdatedAt || !Untouched(old))) { results[s.Id] = "kept"; continue; }
            if (old != null) (s.SyncAccount, s.Archived, s.Pinned) = (old.SyncAccount, old.Archived, old.Pinned);
            Store.Instance.ImportSession(s, keepInCache: false);
            results[s.Id] = old == null ? "added" : "updated";
            written.Add(Store.Summary(s));
        }
        return new JsonObject { ["results"] = results, ["sessions"] = written };
    }

    static Session? Read(string from, JsonNode? x)
    {
        var id = x?["id"]?.ToString() ?? "";
        if (id.Length is 0 or > 32 || !id.All(char.IsAsciiLetterOrDigit) || x!["messages"] is not JsonArray list) return null;
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        long At(JsonNode? n) => n is JsonValue v && v.TryGetValue<long>(out var t) && t > 0 ? Math.Min(t, now) : 0;
        var updated = At(x["updatedAt"]);
        if (updated == 0) return null;
        var messages = new JsonArray();
        foreach (var m in list)
        {
            var role = m?["role"]?.ToString();
            if (role is not ("user" or "assistant") || m!["content"] is not JsonValue c || !c.TryGetValue<string>(out var text) || string.IsNullOrWhiteSpace(text)) continue;
            var o = new JsonObject { ["role"] = role, ["content"] = text, ["ts"] = At(m["ts"]) is > 0 and var ts ? ts : updated, ["via"] = from };
            if (role == "assistant" && m["model"]?.ToString() is { Length: > 0 } model) o["model"] = model;
            messages.Add(o);
        }
        if (messages.Count == 0) return null;
        var title = x["title"]?.ToString().Trim() ?? "";
        return new Session
        {
            Id = id, Title = title == "" ? (from switch { "claude" => "Claude", "team" => "Conversation", _ => "ChatGPT" }) : title, Model = Store.Sold(""), Mode = "chat",
            CreatedAt = At(x["createdAt"]) is > 0 and var created ? created : updated, UpdatedAt = updated, Messages = messages,
        };
    }
}
