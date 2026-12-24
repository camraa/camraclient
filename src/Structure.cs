using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;

namespace CamraClient;

/// <summary>One field read in real bytes. Error: what does not match the description.</summary>
public sealed record FieldValue(string Path, long Offset, long Size, string Value, string Error, string Description);

/// <summary>
/// The description of a file format or of a message (idea 77, fields explained in docs/ANALYSIS_PROJECT.md) tried on real bytes: this is
/// what tells a right description from a guess. Nothing is run: only the types below exist.
/// </summary>
public static class Structure
{
    const int MaxValues = 5000, MaxDepth = 8;

    public sealed record Result(List<FieldValue> Fields, long Read, string Error)
    {
        public bool Ok => Error == "" && Fields.All(f => f.Error == "");
    }

    static readonly Dictionary<string, int> Numbers = new() { ["u8"] = 1, ["i8"] = 1, ["u16"] = 2, ["i16"] = 2, ["u32"] = 4, ["i32"] = 4, ["u64"] = 8, ["i64"] = 8, ["f32"] = 4, ["f64"] = 8 };

    sealed class Bad(string m) : Exception(m);

    public static Result Read(JsonObject structure, byte[] data)
    {
        var res = new List<FieldValue>();
        long at = 0, furthest = 0;
        var steps = 0;
        var error = "";
        try
        {
            if (structure["fields"] is not JsonArray { Count: > 0 } fields) throw new Bad("La structure n'a pas de champ.");
            Walk(fields, "", structure["endian"]?.ToString() == "be", new(), 0);
        }
        catch (Bad e) { error = e.Message; }
        return new(res, furthest, error);

        void Walk(JsonArray fields, string prefix, bool big, Dictionary<string, long> outer, int depth)
        {
            if (depth > MaxDepth) throw new Bad("Trop de structures imbriquées.");
            var known = new Dictionary<string, long>(outer); // fields of the parents can be named too
            foreach (var node in fields)
            {
                if (node is not JsonObject f) throw new Bad("Champ illisible.");
                if (++steps > 200_000) throw new Bad("Trop de répétitions : lecture arrêtée.");
                var name = f["name"]?.ToString() ?? "";
                if (name == "") throw new Bad("Un champ n'a pas de nom.");
                var path = prefix + name;
                var type = f["type"]?.ToString() ?? "";
                var be = f["endian"]?.ToString() is { Length: > 0 } e ? e == "be" : big;
                var about = f["description"]?.ToString() ?? "";
                var back = at;
                if (f["at"] is { } place) at = Number(place, known, path);
                if (at < 0 || at > data.Length) throw new Bad($"{path} : position {at} hors des données ({data.Length} octets).");
                if (type == "struct")
                {
                    if (f["fields"] is not JsonArray { Count: > 0 } inner) throw new Bad($"{path} : aucun champ dans cette structure.");
                    var rest = f["count"]?.ToString() == "rest";
                    var count = rest ? long.MaxValue : f["count"] is { } c ? Number(c, known, path) : 1;
                    if (count < 0) throw new Bad($"{path} : nombre négatif ({count}).");
                    for (long i = 0; i < count && !(rest && at >= data.Length); i++)
                    {
                        var before = at;
                        Walk(inner, f["count"] == null ? path + "." : $"{path}[{i}].", be, known, depth + 1);
                        if (rest && at == before) throw new Bad($"{path} : un élément vide se répète sans fin.");
                    }
                }
                else
                {
                    long size;
                    if (Numbers.TryGetValue(type, out var fix)) size = fix;
                    else if (type is "bytes" or "ascii" or "utf8" or "utf16") size = f["size"]?.ToString() == "rest" ? data.Length - at : f["size"] is { } s ? Number(s, known, path) : throw new Bad($"{path} : taille manquante.");
                    else throw new Bad($"{path} : type inconnu « {type} ».");
                    if (size < 0 || at + size > data.Length) throw new Bad($"{path} : {size} octets demandés à la position {at}, il en reste {data.Length - at}.");
                    var d = data.AsSpan((int)at, (int)size);
                    var (text, number) = Value(type, d, be);
                    if (number is { } n) known[name] = n;
                    var wrong = f["value"] is { } want && !Matches(type, want.ToString(), text, number, d) ? "attendu : " + want : "";
                    if (res.Count >= MaxValues) throw new Bad("Trop de champs : lecture arrêtée.");
                    res.Add(new(path, at, size, text, wrong, about));
                    at += size;
                }
                furthest = Math.Max(furthest, at);
                if (f["at"] != null) at = back; // a field found elsewhere does not move the reading
            }
        }
    }

