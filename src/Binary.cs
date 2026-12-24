using System.Buffers.Binary;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text;

namespace CamraClient;

public sealed record BinSection(string Name, uint Rva, uint VirtualSize, uint Offset, uint Size, double Entropy, string Flags);
public sealed record BinImport(string Dll, List<string> Functions, bool Delay);
public sealed record BinExport(string Name, int Ordinal, uint Rva, string Forward);
/// <param name="Encoding">ascii | utf16</param>
public sealed record BinString(string Text, uint Offset, string Section, string Encoding);
/// <param name="Intact">The file is exactly the one that was signed. null = not known (algorithm not read).</param>
/// <param name="Trusted">What Windows says of the certificate chain (no network). null = not asked (other systems).</param>
public sealed record BinSignature(string Subject, string Issuer, string Thumbprint, DateTime From, DateTime To, string Algorithm, bool? Intact, bool? Trusted);
public sealed record BinResource(string Type, string Name, uint Rva, uint Size, double Entropy);
public sealed record BinOverlay(uint Offset, uint Size, double Entropy);

/// <summary>
/// What a file says about itself, read without ever running it (idea 70). Windows programs (PE) are read in full; any other file gives
/// its hashes, its strings and its entropy. The file is hostile by nature: every read is checked, every list is bounded, and a damaged
/// part is told in <see cref="Warnings"/> instead of stopping the rest. Its texts are data: Reverse.cs frames them before a model sees them.
/// </summary>
public sealed class BinaryReport
{
    public string Name = "", Path = "", Md5 = "", Sha1 = "", Sha256 = "", Imphash = "";
    public long Size;
    public string Kind = "";            // pe | elf | macho | zip | … | "" (unknown)
    public string Arch = "";            // x64 | x86 | arm64 | …
    public string Type = "";            // exe | dll | driver
    public string Subsystem = "";
    public ulong ImageBase;
    public uint EntryPoint, ImageSize, Timestamp;
    public bool Reproducible;           // the timestamp is a hash, not a date
    public string Linker = "", Pdb = "", Level = "";  // Level: requestedExecutionLevel of the manifest
    public Dictionary<string, bool> Protections = new();
    public List<BinSection> Sections = [];
    public List<BinImport> Imports = [];
    public List<BinExport> Exports = [];
    public List<BinString> Strings = [];
    public bool StringsCut;
    public BinSignature? Signature;
    public Dictionary<string, string> Version = new();
    public List<BinResource> Resources = [];
    public BinOverlay? Overlay;
    public List<uint> TlsCallbacks = [];
    /// <summary>null = not a .NET program; else its target framework, its references…</summary>
    public Dictionary<string, string>? DotNet;
    public double Entropy;
    public double[] EntropyMap = [];    // the file cut in 128 equal parts
    public List<string> Warnings = [];

    internal byte[] Data = [];
    internal Dictionary<uint, string> Iat = new();             // rva of an import slot -> dll!function
    internal (uint Rva, uint Size) Pdata;
    internal ProgramCode? Code;                                // Code.cs, on demand

    internal BinSection? SectionAt(uint rva) => Sections.Find(s => rva >= s.Rva && rva - s.Rva < Math.Max(s.VirtualSize, s.Size));
    /// <summary>Position in the file of an address, or -1.</summary>
    internal int Offset(uint rva)
    {
        foreach (var s in Sections)
            if (rva >= s.Rva && rva - s.Rva < s.Size && s.Offset + (long)(rva - s.Rva) < Data.Length) return (int)(s.Offset + (rva - s.Rva));
        return Sections.Count > 0 && rva < Sections.Min(s => s.Rva) && rva < Data.Length ? (int)rva : -1; // headers
    }
    internal uint? Rva(uint offset) => Sections.Find(s => offset >= s.Offset && offset - s.Offset < s.Size) is { } x ? x.Rva + (offset - x.Offset) : null;
}

public static class Binary
{
    public const long MaxFile = 256_000_000;
    const int MaxStrings = 60_000, MaxText = 1000, MaxFunctions = 60_000;

