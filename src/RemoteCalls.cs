using System.Collections.Concurrent;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace CamraClient;

/// <summary>
/// What camra.fr/app/ may ask this PC directly, besides talking to the agent (Remote.cs): state, files, changes, git,
/// processes, tasks, terminal, update. Same rule as the agent's turns asked from the web: nothing outside
/// <see cref="Settings.RemoteFolder"/>, links and junctions refused (<see cref="Tools.Confine"/>).
/// Never available from the web: settings, keys, the choice of the folder, "always allow", automatic approval, MCP servers.
/// The terminal needs its own switch, off by default and only on this PC (<see cref="Settings.RemoteTerminal"/>).
/// </summary>
public sealed class RemoteCalls(Agent agent, Scheduler? scheduler, Bridge? bridge)
{
    const int MaxText = 150_000;       // characters of a file or a diff
    const int MaxSession = 500_000;    // JSON characters of a conversation
    static Settings St => Store.Instance.Settings;
    static string Root => St.RemoteFolder ?? "";

    sealed record ShellRun(string Id, Task<string> Task, long Start);
    readonly ConcurrentDictionary<string, ShellRun> _shell = new();

    static string S(JsonObject p, string k) => p[k] is JsonValue v ? v.ToString() : "";
    static bool B(JsonObject p, string k) => p[k] is JsonValue v && v.TryGetValue<bool>(out var b) && b;

    public async Task<JsonNode?> Run(string method, JsonObject p)
    {
        if (method is not ("state" or "update.check" or "update.install") && RemoteService.FolderProblem(Root) is { } problem) throw new Exception(problem);
        switch (method)
        {
            case "state": return State(B(p, "sessions"));

            case "session.get": return SessionJson(Sess(p));
            case "session.update": return UpdateSession(Sess(p), p);
            case "session.compact":
            {
                var s = Sess(p);
                Idle(s);
                _ = Task.Run(async () => { try { await agent.MaybeCompact(s, CancellationToken.None, true); } catch { } }); // can take a minute: the notice shows in the live view
                return true;
            }

            case "changes.list": return ChangesList(Root, Sess(p).Id);
            case "changes.diff": return ChangesDiff(Root, Sess(p).Id, S(p, "changeId"));
            case "changes.revert":
            {
                var s = Sess(p);
                Idle(s);
                return ChangesRevert(Root, s.Id, S(p, "changeId"));
            }

            case "files.list": return ListFolder(Root, S(p, "path"));
            case "files.read": return ReadFile(Root, S(p, "path"));

            case "git.status": return await GitStatus(Root, S(p, "path"));
            case "git.diff": return Cut(await Features.GitDiff(await Repo(Root, S(p, "path")), S(p, "file")));
            case "git.commit": return await Features.GitCommit(await Repo(Root, S(p, "path")), S(p, "message"));
            case "git.branch":
            {
                var name = S(p, "name");
                if (!Regex.IsMatch(name, @"^[A-Za-z0-9][A-Za-z0-9._/-]{0,99}\z")) throw new Exception("Nom de branche invalide.");
                return await Features.GitBranch(await Repo(Root, S(p, "path")), name, B(p, "create"));
            }

            case "proc.kill":
            {
                if (!Tools.Procs.TryGetValue(S(p, "id"), out var proc) || !RemoteService.Inside(Root, proc.Cwd)) throw new Exception("Processus introuvable.");
                return Tools.Kill(proc.Id);
            }

            case "tasks.run":
                return new JsonObject { ["session"] = scheduler!.Run(TaskOf(p).Id, remote: true) };
            case "tasks.toggle":
            {
                var t = TaskOf(p);
                var on = B(p, "on");
                // turning such a task on is a standing permission: only given on this PC
                if (on && t.AutoApprove) throw new Exception("Cette tâche agit sans demander d'autorisation : active-la sur le PC.");
                t.Enabled = on;
                Store.Instance.SaveSettings();
                bridge?.Emit("tasks.updated", Bridge.TasksJson());
                return true;
            }

            case "shell.run": return await Shell(S(p, "command"), S(p, "path"));
            case "shell.get": return await ShellWait(_shell.GetValueOrDefault(S(p, "run")) ?? throw new Exception("Commande introuvable."));

            case "update.check":
            {
                var i = await Updater.Check();
                return new JsonObject { ["current"] = i["current"]?.DeepClone(), ["latest"] = i["latest"]?.DeepClone(), ["available"] = i["available"]?.DeepClone() };
            }
            case "update.install":
            {
                if (agent.AnyRunning || !Tools.Procs.IsEmpty) throw new Exception("Le PC travaille : attends la fin avant de mettre à jour.");
                if ((await Updater.Check())["available"]?.GetValue<bool>() != true) return false;
                _ = Task.Run(async () => { try { if (await Updater.Install(null)) await bridge!.Quit(); } catch { } }); // restarts by itself, then reconnects
                return true;
            }

            default: throw new Exception("Commande inconnue de cette version de l'application.");
        }
    }

