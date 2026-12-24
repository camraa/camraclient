using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace CamraClient;

/// <summary>
/// Artifacts (wwwroot/artifacts.js): what their frame may load, the names of the files saved from them, their versions edited by
/// hand and the questions they ask the AI. parse, Manual and the library (Items.cs) follow camra-api, artifacts.js: change both.
/// </summary>
internal static class Artifacts
{
    /// <summary>Only the empty page the artifact is written in (and its #anchors), never another address.</summary>
    public static bool MayLoad(string uri, string origin) =>
        uri.Split('#')[0].Equals(origin + "artifact.html", StringComparison.OrdinalIgnoreCase);

    /// <summary>File name proposed in the save dialog: always .html or .svg, whatever the page asks.</summary>
    public static string FileName(string? name)
    {
        var ext = Path.GetExtension(name ?? "").Equals(".svg", StringComparison.OrdinalIgnoreCase) ? ".svg" : ".html";
        var stem = string.Concat(Path.GetFileNameWithoutExtension(name ?? "").Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '-')).Trim('-');
        return (stem == "" ? "artifact" : stem[..Math.Min(stem.Length, 80)]) + ext;
    }

    /* ---------------------------------------------------------------- in the text of a message */
    public sealed record Item(string Type, string Id, string Title, string Code);

    static readonly Regex Fence = new(@"^\s*(`{3,}|~{3,})\s*(.*)$"), Info = new(@"^artifact(?:\s+(.*))?$", RegexOptions.IgnoreCase),
        Attr = new(@"([a-z]+)\s*=\s*(?:""([^""]*)""|'([^']*)'|(\S+))", RegexOptions.IgnoreCase), Type = new(@"^[a-z]{2,8}\z"), Nested = new(@"^\s*(?:`{3,}|~{3,})\s*\w");

    static string Cut(string s, int max) => s.Length <= max ? s : s[..max];

    /// <summary>The artifacts of a text. The code of a page may hold ``` as it likes; in the other types a block may be nested.</summary>
    public static List<Item> Parse(string text)
    {
        var found = new List<Item>();
        if (!text.Contains("artifact", StringComparison.OrdinalIgnoreCase)) return found;
        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            var m = Fence.Match(lines[i]);
            if (!m.Success) continue;
            var mark = m.Groups[1].Value;
            var info = Info.Match(m.Groups[2].Value.Trim());
            var a = new Dictionary<string, string>();
            if (info.Success)
                foreach (Match x in Attr.Matches(info.Groups[1].Value))
                    a[x.Groups[1].Value.ToLowerInvariant()] = x.Groups.Cast<Group>().Skip(2).First(g => g.Success).Value;
            string Of(string key) => a.GetValueOrDefault(key) ?? "";
            var type = (Of("type") is { Length: > 0 } t ? t : "html").ToLowerInvariant();
            bool Closes(string line) => line.Trim() is var x && x.Length >= mark.Length && x.All(c => c == mark[0]);
            bool nests = info.Success && type is not ("html" or "svg"), inside = false;
            int end = i + 1;
            for (; end < lines.Length; end++)
            {
                if (Closes(lines[end])) { if (!inside) break; inside = false; }
                else if (nests && !inside && lines[end].Trim().StartsWith(mark, StringComparison.Ordinal) && Nested.IsMatch(lines[end])) inside = true;
            }
            if (info.Success && Type.IsMatch(type))
            {
                var title = Cut((Of("title") is { Length: > 0 } n ? n : Of("id") is { Length: > 0 } d ? d : "Artifact").Trim(), 120);
                found.Add(new(type, Cut((Of("id") is { Length: > 0 } id ? id : title).ToLowerInvariant(), 80), title, string.Join('\n', lines[(i + 1)..end])));
            }
            i = end;
        }
        return found;
    }

    /* ---------------------------------------------------------------- a version edited by hand */
    const string Mark = "[Modifié à la main]\n";
    const int MaxCode = 500_000;

    public static bool IsManual(JsonNode? message) =>
        message?["role"]?.ToString() == "user" && message["content"] is JsonValue v && v.TryGetValue<string>(out var s) && s.StartsWith(Mark, StringComparison.Ordinal);

    /// <summary>The message that holds a version edited by hand: a line, then the whole block. Null when it is not one.</summary>
    public static string? Manual(JsonNode? a)
    {
        static string Word(JsonNode? v, int max) => Cut(Regex.Replace(v?.ToString() ?? "", @"[""\s\0]+", " ").Trim(), max);
        string type = a?["type"]?.ToString() ?? "", id = Word(a?["id"], 80).ToLowerInvariant(), title = Word(a?["title"], 120);
        if (!Type.IsMatch(type) || id == "" || a!["code"] is not JsonValue c || !c.TryGetValue<string>(out var code) || code.Length > MaxCode) return null;
        code = code.Replace("\0", "").Replace("\r\n", "\n").Replace('\r', '\n');
        var fence = new string('`', Regex.Matches(code, "`{3,}").Select(x => x.Length + 1).Append(3).Max());      // longer than any in the text
        return $"{Mark}{fence}artifact type={type} id=\"{id}\" title=\"{(title == "" ? id : title)}\"\n{code}\n{fence}";
    }

    /// <summary>Adds that version to the conversation. Edited again before anything else was said: it takes the place of the last one.</summary>
    public static JsonObject Edit(Session s, JsonNode? artifact)
    {
        var text = Manual(artifact) ?? throw new Exception("Ce document ne peut pas être enregistré.");
        var id = Parse(text)[0].Id;
        var msg = new JsonObject { ["role"] = "user", ["content"] = text, ["ts"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() };
        lock (s)
        {
            var last = s.Messages.Count - 1;
            // not one that a summary already covers
            if (last >= Math.Max(s.SummaryUpTo, s.PrepUpTo) && IsManual(s.Messages[last]) && Parse(s.Messages[last]!["content"]!.ToString()).FirstOrDefault()?.Id == id) s.Messages.RemoveAt(last);
            s.Messages.Add(msg);
            return new JsonObject { ["index"] = s.Messages.Count - 1, ["message"] = msg.DeepClone() };
        }
    }

    /* ---------------------------------------------------------------- a question asked by an artifact */
    const int MaxAsk = 60_000;
    static readonly ConcurrentDictionary<string, CancellationTokenSource> Asking = new();

    /// <summary>The request sent to the model: no tool, no memory, nothing of the conversation. Null when the question is not valid.</summary>
    public static JsonObject? Question(string model, string system, JsonArray? messages)
    {
        var list = messages?.Select(m => (Role: m?["role"]?.ToString(), Text: m?["content"] is JsonValue v && v.TryGetValue<string>(out var s) ? s : "")).ToList() ?? new();
        if (list.Count is 0 or > 40 || list.Any(m => m.Role is not ("user" or "assistant") || m.Text.Trim() == "") || list[^1].Role != "user" || list.Sum(m => m.Text.Length) + system.Length > MaxAsk) return null;
        var full = "Tu réponds à une mini-application ouverte par l'utilisateur. Donne seulement la réponse demandée, dans le format demandé." + (system.Trim() == "" ? "" : "\n\n" + system.Trim());
        return new JsonObject
        {
            ["model"] = Store.Sold(model), ["max_tokens"] = 16000, ["reasoning_effort"] = "low",
            ["messages"] = new JsonArray(list.Select(m => (JsonNode)new JsonObject { ["role"] = m.Role, ["content"] = m.Text }).Prepend(new JsonObject { ["role"] = "system", ["content"] = full }).ToArray()),
        };
    }

    /// <summary>Paid with the key of this app. The page only calls it once the person accepted (artifacts.js).</summary>
    public static async Task<JsonObject> Ask(string id, string model, string system, JsonArray? messages, Action<string> onText)
    {
        var payload = Question(model, system, messages) ?? throw new Exception("Cette question ne peut pas être envoyée à l'IA.");
        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(10));
        if (id == "" || Asking.Count >= 3 || !Asking.TryAdd(id, cts)) throw new Exception("L'IA répond déjà à cet artifact.");
        try
        {
            var r = await ApiClient.StreamChat(payload, onText, _ => { }, cts.Token);
            return new JsonObject { ["text"] = r.Content, ["model"] = payload["model"]!.ToString(), ["tokens"] = r.PromptTokens + r.CompletionTokens };
        }
        catch (OperationCanceledException) { throw new Exception("Arrêté."); }
        finally { Asking.TryRemove(id, out _); }
    }

    public static bool Stop(string id)
    {
        try { if (Asking.TryGetValue(id, out var c)) c.Cancel(); } catch (ObjectDisposedException) { }
        return true;
    }
}
