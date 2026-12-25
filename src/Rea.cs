using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace CamraClient;

/// <summary>
/// REA (rea-agents, https://github.com/morluto/rea): local reverse-engineering engine exposed to the agent as the "rea" MCP server.
/// Installed once in %LOCALAPPDATA%\CamraClient\rea (npm package + a private Node runtime when the PC's Node is missing or too old),
/// then registered in mcp.json with absolute paths (no npx: no package resolution at each start, no cmd.exe).
/// Modes: off (server off), auto (small catalog, the model loads the tools it needs with discover_tools),
/// manual (only the analysis categories the user ticked, REA_MCP_TOOL_FAMILIES).
/// </summary>
public static class Rea
{
    public const string Version = "7.1.0";
    public const string Name = "rea";
    // REA 7.x needs Node ^22.23.4 || ^24.22.1 || >=26.12.1 (package.json engines)
    const string NodeVersion = "24.24.0";
    const string NodeZipSha256 = "97cde0e6f2bfc44422cdb37ea507ca06f257b8bd70852ee532d44684e46561fc";

    /// <summary>Tool families of REA 7.1 in catalog order, with their tool count.</summary>
    public static readonly (string Id, int Tools)[] Families =
    {
        ("direct", 43), ("enhanced", 16), ("native", 50), ("artifact", 33), ("managed", 9), ("firmware", 2), ("uefi", 3),
        ("android", 6), ("pcap", 2), ("flutter", 2), ("frida", 9), ("apktool", 2), ("jeb", 4), ("adb", 24),
        ("browser", 12), ("electron", 6), ("javascript-runtime", 2), ("application", 36), ("session", 24),
    };
    public static readonly string[] DefaultFamilies = { "session", "electron", "javascript-runtime", "managed", "application" };

    internal static string Root => Environment.GetEnvironmentVariable("CAMRA_REA_HOME") is { Length: > 0 } h ? h
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CamraClient", "rea");
    static string PkgDir => Path.Combine(Root, "pkg");
    static string NodeDir => Path.Combine(Root, "node");
    static string PrivateNode => OperatingSystem.IsWindows() ? Path.Combine(NodeDir, "node.exe") : Path.Combine(NodeDir, "bin", "node");
    public static string Script => Path.Combine(PkgDir, "node_modules", "rea-agents", "scripts", "rea.mjs");

    /// <summary>Frida comes with REA, as an optional npm package: its engine is a separate download that can fail on its own.</summary>
    public static bool HasFrida => new[] { Path.Combine("rea-agents", "node_modules", "frida"), "frida" }
        .Any(d => File.Exists(Path.Combine(PkgDir, "node_modules", d, "build", "frida_binding.node")));

    static readonly HttpClient Http = new(Net.Handler()) { Timeout = TimeSpan.FromMinutes(10) };
    static readonly SemaphoreSlim InstallLock = new(1, 1);
    public static bool Installing { get; private set; }

    /// <summary>"v24.24.0" → true if REA can run on it.</summary>
    public static bool NodeOk(string? v)
    {
        if (string.IsNullOrWhiteSpace(v)) return false;
        var parts = v.Trim().TrimStart('v').Split('.');
        if (parts.Length < 3 || !int.TryParse(parts[0], out var a) || !int.TryParse(parts[1], out var b) || !int.TryParse(parts[2].Split('-')[0], out var c)) return false;
        var n = (a, b, c);
        return a == 22 ? n.CompareTo((22, 23, 4)) >= 0
            : a == 24 ? n.CompareTo((24, 22, 1)) >= 0
            : a >= 26 && n.CompareTo((26, 12, 1)) >= 0;
    }

    static async Task<string?> NodeVersionOf(string node)
    {
        try
        {
            var r = await Exec(node, new[] { "-v" }, TimeSpan.FromSeconds(15));
            return r.Code == 0 ? r.Out.Trim() : null;
        }
        catch { return null; }
    }

