using System.Text;
using System.Text.Json.Nodes;

namespace CamraClient;

/// <summary>The place of a conversation in a team (Session.Swarm).</summary>
public sealed class SwarmJob
{
    public string Role { get; set; } = "lead";      // lead | worker
    public string Phase { get; set; } = "split";    // lead: split → work → check → done
    public string WorkerModel { get; set; } = "";
    public string AuditModel { get; set; } = "";
    public string Origin { get; set; } = "";        // worker: the user's project, its permissions and hooks hold in the copy
    public bool Files { get; set; }                 // each may change the files of its own copy without asking
    public SpendCap Cap { get; set; } = new();      // lead: what the whole team spent, and may spend
    public int Audits { get; set; }
    public bool Changed { get; set; }               // since the last audit
    public List<SwarmWorker> Workers { get; set; } = new();
}

public sealed class SwarmWorker
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public string State { get; set; } = "work";     // work | merged | conflict | error
}

/// <summary>
/// /swarm: a coordinator splits a task between two agents, who work at the same time, each in its own copy (git worktree).
/// CAMRA then gathers their work in the coordinator's copy, and another agent, who can only read, reviews all the changes.
/// The coordinator corrects what it found. The user's project is never touched: they merge the coordinator's copy at the end, or drop it.
/// The agents' conversations are ordinary ones (ParallelAgents.cs): same permissions, and the user can open them.
/// </summary>
public static class Swarm
{
    public const string StartTool = "start_workers", AuditTool = "audit_changes";
    public const int Workers = 2, MaxAudits = 2, Steps = 25, AuditSteps = 12, MaxDiff = 60_000;

    public static bool Lead(Session s) => s.Mode == "agent" && s.Swarm is { Role: "lead" };
    public static bool Splitting(Session s) => Lead(s) && s.Swarm!.Phase == "split";
    /// <summary>Model calls of one answer.</summary>
    public static int Limit(Session s, int usual) => s.Swarm is { Phase: not "done" } ? Steps : usual;

    /// <summary>The coordinator's conversation, in its own copy of the project.</summary>
    public static async Task<Session> Create(string cwd, string task, string lead, string worker, string audit, bool files, long cap = 0)
    {
        if (task.Trim() == "") throw new Exception("Écris la tâche à confier aux agents.");
        var budget = Budget.New(cap);
        var s = await ParallelAgents.InCopy(cwd, "swarm", lead, "⚑ " + ParallelAgents.Short(task), Guid.NewGuid().ToString("N")[..8]);
        s.Swarm = new SwarmJob { WorkerModel = worker, AuditModel = audit, Files = files, Cap = budget };
        Store.Instance.SaveSession(s);
        return s;
    }

    /// <summary>Tokens before each model's rate, for a small job and for the most that the limits allow.</summary>
    public static JsonObject Estimate(string lead, string worker, string audit)
    {
        static JsonObject Cost(string model, int low, int max) => new() { ["low"] = low * (Guided.PerCall(model) + 8_000L), ["max"] = max * (Guided.PerCall(model) + 30_000L) };
        return new JsonObject { ["lead"] = Cost(lead, 5, Steps), ["worker"] = Cost(worker, 2 * 6, Workers * Steps), ["audit"] = Cost(audit, 3, MaxAudits * AuditSteps) };
    }

    /// <summary>For the screen.</summary>
    public static JsonObject? Shown(Session s) => s.Swarm is not { } j ? null : new JsonObject
    {
        ["role"] = j.Role, ["phase"] = j.Phase, ["audits"] = j.Audits, ["spent"] = j.Cap.Spent, ["cap"] = j.Cap.Max, ["hit"] = j.Cap.Hit,
        ["workers"] = new JsonArray(j.Workers.Select(w => (JsonNode)new JsonObject { ["id"] = w.Id, ["title"] = w.Title, ["state"] = w.State }).ToArray()),
    };

    // ------------------------------------------------------------------ what the model sees

