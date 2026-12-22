using System.IO.Compression;
using System.Text;

namespace CamraClient.Tests;

public class DocTextTests
{
    static byte[] Zip(params (string name, string xml)[] parts)
    {
        using var ms = new MemoryStream();
        using (var z = new ZipArchive(ms, ZipArchiveMode.Create, true))
            foreach (var (name, xml) in parts) { using var w = new StreamWriter(z.CreateEntry(name).Open(), new UTF8Encoding(false)); w.Write(xml); }
        return ms.ToArray();
    }

    const string W = "xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"";
    const string R = "xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"";

    [Fact]
    public void Word_paragraphs_tabs_tables_and_no_deleted_text()
    {
        var d = Zip(("word/document.xml", $"<w:document {W}><w:body><w:p><w:pPr><w:tabs><w:tab/></w:tabs></w:pPr><w:r><w:t>Été</w:t><w:tab/><w:t>chaud</w:t></w:r></w:p>" +
            "<w:p><w:del><w:r><w:delText>non</w:delText></w:r></w:del><w:ins><w:r><w:t>oui</w:t></w:r></w:ins></w:p>" +
            "<w:tbl><w:tr><w:tc><w:p><w:r><w:t>A</w:t></w:r></w:p></w:tc><w:tc><w:p><w:r><w:t>B</w:t></w:r></w:p></w:tc></w:tr></w:tbl></w:body></w:document>"));
        Assert.Equal("Été\tchaud\noui\nA | B", DocText.Extract("a.docx", d));
    }

    [Fact]
    public void Excel_shared_strings_empty_columns_and_cells_without_reference()
    {
        var d = Zip(
            ("xl/workbook.xml", $"<workbook {R}><sheets><sheet name=\"Ventes\" r:id=\"r1\"/></sheets></workbook>"),
            ("xl/_rels/workbook.xml.rels", "<Relationships><Relationship Id=\"r1\" Target=\"worksheets/s.xml\"/></Relationships>"),
            ("xl/sharedStrings.xml", "<sst><si><t>Mois</t></si><si><r><t>C</t></r><r><t>A</t></r></si></sst>"),
            ("xl/worksheets/s.xml", "<worksheet><sheetData><row><c r=\"A1\" t=\"s\"><v>0</v></c><c r=\"C1\" t=\"s\"><v>1</v></c></row><row><c><v>1</v></c><c><v>2</v></c></row></sheetData></worksheet>"));
        Assert.Equal("## Ventes\nMois\t\tCA\n1\t2", DocText.Extract("a.xlsx", d));
    }

    [Fact]
    public void Slides_follow_the_presentation_order()
    {
        const string A = "xmlns:a=\"x\"";
        var d = Zip(
            ("ppt/presentation.xml", $"<p:presentation xmlns:p=\"p\" {R}><p:sldIdLst><p:sldId id=\"1\" r:id=\"b\"/><p:sldId id=\"2\" r:id=\"a\"/></p:sldIdLst></p:presentation>"),
            ("ppt/_rels/presentation.xml.rels", "<Relationships><Relationship Id=\"a\" Target=\"slides/1.xml\"/><Relationship Id=\"b\" Target=\"/ppt/slides/2.xml\"/></Relationships>"),
            ("ppt/slides/1.xml", $"<s {A}><a:p><a:r><a:t>fin</a:t></a:r></a:p></s>"), ("ppt/slides/2.xml", $"<s {A}><a:p><a:r><a:t>début</a:t></a:r></a:p></s>"));
        Assert.Equal("## 1\ndébut\n\n## 2\nfin", DocText.Extract("a.pptx", d));
    }

    [Fact]
    public void Pdf_text_and_scanned_pdf()
    {
        static byte[] Pdf(string text)
        {
            var b = new UglyToad.PdfPig.Writer.PdfDocumentBuilder();
            var page = b.AddPage(300, 300);
            page.DrawRectangle(new UglyToad.PdfPig.Core.PdfPoint(5, 5), 10, 10);
            if (text != "") page.AddText(text, 12, new UglyToad.PdfPig.Core.PdfPoint(20, 200), b.AddStandard14Font(UglyToad.PdfPig.Fonts.Standard14Fonts.Standard14Font.Helvetica));
            return b.Build();
        }
        Assert.Equal("[Page 1]\nFacture 42", DocText.Extract("a.pdf", Pdf("Facture 42")));
        Assert.Contains("scan", Assert.ThrowsAny<Exception>(() => DocText.Extract("a.pdf", Pdf(""))).Message);
        Assert.Equal("Document illisible ou abîmé.", Assert.ThrowsAny<Exception>(() => DocText.Extract("a.docx", [1, 2, 3])).Message);
        Assert.Contains("mot de passe", Assert.ThrowsAny<Exception>(() => DocText.Extract("a.docx", [0xD0, 0xCF, 0x11, 0xE0, 0, 0, 0, 0, 0, 0])).Message);
    }

    [Fact]
    public void Attached_text_is_decoded_cut_and_binary_refused()
    {
        Assert.Equal(("été", false), DocText.Attach("a.txt", Encoding.Latin1.GetBytes("été")));
        Assert.Equal(("été", false), DocText.Attach("a.txt", Encoding.UTF8.GetBytes("été")));
        var (t, cut) = DocText.Attach("a.txt", Encoding.ASCII.GetBytes(new string('a', DocText.MaxText + 5)));
        Assert.True(cut);
        Assert.StartsWith(new string('a', 100), t);
        Assert.ThrowsAny<Exception>(() => DocText.Attach("a.exe", [77, 90, 0, 0]));
    }
}