    static (string, long?) Value(string type, ReadOnlySpan<byte> d, bool be)
    {
        long? n = type switch
        {
            "u8" => d[0], "i8" => (sbyte)d[0],
            "u16" => be ? BinaryPrimitives.ReadUInt16BigEndian(d) : BinaryPrimitives.ReadUInt16LittleEndian(d),
            "i16" => be ? BinaryPrimitives.ReadInt16BigEndian(d) : BinaryPrimitives.ReadInt16LittleEndian(d),
            "u32" => be ? BinaryPrimitives.ReadUInt32BigEndian(d) : BinaryPrimitives.ReadUInt32LittleEndian(d),
            "i32" => be ? BinaryPrimitives.ReadInt32BigEndian(d) : BinaryPrimitives.ReadInt32LittleEndian(d),
            "i64" => be ? BinaryPrimitives.ReadInt64BigEndian(d) : BinaryPrimitives.ReadInt64LittleEndian(d),
            _ => null,
        };
        if (n is { } v) return (v.ToString(CultureInfo.InvariantCulture), v);
        if (type == "u64")
        {
            var u = be ? BinaryPrimitives.ReadUInt64BigEndian(d) : BinaryPrimitives.ReadUInt64LittleEndian(d);
            return (u.ToString(CultureInfo.InvariantCulture), u <= long.MaxValue ? (long)u : -1);
        }
        if (type == "f32") return ((be ? BinaryPrimitives.ReadSingleBigEndian(d) : BinaryPrimitives.ReadSingleLittleEndian(d)).ToString(CultureInfo.InvariantCulture), null);
        if (type == "f64") return ((be ? BinaryPrimitives.ReadDoubleBigEndian(d) : BinaryPrimitives.ReadDoubleLittleEndian(d)).ToString(CultureInfo.InvariantCulture), null);
        if (type == "bytes") return (Convert.ToHexStringLower(d[..Math.Min(d.Length, 64)]) + (d.Length > 64 ? "…" : ""), null);
        var s = type == "ascii" ? Encoding.Latin1.GetString(d) : type == "utf8" ? Encoding.UTF8.GetString(d) : (be ? Encoding.BigEndianUnicode : Encoding.Unicode).GetString(d);
        s = Binary.Clean(s.TrimEnd('\0'));
        return (s.Length > 200 ? s[..200] + "…" : s, null);
    }

    static bool Matches(string type, string want, string text, long? number, ReadOnlySpan<byte> d)
    {
        if (Numbers.ContainsKey(type)) return number is { } n && Integer(want) is { } w ? n == w : want == text;
        if (type != "bytes") return want.TrimEnd('\0') == text;
        try { return d.SequenceEqual(Convert.FromHexString(want.Replace(" ", "").Replace("0x", ""))); } catch (FormatException) { return false; }
    }

    static long? Integer(string t) => t.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
        ? long.TryParse(t[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var h) ? h : null
        : long.TryParse(t, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : null;

    /// <summary>A number, the name of a field already read, or "name-4", "name*2".</summary>
    static long Number(JsonNode node, Dictionary<string, long> known, string path)
    {
        var t = node.ToString().Replace(" ", "");
        if (Integer(t) is { } v) return v;
        var i = t.IndexOfAny(['-', '+', '*']);
        var name = i > 0 ? t[..i] : t;
        if (!known.TryGetValue(name, out var n)) throw new Bad($"{path} : « {name} » n'est pas un champ numérique déjà lu.");
        if (i <= 0) return n;
        if (Integer(t[(i + 1)..]) is not { } k) throw new Bad($"{path} : « {t} » illisible.");
        try { return checked(t[i] == '-' ? n - k : t[i] == '+' ? n + k : n * k); } catch (OverflowException) { throw new Bad($"{path} : « {t} » est trop grand."); }
    }

    /// <summary>Samples typed or pasted: one message per line, in hexadecimal.</summary>
    public static List<byte[]> Hex(string text)
    {
        var res = new List<byte[]>();
        foreach (var line in text.Split('\n').Select(l => l.Trim()).Where(l => l != "").Take(200))
        {
            var t = System.Text.RegularExpressions.Regex.Replace(line, @"0x|\\x|[\s,:;-]", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            try { res.Add(Convert.FromHexString(t)); } catch (FormatException) { throw new Exception("Octets illisibles : écris un message par ligne, en hexadécimal."); }
        }
        return res;
    }

    /// <summary>What can be told of unknown bytes without a model: position by position on several samples, and the numbers that look like a length.</summary>
    public static JsonObject Clues(List<byte[]> samples)
    {
        var shortest = samples.Min(s => s.Length);
        var fix = new StringBuilder();
        if (samples.Count > 1) for (var i = 0; i < Math.Min(shortest, 64); i++) fix.Append(samples.All(s => s[i] == samples[0][i]) ? samples[0][i].ToString("x2") : "..").Append(' ');
        var lengths = new JsonArray();
        foreach (var (type, size, be) in new[] { ("u8", 1, false), ("u16", 2, false), ("u16", 2, true), ("u32", 4, false), ("u32", 4, true) })
            for (var o = 0; o + size <= Math.Min(shortest, 64) && lengths.Count < 12; o++)
            {
                long At(byte[] s) => long.Parse(Value(type, s.AsSpan(o, size), be).Item1, CultureInfo.InvariantCulture);
                var gap = samples[0].Length - At(samples[0]);
                // the same gap everywhere; one sample alone only proves something for an exact fit
                if (gap < 0 || gap > 64 || samples.Any(s => s.Length - At(s) != gap)) continue;
                if (samples.Select(s => s.Length).Distinct().Count() < 2 && gap != 0 && gap != o + size) continue;
                if (At(samples[0]) == 0) continue;
                lengths.Add($"position {o} : {type}{(size > 1 ? be ? " be" : " le" : "")} = taille totale{(gap > 0 ? $" - {gap}" : "")}");
            }
        return new JsonObject { ["samples"] = samples.Count, ["sizes"] = new JsonArray(samples.Take(20).Select(s => (JsonNode)s.Length).ToArray()), ["fixed"] = fix.ToString().TrimEnd(), ["lengths"] = lengths };
    }

    /// <summary>Classic view of bytes: position, hexadecimal, letters.</summary>
    public static string Dump(ReadOnlySpan<byte> d, long at = 0)
    {
        var sb = new StringBuilder();
        for (var i = 0; i < d.Length; i += 16)
        {
            var row = d[i..Math.Min(i + 16, d.Length)];
            sb.Append((at + i).ToString("x8")).Append("  ");
            for (var k = 0; k < 16; k++) sb.Append(k < row.Length ? row[k].ToString("x2") : "  ").Append(k == 7 ? "  " : " ");
            sb.Append(' ');
            foreach (var b in row) sb.Append(b is >= 32 and < 127 ? (char)b : '.');
            sb.Append('\n');
        }
        return sb.ToString();
    }
}
