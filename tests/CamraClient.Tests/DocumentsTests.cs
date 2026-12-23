using System.Text.Json.Nodes;
using Xunit;

namespace CamraClient.Tests;

/// <summary>create_document and analyze_data: which files they may touch, and what comes back from the page.</summary>
[Collection("documents")]
public class DocumentsTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("camra-docs").FullName;
    readonly Session _s;
    JsonObject? _job;

    public DocumentsTests() => _s = new Session { Id = "docs-" + Guid.NewGuid().ToString("N"), Cwd = _dir, Mode = "agent" };
    public void Dispose() { Documents.Emit = null; Directory.Delete(_dir, true); }

    // the page: answers each job
    void Page(Func<JsonObject, JsonObject> answer) => Documents.Emit = (ev, d) =>
    {
        Assert.Equal("docs.job", ev);
        _job = (JsonObject)d!.DeepClone();
        Assert.True(Documents.Answer(_job["id"]!.ToString(), answer(_job)));
    };
    Task<string> Run(string tool, JsonObject args, string? jail = null) => Tools.Execute(tool, args, _s, CancellationToken.None, jail);

    [Fact]
    public async Task A_document_is_written_and_can_be_undone()
    {
        Page(_ => new JsonObject { ["data"] = Convert.ToBase64String([1, 2, 3]), ["errors"] = new JsonArray("La colonne « Pays » n'existe pas") });
        var r = await Run(Documents.Create, new JsonObject { ["path"] = "sub/Rapport.docx", ["content"] = "# Titre" });
        var file = Path.Combine(_dir, "sub", "Rapport.docx");
        Assert.StartsWith("Créé : " + file, r);
        Assert.Contains("Pays", r);                         // the model can fix its chart
        Assert.Equal([1, 2, 3], File.ReadAllBytes(file));
        Assert.Equal(("docx", "Rapport"), (_job!["type"]!.ToString(), _job["title"]!.ToString()));
        Assert.Single(Changes.List(_s.Id));
    }

    [Fact]
    public async Task Only_documents_with_a_content_inside_the_allowed_folder()
    {
        Page(_ => new JsonObject { ["data"] = "AQID" });
        Assert.StartsWith("Erreur", await Run(Documents.Create, new JsonObject { ["path"] = "a.exe", ["content"] = "x" }));
        Assert.StartsWith("Erreur", await Run(Documents.Create, new JsonObject { ["path"] = "a.docx", ["content"] = " " }));
        Assert.StartsWith("Refusé", await Run(Documents.Create, new JsonObject { ["path"] = "../a.docx", ["content"] = "x" }, _dir));
        Assert.Null(_job);
        Assert.Contains(Documents.Create, Tools.NeedsApproval);
        _s.Mode = "plan";
        Assert.StartsWith("Refusé", await Run(Documents.Create, new JsonObject { ["path"] = "a.docx", ["content"] = "x" }));
    }

    [Fact]
    public async Task A_failure_of_the_page_writes_nothing()
    {
        Page(_ => new JsonObject { ["error"] = "Ce document est vide." });
        Assert.Equal("Erreur : Ce document est vide.", await Run(Documents.Create, new JsonObject { ["path"] = "a.pdf", ["content"] = "x" }));
        Assert.Empty(Directory.GetFiles(_dir));
    }

    [Fact]
    public async Task A_spreadsheet_is_given_to_the_page_with_the_queries()
    {
        File.WriteAllText(Path.Combine(_dir, "v.csv"), "a,b\n1,2");
        Page(_ => new JsonObject { ["text"] = "somme 1" });
        Assert.Equal("somme 1", await Run(Documents.Analyze, new JsonObject { ["path"] = "v.csv", ["queries"] = new JsonArray(new JsonObject { ["y"] = "sum(a)" }) }));
        Assert.Equal("a,b\n1,2", System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(_job!["data"]!.ToString())));
        Assert.Equal("sum(a)", _job["queries"]![0]!["y"]!.ToString());
        Assert.StartsWith("Erreur", await Run(Documents.Analyze, new JsonObject { ["path"] = "secret.txt" }));
        Assert.False(Tools.RequiresApproval(Documents.Analyze));
    }

    [Fact]
    public void A_chart_only_reads_the_tables_of_the_folder()
    {
        File.WriteAllText(Path.Combine(_dir, "v.csv"), "a");
        File.WriteAllText(Path.Combine(_dir, "notes.txt"), "a");
        var outside = Path.Combine(Path.GetTempPath(), "camra-" + Guid.NewGuid().ToString("N") + ".csv");
        File.WriteAllText(outside, "a");
        try
        {
            Assert.NotNull(Documents.Read("v.csv", "", _s));
            Assert.Null(Documents.Read("notes.txt", "", _s));
            Assert.Null(Documents.Read(outside, "", _s));
            Assert.Null(Documents.Read("../" + Path.GetFileName(outside), "", _s));
            Assert.Null(Documents.Read("v.csv", "unknown job", _s));
            Assert.Null(Documents.Read("v.csv", "", null));
        }
        finally { File.Delete(outside); }
    }

    [Theory]
    [InlineData("Rapport.docx", ".docx")]
    [InlineData("Ventes.PNG", ".png")]
    [InlineData("x.exe", null)]
    [InlineData("x.docx.bat", null)]
    public void Only_documents_and_pictures_are_saved_from_the_page(string name, string? ext) => Assert.Equal(ext, Documents.Kind(name)?.Ext);

    [Fact]
    public void The_fonts_of_the_pdf_are_in_the_app()
    {
        using var font = Resources.Open("fonts/doc/doc-sans-regular.ttf");
        Assert.NotNull(font);
        Assert.Contains("type docx, xlsx, pptx ou pdf", Agent.ArtifactPrompt);
        Assert.Contains("```chart\n{\"type\":\"bar\"", Agent.ArtifactPrompt);
    }
}
