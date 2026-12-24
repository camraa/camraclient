using System.Text;
using System.Text.Json;
using System.Xml;

namespace CamraClient;

/// <summary>Log files read as events for <see cref="Sigma"/>: JSON (array or one event per line), CSV, XML exported by the Event Viewer, .evtx (Windows only), plain text.</summary>
public static class Logs
{
    public const long MaxFile = 200_000_000;
    public const int MaxEvents = 300_000;

    public static IEnumerable<Sigma.Event> Read(string path)
    {
        if (new FileInfo(path).Length > MaxFile) throw new Exception($"Fichier trop gros ({MaxFile / 1_000_000} Mo max).");
        return (Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".evtx" => Evtx(path),
            ".xml" => Xml(path),
            ".csv" => Csv(path),
            ".json" or ".jsonl" or ".ndjson" => Json(path),
            _ => Text(path),
        }).Take(MaxEvents);
    }

    static StreamReader Open(string path) => new(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete), Encoding.UTF8, true);

    static IEnumerable<Sigma.Event> Text(string path)
    {
        using var r = Open(path);
        while (r.ReadLine() is { } line) if (line.Trim() != "") yield return new(line);
    }

    // ------------------------------------------------------------------ JSON

    static readonly JsonDocumentOptions Loose = new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip };

    static IEnumerable<Sigma.Event> Json(string path)
    {
        using var r = Open(path);
        int c;
        while ((c = r.Peek()) >= 0 && char.IsWhiteSpace((char)c)) r.Read();
        var first = c == '[' ? "" : r.ReadLine() ?? "";
        if (c == '[' || !IsJson(first))               // one document: an array, or a single object on several lines
        {
            using var doc = JsonDocument.Parse(first + "\n" + r.ReadToEnd(), Loose);
            if (doc.RootElement.ValueKind == JsonValueKind.Array) foreach (var e in doc.RootElement.EnumerateArray()) yield return FromJson(e);
            else yield return FromJson(doc.RootElement);
            yield break;
        }
        var n = 1;
        for (var line = first; line != null; line = r.ReadLine(), n++)
        {
            if (line.Trim() == "") continue;
            JsonDocument doc;
            try { doc = JsonDocument.Parse(line, Loose); } catch (JsonException) { throw new Exception($"JSON illisible, ligne {n}."); }
            using (doc) yield return FromJson(doc.RootElement);
        }
    }
    static bool IsJson(string line) { try { using var d = JsonDocument.Parse(line, Loose); return true; } catch (JsonException) { return false; } }

    /// <summary>Nested fields under their whole path and under their own name: "winlog.event_data.Image" is also "Image".</summary>
    static Sigma.Event FromJson(JsonElement root)
    {
        var ev = new Sigma.Event(root.GetRawText());
        var leaves = new List<(string Name, string Value)>();
        void Walk(JsonElement e, string path, string name)
        {
            switch (e.ValueKind)
            {
                case JsonValueKind.Object: foreach (var p in e.EnumerateObject()) Walk(p.Value, path == "" ? p.Name : path + "." + p.Name, p.Name); break;
                case JsonValueKind.Array: foreach (var x in e.EnumerateArray()) Walk(x, path, name); break;
                case JsonValueKind.Null: break;
                default:
                    var v = e.ValueKind == JsonValueKind.String ? e.GetString()! : e.GetRawText();
                    if (path != "") ev.Add(path, v);
                    if (path != name) leaves.Add((name, v));
                    break;
            }
        }
        Walk(root, "", "");
        var own = ev.Fields.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, value) in leaves) if (!own.Contains(name)) ev.Add(name, value);
        Alias(ev);
        return ev;
    }

    // ------------------------------------------------------------------ CSV

    static IEnumerable<Sigma.Event> Csv(string path)
    {
        using var r = Open(path);
        string[]? head = null;
        var sep = ',';
        foreach (var (raw, row) in Rows(r, () => sep, line => sep = new[] { ',', ';', '\t' }.MaxBy(x => line.Count(c => c == x))))
        {
            if (head == null) { head = row.Select(x => x.Trim()).ToArray(); continue; }
            var ev = new Sigma.Event(raw);
            for (var i = 0; i < row.Count && i < head.Length; i++) if (head[i] != "") ev.Add(head[i], row[i]);
            Alias(ev);
            yield return ev;
        }
    }

    static IEnumerable<(string Raw, List<string> Row)> Rows(TextReader r, Func<char> sep, Action<string> first)
    {
        var started = false;
        while (r.ReadLine() is { } line)
        {
            if (line == "") continue;
            if (!started) { first(line); started = true; }
            // a quoted value may hold line breaks
            var raw = new StringBuilder(line);
            var quotes = line.Count(c => c == '"');
            while (quotes % 2 == 1 && raw.Length < 1_000_000 && r.ReadLine() is { } more) { raw.Append('\n').Append(more); quotes += more.Count(c => c == '"'); }
            var row = new List<string>();
            var cell = new StringBuilder();
            var inside = false;
            var s = raw.ToString();
            for (var i = 0; i < s.Length; i++)
            {
                if (s[i] == '"') { if (inside && i + 1 < s.Length && s[i + 1] == '"') { cell.Append('"'); i++; } else inside = !inside; }
                else if (s[i] == sep() && !inside) { row.Add(cell.ToString()); cell.Clear(); }
                else cell.Append(s[i]);
            }
            row.Add(cell.ToString());
            yield return (s, row);
        }
    }

    // ------------------------------------------------------------------ Windows events

    static readonly XmlReaderSettings Safe = new() { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, IgnoreWhitespace = true, ConformanceLevel = ConformanceLevel.Fragment, CheckCharacters = false };

    static IEnumerable<Sigma.Event> Xml(string path)
    {
        using var text = Open(path);
        using var x = XmlReader.Create(text, Safe);
        x.Read();
        while (!x.EOF)
        {
            if (x.NodeType == XmlNodeType.Element && x.LocalName == "Event") yield return FromXml(x.ReadOuterXml());   // moves past the element
            else x.Read();
        }
    }

    internal static Sigma.Event FromXml(string xml)
    {
        var ev = new Sigma.Event(xml);
        using var x = XmlReader.Create(new StringReader(xml), Safe);
        var section = "";
        string? name = null;
        while (x.Read())
        {
            if (x.NodeType == XmlNodeType.Element)
            {
                if (x.Depth == 1) section = x.LocalName;
                name = x.Depth < 2 ? null : x.GetAttribute("Name") is { } n && x.LocalName == "Data" ? n : x.LocalName;
                if (section == "System")
                {
                    if (name == "Provider" && x.GetAttribute("Name") is { } provider) ev.Add("Provider_Name", provider);
                    if (name == "TimeCreated" && x.GetAttribute("SystemTime") is { } time) ev.Add("TimeCreated", time);
                    if (name == "Security" && x.GetAttribute("UserID") is { } sid) ev.Add("UserID", sid);
                }
            }
            else if (x.NodeType is XmlNodeType.Text or XmlNodeType.CDATA && name != null) ev.Add(name, x.Value);
            else if (x.NodeType == XmlNodeType.EndElement) name = null;
        }
        Alias(ev);
        return ev;
    }

    static IEnumerable<Sigma.Event> Evtx(string path)
    {
#if WINDOWS
        using var log = new System.Diagnostics.Eventing.Reader.EventLogReader(path, System.Diagnostics.Eventing.Reader.PathType.FilePath);
        while (log.ReadEvent() is { } r)
            using (r) yield return FromXml(r.ToXml());
#else
        throw new Exception("Les fichiers .evtx se lisent seulement sur Windows. Exporte-les en XML ou en JSON.");
#pragma warning disable CS0162
        yield break;
#pragma warning restore CS0162
#endif
    }

    /// <summary>Security event 4688 says the same as Sysmon 1 with other names; Sigma rules use the ones of Sysmon.</summary>
    static void Alias(Sigma.Event e)
    {
        if (e.First("EventID") == null && (e.First("event_id") ?? e.First("Id")) is { } id) e.Add("EventID", id);
        if (e.First("Channel") == null && e.First("LogName") is { } log) e.Add("Channel", log);
        if (e.First("EventID") != "4688") return;
        foreach (var (from, to) in new[] { ("NewProcessName", "Image"), ("ParentProcessName", "ParentImage"), ("ProcessCommandLine", "CommandLine"), ("SubjectUserName", "User") })
            if (e.First(to) == null && e.First(from) is { } v) e.Add(to, v);
    }
}
