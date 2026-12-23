using System.Text.Json.Nodes;

namespace CamraClient;

/// <summary>
/// Several agents at once, each in its own git worktree: the same task given to each (keep the best version),
/// or one task per agent (keep them one after the other). Git side: Features.Worktree*.
/// </summary>
public static class ParallelAgents
{
    public const int Max = 4;

    /// <summary>One copy and one conversation per agent. If a copy fails, the ones already made are removed.</summary>
    public static async Task<List<(Session Session, string Text)>> Create(string cwd, List<(string Model, string Text)> agents, bool split)
    {
        if (agents.Any(a => a.Text.Trim() == "")) throw new Exception("Écris la tâche à confier aux agents.");
        if (agents.Count < 2) throw new Exception("Choisis au moins deux agents.");
        var store = Store.Instance;
        var id = Guid.NewGuid().ToString("N")[..8];
        var res = new List<(Session, string)>();
        try
        {
            foreach (var (model, text) in agents.Take(Max))
            {
                var n = res.Count + 1;
                var wt = await Features.WorktreeCreate(cwd, $"agent{n}-{model}");
                var s = store.CreateSession(wt["path"]!.ToString());
                s.Model = model;
                s.Mode = "agent";
                s.Worktree = wt["path"]!.ToString();
                s.WorktreeBranch = wt["branch"]!.ToString();
                s.WorktreeRoot = wt["root"]!.ToString();
                s.WorktreeBase = wt["base"]!.ToString();
                s.ParallelId = id;
                s.ParallelSplit = split;
                var title = text.Trim().Replace('\n', ' ');
                s.Title = $"[{n}] " + (title.Length > 40 ? title[..40] + "…" : title);
                store.SaveSession(s);
                res.Add((s, text.Trim()));
            }
        }
        catch
        {
            foreach (var (s, _) in res)
            {
                try { await Features.WorktreeRemove(s, true); } catch { }
                store.DeleteSession(s.Id);
            }
            throw;
        }
        return res;
    }

    /// <summary>What each agent of a group changed since its starting point, committed or not.</summary>
    public static async Task<JsonArray> Status(string id, Func<string, bool> running)
    {
        var res = new JsonArray();
        if (id == "") return res;
        var group = Store.Instance.ListSessions().Where(x => x["parallelId"]?.ToString() == id && x["worktree"]?.ToString() is { Length: > 0 })
            .OrderBy(x => (long)x["createdAt"]!).Select(x => Store.Instance.GetSession(x["id"]!.ToString())).OfType<Session>().ToList();
        foreach (var (s, stat) in group.Zip(await Task.WhenAll(group.Select(Stat))))
        {
            var o = Store.Summary(s);
            o["running"] = running(s.Id);
            o["files"] = stat.Files;
            o["added"] = stat.Added;
            o["removed"] = stat.Removed;
            o["failed"] = s.Messages.LastOrDefault()?["error"] != null;
            res.Add(o);
        }
        return res;
    }

    static string Base(Session s) => s.WorktreeBase != "" ? s.WorktreeBase : "HEAD";

    static async Task<(int Files, int Added, int Removed)> Stat(Session s)
    {
        if (!Directory.Exists(s.Worktree)) return default;
        var (code, o) = await Features.Git(s.Worktree, "diff", "--numstat", Base(s));
        if (code != 0) return default;
        int files = 0, added = 0, removed = 0;
        foreach (var f in o.Split('\n').Select(l => l.Split('\t')).Where(f => f.Length >= 3))
        {
            files++;
            added += int.TryParse(f[0], out var a) ? a : 0;   // "-" for a binary file
            removed += int.TryParse(f[1], out var r) ? r : 0;
        }
        var (_, u) = await Features.Git(s.Worktree, "-c", "core.quotepath=off", "ls-files", "--others", "--exclude-standard");
        foreach (var f in u.Split('\n', StringSplitOptions.RemoveEmptyEntries).Take(500))
        {
            files++;
            try { var p = Path.Combine(s.Worktree, f.Trim()); if (new FileInfo(p).Length < 1_000_000) added += TextFile.Lines(TextFile.Read(p).Text).Count; } catch { }
        }
        return (files, added, removed);
    }

    public static Task<string> Diff(Session s) => s.Worktree == "" ? throw new Exception("Cette conversation n'utilise pas de copie de travail.") : Features.GitDiff(s.Worktree, null, Base(s));
}
