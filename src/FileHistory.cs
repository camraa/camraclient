using System.Collections.Concurrent;
using System.Text.Json.Nodes;

namespace CamraClient;

/// <summary>
/// Every file the agent created, changed or moved, in all the projects. Nothing more is recorded: the list is read from the changes kept for
/// each conversation (Changes.cs), so it covers the past, and disappears with the conversation. A private conversation has no file on this PC: it is never here.
/// </summary>
internal static class FileHistory
{
    const int Page = 60, MaxChanges = 40;
    const string Copies = ".camra-worktrees"; // Features.WorktreeCreate
    static readonly StringComparer Paths = StringComparer.OrdinalIgnoreCase; // the same as Changes

    sealed record Change(string Id, string Path, string From, bool Existed, long At, int Index, string Tool, bool Reverted, bool Dropped);
    /// <param name="Root">Original project of a conversation that worked in a copy, "" otherwise.</param>
    sealed record Talk(string Id, (long, long) Stamp, string Title, string Project, string Root, List<Change> Changes);
    sealed class Item { public string Path = ""; public bool Copy, Gone; public readonly List<(Talk Talk, Change Change, bool Gone)> Changes = []; }

    static readonly ConcurrentDictionary<string, Talk> Cache = new();

    static Talk? Read(string id)
    {
        var stamp = (Store.Instance.Stamp(id), Changes.Stamp(id));
        if (Cache.TryGetValue(id, out var known) && known.Stamp == stamp) return known;
        if (Store.Instance.Peek(id) is not { Private: false } s) return null;
        var list = Changes.List(id).Select(c => c!).Select(c => new Change((string)c["id"]!, (string)c["path"]!, (string)c["from"]!, (bool)c["existed"]!, (long)c["ts"]!, (int)c["msgIndex"]!, (string)c["tool"]!, (bool)c["reverted"]!, (bool)c["dropped"]!)).ToList();
        return Cache[id] = new Talk(id, stamp, s.Title, s.Project, s.WorktreeRoot != "" ? s.Project : "", list);
    }

    static List<Talk> Talks()
    {
        var ids = Store.Instance.SessionIds().Where(id => Changes.Stamp(id) != 0).ToList();
        foreach (var gone in Cache.Keys.Except(ids).ToList()) Cache.TryRemove(gone, out _);
        return ids.Select(Read).OfType<Talk>().ToList();
    }

    /// <summary>A file written in a copy of the project: the folder of the copy, and the same file in the project. null = not in a copy.</summary>
    static (string Copy, string Real)? InCopy(Talk t, string path)
    {
        if (t.Root == "") return null;
        var parts = path.Split('/', '\\');
        var i = Array.FindIndex(parts, p => Paths.Equals(p, Copies));
        if (i < 0 || i + 2 >= parts.Length) return null;
        var rest = string.Join(Path.DirectorySeparatorChar, parts[(i + 2)..]);
        return (path[..(path.Length - rest.Length - 1)], Path.Combine(t.Root, rest));
    }

    /// <summary>Where the file is now. Once the copy of the project is removed, the file of the project itself.</summary>
    static (string Path, bool Copy, bool Gone) Place(Talk t, string path) => InCopy(t, path) is not { } c ? (path, false, false) : Directory.Exists(c.Copy) ? (path, true, false) : (c.Real, true, true);

    static List<Item> Build(List<Talk> talks)
    {
        var all = new Dictionary<string, Item>(Paths);
        foreach (var (t, c) in talks.SelectMany(t => t.Changes.Select(c => (t, c))).OrderBy(x => x.c.At))
        {
            // a move that was undone: the file is back where it was
            var (path, copy, gone) = Place(t, c.From != "" && c.Reverted ? c.From : c.Path);
            if (!all.TryGetValue(path, out var item)) all[path] = item = new Item { Path = path };
            // the history follows a file that was moved
            if (c.From != "" && !c.Reverted && Place(t, c.From).Path is var from && !Paths.Equals(from, path) && all.Remove(from, out var before)) item.Changes.AddRange(before.Changes);
            (item.Copy, item.Gone) = (copy, gone);
            item.Changes.Add((t, c, gone));
        }
        return all.Values.ToList();
    }

