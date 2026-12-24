using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace CamraClient;

/// <summary>
/// The analysis project of a program (idea 78): names, notes, structures, progress, one JSON file per program, shared with the IDA and
/// Ghidra plugins. Format and writing rules: docs/ANALYSIS_PROJECT.md. The program itself is never copied there.
/// </summary>
public static partial class Analysis
{
    public const int FormatVersion = 1;
    const int MaxFile = 20_000_000;
    static readonly JsonSerializerOptions Pretty = new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static string Dir => Path.Combine(McpConfig.Dir, "analyses");
    static long Now => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    public static string NewId() => Guid.NewGuid().ToString("N")[..8];

    [GeneratedRegex("^[0-9a-f]{64}$")] private static partial Regex Sha();
    static string FileOf(string id) => Sha().IsMatch(id) ? Path.Combine(Dir, id + ".json") : throw new Exception("Projet d'analyse inconnu.");

    /// <summary>null = no project for this program yet.</summary>
    public static JsonObject? Load(string id)
    {
        var path = FileOf(id);
        if (!File.Exists(path)) return null;
        if (new FileInfo(path).Length > MaxFile) throw new Exception("Projet d'analyse trop gros.");
        // the file may be replaced at this very moment by another program
        for (var tries = 0; ; tries++)
            try
            {
                using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                var p = JsonNode.Parse(f) as JsonObject;
                if (p?["format"]?.ToString() != "camra-analysis") throw new Exception("Ce fichier n'est pas un projet d'analyse : " + path);
                if (Num(p["version"]) > FormatVersion) throw new Exception("Ce projet d'analyse vient d'une version plus récente de CAMRA : mets l'application à jour.");
                p["id"] = id;
                return p;
            }
            catch (JsonException) { throw new Exception("Projet d'analyse abîmé : " + path); }
            catch (IOException) when (tries < 10) { Thread.Sleep(50); }
    }

    /// <summary>Reads, changes and writes the project under its lock. The change is not kept if <paramref name="change"/> throws.</summary>
    public static JsonObject Update(string id, Action<JsonObject> change)
    {
        var path = FileOf(id);
        Directory.CreateDirectory(Dir);
        using var _ = Lock(path + ".lock");
        var p = Load(id) ?? new JsonObject { ["format"] = "camra-analysis", ["version"] = FormatVersion, ["id"] = id, ["title"] = id[..12], ["created"] = Now };
        change(p);
        p["updated"] = Now;
        var text = p.ToJsonString(Pretty);
        if (text.Length > MaxFile / 2) throw new Exception("Projet d'analyse trop gros.");
        File.WriteAllText(path + ".tmp", text, new System.Text.UTF8Encoding(false));
        for (var tries = 0; ; tries++)
            try { File.Move(path + ".tmp", path, true); break; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && tries < 20) { Thread.Sleep(50); } // being read by a plugin
        return p;
    }