    // ------------------------------------------------------------------ conversations and tasks

    /// <summary>Works in the remote-control folder, or is a plain chat that the account already sees on the web.</summary>
    internal static bool Visible(string mode, string cwd) => RemoteService.Inside(Root, cwd) || (mode == "chat" && St.SyncEnabled);

    internal static bool Visible(Session s) => !s.Private && Visible(s.Mode, s.Cwd);

    static Session Sess(JsonObject p)
    {
        var s = Store.Instance.GetSession(S(p, "id"));
        if (s == null || !Visible(s)) throw new Exception("Conversation introuvable, ou hors du dossier de pilotage : ouvre-la sur le PC.");
        return s;
    }

    void Idle(Session s) { if (agent.IsRunning(s.Id)) throw new Exception("Une réponse est en cours."); }

    static ScheduledTask TaskOf(JsonObject p) =>
        St.Tasks.FirstOrDefault(t => t.Id == S(p, "task") && Visible(t.Mode, t.Cwd)) ?? throw new Exception("Tâche introuvable, ou hors du dossier de pilotage.");

    JsonObject State(bool sessions)
    {
        var ok = RemoteService.FolderProblem(Root);
        var o = new JsonObject
        {
            ["version"] = Bridge.Version,
            ["folder"] = Root,
            ["problem"] = ok,
            ["terminal"] = St.RemoteTerminal,
            ["model"] = St.DefaultModel,
        };
        if (ok != null) return o;
        o["procs"] = new JsonArray(Tools.Procs.Values.Where(x => RemoteService.Inside(Root, x.Cwd)).OrderBy(x => x.Start)
            .Select(x => (JsonNode)new JsonObject { ["id"] = x.Id, ["command"] = Cut(x.Command, 500), ["start"] = x.Start }).ToArray());
        o["tasks"] = new JsonArray(St.Tasks.Where(t => Visible(t.Mode, t.Cwd)).Select(t => (JsonNode)new JsonObject
        {
            ["id"] = t.Id, ["name"] = t.Name != "" ? t.Name : Cut(t.Prompt, 60), ["enabled"] = t.Enabled, ["auto"] = t.AutoApprove,
            ["next"] = Scheduler.Next(t, DateTime.Now) is { } n ? new DateTimeOffset(n).ToUnixTimeMilliseconds() : null,
        }).ToArray());
        if (sessions)
            o["sessions"] = new JsonArray(Store.Instance.ListSessions().Where(x => !(bool)x["archived"]! && Visible((string)x["mode"]!, (string?)x["cwd"] ?? "")).Take(100)
                .Select(x => (JsonNode)new JsonObject
                {
                    ["id"] = x["id"]!.DeepClone(), ["title"] = x["title"]?.DeepClone(), ["mode"] = x["mode"]!.DeepClone(), ["model"] = x["model"]?.DeepClone(),
                    ["pinned"] = x["pinned"]!.DeepClone(), ["updatedAt"] = x["updatedAt"]!.DeepClone(), ["running"] = agent.IsRunning((string)x["id"]!),
                }).ToArray());
        return o;
    }

    /// <summary>The conversation as the web page shows it: long tool results cut, images dropped, the oldest messages left out when it is too big.</summary>
    JsonObject SessionJson(Session s)
    {
        List<JsonNode> all;
        lock (s) all = s.Messages.Where(m => m is JsonObject).Select(m => m!.DeepClone()).ToList();
        var keep = new List<JsonNode>();
        var size = 0;
        for (var i = all.Count - 1; i >= 0; i--)
        {
            var o = new JsonObject { ["message"] = all[i] };
            RemoteService.Trim(o);
            var m = o["message"]!;
            size += m.ToJsonString().Length;
            if (size > MaxSession) break;
            o.Remove("message");
            keep.Insert(0, m);
        }
        return new JsonObject
        {
            ["id"] = s.Id, ["title"] = s.Title, ["model"] = s.Model, ["mode"] = s.Mode, ["effort"] = s.Effort, ["pinned"] = s.Pinned,
            ["updatedAt"] = s.UpdatedAt, ["running"] = agent.IsRunning(s.Id), ["skipped"] = all.Count - keep.Count, ["messages"] = new JsonArray(keep.ToArray()),
        };
    }

