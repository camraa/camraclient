using System.Text;
using Iced.Intel;
using Decoder = Iced.Intel.Decoder;

namespace CamraClient;

/// <summary>One function of a program. Hash: of its instructions without the addresses, so that it stays the same when the function only moved.</summary>
public sealed class CodeFunction
{
    public uint Rva;
    public int Size;
    public string Name = "";            // export, "point d'entrée", .NET name… or sub_<address>
    public bool Named;                  // the file itself gives this name
    public ulong Hash;
    public int Instructions;
    public List<uint> Calls = [];       // functions of the same file, in order
    public HashSet<string> Uses = [];   // imported functions called, and texts read
    internal ushort[] Shape = [];       // mnemonics in order, for the likeness of two functions
    internal int Token;                 // .NET method
}

/// <param name="Key">The same line without what changes at each build (addresses), to compare two versions.</param>
public readonly record struct CodeLine(uint Rva, string Text, string Key);

public sealed class ProgramCode
{
    public List<CodeFunction> Functions = [];
    public string Note = "";            // why there is nothing, or not everything
    internal Dictionary<uint, CodeFunction> At = [];
}

/// <summary>
/// Functions of a program and their instructions, by reading its bytes only (Iced for x86 and x64, Managed.cs for .NET).
/// Where a function starts: the exception table (x64: exact for almost all), the exports, the entry point, the targets of the calls,
/// and on x86 the usual first bytes.
/// </summary>
static class Code
{
    const int MaxFunctions = 150_000, MaxInstructions = 20_000;

    public static ProgramCode Of(BinaryReport r)
    {
        lock (r)
        {
            if (r.Code != null) return r.Code;
            var c = new ProgramCode();
            if (r.DotNet != null && Managed.Functions(r, c)) { }
            else if (r.Kind != "pe") c.Note = "Les fonctions sont lues dans les programmes Windows (.exe, .dll, .sys) seulement.";
            else if (r.Arch is not ("x64" or "x86")) c.Note = $"Code {r.Arch} : les fonctions ne sont pas encore lues.";
            else Native(r, c);
            c.Functions.Sort((a, b) => a.Rva.CompareTo(b.Rva));
            foreach (var f in c.Functions) c.At.TryAdd(f.Rva, f);
            return r.Code = c;
        }
    }

    static bool Executable(BinaryReport r, uint rva) => r.SectionAt(rva) is { } s && s.Flags.Contains('x') && r.Offset(rva) >= 0;

