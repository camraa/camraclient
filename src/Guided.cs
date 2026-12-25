using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace CamraClient;

/// <summary>A guided job of a conversation, kept with it (Session.Guided).</summary>
public sealed class GuidedJob
{
    public string Kind { get; set; } = "bug";       // bug | translate
    public string Phase { get; set; } = "test";     // bug: test (prove it) → fix → done; translate: compare → done
    public int Start { get; set; }                  // number of messages when it started
    public int MaxCalls { get; set; }
    // bug
    public string Command { get; set; } = "";       // the test that failed because of the bug
    public string Expect { get; set; } = "";
    // translate
    public string Source { get; set; } = "";
    public string Target { get; set; } = "";
    public string Dest { get; set; } = "";
    public string Original { get; set; } = "";
    public string Translated { get; set; } = "";
    public List<GuidedCase> Cases { get; set; } = new();
    /// <summary>Files that must not change, with their SHA-256: the tests that prove the bug, or the original code.</summary>
    public Dictionary<string, string> Locked { get; set; } = new();
}

public sealed class GuidedCase
{
    public string Name { get; set; } = "";
    public string Input { get; set; } = "";
    public List<string> Args { get; set; } = new();
}

/// <summary>
/// Two jobs whose result is checked by the app, not only announced by the model.
/// Bug: a test must first fail because of the bug (the app runs it), only then may the program change, and the same test must pass.
/// Translation: the app runs the original and the translated program on the same cases and compares what they print and their exit code.
/// Every model call is expensive, so tries and calls are limited, and the cost is shown before the start (<see cref="Estimate"/>).
/// </summary>
public static class Guided
{
    public const string BugTool = "check_bug_test", CompareTool = "compare_versions";
    public const int MaxProofs = 3, MaxCompares = 5, MinCases = 8, MaxCases = 60;
    const int CaseTimeout = 20, CompareTimeout = 600, KeepOutput = 200_000;

    public static bool Handles(string tool) => tool is BugTool or CompareTool;
    public static bool Active(Session s) => s.Mode == "agent" && s.Guided is { Phase: not "done" };

    // ------------------------------------------------------------------ start and end

    static readonly StringComparison PathCmp = OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
    static string Slash(string p) => Path.EndsInDirectorySeparator(p) ? p : p + Path.DirectorySeparatorChar;
    static bool Inside(string folder, string path) => Slash(path).StartsWith(Slash(folder), PathCmp);
    static string Rel(string cwd, string path) => Path.GetRelativePath(cwd, path).Replace('\\', '/');

