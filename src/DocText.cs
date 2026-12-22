using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;

namespace CamraClient;

/// <summary>Readable text of the documents a user attaches or the agent opens: PDF, Word, Excel, PowerPoint. Everything stays on this PC.</summary>
public static class DocText
{
    public const long MaxFile = 30_000_000;
    public const int MaxText = 200_000;                 // attached to a message, same limit as CAMRA Web
    const long MaxPart = 60_000_000;                    // one part of an Office file once unzipped (zip bombs)

    public static bool IsDoc(string name) => Path.GetExtension(name).ToLowerInvariant() is ".pdf" or ".docx" or ".docm" or ".xlsx" or ".xlsm" or ".pptx" or ".pptm";

    /// <summary>Text of an attached file (document or plain text), cut to <see cref="MaxText"/>. Throws with a message for the user.</summary>
    public static (string text, bool truncated) Attach(string name, byte[] data)
    {
        string text;
        if (IsDoc(name)) text = Extract(name, data);
        else if (LooksBinary(data)) throw new Exception("Ce type de fichier ne peut pas être lu.");
        else text = Decode(data);
        return text.Length > MaxText ? (text[..Cut(text, MaxText)] + "\n… [fichier coupé]", true) : (text, false);
    }

    static int Cut(string s, int n) => char.IsHighSurrogate(s[n - 1]) ? n - 1 : n;

    public static string ExtractFile(string path) => Extract(path, ReadShared(path));

    /// <summary>Shared read: the document is often still open in Word or Excel.</summary>
    public static byte[] ReadShared(string path)
    {
        if (new FileInfo(path).Length > MaxFile) throw new Exception("Fichier trop gros (30 Mo max).");
        using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var ms = new MemoryStream();
        f.CopyTo(ms);
        return ms.ToArray();
    }

    public static string Extract(string name, byte[] data)
    {
        if (data.LongLength > MaxFile) throw new Exception("Fichier trop gros (30 Mo max).");
        var ext = Path.GetExtension(name).ToLowerInvariant();
        string text;
        try { text = ext == ".pdf" ? Pdf(data) : Office(ext, data); }
        catch (UglyToad.PdfPig.Exceptions.PdfDocumentEncryptedException) { throw new Exception("Ce PDF est protégé par un mot de passe."); }
        catch (InvalidDataException) when (IsOle(data)) { throw new Exception("Ce document est protégé par un mot de passe ou dans un ancien format."); }
        catch (Exception ex) when (ex is not UserError) { throw new Exception("Document illisible ou abîmé.", ex); }
        if (text.Trim() == "") throw new Exception(ext == ".pdf" ? "Ce PDF ne contient que des images (scan) : joins plutôt une capture d'écran." : "Ce document ne contient pas de texte.");
        return text.Trim();
    }

    sealed class UserError(string m) : Exception(m);

    static bool IsOle(byte[] d) => d.Length > 8 && d[0] == 0xD0 && d[1] == 0xCF && d[2] == 0x11 && d[3] == 0xE0;

    static bool LooksBinary(byte[] d)
    {
        if (d.Length >= 2 && ((d[0] == 0xFF && d[1] == 0xFE) || (d[0] == 0xFE && d[1] == 0xFF))) return false; // UTF-16
        var n = Math.Min(d.Length, 8000);
        for (var i = 0; i < n; i++) if (d[i] == 0) return true;
        return false;
    }

    static string Decode(byte[] d)
    {
        using var r = new StreamReader(new MemoryStream(d), new UTF8Encoding(false, true), true);
        try { return r.ReadToEnd(); }
        catch (DecoderFallbackException) { return Encoding.Latin1.GetString(d); }
    }

    static string Pdf(byte[] data)
    {
        var sb = new StringBuilder();
        var any = false;
        using var doc = PdfDocument.Open(data);
        foreach (var page in doc.GetPages())
        {
            var t = ContentOrderTextExtractor.GetText(page).Trim();
            any |= t != "";
            sb.Append("[Page ").Append(page.Number).Append("]\n").Append(t).Append("\n\n");
            if (sb.Length > 4_000_000) break;
        }
        return any ? sb.ToString() : "";
    }

    // ---------------------------------------------------------------- Office (a zip of XML files)
    static string Office(string ext, byte[] data)
    {
        using var zip = new ZipArchive(new MemoryStream(data), ZipArchiveMode.Read);
        return ext[..4] switch { ".doc" => Word(zip), ".xls" => Excel(zip), _ => Slides(zip) };
    }

    static XmlDocument? Xml(ZipArchive zip, string part)
    {
        var e = zip.GetEntry(part);
        if (e == null) return null;
        if (e.Length > MaxPart) throw new UserError("Document trop gros une fois décompressé.");
        using var s = e.Open();
        using var x = XmlReader.Create(new Limited(s, MaxPart), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
        var d = new XmlDocument { XmlResolver = null, PreserveWhitespace = true };
        d.Load(x);
        return d;
    }

    /// <summary>Stops when a zip entry is bigger than its header says.</summary>
    sealed class Limited(Stream inner, long max) : Stream
    {
        long _n;
        public override int Read(byte[] b, int o, int c)
        {
            var r = inner.Read(b, o, c);
            if ((_n += r) > max) throw new UserError("Document trop gros une fois décompressé.");
            return r;
        }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => _n; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long o, SeekOrigin s) => throw new NotSupportedException();
        public override void SetLength(long v) => throw new NotSupportedException();
        public override void Write(byte[] b, int o, int c) => throw new NotSupportedException();
    }

