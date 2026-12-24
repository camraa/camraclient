using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace CamraClient;

/// <summary>
/// Reads a dump, or a program stopped in x64dbg / WinDbg / Visual Studio, with Microsoft's own console debugger (cdb.exe), when it is installed.
/// Only commands that look are accepted: nothing here writes memory, sets a breakpoint, resumes or starts a program.
/// A live program is opened "noninvasively" (-pv): its threads are paused for the time of the reading, and another debugger can stay attached.
/// What Windows or a protection refuses to open stays closed: there is no way around, on purpose.
/// </summary>
public static class Debugger
{
    const string Symbols = "srv*{0}*https://msdl.microsoft.com/download/symbols";

    // ------------------------------------------------------------------ the debugger

    static string? _cdb;
    static DateTime _looked;

    /// <summary>cdb.exe: in the Windows SDK or WDK, or the alias of WinDbg from the Microsoft Store. "" when there is none.</summary>
    public static string Cdb()
    {
        if (!OperatingSystem.IsWindows()) return "";
        if (_cdb is { Length: > 0 } && File.Exists(_cdb)) return _cdb;
        if (_cdb == "" && DateTime.UtcNow - _looked < TimeSpan.FromSeconds(10)) return "";
        _looked = DateTime.UtcNow;
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var kits = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        return _cdb = new[] { Path.Combine(kits, @"Windows Kits\10\Debuggers\x64\cdb.exe"), Path.Combine(local, @"Microsoft\WindowsApps\cdbX64.exe") }.FirstOrDefault(IsThere) ?? "";
    }

    // an alias of the Store is a link that File.Exists may not follow
    static bool IsThere(string p) { try { return File.Exists(p) || new FileInfo(p).Attributes is var a && (int)a != -1; } catch { return false; } }

    // ------------------------------------------------------------------ commands that only look

    static readonly HashSet<string> Verbs = new(StringComparer.OrdinalIgnoreCase)
    {
        "k", "kb", "kc", "kn", "kp", "kv", "kL", "u", "ub", "uf", "ur", "d", "da", "db", "dc", "dd", "dp", "dq", "du", "dw", "dps", "dqs", "dds", "dt", "dv", "lm", "lmv", "ln", "x", "vertarget", "version",
        ".bugcheck", ".exr", ".ecxr", ".lastevent", ".frame", ".trap", ".cxr", ".time", ".formats", ".effmach",
        "!analyze", "!error", "!gle", "!teb", "!locks", "!address", "!vprot", "!drvobj", "!devobj", "!devstack", "!devnode", "!irp", "!irpfind", "!irql", "!pool", "!poolval", "!pte", "!thread", "!process", "!running", "!ready", "!dpcs",
        "!timer", "!blackboxbsd", "!blackboxntfs", "!blackboxpnp", "!errrec", "!whea", "!verifier", "!sysinfo", "!powertriage", "!poaction", "!pcr", "!prcb", "!cpuinfo", "!vm", "!object",
    };
    static readonly Regex Registers = new(@"^(~(\d+|\*|\.))?r(\s+@?[a-z]\w{1,5}(\s*,\s*@?[a-z]\w{1,5})*)?$", RegexOptions.IgnoreCase);
    static readonly Regex Threads = new(@"^~(\d+|\*|\.)?$|^~(\d+|\*|\.)(?=k)", RegexOptions.IgnoreCase);