    public static void AddTools(JsonArray defs, Session s, bool remote)
    {
        if (s.Swarm is not { Phase: not "done" }) return;
        // a sub-agent makes up to 25 calls of its own: the estimate would mean nothing
        bool Out(string name) => name == "run_subagent" || Splitting(s) && Tools.RequiresApproval(name);
        foreach (var d in defs.Where(d => Out(d?["function"]?["name"]?.ToString() ?? "")).ToList()) defs.Remove(d);
        if (!Splitting(s) || remote) return;
        JsonObject Str(string d) => new() { ["type"] = "string", ["description"] = d };
        defs.Add(new JsonObject
        {
            ["type"] = "function",
            ["function"] = new JsonObject
            {
                ["name"] = StartTool,
                ["description"] = "Give their task to the two agents and wait until both have finished. They work at the same time, each in its own copy of the project. Returns their reports, once CAMRA has gathered their work in your copy.",
                ["parameters"] = new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = new JsonObject
                    {
                        ["tasks"] = new JsonObject
                        {
                            ["type"] = "array", ["description"] = "Exactly two tasks that do not touch the same files",
                            ["items"] = new JsonObject
                            {
                                ["type"] = "object", ["required"] = new JsonArray("title", "instructions"),
                                ["properties"] = new JsonObject
                                {
                                    ["title"] = Str("A few words, in the user's language"),
                                    ["instructions"] = Str("Complete instructions: the agent sees neither the user's request nor what you read. Goal, files to change, names and signatures shared with the other agent, how to check."),
                                },
                            },
                        },
                    },
                    ["required"] = new JsonArray("tasks"),
                },
            },
        });
    }

    public static string Prompt(Session s)
    {
        if (s.Swarm is not { } j || s.Mode != "agent") return "";
        if (j.Role == "worker") return "\nTu fais une partie d'un travail d'équipe. Tiens-toi à ta tâche et à ses fichiers : un autre agent fait le reste en même temps, et un coordinateur réunit tout. Ne committe rien. Termine par un compte rendu court : fichiers changés, ce qui est vérifié, ce qui manque.\n";
        return j.Phase switch
        {
            "split" => $"\nTu es le COORDINATEUR d'une équipe : deux agents qui travaillent en même temps, puis un vérificateur. Lis juste ce qu'il faut du projet, découpe la demande en deux tâches indépendantes de taille proche, puis appelle {StartTool}. Tu ne peux rien modifier avant. " +
                "Si la demande ne se découpe pas, ne lance rien : dis-le et propose de la faire avec un seul agent.\n",
            "check" => "\nTu es le COORDINATEUR : le travail des deux agents est réuni dans ta copie. Règle les conflits restants, fais marcher les deux parties ensemble et corrige les vrais problèmes, sans rien ajouter d'autre. Quand tu termines, CAMRA fait relire tous les changements par un vérificateur : ne l'appelle pas toi-même. Finis par un résumé pour l'utilisateur.\n",
            _ => "",
        };
    }

    public static string? Refuse(Session s, string tool) => Splitting(s) && (Tools.RequiresApproval(tool) || tool == "run_subagent")
        ? $"Refusé : le coordinateur ne modifie rien avant que les agents aient travaillé. Donne-leur leurs tâches avec {StartTool}." : null;

    public static bool AuditDue(Session s) => Lead(s) && s.Swarm is { Phase: "check" } j && (j.Audits == 0 || j.Changed);

    // ------------------------------------------------------------------ the two agents

    public static (List<(string Title, string Text)> Tasks, string Error) Read(JsonNode? args)
    {
        var tasks = (args?["tasks"] as JsonArray ?? []).OfType<JsonObject>()
            .Select(t => (Title: t["title"]?.ToString().Trim() ?? "", Text: t["instructions"]?.ToString().Trim() ?? "")).Where(t => t.Text != "").ToList();
        return (tasks, tasks.Count == Workers ? "" : $"Erreur : il faut exactement {Workers} tâches, avec leurs instructions.");
    }

    public static async Task<Session> Worker(Session lead, int n, string title, string text)
    {
        var w = await ParallelAgents.InCopy(lead.Worktree, "agent" + n, Store.Sold(lead.Swarm!.WorkerModel), $"[{n}] " + ParallelAgents.Short(title == "" ? text : title), lead.ParallelId);
        w.Swarm = new SwarmJob { Role = "worker", Phase = "work", Origin = lead.WorktreeRoot };
        w.Effort = lead.Effort;
        Store.Instance.SaveSession(w);
        return w;
    }

    static string Report(Session w)
    {
        lock (w)
        {
            var last = w.Messages.OfType<JsonObject>().LastOrDefault(m => m["role"]?.ToString() == "assistant");
            if (last?["error"]?.ToString() is { } error) return "Erreur, travail incomplet : " + error;
            var text = last?["content"]?.ToString().Trim() ?? "";
            return text == "" ? "(aucun compte rendu)" : text.Length > 6000 ? text[..6000] + "…" : text;
        }
    }

    /// <summary>Puts what an agent did in the coordinator's copy. A conflict changes nothing: the coordinator settles it.</summary>
    public static async Task<string> Gather(Session lead, SwarmWorker w, Session s)
    {
        string result;
        try
        {
            var left = await Features.WorktreeKeep(s);
            w.State = "merged";
            await ParallelAgents.Drop(s, lead.WorktreeRoot);
            result = ("Réuni dans ta copie. " + left).Trim();
        }
        catch (Exception ex)
        {
            w.State = ex.Message.StartsWith("Conflit") ? "conflict" : "error";
            result = w.State == "conflict" ? $"PAS encore réuni : conflit avec l'autre agent. Lance « git merge {s.WorktreeBranch} », règle les conflits en gardant les deux intentions, puis committe la fusion."
                : "PAS réuni : " + ex.Message;
        }
        return $"## {w.Title}\n{result}\n\n{Report(s)}";
    }

    /// <summary>The coordinator's copy goes away: the agents whose work was never gathered would now be merged in the user's project.</summary>
    public static void Leave(Session lead)
    {
        if (lead.Swarm == null || lead.Worktree == "") return;
        // not only the last two agents: a team stopped, then asked again, has others
        foreach (var x in Store.Instance.ListSessions().Where(x => x["parallelId"]?.ToString() == lead.ParallelId))
            if (Store.Instance.GetSession(x["id"]!.ToString()) is { Worktree.Length: > 0 } s && s.WorktreeRoot == lead.Worktree) { s.WorktreeRoot = lead.WorktreeRoot; Store.Instance.SaveSession(s); }
    }

    /// <summary>Copies left by a conflict that the coordinator has settled since.</summary>
    public static async Task Settle(Session lead)
    {
        foreach (var w in lead.Swarm!.Workers.Where(w => w.State == "conflict"))
            if (Store.Instance.GetSession(w.Id) is { Worktree.Length: > 0 } s && (await Features.Git(lead.Worktree, "merge-base", "--is-ancestor", s.WorktreeBranch, "HEAD")).code == 0)
            {
                w.State = "merged";
                try { await ParallelAgents.Drop(s, lead.WorktreeRoot); } catch { } // it stays in the list, to be dropped by hand
            }
    }

    // ------------------------------------------------------------------ the audit

    public static readonly PluginAgent Auditor = new()
    {
        Name = "Vérificateur",
        Prompt = "Tu relis le travail d'autres agents avant qu'il soit donné à l'utilisateur. Cherche ce qui est vraiment faux : demande non respectée ou incomplète, bug, régression, faille, parties qui ne vont pas ensemble, fichier oublié. " +
            "Vérifie chaque soupçon dans le code avant de l'écrire. Pas de remarque de style ni d'idée d'amélioration. Pour chaque problème : le fichier et la ligne, ce qui se passe, comment corriger. " +
            "Dernière ligne, seule : « VERDICT : OK » s'il n'y a aucun problème, sinon « VERDICT : À CORRIGER ».",
    };

    public static async Task<string> AuditTask(Session lead, string request)
    {
        var diff = await Features.GitDiff(lead.Worktree, null, lead.WorktreeBase, await GitPublish.Secrets(lead.Worktree)); // a new .env never goes to the model
        if (diff.Trim() == "") return "";
        var cut = diff.Length > MaxDiff;
        return $"Demande de l'utilisateur :\n{request}\n\nTous les changements à relire{(cut ? " (début seulement : lis les autres fichiers toi-même)" : "")} :\n```diff\n{(cut ? diff[..MaxDiff] : diff)}\n```";
    }

    /// <summary>Only a clear yes counts.</summary>
    public static bool Passed(string report) =>
        report.Split('\n').Select(l => l.Trim(' ', '*', '«', '»', '.', '`', '\r')).LastOrDefault(l => l.StartsWith("VERDICT", StringComparison.OrdinalIgnoreCase)) is { } v
        && v[7..].Trim(' ', ':', '*').Equals("OK", StringComparison.OrdinalIgnoreCase);

    /// <summary>After an audit.</summary>
    public static void Audited(SwarmJob j, bool passed)
    {
        j.Audits++;
        j.Changed = false;
        if (passed || j.Audits >= MaxAudits) j.Phase = "done";
    }
}