    static IDisposable Lock(string path)
    {
        for (var until = DateTime.UtcNow.AddSeconds(5); ;)
        {
            try { return new Held(new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Delete), path); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // abandoned by a program that crashed. 1601 = it has just been removed: not a date
                try { if (File.GetLastWriteTimeUtc(path) is { Year: > 1970 } at && DateTime.UtcNow - at > TimeSpan.FromSeconds(10)) { File.Delete(path); continue; } } catch { }
                if (DateTime.UtcNow > until) throw new Exception("Le projet d'analyse est utilisé par un autre logiciel. Réessaie.");
                Thread.Sleep(40);
            }
        }
    }
    sealed class Held(FileStream f, string path) : IDisposable { public void Dispose() { f.Dispose(); try { File.Delete(path); } catch { } } }

    /// <summary>The project of a program, created or completed with what is known of the file.</summary>
    public static JsonObject Open(BinaryReport r) => Update(r.Sha256, p =>
    {
        if (p["files"] is not JsonArray { Count: > 0 }) p["title"] = r.Name;
        AddFile(p, r, "main");
    });

    public static void AddFile(JsonObject p, BinaryReport r, string role)
    {
        var o = Item(p, "files", x => x["sha256"]?.ToString() == r.Sha256, new() { ["sha256"] = r.Sha256, ["role"] = role });
        (o["md5"], o["name"], o["path"], o["size"], o["kind"], o["arch"], o["imageBase"]) = (r.Md5, r.Name, r.Path, r.Size, r.Kind, r.Arch, "0x" + r.ImageBase.ToString("x"));
    }

    static JsonObject Item(JsonObject p, string list, Func<JsonObject, bool> is_, JsonObject fresh)
    {
        if (p[list] is not JsonArray l) p[list] = l = new JsonArray();
        if (l.OfType<JsonObject>().FirstOrDefault(is_) is { } known) return known;
        l.Add(fresh);
        return fresh;
    }

    static double Num(JsonNode? n) => double.TryParse(n?.ToString(), System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : 0;
    static string Text(JsonNode? n, int max) => n?.ToString() is { } s ? s.Length > max ? s[..max] : s : "";

    public static string Hex(uint rva) => "0x" + rva.ToString("x");
    /// <summary>"0x1a2b" (or an address with the image base, as a disassembler shows it) → rva.</summary>
    public static uint? Rva(string? text, ulong imageBase = 0)
    {
        var t = text?.Trim() ?? "";
        if (t.StartsWith("sub_", StringComparison.OrdinalIgnoreCase)) t = t[4..];
        if (t.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) t = t[2..];
        if (!ulong.TryParse(t, System.Globalization.NumberStyles.HexNumber, null, out var v)) return null;
        if (imageBase != 0 && v >= imageBase) v -= imageBase;
        return v <= uint.MaxValue ? (uint)v : null;
    }

    /// <summary>A name or a comment on a function. A name given by the user stays, unless it is the user who changes it.</summary>
    /// <returns>false = the name was kept.</returns>
    public static bool SetFunction(JsonObject p, string file, uint rva, JsonObject change, string by)
    {
        var o = Item(p, "functions", x => x["file"]?.ToString() == file && Rva(x["rva"]?.ToString()) == rva, new() { ["file"] = file, ["rva"] = Hex(rva) });
        var kept = false;
        if (change["name"] is { } name && Text(name, 500).Trim() is var n && n != (o["name"]?.ToString() ?? ""))
        {
            if (by != "user" && o["name"]?.ToString() is { Length: > 0 } && o["by"]?.ToString() == "user") kept = true;
            else { o["name"] = n; o["by"] = by; }
        }
        foreach (var (key, max) in new[] { ("original", 500), ("prototype", 1000), ("comment", 4000) })
            if (change[key] is { } v) o[key] = Text(v, max);
        if (change["status"]?.ToString() is "todo" or "doing" or "done") o["status"] = change["status"]!.ToString();
        if (o["by"] == null) o["by"] = by;
        o["updated"] = Now;
        return !kept;
    }

    /// <summary>Adds a note, or replaces the one with this id; an empty text removes it.</summary>
    public static void SetNote(JsonObject p, string id, string text, string by, string file = "", uint? rva = null)
    {
        text = Text(text, 20_000);
        if (text.Trim() == "") { Remove(p, "notes", id); return; }
        var o = Item(p, "notes", x => x["id"]?.ToString() == id, new() { ["id"] = id == "" ? NewId() : id });
        o["text"] = text; o["by"] = by; o["updated"] = Now;
        if (file != "") o["file"] = file;
        if (rva is { } a) o["rva"] = Hex(a);
    }

    public static void SetTask(JsonObject p, string id, string text, bool done)
    {
        if (text.Trim() == "") { Remove(p, "tasks", id); return; }
        var o = Item(p, "tasks", x => x["id"]?.ToString() == id, new() { ["id"] = id == "" ? NewId() : id });
        o["text"] = Text(text, 500); o["done"] = done; o["updated"] = Now;
    }

    public static void SetStructure(JsonObject p, JsonObject s, string by)
    {
        var id = Text(s["id"], 60) is { Length: > 0 } i ? i : NewId();
        var o = Item(p, "structures", x => x["id"]?.ToString() == id, new() { ["id"] = id });
        foreach (var key in new[] { "name", "description", "endian", "fields" }) if (s[key] != null) o[key] = s[key]!.DeepClone();
        o["by"] = by; o["updated"] = Now;
    }

    public static void Remove(JsonObject p, string list, string id)
    {
        if (p[list] is JsonArray l && l.OfType<JsonObject>().FirstOrDefault(x => x["id"]?.ToString() == id) is { } o) l.Remove(o);
    }

    /// <summary>The part of another tool (malware, crash…): shown in the project, and put in the Word / PDF report by <paramref name="order"/>.</summary>
    public static void SetSection(string id, string key, string title, string markdown, JsonNode? data = null, int order = 100) => Update(id, p =>
    {
        if (p["sections"] is not JsonObject all) p["sections"] = all = new JsonObject();
        all[key] = new JsonObject { ["title"] = title, ["markdown"] = Text(markdown, 200_000), ["data"] = data?.DeepClone(), ["order"] = order, ["updated"] = Now };
    });

    /// <summary>Names given to functions of a file: rva -> name.</summary>
    public static Dictionary<uint, string> Names(JsonObject? p, string file)
    {
        var res = new Dictionary<uint, string>();
        foreach (var f in (p?["functions"] as JsonArray ?? new()).OfType<JsonObject>())
            if (f["file"]?.ToString() == file && f["name"]?.ToString() is { Length: > 0 } n && Rva(f["rva"]?.ToString()) is { } a) res[a] = Binary.Clean(n);
        return res;
    }

    /// <summary>All the projects, last changed first (without their content).</summary>
    public static JsonArray List()
    {
        var res = new List<JsonObject>();
        if (Directory.Exists(Dir))
            foreach (var f in new DirectoryInfo(Dir).GetFiles("*.json").Where(f => Sha().IsMatch(Path.GetFileNameWithoutExtension(f.Name))).OrderByDescending(f => f.LastWriteTimeUtc).Take(500))
                try
                {
                    if (Load(Path.GetFileNameWithoutExtension(f.Name)) is not { } p) continue;
                    var tasks = (p["tasks"] as JsonArray ?? new()).OfType<JsonObject>().ToList();
                    res.Add(new()
                    {
                        ["id"] = p["id"]!.ToString(), ["title"] = Text(p["title"], 200), ["updated"] = Num(p["updated"]), ["path"] = (p["files"] as JsonArray)?.FirstOrDefault()?["path"]?.ToString(),
                        ["functions"] = (p["functions"] as JsonArray)?.Count ?? 0, ["notes"] = (p["notes"] as JsonArray)?.Count ?? 0, ["tasks"] = tasks.Count, ["done"] = tasks.Count(t => t["done"]?.ToString() == "true"),
                    });
                }
                catch { } // a damaged one does not hide the others
        return new(res.ToArray());
    }

    public static void Delete(string id) { var f = FileOf(id); if (File.Exists(f)) File.Delete(f); }
}