    /// <summary>Why a command is refused; null = it only reads.</summary>
    public static string? Refuse(string command)
    {
        command = command.Trim();
        if (command.Length is 0 or > 200) return "commande vide ou trop longue";
        // ; { } " < | & chain or run other things, = writes a register, @@ opens C++ expressions (x++), \ and / with a drive reach files
        if (command.IndexOfAny([';', '{', '}', '"', '\'', '<', '>', '|', '&', '=', '%', '\\', '\r', '\n', '\t']) >= 0 || command.Contains("@@") || command.Contains("++") || command.Contains("--") || command.Contains("://"))
            return "caractères refusés";
        if (Registers.IsMatch(command) || command == "~") return null;
        var rest = Threads.Replace(command, "");
        if (rest == "") return null;
        var verb = Regex.Match(rest, @"^[!.]?[A-Za-z][\w]*").Value;
        if (!Verbs.Contains(verb)) return "seules les commandes de lecture sont acceptées (r, k, u, d*, dt, lm, x, ln, !analyze, !irp, !drvobj…)";
        // the few options that act: !analyze can load a file, !process and !thread can switch or page memory in
        if (verb.Equals("!analyze", StringComparison.OrdinalIgnoreCase) && !Regex.IsMatch(rest, @"^!analyze(\s+-(v|show|hang|f)|\s+[0-9a-fx`]+)*$", RegexOptions.IgnoreCase)) return "options de !analyze refusées";
        if (verb.Equals("!verifier", StringComparison.OrdinalIgnoreCase) && !Regex.IsMatch(rest, @"^!verifier(\s+[0-9a-fx`]+)*$", RegexOptions.IgnoreCase)) return "options de !verifier refusées";
        if (verb.Equals("!irpfind", StringComparison.OrdinalIgnoreCase) && rest.Contains('-')) return "options de !irpfind refusées";
        return null;
    }

    // ------------------------------------------------------------------ running it

