using System.Collections.Concurrent;
using System.Text.Json.Nodes;

namespace CamraClient;

/// <summary>
/// Test bench for YARA and Sigma rules on files the user chose. YARA runs in the page (yara-worker.js, the official YARA-X engine
/// compiled to WebAssembly): it only receives bytes. The page can read nothing but the files picked in a dialog, by number.
/// </summary>
public static class Rules
{
    const int MaxFiles = 500, MaxShown = 20;
    public const int MaxYara = 32_000_000;           // goes through the page

    static readonly ConcurrentDictionary<int, string> Picked = new();
    static int _next;

    public static JsonArray Add(IEnumerable<string> paths)
    {
        var res = new JsonArray();
        foreach (var p in paths)
        {
            var folder = Directory.Exists(p);
            foreach (var f in folder ? Tools.Walk(p, "*", noLinks: true) : [p])
            {
                if (res.Count >= MaxFiles) return res;
                long size;
                try { size = new FileInfo(f).Length; } catch { continue; }
                var id = Interlocked.Increment(ref _next);
                Picked[id] = f;
                res.Add(new JsonObject { ["id"] = id, ["name"] = folder ? Path.GetRelativePath(p, f) : Path.GetFileName(f), ["path"] = f, ["size"] = size });
            }
        }
        return res;
    }

    public static string PathOf(int id) => Picked.TryGetValue(id, out var p) ? p : throw new Exception("Choisis ce fichier à nouveau.");
    public static string Bytes(int id) => Convert.ToBase64String(Malware.ReadBytes(PathOf(id), MaxYara));

    /// <summary>One line per file: events read, events that match (the first ones shown), or the reason it could not be read.</summary>
    public static JsonObject TestSigma(string text, IEnumerable<int> ids, CancellationToken ct = default)
    {
        List<Sigma.Rule> rules;
        try { rules = Sigma.Parse(text); }
        catch (Sigma.RuleError ex) { return new() { ["error"] = ex.Message }; }
        var files = new JsonArray();
        foreach (var id in ids)
        {
            var o = new JsonObject { ["id"] = id };
            files.Add(o);
            int events = 0, matches = 0, concerned = 0, unknown = 0;
            var shown = new JsonArray();
            try
            {
                foreach (var e in Logs.Read(PathOf(id)))
                {
                    ct.ThrowIfCancellationRequested();
                    events++;
                    var hit = false;
                    bool about = false, says = false;
                    foreach (var r in rules)
                    {
                        var c = r.Concerns(e);
                        about |= c != false;
                        says |= c != null;
                        if (c == false || !r.Matches(e)) continue;
                        if (!hit && shown.Count < MaxShown) shown.Add(new JsonObject { ["line"] = events, ["rule"] = r.Title, ["text"] = Summary(e) });
                        hit = true;
                    }
                    if (about) concerned++;
                    if (!says) unknown++;
                    if (hit) matches++;
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { o["error"] = ex is System.Text.Json.JsonException or System.Xml.XmlException ? "Journal illisible : " + ex.Message : ex.Message; }
            o["events"] = events;
            o["matches"] = matches;
            o["concerned"] = concerned;
            o["unknown"] = unknown;
            o["cut"] = events >= Logs.MaxEvents;
            o["shown"] = shown;
        }
        return new() { ["rules"] = new JsonArray(rules.Select(r => (JsonNode)new JsonObject { ["title"] = r.Title, ["level"] = r.Level, ["source"] = r.Source }).ToArray()), ["files"] = files };
    }

    static string Summary(Sigma.Event e)
    {
        var parts = new[] { "EventID", "Image", "CommandLine", "TargetObject", "TargetFilename", "QueryName", "DestinationIp", "ScriptBlockText", "ServiceName" }
            .Where(f => e.First(f) is { Length: > 0 }).Select(f => f + "=" + e.First(f)).ToList();
        var s = parts.Count > 1 ? string.Join("  ", parts) : e.Raw;
        return s.Length > 300 ? s[..300] + "…" : s;
    }
}
