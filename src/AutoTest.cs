using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace CamraClient;

/// <summary>
/// "Tester et corriger seul": when the agent ends its answer after changing code, the app runs the project's tests itself.
/// The run is an ordinary run_command (same card, same authorization, same rules), so a failure goes back to the agent like any
/// command output: it corrects, and the tests run again, <see cref="MaxFixes"/> corrections at most.
/// </summary>
public static class AutoTest
{
    public const int MaxFixes = 3;
    public const int Timeout = 600;
    const int KeepFailed = 12000, KeepPassed = 1500;    // the end of the output is what counts

    // ------------------------------------------------------------------ which command

    static string Folder(string cwd) => cwd.Trim().TrimEnd('\\', '/');

    /// <summary>What the user chose for this folder (never written by the agent: it lives in the app's settings).</summary>
    public static ProjectTests? Choice(string cwd) => Store.Instance.Settings.ProjectTests.Find(x => Same(x, cwd));

    static bool Same(ProjectTests x, string cwd) => Folder(x.Cwd).Equals(Folder(cwd), StringComparison.OrdinalIgnoreCase);

    /// <param name="command">"" = the detected one.</param>
    public static void Save(string cwd, string command, bool off)
    {
        // a new list rather than a changed one: an answer may be reading it
        Store.Instance.ChangeSettings(st =>
        {
            var kept = st.ProjectTests.Where(x => !Same(x, cwd)).ToList();
            if (command.Trim() != "" || off) kept.Add(new ProjectTests { Cwd = cwd, Command = command.Trim(), Off = off });
            st.ProjectTests = kept;
        });
    }

    /// <summary>The test command of this conversation's project, "" = none (or switched off). A parallel agent uses the choice made for the original project.</summary>
    public static string Command(Session s)
    {
        if (!Store.Instance.Settings.AutoTest || s.Mode != "agent" || string.IsNullOrEmpty(s.Cwd)) return "";
        var c = Choice(s.WorktreeRoot != "" ? s.WorktreeRoot : s.Cwd);
        return c is { Off: true } ? "" : c is { Command.Length: > 0 } ? c.Command : Detect(s.Cwd);
    }