    static readonly List<(string Key, BinaryReport Report)> Cache = [];

    /// <summary>The report of a file; the last ones are kept as long as the file does not change. Throws with a message for the user.</summary>
    public static BinaryReport Read(string path)
    {
        var info = new FileInfo(path);
        if (!info.Exists) throw new Exception("Fichier introuvable : " + path);
        if (info.Length > MaxFile) throw new Exception("Fichier trop gros (256 Mo max).");
        if (info.Length == 0) throw new Exception("Ce fichier est vide.");
        var key = $"{info.FullName}|{info.Length}|{info.LastWriteTimeUtc.Ticks}";
        lock (Cache)
        {
            if (Cache.Find(c => c.Key == key).Report is { } known) return known;
            byte[] data;
            using (var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                data = new byte[f.Length];
                f.ReadExactly(data);
            }
            var r = Read(info.Name, data);
            r.Path = info.FullName;
            if (r.Signature is { } sig && OperatingSystem.IsWindows()) r.Signature = sig with { Trusted = Authenticode.Trusted(info.FullName) };
            Cache.Insert(0, (key, r));
            if (Cache.Count > 3) Cache.RemoveAt(3);
            return r;
        }
    }

    public static BinaryReport Read(string name, byte[] data)
    {
        var r = new BinaryReport
        {
            Name = name, Data = data, Size = data.LongLength,
            Md5 = Convert.ToHexStringLower(MD5.HashData(data)), Sha1 = Convert.ToHexStringLower(SHA1.HashData(data)), Sha256 = Convert.ToHexStringLower(SHA256.HashData(data)),
            Entropy = EntropyOf(data),
        };
        var step = Math.Max(1, (data.Length + 127) / 128);
        r.EntropyMap = Enumerable.Range(0, (data.Length + step - 1) / step).Select(i => EntropyOf(data.AsSpan(i * step, Math.Min(step, data.Length - i * step)))).ToArray();
        r.Kind = KindOf(data);
        if (r.Kind == "pe") try { Pe(r); } catch (Exception ex) when (ex is BadFile or OverflowException or ArgumentException) { r.Warnings.Add("En-têtes du programme abîmés."); }
        FindStrings(r);
        return r;
    }

    static string KindOf(byte[] d)
    {
        bool At(int o, params byte[] m) => d.Length >= o + m.Length && d.AsSpan(o, m.Length).SequenceEqual(m);
        if (At(0, 0x4D, 0x5A) && d.Length > 0x40 && BinaryPrimitives.ReadInt32LittleEndian(d.AsSpan(0x3C)) is var pe and > 0 && pe < d.Length - 24 && At(pe, 0x50, 0x45, 0, 0)) return "pe";
        if (At(0, 0x4D, 0x5A)) return "dos";
        if (At(0, 0x7F, 0x45, 0x4C, 0x46)) return "elf";
        if (At(0, 0xCF, 0xFA, 0xED, 0xFE) || At(0, 0xCE, 0xFA, 0xED, 0xFE) || At(0, 0xCA, 0xFE, 0xBA, 0xBE)) return "macho";
        if (At(0, 0x50, 0x4B, 3, 4)) return "zip";
        if (At(0, 0x25, 0x50, 0x44, 0x46)) return "pdf";
        if (At(0, 0x89, 0x50, 0x4E, 0x47)) return "png";
        if (At(0, 0x4D, 0x44, 0x4D, 0x50)) return "minidump";
        if (At(0, 0xD0, 0xCF, 0x11, 0xE0)) return "ole";
        if (At(0, 0x1F, 0x8B)) return "gzip";
        if (At(0, 0x37, 0x7A, 0xBC, 0xAF)) return "7z";
        return "";
    }

    internal static double EntropyOf(ReadOnlySpan<byte> d)
    {
        if (d.Length == 0) return 0;
        Span<int> n = stackalloc int[256];
        foreach (var b in d) n[b]++;
        double e = 0;
        foreach (var c in n) if (c > 0) { var p = (double)c / d.Length; e -= p * Math.Log2(p); }
        return Math.Round(e, 2);
    }

