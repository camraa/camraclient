namespace CamraClient;

/// <param name="Likeness">0 to 1.</param>
public sealed record FunctionPair(CodeFunction Old, CodeFunction New, double Likeness);
/// <param name="Mark">' ' same, '-' only in the old version, '+' only in the new one, '~' lines left out.</param>
public sealed record DiffLine(char Mark, string Old, string New);

/// <summary>
/// What changed between two versions of a program (idea 74), function by function: made on this PC, without a model.
/// Pairs are found from the surest to the least sure: same name, same code, called from the same place, same neighbours, look-alike.
/// </summary>
public sealed class BinaryDiff
{
    public required BinaryReport Old, New;
    public int Same;
    public List<FunctionPair> Changed = [];   // most telling first
    public List<CodeFunction> Added = [], Removed = [];
    public string Note = "";

    const double Enough = 0.55;

    public static BinaryDiff Compare(BinaryReport old, BinaryReport neu)
    {
        var d = new BinaryDiff { Old = old, New = neu };
        ProgramCode a = Code.Of(old), b = Code.Of(neu);
        d.Note = a.Note != "" ? a.Note : b.Note;
        if (old.Arch != neu.Arch && a.Functions.Count > 0) { d.Note = $"Architectures différentes ({old.Arch} et {neu.Arch}) : les fonctions ne sont pas comparées."; return d; }

        var to = new Dictionary<CodeFunction, CodeFunction>();
        var taken = new HashSet<CodeFunction>();
        bool Pair(CodeFunction x, CodeFunction y) { if (to.ContainsKey(x) || !taken.Add(y)) return false; to[x] = y; return true; }

        // 1. names given by the files
        var named = b.Functions.Where(f => f.Named).GroupBy(f => f.Name).ToDictionary(g => g.Key, g => g.First());
        foreach (var f in a.Functions.Where(f => f.Named)) if (named.TryGetValue(f.Name, out var y)) Pair(f, y);
        // 2. exactly the same code, when both sides have as many copies of it (in order)
        var byHash = b.Functions.Where(f => !taken.Contains(f)).GroupBy(f => f.Hash).ToDictionary(g => g.Key, g => g.ToList());
        foreach (var g in a.Functions.Where(f => !to.ContainsKey(f)).GroupBy(f => f.Hash))
            if (byHash.TryGetValue(g.Key, out var l) && l.Count == g.Count()) foreach (var (x, y) in g.Zip(l)) Pair(x, y);
        // 3. called at the same place by a pair already found
        var todo = new Queue<(CodeFunction, CodeFunction)>(to.Select(p => (p.Key, p.Value)));
        void Follow()
        {
            while (todo.Count > 0)
            {
                var (x, y) = todo.Dequeue();
                if (x.Calls.Count != y.Calls.Count) continue;
                for (var i = 0; i < x.Calls.Count; i++)
                    if (a.At.TryGetValue(x.Calls[i], out var cx) && b.At.TryGetValue(y.Calls[i], out var cy) && !to.ContainsKey(cx) && !taken.Contains(cy) && Likeness(cx, cy) >= Enough && Pair(cx, cy))
                        todo.Enqueue((cx, cy));
            }
        }
        Follow();
        // 4. between the same two neighbours
        for (int i = 0, last = -1; i < a.Functions.Count; i++)
        {
            if (to.TryGetValue(a.Functions[i], out var y)) { last = b.Functions.IndexOfFast(y); continue; }
            if (last < 0 || last + 1 >= b.Functions.Count) continue;
            var next = b.Functions[last + 1];
            if (!taken.Contains(next) && Likeness(a.Functions[i], next) >= Enough && Pair(a.Functions[i], next)) { todo.Enqueue((a.Functions[i], next)); last++; }
        }
        Follow();
        // 5. the most alike among what is left
        List<CodeFunction> restA = a.Functions.Where(f => !to.ContainsKey(f) && f.Instructions >= 6).ToList(), restB = b.Functions.Where(f => !taken.Contains(f) && f.Instructions >= 6).ToList();
        if ((long)restA.Count * restB.Count <= 4_000_000)
            foreach (var (x, y, _) in restA.SelectMany(x => restB.Where(y => Math.Min(x.Instructions, y.Instructions) * 2 >= Math.Max(x.Instructions, y.Instructions)).Select(y => (x, y, l: Likeness(x, y)))).Where(t => t.l >= 0.7).OrderByDescending(t => t.l))
                if (!to.ContainsKey(x) && !taken.Contains(y)) Pair(x, y);

        foreach (var (x, y) in to)
            if (x.Hash == y.Hash) d.Same++;
            else d.Changed.Add(new(x, y, Math.Round(Likeness(x, y), 2)));
        // first those that call or say something else: another compiler changes registers everywhere, not texts nor imports
        d.Changed = d.Changed.OrderBy(p => p.Old.Uses.SetEquals(p.New.Uses)).ThenBy(p => p.Likeness).ThenByDescending(p => p.New.Size).ToList();
        d.Added = b.Functions.Where(f => !taken.Contains(f)).ToList();
        d.Removed = a.Functions.Where(f => !to.ContainsKey(f)).ToList();
        return d;
    }

