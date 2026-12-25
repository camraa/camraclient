using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace CamraClient;

/// <summary>
/// The reverse-engineering programs REA (Rea.cs) can drive but never installs: found on this computer, switched on one by one, and handed
/// to REA through its own environment variables. Free software only. ILSpy and the JADX engine are downloaded by the app (fixed version,
/// SHA-256 checked); the others are installed by the user with winget, in a window they see.
/// </summary>
public static class ReverseTools
{
    /// <param name="Env">REA's variables, in the order of the paths returned by <see cref="Find"/>.</param>
    /// <param name="Owns">Pieces of REA tool names that need this program: hidden from the agent when it is switched off.</param>
    public sealed record Tool(string Id, string Name, string Licence, string Site, string Winget, string[] Env, string[] Owns);

    public static readonly Tool[] All =
    [
        new("frida", "Frida", "wxWindows", "https://frida.re", "", [], ["frida"]),
        new("rizin", "Rizin / radare2", "LGPL-3.0", "https://rizin.re", "Rizin.Rizin", ["REA_RIZIN_COMMAND"], ["rizin", "cutter"]),
        new("ilspy", "ILSpy", "MIT", "https://github.com/icsharpcode/ILSpy", "", ["REA_ILSPY_CMD_PATH"], []),
        new("jadx", "JADX", "Apache-2.0", "https://github.com/skylot/jadx", "EclipseAdoptium.Temurin.21.JDK", ["REA_JADX_MCP_JAR", "JAVA_HOME"], ["android_package", "android_class", "android_method", "android_references"]),
        new("apktool", "Apktool", "Apache-2.0", "https://apktool.org", "", ["REA_APKTOOL_COMMAND"], ["apktool", "android_resources"]),
        new("adb", "ADB", "Apache-2.0", "https://developer.android.com/tools/adb", "Google.PlatformTools", ["REA_ADB_PATH"], ["adb"]),
        new("wireshark", "Wireshark", "GPL-2.0", "https://www.wireshark.org", "WiresharkFoundation.Wireshark", ["REA_TSHARK_COMMAND", "REA_CAPINFOS_COMMAND"], ["pcap", "packet_"]),
    ];

    internal const string IlspyVersion = "11.3.0.10298";
    const string JadxVersion = "0.8.0"; // the only one REA 7.1 accepts, with this SHA-256 (rea doctor --provider jadx)
    const string JadxSha = "4b9a01c23845c123c217840182d2b5f2c26a7ca20dec3d08810b310fc80a2372";

    static string Dir => Path.Combine(Rea.Root, "tools");
    internal static string JadxJar => Path.Combine(Dir, $"jadx-headless-mcp-{JadxVersion}-all.jar");
    internal static string IlspyExe => Path.Combine(Dir, "ilspycmd-" + IlspyVersion, OperatingSystem.IsWindows() ? "ilspycmd.exe" : "ilspycmd");

    internal static (string System, string Sha)? IlspyBuild => System.Runtime.InteropServices.RuntimeInformation.OSArchitecture != System.Runtime.InteropServices.Architecture.X64 ? null
        : OperatingSystem.IsWindows() ? ("win-x64", "c4ba6a51bbf3cea9d5411622b845a5506267e91e8da6ec2620ee3f60fbacb8c9")
        : OperatingSystem.IsLinux() ? ("linux-x64", "3b903b2d54eca2a1efa5299a4020acde4908edafd8a3162beb90e822f135fc03") : null;

    // ---- on / off ----

    public static bool On(string id) => !Store.Instance.Settings.ReverseOff.Contains(id);

    /// <summary>The switched-off program an agent tool needs, or null when the tool may be used. Only looks at REA's tools.</summary>
    public static Tool? OffFor(string tool) => !tool.StartsWith($"mcp__{Rea.Name}__", StringComparison.Ordinal) ? null
        : All.FirstOrDefault(t => !On(t.Id) && t.Owns.Any(o => tool.Contains(o, StringComparison.Ordinal)));

    public static async Task Set(string id, bool on)
    {
        if (All.All(t => t.Id != id)) throw new Exception("Outil inconnu.");
        var off = Store.Instance.Settings.ReverseOff.Where(x => x != id).ToList();
        if (!on) off.Add(id);
        Store.Instance.Settings.ReverseOff = off;
        Store.Instance.SaveSettings();
        if (on) await Refresh();
    }

    // ---- where the programs are ----

