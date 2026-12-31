using System.Text;

namespace CamraClient;

/// <summary>Reads and writes the user's text files without changing their encoding (UTF-8 with or without BOM, UTF-16, or the old Windows code page of the PC).</summary>
public static class TextFile
{
    static readonly UTF8Encoding Utf8 = new(false, true);        // strict: throws on bytes that are not UTF-8
    static readonly UTF8Encoding Utf8Bom = new(true, true);

    static TextFile() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    /// <summary>Text and encoding of a file. Written back with <see cref="TryWrite"/>, unchanged text gives the same bytes.</summary>
    public static (string Text, Encoding Encoding) Read(string path) => Decode(File.ReadAllBytes(path));

    public static (string Text, Encoding Encoding) Decode(byte[] b)
    {
        if (b.AsSpan().StartsWith(new byte[] { 0xEF, 0xBB, 0xBF }) && Exact(b, Utf8Bom) is { } bom) return (bom, Utf8Bom);
        if (b.AsSpan().StartsWith(new byte[] { 0xFF, 0xFE }) && Exact(b, Encoding.Unicode) is { } le) return (le, Encoding.Unicode);
        if (b.AsSpan().StartsWith(new byte[] { 0xFE, 0xFF }) && Exact(b, Encoding.BigEndianUnicode) is { } be) return (be, Encoding.BigEndianUnicode);
        if (Exact(b, Utf8) is { } utf8) return (utf8, Utf8);
        var ansi = Ansi();
        if (Exact(b, ansi) is { } old) return (old, ansi);
        return (Encoding.Latin1.GetString(b), Encoding.Latin1);  // one character per byte: never loses anything
    }

    // the text, only if encoding it again gives exactly the same bytes
    static string? Exact(byte[] b, Encoding e)
    {
        try
        {
            var n = e.Preamble.Length;
            var text = e.GetString(b, n, b.Length - n);
            return e.GetBytes(text).AsSpan().SequenceEqual(b.AsSpan(n)) ? text : null;
        }
        catch (ArgumentException) { return null; }               // DecoderFallbackException
    }

    // code page of this Windows (1252 in Western Europe, 1251 in Russia…)
    static Encoding Ansi()
    {
        var e = Encoding.GetEncoding(0);
        return e.CodePage == 65001 ? Encoding.GetEncoding(1252) : e;
    }

    /// <summary>False, and nothing written, when the text has characters this encoding does not have.</summary>
    public static bool TryWrite(string path, string text, Encoding encoding)
    {
        byte[] body;
        try { body = Encoding.GetEncoding(encoding.CodePage, EncoderFallback.ExceptionFallback, DecoderFallback.ReplacementFallback).GetBytes(text); }
        catch (EncoderFallbackException) { return false; }
        File.WriteAllBytes(path, [.. encoding.Preamble, .. body]);
        return true;
    }

    /// <summary>The lines of a big file one by one, without loading it whole. The encoding is guessed from its beginning.</summary>
    public static IEnumerable<string> Stream(string path)
    {
        Encoding encoding;
        using (var f = File.OpenRead(path))
        {
            var head = new byte[1 << 16];
            var n = f.ReadAtLeast(head, head.Length, false);
            var end = Array.LastIndexOf(head, (byte)'\n', n - 1); // not in the middle of a character
            encoding = Encoding.GetEncoding(Decode(head[..(end >= 0 ? end + 1 : n)]).Encoding.CodePage); // one that never throws
        }
        return File.ReadLines(path, encoding);
    }

    /// <summary>Lines as File.ReadAllLines gives them.</summary>
    public static List<string> Lines(string text)
    {
        var lines = new List<string>();
        using var r = new StringReader(text);
        while (r.ReadLine() is { } line) lines.Add(line);
        return lines;
    }
}