    static void Native(BinaryReport r, ProgramCode c)
    {
        var x64 = r.Arch == "x64";
        var starts = new Dictionary<uint, uint>();              // start -> end (0 = not known)
        var parts = new Dictionary<uint, List<(uint, uint)>>(); // pieces of a function put elsewhere by the compiler
        var names = new Dictionary<uint, string>();
        foreach (var e in r.Exports.Where(e => e.Forward == "" && Executable(r, e.Rva))) names.TryAdd(e.Rva, e.Name != "" ? e.Name : "#" + e.Ordinal);
        if (r.EntryPoint != 0 && Executable(r, r.EntryPoint)) names.TryAdd(r.EntryPoint, "entry_point");
        for (var i = 0; i < r.TlsCallbacks.Count; i++) if (Executable(r, r.TlsCallbacks[i])) names.TryAdd(r.TlsCallbacks[i], "tls_callback_" + i);

        if (x64 && r.Pdata.Rva != 0 && r.Offset(r.Pdata.Rva) is var p and >= 0)
        {
            uint U32(int o) => o >= 0 && o + 4 <= r.Data.Length ? BitConverter.ToUInt32(r.Data, o) : 0;
            for (uint i = 0; i + 12 <= r.Pdata.Size && starts.Count < MaxFunctions; i += 12)
            {
                uint begin = U32(p + (int)i), end = U32(p + (int)i + 4), unwind = U32(p + (int)i + 8);
                if (begin == 0) break;
                if (end <= begin || !Executable(r, begin)) continue;
                var u = r.Offset(unwind & ~1u);
                if (u >= 0 && u + 4 <= r.Data.Length && (r.Data[u] >> 3 & 4) != 0) // chained: the rest of another function
                {
                    var parent = U32(u + 4 + (r.Data[u + 2] + 1 & ~1) * 2);
                    if (!parts.TryGetValue(parent, out var l)) parts[parent] = l = [];
                    l.Add((begin, end));
                }
                else starts.TryAdd(begin, end);
            }
        }
        var bounds = starts.Keys.Order().ToArray();
        // the exception-table function that holds an address: a call inside one is not a new function
        bool Inside(uint rva)
        {
            var i = Array.BinarySearch(bounds, rva);
            if (i >= 0) return true;
            i = ~i - 1;
            return i >= 0 && rva < starts[bounds[i]];
        }
        var todo = new Queue<uint>();
        var seen = new HashSet<uint>(starts.Keys);
        void Found(uint rva) { if (seen.Count < MaxFunctions && Executable(r, rva) && !(x64 && Inside(rva)) && seen.Add(rva)) { starts[rva] = 0; todo.Enqueue(rva); } }
        foreach (var n in names.Keys) Found(n);
        if (!x64)
            foreach (var s in r.Sections.Where(s => s.Flags.Contains('x')))
            {
                var d = r.Data.AsSpan((int)s.Offset, (int)s.Size);
                for (var i = 1; i + 3 < d.Length; i++) // push ebp; mov ebp, esp, after a return or some padding
                    if (d[i] == 0x55 && (d[i + 1] == 0x8B && d[i + 2] == 0xEC || d[i + 1] == 0x89 && d[i + 2] == 0xE5) && (d[i - 1] is 0xCC or 0x90 or 0xC3 || i > 2 && (d[i - 3] == 0xC2 || d[i - 2] == 0x8B && d[i - 1] == 0xFF)))
                        Found(s.Rva + (uint)(d[i - 1] == 0xFF ? i - 2 : i));
            }

        var result = new Dictionary<uint, CodeFunction>();
        foreach (var start in bounds) Add(start);
        while (todo.Count > 0) Add(todo.Dequeue());
        c.Functions.AddRange(result.Values);
        if (seen.Count >= MaxFunctions) c.Note = "Programme très gros : une partie des fonctions seulement.";

        void Add(uint start)
        {
            var f = new CodeFunction { Rva = start, Named = names.ContainsKey(start) };
            f.Name = names.GetValueOrDefault(start) ?? Default(r, start);
            var hash = new HashCode64();
            var shape = new List<ushort>();
            foreach (var part in Body(r, start, starts[start], parts.GetValueOrDefault(start)))
                foreach (var i in part)
                {
                    f.Size += i.Length;
                    f.Instructions++;
                    if (shape.Count < 4000) shape.Add((ushort)i.Mnemonic);
                    hash.Add(Key(r, i, start, f));
                    if (i.FlowControl == FlowControl.Call && i.IsCallNear) { var t = Rva(r, i.NearBranchTarget); f.Calls.Add(t); Found(t); }
                }
            f.Shape = shape.ToArray();
            f.Hash = hash.Value;
            if (!f.Named && f.Instructions <= 2 && f.Uses.Count == 1 && f.Uses.First() is { } only && only.StartsWith("i:")) f.Name = "j_" + only[(only.IndexOf('!') + 1)..];
            if (f.Instructions > 0) result[start] = f;
        }
    }

    internal static string Default(BinaryReport r, uint rva) => "sub_" + (r.ImageBase + rva).ToString("X");
    static uint Rva(BinaryReport r, ulong address) => address >= r.ImageBase && address - r.ImageBase < uint.MaxValue ? (uint)(address - r.ImageBase) : 0;

    /// <summary>The instructions of a function: up to its known end, else by following its jumps.</summary>
    static IEnumerable<List<Instruction>> Body(BinaryReport r, uint start, uint end, List<(uint, uint)>? more)
    {
        if (end != 0)
        {
            yield return Linear(r, start, end);
            foreach (var (a, b) in more ?? []) yield return Linear(r, a, b);
            yield break;
        }
        // blocks reached from the start; the function stops at the furthest one, a jump far away is another function
        var all = new SortedDictionary<uint, Instruction>();
        var blocks = new Stack<uint>([start]);
        while (blocks.Count > 0 && all.Count < MaxInstructions)
        {
            var at = blocks.Pop();
            if (all.ContainsKey(at) || r.Offset(at) is var o && o < 0) continue;
            var d = Make(r, at, o);
            while (all.Count < MaxInstructions && d.IP - r.ImageBase - at < 0x100000)
            {
                var i = d.Decode();
                if (i.IsInvalid || !all.TryAdd(Rva(r, i.IP), i)) break;
                if (i.FlowControl is FlowControl.ConditionalBranch or FlowControl.UnconditionalBranch && i.Op0Kind is OpKind.NearBranch32 or OpKind.NearBranch64)
                {
                    var t = Rva(r, i.NearBranchTarget);
                    if (t >= start && t - start < 0x40000 || i.FlowControl == FlowControl.ConditionalBranch) blocks.Push(t);
                }
                if (i.FlowControl is FlowControl.Return or FlowControl.UnconditionalBranch or FlowControl.IndirectBranch or FlowControl.Interrupt or FlowControl.Exception) break;
            }
        }
        yield return all.Values.ToList();
    }