    /// <summary>Full path of a program: PATH (even changed since the app started), then <paramref name="extra"/>.</summary>
    static string? Exe(string name, params string[] extra)
    {
        var dirs = new List<string>();
        foreach (var target in OperatingSystem.IsWindows() ? new[] { EnvironmentVariableTarget.Process, EnvironmentVariableTarget.User, EnvironmentVariableTarget.Machine } : [EnvironmentVariableTarget.Process])
            dirs.AddRange((Environment.GetEnvironmentVariable("PATH", target) ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries));
        if (OperatingSystem.IsWindows()) dirs.Add(Path.Combine(Local, "Microsoft", "WinGet", "Links"));
        else dirs.AddRange(["/usr/local/bin", "/opt/homebrew/bin"]); // an app started from the desktop does not have the shell's PATH
        foreach (var d in dirs)
            foreach (var ext in OperatingSystem.IsWindows() ? new[] { ".exe", ".bat", ".cmd" } : [""])
                try
                {
                    var p = Path.Combine(Environment.ExpandEnvironmentVariables(d.Trim().Trim('"')), name + ext);
                    if (Path.IsPathFullyQualified(p) && File.Exists(p)) return p;
                }
                catch { }
        return extra.FirstOrDefault(File.Exists);
    }

    static string Local => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    static string Programs => Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
    static string UserHome => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    /// <summary>The paths a program needs, one per variable of its Env; null = not (completely) there.</summary>
    static string[]? Find(string id)
    {
        string?[] found = id switch
        {
            "rizin" => [Exe("rizin", Path.Combine(Programs, "Rizin", "bin", "rizin.exe"), Path.Combine(Local, "Programs", "Rizin", "bin", "rizin.exe")) ?? Exe("radare2") ?? Exe("r2")],
            "ilspy" => [File.Exists(IlspyExe) ? IlspyExe : Exe("ilspycmd", Path.Combine(UserHome, ".dotnet", "tools", OperatingSystem.IsWindows() ? "ilspycmd.exe" : "ilspycmd"))],
            "jadx" => [File.Exists(JadxJar) ? JadxJar : null, Jdk()],
            "apktool" => [Exe("apktool")],
            "adb" => [Exe("adb", Path.Combine(Local, "Android", "Sdk", "platform-tools", "adb.exe"), Path.Combine(UserHome, "Library", "Android", "sdk", "platform-tools", "adb"), Path.Combine(UserHome, "Android", "Sdk", "platform-tools", "adb"))],
            "wireshark" => [Wireshark("tshark"), Wireshark("capinfos")],
            _ => [],
        };
        return found.Length > 0 && found.All(p => p != null) ? found.OfType<string>().ToArray() : null;
    }

    static string? Wireshark(string exe) => Exe(exe, Path.Combine(Programs, "Wireshark", exe + ".exe"), "/Applications/Wireshark.app/Contents/MacOS/" + exe);

    /// <summary>A full JDK 17 or newer (the JADX engine compiles a small bridge: a JRE is not enough).</summary>
    static string? Jdk()
    {
        var homes = new List<string> { Environment.GetEnvironmentVariable("JAVA_HOME") ?? "" };
        foreach (var root in new[] { Path.Combine(Programs, "Eclipse Adoptium"), Path.Combine(Programs, "Java"), Path.Combine(Programs, "Microsoft"), "/usr/lib/jvm", "/Library/Java/JavaVirtualMachines" })
            try { if (Path.IsPathFullyQualified(root) && Directory.Exists(root)) homes.AddRange(Directory.GetDirectories(root).OrderByDescending(x => x).SelectMany(d => new[] { d, Path.Combine(d, "Contents", "Home") })); } catch { }
        return homes.FirstOrDefault(h => h != "" && IsJdk(h));
    }

    internal static bool IsJdk(string home)
    {
        try
        {
            if (!File.Exists(Path.Combine(home, "bin", OperatingSystem.IsWindows() ? "javac.exe" : "javac"))) return false;
            var line = File.ReadLines(Path.Combine(home, "release")).FirstOrDefault(l => l.StartsWith("JAVA_VERSION=", StringComparison.Ordinal)) ?? "";
            return int.TryParse(line["JAVA_VERSION=".Length..].Trim('"').Split('.')[0], out var major) && major >= 17;
        }
        catch { return false; }
    }

    // ---- REA's configuration ----

    /// <summary>Adds the programs found to REA's variables. A path the user chose stays, as long as it still exists.</summary>
    public static bool Wire(Dictionary<string, string> env)
    {
        var changed = false;
        foreach (var t in All.Where(t => t.Env.Length > 0 && On(t.Id)))
        {
            if (t.Env.All(k => env.TryGetValue(k, out var v) && (File.Exists(v) || Directory.Exists(v)))) continue;
            if (Find(t.Id) is not { } paths) continue;
            for (var i = 0; i < paths.Length; i++) { env[t.Env[i]] = paths[i]; changed = true; }
        }
        return changed;
    }

    /// <summary>Looks for the programs again; REA only restarts when something new was found.</summary>
    public static async Task Refresh()
    {
        if (Store.Instance.Settings.McpServers.FirstOrDefault(m => m.Name == Rea.Name) is not { } e) return;
        if (Wire(new Dictionary<string, string>(e.Env))) await Rea.Apply();
    }