    // ------------------------------------------------------------------ PE

    sealed class BadFile : Exception;

    readonly struct Bytes(byte[] d)
    {
        ReadOnlySpan<byte> At(long o, int n) => o >= 0 && o + n <= d.Length ? d.AsSpan((int)o, n) : throw new BadFile();
        public ushort U16(long o) => BinaryPrimitives.ReadUInt16LittleEndian(At(o, 2));
        public uint U32(long o) => BinaryPrimitives.ReadUInt32LittleEndian(At(o, 4));
        public ulong U64(long o) => BinaryPrimitives.ReadUInt64LittleEndian(At(o, 8));
        public ReadOnlySpan<byte> Span(long o, long n) => n is >= 0 and < int.MaxValue ? At(o, (int)n) : throw new BadFile();
        /// <summary>Text up to a zero byte; what is not printable is shown as a dot.</summary>
        public string Z(long o, int max = 512)
        {
            var sb = new StringBuilder();
            for (; sb.Length < max && o < d.Length && o >= 0 && d[o] != 0; o++) sb.Append(d[o] is >= 32 and < 127 ? (char)d[o] : '.');
            return sb.ToString();
        }
    }

    static void Pe(BinaryReport r)
    {
        var b = new Bytes(r.Data);
        long pe = b.U32(0x3C), opt = pe + 24;
        var machine = b.U16(pe + 4);
        r.Arch = machine switch { 0x8664 => "x64", 0x14C => "x86", 0xAA64 => "arm64", 0x1C0 or 0x1C4 => "arm", _ => $"0x{machine:x}" };
        int count = b.U16(pe + 6), optSize = b.U16(pe + 20), flags = b.U16(pe + 22);
        r.Timestamp = b.U32(pe + 8);
        var plus = b.U16(opt) == 0x20B;
        r.Linker = $"{r.Data[opt + 2]}.{r.Data[opt + 3]}";
        r.EntryPoint = b.U32(opt + 16);
        r.ImageBase = plus ? b.U64(opt + 24) : b.U32(opt + 28);
        r.ImageSize = b.U32(opt + 56);
        var sub = b.U16(opt + 68);
        r.Subsystem = sub switch { 1 => "native", 2 => "gui", 3 => "console", >= 10 and <= 13 => "efi", _ => sub.ToString() };
        r.Type = (flags & 0x2000) != 0 ? "dll" : sub == 1 ? "driver" : "exe";
        var dllc = b.U16(opt + 70);
        r.Protections = new()
        {
            ["aslr"] = (dllc & 0x40) != 0, ["dep"] = (dllc & 0x100) != 0, ["cfg"] = (dllc & 0x4000) != 0,
            ["seh"] = (dllc & 0x400) == 0, ["integrity"] = (dllc & 0x80) != 0,
        };
        if (plus) r.Protections["highentropy"] = (dllc & 0x20) != 0;

        var table = opt + optSize;
        long end = 0;
        for (var i = 0; i < Math.Min(count, 96); i++)
        {
            var o = table + i * 40;
            var nameBytes = b.Span(o, 8);
            uint vsize = b.U32(o + 8), rva = b.U32(o + 12), size = b.U32(o + 16), offset = b.U32(o + 20), c = b.U32(o + 36);
            var name = new string(nameBytes.ToArray().TakeWhile(x => x != 0).Select(x => x is >= 32 and < 127 ? (char)x : '.').ToArray());
            if (offset + (long)size > r.Data.Length) { r.Warnings.Add($"La section {name} dépasse la fin du fichier."); size = offset < r.Data.Length ? (uint)(r.Data.Length - offset) : 0; }
            var perms = ((c & 0x40000000) != 0 ? "r" : "") + ((c & 0x80000000) != 0 ? "w" : "") + ((c & 0x20000000) != 0 ? "x" : "");
            r.Sections.Add(new(name, rva, vsize, offset, size, size == 0 ? 0 : EntropyOf(r.Data.AsSpan((int)offset, (int)size)), perms));
            end = Math.Max(end, offset + (long)size);
        }

        var dirs = opt + (plus ? 112 : 96);
        var dirCount = Math.Min(16, b.U32(dirs - 4));
        (uint Rva, uint Size) Dir(int i) => i < dirCount ? (b.U32(dirs + i * 8), b.U32(dirs + i * 8 + 4)) : (0, 0);
        void Part(int i, string what, Action<uint, uint> read)
        {
            try
            {
                var (rva, size) = Dir(i);
                if (rva != 0) read(rva, size);
            }
            catch (Exception ex) when (ex is BadFile or OverflowException or ArgumentException or BadImageFormatException or CryptographicException) { r.Warnings.Add(what + " : illisible ou abîmé."); }
        }
        long Off(uint rva) => r.Offset(rva) is var o and >= 0 ? o : throw new BadFile();

        Part(1, "Imports", (rva, _) => ReadImports(r, b, Off, plus, Off(rva), 20, false));
        Part(13, "Imports différés", (rva, _) => ReadImports(r, b, Off, plus, Off(rva), 32, true));
        r.Imphash = Imphash(r.Imports);
        Part(0, "Exports", (rva, size) => ReadExports(r, b, Off, rva, size));
        Part(2, "Ressources", (rva, _) => ReadResources(r, b, Off, Off(rva)));
        Part(3, "Table des fonctions", (rva, size) => r.Pdata = (rva, size));
        Part(6, "Informations de débogage", (rva, size) =>
        {
            for (long o = Off(rva), e = o + Math.Min(size, 28 * 64); o + 28 <= e; o += 28)
            {
                var type = b.U32(o + 12);
                if (type == 16) r.Reproducible = true;
                if (type == 2 && b.U32(o + 24) is var p and > 0 && b.U32(p) == 0x53445352) r.Pdb = b.Z(p + 24); // RSDS
            }
        });
        Part(9, "TLS", (rva, _) =>
        {
            var o = Off(rva);
            var list = plus ? b.U64(o + 24) : b.U32(o + 12);
            if (list <= r.ImageBase) return;
            for (var p = Off((uint)(list - r.ImageBase)); r.TlsCallbacks.Count < 64; p += plus ? 8 : 4)
            {
                var a = plus ? b.U64(p) : b.U32(p);
                if (a <= r.ImageBase) break;
                r.TlsCallbacks.Add((uint)(a - r.ImageBase));
            }
        });
        Part(14, ".NET", (_, _) => r.DotNet = Managed.Describe(r.Data));
        Part(4, "Signature", (offset, size) => // the one directory given as a position in the file
        {
            if (size < 8 || offset + (long)size > r.Data.Length) throw new BadFile();
            var len = b.U32(offset);
            r.Signature = Authenticode.Read(r.Data, b.Span(offset + 8, Math.Min(len, size) - 8).ToArray(), (int)opt + 64, (int)dirs + 32, (int)offset, (int)size);
            if (end == offset) end = offset + (long)size;
            else if (end < offset) r.Overlay = new((uint)end, (uint)(offset - end), EntropyOf(r.Data.AsSpan((int)end, (int)(offset - end))));
        });
        if (r.Overlay == null && end > 0 && end < r.Data.Length)
            r.Overlay = new((uint)end, (uint)(r.Data.Length - end), EntropyOf(r.Data.AsSpan((int)end)));
    }