    static Decoder Make(BinaryReport r, uint rva, int offset)
    {
        var d = Decoder.Create(r.Arch == "x64" ? 64 : 32, new ByteArrayCodeReader(r.Data, offset, Math.Min(r.Data.Length - offset, 0x400000)));
        d.IP = r.ImageBase + rva;
        return d;
    }

    static List<Instruction> Linear(BinaryReport r, uint start, uint end)
    {
        var list = new List<Instruction>();
        if (r.Offset(start) is var o && o < 0) return list;
        var d = Make(r, start, o);
        while (d.IP < r.ImageBase + end && list.Count < MaxInstructions)
        {
            var i = d.Decode();
            list.Add(i);
            if (i.IsInvalid) break;
        }
        return list;
    }

    // ------------------------------------------------------------------ an instruction in words

    /// <summary>The address in the program an operand points at, or 0.</summary>
    static uint Target(BinaryReport r, in Instruction i, int op)
    {
        ulong a = i.GetOpKind(op) switch
        {
            OpKind.Memory when i.IsIPRelativeMemoryOperand => i.IPRelativeMemoryAddress,
            OpKind.Memory => i.MemoryDisplacement64,
            OpKind.Immediate32 => i.Immediate32,
            OpKind.Immediate64 => i.Immediate64,
            OpKind.Immediate32to64 => (ulong)i.Immediate32to64,
            _ => 0,
        };
        if (r.ImageBase < 0x10000 && !i.IsIPRelativeMemoryOperand) return 0; // any number would look like an address
        var rva = Rva(r, a);
        return rva != 0 && rva < r.ImageSize && r.SectionAt(rva) != null ? rva : 0;
    }

    /// <summary>What there is at an address: i:dll!function, s:text, or "".</summary>
    static string What(BinaryReport r, uint rva)
    {
        if (r.Iat.TryGetValue(rva, out var import)) return "i:" + import;
        if (r.Offset(rva) is var o && o < 0 || (r.SectionAt(rva)?.Flags.Contains('x') ?? true)) return "";
        var d = r.Data;
        var n = 0;
        while (n < 200 && o + n < d.Length && d[o + n] is >= 32 and < 127 or 9 or 10 or 13) n++;
        if (n >= 4 && o + n < d.Length && (d[o + n] == 0 || n == 200)) return "s:" + Encoding.ASCII.GetString(d, o, n);
        for (n = 0; n < 200 && o + 2 * n + 1 < d.Length && d[o + 2 * n + 1] == 0 && d[o + 2 * n] is >= 32 and < 127 or 9 or 10 or 13;) n++;
        return n >= 3 && o + 2 * n + 1 < d.Length && (d[o + 2 * n] == 0 || n == 200) ? "s:" + Encoding.Unicode.GetString(d, o, 2 * n) : "";
    }

    /// <summary>The import behind a call to a small jump, as made by the linker.</summary>
    static string Thunk(BinaryReport r, uint rva)
    {
        if (r.Offset(rva) is var o && o < 0 || o + 6 > r.Data.Length || r.Data[o] != 0xFF || r.Data[o + 1] != 0x25) return "";
        var v = BitConverter.ToUInt32(r.Data, o + 2);
        return r.Iat.GetValueOrDefault(r.Arch == "x64" ? rva + 6 + v : Rva(r, v), "");
    }

    static string Key(BinaryReport r, in Instruction i, uint start, CodeFunction? f)
    {
        var sb = new StringBuilder(i.Mnemonic.ToString());
        for (var k = 0; k < i.OpCount; k++)
        {
            sb.Append(k == 0 ? ' ' : ',');
            var kind = i.GetOpKind(k);
            switch (kind)
            {
                case OpKind.Register: sb.Append(i.GetOpRegister(k)); break;
                case OpKind.NearBranch16 or OpKind.NearBranch32 or OpKind.NearBranch64:
                    if (i.FlowControl != FlowControl.Call && i.FlowControl != FlowControl.UnconditionalBranch) sb.Append("saut");
                    else if (Thunk(r, Rva(r, i.NearBranchTarget)) is { Length: > 0 } via) { sb.Append(via); f?.Uses.Add("i:" + via); }
                    else sb.Append("code");
                    break;
                default:
                    var target = Target(r, i, k);
                    if (target != 0)
                    {
                        var what = What(r, target);
                        if (what != "") f?.Uses.Add(what);
                        sb.Append(what != "" ? what : kind == OpKind.Memory ? "donnée" : "adresse");
                        if (kind == OpKind.Memory) sb.Append(i.MemoryBase).Append(i.MemoryIndex);
                    }
                    else if (kind == OpKind.Memory) sb.Append('[').Append(i.MemorySegment).Append(i.MemoryBase).Append('+').Append(i.MemoryIndex).Append('*').Append(i.MemoryIndexScale).Append('+').Append(i.MemoryDisplacement64.ToString("x")).Append(']').Append(i.MemorySize);
                    else try { sb.Append(i.GetImmediate(k).ToString("x")); } catch (ArgumentException) { sb.Append(kind); }
                    break;
            }
        }
        return sb.ToString();
    }

