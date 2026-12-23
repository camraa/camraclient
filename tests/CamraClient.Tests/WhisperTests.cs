namespace CamraClient.Tests;

[Collection("whisper")] // CAMRA_WHISPER_URL is shared
public class WhisperTests
{
    [Theory]
    [InlineData(" Bonjour, ceci est un test. ", "Bonjour, ceci est un test.")]
    [InlineData("[BLANK_AUDIO]", "")]
    [InlineData(" Sous-titres réalisés par la communauté d'Amara.org", "")]
    [InlineData("Merci d'avoir regardé !", "")]
    [InlineData("(Musique)", "")]
    [InlineData("Ouvre le fichier   main.cs\n et corrige le bug", "Ouvre le fichier main.cs et corrige le bug")]
    public void Clean_removes_whisper_artifacts(string raw, string expected) =>
        Assert.Equal(expected, LocalWhisper.Clean(raw));

    [Theory]
    [InlineData(0.5, 384)]    // never below 384 frames
    [InlineData(5, 384)]
    [InlineData(10, 640)]     // (10 + 2) s * 50 frames/s = 600, rounded up to a multiple of 64
    [InlineData(28, 1500)]    // never above the full 30 s window
    public void Live_preview_uses_a_smaller_audio_context(double seconds, int expected) =>
        Assert.Equal(expected, LocalWhisper.PartialAudioContext(seconds));

    [Fact]
    public void Wav_length_is_read_from_the_header()
    {
        var wav = new byte[44 + 16000 * 2 * 3]; // 3 s of 16 kHz mono 16-bit
        BitConverter.GetBytes((short)1).CopyTo(wav, 22);
        BitConverter.GetBytes(16000).CopyTo(wav, 24);
        Assert.Equal(3, LocalWhisper.WavSeconds(wav), 3);
        Assert.Equal(0, LocalWhisper.WavSeconds(new byte[10]));
    }

    [Fact]
    public void Unknown_model_falls_back_to_small() =>
        Assert.Equal("small", LocalWhisper.Find("nope").Id);

    [Fact]
    public void Native_dlls_are_embedded()
    {
        if (!OperatingSystem.IsWindows()) return; // next to the program on macOS and Linux (desktop/)
        var names = typeof(LocalWhisper).Assembly.GetManifestResourceNames();
        Assert.Contains("whisper/whisper.dll", names);
        Assert.Contains("whisper/ggml-cpu-whisper.dll", names);
    }

    [Fact]
    public async Task A_cut_or_a_passing_server_error_does_not_stop_the_download()
    {
        var probe = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        probe.Start();
        var url = $"http://127.0.0.1:{((System.Net.IPEndPoint)probe.LocalEndpoint).Port}/";
        probe.Stop();
        using var http = new System.Net.HttpListener();
        http.Prefixes.Add(url);
        http.Start();
        var calls = 0;
        _ = Task.Run(async () =>
        {
            while (true)
            {
                System.Net.HttpListenerContext c;
                try { c = await http.GetContextAsync(); } catch { return; }
                if (++calls == 1) { c.Response.ContentLength64 = 5000; c.Response.OutputStream.Write(new byte[10]); c.Response.Abort(); continue; } // cut
                c.Response.StatusCode = calls == 2 ? 504 : 404;
                c.Response.Close();
            }
        });
        var old = Environment.GetEnvironmentVariable("CAMRA_WHISPER_URL");
        Environment.SetEnvironmentVariable("CAMRA_WHISPER_URL", url);
        try
        {
            var ex = await Assert.ThrowsAsync<Exception>(() => LocalWhisper.EnsureModel("turbo", null, CancellationToken.None));
            Assert.Contains("404", ex.Message);
            Assert.Equal(3, calls);
        }
        finally { Environment.SetEnvironmentVariable("CAMRA_WHISPER_URL", old); http.Stop(); }
    }
}

public class UpdaterTests
{
    [Fact]
    public void Download_urls_put_camra_first_then_mirrors_without_duplicates()
    {
        var info = (System.Text.Json.Nodes.JsonObject)System.Text.Json.Nodes.JsonNode.Parse("""
            { "url": "https://camra.fr/download/CamraClient-0.6.0.exe",
              "mirrors": ["https://github.com/camraa/camraclient/releases/download/v0.6.0/CamraClient.exe", "https://camra.fr/download/CamraClient-0.6.0.exe", 3] }
            """)!;
        Assert.Equal(new[] { "https://camra.fr/download/CamraClient-0.6.0.exe", "https://github.com/camraa/camraclient/releases/download/v0.6.0/CamraClient.exe" },
            Updater.DownloadUrls(info));
    }
}