    /// <param name="target">"-z", file or "-pv", "-p", pid</param>
    /// <param name="thread">the thread that the commands look at, by its number in the debugger; -1 = the first</param>
    static async Task<string> Run(string[] target, IEnumerable<string> commands, int seconds, bool symbols, CancellationToken ct, int thread = -1)
    {
        var cdb = Cdb();
        if (cdb == "") throw new Exception("WinDbg n'est pas installé sur ce PC.");
        var list = commands.ToList();
        foreach (var c in list) if (Refuse(c) is { } why) throw new Exception($"Commande refusée « {c} » : {why}.");
        var psi = new ProcessStartInfo(cdb)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true,
            WorkingDirectory = Path.GetTempPath(), StandardOutputEncoding = Encoding.UTF8,
        };
        // only our own symbol folder and extensions: the variables of the user could lead elsewhere
        foreach (var v in new[] { "_NT_SYMBOL_PATH", "_NT_ALT_SYMBOL_PATH", "_NT_DEBUGGER_EXTENSION_PATH", "_NT_SOURCE_PATH", "_NT_EXECUTABLE_IMAGE_PATH" }) psi.Environment.Remove(v);
        var cache = Path.Combine(Store.Instance.DataDir, "symbols");
        foreach (var a in target) psi.ArgumentList.Add(a);
        foreach (var a in new[] { "-sins", "-y", symbols ? string.Format(Symbols, cache) : cache, "-c", (thread >= 0 ? $"~{thread}s; " : "") + string.Join("; ", list.Select((c, i) => $".echo #camra{i}; {c}")) + "; .echo #camra-end; " + (target[0] == "-pv" ? "qd" : "q") }) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi) ?? throw new Exception("WinDbg n'a pas démarré.");
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(seconds));
        try
        {
            p.StandardInput.Close(); // an unexpected question ends it instead of waiting for ever
            _ = p.StandardError.ReadToEndAsync();
            var sb = new StringBuilder();
            while (await p.StandardOutput.ReadLineAsync(cts.Token) is { } line) if (sb.Length < 2_000_000) sb.Append(line).Append('\n');
            await p.WaitForExitAsync(cts.Token);
            return Sections(sb.ToString(), list);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new Exception($"WinDbg n'a pas répondu en {seconds} secondes."); }
        finally { try { if (!p.HasExited) p.Kill(true); } catch { } }
    }

    /// <summary>The answer of each command, without the banner of the debugger.</summary>
    internal static string Sections(string output, List<string> commands)
    {
        output = output.Replace("\r", "");
        // the marks also appear once in the echo of the command line itself: only a line that is the mark alone counts
        var parts = Regex.Split(output, @"^#camra(\d+|-end)\s*$", RegexOptions.Multiline);
        if (parts.Length < 3)
            throw new Exception(Regex.IsMatch(output, "0x80070005|access is denied|error 5\\b", RegexOptions.IgnoreCase)
                ? "Windows ou une protection refuse la lecture de ce programme. CAMRA ne la contourne pas."
                : "WinDbg n'a pas pu ouvrir la cible : " + string.Join(" ", output.Split('\n').Where(l => l.Contains("rror", StringComparison.Ordinal)).Take(2)).Trim());
        var sb = new StringBuilder();
        for (var i = 1; i + 1 < parts.Length; i += 2)
        {
            if (!int.TryParse(parts[i], out var n) || n >= commands.Count) continue;
            var text = string.Join("\n", parts[i + 1].Split('\n').Where(l => !Noise.IsMatch(l))).Trim();
            sb.Append("> ").Append(commands[n]).Append('\n').Append(text).Append("\n\n");
        }
        return sb.ToString().TrimEnd();
    }
    static readonly Regex Noise = new(@"^\*{3,}|^\*\*\* (WARNING|ERROR)|^Loading |^\.{3,}$|^(\d+:\s*(kd|\d+(:\w+)?)|\d+:\d+(:\w+)?)>\s*$|^NatVis|^For analysis of this file", RegexOptions.Compiled);

    const int MaxSent = 9000;
    static string Fit(string s) { s = Redact.Clean(s); return s.Length <= MaxSent ? s : s[..MaxSent] + "\n… [suite coupée]"; }

    public static async Task<string> ReadDump(string path, IEnumerable<string> commands, CancellationToken ct) =>
        Fit(await Run(["-z", path], commands, 300, true, ct));

    /// <summary>Microsoft's own analysis, cut down to what matters.</summary>
    public static async Task<string> Analyze(string path, CancellationToken ct) => Fit(KeyFacts(await Run(["-z", path], ["!analyze -v"], 300, true, ct)));

    static readonly Regex Fact = new(@"^(BUGCHECK_CODE|BUGCHECK_P\d|BUGCHECK_STR|PROCESS_NAME|EXCEPTION_CODE|EXCEPTION_CODE_STR|EXCEPTION_PARAMETER\d|FAULTING_IP|READ_ADDRESS|WRITE_ADDRESS|SYMBOL_NAME|MODULE_NAME|IMAGE_NAME|IMAGE_VERSION|FAILURE_BUCKET_ID|DRIVER_VERIFIER\w*|IRP_ADDRESS|DEVICE_OBJECT|DRIVER_OBJECT|DPC_\w+|FAULTING_SOURCE_\w+|ERROR_CODE):", RegexOptions.Compiled);

    internal static string KeyFacts(string text)
    {
        var sb = new StringBuilder();
        var stack = 0;
        var head = 0;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.TrimEnd();
            if (line.StartsWith("STACK_TEXT", StringComparison.Ordinal)) { stack = 1; sb.Append("\nPile d'appels :\n"); continue; }
            if (stack > 0)
            {
                if (line == "" || ++stack > 26) { stack = 0; continue; }
                // "child-sp return : args : module!function+x": the function is what helps, the arguments may hold data
                sb.Append(line[(line.LastIndexOf(" : ", StringComparison.Ordinal) is var i and >= 0 ? i + 3 : 0)..].Trim()).Append('\n');
            }
            else if (Fact.IsMatch(line)) sb.Append(Regex.Replace(line, @"\s+", " ")).Append('\n');
            else if (head < 12 && Regex.IsMatch(line, @"^[A-Z0-9_]{6,} \([0-9a-f]+\)$|^Arg\d:")) { head++; sb.Append(line).Append('\n'); }
        }
        return sb.Length == 0 ? text : sb.ToString().Trim();
    }

    // ------------------------------------------------------------------ programs being debugged

    /// <param name="Tid">Thread shown by x64dbg (0 = unknown).</param>
    public sealed record Target(int Pid, int Tid, string Name, string Tool)
    {
        public JsonObject ToJson() => new() { ["pid"] = Pid, ["tid"] = Tid, ["name"] = Name, ["tool"] = Tool };
    }

    // their memory holds the passwords and sessions of the user or of Windows: never read, whoever asks
    static readonly string[] Never =
    [
        "lsass", "lsaiso", "csrss", "winlogon", "wininit", "services", "smss", "system", "registry", "memcompression", "logonui", "consent", "keepass", "keepassxc", "1password", "bitwarden", "lastpass", "dashlane", "protonpass", "nordpass", "enpass",
        "chrome", "msedge", "msedgewebview2", "firefox", "brave", "opera", "opera_gx", "vivaldi", "discord", "telegram", "whatsapp", "signal", "outlook", "thunderbird", "camraclient",
    ];
    internal static bool IsPrivate(string name) => Never.Contains(Path.GetFileNameWithoutExtension(name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name : name + ".exe").ToLowerInvariant());

    /// <summary>"app.exe - PID: 1234 - Module: ntdll.dll - Thread: Main Thread 5678 - x64dbg": the numbers are decimal or hexadecimal, as the user set x64dbg.</summary>
    internal static (List<int> Pids, List<int> Tids) FromTitle(string title)
    {
        static List<int> Both(string pattern, string title)
        {
            var res = new List<int>();
            if (Regex.Match(title, pattern, RegexOptions.IgnoreCase) is not { Success: true } m) return res;
            var t = m.Groups[1].Value;
            if (int.TryParse(t, out var dec)) res.Add(dec);
            if (int.TryParse(t, System.Globalization.NumberStyles.HexNumber, null, out var hex) && !res.Contains(hex)) res.Add(hex);
            return res;
        }
        return (Both(@"\bPID:\s*(?:0x)?([0-9A-F]{1,8})\b", title), Both(@"\b(?:Thread|TID):[^-]*?\b(?:0x)?([0-9A-F]{1,8})(?=\s*(?:-|\(|\[|$))", title));
    }

    [DllImport("kernel32.dll", SetLastError = true)] static extern bool CheckRemoteDebuggerPresent(IntPtr process, out bool present);

    /// <summary>The programs of this Windows session that a debugger holds now.</summary>
    public static List<Target> Targets()
    {
        var res = new List<Target>();
        if (!OperatingSystem.IsWindows()) return res;
        var titles = new List<(string Tool, string Title)>();
        foreach (var n in new[] { "x64dbg", "x32dbg" })
            foreach (var p in Process.GetProcessesByName(n)) using (p) try { if (p.MainWindowTitle is { Length: > 0 } t) titles.Add((n, t)); } catch { }
        var here = Process.GetCurrentProcess().SessionId;
        foreach (var p in Process.GetProcesses())
            using (p)
                try
                {
                    if (p.Id <= 4 || p.SessionId != here || IsPrivate(p.ProcessName)) continue;
                    if (!CheckRemoteDebuggerPresent(p.Handle, out var held) || !held) continue;
                    var (tool, tid) = ("", 0);
                    foreach (var (t, title) in titles)
                    {
                        var (pids, tids) = FromTitle(title);
                        if (!pids.Contains(p.Id)) continue;
                        tool = t;
                        tid = tids.FirstOrDefault(x => p.Threads.Cast<ProcessThread>().Any(h => h.Id == x));
                    }
                    res.Add(new(p.Id, tid, p.ProcessName + ".exe", tool));
                }
                catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException) { } // closed, or not ours to open
        return res;
    }

    public static string NameOf(int pid)
    {
        try { using var p = Process.GetProcessById(pid); return p.ProcessName + ".exe"; }
        catch (ArgumentException) { throw new Exception($"Aucun programme n'a le numéro {pid}."); }
    }

    /// <summary>Registers, code around the stop and call stack of a running program.</summary>
    public static readonly string[] Snapshot = ["r", "ub @$ip", "u @$ip", "kn 30", "dps @$csp L10", "lm"];

    public static async Task<string> ReadProcess(int pid, int tid, IEnumerable<string>? commands, CancellationToken ct)
    {
        var name = NameOf(pid);
        if (IsPrivate(name)) throw new Exception($"Refusé : la mémoire de {name} peut contenir des mots de passe ou des sessions.");
        using (var p = Process.GetProcessById(pid))
            if (p.SessionId != Process.GetCurrentProcess().SessionId) throw new Exception("Refusé : ce programme n'appartient pas à ta session Windows.");
        var list = (commands ?? Snapshot).ToList();
        // the debugger starts on the first thread: go to the one x64dbg shows
        var index = tid == 0 ? -1 : ThreadIndex(await Run(["-pv", "-p", pid.ToString()], ["~"], 60, false, ct), tid);
        return Fit($"{name}, thread {(tid == 0 ? "principal" : tid)}\n\n" + await Run(["-pv", "-p", pid.ToString()], list, 180, true, ct, index));
    }

    /// <summary>"   2  Id: 1a2c.3f4 Suspend: 1 …" -> 2 for the thread 0x3f4.</summary>
    internal static int ThreadIndex(string list, int tid) =>
        Regex.Matches(list, @"^[.#\s]*(\d+)\s+Id:\s*[0-9a-f]+\.([0-9a-f]+)\b", RegexOptions.Multiline | RegexOptions.IgnoreCase)
            .FirstOrDefault(m => Convert.ToInt32(m.Groups[2].Value, 16) == tid) is { } f ? int.Parse(f.Groups[1].Value) : -1;
}