    /// <summary>The PC's own Node if REA accepts it and npm sits next to it, else null.</summary>
    static async Task<string?> SystemNode()
    {
        var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var node = McpConfig.Find("node", Path.Combine(pf, "nodejs", "node.exe"));
        if (node == null || OperatingSystem.IsWindows() && !node.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return null;
        return NodeOk(await NodeVersionOf(node)) ? node : null;
    }

    static string? NpmCli(string node)
    {
        var dir = Path.GetDirectoryName(node)!;
        if (!OperatingSystem.IsWindows())
            return new[] { Path.Combine(dir, "..", "lib", "node_modules"), "/usr/share/nodejs" }
                .Select(d => Path.GetFullPath(Path.Combine(d, "npm", "bin", "npm-cli.js"))).FirstOrDefault(File.Exists);
        var p = Path.Combine(dir, "node_modules", "npm", "bin", "npm-cli.js");
        return File.Exists(p) ? p : null;
    }

    /// <summary>The registered entry, if it is ours (absolute node + our rea.mjs).</summary>
    static McpServerConfig? Entry() => Store.Instance.Settings.McpServers.FirstOrDefault(s => s.Name == Name);

    static string InstalledVersion()
    {
        try
        {
            var pj = Path.Combine(PkgDir, "node_modules", "rea-agents", "package.json");
            return File.Exists(pj) ? JsonNode.Parse(File.ReadAllText(pj))?["version"]?.ToString() ?? "" : "";
        }
        catch { return ""; }
    }

    public static JsonObject Status()
    {
        var e = Entry();
        var installed = File.Exists(Script);
        var ours = e != null && e.Args.Any(a => string.Equals(a, Script, StringComparison.OrdinalIgnoreCase));
        var s = Store.Instance.Settings;
        var fams = new JsonArray();
        foreach (var (id, n) in Families) fams.Add(new JsonObject { ["id"] = id, ["tools"] = n });
        return new JsonObject
        {
            ["version"] = Version,
            ["installed"] = installed,
            ["installedVersion"] = InstalledVersion(),
            ["registered"] = e != null,
            ["ours"] = ours,
            ["node"] = ours ? e!.Command : "",
            ["privateNode"] = ours && string.Equals(e!.Command, PrivateNode, StringComparison.OrdinalIgnoreCase),
            ["mode"] = s.ReaMode,
            ["selected"] = new JsonArray(s.ReaFamilies.Select(f => (JsonNode)f).ToArray()),
            ["families"] = fams,
            ["installing"] = Installing,
            ["dir"] = Root,
        };
    }

    /// <summary>Env of the "rea" entry for a mode (other variables the user put there are kept).</summary>
    public static Dictionary<string, string> EnvFor(string mode, IEnumerable<string> families, Dictionary<string, string>? keep = null)
    {
        var env = new Dictionary<string, string>(keep ?? new());
        env.Remove("REA_MCP_TOOL_CATALOG_PROFILE");
        env.Remove("REA_MCP_TOOL_FAMILIES");
        if (mode == "manual")
        {
            var valid = families.Where(f => Families.Any(x => x.Id == f)).Distinct().ToList();
            if (valid.Count == 0) valid = DefaultFamilies.ToList();
            env["REA_MCP_TOOL_FAMILIES"] = string.Join(",", valid);
        }
        else env["REA_MCP_TOOL_CATALOG_PROFILE"] = "hot-cold"; // auto: 5 tools at start, discover_tools loads the rest
        return env;
    }

    /// <summary>Writes the "rea" entry for the current mode, switches it on/off and restarts it.</summary>
    public static async Task Apply(string? node = null)
    {
        var s = Store.Instance.Settings;
        var e = Entry();
        if (e == null && node == null) { if (s.ReaMode != "off") throw new Exception("REA n'est pas installé."); return; }
        if (e == null) { e = new McpServerConfig { Name = Name }; s.McpServers.Add(e); }
        if (node != null) { e.Command = node; e.Args = new() { Script, "mcp" }; }
        e.Env = EnvFor(s.ReaMode, s.ReaFamilies, e.Env);
        ReverseTools.Wire(e.Env);
        e.Enabled = s.ReaMode != "off";
        Store.Instance.SaveSettings();
        McpConfig.Save();
        await Mcp.Instance.Restart(Name);
    }

    public static async Task SetMode(string mode, List<string>? families)
    {
        if (mode is not ("off" or "auto" or "manual")) throw new Exception("Mode inconnu.");
        var s = Store.Instance.Settings;
        if (families != null) s.ReaFamilies = families.Where(f => Families.Any(x => x.Id == f)).Distinct().ToList();
        if (mode != "off" && !File.Exists(Script)) throw new Exception("Installe REA d'abord.");
        s.ReaMode = mode;
        // an old npx entry gets our absolute paths on the way
        var e = Entry();
        string? node = null;
        if (mode != "off" && (e == null || !e.Args.Any(a => string.Equals(a, Script, StringComparison.OrdinalIgnoreCase))))
            node = File.Exists(PrivateNode) ? PrivateNode : await SystemNode() ?? throw new Exception("Node introuvable : réinstalle REA.");
        await Apply(node);
    }

    /// <summary>Installs (or repairs) REA: Node if needed, then rea-agents@Version with npm, then registers it. Mode is unchanged.</summary>
    public static async Task Install(Action<string> progress, CancellationToken ct)
    {
        if (!await InstallLock.WaitAsync(0, ct)) throw new Exception("Installation déjà en cours.");
        Installing = true;
        try
        {
            Directory.CreateDirectory(Root);
            progress("Recherche de Node…");
            var node = await SystemNode();
            if (node == null || NpmCli(node) == null)
            {
                if (!NodeOk(File.Exists(PrivateNode) ? await NodeVersionOf(PrivateNode) : null))
                    await DownloadNode(progress, ct);
                node = PrivateNode;
            }
            var npm = NpmCli(node) ?? throw new Exception("npm introuvable à côté de " + node);

            progress($"Téléchargement de REA {Version}…");
            Directory.CreateDirectory(PkgDir);
            var pj = Path.Combine(PkgDir, "package.json");
            if (!File.Exists(pj)) File.WriteAllText(pj, "{ \"name\": \"camra-rea\", \"private\": true }\n");
            var r = await Exec(node, new[] { npm, "install", "--no-audit", "--no-fund", "--omit=dev", "--save-exact", "rea-agents@" + Version },
                TimeSpan.FromMinutes(10), PkgDir, ct);
            if (r.Code != 0 || !File.Exists(Script)) throw new Exception("npm install a échoué : " + Last(r.Err + "\n" + r.Out, 600));

            progress("Vérification…");
            var v = await Exec(node, new[] { Script, "--version" }, TimeSpan.FromSeconds(60), PkgDir, ct);
            if (v.Code != 0) throw new Exception("REA ne démarre pas : " + Last(v.Err + "\n" + v.Out, 600));

            progress("Enregistrement dans mcp.json…");
            await Apply(node);
        }
        finally { Installing = false; InstallLock.Release(); }
    }

    /// <summary>The build of Node for this computer, with its SHA-256 (nodejs.org, SHASUMS256.txt).</summary>
    static (string System, string Sha256) NodeBuild() =>
        OperatingSystem.IsWindows() ? ("win-x64", NodeZipSha256)
        : (OperatingSystem.IsMacOS(), System.Runtime.InteropServices.RuntimeInformation.OSArchitecture) switch
        {
            (true, System.Runtime.InteropServices.Architecture.Arm64) => ("darwin-arm64", "a729e07b7a04780eaf657544ab0a6d6c25a64a06f835cbc4caf50d9fe4126e14"),
            (true, _) => ("darwin-x64", "584e8ea7a28ae61bd74d550c23883026b6febf7c0def35588a0ff62128875272"),
            (false, System.Runtime.InteropServices.Architecture.X64) => ("linux-x64", "dde10a3a9dc4b3a942ecd0aef322dd9ed3ad869eebe7988cfba8101efd6ea937"),
            _ => throw new Exception("Installe Node 24 (https://nodejs.org), puis réessaie."),
        };

    static async Task DownloadNode(Action<string> progress, CancellationToken ct)
    {
        var (system, expected) = NodeBuild();
        var name = $"node-v{NodeVersion}-{system}";
        var ext = OperatingSystem.IsWindows() ? ".zip" : ".tar.gz";
        var url = $"https://nodejs.org/dist/v{NodeVersion}/{name}{ext}";
        var zip = Path.Combine(Root, name + ext);
        progress($"Téléchargement de Node {NodeVersion}…");
        using (var resp = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct))
        {
            resp.EnsureSuccessStatusCode();
            await using var fs = File.Create(zip);
            await resp.Content.CopyToAsync(fs, ct);
        }
        string hash;
        await using (var fs = File.OpenRead(zip)) hash = Convert.ToHexString(await SHA256.HashDataAsync(fs, ct)).ToLowerInvariant();
        if (hash != expected) { File.Delete(zip); throw new Exception("Node téléchargé ne correspond pas (SHA-256)."); }
        progress("Extraction de Node…");
        var tmp = Path.Combine(Root, "node.tmp");
        if (Directory.Exists(tmp)) Directory.Delete(tmp, true);
        if (OperatingSystem.IsWindows()) ZipFile.ExtractToDirectory(zip, tmp);
        else
        {
            Directory.CreateDirectory(tmp);
            await using var gz = new GZipStream(File.OpenRead(zip), CompressionMode.Decompress);
            await System.Formats.Tar.TarFile.ExtractToDirectoryAsync(gz, tmp, false, ct); // keeps the links and the execute bits
        }
        File.Delete(zip);
        if (Directory.Exists(NodeDir)) Directory.Delete(NodeDir, true);
        Directory.Move(Path.Combine(tmp, name), NodeDir);
        Directory.Delete(tmp, true);
    }

