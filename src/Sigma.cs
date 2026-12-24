using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace CamraClient;

/// <summary>
/// Sigma rules (https://sigmahq.io) run on log files on this PC. Whole detection language: selections, value modifiers, conditions.
/// Not done: correlations and the old "| count()" conditions, which are refused with a message rather than half applied.
/// </summary>
public static class Sigma
{
    public sealed class RuleError(string m) : Exception(m);

    /// <summary>One event: its fields (every value as text) and the raw line.</summary>
    public sealed class Event(string raw)
    {
        public readonly string Raw = raw;
        public readonly Dictionary<string, List<string>> Fields = new(StringComparer.OrdinalIgnoreCase);
        public void Add(string field, string value)
        {
            if (!Fields.TryGetValue(field, out var l)) Fields[field] = l = [];
            l.Add(value);
        }
        public string? First(string field) => Fields.TryGetValue(field, out var l) && l.Count > 0 ? l[0] : null;
    }

    delegate bool Test(Event e);

    public sealed class Rule
    {
        public string Title = "", Level = "";
        /// <summary>What the logs must be ("windows / process_creation").</summary>
        public string Source = "";
        internal string Category = "", Service = "", Product = "";
        internal Func<Event, bool> Match = _ => false;
        /// <summary>null = this event does not say what kind of log it comes from.</summary>
        public bool? Concerns(Event e) => LogSource(this, e);
        public bool Matches(Event e) => Concerns(e) != false && Match(e);
    }

    // ------------------------------------------------------------------ reading a rule

    public static List<Rule> Parse(string yaml)
    {
        if (yaml.Length > 200_000) throw new RuleError("Règle trop longue.");
        if (yaml.Count(c => c is '[' or '{') > 2000) throw new RuleError("Règle trop imbriquée.");   // the YAML reader is recursive
        var stream = new YamlStream();
        try { stream.Load(new StringReader(yaml)); }
        catch (YamlException ex) { throw new RuleError($"YAML invalide, ligne {ex.Start.Line} : {ex.InnerException?.Message ?? ex.Message}"); }
        var rules = stream.Documents.Select(d => One(d.RootNode)).ToList();
        return rules.Count > 0 ? rules : throw new RuleError("Règle vide.");
    }

    static YamlNode? Get(YamlMappingNode m, string key) => m.Children.FirstOrDefault(c => c.Key is YamlScalarNode k && k.Value == key).Value;
    static string Str(YamlMappingNode? m, string key) => m != null && Get(m, key) is YamlScalarNode s ? s.Value ?? "" : "";

    static Rule One(YamlNode root)
    {
        if (root is not YamlMappingNode m) throw new RuleError("Ce n'est pas une règle Sigma.");
        if (Get(m, "correlation") != null) throw new RuleError("Les règles de corrélation ne peuvent pas être testées ici.");
        if (Get(m, "action") != null) throw new RuleError("L'ancien format « action » ne peut pas être testé ici : écris une règle par document.");
        if (Get(m, "detection") is not YamlMappingNode det) throw new RuleError("Il manque la partie « detection ».");
        if (Get(m, "logsource") is not YamlMappingNode src) throw new RuleError("Il manque la partie « logsource ».");
        var selections = new Dictionary<string, Test>();
        foreach (var (k, v) in det.Children)
            if (k is YamlScalarNode { Value: { } name } && name is not ("condition" or "timeframe")) selections[name] = Selection(v);
        var conditions = Get(det, "condition") switch
        {
            YamlScalarNode { Value.Length: > 0 } s => [s.Value],
            YamlSequenceNode l => l.Children.OfType<YamlScalarNode>().Select(x => x.Value ?? "").ToList(),
            _ => new List<string>(),
        };
        if (conditions.Count == 0) throw new RuleError("Il manque « condition » dans « detection ».");
        var tests = conditions.Select(c => new Condition(c, selections).Read()).ToList();
        var r = new Rule
        {
            Title = Str(m, "title"), Level = Str(m, "level"),
            Category = Str(src, "category").ToLowerInvariant(), Service = Str(src, "service").ToLowerInvariant(), Product = Str(src, "product").ToLowerInvariant(),
            Match = e => tests.Any(t => t(e)),
        };
        r.Source = string.Join(" / ", new[] { r.Product, r.Category, r.Service }.Where(x => x != ""));
        return r;
    }

