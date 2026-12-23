namespace CamraClient.Tests;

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