    JsonNode UpdateSession(Session s, JsonObject p)
    {
        if (S(p, "title").Trim() is { Length: > 0 } title) s.Title = Cut(title, 200);
        if (S(p, "model") is { Length: > 0 and <= 80 } model) s.Model = Store.Sold(model);
        if (S(p, "effort") is "default" or "low" or "medium" or "high") s.Effort = S(p, "effort");
        if (S(p, "mode") is "agent" or "plan" or "chat")
        {
            var mode = S(p, "mode");
            if (mode != s.Mode) Idle(s);
            if (mode != "chat" && string.IsNullOrEmpty(s.Cwd)) s.Cwd = Root;
            if (mode != "chat" && !RemoteService.Inside(Root, s.Cwd)) throw new Exception("Cette conversation travaille hors du dossier de pilotage : change son mode sur le PC.");
            s.Mode = mode;
        }
        if (p["pinned"] != null) s.Pinned = B(p, "pinned");
        if (p["archived"] != null) s.Archived = B(p, "archived");
        Store.Instance.SaveSession(s);
        bridge?.Emit("session.updated", Store.Summary(s));
        bridge?.SyncSoon();
        return new JsonObject { ["title"] = s.Title, ["model"] = s.Model, ["mode"] = s.Mode, ["effort"] = s.Effort, ["pinned"] = s.Pinned, ["archived"] = s.Archived };
    }

    // ------------------------------------------------------------------ files (static: tested without the window)

    static string Cut(string s, int max = MaxText) => s.Length <= max ? s : s[..max] + "\n…";

    static string Full(string root, string rel) => Tools.Confine(root, Path.Combine(root, (rel ?? "").Replace('/', Path.DirectorySeparatorChar)));
    static string Rel(string root, string full) => Path.GetRelativePath(root, full).Replace('\\', '/') is var r && r == "." ? "" : r;
    static bool Link(FileSystemInfo f) => (f.Attributes & FileAttributes.ReparsePoint) != 0;

    public static JsonObject ListFolder(string root, string rel)
    {
        var dir = Full(root, rel);
        if (!Directory.Exists(dir)) throw new Exception("Dossier introuvable.");
        var items = new DirectoryInfo(dir).EnumerateFileSystemInfos().Where(f => !Link(f))
            .OrderBy(f => f is FileInfo).ThenBy(f => f.Name, StringComparer.OrdinalIgnoreCase).Take(1001).ToList();
        return new JsonObject
        {
            ["path"] = Rel(root, dir),
            ["more"] = items.Count > 1000,
            ["items"] = new JsonArray(items.Take(1000).Select(f => (JsonNode)new JsonObject { ["name"] = f.Name, ["dir"] = f is DirectoryInfo, ["size"] = f is FileInfo x ? x.Length : 0 }).ToArray()),
        };
    }

    public static JsonObject ReadFile(string root, string rel)
    {
        var path = Full(root, rel);
        if (!File.Exists(path)) throw new Exception("Fichier introuvable.");
        using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var head = new byte[8000];
        var n = f.Read(head, 0, head.Length);
        var res = new JsonObject { ["path"] = Rel(root, path), ["size"] = f.Length };
        var utf16 = n >= 2 && (head[0] == 0xFF && head[1] == 0xFE || head[0] == 0xFE && head[1] == 0xFF);
        if (!utf16 && Array.IndexOf(head, (byte)0, 0, n) >= 0) { res["binary"] = true; return res; }
        f.Position = 0;
        using var r = new StreamReader(f, Encoding.UTF8, true);
        var buf = new char[MaxText + 1];
        var len = r.ReadBlock(buf, 0, buf.Length);
        res["truncated"] = len > MaxText;
        res["text"] = new string(buf, 0, Math.Min(len, MaxText));
        return res;
    }

    // ------------------------------------------------------------------ changes made by the agent

    static bool Allowed(string root, JsonNode? change) => RemoteService.Inside(root, (string?)change?["path"] ?? "");