    static void ReadImports(BinaryReport r, Bytes b, Func<uint, long> off, bool plus, long at, int entry, bool delay)
    {
        var total = r.Imports.Sum(i => i.Functions.Count);
        for (var n = 0; n < 1024; n++, at += entry)
        {
            uint names, dll, slots;
            if (delay)
            {
                (dll, slots, names) = (b.U32(at + 4), b.U32(at + 12), b.U32(at + 16));
                if (dll != 0 && (b.U32(at) & 1) == 0) return; // very old format, with addresses instead of rva
            }
            else (names, dll, slots) = (b.U32(at), b.U32(at + 12), b.U32(at + 16));
            if (dll == 0) return;
            var one = new BinImport(b.Z(off(dll), 260), [], delay);
            r.Imports.Add(one);
            var thunk = off(names != 0 ? names : slots);
            for (uint i = 0; ; i++)
            {
                if (++total > MaxFunctions) { r.Warnings.Add("Trop de fonctions importées : liste coupée."); return; }
                var v = plus ? b.U64(thunk + i * 8) : b.U32(thunk + i * 4);
                if (v == 0) break;
                var byOrdinal = plus ? v >> 63 != 0 : v >> 31 != 0;
                var name = byOrdinal ? "#" + (v & 0xFFFF) : b.Z(off((uint)v) + 2);
                one.Functions.Add(name);
                r.Iat[slots + i * (plus ? 8u : 4u)] = one.Dll + "!" + name;
            }
        }
    }