/// <summary>The crash files of this PC.</summary>
public static class CrashFiles
{
    static string Windows => Environment.GetFolderPath(Environment.SpecialFolder.Windows);
    static string Minidump => Path.Combine(Windows, "Minidump");
    /// <summary>Copies made with the user's agreement: Windows keeps its own folder for administrators.</summary>
    static string Copies => Path.Combine(Store.Instance.DataDir, "dumps");
    /// <summary>Files dropped in the window, whose place on the disk is unknown.</summary>
    static string Dropped => Path.Combine(Store.Instance.DataDir, "dumps", "ouverts");

    /// <returns>The newest crash files, and whether Windows has some that only an administrator may read.</returns>
    public static JsonObject List()
    {
        var files = new List<FileInfo>();
        var locked = false;
        if (OperatingSystem.IsWindows())
        {
            foreach (var dir in new[] { Minidump, Copies, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CrashDumps") })
                try { files.AddRange(new DirectoryInfo(dir).GetFiles("*.dmp")); }
                catch (UnauthorizedAccessException) { locked |= dir == Minidump; }
                catch (IOException) { }
            // listed but not readable
            foreach (var f in files.Where(f => f.DirectoryName!.Equals(Minidump, StringComparison.OrdinalIgnoreCase)).Take(1))
                try { using var _ = f.OpenRead(); } catch (UnauthorizedAccessException) { locked = true; } catch (IOException) { }
            if (locked) files.RemoveAll(f => f.DirectoryName!.Equals(Minidump, StringComparison.OrdinalIgnoreCase));
        }
        return new JsonObject
        {
            ["locked"] = locked,
            ["files"] = new JsonArray(files.OrderByDescending(f => f.LastWriteTimeUtc).DistinctBy(f => f.Name).Take(20).Select(f => (JsonNode)new JsonObject
            {
                ["path"] = f.FullName, ["name"] = f.Name, ["size"] = f.Length, ["date"] = f.LastWriteTime.ToString("yyyy-MM-dd HH:mm"),
                ["blue"] = !f.DirectoryName!.EndsWith("CrashDumps", StringComparison.OrdinalIgnoreCase),
            }).ToArray()),
        };
    }

    /// <summary>Copies the small blue screen files (last 6 months) into the folder of the app. Windows itself asks the user (UAC); nothing is changed in its folder.</summary>
    public static async Task Unlock()
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        Directory.CreateDirectory(Copies);
        var psi = new ProcessStartInfo(Path.Combine(Windows, "System32", "robocopy.exe"), $"\"{Minidump}\" \"{Copies}\" *.dmp /MAXAGE:180 /R:0 /W:0 /COPY:DT") { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden };
        try
        {
            using var p = Process.Start(psi);
            if (p == null) return;
            await p.WaitForExitAsync(new CancellationTokenSource(TimeSpan.FromMinutes(2)).Token);
            if (p.ExitCode >= 8) throw new Exception("Windows n'a pas pu copier les fichiers de crash.");
        }
        catch (System.ComponentModel.Win32Exception) { throw new Exception("Windows n'a pas donné l'autorisation."); }
    }

    public static string Keep(string name, byte[] data)
    {
        Directory.CreateDirectory(Dropped);
        foreach (var old in new DirectoryInfo(Dropped).GetFiles()) try { old.Delete(); } catch { } // one at a time
        var path = Path.Combine(Dropped, Regex.Replace(Path.GetFileNameWithoutExtension(name), @"[^\w\-]", "_") + ".dmp");
        File.WriteAllBytes(path, data);
        return path;
    }
}