    public static JsonArray ChangesList(string root, string session)
    {
        var arr = new JsonArray();
        foreach (var c in Changes.List(session).Where(c => Allowed(root, c)).ToList())
            arr.Add(new JsonObject
            {
                ["id"] = c!["id"]!.DeepClone(), ["path"] = Rel(root, (string)c["path"]!), ["existed"] = c["existed"]!.DeepClone(), ["ts"] = c["ts"]!.DeepClone(),
                ["reverted"] = c["reverted"]!.DeepClone(), ["dropped"] = c["dropped"]!.DeepClone(),
            });
        return arr;
    }

    public static JsonObject ChangesDiff(string root, string session, string id)
    {
        if (!Allowed(root, Changes.List(session).FirstOrDefault(c => (string?)c!["id"] == id))) throw new Exception("Modification introuvable.");
        var d = Changes.Diff(session, id);
        return new JsonObject { ["before"] = Cut((string)d["before"]!), ["after"] = Cut((string)d["after"]!), ["existed"] = d["existed"]!.DeepClone() };
    }

    /// <summary>"Undo from here" also undoes every later change of the conversation: all of them must be in the folder.</summary>
    public static int ChangesRevert(string root, string session, string id)
    {
        var after = Changes.List(session).SkipWhile(c => (string?)c!["id"] != id).ToList();
        if (after.Count == 0) throw new Exception("Modification introuvable.");
        if (after.Any(c => !(bool)c!["reverted"]! && !Allowed(root, c))) throw new Exception("Certaines modifications sont hors du dossier de pilotage : annule-les sur le PC.");
        return Changes.RevertFrom(session, id);
    }

    // ------------------------------------------------------------------ git

    /// <summary>Top folder of the repository that holds this folder; it must be in the remote-control folder ("git add -A" takes all of it).</summary>
    public static async Task<string> Repo(string root, string rel)
    {
        var cwd = Full(root, rel);
        var (code, up) = await Features.Git(cwd, "rev-parse", "--show-cdup");
        if (code != 0) throw new Exception("Ce dossier n'est pas un dépôt git.");
        return Tools.Confine(root, Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(cwd, up.Trim()))));
    }

    public static async Task<JsonObject> GitStatus(string root, string rel)
    {
        string top;
        try { top = await Repo(root, rel); }
        catch (Exception ex)
        {
            // not a repository: offer the ones just below
            var below = new DirectoryInfo(Full(root, rel)).EnumerateDirectories().Where(d => !Link(d) && Path.Exists(Path.Combine(d.FullName, ".git"))).Take(50);
            return new JsonObject { ["repo"] = false, ["error"] = ex.Message, ["repos"] = new JsonArray(below.Select(d => (JsonNode)Rel(root, d.FullName)).ToArray()) };
        }
        var st = await Features.GitStatus(top);
        st.Remove("root");
        st["path"] = Rel(root, top);
        if (st["files"] is JsonArray f) while (f.Count > 300) f.RemoveAt(f.Count - 1);
        st["branches"] = await Features.GitBranches(top);
        return st;
    }

    // ------------------------------------------------------------------ terminal

    async Task<JsonObject> Shell(string command, string rel)
    {
        if (!St.RemoteTerminal) throw new Exception("Le terminal à distance est désactivé : active-le sur le PC (Réglages → Compte → Pilotage depuis le web).");
        command = command.Trim();
        if (command == "" || command.Length > 4000) throw new Exception("Commande vide ou trop longue.");
        if (_shell.Values.Count(r => !r.Task.IsCompleted) >= 3) throw new Exception("Trois commandes tournent déjà : arrête-en une.");
        foreach (var old in _shell.Values.Where(r => r.Task.IsCompleted).OrderByDescending(r => r.Start).Skip(10)) _shell.TryRemove(old.Id, out _);
        var cwd = Full(Root, rel);
        var run = new ShellRun(Guid.NewGuid().ToString("N")[..8], Tools.Run(command, cwd, 600, CancellationToken.None, null, "remote"), DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        _shell[run.Id] = run;
        return await ShellWait(run);
    }

    /// <summary>Answers within 15 s (the site waits 25 s at most); a longer command is asked again with shell.get.</summary>
    static async Task<JsonObject> ShellWait(ShellRun run)
    {
        var o = new JsonObject { ["run"] = run.Id };
        if (await Task.WhenAny(run.Task, Task.Delay(15_000)) != run.Task) { o["running"] = true; return o; }
        o["output"] = await run.Task;
        return o;
    }
}
