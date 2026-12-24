using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace CamraClient;

/// <summary>
/// Building and checking a Windows driver project with Microsoft's tools (WDK, MSBuild, InfVerif): what is missing on this PC,
/// the build with its errors cut down and explained, and the mistakes a reading of the sources can find.
/// It never installs, signs, loads or starts a driver.
/// </summary>
public static class DriverKit
{
    static string Pf86 => Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
    static string Kits => Path.Combine(Pf86, "Windows Kits", "10");

    static string Newest(string dir, string inside) =>
        Directory.Exists(dir) ? Directory.GetDirectories(dir).Where(d => Path.Exists(Path.Combine(d, inside))).OrderByDescending(d => Version.TryParse(Path.GetFileName(d), out var v) ? v : new Version()).FirstOrDefault() ?? "" : "";

    static async Task<string> VisualStudio(CancellationToken ct)
    {
        var where = Path.Combine(Pf86, "Microsoft Visual Studio", "Installer", "vswhere.exe");
        if (!File.Exists(where)) return "";
        var (text, _) = await Exec(where, ["-latest", "-products", "*", "-requires", "Microsoft.Component.MSBuild", "-property", "installationPath", "-utf8"], Path.GetTempPath(), 20, ct);
        return text.Split('\n').Select(l => l.Trim()).FirstOrDefault(Directory.Exists) ?? "";
    }

    public static async Task<JsonObject> Status(string cwd, CancellationToken ct)
    {
        var vs = OperatingSystem.IsWindows() ? await VisualStudio(ct) : "";
        var wdk = OperatingSystem.IsWindows() ? Newest(Path.Combine(Kits, "Include"), Path.Combine("km", "ntddk.h")) : "";
        var link = vs != "" && Directory.Exists(Path.Combine(vs, "MSBuild", "Microsoft", "VC"))
            && Directory.GetDirectories(Path.Combine(vs, "MSBuild", "Microsoft", "VC")).Any(v => Directory.Exists(Path.Combine(v, "Platforms", "x64", "PlatformToolsets", "WindowsKernelModeDriver10.0")));
        return new JsonObject
        {
            ["vs"] = vs != "", ["wdk"] = wdk == "" ? "" : Path.GetFileName(wdk), ["link"] = link,
            ["projects"] = new JsonArray(Projects(cwd).Select(p => (JsonNode)Path.GetRelativePath(cwd, p)).ToArray()),
        };
    }

