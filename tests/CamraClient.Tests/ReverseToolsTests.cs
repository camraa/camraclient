using System.Net;
using System.Security.Cryptography;

namespace CamraClient.Tests;

/// <summary>The other reverse-engineering programs: found, handed to REA, switched off one by one, downloaded as expected or not at all.</summary>
[Collection("settings")]
public class ReverseToolsTests : IDisposable
{
    static Settings St => Store.Instance.Settings;
    readonly string _dir = Directory.CreateDirectory(Path.Combine(TestSetup.DataDir, "rt-" + Guid.NewGuid().ToString("N")[..6])).FullName;
    readonly string? _path = Environment.GetEnvironmentVariable("PATH");
    public void Dispose() { St.ReverseOff = new() { "frida" }; Environment.SetEnvironmentVariable("PATH", _path); }

    string Fake(string name)
    {
        var f = Path.Combine(_dir, name + (OperatingSystem.IsWindows() ? ".exe" : ""));
        File.WriteAllText(f, "");
        Environment.SetEnvironmentVariable("PATH", _dir + Path.PathSeparator + _path);
        return f;
    }

    [Fact]
    public void Frida_is_off_until_the_user_chooses_it() => Assert.Equal(["frida"], new Settings().ReverseOff);

    [Fact]
    public void A_switched_off_program_takes_its_tools_away_from_the_agent()
    {
        St.ReverseOff = new() { "adb", "frida" };
        Assert.Equal("adb", ReverseTools.OffFor("mcp__rea__list_adb_devices")!.Id);
        Assert.Equal("frida", ReverseTools.OffFor("mcp__rea__instrument_with_frida")!.Id);
        Assert.Null(ReverseTools.OffFor("mcp__rea__execute_rizin_command"));
        Assert.Null(ReverseTools.OffFor("mcp__rea__open_binary"));
        Assert.Null(ReverseTools.OffFor("mcp__other__adb"));
    }

    [Fact]
    public void Programs_found_go_to_rea_and_the_users_own_paths_stay()
    {
        St.ReverseOff = new();
        var adb = Fake("adb");
        var env = new Dictionary<string, string>();
        Assert.True(ReverseTools.Wire(env));
        Assert.Equal(adb, env["REA_ADB_PATH"]);
        Assert.False(ReverseTools.Wire(env)); // nothing new: REA is not restarted

        var mine = Path.Combine(_dir, "my-adb");
        File.WriteAllText(mine, "");
        env["REA_ADB_PATH"] = mine;
        ReverseTools.Wire(env);
        Assert.Equal(mine, env["REA_ADB_PATH"]);

        St.ReverseOff = new() { "adb" };
        var none = new Dictionary<string, string>();
        ReverseTools.Wire(none);
        Assert.False(none.ContainsKey("REA_ADB_PATH"));
    }

    [Fact]
    public void Jadx_needs_a_full_and_recent_jdk()
    {
        string Home(string name, string version, bool compiler)
        {
            var h = Path.Combine(_dir, name);
            Directory.CreateDirectory(Path.Combine(h, "bin"));
            File.WriteAllText(Path.Combine(h, "release"), $"IMPLEMENTOR=\"x\"\nJAVA_VERSION=\"{version}\"\n");
            if (compiler) File.WriteAllText(Path.Combine(h, "bin", OperatingSystem.IsWindows() ? "javac.exe" : "javac"), "");
            return h;
        }
        Assert.True(ReverseTools.IsJdk(Home("a", "21.0.4", true)));
        Assert.False(ReverseTools.IsJdk(Home("b", "21.0.4", false)));
        Assert.False(ReverseTools.IsJdk(Home("c", "1.8.0_402", true)));
        Assert.False(ReverseTools.IsJdk(Path.Combine(_dir, "none")));
    }

    [Fact]
    public async Task A_download_that_is_not_the_expected_file_is_thrown_away()
    {
        var body = "contenu"u8.ToArray();
        var sha = Convert.ToHexString(SHA256.HashData(body));
        using var l = new HttpListener();
        var port = Random.Shared.Next(20000, 60000);
        l.Prefixes.Add($"http://127.0.0.1:{port}/");
        l.Start();
        _ = Task.Run(async () => { while (l.IsListening) { var c = await l.GetContextAsync(); await c.Response.OutputStream.WriteAsync(body); c.Response.Close(); } });
        var f = Path.Combine(_dir, "tool.jar");
        await Assert.ThrowsAnyAsync<Exception>(() => ReverseTools.Download($"http://127.0.0.1:{port}/", new string('0', 64), f, CancellationToken.None));
        Assert.Empty(Directory.GetFiles(_dir));
        await ReverseTools.Download($"http://127.0.0.1:{port}/", sha, f, CancellationToken.None);
        Assert.Equal(body, File.ReadAllBytes(f));
    }

    /// <summary>The real downloads, checked against the fixed SHA-256. CAMRA_FRIDA_E2E=1 (set in CI).</summary>
    [Fact]
    public async Task Installs_the_real_ILSpy_and_JADX()
    {
        if (Environment.GetEnvironmentVariable("CAMRA_FRIDA_E2E") != "1") return;
        var home = Environment.GetEnvironmentVariable("CAMRA_REA_HOME");
        Environment.SetEnvironmentVariable("CAMRA_REA_HOME", _dir);
        try
        {
            await ReverseTools.Install("jadx", CancellationToken.None);
            Assert.True(File.Exists(ReverseTools.JadxJar));
            if (ReverseTools.IlspyBuild == null) return; // nothing ready-made for this system
            await ReverseTools.Install("ilspy", CancellationToken.None);
            using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(ReverseTools.IlspyExe, "--version") { RedirectStandardOutput = true })!;
            Assert.Contains(ReverseTools.IlspyVersion, await p.StandardOutput.ReadToEndAsync());
        }
        finally { Environment.SetEnvironmentVariable("CAMRA_REA_HOME", home); }
    }
}
