using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace CamraClient.Tests;

/// <summary>The start-up auto-update swaps the exe in place: these tests run it against a local HTTP server and a fake exe.</summary>
public class LauncherTests : IDisposable
{
    readonly string _dir = Path.Combine(TestSetup.DataDir, "launcher-" + Guid.NewGuid().ToString("N")[..6]);
    readonly HttpListener _http = new();
    readonly string _base;
    readonly Dictionary<string, byte[]> _files = new();

    public LauncherTests()
    {
        Directory.CreateDirectory(_dir);
        var l = new TcpListener(IPAddress.Loopback, 0); l.Start();
        var port = ((IPEndPoint)l.LocalEndpoint).Port; l.Stop();
        _base = $"http://127.0.0.1:{port}/";
        _http.Prefixes.Add(_base);
        _http.Start();
        _ = Task.Run(async () =>
        {
            while (_http.IsListening)
            {
                HttpListenerContext ctx;
                try { ctx = await _http.GetContextAsync(); } catch { return; }
                var path = ctx.Request.Url!.AbsolutePath.TrimStart('/');
                if (_files.TryGetValue(path, out var body)) { ctx.Response.ContentLength64 = body.Length; await ctx.Response.OutputStream.WriteAsync(body); }
                else ctx.Response.StatusCode = 404;
                ctx.Response.Close();
            }
        });
    }

    public void Dispose() { try { _http.Stop(); } catch { } }

    static string Sha(byte[] b) => Convert.ToHexString(SHA256.HashData(b)).ToLowerInvariant();

    string FakeExe(string content)
    {
        var exe = Path.Combine(_dir, "CamraClient.exe");
        File.WriteAllText(exe, content);
        return exe;
    }

    JsonObject Info(string sha, params string[] urls) => new()
    {
        ["url"] = _base + urls[0],
        ["mirrors"] = new JsonArray(urls.Skip(1).Select(u => (JsonNode?)JsonValue.Create(_base + u)).ToArray()),
        ["sha256"] = sha,
    };

    [Theory]
    [InlineData("0.6.2", "0.6.1", true)]
    [InlineData("0.7.0", "0.6.10", true)]
    [InlineData("0.6.1", "0.6.1", false)]
    [InlineData("0.6.0", "0.6.1", false)]
    [InlineData("pas-une-version", "0.6.1", false)]
    public void Only_strictly_newer_versions_are_installed(string latest, string current, bool expected) =>
        Assert.Equal(expected, Updater.IsNewer(latest, current));

    [Fact]
    public async Task Apply_replaces_the_exe_and_keeps_the_old_one_aside()
    {
        var exe = FakeExe("v1");
        var v2 = "v2 content"u8.ToArray();
        _files["CamraClient-0.7.0.exe"] = v2;
        double last = 0;
        await Updater.Apply(Info(Sha(v2), "CamraClient-0.7.0.exe"), p => last = p, CancellationToken.None, exe);
        Assert.Equal(v2, File.ReadAllBytes(exe));
        Assert.Equal("v1", File.ReadAllText(Path.Combine(_dir, "CamraClient.old.exe")));
        Assert.False(File.Exists(Path.Combine(_dir, "CamraClient.new.exe")));
        Assert.Equal(1.0, last);
    }

    [Fact]
    public async Task Apply_uses_the_mirror_when_camra_fr_fails()
    {
        var exe = FakeExe("v1");
        var v2 = "from github"u8.ToArray();
        _files["mirror.exe"] = v2;
        await Updater.Apply(Info(Sha(v2), "missing.exe", "mirror.exe"), null, CancellationToken.None, exe);
        Assert.Equal(v2, File.ReadAllBytes(exe));
    }

    [Fact]
    public async Task Bad_checksum_leaves_the_current_exe_untouched()
    {
        var exe = FakeExe("v1");
        _files["tampered.exe"] = "evil"u8.ToArray();
        await Assert.ThrowsAnyAsync<Exception>(() => Updater.Apply(Info(Sha("expected"u8.ToArray()), "tampered.exe"), null, CancellationToken.None, exe));
        Assert.Equal("v1", File.ReadAllText(exe));
        Assert.False(File.Exists(Path.Combine(_dir, "CamraClient.new.exe")));
    }

    [Theory]
    [InlineData("")]
    [InlineData("ab")]
    public async Task Missing_checksum_is_refused(string sha)
    {
        var exe = FakeExe("v1");
        _files["unchecked.exe"] = "v2"u8.ToArray();
        await Assert.ThrowsAnyAsync<Exception>(() => Updater.Apply(Info(sha, "unchecked.exe"), null, CancellationToken.None, exe));
        Assert.Equal("v1", File.ReadAllText(exe));
    }

    [Fact]
    public async Task Cancel_leaves_the_current_exe_untouched()
    {
        var exe = FakeExe("v1");
        var v2 = new byte[1 << 20];
        _files["big.exe"] = v2;
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Updater.Apply(Info(Sha(v2), "big.exe"), null, cts.Token, exe));
        Assert.Equal("v1", File.ReadAllText(exe));
    }

    [Fact]
    public async Task Check_reads_the_manifest_and_compares_with_the_running_version()
    {
        _files["version.json"] = System.Text.Encoding.UTF8.GetBytes("""{ "version": "99.0.0", "url": "https://camra.fr/download/x.exe", "sha256": "ab", "notes": "Corrections", "notes_en": "Fixes" }""");
        Environment.SetEnvironmentVariable("CAMRA_UPDATE_URL", _base + "version.json");
        try
        {
            var info = await Updater.Check(TimeSpan.FromSeconds(5), CancellationToken.None);
            Assert.True(info["available"]!.GetValue<bool>());
            Assert.Equal("99.0.0", info["latest"]!.ToString());
            Assert.Equal("Fixes", info["notes_en"]!.ToString());
        }
        finally { Environment.SetEnvironmentVariable("CAMRA_UPDATE_URL", null); }
    }

    /// <summary>What the old process uses after the swap (restart, crash report) must be loaded before it.</summary>
    [Fact]
    public void Everything_the_restart_needs_is_loaded_before_the_swap()
    {
        var seen = new HashSet<string>();
        Updater.LoadAll(typeof(Updater).Assembly, seen);
        Assert.Contains("System.Diagnostics.Process", seen);
        Assert.Contains("System.Text.RegularExpressions", seen);
        Assert.Contains("System.Threading", seen); // only reached through another assembly
    }
}