    static string What(Change c) => c.From != "" ? "move" : c.Existed ? "edit" : "new";
    /// <summary>new, edit, move, or undone when nothing of what the agent did is left.</summary>
    static string Kind(Item i)
    {
        var live = i.Changes.Where(c => !c.Change.Reverted).Select(c => What(c.Change)).ToList();
        return live.Count == 0 ? "undone" : live[0] == "new" ? "new" : live.All(k => k == "move") ? "move" : "edit";
    }

    static bool Inside(string folder, string path) => path.StartsWith(Path.EndsInDirectorySeparator(folder) ? folder : folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    /// <summary>{ files, more, projects }, the most recent first. project: null = all, "" = the files outside of every project.</summary>
    public static JsonObject List(string kind, string query, string? project, int offset)
    {
        var talks = Talks();
        // the conversation may have changed folder since: the closest known project
        var known = talks.Select(t => t.Project).Where(p => p != "").Distinct(Paths).OrderByDescending(p => p.Length).ToList();
        var words = Search.Fold(query.Normalize()).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Distinct().Take(8).ToArray();
        var all = Build(talks).Select(i =>
        {
            var real = InCopy(i.Changes[^1].Talk, i.Path)?.Real ?? i.Path;
            return (Item: i, Real: real, Project: known.Find(p => Inside(p, real)) ?? "", Kind: Kind(i), Last: i.Changes[^1]);
        }).Where(x =>
        {
            if (kind != "" && x.Kind != kind) return false;
            if (words.Length == 0) return true;
            var flat = Search.Fold(string.Join(' ', x.Item.Changes.Select(c => c.Talk.Title).Distinct().Prepend(x.Real)).Normalize());
            return words.All(w => flat.Contains(w, StringComparison.Ordinal));
        }).ToList();
        var projects = all.GroupBy(x => x.Project, Paths).OrderBy(g => g.Key == "").ThenBy(g => Path.GetFileName(g.Key), Paths)
            .Select(g => (JsonNode)new JsonObject { ["path"] = g.Key, ["count"] = g.Count() }).ToArray();
        if (project != null) all = all.Where(x => Paths.Equals(x.Project, project)).ToList();
        offset = Math.Max(0, offset);
        var page = all.OrderByDescending(x => x.Last.Change.At).Skip(offset).Take(Page).Select(x => (JsonNode)new JsonObject
        {
            ["path"] = x.Item.Path, ["name"] = Path.GetFileName(x.Item.Path), ["project"] = x.Project, ["rel"] = x.Project == "" ? x.Real : Path.GetRelativePath(x.Project, x.Real),
            ["kind"] = x.Kind, ["copy"] = x.Item.Copy, ["exists"] = File.Exists(x.Item.Path), ["opens"] = Work.CanOpen(x.Item.Path), ["at"] = x.Last.Change.At, ["count"] = x.Item.Changes.Count,
            ["changes"] = new JsonArray(Enumerable.Reverse(x.Item.Changes).Take(MaxChanges).Select(c => (JsonNode)new JsonObject
            {
                ["conversation"] = c.Talk.Id, ["title"] = c.Talk.Title, ["id"] = c.Change.Id, ["what"] = What(c.Change), ["tool"] = c.Change.Tool, ["at"] = c.Change.At, ["index"] = c.Change.Index,
                ["from"] = c.Change.From, ["reverted"] = c.Change.Reverted, ["dropped"] = c.Change.Dropped, ["gone"] = c.Gone,
            }).ToArray()),
        });
        return new JsonObject { ["files"] = new JsonArray(page.ToArray()), ["more"] = all.Count > offset + Page, ["projects"] = new JsonArray(projects) };
    }

    /// <summary>A click on the list: only the file of one of these changes, never a path chosen by the page.</summary>
    public static bool Open(string conversation, string id, bool reveal) { Work.Show(Find(conversation, id), reveal); return true; }

    internal static string Find(string conversation, string id)
    {
        var path = Build(Talks()).Find(i => i.Changes.Any(c => c.Talk.Id == conversation && c.Change.Id == id))?.Path ?? throw new Exception("Modification introuvable.");
        return File.Exists(path) ? path : throw new Exception("Ce fichier n'est plus là : il a été déplacé ou supprimé.");
    }
}
