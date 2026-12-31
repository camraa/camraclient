using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace CamraClient;

public static class Tools
{
    public const int MaxOutput = 30000;

    public static readonly HashSet<string> NeedsApproval = new() { "write_file", "edit_file", "run_command", Documents.Create, Work.Organize, Guided.BugTool, Guided.CompareTool };

    static JsonObject Fn(string name, string desc, JsonObject props, params string[] required) => new()
    {
        ["type"] = "function",
        ["function"] = new JsonObject
        {
            ["name"] = name,
            ["description"] = desc,
            ["parameters"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = props,
                ["required"] = new JsonArray(required.Select(r => (JsonNode)r).ToArray()),
            }
        }
    };

    static JsonObject P(string type, string desc) => new() { ["type"] = type, ["description"] = desc };

    public static readonly HashSet<string> ReadOnly = new() { "list_dir", "read_file", "search", "web_search", "web_fetch", "run_subagent", "remember", "forget", "use_skill", "search_project_files", "read_project_file", "command_output", "stop_command", ProjectMap.Tool, Documents.Analyze, Reverse.Report, Reverse.Look, Reverse.Diff, Reverse.Save };

    /// <summary>What a sub-agent may use: reading only, never something that needs an authorization (nobody is asked inside a sub-agent, and opening a page can send files out).</summary>
    static readonly HashSet<string> SubAgent = new() { "list_dir", "read_file", "search", "web_search", ProjectMap.Tool };

    public static JsonArray SubAgentDefinitions()
    {
        var res = new JsonArray();
        foreach (var d in Definitions("agent"))
        {
            var n = d!["function"]!["name"]!.ToString();
            if (SubAgent.Contains(n) && !RequiresApproval(n)) res.Add(d.DeepClone());
        }
        return res;
    }

    /// <summary>Memory and skills of the camra.fr account (AccountAi.cs), in every mode.</summary>
    static void AddAccount(JsonArray all)
    {
        if (AccountAi.MemoryOn)
        {
            all.Add(Fn("remember", "Keep one short lasting fact about the user for future conversations.",
                new JsonObject { ["content"] = P("string", "One self-contained sentence, 400 characters at most"), ["id"] = P("integer", "Memory to replace, when correcting an existing one") }, "content"));
            all.Add(Fn("forget", "Delete a memory that is wrong or that the user asks to forget.", new JsonObject { ["id"] = P("integer", "Memory id, the number in brackets") }, "id"));
        }
        if (AccountAi.Index().Count > 0)
            all.Add(Fn("use_skill", "Load the instructions of one of the available skills.", new JsonObject { ["name"] = P("string", "Skill name, without $") }, "name"));
    }

    /// <summary>Tool definitions for a mode: agent = all, plan = read-only (+ web), chat = only memory and skills.</summary>
    public static JsonArray Definitions(string mode)
    {
        if (mode == "chat") { var few = new JsonArray(); AddAccount(few); return few; }
        var all = Definitions();
        AddAccount(all);
        if (ProjectMap.On) all.Add(ProjectMap.Definition());
        if (Store.Instance.Settings.WebTools)
        {
            all.Add(Fn("web_search", "Search the web (DuckDuckGo). Returns titles, URLs and snippets.",
                new JsonObject { ["query"] = P("string", "Search query") }, "query"));
            all.Add(Fn("web_fetch", "Download a web page (http/https) and return its readable text.",
                new JsonObject { ["url"] = P("string", "Absolute URL") }, "url"));
        }
        if (mode != "plan") return all;
        var ro = new JsonArray();
        foreach (var d in all.ToList()) if (ReadOnly.Contains(d!["function"]!["name"]!.ToString())) { all.Remove(d); ro.Add(d); }
        return ro;
    }

    public static bool RequiresApproval(string name) =>
        NeedsApproval.Contains(name) || name.StartsWith("mcp__") ||
        (name is "web_search" or "web_fetch" && Store.Instance.Settings.WebApproval);

