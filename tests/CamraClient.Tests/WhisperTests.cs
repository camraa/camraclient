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

    [Fact]
    public void Unknown_model_falls_back_to_small() =>
        Assert.Equal("small", LocalWhisper.Find("nope").Id);

    [Fact]
    public void Native_dlls_are_embedded()
    {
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