    static IEnumerable<XmlElement> Kids(XmlNode n) => n.ChildNodes.OfType<XmlElement>();
    static IEnumerable<XmlElement> All(XmlNode n, string local)
    {
        foreach (var k in Kids(n))
        {
            if (k.LocalName == local) yield return k;
            else foreach (var x in All(k, local)) yield return x;
        }
    }

    static string Word(ZipArchive zip)
    {
        var body = Xml(zip, "word/document.xml") is { } d ? All(d, "body").FirstOrDefault() : null;
        if (body == null) return "";
        var sb = new StringBuilder();
        Blocks(body, sb);
        return sb.ToString();
    }

    static void Blocks(XmlNode n, StringBuilder sb)
    {
        foreach (var k in Kids(n))
            if (k.LocalName == "p") { Runs(k, sb); sb.Append('\n'); }
            else if (k.LocalName == "tbl")
                foreach (var row in All(k, "tr"))
                    sb.Append(string.Join(" | ", Kids(row).Where(c => c.LocalName == "tc").Select(c => { var t = new StringBuilder(); Blocks(c, t); return t.ToString().Trim().Replace('\n', ' '); }))).Append('\n');
            else if (k.LocalName is "sdt" or "sdtContent" or "ins" or "customXml" or "smartTag") Blocks(k, sb);
    }

    static void Runs(XmlNode n, StringBuilder sb)
    {
        foreach (var k in Kids(n))
            switch (k.LocalName)
            {
                case "t": sb.Append(k.InnerText); break;
                case "tab": if (n.LocalName != "tabs") sb.Append('\t'); break;
                case "br" or "cr": sb.Append('\n'); break;
                case "del" or "pPr" or "rPr" or "instrText" or "Fallback": break;   // Fallback repeats the text of a shape
                default: Runs(k, sb); break;
            }
    }

    /// <summary>The parts named by a .rels file, by relationship id.</summary>
    static Dictionary<string, string> Rels(ZipArchive zip, string part, string baseDir)
    {
        var map = new Dictionary<string, string>();
        if (Xml(zip, part) is { } d)
            foreach (var r in All(d, "Relationship"))
            {
                var t = r.GetAttribute("Target");
                map[r.GetAttribute("Id")] = t.StartsWith('/') ? t[1..] : baseDir + t;
            }
        return map;
    }

    static string Rid(XmlElement e) => e.Attributes.OfType<XmlAttribute>().FirstOrDefault(a => a.LocalName == "id" && a.Prefix != "")?.Value ?? "";

    static string Excel(ZipArchive zip)
    {
        var book = Xml(zip, "xl/workbook.xml");
        if (book == null) return "";
        var rels = Rels(zip, "xl/_rels/workbook.xml.rels", "xl/");
        static string Txt(XmlElement si) => string.Concat(All(si, "t").Where(t => t.ParentNode?.LocalName != "rPh").Select(t => t.InnerText));
        var shared = Xml(zip, "xl/sharedStrings.xml") is { } ss ? All(ss, "si").Select(Txt).ToList() : new List<string>();
        var sb = new StringBuilder();
        foreach (var sheet in All(book, "sheet"))
        {
            sb.Append("## ").Append(sheet.GetAttribute("name")).Append('\n');
            if (rels.TryGetValue(Rid(sheet), out var part) && Xml(zip, part) is { } d)
                foreach (var row in All(d, "row"))
                {
                    var line = new StringBuilder();
                    int at = 0;
                    var first = true;
                    foreach (var c in Kids(row).Where(c => c.LocalName == "c"))
                    {
                        var col = Column(c.GetAttribute("r"), first ? 0 : at + 1);
                        first = false;
                        for (; at < col && at < 200; at++) line.Append('\t');
                        var v = Kids(c).FirstOrDefault(x => x.LocalName == "v")?.InnerText ?? "";
                        line.Append((c.GetAttribute("t") switch
                        {
                            "s" => int.TryParse(v, out var i) && i >= 0 && i < shared.Count ? shared[i] : "",
                            "inlineStr" => Txt(c),
                            "b" => v == "1" ? "TRUE" : "FALSE",
                            _ => v,
                        }).Replace('\n', ' '));
                    }
                    var t = line.ToString().TrimEnd();
                    if (t != "") sb.Append(t).Append('\n');
                    if (sb.Length > 4_000_000) return sb.ToString();
                }
            sb.Append('\n');
        }
        return sb.ToString();
    }

    static int Column(string cell, int fallback)
    {
        int n = 0;
        foreach (var ch in cell) { if (ch is < 'A' or > 'Z' || n > 20000) break; n = n * 26 + (ch - 'A' + 1); }
        return n == 0 ? fallback : n - 1;
    }

    static string Slides(ZipArchive zip)
    {
        var pres = Xml(zip, "ppt/presentation.xml");
        if (pres == null) return "";
        var rels = Rels(zip, "ppt/_rels/presentation.xml.rels", "ppt/");
        var sb = new StringBuilder();
        int n = 0;
        foreach (var id in All(pres, "sldId"))
        {
            n++;
            if (!rels.TryGetValue(Rid(id), out var part) || Xml(zip, part) is not { } d) continue;
            sb.Append("## ").Append(n).Append('\n');
            foreach (var p in All(d, "p"))
            {
                var t = new StringBuilder();
                Runs(p, t);
                if (t.ToString().Trim() is { Length: > 0 } line) sb.Append(line).Append('\n');
            }
            sb.Append('\n');
        }
        return Regex.IsMatch(sb.ToString(), "^(## \\d+\\s*)*$") ? "" : sb.ToString();
    }
}