    /// <summary>The usual "imphash": the same list of imports gives the same value in every tool (imports by number of the two libraries it names are the exception).</summary>
    static string Imphash(List<BinImport> imports)
    {
        var all = imports.Where(i => !i.Delay).SelectMany(i =>
        {
            var dll = i.Dll.ToLowerInvariant();
            if (Path.GetExtension(dll) is ".dll" or ".sys" or ".ocx") dll = Path.GetFileNameWithoutExtension(dll);
            return i.Functions.Select(f => dll + "." + (f.StartsWith('#') ? "ord" + f[1..] : f.ToLowerInvariant()));
        }).ToList();
        return all.Count == 0 ? "" : Convert.ToHexStringLower(MD5.HashData(Encoding.ASCII.GetBytes(string.Join(",", all))));
    }

    static void ReadExports(BinaryReport r, Bytes b, Func<uint, long> off, uint rva, uint size)
    {
        var o = off(rva);
        uint first = b.U32(o + 16), count = Math.Min(b.U32(o + 20), MaxFunctions), named = Math.Min(b.U32(o + 24), MaxFunctions);
        if (count == 0) return;
        var functions = off(b.U32(o + 28));
        var names = new Dictionary<uint, string>();
        if (named > 0)
        {
            long n = off(b.U32(o + 32)), ords = off(b.U32(o + 36));
            for (uint i = 0; i < named; i++) names.TryAdd(b.U16(ords + i * 2), b.Z(off(b.U32(n + i * 4)), 1024));
        }
        for (uint i = 0; i < count; i++)
        {
            var f = b.U32(functions + i * 4);
            if (f != 0) r.Exports.Add(new(names.GetValueOrDefault(i, ""), (int)(first + i), f, f >= rva && f < rva + size ? b.Z(off(f)) : ""));
        }
    }

    static readonly Dictionary<uint, string> ResourceTypes = new()
    {
        [1] = "curseur", [2] = "bitmap", [3] = "icône", [4] = "menu", [5] = "dialogue", [6] = "textes", [9] = "raccourcis", [10] = "données", [11] = "messages",
        [12] = "curseurs", [14] = "icônes", [16] = "version", [23] = "html", [24] = "manifeste",
    };

    static void ReadResources(BinaryReport r, Bytes b, Func<uint, long> off, long root)
    {
        string Id(uint v) { if ((v & 0x80000000) == 0) return v.ToString(); var p = root + (v & 0x7FFFFFFF); return Clean(Encoding.Unicode.GetString(b.Span(p + 2, Math.Min(b.U16(p), (ushort)200) * 2))); }
        IEnumerable<(uint Id, uint To)> Entries(long dir)
        {
            var n = Math.Min(b.U16(dir + 12) + b.U16(dir + 14), 2000);
            for (var i = 0; i < n; i++) yield return (b.U32(dir + 16 + i * 8), b.U32(dir + 20 + i * 8));
        }
        foreach (var (type, names) in Entries(root))
        {
            if ((names & 0x80000000) == 0) continue;
            foreach (var (name, langs) in Entries(root + (names & 0x7FFFFFFF)))
            {
                if ((langs & 0x80000000) == 0) continue;
                foreach (var (_, leaf) in Entries(root + (langs & 0x7FFFFFFF)).Take(1))
                {
                    if ((leaf & 0x80000000) != 0 || r.Resources.Count >= 2000) continue;
                    uint rva = b.U32(root + leaf), size = b.U32(root + leaf + 4);
                    if (r.Offset(rva) is var at && (at < 0 || at + (long)size > r.Data.Length)) continue;
                    var data = b.Span(at, size);
                    r.Resources.Add(new(ResourceTypes.GetValueOrDefault(type) ?? Id(type), Id(name), rva, size, EntropyOf(data)));
                    if (type == 16 && r.Version.Count == 0) ReadVersion(r, data);
                    if (type == 24 && r.Level == "" && System.Text.RegularExpressions.Regex.Match(Encoding.UTF8.GetString(data[..Math.Min(data.Length, 100_000)]), "requestedExecutionLevel[^>]*?level\\s*=\\s*[\"'](\\w+)") is { Success: true } m)
                        r.Level = m.Groups[1].Value;
                }
            }
        }
    }

