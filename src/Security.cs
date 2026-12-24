using System.Collections.Concurrent;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace CamraClient;

/// <summary>
/// The "Sécurité" window (wwwroot/security.js): audit of the code (Audit.cs) and vulnerable dependencies (Vulns.cs). Everything here is
/// started by a click of the user on this PC: it is neither a tool of the agent nor reachable from camra.fr.
/// </summary>
public static class Security
{
    sealed class Work
    {
        public Audit.Scan? Scan;
        public List<string> Files = [];
        public List<Vulns.Item> Items = [];
        public Dictionary<string, byte[]> Before = [];  // files as they were before the last update
        public List<Vulns.Step> Undo = [];
    }

    static readonly ConcurrentDictionary<string, Work> Projects = new();
    static readonly ConcurrentDictionary<string, CancellationTokenSource> Jobs = new();     // one at a time in a project

    static string S(JsonNode? p, string k) => p?[k]?.ToString() ?? "";
    static JsonArray Arr<T>(IEnumerable<T> l, Func<T, JsonNode> f) => new(l.Select(x => (JsonNode?)f(x)).ToArray());

    static string Root(JsonObject p)
    {
        var cwd = S(p, "cwd");
        if (cwd == "" || !Directory.Exists(cwd)) throw new Exception("Choisis d'abord un dossier de projet.");
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(cwd));
        if (Path.GetPathRoot(root) is { } top && root.Length <= top.Length || root.Equals(Path.TrimEndingDirectorySeparator(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)), StringComparison.OrdinalIgnoreCase))
            throw new Exception("Choisis le dossier d'un projet, pas tout le disque ni tout ton dossier utilisateur.");
        return root;
    }

    public static async Task<JsonNode?> Call(string method, JsonObject p, Action<string, JsonNode?> emit)
    {
        if (method == "security.state") return States(Finding(p).Session, Finding(p).Audit);
        var root = method == "security.apply" ? Finding(p).Session.Cwd : Root(p);
        if (method == "security.stop") { if (Jobs.TryGetValue(root, out var j)) j.Cancel(); return true; }
        var work = Projects.GetOrAdd(root, _ => new());
        if (method == "security.plan") return Arr(Vulns.Plan(root, Picked(work, p)), s => new JsonObject { ["dir"] = s.Dir, ["command"] = s.Command, ["file"] = s.File, ["edits"] = Arr(s.Items, i => $"{i.Dep.Name} {i.Dep.Version} → {i.Target}") });
        if (method == "security.estimate")
        {
            if (work.Scan == null) throw new Exception("Relance l'analyse du projet.");
            var o = new JsonObject();
            foreach (var d in Audit.Depths.Keys) { var r = Audit.Build(work.Scan, d, "français"); o[d] = new JsonObject { ["tokens"] = Audit.Tokens(S(p, "model"), r), ["files"] = r.Sent.Count }; }
            return o;
        }

        using var cts = new CancellationTokenSource();
        if (!Jobs.TryAdd(root, cts)) throw new Exception("Une analyse est déjà en cours dans ce projet.");
        void Step(string step, string text = "") => emit("security.step", new JsonObject { ["cwd"] = S(p, "cwd"), ["step"] = step, ["text"] = text });
        try
        {
            return method switch
            {
                "security.scan" => await Scan(root, work, cts.Token),
                "security.audit" => await RunAudit(root, work, p, Step, emit, cts.Token),
                "security.apply" => await Apply(p, Step, cts.Token),
                "security.deps" => await DepsScan(root, work, Step, cts.Token),
                "security.update" => await Update(root, work, p, Step, cts.Token),
                "security.undo" => await Undo(root, work, Step, cts.Token),
                _ => throw new Exception("Méthode inconnue : " + method),
            };
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested) { throw new Exception("Arrêté."); }
        catch (HttpRequestException ex) when (method is "security.deps") { throw new Exception("La base de failles (osv.dev) est injoignable : " + ex.Message); }
        finally { Jobs.TryRemove(root, out _); }
    }

    // ------------------------------------------------------------------ audit of the code

    static JsonObject Json(Audit.Lead l) => new() { ["rule"] = l.Rule, ["severity"] = l.Severity, ["file"] = l.File, ["line"] = l.Line, ["text"] = l.Text, ["secret"] = l.Secret };

    static async Task<JsonNode?> Scan(string root, Work w, CancellationToken ct)
    {
        w.Scan = await Audit.Run(root, ct);
        return new JsonObject { ["files"] = w.Scan.Files, ["total"] = w.Scan.Leads.Count, ["leads"] = Arr(w.Scan.Leads.Take(300), Json) };
    }

    static async Task<JsonNode?> RunAudit(string root, Work w, JsonObject p, Action<string, string> step, Action<string, JsonNode?> emit, CancellationToken ct)
    {
        w.Scan = await Audit.Run(root, ct);     // the code may have changed since the window was opened
        if (w.Scan.Parts.Count == 0) throw new Exception("Aucun code reconnu dans ce dossier.");
        var model = Store.Sold(S(p, "model"));
        var asked = Audit.Build(w.Scan, S(p, "depth"), S(p, "language") is { Length: > 0 } l ? l : "français");
        step("model", "");
        var payload = new JsonObject
        {
            ["model"] = model,
            ["messages"] = new JsonArray(new JsonObject { ["role"] = "system", ["content"] = asked.System }, new JsonObject { ["role"] = "user", ["content"] = asked.User }),
        };
        ApiClient.CapOutput(payload);
        var got = new StringBuilder();
        var seen = 0;
        var r = await ApiClient.StreamChat(payload, t =>
        {
            got.Append(t);
            if (!t.Contains('\n')) return;
            var n = Regex.Matches(got.ToString(), @"(?m)^#{2,4} *FAILLE").Count;
            if (n != seen) step("found", (seen = n).ToString());
        }, _ => { }, ct);

        // kept as a conversation: the report was paid for, and the agent can go on from it
        var s = Store.Instance.CreateSession(root);
        s.Model = model;
        s.Mode = "agent";
        s.Title = Agent.TitleOf(S(p, "title") is { Length: > 0 } t ? t : "Audit de sécurité");
        s.PromptTokens = r.PromptTokens;
        s.CompletionTokens = r.CompletionTokens;
        JsonObject? audit = null;
        string report;
        try
        {
            audit = Audit.Read(r.Content, asked);
            report = Audit.Report(audit, w.Scan.Leads.Where(x => x.Secret), asked, p["labels"] as JsonObject);
        }
        catch (Exception ex) when (r.Content.Trim() != "") { report = ex.Message + "\n\n" + r.Content; }
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var am = new JsonObject { ["role"] = "assistant", ["content"] = report, ["model"] = model, ["ts"] = now, ["usage"] = new JsonObject { ["prompt"] = r.PromptTokens, ["completion"] = r.CompletionTokens } };
        if (audit != null) am["audit"] = new JsonObject { ["findings"] = audit["findings"]!.DeepClone() };
        lock (s)
        {
            s.Messages.Add(new JsonObject { ["role"] = "user", ["content"] = s.Title, ["ts"] = now });
            s.Messages.Add(am);
        }
        Store.Instance.SaveSession(s);
        emit("session.updated", Store.Summary(s));
        return Store.Summary(s);
    }

    static (Session Session, JsonArray Audit) Finding(JsonObject p)
    {
        var s = Store.Instance.GetSession(S(p, "id")) ?? throw new Exception("Session introuvable.");
        lock (s)
            return (s, int.TryParse(S(p, "index"), out var i) && i >= 0 && i < s.Messages.Count && s.Messages[i]?["audit"]?["findings"] is JsonArray a ? a : throw new Exception("Audit introuvable."));
    }

    static JsonArray States(Session s, JsonArray findings) => Arr(findings, f => Audit.State(s.Cwd, f!));

    static async Task<JsonNode?> Apply(JsonObject p, Action<string, string> step, CancellationToken ct)
    {
        var (s, findings) = Finding(p);
        var picks = (p["picks"] as JsonArray ?? []).Select(x => x!.GetValue<int>()).Where(i => i >= 0 && i < findings.Count).Distinct().ToList();
        var applied = 0;
        var tests = await Tested(s.Cwd, step, () =>
        {
            foreach (var i in picks) if (Audit.Apply(s, findings[i]!)) applied++;
            return Task.FromResult(applied > 0);
        }, ct);
        return new JsonObject { ["applied"] = applied, ["asked"] = picks.Count, ["states"] = States(s, findings), ["tests"] = tests };
    }

    /// <summary>Runs the project's tests before and after a change, so that a failure which was already there is not blamed on it. null = no tests.</summary>
    static async Task<JsonNode?> Tested(string cwd, Action<string, string> step, Func<Task<bool>> change, CancellationToken ct)
    {
        var choice = AutoTest.Choice(cwd);
        var command = choice is { Off: true } ? "" : choice is { Command.Length: > 0 } ? choice.Command : AutoTest.Detect(cwd);
        AutoTest.Outcome? before = null;
        if (command != "") { step("before", command); before = await AutoTest.Run(command, cwd, "", ct); }
        if (!await change() || command == "") return null;
        step("after", command);
        var after = await AutoTest.Run(command, cwd, "", ct);
        return new JsonObject { ["command"] = command, ["before"] = before!.Exit == 0, ["after"] = after.Exit == 0, ["output"] = after.Exit == 0 ? "" : after.Text };
    }

    // ------------------------------------------------------------------ dependencies

    static async Task<JsonNode?> DepsScan(string root, Work w, Action<string, string> step, CancellationToken ct)
    {
        w.Files = (await Audit.Files(root)).Files;
        var found = Deps.Read(root, w.Files);
        step("osv", found.List.Count.ToString());
        w.Items = await Vulns.Check(found.List, ct);
        return new JsonObject
        {
            ["count"] = found.List.Select(d => (d.Eco, d.Name, d.Version)).Distinct().Count(), ["files"] = Arr(found.Files, f => f), ["noLock"] = Arr(found.NoLock, f => f),
            ["private"] = found.Private, ["loose"] = found.Loose,
            ["items"] = Arr(w.Items, i => new JsonObject
            {
                ["name"] = i.Dep.Name, ["version"] = i.Dep.Version, ["file"] = i.Dep.File, ["direct"] = i.Dep.Direct, ["dev"] = i.Dep.Dev, ["target"] = i.Target, ["major"] = i.Major,
                ["severity"] = i.Severity, ["manual"] = Vulns.Manual(i),
                ["holes"] = Arr(i.Holes, h => new JsonObject { ["id"] = h.Id, ["cve"] = h.Cve, ["summary"] = h.Summary, ["severity"] = h.Severity, ["fixed"] = h.Fixed }),
            }),
        };
    }

    static List<Vulns.Item> Picked(Work w, JsonObject p) =>
        (p["picks"] as JsonArray ?? []).Select(x => x!.GetValue<int>()).Where(i => i >= 0 && i < w.Items.Count).Distinct().Select(i => w.Items[i]).ToList();

    static async Task<JsonNode?> Update(string root, Work w, JsonObject p, Action<string, string> step, CancellationToken ct)
    {
        var items = Picked(w, p);
        var steps = Vulns.Plan(root, items);
        if (steps.Count == 0) throw new Exception("Aucune mise à jour à faire.");
        var log = new StringBuilder();
        var tests = await Tested(root, step, async () =>
        {
            w.Before = Vulns.Snapshot(root, w.Files);
            w.Undo = Vulns.Reinstall(steps, items);
            foreach (var s in steps) await Do(root, s, step, log, ct);
            return Changed(w);
        }, ct);
        var now = Deps.Read(root, w.Files).List;
        // still there when a version between the old one and the fixed one is installed
        bool Left(Vulns.Item i) => now.Any(d => d.File == i.Dep.File && d.Eco == i.Dep.Eco && d.Name == i.Dep.Name && Deps.Compare(d.Version, i.Dep.Version) >= 0 && Deps.Compare(d.Version, i.Target) < 0);
        return new JsonObject
        {
            ["done"] = Arr(items.Where(i => !Left(i)), i => $"{i.Dep.Name} {i.Dep.Version} → {i.Target}"),
            ["left"] = Arr(items.Where(Left), i => $"{i.Dep.Name} {i.Dep.Version} → {i.Target}"),
            ["log"] = Tail(log.ToString()), ["tests"] = tests, ["changed"] = Changed(w),
        };
    }

    static string Tail(string s) => s.Length > 8000 ? "…" + s[^8000..] : s;
    static bool Changed(Work w) => w.Before.Any(b => !File.Exists(b.Key) || !File.ReadAllBytes(b.Key).AsSpan().SequenceEqual(b.Value));

    static async Task<bool> Do(string root, Vulns.Step s, Action<string, string> step, StringBuilder log, CancellationToken ct)
    {
        var dir = Path.Combine(root, s.Dir);
        if (s.Command == "")
        {
            step("edit", s.File);
            var path = Tools.Confine(root, Path.Combine(root, s.File));
            var (text, encoding) = TextFile.Read(path);
            return TextFile.TryWrite(path, Vulns.Edit(text, s.Items[0].Dep.Tool, s.Items), encoding);
        }
        step("command", s.Command);
        var (output, exit) = await Tools.Capture(s.Command, dir, 900, ct, "", "security");
        log.Append("> ").Append(s.Command).Append('\n').Append(Regex.Replace(output, @"\x1b\[[0-9;?]*[A-Za-z]", "").Trim()).Append(exit is int e ? $"\n[{e}]\n\n" : "\n[…]\n\n");
        return exit == 0;
    }

    static async Task<JsonNode?> Undo(string root, Work w, Action<string, string> step, CancellationToken ct)
    {
        if (w.Before.Count == 0) throw new Exception("Rien à annuler.");
        foreach (var (path, bytes) in w.Before) if (!File.Exists(path) || !File.ReadAllBytes(path).AsSpan().SequenceEqual(bytes)) File.WriteAllBytes(path, bytes);
        var log = new StringBuilder();
        var ok = true;
        foreach (var s in w.Undo) ok &= await Do(root, s, step, log, ct);
        w.Before = [];
        return new JsonObject { ["ok"] = ok, ["log"] = ok ? "" : Tail(log.ToString()) };
    }
}