    /// <summary>The usual test command of a project, only when it really seems to have tests. "" = none.</summary>
    public static string Detect(string cwd)
    {
        if (string.IsNullOrEmpty(cwd) || !Directory.Exists(cwd)) return "";
        try
        {
            bool Has(string f) => File.Exists(Path.Combine(cwd, f));
            string Text(string f) => Has(f) && new FileInfo(Path.Combine(cwd, f)).Length < 1_000_000 ? File.ReadAllText(Path.Combine(cwd, f)) : "";

            if (NpmTest(Text("package.json")))
                return Has("bun.lock") || Has("bun.lockb") ? "bun run test"
                    : Script(Has("pnpm-lock.yaml") ? "pnpm" : Has("yarn.lock") ? "yarn" : "npm") + " test";
            if (DotnetTests(cwd) is { } dotnet) return dotnet;
            if (Has("Cargo.toml")) return "cargo test";
            if (Has("go.mod")) return "go test ./...";
            if (Has("pytest.ini") || Has("conftest.py") || Has(Path.Combine("tests", "conftest.py")) || Text("pyproject.toml").Contains("pytest") || Text("setup.cfg").Contains("[tool:pytest]")
                || Text("requirements.txt").Contains("pytest") || Text("requirements-dev.txt").Contains("pytest"))
                return (new[] { ".venv", "venv" }.FirstOrDefault(v => Has(Path.Combine(v, "Scripts", "python.exe"))) is { } venv ? $@".\{venv}\Scripts\python.exe" : "python") + " -m pytest -q";
            if (Directory.Exists(Path.Combine(cwd, "src", "test")))
            {
                if (Has("gradlew.bat")) return @".\gradlew.bat test";
                if (Has("mvnw.cmd")) return @".\mvnw.cmd -q test";
                if (Has("pom.xml")) return "mvn -q test";
            }
            if (HasScript(Text("composer.json"), "test")) return "composer test";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return "";
    }

    // Windows PowerShell refuses npm.ps1 on a PC with the default settings: npm.cmd always works there
    static string Script(string name) => Tools.WindowsPowerShell ? name + ".cmd" : name;

    static string? ScriptText(string json, string name)
    {
        try { return (JsonNode.Parse(json, null, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) as JsonObject)?["scripts"] is JsonObject o ? o[name]?.ToString() : null; }
        catch (JsonException) { return null; }
    }
    static bool HasScript(string json, string name) => !string.IsNullOrWhiteSpace(ScriptText(json, name));
    static bool NpmTest(string json) => HasScript(json, "test") && !ScriptText(json, "test")!.Contains("no test specified");

    /// <summary>A solution at the root, or the only test project, at the root or two folders down.</summary>
    static string? DotnetTests(string cwd)
    {
        var projects = new List<string>();
        var dirs = Directory.GetDirectories(cwd).Take(200).ToList();
        foreach (var d in new[] { "tests", "test", "src" }.Select(x => Path.Combine(cwd, x)).Where(Directory.Exists)) dirs.AddRange(Directory.GetDirectories(d).Take(200));
        foreach (var d in dirs.Prepend(cwd)) try { projects.AddRange(Directory.GetFiles(d, "*.*proj")); } catch (UnauthorizedAccessException) { }
        projects = projects.Where(p => { try { return File.ReadAllText(p).Contains("Microsoft.NET.Test.Sdk"); } catch { return false; } }).Distinct().ToList();
        if (projects.Count == 0) return null;
        if (Directory.GetFiles(cwd, "*.sln").Length + Directory.GetFiles(cwd, "*.slnx").Length == 1) return "dotnet test";
        // the name goes into a command: only plain ones
        return projects.Count == 1 && Path.GetRelativePath(cwd, projects[0]) is var rel && Regex.IsMatch(rel, @"^\w[\w.\\/-]*$") ? "dotnet test " + rel : null;
    }

    static string Plain(string command) => Regex.Replace(command.Trim(), @"^(npm|pnpm|yarn)\.cmd ", "$1 ");
    public static bool Same(string a, string b) => a.Trim() != "" && Plain(a) == Plain(b);

    public static string Prompt(Session s) => Command(s) is { Length: > 0 } c
        ? $"Tests du projet : quand tu termines après avoir modifié du code, CAMRA lance lui-même « {c} » et te renvoie la sortie en cas d'échec. Ne les lance donc pas juste avant de conclure.\n"
        : "";

    // ------------------------------------------------------------------ one run

    public sealed record Outcome(string Text, int? Exit);   // Exit null = stopped after the time limit

    public static async Task<Outcome> Run(string command, string cwd, string sessionId, CancellationToken ct)
    {
        var (text, exit) = await Tools.Capture(command, cwd, Timeout, ct, sessionId, "agent", true);
        text = Regex.Replace(text, @"\x1b\[[0-9;?]*[A-Za-z]", "").Trim();
        var keep = exit == 0 ? KeepPassed : KeepFailed;
        if (text.Length > keep) text = "[début de la sortie non gardé]\n" + text[^keep..];
        return new((text == "" ? "(aucune sortie)" : text) + "\n" + (exit is int e ? $"[code de sortie {e}]" : $"[délai dépassé après {Timeout} s, processus arrêté]"), exit);
    }

    // ------------------------------------------------------------------ one turn

    static readonly HashSet<string> Docs = new(StringComparer.OrdinalIgnoreCase) { ".md", ".mdx", ".txt", ".rst", ".adoc", ".png", ".jpg", ".jpeg", ".gif", ".webp", ".pdf" };
    internal static bool IsTest(string path) => Regex.IsMatch(path.Replace('\\', '/'), @"(^|/)(tests?|specs?|__tests__|__snapshots__)/|([._-](test|spec)s?|Tests?)\.\w+$|(^|/)test_[^/]*$", RegexOptions.None, TimeSpan.FromSeconds(1));

    /// <summary>What happened since the user's message: which changes are not tested yet, how many corrections were made.</summary>
    public sealed class Turn
    {
        bool _changed, _over;
        int _failures;              // of the runs the app started; the agent may run failing tests on purpose while it works
        bool _failed;
        readonly List<string> _edited = new();
        /// <summary>The user said yes once: the same command does not ask again in this turn.</summary>
        public string Allowed = "";

        /// <summary>A file was written. Paths relative to the project, or absolute.</summary>
        public void Changed(string path)
        {
            if (Docs.Contains(Path.GetExtension(path))) return;
            _changed = true;
            if (_failed && IsTest(path) && !_edited.Contains(path)) _edited.Add(path);
        }

        /// <summary>The agent says that it is done: must the app run the tests?</summary>
        public bool Due => _changed && !_over;

        /// <summary>After a run. Text = for the agent, Shown = for the screen, End = nothing left to ask to the agent.</summary>
        public (string Text, JsonObject Shown, bool End) Ran(Outcome r, bool auto)
        {
            _changed = false;
            var shown = new JsonObject { ["state"] = r.Exit == 0 ? "ok" : r.Exit == null ? "timeout" : "fail", ["auto"] = auto };
            if (_edited.Count > 0) shown["edited"] = new JsonArray(_edited.Select(x => (JsonNode)x).ToArray());
            if (r.Exit != 0) _failed = true;
            if (!auto) return (r.Text, shown, false);
            if (r.Exit == 0) return (r.Text, shown, true);
            if (r.Exit == null) { _over = true; return (r.Text, shown, true); }
            _failures++;
            shown["fix"] = _failures;
            shown["max"] = MaxFixes;
            if (_failures > MaxFixes)
            {
                _over = true;
                return (r.Text + $"\n\nLes tests échouent encore après {MaxFixes} corrections. Ne modifie plus rien : dis clairement à l'utilisateur ce qui échoue, ce que tu as essayé et ce que tu proposes.", shown, false);
            }
            return (r.Text + "\n\nCAMRA a lancé les tests du projet après tes modifications et ils échouent. Trouve la cause et corrige-la dans le code ; CAMRA les relancera ensuite. " +
                "Ne supprime pas, ne désactive pas et n'affaiblis pas un test pour qu'il passe : n'adapte un test que si le changement demandé rend son attente fausse, et dis-le. " +
                "Si l'échec existait avant toi, n'a pas de rapport avec ton travail ou vient de l'environnement (dépendance ou outil manquant), ne modifie rien et explique-le.", shown, false);
        }
    }
}
