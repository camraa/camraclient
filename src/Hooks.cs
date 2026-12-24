using System.IO.Enumeration;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace CamraClient;

/// <summary>A command of the user that runs around the agent's actions (Hooks.cs).</summary>
public sealed class Hook
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..10];
    public string Name { get; set; } = "";
    public string When { get; set; } = "after";   // before (can refuse the action) | after | end (the answer is finished)
    public string On { get; set; } = "all";       // all | files | commands | mcp | browser; not used by "end"
    public string Files { get; set; } = "";       // "*.cs, src/*.js": only these files ("" = all)
    public string Command { get; set; } = "";
    public string Cwd { get; set; } = "";         // "" = every project
    public int Timeout { get; set; } = 60;
    public bool Enabled { get; set; } = true;
}

/// <summary>
/// Hooks run without asking: the authorization is given once, when the user writes one in Extensions → Hooks or accepts the ones
/// of a plugin with their commands on the screen (Plugins.cs). So they only ever come from the app's settings: nothing is read from
/// the opened project, the agent has no tool to add one, and camra.fr cannot either (RemoteCalls.cs).
/// What the action was about is given in environment variables, never written into the command: a file name cannot become code.
/// </summary>
public static class Hooks
{
    public static readonly string[] Moments = ["before", "after", "end"];
    public static readonly string[] Kinds = ["all", "files", "commands", "mcp", "browser"];
    public const int MaxTimeout = 600;
    const int Shown = 2000, Told = 4000;

    /// <param name="Refused">For the agent: why a "before" hook refused the action. null = go on.</param>
    /// <param name="Told">For the agent: the "after" hooks that failed. "" = nothing to say.</param>
    public sealed record Outcome(string? Refused, string Told, JsonArray Runs);

    static readonly Outcome Nothing = new(null, "", new JsonArray());

    /// <summary>The kind of action a tool is. "" = not an action (reading, searching…): no hook.</summary>
    public static string Kind(string tool) =>
        tool is "write_file" or "edit_file" || tool == Documents.Create || tool == Work.Organize ? "files" : tool == "run_command" || Guided.Handles(tool) ? "commands"
        : tool.StartsWith("mcp__") ? "mcp" : tool.StartsWith("browser_") ? "browser" : "";

    static bool In(string folder, Session s)
    {
        if (folder.Trim() == "") return true;
        static string Full(string p) => p == "" ? "" : Path.TrimEndingDirectorySeparator(Path.GetFullPath(p.Trim())) + Path.DirectorySeparatorChar;
        var cmp = OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        // a parallel agent works in a copy: the hooks of the original project hold
        return Full(s.WorktreeRoot != "" ? s.WorktreeRoot : s.Cwd).StartsWith(Full(folder), cmp);
    }

    static bool FileMatches(string patterns, string file, string cwd)
    {
        var list = patterns.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (list.Length == 0) return true;
        var rel = (cwd == "" ? file : Path.GetRelativePath(cwd, file)).Replace('\\', '/');
        return list.Any(p => FileSystemName.MatchesSimpleExpression(p.Replace('\\', '/'), p.Contains('/') || p.Contains('\\') ? rel : Path.GetFileName(file)));
    }

    /// <summary>The hooks to run now, the user's own first.</summary>
    internal static List<(Hook Hook, Plugin? Plugin)> For(string when, Session s, string kind = "", string file = "")
    {
        var st = Store.Instance.Settings;
        if (s.Mode != "agent") return new();
        return st.Hooks.Select(h => (h, (Plugin?)null)).Concat(st.Plugins.Where(p => p.Enabled).SelectMany(p => p.Hooks.Select(h => (h, (Plugin?)p))))
            .Where(x => x.h.Enabled && x.h.When == when && x.h.Command.Trim() != "" && In(x.h.Cwd, s)
                && (when == "end" || ((x.h.On == "all" || x.h.On == kind) && (kind != "files" || FileMatches(x.h.Files, file, s.Cwd)))))
            .ToList();
    }

    public static Task<Outcome> Before(Session s, string tool, JsonNode args, CancellationToken ct) => Around("before", s, tool, args, ct);
    public static Task<Outcome> After(Session s, string tool, JsonNode args, CancellationToken ct) => Around("after", s, tool, args, ct);