    static string InProject(string cwd, string path, string what)
    {
        path = path.Trim();
        if (path == "") throw new Exception($"Indique {what}.");
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(cwd, path)));
        return Inside(Path.GetFullPath(cwd), full) ? full : throw new Exception("Choisis un chemin qui se trouve dans le dossier du projet.");
    }

    /// <param name="p">{kind: bug} or {kind: translate, source, target, dest}</param>
    public static void Start(Session s, JsonObject p)
    {
        if (s.Private || s.Work) throw new Exception("Pas dans une conversation privée ni en mode Travail : ouvre une nouvelle conversation.");
        if (string.IsNullOrEmpty(s.Cwd) || !Directory.Exists(s.Cwd)) throw new Exception("Choisis d'abord un dossier de projet.");
        string Get(string k) => p[k]?.ToString().Trim() ?? "";
        var job = new GuidedJob { Kind = Get("kind"), Start = s.Messages.Count };
        if (job.Kind == "bug") job.MaxCalls = 30;
        else if (job.Kind == "translate")
        {
            job.Phase = "compare";
            job.MaxCalls = 40;
            var source = InProject(s.Cwd, Get("source"), "le code à traduire");
            if (!File.Exists(source) && !Directory.Exists(source)) throw new Exception("Le code à traduire est introuvable dans le projet.");
            job.Target = Get("target") is { Length: > 0 and <= 60 } t ? t : throw new Exception("Indique le langage voulu.");
            var dest = InProject(s.Cwd, Get("dest"), "le dossier de la traduction");
            if (File.Exists(dest) || Inside(dest, source)) throw new Exception("Choisis un autre dossier pour la traduction : l'original ne doit pas être touché.");
            (job.Source, job.Dest) = (Rel(s.Cwd, source), Rel(s.Cwd, dest));
        }
        else throw new Exception("Parcours inconnu.");
        s.Mode = "agent";
        s.Guided = job;
    }

    /// <summary>The conversation was cut before message <paramref name="index"/> (Rewind.cs).</summary>
    public static void Rewound(Session s, int index)
    {
        if (s.Guided is not { } job) return;
        if (index <= job.Start) { s.Guided = null; return; }
        // the proof, or the comparison, may be in what was removed
        job.Phase = job.Kind == "bug" ? "test" : "compare";
        job.Command = job.Expect = "";
        job.Locked.Clear();
    }

    /// <summary>For the screen.</summary>
    public static JsonObject? Shown(Session s) => s.Guided is not { } j ? null : new JsonObject
    {
        ["kind"] = j.Kind, ["phase"] = j.Phase, ["max"] = j.MaxCalls, ["source"] = j.Source, ["target"] = j.Target, ["dest"] = j.Dest,
    };

    // ------------------------------------------------------------------ cost, before the start

    // hidden instructions billed at each model call (measured on 23/12/2026, same values as Research.cs), then the app's own ones and its tools
    internal static int PerCall(string model) => (model == "camra-gpt" ? 27_000 : 42_000) + 6_000;

    static readonly HashSet<string> NotCode = new(StringComparer.OrdinalIgnoreCase) { ".png", ".jpg", ".jpeg", ".gif", ".webp", ".ico", ".pdf", ".zip", ".7z", ".gz", ".exe", ".dll", ".so", ".dylib", ".lib", ".a", ".o", ".obj", ".pdb", ".bin", ".dat", ".db", ".mp3", ".mp4", ".wav", ".ttf", ".woff", ".woff2", ".lock" };
    static IEnumerable<string> CodeFiles(string source) => File.Exists(source) ? [source] : Tools.Walk(source, "*", true).Where(f => !NotCode.Contains(Path.GetExtension(f))).Take(2000);

    /// <summary>Tokens before the model's rate: a short job, a long one, and the most that <see cref="GuidedJob.MaxCalls"/> allows. A rough guess, made to be too high rather than too low.</summary>
    public static JsonObject Estimate(Session s, string model, string kind, string source)
    {
        long talk = Agent.Estimate(JsonValue.Create(s.Summary)), code = 0;
        lock (s) for (int i = Math.Min(s.SummaryUpTo, s.Messages.Count); i < s.Messages.Count; i++) talk += Agent.Estimate(s.Messages[i]);
        if (kind == "translate")
        {
            var full = InProject(s.Cwd, source, "le code à traduire");
            if (!File.Exists(full) && !Directory.Exists(full)) throw new Exception("Le code à traduire est introuvable dans le projet.");
            code = CodeFiles(full).Sum(f => { try { return new FileInfo(f).Length; } catch { return 0; } }) / 4;
        }
        // calls, average conversation carried by each call, text written in all
        var (low, high, max) = kind == "translate"
            ? ((8 + code / 4000, 5_000 + code * 2, 3_000 + code), (18 + code / 1500, 15_000 + code * 7 / 2, 12_000 + code * 3), 40L)
            : ((8L, 6_000L, 3_000L), (20L, 25_000L, 10_000L), 30L);
        var room = Math.Max(8000, Store.Instance.Settings.ContextLimit) * 85L / 100; // beyond, the conversation is summarized
        long Cost((long Calls, long Carried, long Written) c, long atMost) => Math.Min(c.Calls, atMost) * (PerCall(model) + Math.Min(room, talk + c.Carried)) + c.Written;
        return new JsonObject { ["low"] = Cost(low, max), ["high"] = Cost(high, max), ["max"] = Cost((max, high.Item2 * 3 / 2, high.Item3), max), ["calls"] = max, ["code"] = code, ["big"] = code > 30_000 };
    }

    static readonly (string Name, string[] Programs)[] Languages =
    [
        ("Rust", ["cargo", "rustc"]), ("Go", ["go"]), ("C++", ["g++", "clang++", "cl", "cmake"]), ("C", ["gcc", "clang", "cl", "cmake"]), ("C#", ["dotnet"]), ("Java", ["javac"]), ("Kotlin", ["kotlinc", "gradle"]),
        ("Python", ["python", "python3", "py"]), ("JavaScript", ["node", "bun", "deno"]), ("TypeScript", ["node", "bun", "deno"]), ("PHP", ["php"]), ("Ruby", ["ruby"]), ("Swift", ["swift"]), ("Zig", ["zig"]),
    ];
    public static JsonArray LanguageNames() => new(Languages.Select(l => (JsonNode)l.Name).ToArray());

    /// <summary>The programs that this language needs, when none of them is on this PC ("" = fine, or unknown language).</summary>
    public static string Missing(string language)
    {
        var l = Languages.FirstOrDefault(x => x.Name.Equals(language.Trim(), StringComparison.OrdinalIgnoreCase));
        if (l.Programs == null || l.Programs.Any(p => FindProgram(p, "") != null)) return "";
        // Visual Studio does not put its compiler in the PATH
        if (l.Name is "C" or "C++" && OperatingSystem.IsWindows() && new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 }.Any(f => Directory.Exists(Path.Combine(Environment.GetFolderPath(f), "Microsoft Visual Studio")))) return "";
        return string.Join(", ", l.Programs);
    }

    // ------------------------------------------------------------------ what the model sees

    static JsonObject P(string type, string desc) => new() { ["type"] = type, ["description"] = desc };
    static JsonObject Strings(string desc) => new() { ["type"] = "array", ["description"] = desc, ["items"] = new JsonObject { ["type"] = "string" } };
    static JsonObject Fn(string name, string desc, JsonObject props, params string[] required) => new()
    {
        ["type"] = "function",
        ["function"] = new JsonObject
        {
            ["name"] = name, ["description"] = desc,
            ["parameters"] = new JsonObject { ["type"] = "object", ["properties"] = props, ["required"] = new JsonArray(required.Select(r => (JsonNode)r).ToArray()) },
        },
    };

    public static void AddTools(JsonArray defs, Session s)
    {
        if (!Active(s)) return;
        // a sub-agent makes up to 25 model calls of its own: the limit and the estimate would mean nothing
        foreach (var d in defs.Where(d => d?["function"]?["name"]?.ToString() == "run_subagent").ToList()) defs.Remove(d);
        if (s.Guided!.Kind == "bug")
            defs.Add(Fn(BugTool, "CAMRA runs the test that reproduces the bug and checks that it fails because of the bug. Once the bug is proved, the same call runs the same test again to check the fix.", new JsonObject
            {
                ["command"] = P("string", $"{Platform.Shell} command that runs only this test, and exits with an error code when it fails"),
                ["expected_failure"] = P("string", "Exact extract of the output that proves the failure is the bug itself (e.g. the assertion message), not a build error"),
                ["test_files"] = Strings("The files of this test, relative to the project. They are locked once the bug is proved."),
            }, "command", "expected_failure", "test_files"));
        else
            defs.Add(Fn(CompareTool, "CAMRA runs the original and the translated program on the same cases, and compares what they print on standard output and their exit code.", new JsonObject
            {
                ["original"] = P("string", "Program and arguments that run the original version, from the project folder. No shell: no pipe, redirection or &&. Build first with run_command."),
                ["translated"] = P("string", "The same for the translated version"),
                ["cases"] = new JsonObject
                {
                    ["type"] = "array", ["description"] = $"{MinCases} to {MaxCases} cases: usual values, limits, empty, big, negative, accents, invalid input. Leave out to run the same ones again.",
                    ["items"] = new JsonObject { ["type"] = "object", ["properties"] = new JsonObject { ["name"] = P("string", "What it checks, in a few words"), ["input"] = P("string", "Text sent on standard input"), ["args"] = Strings("Arguments added to both commands") }, ["required"] = new JsonArray("name") },
                },
            }, "original", "translated"));
    }

    static string Prompt(GuidedJob j, bool last)
    {
        var sb = new StringBuilder("\n");
        if (j.Kind == "bug")
        {
            sb.Append("Parcours REPRODUIRE UN BUG, dans cet ordre :\n");
            if (j.Phase == "test")
                sb.Append("1. (en cours) Trouve le code concerné, puis écris un test court qui échoue à cause du bug décrit, dans un fichier de test à part et avec l'outil de test du projet s'il en a un. Appelle ")
                    .Append(BugTool).Append($" : CAMRA lance le test et vérifie qu'il échoue pour la bonne raison ({MaxProofs} essais). Le code du programme est verrouillé jusque-là.\n")
                    .Append("2. Corrige ensuite la cause, au plus simple.\n")
                    .Append("S'il te manque une information pour reproduire (étapes, données, version), pose la question au lieu de deviner. Si le comportement décrit est en fait normal, dis-le.\n");
            else
                sb.Append($"1. Fait : le test « {j.Command} » échoue à cause du bug (« {j.Expect} »). Ses fichiers sont verrouillés.\n")
                    .Append("2. (en cours) Corrige la cause dans le programme, pas seulement le cas du test, et rien d'autre. Quand tu termines, CAMRA relance ce test puis les tests du projet : ne les lance pas toi-même.\n")
                    .Append("Si le test lui-même est faux, ne le contourne pas : dis-le.\n");
        }
        else
        {
            sb.Append($"Parcours TRADUIRE DU CODE : « {j.Source} » vers {j.Target}, dans « {j.Dest} ». L'original est verrouillé : il sert de référence.\n")
                .Append("1. Lis l'original en entier. Écris la traduction dans le style normal du langage visé, sans changer le comportement, erreurs et cas limites compris.\n")
                .Append($"2. CAMRA compare les deux versions avec {CompareTool} : chaque programme lit un cas sur son entrée standard ou en arguments et écrit sa réponse sur la sortie standard. ")
                .Append("Si le code n'est pas un programme de ce genre (bibliothèque, fonctions), écris de chaque côté un petit programme de comparaison qui l'appelle, même format d'entrée et de sortie, dans le dossier de la traduction. ")
                .Append("Rien de variable dans la sortie (date, durée, adresse, ordre d'une table) et un nombre fixe de décimales. N'appelle jamais l'original depuis la traduction, et ne recopie pas de réponses.\n")
                .Append($"3. Corrige la traduction tant qu'un cas diffère ({MaxCompares} comparaisons en échec au plus). Si l'original a un bug, garde le même résultat et signale-le.\n")
                .Append("Termine par ce qui n'a pas été comparé (interface, réseau, fichiers, vitesse, parallélisme).\n");
        }
        sb.Append("Chaque réponse de ta part coûte cher à l'utilisateur : regroupe tes lectures et tes écritures dans une même réponse, et ne relis pas ce que tu as déjà lu.\n");
        if (last) sb.Append("LIMITE ATTEINTE : c'est ta dernière réponse et tu n'as plus d'outil. Dis où tu en es, ce qui marche, ce qui reste, et ce que l'utilisateur peut faire.\n");
        return sb.ToString();
    }

    // ------------------------------------------------------------------ one turn

    /// <param name="Shown">For the screen. state: reproduced, passes, other, timeout, fixed, broken, changed | same, differ, invalid, none</param>
    public sealed record Result(string Text, JsonObject Shown, bool Ok);

    // a test may need to be declared in the project
    static readonly Regex Manifest = new(@"^(package(-lock)?\.json|tsconfig.*\.json|(vite|vitest|jest|playwright)\.config\.\w+|cargo\.(toml|lock)|go\.(mod|sum)|pyproject\.toml|setup\.cfg|pytest\.ini|requirements.*\.txt|cmakelists\.txt|makefile|pom\.xml|build\.gradle(\.kts)?|composer\.json|.*\.(csproj|vcxproj|sln|slnx))$", RegexOptions.IgnoreCase);

    static string Hash(string file) { try { return Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file))); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return ""; } }

    /// <summary>What happens between two messages of the user. Without a guided job, it does nothing.</summary>
    public sealed class Turn
    {
        readonly Session _s;
        GuidedJob? Job => Active(_s) ? _s.Guided : null;
        int _calls, _proofs, _failures;
        bool _dirty, _told, _over, _verified, _off;
        string _allowed = "";
        HashSet<string> _failed = new();    // cases that differed last time

        public Turn(Session s)
        {
            _s = s;
            if (s.Guided is { Phase: "done" }) s.Guided = null; // finished before this message
            if (Job is not { } j) return;
            // what the user changed between two messages is their choice
            if (j.Kind == "bug") foreach (var f in j.Locked.Keys.ToList()) j.Locked[f] = Hash(f);
            else j.Locked = CodeFiles(Path.Combine(s.Cwd, j.Source)).Where(f => !Inside(Path.Combine(s.Cwd, j.Dest), f)).Take(500).ToDictionary(f => f, Hash);
        }

        public string Tool => Job?.Kind == "bug" ? BugTool : CompareTool;
        public string Prompt(bool last) => Job is { } j ? Guided.Prompt(j, last) : "";

        /// <summary>Counts a model call; true = it is the last one.</summary>
        public bool Next() => Job is { } j && ++_calls >= j.MaxCalls;
        public JsonObject? State() { var o = Shown(_s); if (o != null) o["calls"] = _calls; return o; }

        /// <summary>A file was written or a command run.</summary>
        public void Changed()
        {
            // changed again after the check (the project's tests failed, for instance): it has to be checked again
            if (_verified && _s.Guided is { Phase: "done" } j) j.Phase = j.Kind == "bug" ? "fix" : "compare";
            _dirty = true;
            _verified = false;
        }

        /// <summary>The agent says that it is done: must the app check by itself?</summary>
        public bool Due => !_over && !_off && _dirty && Job is { } j && (j.Kind == "bug" ? j.Phase == "fix" : j.Original != "" || (!_told && Directory.Exists(Path.Combine(_s.Cwd, j.Dest))));
        /// <summary>The project's own tests wait for the end of the job.</summary>
        public bool Holds => Job != null && !_verified;
        /// <summary>The user said no to the check.</summary>
        public void Off() => _off = true;

        public JsonObject AutoArgs() => Job is { Kind: "bug" } b ? new JsonObject { ["command"] = b.Command } : new JsonObject { ["original"] = Job?.Original ?? "", ["translated"] = Job?.Translated ?? "" };

        /// <summary>What will really run: once the bug is proved, always the same test; without new cases, the ones already given.</summary>
        public JsonNode Real(JsonNode args)
        {
            if (Job is not { } j) return args;
            if (j.Kind == "bug") return j.Phase == "fix" ? AutoArgs() : args;
            if (args["cases"] is JsonArray || j.Cases.Count == 0) return args;
            var o = args.DeepClone().AsObject();
            o["cases"] = new JsonArray(j.Cases.Select(c => (JsonNode)new JsonObject { ["name"] = c.Name, ["input"] = c.Input, ["args"] = new JsonArray(c.Args.Select(a => (JsonNode)a).ToArray()) }).ToArray());
            return o;
        }

        // what the user accepts: the commands, and the cases since a program may run what it receives
        static string Key(JsonNode args) => args["cases"] is not JsonArray a ? args["command"]?.ToString().Trim() ?? ""
            : $"{args["original"]}\n{args["translated"]}\n" + string.Join("\n", ReadCases(a).Select(c => CaseText(c)));
        public bool Allowed(JsonNode args) => _allowed != "" && _allowed == Key(args);
        public void Allow(JsonNode args) => _allowed = Key(args);

        /// <summary>Why this call is not possible now, null = it is.</summary>
        public string? Refuse(string tool, JsonNode args)
        {
            if (Job is not { } j) return null;
            if (tool == "run_subagent") return "Refusé : pas de sous-agent dans ce parcours.";
            var writes = tool is "write_file" or "edit_file";
            if (_over && (writes || Handles(tool) || tool == "run_command")) return "Refusé : le nombre d'essais est atteint. Explique à l'utilisateur où tu en es.";
            if (!writes) return null;
            string path;
            try { path = Tools.Resolve(_s.Cwd, args["path"]?.ToString()); } catch { return null; } // the tool says what is wrong
            if (j.Locked.Keys.Any(f => f.Equals(path, PathCmp)))
                return j.Kind == "bug" ? "Refusé : ce test prouve le bug, il est verrouillé. Corrige le programme. Si le test est faux, explique-le à l'utilisateur."
                    : "Refusé : l'original sert de référence, il est verrouillé. Écris dans le dossier de la traduction.";
            if (j.Kind != "bug" || j.Phase != "test" || !File.Exists(path) || AutoTest.IsTest(Rel(_s.Cwd, path)) || Manifest.IsMatch(Path.GetFileName(path))) return null;
            // Rust keeps its unit tests in the source: adding is possible, changing is not
            string old = args["old_string"]?.ToString() ?? "", now = args["new_string"]?.ToString() ?? "";
            if (tool == "edit_file" && path.EndsWith(".rs", StringComparison.OrdinalIgnoreCase) && old != "" && now.Contains(old, StringComparison.Ordinal) && now.Contains("test")) return null;
            return $"Refusé : le programme reste verrouillé tant que le bug n'est pas reproduit. Écris d'abord un test dans un fichier à part, puis appelle {BugTool}.";
        }

        static string? Missing(IEnumerable<string> files) => files.FirstOrDefault(f => !File.Exists(f));
        List<string> Touched(GuidedJob j) => j.Locked.Where(kv => kv.Value != Hash(kv.Key)).Select(kv => Rel(_s.Cwd, kv.Key)).ToList();

        const string Stop = " Ne modifie plus rien : dis clairement à l'utilisateur ce que tu as essayé, ce qui bloque et ce que tu proposes.";

        public async Task<Result> Run(JsonNode args, bool auto, CancellationToken ct)
        {
            if (Job is not { } j) return new("Erreur : aucun parcours en cours.", new JsonObject { ["state"] = "invalid" }, false);
            var r = j.Kind == "translate" ? await Compare(j, args, ct) : j.Phase == "test" ? await Prove(j, args, ct) : await Fix(j, ct);
            r.Shown["kind"] = j.Kind;
            r.Shown["auto"] = auto;
            return r;
        }

        // ---------------- bug

        async Task<Result> Prove(GuidedJob j, JsonNode args, CancellationToken ct)
        {
            Result Bad(string why) => new("Erreur : " + why, new JsonObject { ["state"] = "invalid" }, false);
            string command = args["command"]?.ToString().Trim() ?? "", expect = args["expected_failure"]?.ToString().Trim() ?? "";
            List<string> files;
            try { files = (args["test_files"] as JsonArray ?? []).Select(f => Tools.Resolve(_s.Cwd, f?.ToString())).ToList(); } catch (Exception ex) { return Bad(ex.Message); }
            if (command == "" || expect.Length < 4) return Bad("« command » et « expected_failure » (4 caractères au moins) sont nécessaires.");
            if (files.Count == 0 || Missing(files) is not null) return Bad("« test_files » doit nommer les fichiers du test, et ils doivent exister.");
            var r = await AutoTest.Run(command, _s.Cwd, _s.Id, ct);
            var found = r.Exit is int e && e != 0 && Regex.Replace(r.Text, @"\s+", " ").Contains(Regex.Replace(expect, @"\s+", " "), StringComparison.Ordinal);
            if (found)
            {
                (j.Phase, j.Command, j.Expect) = ("fix", command, expect);
                j.Locked = files.Distinct().ToDictionary(f => f, Hash);
                _dirty = false;
                return new(r.Text + "\n\nBug reproduit : ce test échoue pour la raison attendue. Ses fichiers sont maintenant verrouillés, et le programme ne l'est plus. Corrige la cause ; CAMRA relancera ce test quand tu auras terminé.",
                    new JsonObject { ["state"] = "reproduced", ["proof"] = expect }, true);
            }
            var state = r.Exit == 0 ? "passes" : r.Exit == null ? "timeout" : "other";
            _over = ++_proofs >= MaxProofs;
            var text = r.Text + "\n\n" + (state switch
            {
                "passes" => "Ce test passe : il ne reproduit pas le bug.",
                "timeout" => "Ce test ne se termine pas. Si le bug est justement un blocage, ajoute une limite de temps dans le test et un message clair.",
                _ => $"Ce test échoue, mais sa sortie ne contient pas « {expect} » : l'échec peut venir d'autre chose (compilation, outil manquant).",
            });
            text += _over ? $" Le bug n'est pas reproduit après {MaxProofs} essais." + Stop + " Demande-lui ce qui manque pour le reproduire (étapes exactes, données, version)." : " Relis la description du bug et réessaie autrement.";
            return new(text, new JsonObject { ["state"] = state, ["try"] = _proofs, ["max"] = MaxProofs }, false);
        }

        async Task<Result> Fix(GuidedJob j, CancellationToken ct)
        {
            _dirty = false;
            var touched = Touched(j);
            var r = touched.Count > 0 ? new("", 1) : await AutoTest.Run(j.Command, _s.Cwd, _s.Id, ct);
            if (r.Exit == 0)
            {
                j.Phase = "done";
                _verified = true;
                return new(r.Text + "\n\nBug corrigé : le test qui échouait passe maintenant.", new JsonObject { ["state"] = "fixed" }, true);
            }
            _over = ++_failures > AutoTest.MaxFixes;
            var shown = new JsonObject { ["state"] = touched.Count > 0 ? "changed" : "broken", ["try"] = Math.Min(_failures, AutoTest.MaxFixes), ["max"] = AutoTest.MaxFixes, ["over"] = _over };
            if (touched.Count > 0) shown["edited"] = new JsonArray(touched.Select(f => (JsonNode)f).ToArray());
            var text = touched.Count > 0 ? $"Le test qui prouve le bug a été modifié ou supprimé ({string.Join(", ", touched)}) : il ne prouve plus rien. Remets-le exactement comme il était, avec une commande."
                : r.Text + "\n\nLe test qui reproduit le bug échoue encore : la correction ne suffit pas.";
            return new(text + (_over ? $" C'était la dernière des {AutoTest.MaxFixes} corrections possibles." + Stop : " Cherche la cause et corrige ; CAMRA relancera le test."), shown, false);
        }

        // ---------------- translation

        async Task<Result> Compare(GuidedJob j, JsonNode args, CancellationToken ct)
        {
            _dirty = false;
            string original = args["original"]?.ToString().Trim() ?? "", translated = args["translated"]?.ToString().Trim() ?? "";
            if (original == "" && translated == "")
            {
                _told = true;
                return new($"La traduction n'a pas encore été comparée à l'original. Prépare les deux programmes puis appelle {CompareTool} avec au moins {MinCases} cas. Si une comparaison est impossible (compilateur manquant, code qui dépend d'un matériel…), ne modifie rien et explique pourquoi.",
                    new JsonObject { ["state"] = "none" }, false);
            }
            Result Bad(string why)
            {
                _over = ++_failures >= MaxCompares;
                return new("Comparaison impossible : " + why + (_over ? Stop : ""), new JsonObject { ["state"] = "invalid", ["why"] = why, ["try"] = _failures, ["max"] = MaxCompares }, false);
            }
            if (Touched(j) is { Count: > 0 } touched) return Bad($"l'original a été modifié ({string.Join(", ", touched.Take(5))}). Remets-le comme il était : il sert de référence.");
            if (original == translated) return Bad("c'est la même commande des deux côtés.");
            var cases = args["cases"] is JsonArray list ? ReadCases(list) : j.Cases;
            if (cases.Count < MinCases) return Bad($"il faut au moins {MinCases} cas différents.");
            foreach (var c in new[] { original, translated })
            {
                if (Split(c) is not { Count: > 0 } words) return Bad($"« {c} » se lance sans shell : pas de |, >, &&, ; et des guillemets fermés. Écris un petit programme à la place.");
                if (FindProgram(words[0], _s.Cwd) == null) return Bad($"« {words[0]} » est introuvable. Compile d'abord, ou donne le chemin du programme.");
            }
            (j.Original, j.Translated, j.Cases) = (original, translated, cases);

            var clock = Stopwatch.StartNew();
            var diffs = new List<(GuidedCase Case, Ran A, Ran B)>();
            var unstable = new List<string>();
            var answers = new HashSet<string>();
            int good = 0;
            foreach (var c in cases)
            {
                if (clock.Elapsed.TotalSeconds > CompareTimeout) return Bad($"elle dépasse {CompareTimeout / 60} minutes. Choisis des cas plus courts.");
                var a = await Exec(original, c.Args, c.Input, _s.Cwd, CaseTimeout, _s.Id, ct);
                var b = await Exec(translated, c.Args, c.Input, _s.Cwd, CaseTimeout, _s.Id, ct);
                if (a.Exit == 0) good++;
                answers.Add(Same(a.Output) + "\n" + a.Exit);
                if (a.Exit != null && a.Exit == b.Exit && Same(a.Output) == Same(b.Output)) continue;
                // the original does not even agree with itself: this case says nothing about the translation
                var again = await Exec(original, c.Args, c.Input, _s.Cwd, CaseTimeout, _s.Id, ct);
                if (again.Exit != a.Exit || Same(again.Output) != Same(a.Output)) unstable.Add(c.Name); else diffs.Add((c, a, b));
            }
            if (good == 0) return Bad("aucun cas ne réussit avec le programme d'origine. Vérifie sa commande et le format des cas." + (diffs.Count > 0 ? "\n" + Cut(diffs[0].A.Error, 1500) : ""));
            if (answers.Count == 1) return Bad("le programme d'origine donne la même réponse à tous les cas : il ne lit sans doute pas ce qui lui est envoyé.");
            if (unstable.Count > 0) return Bad($"l'original ne donne pas deux fois la même réponse ({string.Join(", ", unstable.Take(5))}). Retire de la sortie ce qui varie (date, hasard, ordre).");

            // told to the user: cases that differed and are no longer in the list
            var dropped = _failed.Except(cases.Select(c => c.Name)).ToList();
            _failed = diffs.Select(d => d.Case.Name).Concat(dropped).ToHashSet();
            var shown = new JsonObject { ["state"] = diffs.Count == 0 ? "same" : "differ", ["ok"] = cases.Count - diffs.Count, ["total"] = cases.Count };
            if (dropped.Count > 0) shown["dropped"] = new JsonArray(dropped.Select(d => (JsonNode)d).ToArray());
            if (diffs.Count == 0)
            {
                j.Phase = "done";
                _verified = true;
                return new($"Les deux versions donnent la même réponse sur les {cases.Count} cas. Termine par un court résumé, avec ce qui n'a pas été comparé.", shown, true);
            }
            _over = ++_failures >= MaxCompares;
            shown["try"] = _failures; shown["max"] = MaxCompares;
            shown["diffs"] = new JsonArray(diffs.Take(5).Select(d => (JsonNode)new JsonObject { ["name"] = d.Case.Name, ["input"] = Cut(CaseText(d.Case, false), 300), ["original"] = Cut(d.A.Say(), 600), ["translated"] = Cut(d.B.Say(), 600) }).ToArray());
            var sb = new StringBuilder($"{diffs.Count} cas sur {cases.Count} diffèrent.\n");
            foreach (var d in diffs.Take(5))
                sb.Append($"\n--- {d.Case.Name}\nEntrée : {Cut(CaseText(d.Case, false), 600)}\nOriginal : {Cut(d.A.Say(), 1500)}\nTraduction : {Cut(d.B.Say(), 1500)}\n").Append(d.B.Error.Trim() == "" ? "" : $"Erreurs de la traduction : {Cut(d.B.Error, 800)}\n");
            if (diffs.Count > 5) sb.Append("\nAutres : ").Append(string.Join(", ", diffs.Skip(5).Select(d => d.Case.Name))).Append('\n');
            sb.Append(_over ? $"\nC'était la dernière des {MaxCompares} comparaisons possibles." + Stop : "\nCorrige la traduction, pas les cas, puis relance la comparaison sans « cases » (CAMRA le fait aussi quand tu termines).");
            return new(sb.ToString(), shown, false);
        }
    }

    static List<GuidedCase> ReadCases(JsonArray list) => list.OfType<JsonObject>().Take(MaxCases).Select((c, i) => new GuidedCase
    {
        Name = c["name"]?.ToString() is { Length: > 0 } n ? Cut(n, 80) : "cas " + (i + 1), Input = c["input"]?.ToString() ?? "",
        Args = (c["args"] as JsonArray ?? []).Select(a => a?.ToString() ?? "").ToList(),
    }).DistinctBy(c => CaseText(c, false)).ToList();

    static string CaseText(GuidedCase c, bool name = true) => (name ? c.Name + " : " : "") + string.Join(" ", c.Args.Select(a => a.Contains(' ') || a == "" ? $"\"{a}\"" : a)) + (c.Args.Count > 0 && c.Input != "" ? " ⏎ " : "") + c.Input;
    static string Cut(string t, int max) => t.Length <= max ? t : t[..max] + " […]";
    // line ends and what trails belong to each language's print, not to the result
    static string Same(string t) => string.Join('\n', t.Replace("\r\n", "\n").Split('\n').Select(l => l.TrimEnd())).TrimEnd();

    /// <summary>What the authorization shows.</summary>
    public static string Describe(string tool, JsonNode? args) => tool == BugTool ? args?["command"]?.ToString() ?? "" : $"{args?["original"]} ⇄ {args?["translated"]}".Trim(' ', '⇄');

    // ------------------------------------------------------------------ running a program without a shell

    public sealed record Ran(string Output, string Error, int? Exit) // Exit null = stopped after the time limit
    {
        public string Say() => Exit == null ? "[ne se termine pas]" : (Output.Trim() == "" ? "(rien)" : Output.TrimEnd()) + (Exit == 0 ? "" : $" [code de sortie {Exit}]");
    }

    /// <summary>"a.exe "b c"" → its words. null = quotes left open, or something only a shell understands.</summary>
    internal static List<string>? Split(string command)
    {
        var words = new List<string>();
        var w = new StringBuilder();
        var quote = '\0';
        var any = false;
        foreach (var c in command)
        {
            if (quote != '\0') { if (c == quote) quote = '\0'; else w.Append(c); }
            else if (c is '"' or '\'') { quote = c; any = true; }
            else if (c is '|' or '>' or '<' or '&' or ';' or '`' or '\n' or '\r') return null;
            else if (char.IsWhiteSpace(c)) { if (any || w.Length > 0) words.Add(w.ToString()); w.Clear(); any = false; }
            else w.Append(c);
        }
        if (quote != '\0') return null;
        if (any || w.Length > 0) words.Add(w.ToString());
        return words;
    }

    /// <summary>A path is taken from the project folder, a plain name from the PATH only. Never a .cmd or .bat: cmd.exe would read the cases as commands.</summary>
    internal static string? FindProgram(string name, string cwd)
    {
        string[] names = !OperatingSystem.IsWindows() || Path.GetExtension(name).Equals(".exe", StringComparison.OrdinalIgnoreCase) ? [name] : [name + ".exe"];
        try
        {
            if (name.Contains('/') || name.Contains('\\')) return names.Select(n => Path.GetFullPath(Path.Combine(cwd, n))).FirstOrDefault(File.Exists);
            return (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator).Where(d => Path.IsPathFullyQualified(d.Trim('"')))
                .SelectMany(d => names.Select(n => Path.Combine(d.Trim('"'), n))).FirstOrDefault(File.Exists);
        }
        catch (ArgumentException) { return null; }
    }

    public static async Task<Ran> Exec(string command, IEnumerable<string> args, string input, string cwd, int timeoutSec, string sessionId, CancellationToken ct)
    {
        var words = Split(command);
        if (words is not { Count: > 0 } || FindProgram(words[0], cwd) is not { } program) return new("", "Programme introuvable : " + command, -1);
        var utf8 = new UTF8Encoding(false);
        var psi = new ProcessStartInfo(program)
        {
            WorkingDirectory = cwd, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = utf8, StandardOutputEncoding = utf8, StandardErrorEncoding = utf8,
        };
        foreach (var a in words.Skip(1).Concat(args)) psi.ArgumentList.Add(a);
        psi.Environment["NO_COLOR"] = "1";
        psi.Environment["PYTHONUTF8"] = "1";    // else Python writes in the encoding of Windows
        using var p = new Process { StartInfo = psi };
        try { p.Start(); } catch (System.ComponentModel.Win32Exception ex) { return new("", ex.Message, -1); }
        var id = Tools.Register(p, command, cwd, sessionId, "agent");
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(timeoutSec));
            Task<string> output = ReadUpTo(p.StandardOutput), error = ReadUpTo(p.StandardError);
            _ = Feed(p, input);
            try { await p.WaitForExitAsync(cts.Token); await Task.WhenAll(output, error).WaitAsync(cts.Token); }
            catch (OperationCanceledException)
            {
                try { p.Kill(true); } catch { }
                ct.ThrowIfCancellationRequested();
                return new("", "", null);
            }
            return new(output.Result, error.Result, p.ExitCode);
        }
        finally { Tools.Unregister(id); }
    }

    // a program may end without reading everything
    static async Task Feed(Process p, string input)
    {
        try { await p.StandardInput.WriteAsync(input); p.StandardInput.Close(); }
        catch (Exception ex) when (ex is IOException or InvalidOperationException) { }
    }

    /// <summary>Keeps the start, but reads to the end: a full pipe would block the program.</summary>
    static async Task<string> ReadUpTo(StreamReader from)
    {
        var sb = new StringBuilder();
        var buffer = new char[8192];
        try
        {
            for (int n; (n = await from.ReadAsync(buffer)) > 0;)
                if (sb.Length < KeepOutput) sb.Append(buffer, 0, n);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException) { }
        return sb.ToString();
    }
}