    static Test Selection(YamlNode n)
    {
        switch (n)
        {
            case YamlMappingNode map:
            {
                var all = map.Children.Select(c => Field((c.Key as YamlScalarNode)?.Value ?? "", c.Value)).ToArray();
                if (all.Length == 0) throw new RuleError("Une sélection est vide.");
                return e => { foreach (var t in all) if (!t(e)) return false; return true; };
            }
            case YamlSequenceNode list:
            {
                var any = list.Children.Select(c => c is YamlScalarNode s ? Keyword(s) : Selection(c)).ToArray();
                if (any.Length == 0) throw new RuleError("Une sélection est vide.");
                return e => { foreach (var t in any) if (t(e)) return true; return false; };
            }
            case YamlScalarNode s: return Keyword(s);
            default: throw new RuleError("Sélection illisible.");
        }
    }

    static Test Keyword(YamlScalarNode s)
    {
        var m = Pattern(s.Value ?? "", false, true, true);
        return e => m(e.Raw) || e.Fields.Values.Any(l => l.Any(m));
    }

    static bool IsNull(YamlScalarNode s) => s.Style == ScalarStyle.Plain && s.Value is null or "" or "~" or "null" or "Null" or "NULL" && s.Style == ScalarStyle.Plain;

    static readonly HashSet<string> Known = ["contains", "startswith", "endswith", "all", "re", "i", "m", "s", "cased", "base64", "base64offset", "wide", "utf16", "utf16le", "utf16be", "windash", "cidr", "lt", "lte", "gt", "gte", "exists", "fieldref", "neq"];

    static Test Field(string key, YamlNode node)
    {
        var parts = key.Split('|');
        var field = parts[0];
        var mods = parts[1..];
        if (mods.FirstOrDefault(x => !Known.Contains(x)) is { } bad)
            throw new RuleError(bad == "expand" ? "« expand » demande des valeurs propres à ton entreprise : remplace-le par les vraies valeurs pour tester." : $"Modificateur inconnu : {bad}");
        var values = node switch
        {
            YamlScalarNode s => [s],
            YamlSequenceNode l => l.Children.Select(c => c as YamlScalarNode ?? throw new RuleError($"Valeur illisible pour « {key} ».")).ToList(),
            _ => throw new RuleError($"Valeur illisible pour « {key} »."),
        };
        if (values.Count == 0) throw new RuleError($"Aucune valeur pour « {key} ».");
        bool Has(string x) => mods.Contains(x);
        var tests = values.Select(v => Value(field, mods, v, key)).ToArray();
        Test test = Has("all") ? e => { foreach (var t in tests) if (!t(e)) return false; return true; }
                               : e => { foreach (var t in tests) if (t(e)) return true; return false; };
        return Has("neq") ? e => !test(e) : test;
    }

    static Test Value(string field, string[] mods, YamlScalarNode node, string key)
    {
        bool Has(string x) => mods.Contains(x);
        var value = node.Value ?? "";
        Test On(Func<string, bool> ok) => field == ""
            ? e => ok(e.Raw) || e.Fields.Values.Any(l => l.Any(ok))
            : e => { if (e.Fields.TryGetValue(field, out var l)) foreach (var v in l) if (ok(v)) return true; return false; };

        if (Has("exists"))
        {
            if (!bool.TryParse(value, out var want)) throw new RuleError($"« {key} » attend true ou false.");
            return e => e.Fields.ContainsKey(field) == want;
        }
        if (IsNull(node)) return e => !e.Fields.TryGetValue(field, out var l) || l.All(x => x == "");
        if (Has("fieldref"))
        {
            var cmp = Has("cased") ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
            Func<string, string, bool> ok = Has("contains") ? (a, b) => a.Contains(b, cmp) : Has("startswith") ? (a, b) => a.StartsWith(b, cmp) : Has("endswith") ? (a, b) => a.EndsWith(b, cmp) : (a, b) => a.Equals(b, cmp);
            return e => e.Fields.TryGetValue(field, out var a) && e.Fields.TryGetValue(value, out var b) && a.Any(x => b.Any(y => ok(x, y)));
        }
        if (mods.FirstOrDefault(x => x is "lt" or "lte" or "gt" or "gte") is { } op)
        {
            if (!Number(value, out var limit)) throw new RuleError($"« {key} » attend un nombre.");
            return On(v => Number(v, out var n) && op switch { "lt" => n < limit, "lte" => n <= limit, "gt" => n > limit, _ => n >= limit });
        }
        if (Has("cidr"))
        {
            if (!IPNetwork.TryParse(value, out var net)) throw new RuleError($"Réseau invalide : {value}");
            return On(v => IPAddress.TryParse(v, out var ip) && net.Contains(ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip));
        }
        if (Has("re"))
        {
            var o = RegexOptions.CultureInvariant | (Has("i") ? RegexOptions.IgnoreCase : 0) | (Has("m") ? RegexOptions.Multiline : 0) | (Has("s") ? RegexOptions.Singleline : 0);
            Regex rx;
            try { rx = new(value, o | RegexOptions.NonBacktracking); }
            catch (ArgumentException ex) when (ex is RegexParseException) { throw new RuleError($"Expression régulière invalide : {ex.Message}"); }
            catch (Exception ex) when (ex is NotSupportedException or ArgumentException) { rx = new(value, o, TimeSpan.FromSeconds(1)); }   // lookaheads and the like
            return On(rx.IsMatch);
        }

        // text: the encodings in the order they are written, then where it must be
        List<string> texts = [value];
        var literal = false;       // once encoded, * and ? are ordinary characters
        Encoding enc = Encoding.UTF8;
        var bom = false;
        foreach (var x in mods)
            switch (x)
            {
                case "windash": texts = texts.SelectMany(Dashes).Distinct().ToList(); break;
                case "wide" or "utf16le": enc = Encoding.Unicode; break;
                case "utf16be": enc = Encoding.BigEndianUnicode; break;
                case "utf16": enc = Encoding.Unicode; bom = true; break;
                case "base64" or "base64offset":
                    texts = texts.SelectMany(t => { byte[] b = [.. bom ? enc.GetPreamble() : [], .. enc.GetBytes(t)]; return x == "base64" ? [Convert.ToBase64String(b)] : Offsets(b); }).ToList();
                    literal = true;
                    break;
            }
        if (enc != Encoding.UTF8 && !literal) throw new RuleError($"« {key} » : l'encodage UTF-16 doit être suivi de base64 ou base64offset.");
        var tests = texts.Select(t =>
        {
            if (literal) t = t.Replace("*", "\\*").Replace("?", "\\?");
            return Pattern(t, Has("cased") || literal, Has("contains") || Has("endswith"), Has("contains") || Has("startswith"));
        }).ToArray();
        return On(v => { foreach (var t in tests) if (t(v)) return true; return false; });
    }

