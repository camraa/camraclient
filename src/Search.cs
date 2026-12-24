using System.Collections.Concurrent;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace CamraClient;

/// <summary>
/// Search in every message of the conversations kept on this PC, with or without an account. Same rules as CAMRA Web
/// (camra-api, library.js): every word must be there, whatever the case and the accents. Searched: the title, what the user typed,
/// the names of the attached files and the answers; not the content of the files, the reasoning or the tools.
/// </summary>
public static class Search
{
    const int MaxResults = 30, MaxWords = 8, CacheLimit = 20_000_000;     // characters kept in memory, all conversations together

    sealed record Part(int Index, string Text, string Flat);
    sealed record Entry(long Stamp, string Title, string FlatTitle, long UpdatedAt, List<Part> Parts, int Size);

    static readonly ConcurrentDictionary<string, Entry> Cache = new();
    static readonly Regex FileBlock = new(@"(?:^|\n\n)Fichier joint : ([^\n]+)\n```\n[\s\S]*?\n```(?=\n\nFichier joint : |\n\n\[Skill «|\s*$)");

    /// <summary>Lower case without accents, each character staying at its place: a position in the result is a position in the text.</summary>
    public static string Fold(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var ch in s)
        {
            var c = char.ToLowerInvariant(ch);
            if (c > 127 && !char.IsSurrogate(c) && c.ToString().Normalize(NormalizationForm.FormD) is { Length: > 1 } d && d.Skip(1).All(x => x is >= '\u0300' and <= '\u036f')) c = d[0];
            sb.Append(c);
        }
        return sb.ToString();
    }

    internal static string TextOf(JsonNode m)
    {
        var text = m["content"] is JsonArray parts
            ? string.Join("\n", parts.Where(p => p?["type"]?.ToString() == "text").Select(p => p!["text"]?.ToString()))
            : m["content"]?.ToString() ?? "";
        if (m["role"]?.ToString() != "user") return text;
        if (text.IndexOf("\n\n[Skill «", StringComparison.Ordinal) is var i and >= 0) text = text[..i];
        var names = new List<string>();
        text = FileBlock.Replace(text, x => { names.Add(Path.GetFileName(x.Groups[1].Value)); return ""; });
        return string.Join("\n", names.Prepend(text));
    }

    static Entry? Read(string id)
    {
        var stamp = Store.Instance.Stamp(id);
        if (Cache.TryGetValue(id, out var known) && known.Stamp == stamp) return known;
        var s = Store.Instance.Peek(id);
        if (s == null) return null;
        var parts = new List<Part>();
        lock (s)
            for (int i = 0; i < s.Messages.Count; i++)
            {
                if (s.Messages[i] is not JsonObject m || m["error"] != null || m["shell"] != null || m["role"]?.ToString() is not ("user" or "assistant")) continue;
                var text = TextOf(m).Trim().Normalize();
                if (text != "") parts.Add(new Part(i, text, Fold(text)));
            }
        var e = new Entry(stamp, s.Title, Fold(s.Title.Normalize()), s.UpdatedAt, parts, parts.Sum(p => p.Text.Length));
        if (Cache.Where(x => x.Key != id).Sum(x => (long)x.Value.Size) + e.Size <= CacheLimit) Cache[id] = e; else Cache.TryRemove(id, out _);
        return e;
    }

    /// <summary>{ items: [{ id, title, hits: [{ index, parts: [[text, found]] }] }] }, the most recent conversation first.</summary>
    public static JsonObject Run(string query)
    {
        var words = Fold(query.Normalize()).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Distinct().Take(MaxWords).ToArray();
        var found = new List<(long At, JsonObject Item)>();
        if (words.Sum(w => w.Length) >= 2)
            foreach (var id in Store.Instance.SessionIds())
            {
                if (Read(id) is not { } e || !words.All(w => e.FlatTitle.Contains(w, StringComparison.Ordinal) || e.Parts.Any(p => p.Flat.Contains(w, StringComparison.Ordinal)))) continue;
                var hits = e.Parts.Select(p => (Part: p, At: words.Select(w => p.Flat.IndexOf(w, StringComparison.Ordinal)).Where(n => n >= 0).ToArray()))
                    .Where(x => x.At.Length > 0).OrderByDescending(x => x.At.Length).ThenBy(x => x.Part.Index).Take(2)
                    .Select(x => (JsonNode)new JsonObject { ["index"] = x.Part.Index, ["parts"] = Passage(x.Part, words, x.At.Min()) });
                found.Add((e.UpdatedAt, new JsonObject { ["id"] = id, ["title"] = e.Title, ["hits"] = new JsonArray(hits.ToArray()) }));
            }
        return new JsonObject { ["items"] = new JsonArray(found.OrderByDescending(x => x.At).Take(MaxResults).Select(x => (JsonNode)x.Item).ToArray()) };
    }

    static JsonArray Passage(Part p, string[] words, int at)
    {
        int from = Math.Max(0, at - 50), to = Math.Min(p.Text.Length, at + 170), pos = from;
        var parts = new JsonArray();
        var plain = new StringBuilder(from > 0 ? "…" : "");
        void Flush() { if (plain.Length > 0) parts.Add(new JsonArray(plain.ToString(), false)); plain.Clear(); }
        while (pos < to)
        {
            var w = words.Where(x => string.CompareOrdinal(p.Flat, pos, x, 0, x.Length) == 0).MaxBy(x => x.Length);
            if (w == null) { plain.Append(p.Text[pos++]); continue; }
            Flush();
            parts.Add(new JsonArray(p.Text.Substring(pos, w.Length), true));
            pos += w.Length;
        }
        if (pos < p.Text.Length) plain.Append('…');
        Flush();
        return parts;
    }
}
