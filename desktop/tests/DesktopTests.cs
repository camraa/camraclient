using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using CamraClient;

namespace CamraClient.Tests;

/// <summary>What only exists on macOS and Linux (desktop/).</summary>
[Collection("whisper")]
public class DesktopTests
{
    static string Temp() => Directory.CreateTempSubdirectory("camra-desktop-").FullName;

    [Fact]
    public void Secrets_come_back_and_a_changed_byte_is_refused()
    {
        var secret = "sk-é-123"u8.ToArray();
        var sealed_ = ProtectedData.Protect(secret, null, DataProtectionScope.CurrentUser);
        Assert.Equal(secret, ProtectedData.Unprotect(sealed_, null, DataProtectionScope.CurrentUser));
        Assert.DoesNotContain("123", Encoding.Latin1.GetString(sealed_));
        sealed_[^1] ^= 1;
        Assert.ThrowsAny<CryptographicException>(() => ProtectedData.Unprotect(sealed_, null, DataProtectionScope.CurrentUser));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(Path.Combine(Store.Instance.DataDir, "key")));
    }

    [Fact]
    public async Task Commands_run_in_the_shell_of_the_system()
    {
        var r = await Tools.Run("echo \"é $((1+2))\" && pwd", Path.GetTempPath(), 20, CancellationToken.None);
        Assert.StartsWith("é 3\n", r);
        Assert.Contains("[code de sortie 0]", r);
        Assert.DoesNotContain("PowerShell", Tools.Definitions().ToJsonString());
    }

    [Fact]
    public async Task Stopping_a_command_also_stops_what_it_started()
    {
        var mark = "31." + Random.Shared.Next(1000, 9999);
        await Tools.Run($"sleep {mark} | cat", Path.GetTempPath(), 1, CancellationToken.None);
        Assert.DoesNotContain("sleep " + mark, await Tools.Run("ps -Ao args | grep '^sleep'", Path.GetTempPath(), 20, CancellationToken.None));
    }

    [Theory]
    [InlineData("env python")]
    [InlineData("xargs rm")]
    [InlineData("find src")]
    [InlineData("zsh script")]
    public void No_always_allow_prefix_for_programs_that_run_others(string command) =>
        Assert.DoesNotContain(Permissions.Suggest(command + " x"), r => r.EndsWith(" *"));

    [Fact]
    public void Variables_are_kept_in_a_private_file_and_removed_without_a_trace()
    {
        var home = Temp();
        var rc = Path.Combine(home, OperatingSystem.IsMacOS() ? ".zshrc" : ".bashrc");
        File.WriteAllText(rc, "alias ll='ls -l'"); // no line break at the end
        ShellEnv.Set(home, "OPENAI_API_KEY", "it's $HOME");
        ShellEnv.Set(home, "CAMRA_API_KEY", "b");
        Assert.Equal("it's $HOME", ShellEnv.Get(home, "OPENAI_API_KEY"));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(ShellEnv.FilePath(home)));
        Assert.Single(File.ReadAllLines(rc), l => l.Contains("# CAMRA"));
        Assert.StartsWith("alias ll='ls -l'\n", File.ReadAllText(rc));
        ShellEnv.Set(home, "OPENAI_API_KEY", null);
        ShellEnv.Set(home, "CAMRA_API_KEY", null);
        Assert.Equal("alias ll='ls -l'\n", File.ReadAllText(rc));
    }

    [Fact]
    public async Task The_shell_really_reads_the_variables()
    {
        var home = Temp();
        ShellEnv.Set(home, "CAMRA_TEST_VAR", "it's $HOME");
        var r = await Tools.Run($". '{ShellEnv.FilePath(home)}'; printenv CAMRA_TEST_VAR", home, 20, CancellationToken.None);
        Assert.StartsWith("it's $HOME\n", r);
    }

    [Theory]
    [InlineData("hello\n__camra__\nA=1\nPATH=/a:/b c\n__camra__\n", "/a:/b c")]
    [InlineData("no marks PATH=/a", null)]
    public void The_path_of_the_user_shell_is_found(string output, string? expected) => Assert.Equal(expected, Platform.UserPath(output));

    [Fact]
    public void A_manifest_without_this_system_offers_no_update()
    {
        var m = JsonNode.Parse("""{"version":"99.0.0","url":"https://x/CamraClient.exe","sha256":"ab","platforms":{"linux-x64":{"url":"https://x/l.tar.gz","sha256":"cd"}}}""")!.AsObject();
        Assert.Equal("99.0.0", Updater.ForSystem(m, null)["version"]!.ToString());
        Assert.Equal("https://x/l.tar.gz", Updater.ForSystem(m, "linux-x64")["url"]!.ToString());
        var mac = Updater.ForSystem(m, "osx-arm64");
        Assert.Null(mac["url"]);
        Assert.False(Updater.IsNewer(mac["version"]!.ToString(), Bridge.Version));
    }

    [Fact]
    public async Task An_update_replaces_the_folder_and_a_bad_file_changes_nothing()
    {
        var dir = Temp();
        var root = Path.Combine(dir, "camra");
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, "CamraClient"), "v1");
        var next = Path.Combine(dir, "build", "camra");
        Directory.CreateDirectory(next);
        File.WriteAllText(Path.Combine(next, "CamraClient"), "v2");
        File.SetUnixFileMode(Path.Combine(next, "CamraClient"), (UnixFileMode)0b111_101_101);
        var archive = Path.Combine(dir, "a.tar.gz");
        await using (var gz = new GZipStream(File.Create(archive), CompressionLevel.Fastest)) await TarFile.CreateFromDirectoryAsync(Path.Combine(dir, "build"), gz, false);
        var bytes = File.ReadAllBytes(archive);
        using var server = new System.Net.HttpListener();
        var port = Random.Shared.Next(20000, 60000);
        server.Prefixes.Add($"http://127.0.0.1:{port}/");
        server.Start();
        _ = Task.Run(async () => { while (true) { var c = await server.GetContextAsync(); await c.Response.OutputStream.WriteAsync(bytes); c.Response.Close(); } });
        JsonObject Info(string sha) => new() { ["url"] = $"http://127.0.0.1:{port}/a.tar.gz", ["sha256"] = sha };

        await Assert.ThrowsAnyAsync<Exception>(() => AppFolder.Update(Info(new string('0', 64)), null, CancellationToken.None, root));
        Assert.Equal("v1", File.ReadAllText(Path.Combine(root, "CamraClient")));
        Assert.False(Directory.Exists(root + ".new"));

        await AppFolder.Update(Info(Convert.ToHexString(SHA256.HashData(bytes))), null, CancellationToken.None, root);
        Assert.Equal("v2", File.ReadAllText(Path.Combine(root, "CamraClient")));
        Assert.True(File.GetUnixFileMode(Path.Combine(root, "CamraClient")).HasFlag(UnixFileMode.UserExecute));
        Assert.Equal("v1", File.ReadAllText(Path.Combine(root + ".old", "CamraClient")));
    }

    [Fact]
    public void Menu_entry_and_login_item_quote_the_path()
    {
        Assert.Contains("Exec=\"/a b/50%%/\\\\$x\" --hidden\n", Installer.DesktopEntry("/a b/50%/$x", " --hidden"));
        Assert.Contains("<string>/a &amp; b</string>", Installer.LaunchAgent("/a & b"));
    }

    /// <summary>Real dictation (CAMRA_WHISPER_E2E=1): needs the network, and espeak-ng on Linux.</summary>
    [Fact]
    public async Task Whisper_hears_a_sentence()
    {
        if (Environment.GetEnvironmentVariable("CAMRA_WHISPER_E2E") != "1") return;
        var wav = Path.Combine(Temp(), "v.wav");
        var make = OperatingSystem.IsMacOS()
            ? $"say -o '{wav}' --file-format=WAVE --data-format=LEI16@16000 'The quick brown fox jumps over the lazy dog.'"
            : $"espeak-ng -v en-us -s 140 -w '{wav}.22k' 'The quick brown fox jumps over the lazy dog.' && ffmpeg -loglevel error -i '{wav}.22k' -ar 16000 -ac 1 '{wav}'";
        Assert.Contains("[code de sortie 0]", await Tools.Run(make, "/", 60, CancellationToken.None));
        var text = await LocalWhisper.Transcribe(File.ReadAllBytes(wav), "en", "base", null, CancellationToken.None);
        Assert.Contains("fox", text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Dialog_filters_are_converted()
    {
        var f = MainForm.Filters("Images|*.png;*.jpg|Tout|*.*");
        Assert.Equal(["png", "jpg"], f[0].Item2);
        Assert.Equal("Tout", f[1].Item1);
        Assert.Equal(["*"], f[1].Item2);
        Assert.Empty(MainForm.Filters(""));
    }
}