    public static JsonArray Definitions() => new(
        Fn("list_dir", "List files and folders in a directory (relative to the project folder).",
            new JsonObject { ["path"] = P("string", "Directory path. Default: project folder.") }),
        Fn("read_file", "Read a text file, or the text of a PDF, Word, Excel or PowerPoint file. Returns numbered lines.",
            new JsonObject
            {
                ["path"] = P("string", "File path"),
                ["offset"] = P("integer", "First line (1-based)"),
                ["limit"] = P("integer", "Max lines (default 2000)"),
            }, "path"),
        Fn("write_file", "Create or overwrite a file with the given content.",
            new JsonObject { ["path"] = P("string", "File path"), ["content"] = P("string", "Full file content") }, "path", "content"),
        Fn("edit_file", "Replace an exact, unique string in a file.",
            new JsonObject
            {
                ["path"] = P("string", "File path"),
                ["old_string"] = P("string", "Exact text to replace (must be unique)"),
                ["new_string"] = P("string", "Replacement text"),
            }, "path", "old_string", "new_string"),
        Fn(Documents.Create, "Create a real Word, Excel, PowerPoint or PDF file in the project from text. The extension of the path chooses the format. Same content rules as the docx, xlsx, pptx and pdf artifacts, ```chart blocks included (\"file\" = a spreadsheet of the project). Use it instead of a script or a library.",
            new JsonObject
            {
                ["path"] = P("string", "File path ending in .docx, .xlsx, .pptx or .pdf"),
                ["content"] = P("string", "docx, pdf: Markdown. pptx: Markdown with a --- line between slides. xlsx: ## Sheet name, then CSV with formulas"),
                ["title"] = P("string", "Title of the document"),
            }, "path", "content"),
        Fn(Documents.Analyze, "Exact summary and calculations on all the rows of a CSV or Excel file. Without queries: columns, types, totals, first rows. With queries: one table of results each.",
            new JsonObject
            {
                ["path"] = P("string", "File path (.csv, .tsv, .xlsx, .xlsm)"),
                ["queries"] = new JsonObject
                {
                    ["type"] = "array",
                    ["description"] = "Up to 12 objects with the same fields as a ```chart block: x, by, y, split, where, sort, limit, columns, sheet, title. Example: {\"x\":\"Region\",\"y\":\"sum(Amount)\",\"sort\":\"-y\"}",
                    ["items"] = new JsonObject { ["type"] = "object" },
                },
            }, "path"),
        Fn("search", "Search file contents with a regular expression (recursive).",
            new JsonObject
            {
                ["pattern"] = P("string", "Regex"),
                ["path"] = P("string", "Directory to search (default project folder)"),
                ["glob"] = P("string", "File name filter, e.g. *.cs"),
            }, "pattern"),
        Fn("run_command", $"Run a {Platform.Shell} command in the project folder and return its output.",
            new JsonObject
            {
                ["command"] = P("string", Platform.Shell + " command"),
                ["timeout_seconds"] = P("integer", "Timeout (default 120, max 600)"),
                ["background"] = P("boolean", "true = leave it running (dev server, watch, long build) and return an id at once"),
            }, "command"),
        Fn("command_output", "Read what a background command printed since the last reading, and whether it is still running.",
            new JsonObject { ["id"] = P("string", "Id returned by run_command"), ["wait_seconds"] = P("integer", "Wait for its end, at most this long (default 0, max 300)") }, "id"),
        Fn("stop_command", "Stop a background command.", new JsonObject { ["id"] = P("string", "Id returned by run_command") }, "id"),
        Fn("run_subagent", "Give a research task to a sub-agent that only reads (files, search, web search; it cannot open web pages) with its own context, and get back its summary. Use it for wide explorations that would fill the conversation. Several calls in the same answer run in parallel.",
            Plugins.AddAgentChoice(new JsonObject { ["task"] = P("string", "Self-contained task: the sub-agent does not see the conversation. Say what to find and what to report."), ["title"] = P("string", "A few words shown to the user") }), "task")
    );