    /// <summary>Share of the pairs of following instructions, and of the names used, that both have.</summary>
    internal static double Likeness(CodeFunction a, CodeFunction b)
    {
        if (a.Hash == b.Hash) return 1;
        if (a.Shape.Length == 0 || b.Shape.Length == 0) return 0;
        var n = new Dictionary<int, int>();
        int Gram(ushort[] s, int i) => s[i] << 16 | (i + 1 < s.Length ? s[i + 1] : 0xFFFF);
        for (var i = 0; i < a.Shape.Length; i++) { var g = Gram(a.Shape, i); n[g] = n.GetValueOrDefault(g) + 1; }
        var common = 0;
        for (var i = 0; i < b.Shape.Length; i++) { var g = Gram(b.Shape, i); if (n.GetValueOrDefault(g) is > 0 and var left) { n[g] = left - 1; common++; } }
        var code = 2.0 * common / (a.Shape.Length + b.Shape.Length);
        if (a.Uses.Count + b.Uses.Count == 0) return Math.Min(code, 0.99);
        var uses = 2.0 * a.Uses.Count(b.Uses.Contains) / (a.Uses.Count + b.Uses.Count);
        return Math.Min(0.99, 0.75 * code + 0.25 * uses);
    }

    /// <summary>Two versions of a function side by side. Lines are the same when only addresses differ.</summary>
    /// <param name="around">Same lines kept around each change; -1 = all.</param>
    public List<DiffLine> Lines(CodeFunction old, CodeFunction neu, int around = -1)
    {
        List<CodeLine> a = Code.Lines(Old, old), b = Code.Lines(New, neu);
        int head = 0, tail = 0;
        while (head < a.Count && head < b.Count && a[head].Key == b[head].Key) head++;
        while (tail < a.Count - head && tail < b.Count - head && a[^(tail + 1)].Key == b[^(tail + 1)].Key) tail++;
        int n = a.Count - head - tail, m = b.Count - head - tail;
        var res = new List<DiffLine>();
        for (var i = 0; i < head; i++) res.Add(new(' ', a[i].Text, b[i].Text));
        if ((long)n * m <= 9_000_000)
        {
            var lcs = new int[n + 1, m + 1];
            for (var i = n - 1; i >= 0; i--)
                for (var j = m - 1; j >= 0; j--)
                    lcs[i, j] = a[head + i].Key == b[head + j].Key ? lcs[i + 1, j + 1] + 1 : Math.Max(lcs[i + 1, j], lcs[i, j + 1]);
            for (int i = 0, j = 0; i < n || j < m;)
                if (i < n && j < m && a[head + i].Key == b[head + j].Key) res.Add(new(' ', a[head + i++].Text, b[head + j++].Text));
                else if (j >= m || i < n && lcs[i + 1, j] >= lcs[i, j + 1]) res.Add(new('-', a[head + i++].Text, ""));
                else res.Add(new('+', "", b[head + j++].Text));
        }
        else
        {
            for (var i = 0; i < n; i++) res.Add(new('-', a[head + i].Text, ""));
            for (var j = 0; j < m; j++) res.Add(new('+', "", b[head + j].Text));
        }
        for (var i = tail; i > 0; i--) res.Add(new(' ', a[^i].Text, b[^i].Text));
        if (around < 0) return res;
        var keep = new bool[res.Count];
        for (var i = 0; i < res.Count; i++)
            if (res[i].Mark != ' ') for (var k = Math.Max(0, i - around); k <= Math.Min(res.Count - 1, i + around); k++) keep[k] = true;
        var cut = new List<DiffLine>();
        for (var i = 0; i < res.Count; i++)
            if (keep[i]) cut.Add(res[i]);
            else if (cut.Count == 0 || cut[^1].Mark != '~') cut.Add(new('~', "…", "…"));
        return cut;
    }
}

static class SortedFunctions
{
    /// <summary>Position in a list sorted by address.</summary>
    public static int IndexOfFast(this List<CodeFunction> list, CodeFunction f)
    {
        int lo = 0, hi = list.Count - 1;
        while (lo <= hi)
        {
            var mid = (lo + hi) / 2;
            if (list[mid].Rva == f.Rva) return mid;
            if (list[mid].Rva < f.Rva) lo = mid + 1; else hi = mid - 1;
        }
        return -1;
    }
}