    /// <summary>"Vérifier" : Node, REA and the server's own start, in plain words.</summary>
    public static async Task<JsonObject> Check()
    {
        var res = new JsonObject();
        var e = Entry();
        var node = e != null && File.Exists(e.Command) ? e.Command : File.Exists(PrivateNode) ? PrivateNode : await SystemNode();
        var nv = node == null ? null : await NodeVersionOf(node);
        res["node"] = node ?? "";
        res["nodeVersion"] = nv ?? "";
        res["nodeOk"] = NodeOk(nv);
        res["installed"] = File.Exists(Script);
        res["installedVersion"] = InstalledVersion();
        if (node != null && File.Exists(Script))
        {
            var v = await Exec(node, new[] { Script, "--version" }, TimeSpan.FromSeconds(60), PkgDir);
            res["runs"] = v.Code == 0;
            if (v.Code != 0) res["error"] = Last(v.Err + "\n" + v.Out, 600);
        }
        else res["runs"] = false;
        return res;
    }

    /// <summary>One command of REA's own command line, outside the MCP server: nothing goes through the model.</summary>
    internal static async Task<(int Code, string Out, string Err)> Cli(IEnumerable<string> args, TimeSpan timeout, CancellationToken ct)
    {
        if (!File.Exists(Script)) throw new Exception("Installe REA d'abord.");
        var node = Entry() is { } e && File.Exists(e.Command) ? e.Command : File.Exists(PrivateNode) ? PrivateNode : await SystemNode() ?? throw new Exception("Node introuvable : réinstalle REA.");
        var r = await Exec(node, args.Prepend(Script), timeout, PkgDir, ct);
        return (r.Code, r.Out, r.Err);
    }

    static string Last(string s, int n) { s = s.Trim(); return s.Length <= n ? s : "…" + s[^n..]; }

    record ExecResult(int Code, string Out, string Err);

    static async Task<ExecResult> Exec(string exe, IEnumerable<string> args, TimeSpan timeout, string? cwd = null, CancellationToken ct = default)
    {
        var psi = new ProcessStartInfo(exe)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8,
            StandardErrorEncoding = System.Text.Encoding.UTF8,
            WorkingDirectory = cwd ?? Root,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        // npm and REA find the private Node first
        var dir = Path.GetDirectoryName(exe)!;
        psi.Environment["PATH"] = dir + Path.PathSeparator + (Environment.GetEnvironmentVariable("PATH") ?? "");
        using var p = Process.Start(psi)!;
        var o = p.StandardOutput.ReadToEndAsync();
        var er = p.StandardError.ReadToEndAsync();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        try { await p.WaitForExitAsync(cts.Token); }
        catch (OperationCanceledException) { try { p.Kill(true); } catch { } throw new Exception(ct.IsCancellationRequested ? "Annulé." : "Délai dépassé."); }
        return new ExecResult(p.ExitCode, await o, await er);
    }
}