    internal static string Resolve(string cwd, string? path)
    {
        var baseDir = string.IsNullOrEmpty(cwd) ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) : cwd;
        if (string.IsNullOrWhiteSpace(path)) return baseDir;
        path = Environment.ExpandEnvironmentVariables(path.Trim().Trim('"'));
        return Path.GetFullPath(Path.IsPathRooted(path) ? path : Path.Combine(baseDir, path));
    }

    static string Arg(JsonNode? a, string k) => a?[k]?.ToString() ?? "";
    static int IntArg(JsonNode? a, string k, int def) =>
        a?[k] is JsonNode n && int.TryParse(n.ToString(), out var v) ? v : def;

    public static string Describe(string name, JsonNode? args) => name switch
    {
        "run_command" => Arg(args, "command"),
        Guided.BugTool or Guided.CompareTool => Guided.Describe(name, args),
        "write_file" or "edit_file" or "read_file" or Documents.Create or Documents.Analyze or Reverse.Report or Reverse.Save => Arg(args, "path"),
        Reverse.Look => $"{Arg(args, "path")} · {Arg(args, "what")} {Arg(args, "address")}{Arg(args, "filter")}".TrimEnd(),
        Reverse.Diff => $"{Arg(args, "old")} → {Arg(args, "new")} {Arg(args, "function")}".TrimEnd(),
        "list_dir" => Arg(args, "path") is { Length: > 0 } p ? p : ".",
        "search" => Arg(args, "pattern"),
        ProjectMap.Tool => Arg(args, "symbol") is { Length: > 0 } sy ? sy : Arg(args, "path") is { Length: > 0 } mp ? mp : ".",
        "web_search" or "search_project_files" => Arg(args, "query"),
        "web_fetch" or "browser_open" => Arg(args, "url"),
        "browser_click" => $"[{Arg(args, "ref")}]",
        "browser_type" => $"[{Arg(args, "ref")}] {Arg(args, "text")}",
        "run_subagent" => Arg(args, "title") is { Length: > 0 } tt ? tt : Arg(args, "task"),
        "remember" => Arg(args, "content"),
        "use_skill" or "read_project_file" => Arg(args, "name"),
        Goals.Tool => Arg(args, "status"),
        Swarm.StartTool => string.Join(" · ", Swarm.Read(args).Tasks.Select(t => t.Title)),
        Swarm.AuditTool => "",
        "forget" or "command_output" or "stop_command" => Arg(args, "id"),
        Schedule.Tool => Arg(args, "name"),
        Work.Organize => Work.DescribeMoves(args),
        "pc_open" or "pc_read" => Arg(args, "app"),
        "pc_click" => $"[{Arg(args, "ref")}]",
        "pc_type" => $"[{Arg(args, "ref")}] {Arg(args, "text")}",
        "pc_key" => Arg(args, "keys"),
        DebugTools.Tool => new[] { Arg(args, "dump"), Arg(args, "build"), Arg(args, "pid") is { Length: > 0 } pid ? "PID " + pid : "" }.FirstOrDefault(x => x != "") ?? "",
        _ => args?.ToJsonString() ?? ""
    };

    static string Trunc(string s) => s.Length <= MaxOutput ? s : s[..MaxOutput] + $"\n… [tronqué, {s.Length - MaxOutput} caractères de plus]";

    /// <param name="jail">Turns asked from camra.fr: the only folder the file tools may touch (see <see cref="Confine"/>). null = no limit.</param>
    public static async Task<string> Execute(string name, JsonNode? args, Session s, CancellationToken ct, string? jail = null)
    {
        var cwd = s.Cwd;
        try
        {
            string P(string? path) => jail == null ? Resolve(cwd, path) : Confine(jail, Resolve(string.IsNullOrEmpty(cwd) ? jail : cwd, path));
            if (s.Mode == "plan" && !ReadOnly.Contains(name))
                return "Refusé : en mode Plan, seuls la lecture et la recherche sont autorisées. Propose le plan ; l'utilisateur le fera exécuter ensuite.";
            if (s.Mode == "chat" && !AccountAi.Handles(name) && !Spaces.Handles(name)) return "Refusé : le mode Chat n'a pas accès aux fichiers ni aux commandes.";
            if (ReverseTools.OffFor(name) is { } off) return Frida.Disabled(off.Name);
            if (name.StartsWith("mcp__")) return await Mcp.Instance.Call(name, args, ct);
            if (Spaces.Handles(name)) return await Spaces.Execute(name, args, s, ct);
            if (name is "remember" or "forget" && s.Private) return "Refusé : une conversation privée n'a pas accès à la mémoire.";
            if (name is "remember" or "forget" && Spaces.Foreign(s)) return "Refusé : un assistant ou un skill créé par une autre personne n'a pas accès à la mémoire.";
            if (AccountAi.Handles(name)) return await AccountAi.Execute(name, args, ct);
            if (name == "command_output") return await Background.Output(Arg(args, "id"), s.Id, IntArg(args, "wait_seconds", 0), ct);
            if (name == "stop_command") return await Background.Stop(Arg(args, "id"), s.Id);
            if (name == "run_command" && Arg(args, "background").Equals("true", StringComparison.OrdinalIgnoreCase))
                return await Background.Start(Arg(args, "command"), Resolve(cwd, null), s.Id, ct);
            if (name == "read_file" && DocText.IsDoc(Arg(args, "path")) && P(Arg(args, "path")) is var doc && File.Exists(doc))
                return ReadDoc(doc, IntArg(args, "offset", 1), IntArg(args, "limit", 2000));
            if (name == ProjectMap.Tool)
                return Trunc(await ProjectMap.Answer(cwd, Arg(args, "path") is { Length: > 0 } mapped ? P(mapped) : null, Arg(args, "symbol"), jail, ct));
            if (Reverse.Handles(name)) return Trunc(await Task.Run(() => Reverse.Execute(name, args, P, s, ct), ct));
            if (name == Work.Organize) return jail == null ? await Task.Run(() => Work.OrganizeFiles(s, args)) : "Refusé : indisponible depuis camra.fr.";
            if (name == "web_search") return await Features.WebSearch(Arg(args, "query"), ct);
            if (name == "web_fetch") return await Features.WebFetch(Arg(args, "url"), ct);
            if (jail != null && name == "search" && !SafeGlob(Arg(args, "glob")))
                return "Refusé : le filtre de fichiers ne peut pas contenir de dossier ni « .. ».";
            if (Documents.Handles(name)) return Trunc(await Documents.Execute(name, P(Arg(args, "path")), args, s, jail ?? cwd, ct));
            if (name is "write_file" or "edit_file")
            {
                var path = P(Arg(args, "path"));
                if (Plugins.Protected(path)) return "Refusé : les réglages et les plugins de CAMRA se modifient dans l'application, pas par l'agent.";
                Changes.Record(s, path, name);
                try { return name == "write_file" ? WriteFile(path, Arg(args, "content")) : EditFile(path, Arg(args, "old_string"), Arg(args, "new_string")); }
                finally { Changes.Done(s.Id, path); }
            }
            return name switch
            {
                "list_dir" => ListDir(P(Arg(args, "path"))),
                "read_file" => ReadFile(P(Arg(args, "path")), IntArg(args, "offset", 1), IntArg(args, "limit", 2000)),
                "search" => Search(P(Arg(args, "path")), Arg(args, "pattern"), Arg(args, "glob"), jail != null, ct),
                "run_command" => await Run(Arg(args, "command"), Resolve(cwd, null), Math.Clamp(IntArg(args, "timeout_seconds", 120), 1, 600), ct, s.Id, "agent"),
                _ => $"Erreur : outil inconnu « {name} »."
            };
        }
        catch (OperationCanceledException) { throw; }
        catch (UnauthorizedAccessException ex) when (jail != null) { return ex.Message; }
        catch (Exception ex) { return "Erreur : " + ex.Message; }
    }

    static string ReadDoc(string path, int offset, int limit)
    {
        var lines = DocText.ExtractFile(path).Split('\n');
        offset = Math.Max(1, offset);
        var sb = new StringBuilder();
        for (int i = offset - 1; i < lines.Length && i - (offset - 1) < limit && sb.Length <= MaxOutput; i++)
            sb.Append(i + 1).Append('\t').Append(lines[i]).Append('\n');
        return sb.Length == 0 ? $"(rien après la ligne {lines.Length})" : Trunc(sb.ToString());
    }

    static bool SafeGlob(string glob) => glob.IndexOfAny(['/', '\\', ':']) < 0 && !glob.Contains("..");

    static readonly StringComparison PathCmp = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    /// <summary>
    /// Turns asked from camra.fr may only touch files inside <paramref name="root"/> (the folder chosen for remote control):
    /// the path must stay under it once "..", "~" and variables are resolved, and nothing between the root and the target
    /// may be a symbolic link or a junction (they could lead anywhere on the PC). Throws <see cref="UnauthorizedAccessException"/>.
    /// </summary>
    public static string Confine(string root, string path)
    {
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
            throw new UnauthorizedAccessException("Refusé : aucun dossier de pilotage choisi dans l'application (Réglages → Compte).");
        var top = Path.GetFullPath(root);
        if (!Path.EndsInDirectorySeparator(top)) top += Path.DirectorySeparatorChar;
        var full = Path.GetFullPath(path);
        var inside = (full + Path.DirectorySeparatorChar).Equals(top, PathCmp) || full.StartsWith(top, PathCmp);
        // "file.txt:stream" (NTFS alternate streams) and device paths are refused too
        if (!inside || full.IndexOf(':', Math.Min(full.Length, 2)) >= 0)
            throw new UnauthorizedAccessException($"Refusé : depuis camra.fr, seul le dossier {top.TrimEnd(Path.DirectorySeparatorChar)} est accessible.");
        var cur = top.TrimEnd(Path.DirectorySeparatorChar);
        if (full.Length > top.Length)
            foreach (var part in full[top.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
            {
                cur = Path.Combine(cur, part);
                if (IsLink(cur)) throw new UnauthorizedAccessException($"Refusé : {cur} est un lien (lien symbolique ou jonction), interdit depuis camra.fr.");
            }
        return full;
    }

    internal static bool IsLink(string p)
    {
        try
        {
            if (!File.Exists(p) && !Directory.Exists(p)) return false; // will be created as a plain file / folder
            return (File.GetAttributes(p) & FileAttributes.ReparsePoint) != 0;
        }
        catch { return true; }
    }

    static string ListDir(string dir)
    {
        if (!Directory.Exists(dir)) return $"Erreur : dossier introuvable : {dir}";
        var sb = new StringBuilder($"{dir}\n");
        foreach (var d in Directory.GetDirectories(dir).OrderBy(x => x).Take(500)) sb.Append(Path.GetFileName(d)).Append("/\n");
        foreach (var f in Directory.GetFiles(dir).OrderBy(x => x).Take(1000))
            sb.Append(Path.GetFileName(f)).Append("  (").Append(new FileInfo(f).Length).Append(" o)\n");
        return Trunc(sb.ToString());
    }

    const long BigFile = 20_000_000; // bytes: above, read line by line (a log of 240 MB took 1.4 GB of memory for 10 lines)

    static string ReadFile(string path, int offset, int limit)
    {
        if (!File.Exists(path)) return $"Erreur : fichier introuvable : {path}";
        offset = Math.Max(1, offset);
        var sb = new StringBuilder();
        var n = 0;
        foreach (var line in new FileInfo(path).Length > BigFile ? TextFile.Stream(path) : TextFile.Lines(TextFile.Read(path).Text))
        {
            if (++n < offset) continue;
            if (n - offset >= limit || sb.Length > 100 * MaxOutput) break;
            sb.Append(n).Append('\t').Append(line).Append('\n');
        }
        if (n == 0) return "(fichier vide)";
        return n < offset ? $"(rien après la ligne {n})" : Trunc(sb.ToString());
    }

    static string WriteFile(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        // an existing file keeps its encoding, unless the new text has characters it cannot hold
        if (!(File.Exists(path) && new FileInfo(path).Length > 0 && TextFile.TryWrite(path, content, TextFile.Read(path).Encoding)))
            File.WriteAllText(path, content, new UTF8Encoding(false));
        return $"Écrit : {path} ({content.Length} caractères)";
    }

    static string EditFile(string path, string oldS, string newS)
    {
        if (!File.Exists(path)) return $"Erreur : fichier introuvable : {path}";
        if (oldS == "") return "Erreur : old_string vide.";
        var (text, encoding) = TextFile.Read(path);
        var idx = text.IndexOf(oldS, StringComparison.Ordinal);
        if (idx < 0) return "Erreur : old_string introuvable dans le fichier.";
        if (text.IndexOf(oldS, idx + oldS.Length, StringComparison.Ordinal) >= 0) return "Erreur : old_string apparaît plusieurs fois ; ajoute du contexte.";
        if (!TextFile.TryWrite(path, text[..idx] + newS + text[(idx + oldS.Length)..], encoding))
            return $"Erreur : ce fichier est encodé en {encoding.WebName}, qui ne contient pas certains caractères de new_string (emoji, flèches…). Rien n'a été modifié : utilise d'autres caractères.";
        return $"Modifié : {path}";
    }

    static readonly HashSet<string> SkipDirs = new(StringComparer.OrdinalIgnoreCase) { ".git", "node_modules", "bin", "obj", ".venv", "dist", "build" };

    static string Search(string dir, string pattern, string glob, bool noLinks, CancellationToken ct)
    {
        if (!Directory.Exists(dir)) return $"Erreur : dossier introuvable : {dir}";
        var rx = new Regex(pattern, RegexOptions.Compiled, TimeSpan.FromSeconds(2));
        var sb = new StringBuilder();
        int hits = 0;
        foreach (var f in Walk(dir, string.IsNullOrEmpty(glob) ? "*" : glob, noLinks, ct))
        {
            try
            {
                if (new FileInfo(f).Length > 2_000_000) continue;
                int n = 0;
                foreach (var line in TextFile.Lines(TextFile.Read(f).Text))
                {
                    if (++n % 1000 == 0) ct.ThrowIfCancellationRequested();
                    if (rx.IsMatch(line))
                    {
                        sb.Append(Path.GetRelativePath(dir, f)).Append(':').Append(n).Append(": ").Append(line.Trim()).Append('\n');
                        if (++hits >= 300) return Trunc(sb + "… (300 résultats max)");
                    }
                }
            }
            catch (OperationCanceledException) { throw; }
            catch { }
        }
        return hits == 0 ? "Aucun résultat." : Trunc(sb.ToString());
    }

    /// <summary>A folder that leads to another one (its own parent sometimes, and the walk would never end). Unlike IsLink, false for the folders of OneDrive.</summary>
    static bool LeadsElsewhere(string dir)
    {
        try { return (File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0 && new DirectoryInfo(dir).LinkTarget != null; }
        catch { return true; }
    }

    /// <summary>The files under a folder. Links to other folders are never followed.</summary>
    /// <param name="noLinks">Leaves out the links to files too.</param>
    internal static IEnumerable<string> Walk(string dir, string glob, bool noLinks = false, CancellationToken ct = default)
    {
        var stack = new Stack<string>();
        stack.Push(dir);
        while (stack.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var d = stack.Pop();
            string[] files = [], dirs = [];
            try { files = Directory.GetFiles(d, glob); dirs = Directory.GetDirectories(d); } catch { }
            foreach (var f in files) if (!noLinks || !IsLink(f)) yield return f;
            foreach (var sd in dirs) if (!SkipDirs.Contains(Path.GetFileName(sd)) && !(noLinks ? IsLink(sd) : LeadsElsewhere(sd))) stack.Push(sd);
        }
    }

    /// <summary>Project files for @-mention autocomplete (relative paths, fuzzy-ranked).</summary>
    public static JsonArray ListFiles(string cwd, string query, int limit = 40)
    {
        var res = new JsonArray();
        if (string.IsNullOrEmpty(cwd) || !Directory.Exists(cwd)) return res;
        query = query.Replace('\\', '/').ToLowerInvariant();
        var scored = new List<(int score, string rel)>();
        int seen = 0;
        foreach (var f in Walk(cwd, "*"))
        {
            if (++seen > 20000) break;
            var rel = Path.GetRelativePath(cwd, f).Replace('\\', '/');
            var low = rel.ToLowerInvariant();
            int score;
            if (query == "") score = 1000 - rel.Count(c => c == '/') * 100 - rel.Length;
            else
            {
                var name = Path.GetFileName(low);
                if (name.StartsWith(query)) score = 3000 - rel.Length;
                else if (name.Contains(query)) score = 2000 - rel.Length;
                else if (low.Contains(query)) score = 1000 - rel.Length;
                else
                {
                    int qi = 0;
                    foreach (var ch in low) if (qi < query.Length && ch == query[qi]) qi++;
                    if (qi < query.Length) continue;
                    score = 100 - rel.Length;
                }
            }
            scored.Add((score, rel));
        }
        foreach (var (_, rel) in scored.OrderByDescending(x => x.score).Take(limit)) res.Add(rel);
        return res;
    }

    public static string ReadForMention(string cwd, string rel)
    {
        var path = Resolve(cwd, rel);
        if (!File.Exists(path)) return "";
        var fi = new FileInfo(path);
        if (DocText.IsDoc(path)) { try { return DocText.Attach(path, DocText.ReadShared(path)).text; } catch (Exception ex) { return $"({ex.Message})"; } }
        if (fi.Length > 300_000) return $"(fichier trop gros pour être joint : {fi.Length} octets)";
        return TextFile.Read(path).Text;
    }

    static string? _shell;
    /// <summary>No PowerShell 7 on this PC: the one of Windows, where scripts (npm.ps1) are refused by default.</summary>
    internal static bool WindowsPowerShell => OperatingSystem.IsWindows() && Shell == "powershell.exe";
    static string Shell => _shell ??= FindPwsh() ?? "powershell.exe";

    static string? FindPwsh()
    {
        foreach (var p in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';'))
        {
            try { var c = Path.Combine(p, "pwsh.exe"); if (File.Exists(c)) return c; } catch { }
        }
        return null;
    }

    // ---- running process registry (background activity) ----
    public sealed record ProcInfo(string Id, string Command, string Cwd, string? SessionId, string Source, long Start, Process P);
    public static readonly System.Collections.Concurrent.ConcurrentDictionary<string, ProcInfo> Procs = new();
    public static Action<string, JsonObject>? OnProc;

    public static JsonArray ProcList() => new(Procs.Values.OrderBy(p => p.Start).Select(p => (JsonNode)new JsonObject
    {
        ["id"] = p.Id, ["command"] = p.Command, ["cwd"] = p.Cwd, ["sessionId"] = p.SessionId, ["source"] = p.Source, ["start"] = p.Start,
    }).ToArray());

    public static bool Kill(string id)
    {
        if (!Procs.TryGetValue(id, out var p)) return false;
        try { p.P.Kill(true); } catch { }
        return true;
    }

    /// <summary>How a command is started: PowerShell on Windows, zsh on macOS, bash on Linux. A missing folder becomes the user's one.</summary>
    internal static ProcessStartInfo ShellInfo(string command, ref string cwd)
    {
        if (!Directory.Exists(cwd)) cwd = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var psi = new ProcessStartInfo(OperatingSystem.IsWindows() ? Shell : Platform.UnixShell)
        {
            WorkingDirectory = cwd,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        if (!OperatingSystem.IsWindows())
        {
            psi.ArgumentList.Add("-c");
            psi.ArgumentList.Add(command);
            return psi;
        }
        psi.ArgumentList.Add("-NoProfile");
        psi.ArgumentList.Add("-NonInteractive");
        psi.ArgumentList.Add("-Command");
        psi.ArgumentList.Add("[Console]::OutputEncoding=[Text.Encoding]::UTF8; $ProgressPreference='SilentlyContinue'; " + command);
        return psi;
    }

    internal static string Register(Process p, string command, string cwd, string? sessionId, string source)
    {
        var info = new ProcInfo(Guid.NewGuid().ToString("N")[..8], command, cwd, sessionId, source, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), p);
        Procs[info.Id] = info;
        OnProc?.Invoke("proc.start", new JsonObject { ["id"] = info.Id, ["command"] = command, ["sessionId"] = sessionId, ["source"] = source, ["start"] = info.Start });
        return info.Id;
    }

    internal static void Unregister(string id)
    {
        Procs.TryRemove(id, out _);
        OnProc?.Invoke("proc.end", new JsonObject { ["id"] = id });
    }

    public static async Task<string> Run(string command, string cwd, int timeoutSec, CancellationToken ct, string? sessionId = null, string source = "shell")
    {
        var (text, exit) = await Capture(command, cwd, timeoutSec, ct, sessionId, source);
        return exit is int e ? Trunc((text.Length == 0 ? "(aucune sortie)\n" : text) + $"[code de sortie {e}]")
            : Trunc(text + $"\n[délai dépassé après {timeoutSec} s, processus arrêté]");
    }

    /// <param name="tests">A test run: its end matters more than its start, and it must neither watch files nor draw colors.</param>
    /// <returns>The output, and the exit code (null = stopped after the time limit).</returns>
    internal static async Task<(string Text, int? Exit)> Capture(string command, string cwd, int timeoutSec, CancellationToken ct, string? sessionId, string source, bool tests = false, Dictionary<string, string>? env = null)
    {
        var psi = ShellInfo(command, ref cwd);
        if (env != null) foreach (var (k, v) in env) psi.Environment[k] = v;
        if (tests) { psi.Environment["CI"] = "true"; psi.Environment["NO_COLOR"] = "1"; }
        using var p = new Process { StartInfo = psi };
        var output = new StringBuilder();
        // only the start is ever shown (Trunc), or the end for tests: stop keeping text past a few times that, so a very chatty command cannot fill the memory
        var dropped = false;
        void Add(string? line)
        {
            if (line == null) return;
            lock (output)
            {
                if (tests && output.Length > MaxOutput * 4) output.Remove(0, output.Length - MaxOutput);
                if (output.Length < MaxOutput * 4 || tests) output.Append(line).Append('\n'); else dropped = true;
            }
        }
        p.OutputDataReceived += (_, e) => Add(e.Data);
        p.ErrorDataReceived += (_, e) => Add(e.Data);
        p.Start();
        var id = Register(p, command, cwd, sessionId, source);
        try
        {
            p.StandardInput.Close();
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(timeoutSec));
            try { await p.WaitForExitAsync(cts.Token); }
            catch (OperationCanceledException)
            {
                try { p.Kill(true); } catch { }
                if (ct.IsCancellationRequested) throw;
                lock (output) return (output.ToString(), null);
            }
            p.WaitForExit();
        }
        finally
        {
            Unregister(id);
        }
        lock (output) return (output.ToString() + (dropped ? "… [sortie trop longue, la suite n'a pas été gardée]\n" : ""), p.ExitCode);
    }
}