    static async Task<Outcome> Around(string when, Session s, string tool, JsonNode args, CancellationToken ct)
    {
        var kind = Kind(tool);
        if (kind == "") return Nothing;
        var detail = Tools.Describe(tool, args);
        List<string> files = [""];
        if (kind == "files") try { files = (tool == Work.Organize ? Work.Moved(args, when == "before") : [args["path"]?.ToString()]).Select(p => Tools.Resolve(s.Cwd, p)).Distinct().ToList(); } catch { return Nothing; } // the tool itself says what is wrong
        var file = files.Count == 1 ? files[0] : "";
        var runs = new JsonArray();
        var told = "";
        foreach (var (f, hook, plugin) in files.SelectMany(f => For(when, s, kind, f).Select(x => (f, x.Hook, x.Plugin))))
        {
            var (ok, text) = await Run(hook, plugin, s, tool, f, detail, ct);
            runs.Add(Line(hook, plugin, ok, text));
            if (ok) continue;
            if (when == "before") // a check that could not run counts as a no
                return new($"Refusé : le hook « {hook.Name} » de l'utilisateur interdit cette action. Ne cherche pas à le contourner : adapte-toi ou demande à l'utilisateur.\n{Cut(text, Told)}", "", runs);
            told += $"\n\n[Hook « {hook.Name} » lancé après cette action : échec]\n{Cut(text, Told)}";
        }
        // a formatter changes what the agent has just written
        if (when == "after" && file != "" && runs.Count > 0 && Changes.Rewritten(s.Id, file))
            told += "\n\n[Un hook a modifié ce fichier juste après : relis-le avant de le modifier à nouveau.]";
        return new(null, told, runs);
    }

    /// <summary>The answer is finished: what ran, for the screen only.</summary>
    public static async Task<JsonArray> End(Session s, CancellationToken ct)
    {
        var runs = new JsonArray();
        foreach (var (hook, plugin) in For("end", s))
        {
            var (ok, text) = await Run(hook, plugin, s, "", "", "", ct);
            runs.Add(Line(hook, plugin, ok, text));
        }
        return runs;
    }

    static JsonObject Line(Hook h, Plugin? p, bool ok, string text) => new()
    {
        ["name"] = h.Name, ["plugin"] = p?.Name, ["when"] = h.When, ["ok"] = ok, ["text"] = Cut(text, Shown),
    };

    static string Cut(string text, int max) => text.Length > max ? "[début non gardé]\n" + text[^max..] : text;

    /// <summary>Runs one hook. ok = exit code 0.</summary>
    internal static async Task<(bool Ok, string Text)> Run(Hook hook, Plugin? plugin, Session s, string tool, string file, string detail, CancellationToken ct)
    {
        var env = new Dictionary<string, string>
        {
            ["CAMRA_HOOK"] = hook.When, ["CAMRA_TOOL"] = tool, ["CAMRA_FILE"] = file, ["CAMRA_PROJECT"] = s.Cwd,
            ["CAMRA_DETAIL"] = (detail.Length > 8000 ? detail[..8000] : detail).Replace("\0", ""),
        };
        if (plugin != null) env["CAMRA_PLUGIN_ROOT"] = plugin.Root;
        var max = Math.Clamp(hook.Timeout, 1, MaxTimeout);
        try
        {
            var cwd = s.Cwd != "" ? s.Cwd : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var (text, exit) = await Tools.Capture(hook.Command, cwd, max, ct, s.Id, "hook", env: env);
            text = Regex.Replace(text, @"\x1b\[[0-9;?]*[A-Za-z]", "").Trim();
            if (exit == 0) return (true, text);
            return (false, (text + "\n" + (exit is int e ? $"[code de sortie {e}]" : $"[délai dépassé après {max} s, processus arrêté]")).Trim());
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { return (false, ex.Message); }
    }

    /// <summary>"Essayer" in the editor, before the hook is saved: the user is looking at the command.</summary>
    public static async Task<JsonObject> Try(Hook hook, string cwd, string file)
    {
        var s = new Session { Cwd = cwd, Mode = "agent" };
        var full = file == "" ? "" : Tools.Resolve(cwd, file);
        var tool = hook.When == "end" ? "" : hook.On switch { "commands" => "run_command", "mcp" => "mcp__exemple__outil", "browser" => "browser_open", _ => "write_file" };
        var (ok, text) = await Run(hook, null, s, tool, full, full, CancellationToken.None);
        return new JsonObject { ["ok"] = ok, ["text"] = Cut(text, Told) };
    }

    /// <summary>What the page sends is made valid: a hook that cannot work must not look like a protection.</summary>
    public static List<Hook> Clean(List<Hook> hooks)
    {
        foreach (var h in hooks)
        {
            h.Name = h.Name.Trim(); h.Command = h.Command.Trim(); h.Files = h.Files.Trim(); h.Cwd = h.Cwd.Trim();
            if (h.Name == "") throw new Exception("Donne un nom au hook.");
            if (h.Command == "") throw new Exception("Écris la commande à lancer.");
            if (!Moments.Contains(h.When) || !Kinds.Contains(h.On)) throw new Exception("Hook invalide.");
            h.Timeout = Math.Clamp(h.Timeout, 1, MaxTimeout);
        }
        return hooks;
    }
}
