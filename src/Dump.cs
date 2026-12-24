using System.Buffers.Binary;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace CamraClient;

/// <summary>A French sentence and what fills its {X}: translated by the page (I18N.f).</summary>
public sealed record Phrase(string Text, params string[] Args)
{
    public JsonObject ToJson() => new() { ["t"] = Text, ["a"] = new JsonArray(Args.Select(a => (JsonNode)a).ToArray()) };
    public override string ToString()
    {
        var i = 0;
        return Regex.Replace(Text, @"\{X\}", _ => i < Args.Length ? Args[i++] : "");
    }
}

/// <summary>A program, DLL or driver loaded when the dump was made.</summary>
public sealed record DumpModule(string Name, ulong Base, ulong Size)
{
    public bool Has(ulong a) => a >= Base && a - Base < Size;
}

/// <summary>
/// What a Windows crash dump says, read here without any other tool and without sending anything: a blue screen (kernel dump,
/// "PAGEDU64") or a program (minidump, "MDMP"). A dump comes from anywhere: every length and address in it is checked.
/// Dumps never need to be whole: without symbols the call stack is a guess, and is said to be one.
/// </summary>
public sealed class Dump
{
    public bool Kernel;
    public string Kind = "", Arch = "", Process = "", Windows = "", Name = "", Category = "";
    public uint Code;
    public DateTime? Date;
    public TimeSpan? Uptime;
    public string Confidence = "low";       // high, medium, low
    public string Suspect = "", Product = ""; // file at fault, and whose it is when known
    public bool Partial;                    // the drivers are not listed in this kind of dump
    public List<string> Params = new();
    public List<DumpModule> Modules = new();
    public List<string> Unloaded = new();
    public List<(string Name, ulong Value)> Registers = new();
    public List<(ulong Address, string Where)> Stack = new();
    public ulong Fault;                     // address of the instruction at fault
    public string FaultWhere = "";
    public Phrase Cause = new("");
    public List<Phrase> Advice = new();

    const int MaxStack = 1 << 20, MaxFrames = 24;

    // ------------------------------------------------------------------ reading

    sealed class Source(Stream s)
    {
        public long Length => s.Length;
        public byte[] At(long offset, long count)
        {
            if (offset < 0 || count < 0 || count > int.MaxValue || offset > s.Length || count > s.Length - offset) throw new InvalidDataException("Ce fichier de crash est incomplet ou abîmé.");
            var b = new byte[count];
            s.Position = offset;
            s.ReadExactly(b);
            return b;
        }
        public byte[] UpTo(long offset, long count) => offset < 0 || offset >= s.Length ? [] : At(offset, Math.Min(count, s.Length - offset));
        public uint U32(long o) => BinaryPrimitives.ReadUInt32LittleEndian(At(o, 4));
        public ulong U64(long o) => BinaryPrimitives.ReadUInt64LittleEndian(At(o, 8));
        /// <summary>Length in bytes, then UTF-16 text.</summary>
        public string Text(long o, int unit = 1)
        {
            var n = (long)U32(o) * unit;
            return n is 0 or > 65536 ? "" : Encoding.Unicode.GetString(UpTo(o + 4, n)).TrimEnd('\0');
        }
    }

