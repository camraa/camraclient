using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace CamraClient;

/// <summary>
/// The library: the artifacts, files and images of the conversations kept on this PC, with or without an account. Same list as
/// CAMRA Web (camra-api, artifacts.js itemsOf). The files of the projects are added by the page (wwwroot/items.js).
/// </summary>
internal static class Items
{
    const int Page = 60;
    static readonly Regex FileBlock = new(@"(?:^|\n\n)Fichier joint : ([^\n]+)\n```\n([\s\S]*?)\n```(?=\n\nFichier joint : |\n\n\[Skill «|\s*\z)");

    sealed record Entry(long Stamp, string Title, long UpdatedAt, List<JsonObject> List);
    static readonly ConcurrentDictionary<string, Entry> Cache = new();          // names and places only, never the content

    static IEnumerable<JsonNode?> Parts(JsonNode m) => m["content"] is JsonArray a ? a : [];
    static string Text(JsonNode m) => m["content"] is JsonArray
        ? string.Join("\n\n", Parts(m).Where(p => p?["type"]?.ToString() == "text").Select(p => p!["text"]?.ToString()))
        : m["content"]?.ToString() ?? "";
    static List<(string Name, string Text)> Files(JsonNode m) => FileBlock.Matches(Text(m)).Select(x => (x.Groups[1].Value.Split('/', '\\')[^1], x.Groups[2].Value)).ToList();
    static List<string> Images(JsonNode m) => Parts(m).Where(p => p?["type"]?.ToString() == "image_url").Select(p => p!["image_url"]?["url"]?.ToString() ?? "").Where(u => u.StartsWith("data:image/", StringComparison.Ordinal)).ToList();
    static bool Shown(JsonNode? m) => m is JsonObject && m["error"] == null && m["shell"] == null && m["role"]?.ToString() is "user" or "assistant";

    /// <summary>{ k: "art", type, id, name, i, size, v, at } (the last version), { k: "file", name, i, n, size, at }, { k: "img", i, n, at }.</summary>
    public static List<JsonObject> Of(JsonArray messages)
    {
        var arts = new Dictionary<string, JsonObject>();
        var rest = new List<JsonObject>();
        for (int i = 0; i < messages.Count; i++)
        {
            if (!Shown(messages[i])) continue;
            var m = messages[i]!;
            long at = m["ts"] is JsonValue t && t.TryGetValue<long>(out var ts) ? ts : 0;
            if (m["role"]!.ToString() == "assistant" || Artifacts.IsManual(m))
            {
                foreach (var a in Artifacts.Parse(Text(m)))
                    arts[a.Id] = new JsonObject { ["k"] = "art", ["type"] = a.Type, ["id"] = a.Id, ["name"] = a.Title, ["i"] = i, ["size"] = a.Code.Length, ["v"] = (arts.GetValueOrDefault(a.Id)?["v"]?.GetValue<int>() ?? 0) + 1, ["at"] = at };
                continue;
            }
            var files = Files(m);
            for (int n = 0; n < files.Count; n++) rest.Add(new JsonObject { ["k"] = "file", ["name"] = files[n].Name, ["i"] = i, ["n"] = n, ["size"] = files[n].Text.Length, ["at"] = at });
            for (int n = 0, count = Images(m).Count; n < count; n++) rest.Add(new JsonObject { ["k"] = "img", ["i"] = i, ["n"] = n, ["at"] = at });
        }
        return arts.Values.Concat(rest).ToList();
    }

    static Entry? Read(string id)
    {
        var stamp = Store.Instance.Stamp(id);
        if (Cache.TryGetValue(id, out var known) && known.Stamp == stamp) return known;
        if (Store.Instance.Peek(id) is not { } s) return null;
        lock (s) return Cache[id] = new Entry(stamp, s.Title, s.UpdatedAt, Of(s.Messages));
    }

    /// <summary>{ items, more }, the most recent first. extra: the files of the projects, already in this form.</summary>
    public static JsonObject List(string kind, string query, int offset, JsonArray? extra = null)
    {
        var words = Search.Fold(query.Normalize()).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Distinct().Take(8).ToArray();
        var ids = Store.Instance.SessionIds();
        foreach (var gone in Cache.Keys.Except(ids).ToList()) Cache.TryRemove(gone, out _);
        var all = new List<(long At, JsonObject Item, string? From, string Title)>();
        bool Fits(string? name, string title) => words.Length == 0 || Search.Fold($"{name} {title}".Normalize()) is var flat && words.All(w => flat.Contains(w, StringComparison.Ordinal));
        foreach (var id in ids)
            if (Read(id) is { } e)
                foreach (var x in e.List)
                    if ((kind == "" || x["k"]!.ToString() == kind) && Fits(x["name"]?.ToString(), e.Title))
                        all.Add((x["at"]!.GetValue<long>() is > 0 and var at ? at : e.UpdatedAt, x, id, e.Title));
        foreach (var x in extra?.OfType<JsonObject>() ?? [])
            if ((kind == "" || x["k"]?.ToString() == kind) && Fits(x["name"]?.ToString(), x["title"]?.ToString() ?? ""))
                all.Add((x["at"] is JsonValue v && v.TryGetValue<long>(out var at) ? at : 0, x, null, ""));
        offset = Math.Max(0, offset);
        var page = all.OrderByDescending(x => x.At).Skip(offset).Take(Page).Select(x =>
        {
            var o = (JsonObject)x.Item.DeepClone();
            o["at"] = x.At;
            if (x.From != null) { o["conversation"] = x.From; o["title"] = x.Title; }
            return (JsonNode)o;
        });
        return new JsonObject { ["items"] = new JsonArray(page.ToArray()), ["more"] = all.Count > offset + Page };
    }

    /// <summary>The content of a file or an image: { name, text } or { url }.</summary>
    public static JsonObject Get(string conversation, int index, string kind, int n)
    {
        var s = Store.Instance.SessionIds().Contains(conversation) ? Store.Instance.Peek(conversation) : null;
        if (s != null)
            lock (s)
                if (index >= 0 && index < s.Messages.Count && n >= 0 && Shown(s.Messages[index]) && s.Messages[index] is { } m && m["role"]!.ToString() == "user")
                {
                    if (kind == "img") { if (Images(m) is var l && n < l.Count) return new JsonObject { ["url"] = l[n] }; }
                    else if (Files(m) is var f && n < f.Count) return new JsonObject { ["name"] = f[n].Name, ["text"] = f[n].Text };
                }
        throw new Exception("Cet élément n'existe plus.");
    }
}