    public static JsonObject Status()
    {
        var rea = File.Exists(Rea.Script);
        var env = Store.Instance.Settings.McpServers.FirstOrDefault(m => m.Name == Rea.Name)?.Env ?? new();
        var list = new JsonArray();
        foreach (var t in All)
        {
            var chosen = t.Env.Length > 0 && env.TryGetValue(t.Env[0], out var v) && File.Exists(v) ? v : null;
            var path = t.Id == "frida" ? null : chosen ?? Find(t.Id)?[0];
            list.Add(new JsonObject
            {
                ["id"] = t.Id, ["name"] = t.Name, ["licence"] = t.Licence, ["site"] = t.Site,
                ["found"] = t.Id == "frida" ? Rea.HasFrida : path != null,
                ["path"] = path ?? "",
                ["on"] = On(t.Id),
                // what the button does: rea (comes with it) | download (by the app) | winget (in a window) | "" (its site)
                ["install"] = t.Id == "frida" ? "rea"
                    : t.Id == "ilspy" ? IlspyBuild == null ? "" : "download"
                    : t.Id == "jadx" && !File.Exists(JadxJar) ? "download"
                    : OperatingSystem.IsWindows() && t.Winget != "" ? "winget" : "",
                ["needsJdk"] = t.Id == "jadx" && File.Exists(JadxJar) && path == null,
            });
        }
        return new JsonObject { ["rea"] = rea, ["reaOn"] = Store.Instance.Settings.ReaMode != "off", ["tools"] = list };
    }

    // ---- installation ----

    static readonly HttpClient Http = new(Net.Handler()) { Timeout = TimeSpan.FromMinutes(10) };
    static readonly SemaphoreSlim InstallLock = new(1, 1);

    public static async Task Install(string id, CancellationToken ct)
    {
        var t = All.FirstOrDefault(x => x.Id == id) ?? throw new Exception("Outil inconnu.");
        if (!await InstallLock.WaitAsync(0, ct)) throw new Exception("Installation déjà en cours.");
        try
        {
            if (id == "ilspy")
            {
                var (system, sha) = IlspyBuild ?? throw new Exception("Pas de version toute prête pour cet ordinateur : installe-le depuis son site.");
                var pkg = "ilspycmd." + system;
                var zip = await Download($"https://api.nuget.org/v3-flatcontainer/{pkg}/{IlspyVersion}/{pkg}.{IlspyVersion}.nupkg", sha, IlspyExe + ".nupkg", ct);
                using (var z = ZipFile.OpenRead(zip))
                    z.GetEntry($"tools/any/{system}/{Path.GetFileName(IlspyExe)}")!.ExtractToFile(IlspyExe, true);
                File.Delete(zip);
                if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(IlspyExe, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
            else if (id == "jadx" && !File.Exists(JadxJar))
                await Download($"https://github.com/1013503897/jadx-headless-mcp/releases/download/v{JadxVersion}/jadx-headless-mcp-{JadxVersion}-all.jar", JadxSha, JadxJar, ct);
            else if (OperatingSystem.IsWindows() && t.Winget != "")
                // a real window: the user reads the licence, answers winget and the Windows prompt themselves
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/k winget install -e --id {t.Winget}") { UseShellExecute = true })?.Dispose();
            else throw new Exception("Installe-le depuis son site.");
        }
        finally { InstallLock.Release(); }
        await Refresh();
    }

    internal static async Task<string> Download(string url, string sha, string file, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var tmp = file + ".part";
        using (var r = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct))
        {
            r.EnsureSuccessStatusCode();
            await using var fs = File.Create(tmp);
            await r.Content.CopyToAsync(fs, ct);
        }
        string got;
        await using (var fs = File.OpenRead(tmp)) got = Convert.ToHexString(await SHA256.HashDataAsync(fs, ct));
        if (!got.Equals(sha, StringComparison.OrdinalIgnoreCase)) { File.Delete(tmp); throw new Exception("Le fichier téléchargé n'est pas celui attendu (SHA-256). Rien n'a été installé."); }
        File.Move(tmp, file, true);
        return file;
    }

    /// <summary>A few words for the agent, only when REA is on: every token is paid at each message.</summary>
    public static string Prompt(Session s)
    {
        if (s.Mode != "agent" || Store.Instance.Settings.ReaMode == "off") return "";
        var p = "";
        if (On("ilspy") && Find("ilspy") is { } il) p += $"Pour lire un programme .NET en C# : \"{il[0]}\" fichier.dll -t Espace.Classe (ou -l c pour lister les classes).\n";
        if (On("frida") && Rea.HasFrida) p += Frida.Prompt;
        return p;
    }
}