    /// <param name="names">Names given in the analysis project (rva -> name).</param>
    public static List<CodeLine> Lines(BinaryReport r, CodeFunction f, Dictionary<uint, string>? names = null)
    {
        if (f.Token != 0) return Managed.Lines(r, f);
        var code = Of(r);
        var format = new IntelFormatter();
        format.Options.HexPrefix = "0x"; format.Options.HexSuffix = ""; format.Options.UppercaseHex = false;
        format.Options.SpaceAfterOperandSeparator = true; format.Options.RipRelativeAddresses = false;
        var res = new List<CodeLine>();
        var end = code.At.TryGetValue(f.Rva, out var known) ? known : f;
        var output = new StringOutput();
        string Name(uint rva) => names?.GetValueOrDefault(rva) ?? (code.At.TryGetValue(rva, out var x) ? x.Name : "");
        foreach (var part in Body(r, end.Rva, End(r, end.Rva), Chained(r, end.Rva)))
            foreach (var i in part)
            {
                format.Format(i, output);
                var text = output.ToStringAndReset();
                var notes = new List<string>();
                if (i.Op0Kind is OpKind.NearBranch32 or OpKind.NearBranch64)
                {
                    var t = Rva(r, i.NearBranchTarget);
                    if (Thunk(r, t) is { Length: > 0 } via) notes.Add(via);
                    else if (Name(t) is { Length: > 0 } n) notes.Add(n);
                }
                else for (var k = 0; k < i.OpCount; k++)
                    if (Target(r, i, k) is var t and not 0)
                    {
                        if (What(r, t) is { Length: > 0 } w) notes.Add(w[0] == 'i' ? w[2..] : "\"" + Binary.Clean(w[2..].Length > 80 ? w[2..82] + "…" : w[2..]) + "\"");
                        else if (Name(t) is { Length: > 0 } n) notes.Add(n);
                    }
                res.Add(new(Rva(r, i.IP), notes.Count > 0 ? text + "    ; " + string.Join(", ", notes) : text, Key(r, i, f.Rva, null)));
            }
        return res;
    }

    /// <summary>End of the function in the exception table, 0 if it is not there.</summary>
    static uint End(BinaryReport r, uint rva)
    {
        foreach (var (begin, end, _, _) in Table(r)) if (begin == rva) return end;
        return 0;
    }
    static List<(uint, uint)> Chained(BinaryReport r, uint rva) => Table(r).Where(t => t.Parent == rva).Select(t => (t.Begin, t.End)).ToList();
    static IEnumerable<(uint Begin, uint End, uint Unwind, uint Parent)> Table(BinaryReport r)
    {
        if (r.Arch != "x64" || r.Pdata.Rva == 0 || r.Offset(r.Pdata.Rva) is var p && p < 0) yield break;
        for (var i = 0; i + 12 <= r.Pdata.Size && p + i + 12 <= r.Data.Length; i += 12)
        {
            uint begin = BitConverter.ToUInt32(r.Data, p + i), end = BitConverter.ToUInt32(r.Data, p + i + 4), unwind = BitConverter.ToUInt32(r.Data, p + i + 8);
            var u = r.Offset(unwind & ~1u);
            var parent = u >= 0 && u + 4 <= r.Data.Length && (r.Data[u] >> 3 & 4) != 0 && u + 8 + (r.Data[u + 2] + 1 & ~1) * 2 <= r.Data.Length ? BitConverter.ToUInt32(r.Data, u + 4 + (r.Data[u + 2] + 1 & ~1) * 2) : 0;
            yield return (begin, end, unwind, parent);
        }
    }

    /// <summary>A hash that is the same at each run (string.GetHashCode is not).</summary>
    internal struct HashCode64()
    {
        public ulong Value = 14695981039346656037;
        public void Add(string s) { foreach (var c in s) Value = (Value ^ c) * 1099511628211; Value = (Value ^ 10) * 1099511628211; }
    }
}