    /// <summary>The driver projects of a folder.</summary>
    public static List<string> Projects(string cwd)
    {
        if (string.IsNullOrEmpty(cwd) || !Directory.Exists(cwd)) return [];
        var res = new List<string>();
        foreach (var f in Tools.Walk(cwd, "*.vcxproj", true).Take(300))
            try { if (new FileInfo(f).Length < 2_000_000 && Regex.IsMatch(File.ReadAllText(f), @"WindowsKernelModeDriver|WindowsUserModeDriver|<DriverType>")) res.Add(f); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        return res;
    }

    static async Task<(string Text, int? Exit)> Exec(string exe, string[] args, string cwd, int seconds, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true, WorkingDirectory = cwd, StandardOutputEncoding = Encoding.UTF8 };
        foreach (var a in args) psi.ArgumentList.Add(a);
        psi.Environment["VSLANG"] = "1033";       // messages in English, so that they can be read below
        psi.Environment["DOTNET_CLI_UI_LANGUAGE"] = "en";
        using var p = Process.Start(psi)!;
        p.StandardInput.Close();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(seconds));
        var err = p.StandardError.ReadToEndAsync(CancellationToken.None);
        var sb = new StringBuilder();
        try
        {
            while (await p.StandardOutput.ReadLineAsync(cts.Token) is { } l) if (sb.Length < 4_000_000) sb.Append(l).Append('\n');
            await p.WaitForExitAsync(cts.Token);
            return (sb + await err, p.ExitCode);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return (sb.ToString(), null); }
        finally { try { if (!p.HasExited) p.Kill(true); } catch { } }
    }

    // ------------------------------------------------------------------ build

    public static readonly string[] Configurations = ["Debug", "Release"], Platforms = ["x64", "ARM64"];

    /// <summary>The project asked for, inside the folder; the only one when none is named.</summary>
    internal static string Pick(string cwd, string project)
    {
        var all = Projects(cwd);
        if (all.Count == 0) throw new Exception("Aucun projet de driver (.vcxproj du WDK) dans ce dossier.");
        if (project == "") return all.Count == 1 ? all[0] : throw new Exception("Plusieurs projets de driver : précise lequel. " + string.Join(", ", all.Select(p => Path.GetRelativePath(cwd, p))));
        return all.FirstOrDefault(p => Path.GetRelativePath(cwd, p).Replace('\\', '/').Equals(project.Replace('\\', '/'), StringComparison.OrdinalIgnoreCase) || p.Equals(project, StringComparison.OrdinalIgnoreCase))
            ?? throw new Exception($"Projet de driver introuvable : {project}");
    }

    public static async Task<JsonObject> Build(string cwd, string project, string configuration, string platform, bool analysis, CancellationToken ct)
    {
        if (!Configurations.Contains(configuration)) configuration = "Debug";
        if (!Platforms.Contains(platform)) platform = "x64";
        var file = Pick(cwd, project);
        var vs = OperatingSystem.IsWindows() ? await VisualStudio(ct) : "";
        var msbuild = Path.Combine(vs, "MSBuild", "Current", "Bin", "MSBuild.exe");
        if (vs == "" || !File.Exists(msbuild)) throw new Exception("Visual Studio (ou ses Build Tools) avec C++ n'est pas installé sur ce PC.");
        var args = new List<string> { file, "-nologo", "-m", "-v:minimal", "-clp:NoSummary", $"-p:Configuration={configuration}", $"-p:Platform={platform}" };
        // code analysis only looks at what is compiled again
        if (analysis) args.AddRange(["-t:Rebuild", "-p:RunCodeAnalysis=true"]);
        var (text, exit) = await Exec(msbuild, args.ToArray(), Path.GetDirectoryName(file)!, 900, ct);
        var issues = Parse(text, cwd);
        var inf = "";
        if (Newest(Path.Combine(Kits, "Tools"), Path.Combine("x64", "infverif.exe")) is { Length: > 0 } tools)
            foreach (var f in Tools.Walk(Path.GetDirectoryName(file)!, "*.inf", true).Where(f => !f.Contains(Path.DirectorySeparatorChar + configuration + Path.DirectorySeparatorChar)).Take(3))
            {
                var (o, _) = await Exec(Path.Combine(tools, "x64", "infverif.exe"), ["/v", "/w", f], cwd, 60, ct);
                foreach (var l in o.Split('\n').Where(l => Regex.IsMatch(l, @"\b(ERROR|WARNING)\b"))) inf += l.Trim() + "\n";
            }
        var review = Review(Path.GetDirectoryName(file)!);
        return new JsonObject
        {
            ["ok"] = exit == 0, ["timeout"] = exit == null, ["project"] = Path.GetRelativePath(cwd, file), ["configuration"] = configuration, ["platform"] = platform,
            ["errors"] = issues.Count(i => i.Error), ["warnings"] = issues.Count(i => !i.Error),
            ["issues"] = new JsonArray(issues.OrderByDescending(i => i.Error).Take(40).Select(i => (JsonNode)i.ToJson()).ToArray()),
            ["review"] = new JsonArray(review.Select(r => (JsonNode)r.ToJson()).ToArray()),
            ["text"] = Report(Path.GetRelativePath(cwd, file), configuration, platform, exit, issues, inf, review, issues.Count == 0 && exit != 0 ? text : ""),
        };
    }

    public sealed record Issue(bool Error, string File, int Line, string Code, string Message, string Hint)
    {
        public JsonObject ToJson() => new() { ["error"] = Error, ["file"] = File, ["line"] = Line, ["code"] = Code, ["message"] = Message, ["hint"] = Hint };
    }

    static readonly Regex Line = new(@"^\s*(?:\d+>)?(?<file>.*?)(?:\((?<line>\d+)(?:[,\-]\d+)*\))?\s*:\s*(?:fatal )?(?<kind>error|warning)\s+(?<code>[A-Za-z]+\d+)\s*:\s*(?<text>.*?)(?:\s*\[[^\[\]]+proj\])?\s*$", RegexOptions.Compiled | RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));

    /// <summary>Errors and warnings, once each: MSBuild repeats them for every file that includes a header.</summary>
    internal static List<Issue> Parse(string output, string cwd)
    {
        var res = new List<Issue>();
        var seen = new HashSet<string>();
        foreach (var l in output.Split('\n'))
        {
            if (l.Length > 4000 || (!l.Contains("error", StringComparison.OrdinalIgnoreCase) && !l.Contains("warning", StringComparison.OrdinalIgnoreCase)) || Line.Match(l.TrimEnd()) is not { Success: true } m) continue;
            var file = m.Groups["file"].Value.Trim();
            if (cwd != "" && file.StartsWith(cwd, StringComparison.OrdinalIgnoreCase)) file = file[cwd.Length..].TrimStart('\\', '/');
            var code = m.Groups["code"].Value.ToUpperInvariant();
            var text = m.Groups["text"].Value;
            var line = int.TryParse(m.Groups["line"].Value, out var n) ? n : 0;
            if (!seen.Add($"{file}|{line}|{code}|{text}")) continue;
            res.Add(new(m.Groups["kind"].Value.Equals("error", StringComparison.OrdinalIgnoreCase), file, line, code, text, Hint(code, text)));
        }
        return res;
    }

    /// <summary>What an error usually means in a driver. "" when the message says enough.</summary>
    internal static string Hint(string code, string text)
    {
        bool Has(string s) => text.Contains(s, StringComparison.OrdinalIgnoreCase);
        if (code == "MSB8020" || Has("WindowsKernelModeDriver")) return "Le WDK, ou son extension pour Visual Studio, n'est pas installé.";
        if (code == "MSB4062" && Has("DriverKit.Build.Tasks")) return "Ce WDK est plus ancien que ton Visual Studio : installe le WDK le plus récent, avec le SDK du même numéro.";
        if (code == "MSB8040") return "Il manque les bibliothèques Spectre : ajoute-les dans Visual Studio Installer, onglet Composants individuels.";
        if (code == "MSB8036") return "Le SDK Windows demandé n'est pas installé : le SDK et le WDK doivent avoir le même numéro de version.";
        if (code == "C1083" && (Has("ntddk.h") || Has("wdm.h") || Has("ntifs.h") || Has("wdf.h"))) return "Le compilateur ne trouve pas les en-têtes du noyau : WDK absent, ou projet qui n'est pas de type driver.";
        if (code == "C1189" && Has("No Target Architecture")) return "Inclus ntddk.h ou ntifs.h avant les autres en-têtes, et choisis la plateforme x64.";
        if (code is "LNK2019" or "LNK2001")
            return Has("Wdf") ? "Fonction WDF : vérifie la version de KMDF choisie dans les propriétés du projet."
                : Has("DriverEntry") ? "DriverEntry doit être déclaré extern \"C\" dans un fichier C++."
                : Has("__CxxFrameHandler") || Has("_CxxThrow") || Has("operator new") || Has("operator delete") ? "Les exceptions C++ et new/delete n'existent pas dans le noyau : désactive /EH et utilise ExAllocatePool2."
                : Has("__imp_") && Regex.IsMatch(text, "CreateFile|VirtualAlloc|malloc|printf|MessageBox|HeapAlloc") ? "Cette fonction n'existe qu'en mode utilisateur : cherche son équivalent Zw, Ex ou Rtl."
                : "Bibliothèque manquante dans Éditeur de liens → Entrée, ou fonction absente du noyau.";
        if ((code is "C4013" or "C3861") && Regex.IsMatch(text, "CreateFile|VirtualAlloc|malloc|printf|MessageBox|HeapAlloc")) return "Cette fonction n'existe qu'en mode utilisateur : cherche son équivalent Zw, Ex ou Rtl.";
        if (code == "C4996" && Has("ExAllocatePool")) return "ExAllocatePool et ExAllocatePoolWithTag sont dépassés : utilise ExAllocatePool2, qui met la mémoire à zéro.";
        if (code == "C4819") return "Enregistre ce fichier en UTF-8.";
        if (code == "C2220") return "Les avertissements comptent comme des erreurs : corrige celui qui est affiché avec cette ligne.";
        if (code == "C4100") return "Paramètre inutilisé : UNREFERENCED_PARAMETER(nom).";
        if (code is "C28101" or "C28251") return "Annotation du pilote différente de celle du WDK : reprends la signature exacte de la documentation.";
        if (code is "C28118" or "C28120" or "C28121" or "C28156" or "C28161" or "C28150") return "Fonction appelée à un IRQL interdit : c'est une cause classique d'écran bleu 0xA ou 0xD1.";
        if (code is "C6011" or "C6387") return "Pointeur qui peut être nul : teste le résultat avant de l'utiliser.";
        if (code is "C6001") return "Variable lue avant d'avoir reçu une valeur : elle peut livrer de la mémoire du noyau.";
        if (code == "C28193" || code == "C6031") return "Le résultat de cette fonction doit être vérifié.";
        if (code.StartsWith("SIGNTASK", StringComparison.Ordinal) || Has("signtool")) return "La signature de test a échoué : vérifie Signature du driver → Mode de signature dans les propriétés du projet.";
        if (code == "INF2CAT" || Has("22.9.")) return "Le catalogue est refusé : regarde la date DriverVer et les fichiers cités dans le .inf.";
        return "";
    }

    // ------------------------------------------------------------------ reading the sources

    public sealed record Point(string File, int Line, string Text)
    {
        public JsonObject ToJson() => new() { ["file"] = File, ["line"] = Line, ["text"] = Text };
    }

    static readonly (Regex Seen, string Text)[] Rules =
    [
        (new(@"\bMETHOD_NEITHER\b"), "METHOD_NEITHER donne des pointeurs bruts du programme : préfère METHOD_BUFFERED, ou vérifie-les avec ProbeForRead / ProbeForWrite dans un __try."),
        (new(@"\bExAllocatePool(WithTag|WithQuotaTag)?\s*\("), "Fonction dépassée : ExAllocatePool2 met la mémoire à zéro et évite de livrer des données du noyau."),
        (new(@"\bMmIsAddressValid\s*\("), "MmIsAddressValid ne protège pas : l'adresse peut devenir invalide juste après. Utilise un __try ou un MDL verrouillé."),
        (new(@"\b(strcpy|strcat|sprintf|vsprintf|wcscpy|wcscat|swprintf)\s*\("), "Copie sans limite de taille : utilise les fonctions RtlStringCb… (ntstrsafe.h)."),
        (new(@"\bWdfRequestRetrieve(Input|Output)Buffer\s*\([^,]+,\s*0\s*,"), "Taille minimale à 0 : donne la taille de ta structure pour refuser les requêtes trop courtes."),
        (new(@"\bFILE_ANY_ACCESS\b"), "FILE_ANY_ACCESS laisse tout programme appeler cet IOCTL : demande FILE_READ_DATA ou FILE_WRITE_DATA, et limite l'accès au périphérique (SDDL)."),
    ];

    /// <summary>Classic mistakes, found by their words: points to read again, not proofs.</summary>
    internal static List<Point> Review(string dir)
    {
        var res = new List<Point>();
        bool entry = false, unload = false;
        foreach (var f in new[] { "*.c", "*.cpp", "*.h", "*.hpp" }.SelectMany(g => Tools.Walk(dir, g, true)).Take(500))
        {
            string[] lines;
            try { if (new FileInfo(f).Length > 1_000_000) continue; lines = File.ReadAllLines(f); } catch (IOException) { continue; } catch (UnauthorizedAccessException) { continue; }
            for (var i = 0; i < lines.Length; i++)
            {
                var l = Regex.Replace(lines[i], @"//.*$", "");
                entry |= Regex.IsMatch(l, @"\bDriverEntry\s*\(");
                unload |= Regex.IsMatch(l, @"\bDriverUnload\b|\bEvtDriverUnload\b|\bWdfDriverCreate\b");
                foreach (var (seen, text) in Rules)
                    if (res.Count < 30 && seen.IsMatch(l) && res.Count(r => r.Text == text) < 3) res.Add(new(Path.GetRelativePath(dir, f), i + 1, text));
            }
        }
        if (entry && !unload) res.Add(new("", 0, "Aucune fonction DriverUnload : le driver ne peut pas être arrêté sans redémarrer."));
        return res;
    }

    /// <summary>The same, in a few lines for the model: a raw build log can cost thousands of tokens.</summary>
    static string Report(string project, string configuration, string platform, int? exit, List<Issue> issues, string inf, List<Point> review, string raw)
    {
        var sb = new StringBuilder($"Compilation de {project} ({configuration} {platform}) : {(exit == null ? "arrêtée après 15 minutes" : exit == 0 ? "réussie" : "échouée")}\n");
        foreach (var i in issues.OrderByDescending(i => i.Error).Take(25))
            sb.Append($"{(i.Error ? "erreur" : "avertissement")} {i.Code} {i.File}{(i.Line > 0 ? ":" + i.Line : "")} : {i.Message}{(i.Hint == "" ? "" : " → " + i.Hint)}\n");
        if (issues.Count > 25) sb.Append($"… et {issues.Count - 25} autres\n");
        if (raw != "") sb.Append("Fin de la sortie :\n").Append(raw.Length > 2000 ? raw[^2000..] : raw).Append('\n');
        if (inf != "") sb.Append("\nInfVerif :\n").Append(inf.Length > 2000 ? inf[..2000] : inf);
        if (review.Count > 0) sb.Append("\nPoints à relire :\n").Append(string.Join("\n", review.Take(12).Select(r => (r.File == "" ? "" : $"{r.File}:{r.Line} : ") + r.Text))).Append('\n');
        return Redact.Clean(sb.ToString().TrimEnd());
    }
}