    /// <summary>The key / value pairs of VS_VERSION_INFO. Its blocks are nested, all with the same header: only the texts matter here.</summary>
    static void ReadVersion(BinaryReport r, ReadOnlySpan<byte> d)
    {
        string[] keys = ["CompanyName", "FileDescription", "FileVersion", "InternalName", "LegalCopyright", "OriginalFilename", "ProductName", "ProductVersion", "Comments"];
        foreach (var key in keys)
        {
            var at = d.IndexOf(Encoding.Unicode.GetBytes(key + "\0"));
            if (at < 6) continue;
            var chars = BinaryPrimitives.ReadUInt16LittleEndian(d[(at - 4)..]);
            var p = at + (key.Length + 1) * 2;
            p = (p + 3) & ~3;
            var text = new StringBuilder();
            for (var i = 0; i < Math.Min((int)chars, 400) && p + 1 < d.Length; i++, p += 2)
            {
                var c = (char)BinaryPrimitives.ReadUInt16LittleEndian(d[p..]);
                if (c == 0) break;
                text.Append(c);
            }
            if (Clean(text.ToString()).Trim() is { Length: > 0 } v) r.Version[key] = v;
        }
    }

    internal static string Clean(string s) => new(s.Select(c => char.IsControl(c) || char.IsSurrogate(c) || c is '\uFFFE' or '\uFFFF' or (>= '\u202A' and <= '\u202E') or (>= '\u2066' and <= '\u2069') ? '.' : c).ToArray());

    // ------------------------------------------------------------------ strings

    static bool Printable(byte c) => c is >= 32 and < 127 or 9;

    static void FindStrings(BinaryReport r)
    {
        const int min = 5;
        var d = r.Data;
        void Add(int start, string text, string encoding)
        {
            if (r.Strings.Count >= MaxStrings) { r.StringsCut = true; return; }
            r.Strings.Add(new(text.Replace('\t', ' '), (uint)start, r.Sections.Find(s => start >= s.Offset && start - s.Offset < s.Size)?.Name ?? "", encoding));
        }
        for (var i = 0; i < d.Length && !r.StringsCut;)
        {
            if (!Printable(d[i])) { i++; continue; }
            if (i + 1 < d.Length && d[i + 1] == 0) // UTF-16: a letter, a zero, a letter…
            {
                var w = i;
                while (w + 1 < d.Length && d[w + 1] == 0 && (Printable(d[w]) || d[w] >= 0xA0)) w += 2;
                if ((w - i) / 2 >= min) { Add(i, Encoding.Unicode.GetString(d, i, Math.Min(w - i, MaxText * 2)), "utf16"); i = w; continue; }
                i++;
                continue;
            }
            var a = i;
            while (a < d.Length && Printable(d[a])) a++;
            if (a - i >= min) Add(i, Encoding.ASCII.GetString(d, i, Math.Min(a - i, MaxText)), "ascii");
            // the last letter may be the first of a UTF-16 text
            i = a < d.Length && d[a] == 0 && a - i >= 1 ? Math.Max(i + 1, a - 1) : a;
        }
    }
}