    static bool Number(string s, out double n) => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out n);

    static IEnumerable<string> Dashes(string s) => new[] { s }.Concat(new[] { "-", "/", "–", "—", "―" }.Select(d => Regex.Replace(s, @"\B[-/]\b", d)));

    /// <summary>The three ways a text shows up inside a longer base64 text.</summary>
    static IEnumerable<string> Offsets(byte[] b)
    {
        for (var i = 0; i < 3; i++)
        {
            var t = Convert.ToBase64String([.. new byte[i], .. b]);
            var from = i switch { 0 => 0, 1 => 2, _ => 3 };
            var drop = ((b.Length + i) % 3) switch { 0 => 0, 1 => 3, _ => 2 };
            if (t.Length - drop > from) yield return t[from..^drop];
        }
    }

    /// <summary>Sigma text: * and ? are wildcards, \ escapes a wildcard (and a \ placed before one), otherwise it is a plain backslash.</summary>
    /// <param name="before">Anything may come before; <paramref name="after"/>: after. Not written as stars in the text: a final \ would escape them.</param>
    static Func<string, bool> Pattern(string p, bool cased, bool before = false, bool after = false)
    {
        List<string> parts = before ? ["", ""] : [""];       // between the stars
        var single = false;
        var rx = new StringBuilder(before ? "^.*" : "^");
        for (var i = 0; i < p.Length; i++)
        {
            var c = p[i];
            var next = i + 1 < p.Length ? p[i + 1] : '\0';
            if (c == '\\' && (next is '*' or '?' || next == '\\' && i + 2 < p.Length && p[i + 2] is '*' or '?' or '\\')) { c = next; i++; }
            else if (c == '*') { parts.Add(""); rx.Append(".*"); continue; }
            else if (c == '?') { single = true; rx.Append('.'); continue; }
            parts[^1] += c;
            rx.Append(Regex.Escape(c.ToString()));
        }
        if (after) { parts.Add(""); rx.Append(".*"); }
        var cmp = cased ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        if (!single)       // the usual shapes, without a regular expression
        {
            if (parts.Count == 1) return v => v.Equals(parts[0], cmp);
            var (a, z) = (parts[0], parts[^1]);
            var mid = parts[1..^1].Where(x => x != "").ToArray();
            return v =>
            {
                if (v.Length < a.Length + z.Length || !v.StartsWith(a, cmp) || !v.EndsWith(z, cmp)) return false;
                int at = a.Length, end = v.Length - z.Length;
                foreach (var x in mid)
                {
                    var f = v.AsSpan(at, end - at).IndexOf(x, cmp);
                    if (f < 0) return false;
                    at += f + x.Length;
                }
                return true;
            };
        }
        var r = new Regex(rx.Append(@"\z").ToString(), RegexOptions.NonBacktracking | RegexOptions.Singleline | RegexOptions.CultureInvariant | (cased ? 0 : RegexOptions.IgnoreCase));
        return r.IsMatch;
    }

    // ------------------------------------------------------------------ condition

    sealed class Condition(string text, Dictionary<string, Test> selections)
    {
        readonly List<string> _t = Regex.Matches(text, @"[()|]|[^\s()|]+").Select(m => m.Value).ToList();
        int _i;
        string Now => _i < _t.Count ? _t[_i] : "";
        bool Take(string w) { if (!Now.Equals(w, StringComparison.OrdinalIgnoreCase)) return false; _i++; return true; }

        public Test Read()
        {
            if (_t.Count > 1000) throw new RuleError("Condition trop longue.");
            if (_t.Contains("|")) throw new RuleError("Les conditions avec « | count() » ne peuvent pas être testées ici.");
            var r = Or();
            return _i == _t.Count ? r : throw new RuleError($"Condition illisible près de « {Now} ».");
        }
        Test Or() { var a = And(); while (Take("or")) { var (x, y) = (a, And()); a = e => x(e) || y(e); } return a; }
        Test And() { var a = Not(); while (Take("and")) { var (x, y) = (a, Not()); a = e => x(e) && y(e); } return a; }
        Test Not()
        {
            if (Take("not")) { var x = Not(); return e => !x(e); }
            if (Take("(")) { var x = Or(); return Take(")") ? x : throw new RuleError("Il manque une parenthèse dans la condition."); }
            var w = Now;
            if (w is "" or ")") throw new RuleError("Condition incomplète.");
            _i++;
            if (Take("of"))
            {
                var name = Now;
                _i++;
                var set = selections.Where(s => name == "them" ? !s.Key.StartsWith('_') : Pattern(name, true)(s.Key)).Select(s => s.Value).ToArray();
                if (set.Length == 0) throw new RuleError($"Aucune sélection ne correspond à « {name} ».");
                if (w == "all") return e => set.All(t => t(e));
                if (!int.TryParse(w == "any" ? "1" : w, out var n) || n < 1) throw new RuleError($"Condition illisible près de « {w} of ».");
                return e => { var k = 0; foreach (var t in set) if (t(e) && ++k >= n) return true; return false; };
            }
            return selections.TryGetValue(w, out var sel) ? sel : throw new RuleError($"La condition utilise « {w} », qui n'existe pas dans « detection ».");
        }
    }

    // ------------------------------------------------------------------ log source

    static readonly Dictionary<string, int[]> Sysmon = new()
    {
        ["process_creation"] = [1], ["file_change"] = [2], ["network_connection"] = [3], ["sysmon_status"] = [4, 16], ["process_termination"] = [5], ["driver_load"] = [6], ["image_load"] = [7],
        ["create_remote_thread"] = [8], ["raw_access_thread"] = [9], ["process_access"] = [10], ["file_event"] = [11], ["registry_add"] = [12], ["registry_delete"] = [12], ["registry_set"] = [13],
        ["registry_rename"] = [14], ["registry_event"] = [12, 13, 14], ["create_stream_hash"] = [15], ["pipe_created"] = [17, 18], ["wmi_event"] = [19, 20, 21], ["dns_query"] = [22],
        ["file_delete"] = [23, 26], ["clipboard_capture"] = [24], ["process_tampering"] = [25], ["file_block_executable"] = [27], ["file_block_shredding"] = [28], ["file_executable_detected"] = [29], ["sysmon_error"] = [255],
    };
    static readonly Dictionary<string, int[]> PowerShell = new() { ["ps_module"] = [4103], ["ps_script"] = [4104], ["ps_classic_start"] = [400], ["ps_classic_provider_start"] = [600] };
    static readonly Dictionary<string, string> Channels = new()
    {
        ["security"] = "Security", ["system"] = "System", ["application"] = "Application", ["sysmon"] = "Microsoft-Windows-Sysmon/Operational", ["powershell"] = "Microsoft-Windows-PowerShell/Operational",
        ["powershell-classic"] = "Windows PowerShell", ["taskscheduler"] = "Microsoft-Windows-TaskScheduler/Operational", ["windefend"] = "Microsoft-Windows-Windows Defender/Operational",
    };

    static bool? LogSource(Rule r, Event e)
    {
        var channel = e.First("Channel") ?? "";
        if (Channels.TryGetValue(r.Service, out var want)) return channel == "" ? null : channel.Equals(want, StringComparison.OrdinalIgnoreCase);
        if (r.Product != "windows" || !int.TryParse(e.First("EventID"), out var id)) return null;
        if (PowerShell.TryGetValue(r.Category, out var ps)) return ps.Contains(id);
        if (!Sysmon.TryGetValue(r.Category, out var ids)) return null;
        if (id == 4688 && r.Category == "process_creation") return true;
        return ids.Contains(id) && (channel == "" || channel.Contains("Sysmon", StringComparison.OrdinalIgnoreCase));
    }
}