    static ushort U16(byte[] b, int o) => BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(o));
    static uint U32(byte[] b, int o) => BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(o));
    static ulong U64(byte[] b, int o) => BinaryPrimitives.ReadUInt64LittleEndian(b.AsSpan(o));

    public static Dump Open(string path)
    {
        using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return Read(f);
    }

    public static Dump Read(Stream stream)
    {
        var s = new Source(stream);
        var sign = Encoding.Latin1.GetString(s.UpTo(0, 8));
        var d = new Dump();
        try
        {
            if (sign == "PAGEDU64") d.ReadKernel(s);
            else if (sign.StartsWith("MDMP", StringComparison.Ordinal)) d.ReadUser(s);
            else if (sign == "PAGEDUMP") throw new InvalidDataException("Ce fichier vient d'un Windows 32 bits, que CAMRA ne lit pas. WinDbg sait l'ouvrir.");
            else throw new InvalidDataException("Ce n'est pas un fichier de crash Windows (.dmp).");
        }
        catch (Exception ex) when (ex is EndOfStreamException or ArgumentException or IndexOutOfRangeException or OverflowException)
        {
            throw new InvalidDataException("Ce fichier de crash est incomplet ou abîmé.");
        }
        CrashCauses.Judge(d);
        return d;
    }

    // ------------------------------------------------------------------ blue screen

    void ReadKernel(Source s)
    {
        var h = s.At(0, 0x2000); // DUMP_HEADER64
        Kernel = true;
        var machine = U32(h, 0x30);
        Arch = machine switch { 0x8664 => "x64", 0xAA64 => "ARM64", _ => "" };
        Code = U32(h, 0x38);
        for (var i = 0; i < 4; i++) Params.Add(Hex(U64(h, 0x40 + 8 * i)));
        Windows = $"10.0.{U32(h, 0xC)}";
        Date = FileTime(U64(h, 0xFA8));
        if (U64(h, 0x1030) is > 0 and < (ulong)TimeSpan.TicksPerDay * 3650 and var up) Uptime = TimeSpan.FromTicks((long)up);
        var type = U32(h, 0xF98);
        Kind = type == 4 ? "mini" : "full";
        // a full or kernel dump keeps its driver list in the memory pages: only WinDbg follows it
        Partial = type != 4;
        ReadContext(h.AsSpan(0x348, 3000).ToArray(), machine);
        if (U32(h, 0xF00) is not (0 or 0x45474150)) Fault = U64(h, 0xF10); // "PAGE" = not filled in
        if (type != 4) return;

        // TRIAGE_DUMP64, just after the header
        var t = s.At(0x2000, 0x50);
        uint drivers = U32(t, 0x30), count = U32(t, 0x34), pool = U32(t, 0x38), poolSize = U32(t, 0x3C), broken = U32(t, 0x40), unloaded = U32(t, 0x18);
        if (U32(t, 0x0C) is > 0 and var ctx && s.UpTo(ctx, 1232) is { Length: 1232 } c) ReadContext(c, machine);
        if (U32(t, 0x10) is > 0 and var exc && s.UpTo(exc, 24) is { Length: 24 } e && U32(e, 0) != 0x45474150 && U64(e, 16) != 0) Fault = U64(e, 16);
        ReadDrivers(s, drivers, (int)Math.Min(count, 2000), pool, poolSize);
        if (broken != 0) try { Suspect = File(s.Text(broken, 2)); } catch (InvalidDataException) { }
        if (unloaded != 0)
            try
            {
                var n = (int)Math.Min(U64(s.At(unloaded, 8), 0), 50);
                for (var i = 0; i < n; i++)
                {
                    var u = s.UpTo(unloaded + 8 + 56L * i, 56);
                    if (u.Length < 56) break;
                    var name = Encoding.Unicode.GetString(u, 16, Math.Min((int)U16(u, 0), 24)).TrimEnd('\0');
                    if (Regex.IsMatch(name, @"^[\w.\-]+$")) Unloaded.Add(name);
                }
            }
            catch (InvalidDataException) { }
        var stack = s.UpTo(U32(t, 0x28), Math.Min(U32(t, 0x2C), MaxStack));
        ScanStack(stack, 8);
    }

    /// <summary>The entries hold a name (offset in the string pool) and the loader's own record. Their size changed with the versions of Windows: the one that makes sense is kept.</summary>
    void ReadDrivers(Source s, uint at, int count, uint pool, uint poolSize)
    {
        if (at == 0 || count == 0) return;
        foreach (var size in new[] { 0x90, 0x98, 0xA0, 0xA8, 0x88, 0xB0, 0xB8, 0xC0, 0x80 })
        {
            var all = s.UpTo(at, (long)size * count);
            if (all.Length < size * count) continue;
            var list = new List<DumpModule>();
            for (var i = 0; i < count; i++)
            {
                int o = i * size, l = o + 8; // KLDR_DATA_TABLE_ENTRY64
                ulong b = U64(all, l + 0x30), len = U32(all, l + 0x40);
                var name = U32(all, o);
                if (name < pool || name >= (ulong)pool + poolSize || b < 0xFFFF800000000000 || (b & 0xFFF) != 0) { list.Clear(); break; }
                list.Add(new(File(s.Text(name, 2)), b, len));
            }
            if (list.Count == 0) continue;
            Modules = list;
            return;
        }
    }

    // ------------------------------------------------------------------ program

    void ReadUser(Source s)
    {
        var h = s.At(0, 32);
        uint n = Math.Min(U32(h, 8), 200), dir = U32(h, 12);
        Kind = "program";
        if (U32(h, 20) is > 0 and var ts) Date = DateTimeOffset.FromUnixTimeSeconds(ts).LocalDateTime;
        var at = new Dictionary<uint, (uint Size, uint Rva)>();
        for (var i = 0; i < n; i++) { var e = s.At(dir + 12L * i, 12); at.TryAdd(U32(e, 0), (U32(e, 4), U32(e, 8))); }
        uint machine = 0x8664;
        if (at.TryGetValue(7, out var sys))
        {
            var b = s.At(sys.Rva, 24);
            machine = U16(b, 0) switch { 0 => 0x14Cu, 9 => 0x8664u, 12 => 0xAA64u, _ => 0u };
            Arch = machine switch { 0x14C => "x86", 0x8664 => "x64", 0xAA64 => "ARM64", _ => "" };
            Windows = $"{U32(b, 8)}.{U32(b, 12)}.{U32(b, 16)}";
        }
        if (at.TryGetValue(4, out var mods))
        {
            var count = Math.Min(s.U32(mods.Rva), 5000);
            for (var i = 0; i < count; i++)
            {
                var m = s.At(mods.Rva + 4 + 108L * i, 108);
                var name = File(s.Text(U32(m, 20)));
                Modules.Add(new(name, U64(m, 0), U32(m, 8)));
                if (i == 0) Process = name;
            }
        }
        if (at.TryGetValue(14, out var gone))
        {
            var b = s.At(gone.Rva, 12);
            uint head = U32(b, 0), each = U32(b, 4), count = Math.Min(U32(b, 8), 50);
            for (var i = 0; i < count && each >= 24; i++) Unloaded.Add(File(s.Text(s.U32(gone.Rva + head + (long)each * i + 20))));
        }
        uint thread = 0, ctxSize = 0, ctxRva = 0;
        if (at.TryGetValue(6, out var ex))
        {
            var b = s.At(ex.Rva, 168);
            thread = U32(b, 0);
            Code = U32(b, 8);
            Fault = U64(b, 24);
            for (var i = 0; i < Math.Min(U32(b, 32), 4); i++) Params.Add(Hex(U64(b, 40 + 8 * i)));
            (ctxSize, ctxRva) = (U32(b, 160), U32(b, 164));
        }
        ulong stackAt = 0; uint stackSize = 0, stackRva = 0;
        if (at.TryGetValue(3, out var threads))
        {
            var count = Math.Min(s.U32(threads.Rva), 5000);
            for (var i = 0; i < count; i++)
            {
                var b = s.At(threads.Rva + 4 + 48L * i, 48);
                if (thread != 0 ? U32(b, 0) != thread : i > 0) continue;
                (stackAt, stackSize, stackRva) = (U64(b, 24), U32(b, 32), U32(b, 36));
                if (ctxRva == 0) (ctxSize, ctxRva) = (U32(b, 40), U32(b, 44));
                break;
            }
        }
        if (ctxRva != 0) ReadContext(s.UpTo(ctxRva, Math.Min(ctxSize, 4096)), machine);
        var sp = Registers.FirstOrDefault(r => r.Name is "rsp" or "esp" or "sp").Value;
        // a dump "with full memory" keeps the stacks with the rest of the memory
        if ((stackRva == 0 || stackSize == 0) && sp != 0 && at.TryGetValue(9, out var big))
        {
            var b = s.At(big.Rva, 16);
            ulong count = Math.Min(U64(b, 0), 100_000), file = U64(b, 8);
            var ranges = s.At(big.Rva + 16L, (long)count * 16);
            for (var i = 0; i < (int)count; i++)
            {
                ulong a = U64(ranges, i * 16), len = U64(ranges, i * 16 + 8);
                if (sp >= a && sp - a < len) { ScanStack(s.UpTo((long)(file + (sp - a)), (long)Math.Min(len - (sp - a), MaxStack)), machine == 0x14C ? 4 : 8); break; }
                file += len;
            }
        }
        else if (stackRva != 0)
        {
            var skip = sp > stackAt && sp - stackAt < stackSize ? sp - stackAt : 0; // below the stack pointer: old calls
            ScanStack(s.UpTo(stackRva + (long)skip, Math.Min(stackSize - (long)skip, MaxStack)), machine == 0x14C ? 4 : 8);
        }
    }

    // ------------------------------------------------------------------ registers, stack

    void ReadContext(byte[] c, uint machine)
    {
        (string, int)[] x64 = [("rip", 0xF8), ("rsp", 0x98), ("rax", 0x78), ("rbx", 0x90), ("rcx", 0x80), ("rdx", 0x88), ("rsi", 0xA8), ("rdi", 0xB0), ("rbp", 0xA0),
            ("r8", 0xB8), ("r9", 0xC0), ("r10", 0xC8), ("r11", 0xD0), ("r12", 0xD8), ("r13", 0xE0), ("r14", 0xE8), ("r15", 0xF0)];
        (string, int)[] x86 = [("eip", 0xB8), ("esp", 0xC4), ("eax", 0xB0), ("ebx", 0xA4), ("ecx", 0xAC), ("edx", 0xA8), ("esi", 0xA0), ("edi", 0x9C), ("ebp", 0xB4)];
        (string, int)[] arm = [("pc", 0x108), ("sp", 0x100), ("fp", 0xF0), ("lr", 0xF8), ("x0", 8), ("x1", 0x10), ("x2", 0x18), ("x3", 0x20), ("x8", 0x48)];
        var regs = machine switch { 0x8664 => x64, 0x14C => x86, 0xAA64 => arm, _ => [] };
        if (c.Length < 0x110) return;
        var list = regs.Select(r => (r.Item1, machine == 0x14C ? U32(c, r.Item2) : U64(c, r.Item2))).ToList();
        if (list.Count == 0 || list.All(r => r.Item2 == 0) || list[0].Item2 == 0x4547415045474150) return; // "PAGEPAGE" = empty
        Registers = list;
    }

    /// <summary>Without symbols: every value of the stack that points into the code of a module. Old calls may still be there, so it is a trail and not a proof.</summary>
    void ScanStack(byte[] b, int width)
    {
        var sorted = Modules.OrderBy(m => m.Base).ToArray();
        for (var i = 0; i + width <= b.Length && Stack.Count < MaxFrames; i += width)
        {
            var v = width == 8 ? U64(b, i) : U32(b, i);
            if (v < 0x10000) continue;
            int lo = 0, hi = sorted.Length - 1;
            while (lo < hi) { var mid = (lo + hi + 1) / 2; if (sorted[mid].Base <= v) lo = mid; else hi = mid - 1; }
            // the first page is the header of the file: no code there
            if (sorted.Length == 0 || !sorted[lo].Has(v) || v - sorted[lo].Base < 0x1000) continue;
            var where = $"{sorted[lo].Name}+0x{v - sorted[lo].Base:x}";
            if (Stack.Count == 0 || Stack[^1].Where != where) Stack.Add((v, where));
        }
    }

    public DumpModule? ModuleAt(ulong address) => Modules.FirstOrDefault(m => m.Has(address));
    public string Where(ulong a) => ModuleAt(a) is { } m ? $"{m.Name}+0x{a - m.Base:x}" : Hex(a);

    static DateTime? FileTime(ulong t) { try { return t == 0 ? null : DateTime.FromFileTimeUtc((long)t).ToLocalTime(); } catch (ArgumentException) { return null; } }
    internal static string Hex(ulong v) => "0x" + v.ToString("x");
    /// <summary>The file name alone: the folders often hold the name of the user.</summary>
    static string File(string path) => Regex.Replace(path[(path.LastIndexOfAny(['\\', '/']) + 1)..], @"[^\w.\-+() ]", "_");

    // ------------------------------------------------------------------ what is shown, and what may be sent

    public JsonObject ToJson() => new()
    {
        ["kernel"] = Kernel, ["kind"] = Kind, ["code"] = $"0x{Code:X}", ["name"] = Name, ["date"] = Date?.ToString("yyyy-MM-dd HH:mm"),
        ["process"] = Process, ["windows"] = Windows, ["arch"] = Arch, ["uptime"] = Uptime is { } u ? (int)u.TotalMinutes : null,
        ["suspect"] = Suspect, ["product"] = Product, ["confidence"] = Confidence, ["partial"] = Partial,
        ["cause"] = Cause.ToJson(), ["advice"] = new JsonArray(Advice.Select(a => (JsonNode)a.ToJson()).ToArray()),
        ["excerpt"] = Excerpt(),
    };

    /// <summary>The only thing a model ever gets of a dump: a page of text, without memory content, folders or user name.</summary>
    public string Excerpt()
    {
        var sb = new StringBuilder();
        sb.Append(Kernel ? "Crash Windows (écran bleu)" : "Crash d'un programme").Append(Date is { } d ? $", {d:yyyy-MM-dd HH:mm}" : "").Append('\n');
        sb.Append($"Windows {Windows} {Arch}{(Uptime is { } u ? $", allumé depuis {(int)u.TotalHours} h {u.Minutes} min" : "")}\n");
        if (Process != "") sb.Append($"Programme : {Process}\n");
        if (Code != 0 || Kernel) sb.Append($"Code : 0x{Code:X}{(Name == "" ? "" : " " + Name)}{(Params.Count > 0 ? " (" + string.Join(", ", Params) + ")" : "")}\n");
        if (Fault != 0) sb.Append($"Instruction en cause : {Where(Fault)}\n");
        sb.Append($"Lecture automatique : {Cause}{(Confidence == "low" ? " (piste faible)" : Confidence == "medium" ? " (piste)" : "")}\n");
        if (Registers.Count > 0) sb.Append("\nRegistres :\n").Append(string.Join("\n", Registers.Chunk(3).Select(r => string.Join("  ", r.Select(x => $"{x.Name}={x.Value:x}"))))).Append('\n');
        if (Stack.Count > 0) sb.Append("\nAdresses trouvées sur la pile (approximatif, sans symboles) :\n").Append(string.Join("\n", Stack.Select(x => x.Where))).Append('\n');
        var others = Modules.Where(m => Kernel ? !CrashCauses.IsWindowsDriver(m.Name) : !CrashCauses.IsWindowsDll(m.Name)).OrderBy(m => CrashCauses.Product(m.Name) == "").Take(60).ToList();
        if (others.Count > 0)
            sb.Append(Kernel ? "\nDrivers ajoutés à Windows :\n" : "\nModules hors de Windows :\n").Append(string.Join("\n", others.Select(m => m.Name + (CrashCauses.Product(m.Name) is { Length: > 0 } p ? $" ({p})" : "")))).Append('\n');
        if (Unloaded.Count > 0) sb.Append("\nDéchargés avant le crash : ").Append(string.Join(", ", Unloaded.Distinct().Take(20))).Append('\n');
        if (Partial) sb.Append("\n(Ce type de fichier ne donne pas la liste des drivers sans WinDbg.)\n");
        return Redact.Clean(sb.ToString().TrimEnd());
    }
}

