using System.Text;
using System.Text.Json.Nodes;

namespace CamraClient;

/// <summary>
/// Work mode, for people who do not write code: a goal and a folder, and the agent hands over finished files.
/// It is the Agent mode (or Plan, when the steps are shown first) of a conversation marked Session.Work, with other instructions and two more tools:
/// organize_files (move and rename inside the folder; never deletes nor replaces, and can be undone) and deliver_files (the card with the finished files).
/// The user can allow, once and at the start, the files of that folder: see <see cref="Covers"/> for what this never includes.
/// </summary>
public static class Work
{
    public const string Organize = "organize_files", Deliver = "deliver_files";
    const int MaxMoves = 300, MaxFiles = 20;

    public static bool CanUse(Session s) => s.Work && s.Mode == "agent";

    // ------------------------------------------------------------------ what the model sees

    static JsonObject P(string type, string desc) => new() { ["type"] = type, ["description"] = desc };
    static JsonObject ListOf(JsonObject props, string desc, params string[] required) => new()
    {
        ["type"] = "array", ["description"] = desc,
        ["items"] = new JsonObject { ["type"] = "object", ["properties"] = props, ["required"] = new JsonArray(required.Select(r => (JsonNode)r).ToArray()) },
    };
    static JsonObject Fn(string name, string desc, string arg, JsonObject list) => new()
    {
        ["type"] = "function",
        ["function"] = new JsonObject
        {
            ["name"] = name, ["description"] = desc,
            ["parameters"] = new JsonObject { ["type"] = "object", ["properties"] = new JsonObject { [arg] = list }, ["required"] = new JsonArray(arg) },
        },
    };

    public static void AddTools(JsonArray defs, Session s)
    {
        if (!CanUse(s)) return;
        defs.Add(Fn(Organize, "Move or rename files inside the work folder. Missing folders are created. Nothing is ever deleted or replaced, and the user can undo it.", "moves",
            ListOf(new JsonObject { ["from"] = P("string", "File to move"), ["to"] = P("string", "New path, with the file name and the same extension") }, $"The moves, in order ({MaxMoves} at most)", "from", "to")));
        defs.Add(Fn(Deliver, "Show the finished files to the user, with buttons to open them. Call it once at the end, only with the files the user asked for.", "files",
            ListOf(new JsonObject { ["path"] = P("string", "File path"), ["note"] = P("string", "What it contains, in a few words, in the user's language") }, "The finished files, the most important first", "path")));
        // somebody who does not read commands must know what they are accepting
        foreach (var d in defs)
            if (d?["function"]?["name"]?.ToString() == "run_command")
                d["function"]!["parameters"]!["properties"]!["why"] = P("string", "Always fill it: what this command does and what it changes, in one plain sentence, in the user's language");
    }

    public static string Prompt(Session s)
    {
        if (!s.Work || s.Mode is not ("agent" or "plan")) return "";
        var sb = new StringBuilder("Mode TRAVAIL : l'utilisateur te confie un but et un dossier, et attend un résultat fini. Il ne code pas : écris simplement, sans jargon, sans nom d'outil ni de commande. ")
            .Append("« Projet » désigne ici son dossier de travail. ");
        if (s.Mode == "plan")
            return sb.Append("Ton plan compte 3 à 7 étapes courtes, et dit quels fichiers il recevra et ce qui changera dans son dossier. Pas de détail technique.\n").ToString();
        sb.Append("Regarde d'abord ce que contient le dossier, puis tiens la liste des étapes avec update_tasks : c'est ce qu'il voit avancer. ")
            .Append("Ses fichiers d'origine restent intacts : crée de nouveaux fichiers, sauf s'il demande de modifier les siens. Pour ranger ou renommer, utilise organize_files. Ne supprime rien : s'il demande de supprimer, range dans un dossier « À supprimer » et dis-le. ")
            .Append("N'invente aucun chiffre ni aucun fait : ce qui manque est signalé dans le résultat. ");
        if (Tools.Definitions("agent").Any(d => d?["function"]?["name"]?.ToString() == "create_document"))
            sb.Append("Pour un document, un tableau, une présentation ou un PDF, crée un vrai fichier avec create_document. ");
        return sb.Append("N'utilise run_command que si aucun autre outil ne convient. ")
            .Append("À la fin, relis chaque fichier créé, montre-les avec deliver_files, puis conclus en deux ou trois phrases : ce qui est prêt et ce qu'il doit vérifier.\n").ToString();
    }

    // ------------------------------------------------------------------ the authorization given at the start

    static readonly StringComparison PathCmp = OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
    static string Slash(string p) => Path.EndsInDirectorySeparator(p) ? p : p + Path.DirectorySeparatorChar;
    static bool Inside(string folder, string path) => Slash(path).StartsWith(Slash(folder), PathCmp);

