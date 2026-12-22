using Xunit;

namespace CamraClient.Tests;

public class ArtifactsTests
{
    const string Origin = "https://app.camra.local/";

    [Theory]
    [InlineData("https://app.camra.local/artifact.html", true)]
    [InlineData("https://app.camra.local/artifact.html#top", true)]
    [InlineData("https://app.camra.local/index.html", false)]
    [InlineData("https://app.camra.local/artifact.html.evil", false)]
    [InlineData("https://example.com/?q=secret", false)]
    [InlineData("https://example.com/artifact.html", false)]
    [InlineData("data:text/html,x", false)]
    public void The_frame_only_loads_its_own_page(string uri, bool ok) => Assert.Equal(ok, Artifacts.MayLoad(uri, Origin));

    [Theory]
    [InlineData("minuteur.html", "minuteur.html")]
    [InlineData("logo.svg", "logo.svg")]
    [InlineData("setup.exe", "setup.html")]
    [InlineData("..\\..\\x.bat", "x.html")]
    [InlineData("", "artifact.html")]
    public void Saved_files_are_pages_or_drawings(string name, string expected)
    {
        Assert.Equal(expected, Artifacts.FileName(name));
    }

    [Fact]
    public void The_prompt_shows_the_format_the_page_reads() =>
        Assert.Contains("```artifact type=html id=", Agent.ArtifactPrompt);
}