/// <summary>Takes out what identifies the user from a text that will be shown, then maybe sent.</summary>
public static class Redact
{
    static readonly Regex Home = new(@"(?i)([a-z]:[\\/]+(?:users|utilisateurs)[\\/]+)(?!public\b|default\b)[^\\/""<>|:*?\r\n]+", RegexOptions.Compiled);
    static readonly Regex Mail = new(@"[\w.+-]{1,64}@[\w-]{1,64}(\.[\w-]{1,64})+", RegexOptions.Compiled);
    static readonly Regex Key = new(@"\b(sk|pk|ghp|gho|github_pat|xox[abp]|AKIA)[-_]?[A-Za-z0-9_-]{16,}", RegexOptions.Compiled);

    public static string Clean(string text) => Clean(text, Environment.UserName, Environment.MachineName);

    internal static string Clean(string text, string user, string machine)
    {
        text = Home.Replace(text, "$1…");
        foreach (var name in new[] { machine, user })
            // a short or common name would blank out ordinary words
            if (name.Length >= 4 && name.ToLowerInvariant() is not ("user" or "admin" or "root" or "administrator" or "runneradmin" or "system" or "windows"))
                text = Regex.Replace(text, $@"(?<![\w]){Regex.Escape(name)}(?![\w])", "…", RegexOptions.IgnoreCase);
        return Key.Replace(Mail.Replace(text, "…"), "…");
    }
}