    /// <summary>A whole disk, the user's whole folder or a folder of the system: too much for one click, each file is asked.</summary>
    public static bool TooWide(string folder)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Path.IsPathFullyQualified(folder)) return true;
        folder = Path.GetFullPath(folder);
        string Of(Environment.SpecialFolder f) => Environment.GetFolderPath(f);
        var home = Of(Environment.SpecialFolder.UserProfile);
        if (Path.GetPathRoot(folder) is { } root && Slash(root).Equals(Slash(folder), PathCmp)) return true;
        if (home != "" && Inside(folder, home)) return true;
        var system = new[]
        {
            Of(Environment.SpecialFolder.Windows), Of(Environment.SpecialFolder.ProgramFiles), Of(Environment.SpecialFolder.ProgramFilesX86), Of(Environment.SpecialFolder.CommonApplicationData),
            OperatingSystem.IsWindows() && home != "" ? Path.Combine(home, "AppData") : "", Store.Instance.DataDir,
        };
        // a hidden folder (.ssh, .config…) holds settings, not documents
        return system.Any(d => d != "" && (Inside(d, folder) || Inside(folder, d))) || Hidden(folder);
    }

    static bool Hidden(string path) => path.Split('/', '\\').Any(x => x.Length > 1 && x[0] == '.' && x != "..");

    // a file of these kinds runs something when it is opened
    static readonly HashSet<string> Runs = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".com", ".scr", ".pif", ".bat", ".cmd", ".ps1", ".psm1", ".psd1", ".vbs", ".vbe", ".js", ".jse", ".wsf", ".wsh", ".hta", ".msi", ".msp", ".msc", ".cpl", ".dll", ".sys", ".reg", ".inf", ".lnk", ".url",
        ".scf", ".jar", ".appref-ms", ".application", ".gadget", ".chm", ".iso", ".img", ".vhd", ".vhdx", ".library-ms", ".search-ms", ".settingcontent-ms", ".sh", ".command", ".desktop", ".app", ".pkg", ".dmg", ".deb", ".rpm",
        ".docm", ".dotm", ".xlsm", ".xltm", ".xlam", ".xll", ".pptm", ".potm", ".ppam", ".ppsm", ".py", ".pyw", ".rb", ".pl",
    };

    static bool Plain(string path) => !Runs.Contains(Path.GetExtension(path.TrimEnd(' ', '.'))) && Path.GetExtension(path) != "" && !path.EndsWith(' ') && !path.EndsWith('.');

    /// <summary>
    /// True when "Camra can create and change the files of this folder", given for <paramref name="folder"/>, covers this call.
    /// Never: outside of it or through a link, a hidden folder, a program or a script, a file too big to be put back by an undo, a command.
    /// </summary>
    public static bool Covers(string folder, Session s, string name, JsonNode? args)
    {
        if (folder == "" || !CanUse(s) || !Slash(folder).Equals(Slash(s.Cwd), PathCmp) || TooWide(folder)) return false;
        if (name == Organize) return true; // checks each move itself, below
        if (name is not ("write_file" or "edit_file" or "create_document")) return false;
        try
        {
            var path = Resolve(s, args?["path"]?.ToString());
            return !Hidden(Path.GetRelativePath(folder, path)) && Plain(path) && (!File.Exists(path) || new FileInfo(path).Length <= Changes.MaxCopy);
        }
        catch { return false; }
    }

    /// <summary>A file of this folder, not hidden and not behind a link, small enough to be put back by an undo.</summary>
    public static bool InFolder(string folder, Session s, JsonNode? args)
    {
        try
        {
            var path = Resolve(s, args?["path"]?.ToString());
            return !Hidden(Path.GetRelativePath(folder, path)) && (!File.Exists(path) || new FileInfo(path).Length <= Changes.MaxCopy);
        }
        catch { return false; }
    }

    /// <summary>The full path, inside the work folder and through no link, or an exception that says why not.</summary>
    static string Resolve(Session s, string? path)
    {
        path = (path ?? "").Trim().Trim('"');
        if (path == "") throw new Exception("chemin vide.");
        var full = Path.GetFullPath(Path.IsPathRooted(path) ? path : Path.Combine(s.Cwd, path));
        if (s.Cwd == "" || !Directory.Exists(s.Cwd)) throw new Exception("aucun dossier de travail.");
        if (!Inside(s.Cwd, full)) throw new Exception($"{path} est hors du dossier de travail.");
        try { return Tools.Confine(s.Cwd, full); }
        catch (UnauthorizedAccessException) { throw new Exception($"{path} passe par un lien vers un autre endroit."); }
    }

    // ------------------------------------------------------------------ tools

    static IEnumerable<JsonObject> Items(JsonNode? args, string key)
    {
        var n = args?[key];
        if (n is JsonValue v && v.TryGetValue<string>(out var text)) try { n = JsonNode.Parse(text); } catch { } // some models send a list as text
        return (n as JsonArray)?.OfType<JsonObject>() ?? [];
    }

    public static string DescribeMoves(JsonNode? args) => string.Join("\n", Items(args, "moves").Select(m => $"{m["from"]} → {m["to"]}"));

    /// <summary>The files a call to organize_files leaves and makes, for the hooks: a hook that protects a file protects it here too.</summary>
    public static IEnumerable<string?> Moved(JsonNode? args, bool from) => Items(args, "moves").SelectMany(m => from ? new[] { m["from"]?.ToString(), m["to"]?.ToString() } : [m["to"]?.ToString()]);

    /// <summary>All the moves are checked before the first one is made.</summary>
    public static string OrganizeFiles(Session s, JsonNode? args)
    {
        if (!CanUse(s)) return "Refusé : disponible seulement en mode Travail.";
        var asked = Items(args, "moves").ToList();
        if (asked.Count == 0) return "Erreur : aucun déplacement dans « moves ».";
        if (asked.Count > MaxMoves) return $"Erreur : {MaxMoves} déplacements au plus par appel.";
        var moves = new List<(string From, string To)>();
        var cmp = OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;
        HashSet<string> gone = new(cmp), made = new(cmp);
        foreach (var m in asked)
        {
            string from, to;
            try { (from, to) = (Resolve(s, m["from"]?.ToString()), Resolve(s, m["to"]?.ToString())); }
            catch (Exception ex) { return "Erreur, rien n'a été déplacé : " + ex.Message; }
            string? why = !made.Contains(from) && (gone.Contains(from) || !File.Exists(from)) ? $"{m["from"]} n'existe pas (seuls des fichiers se déplacent, pas des dossiers)"
                : !Path.GetExtension(from).Equals(Path.GetExtension(to), StringComparison.OrdinalIgnoreCase) ? $"{m["to"]} change l'extension du fichier"
                : Hidden(Path.GetRelativePath(s.Cwd, from)) || Hidden(Path.GetRelativePath(s.Cwd, to)) ? $"{m["from"]} : les fichiers et dossiers cachés ne se déplacent pas"
                : !from.Equals(to, PathCmp) && (made.Contains(to) || Directory.Exists(to) || File.Exists(to) && !gone.Contains(to)) ? $"{m["to"]} existe déjà"
                : null;
            if (why != null) return $"Erreur, rien n'a été déplacé : {why}.";
            if (from == to) continue;
            gone.Add(from); made.Remove(from);
            made.Add(to); gone.Remove(to);
            moves.Add((from, to));
        }
        var done = 0;
        try { foreach (var (from, to) in moves) { Changes.Move(s, from, to); done++; } }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return $"Erreur : {done} fichier(s) déplacé(s) sur {moves.Count}, arrêt sur {Path.GetRelativePath(s.Cwd, moves[done].From)} ({ex.Message}).";
        }
        return $"{done} fichier(s) déplacé(s) ou renommé(s).";
    }

    /// <summary>The text for the model, and the files as the screen shows them: [{path, name, size, note}].</summary>
    public static (string Text, JsonArray? Files) DeliverFiles(Session s, JsonNode? args)
    {
        var files = new JsonArray();
        var missing = new List<string>();
        foreach (var f in Items(args, "files").Take(MaxFiles))
        {
            try
            {
                var path = Resolve(s, f["path"]?.ToString());
                if (!File.Exists(path)) { missing.Add($"{f["path"]} n'existe pas."); continue; }
                var note = f["note"]?.ToString().Trim() ?? "";
                files.Add(new JsonObject { ["path"] = path, ["name"] = Path.GetFileName(path), ["size"] = new FileInfo(path).Length, ["note"] = note.Length > 300 ? note[..300] + "…" : note });
            }
            catch (Exception ex) { missing.Add(ex.Message); }
        }
        if (files.Count == 0) return ("Erreur : aucun fichier à montrer. " + string.Join(" ", missing), null);
        return ($"{files.Count} fichier(s) montré(s) à l'utilisateur." + (missing.Count > 0 ? " Non montrés : " + string.Join(" ", missing) : ""), files);
    }

    // what a double click may open from the card; the others are only shown in their folder
    static readonly HashSet<string> Opens = new(StringComparer.OrdinalIgnoreCase)
    {
        ".docx", ".xlsx", ".pptx", ".pdf", ".odt", ".ods", ".odp", ".rtf", ".txt", ".md", ".csv", ".tsv", ".json", ".html", ".htm", ".png", ".jpg", ".jpeg", ".gif", ".webp", ".bmp",
        ".mp3", ".wav", ".m4a", ".ogg", ".mp4", ".mov", ".webm", ".mkv", ".ics", ".epub",
    };

    /// <summary>A click on the card. Only a file that was handed over in this conversation.</summary>
    public static bool Open(Session s, string path, bool reveal)
    {
        bool shown;
        lock (s) shown = s.Messages.Any(m => m?["files"] is JsonArray a && a.Any(f => f?["path"]?.ToString() == path));
        if (!shown) throw new Exception("Fichier introuvable.");
        path = Resolve(s, path);
        if (!File.Exists(path)) throw new Exception("Ce fichier n'est plus là : il a été déplacé ou supprimé.");
        Show(path, reveal);
        return true;
    }

    public static bool CanOpen(string path) => Opens.Contains(Path.GetExtension(path));
    /// <summary>Opens a document; a file of another kind is only shown in its folder.</summary>
    public static void Show(string path, bool reveal)
    {
        if (reveal || !CanOpen(path)) Platform.RevealFile(path);
        else Platform.OpenFile(path);
    }
}
