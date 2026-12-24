using System.Text.Json.Nodes;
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

    static JsonObject Msg(string role, string text) => new() { ["role"] = role, ["content"] = text };
    static JsonObject Doc(string code, string id = "Doc") => new() { ["type"] = "docx", ["id"] = id, ["title"] = "Mon \"doc\"", ["code"] = code };

    [Fact]
    public void Artifacts_are_read_like_the_page_does()
    {
        var all = Artifacts.Parse("Voici :\n```artifact type=html id=Jeu title=\"Le jeu\"\n<p>\n```\npuis\n```js\nartifact\n```\n~~~artifact type=docx id=d title='Doc'\n# Titre\n~~~chart\n{}\n~~~\nfin\n~~~\n```artifact\nà moitié");
        Assert.Equal(["html jeu Le jeu <p>", "docx d Doc # Titre\n~~~chart\n{}\n~~~\nfin", "html artifact Artifact à moitié"], all.Select(a => $"{a.Type} {a.Id} {a.Title} {a.Code}"));
        Assert.Empty(Artifacts.Parse("pas d'artifact ici"));
    }

    [Fact]
    public void A_version_edited_by_hand_is_a_message_of_the_user()
    {
        Assert.Equal("[Modifié à la main]\n````artifact type=docx id=\"doc\" title=\"Mon doc\"\na\n```\nb\n```\n````", Artifacts.Manual(Doc("a\n```\nb\n```")));
        Assert.Null(Artifacts.Manual(new JsonObject { ["type"] = "../x", ["id"] = "a", ["code"] = "" }));
        Assert.Null(Artifacts.Manual(Doc(new string('a', 500_001))));

        var s = new Session();
        s.Messages.Add(Msg("user", "Écris un doc"));
        s.Messages.Add(Msg("assistant", "```artifact type=docx id=doc\nun\n```"));
        Assert.Equal(2, Artifacts.Edit(s, Doc("deux"))["index"]!.GetValue<int>());
        Assert.Equal(2, Artifacts.Edit(s, Doc("trois"))["index"]!.GetValue<int>());        // takes the place of the one before
        Assert.Equal(3, Artifacts.Edit(s, Doc("autre", "b"))["index"]!.GetValue<int>());   // another document
        Assert.True(Artifacts.IsManual(s.Messages[2]));
        Assert.False(Artifacts.IsManual(s.Messages[0]));
        s.SummaryUpTo = 4;
        Artifacts.Edit(s, Doc("quatre", "b"));
        Assert.Equal(5, s.Messages.Count);                                                  // the last one is in a summary: it stays
        Assert.Contains("quatre", Agent.BuildMessages(s, "x").ToJsonString());
    }

    [Fact]
    public void An_artifact_can_only_send_a_question()
    {
        var q = Artifacts.Question("gpt-5", "Réponds en JSON", new JsonArray(Msg("user", "Salut")))!;
        Assert.Equal("camra-gpt", q["model"]!.ToString());
        Assert.Null(q["tools"]);
        Assert.EndsWith("Réponds en JSON", q["messages"]![0]!["content"]!.ToString());
        Assert.Null(Artifacts.Question("camra-gpt", "", new JsonArray()));
        Assert.Null(Artifacts.Question("camra-gpt", "", new JsonArray(Msg("system", "x"), Msg("user", "y"))));
        Assert.Null(Artifacts.Question("camra-gpt", "", new JsonArray(Msg("assistant", "x"))));
        Assert.Null(Artifacts.Question("camra-gpt", "", new JsonArray(Msg("user", new string('a', 60_001)))));
    }

    [Fact]
    public void The_library_lists_artifacts_files_and_images()
    {
        var s = Store.Instance.CreateSession("");
        s.Title = "Compta zorglub";
        var photo = Msg("user", "");
        photo["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = "Regarde" }, new JsonObject { ["type"] = "image_url", ["image_url"] = new JsonObject { ["url"] = "data:image/png;base64,AAAA" } });
        foreach (var m in new[] { Msg("user", "Lis\n\nFichier joint : C:\\x\\Été.csv\n```\na,b\n```"), Msg("assistant", "```artifact type=docx id=doc title=Bilan\nun\n```"), photo }) s.Messages.Add(m);
        Artifacts.Edit(s, Doc("deux"));
        Store.Instance.SaveSession(s);

        var project = new JsonArray(new JsonObject { ["k"] = "file", ["name"] = "zorglub.md", ["title"] = "Projet", ["space"] = "abc", ["at"] = 5 });
        var all = Items.List("", "zorglub", 0, project)["items"]!.AsArray();
        Assert.Equal(["art", "file", "file", "img"], all.Select(x => x!["k"]!.ToString()).Order());
        var art = all.First(x => x!["k"]!.ToString() == "art")!;
        Assert.Equal((3, 2, s.Id), (art["i"]!.GetValue<int>(), art["v"]!.GetValue<int>(), art["conversation"]!.ToString()));
        Assert.Equal("abc", all[^1]!["space"]!.ToString());                                  // the oldest
        Assert.Single(Items.List("file", "ete zorglub", 0)["items"]!.AsArray());
        Assert.Empty(Items.List("", "zorglub", 60)["items"]!.AsArray());

        Assert.Equal("Été.csv a,b", $"{Items.Get(s.Id, 0, "file", 0)["name"]} {Items.Get(s.Id, 0, "file", 0)["text"]}");
        Assert.StartsWith("data:image/png", Items.Get(s.Id, 2, "img", 0)["url"]!.ToString());
        Assert.Throws<Exception>(() => Items.Get(s.Id, 1, "file", 0));
        Assert.Throws<Exception>(() => Items.Get("../settings", 0, "file", 0));
        Store.Instance.DeleteSession(s.Id);
        Assert.Empty(Items.List("", "zorglub", 0)["items"]!.AsArray());
    }

    [Theory]
    [InlineData("/api/library", true)]
    [InlineData("/api/library/item?space=a1b2c3&file=12", true)]
    [InlineData("/api/library/item?space=a&file=12&x=1", false)]
    [InlineData("/api/library/../keys", false)]
    public void Only_the_paths_of_the_library_are_reachable(string path, bool ok) => Assert.Equal(ok, SiteClient.IsLibraryPath(path));
}
