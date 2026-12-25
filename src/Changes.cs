using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace CamraClient;

/// <summary>
/// Snapshots of files before the agent writes them, so every change can be reviewed and undone.
/// An undo keeps what it replaces and can itself be undone ("Rétablir") until the agent changes a file again.
/// </summary>
public static class Changes
{
    sealed class Entry
    {
        public string Id { get; set; } = "";
        public string Path { get; set; } = "";
        public bool Existed { get; set; }
        public string Before { get; set; } = "";   // snapshot file name
        public long Ts { get; set; }
        public int MsgIndex { get; set; }
        public string Tool { get; set; } = "";
        public string From { get; set; } = "";      // a move: where the file was (no copy is made of it)
        public bool Reverted { get; set; }
        public bool Dropped { get; set; }   // left as is by a rewind ("revenir ici" without restoring files): never undone by a later rewind
        public string NewDir { get; set; } = "";    // topmost folder that did not exist yet: removed with the file if it is empty
        public string? After { get; set; }          // fingerprint of the file once written (null = unknown)
        public string Undo { get; set; } = "";      // the undo that reverted this change
        public bool CanRedo { get; set; }
        public string Redo { get; set; } = "";      // on the first change of each file: the file as that undo found it ("" = no file)
    }

    internal const long MaxCopy = 20_000_000;
    static readonly StringComparer Paths = StringComparer.OrdinalIgnoreCase;

    static readonly object Lock = new();
    static string Dir(string sessionId) => System.IO.Path.Combine(Store.Instance.DataDir, "changes", new string(sessionId.Where(char.IsLetterOrDigit).ToArray()));
    static string IndexPath(string sessionId) => System.IO.Path.Combine(Dir(sessionId), "index.json");

    /// <summary>Last write time of the list (ticks, 0 = no change kept for this conversation).</summary>
    public static long Stamp(string sessionId)
    {
        try { var p = IndexPath(sessionId); return File.Exists(p) ? File.GetLastWriteTimeUtc(p).Ticks : 0; } catch { return 0; }
    }

    static List<Entry> Load(string sessionId)
    {
        try { return JsonSerializer.Deserialize<List<Entry>>(File.ReadAllText(IndexPath(sessionId)), Store.Json) ?? new(); }
        catch { return new(); }
    }

    static void Save(string sessionId, List<Entry> list)
    {
        Directory.CreateDirectory(Dir(sessionId));
        var tmp = IndexPath(sessionId) + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(list, Store.Json));
        File.Move(tmp, IndexPath(sessionId), true);
    }

    /// <summary>The conversation is deleted: so are the copies of the files it changed.</summary>
    public static void Forget(string sessionId)
    {
        if (!sessionId.Any(char.IsLetterOrDigit)) return; // would be the folder of every conversation
        lock (Lock) try { if (Directory.Exists(Dir(sessionId))) Directory.Delete(Dir(sessionId), true); } catch { } // a file held by another program
    }

    public static void Record(Session s, string path, string tool)
    {
        lock (Lock)
        {
            var list = Load(s.Id);
            var e = new Entry
            {
                Id = Guid.NewGuid().ToString("N")[..10],
                Path = path,
                Existed = File.Exists(path),
                Ts = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                MsgIndex = s.Messages.Count,
                Tool = tool,
            };
            for (var d = System.IO.Path.GetDirectoryName(path); !string.IsNullOrEmpty(d) && !Directory.Exists(d); d = System.IO.Path.GetDirectoryName(d)) e.NewDir = d;
            Directory.CreateDirectory(Dir(s.Id));
            if (e.Existed && new FileInfo(path).Length <= MaxCopy)
            {
                e.Before = e.Id + ".bak";
                File.Copy(path, System.IO.Path.Combine(Dir(s.Id), e.Before), true);
            }
            list.Add(e);
            Save(s.Id, list);
        }
    }

    /// <summary>Moves a file, never over another one. Undone by moving it back.</summary>
    public static void Move(Session s, string from, string to)
    {
        lock (Lock)
        {
            var list = Load(s.Id);
            var e = new Entry { Id = Guid.NewGuid().ToString("N")[..10], Path = to, From = from, Ts = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), MsgIndex = s.Messages.Count, Tool = Work.Organize };
            for (var d = System.IO.Path.GetDirectoryName(to); !string.IsNullOrEmpty(d) && !Directory.Exists(d); d = System.IO.Path.GetDirectoryName(d)) e.NewDir = d;
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(to)!);
            // written first: if the app stops in between, the undo finds nothing to move back and says so
            list.Add(e);
            Save(s.Id, list);
            try { File.Move(from, to); }
            catch
            {
                list.Remove(e);
                Save(s.Id, list);
                RemoveEmpty(e);
                throw;
            }
            EndRedo(s.Id, list);
            Save(s.Id, list);
        }
    }

    static void EndRedo(string sessionId, List<Entry> list)
    {
        foreach (var x in list.Where(x => x.CanRedo)) { x.CanRedo = false; Forget(sessionId, x.Redo); x.Redo = ""; }
    }

    /// <summary>After the write: a write that failed or changed nothing is forgotten; a real one ends the redo of earlier undos.</summary>
    public static void Done(string sessionId, string path)
    {
        lock (Lock)
        {
            var list = Load(sessionId);
            var e = list.FindLast(x => Paths.Equals(x.Path, path));
            if (e == null || e.After != null || e.Reverted) return;
            e.After = Print(path);
            if (e.Existed ? e.Before != "" && e.After == Print(Copy(sessionId, e.Before)) : e.After == "")
            {
                list.Remove(e);
                Forget(sessionId, e.Before);
            }
            else EndRedo(sessionId, list);
            Save(sessionId, list);
        }
    }

    /// <summary>After a hook of the user (a formatter…): its changes count as part of the agent's, so an undo does not take them for somebody else's. True if the file changed.</summary>
    public static bool Rewritten(string sessionId, string path)
    {
        lock (Lock)
        {
            var list = Load(sessionId);
            var e = list.FindLast(x => Paths.Equals(x.Path, path));
            if (e?.After == null || e.Reverted || Print(path) is not { } now || now == e.After) return false;
            e.After = now;
            Save(sessionId, list);
            return true;
        }
    }

    static string Copy(string sessionId, string name) => System.IO.Path.Combine(Dir(sessionId), name);
    static void Forget(string sessionId, string name) { if (name != "") try { File.Delete(Copy(sessionId, name)); } catch { } }

    /// <summary>"" = no file, null = cannot tell (too big, locked).</summary>
    static string? Print(string path)
    {
        try
        {
            if (!File.Exists(path)) return "";
            using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return f.Length > MaxCopy ? null : Convert.ToHexString(SHA256.HashData(f));
        }
        catch { return null; }
    }

    public static JsonArray List(string sessionId)
    {
        lock (Lock)
        {
            var arr = new JsonArray();
            var list = Load(sessionId);
            var next = NextRedo(list);
            foreach (var e in list)
                arr.Add(new JsonObject
                {
                    ["id"] = e.Id, ["path"] = e.Path, ["existed"] = e.Existed, ["ts"] = e.Ts,
                    ["msgIndex"] = e.MsgIndex, ["tool"] = e.Tool, ["reverted"] = e.Reverted, ["dropped"] = e.Dropped,
                    ["from"] = e.From, ["undo"] = e.Undo, ["canRedo"] = e.CanRedo && e.Undo == next,
                });
            return arr;
        }
    }

    static string ReadText(string path)
    {
        try
        {
            if (!File.Exists(path)) return "";
            var fi = new FileInfo(path);
            return fi.Length > 400_000 ? "(fichier trop gros pour afficher le diff)" : TextFile.Read(path).Text;
        }
        catch (Exception ex) { return "(" + ex.Message + ")"; }
    }

    /// <summary>Before = snapshot taken before this change; After = state right after it (next snapshot of same file, or current file).</summary>
    public static JsonObject Diff(string sessionId, string id)
    {
        lock (Lock)
        {
            var list = Load(sessionId);
            var i = list.FindIndex(x => x.Id == id);
            if (i < 0) throw new Exception("Modification introuvable.");
            var e = list[i];
            if (e.From != "") return new JsonObject { ["path"] = e.Path, ["from"] = e.From, ["before"] = "", ["after"] = "", ["existed"] = false };
            var before = e.Existed && e.Before != "" ? ReadText(System.IO.Path.Combine(Dir(sessionId), e.Before)) : "";
            var next = list.Skip(i + 1).FirstOrDefault(x => string.Equals(x.Path, e.Path, StringComparison.OrdinalIgnoreCase));
            var after = next != null ? (next.Existed && next.Before != "" ? ReadText(System.IO.Path.Combine(Dir(sessionId), next.Before)) : "") : ReadText(e.Path);
            return new JsonObject { ["path"] = e.Path, ["before"] = before, ["after"] = after, ["existed"] = e.Existed, ["changed"] = next == null && !e.Reverted && e.After is { } print && print != Print(e.Path) };
        }
    }

    /// <summary>Files changed by the agent after message <paramref name="msgIndex"/> and still in place (for the "revenir ici" dialog).</summary>
    public static List<string> ActiveAfter(string sessionId, int msgIndex)
    {
        lock (Lock)
            return Load(sessionId).Where(e => e.MsgIndex > msgIndex && !e.Reverted && !e.Dropped)
                .Select(e => e.Path).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>
    /// Rewind support: the changes made after message <paramref name="msgIndex"/> are undone (latest first) when
    /// <paramref name="restore"/> is true, or marked as kept otherwise. Either way they no longer count for later rewinds,
    /// so the remaining entries always follow the conversation's message order.
    /// </summary>
    public static int RewindAfter(string sessionId, int msgIndex, bool restore)
    {
        lock (Lock)
        {
            var list = Load(sessionId);
            var after = list.Where(e => e.MsgIndex > msgIndex && !e.Dropped).ToList();
            var files = restore ? Revert(sessionId, list, after, "r" + msgIndex) : new Result();
            if (files.Failed.Count == 0)
                foreach (var e in after)
                {
                    e.Dropped = true;   // their messages are gone: nothing to redo
                    e.CanRedo = false;
                    Forget(sessionId, e.Redo);
                    e.Redo = "";
                }
            Save(sessionId, list);
            files.ThrowIfFailed();
            return files.Files.Count;
        }
    }

    /// <summary>Undo this change and every later change.</summary>
    public static int RevertFrom(string sessionId, string id)
    {
        lock (Lock)
        {
            var list = Load(sessionId);
            var i = list.FindIndex(x => x.Id == id);
            if (i < 0) throw new Exception("Modification introuvable.");
            var r = Revert(sessionId, list, list.Skip(i), "c" + id);
            Save(sessionId, list);
            r.ThrowIfFailed();
            return r.Changes;
        }
    }

    // ------------------------------------------------------------------ undo / redo of an answer

    sealed class Result
    {
        public int Changes;
        public readonly List<string> Files = new(), Kept = new(), Failed = new();
        public void ThrowIfFailed()
        {
            if (Failed.Count > 0) throw new Exception("Fichiers non restaurés (ouverts dans un autre programme ?) : " + string.Join(", ", Failed));
        }
        public JsonObject Json() => new() { ["files"] = Files.Count, ["kept"] = Names(Kept), ["failed"] = Names(Failed) };
    }

    static JsonArray Names(IEnumerable<string> paths) => new(paths.Select(p => (JsonNode)p).ToArray());

    /// <summary>
    /// Puts each file back as it was before the first of these changes. A file that cannot be written now stays "changed"
    /// (the undo can be tried again); a file too big to have been copied is left as it is.
    /// </summary>
    static Result Revert(string sessionId, List<Entry> list, IEnumerable<Entry> changes, string undo)
    {
        changes = changes.Where(e => !e.Reverted && !e.Dropped).ToList();
        if (changes.Any(e => e.From != "")) return RevertSteps(sessionId, changes, undo);
        var r = new Result();
        foreach (var g in changes.Where(e => !e.Reverted && !e.Dropped).GroupBy(e => e.Path, Paths).ToList())
        {
            var first = g.First();
            if (first.Existed && first.Before == "")
            {
                foreach (var e in g) e.Dropped = true;
                r.Kept.Add(first.Path);
                continue;
            }
            try
            {
                var redo = "";
                if (File.Exists(first.Path)) File.Copy(first.Path, Copy(sessionId, redo = first.Id + ".redo"), true);
                Put(sessionId, first.Path, first.Before);
                if (!first.Existed) RemoveEmpty(first);
                first.Redo = redo;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { r.Failed.Add(first.Path); continue; }
            foreach (var e in g) { e.Reverted = true; e.Undo = undo; e.CanRedo = true; r.Changes++; }
            r.Files.Add(first.Path);
        }
        return r;
    }

    /// <summary>
    /// The same when files were moved: a path may have held several files, so each change is undone on its own, the latest first.
    /// Stops at the first one that cannot be: those before it depend on it. Not offered again as a redo.
    /// </summary>
    static Result RevertSteps(string sessionId, IEnumerable<Entry> changes, string undo)
    {
        var r = new Result();
        var files = new HashSet<string>(Paths);
        foreach (var e in changes.Reverse())
        {
            if (e.From == "" && e.Existed && e.Before == "") { e.Dropped = true; r.Kept.Add(e.Path); continue; }
            try
            {
                if (e.From == "") Put(sessionId, e.Path, e.Before);
                else
                {
                    Directory.CreateDirectory(System.IO.Path.GetDirectoryName(e.From)!);
                    File.Move(e.Path, e.From); // throws rather than replace a file that took its place
                }
                if (!e.Existed) RemoveEmpty(e);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { r.Failed.Add(e.Path); break; }
            e.Reverted = true; e.Undo = undo; e.CanRedo = false;
            r.Changes++;
            if (files.Add(e.Path)) r.Files.Add(e.Path);
        }
        return r;
    }

    /// <summary>The file becomes this copy, or disappears ("").</summary>
    static void Put(string sessionId, string path, string copy)
    {
        if (copy == "") { File.Delete(path); return; }
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        File.Copy(Copy(sessionId, copy), path, true);
    }

    static void RemoveEmpty(Entry e)
    {
        if (e.NewDir == "") return;
        try
        {
            for (var d = System.IO.Path.GetDirectoryName(e.Path); d != null && d.Length >= e.NewDir.Length; d = System.IO.Path.GetDirectoryName(d))
                Directory.Delete(d);   // throws when something else is in it
        }
        catch { }
    }

    /// <summary>What an undo of the answers after message <paramref name="msgIndex"/> would overwrite: files changed since by something else than the agent.</summary>
    public static JsonObject UndoInfo(string sessionId, int msgIndex)
    {
        lock (Lock)
        {
            var list = Load(sessionId).Where(e => e.MsgIndex > msgIndex && !e.Reverted && !e.Dropped).ToList();
            // a file that was moved goes back with what the user wrote in it since: nothing is lost
            var files = list.GroupBy(e => e.Path, Paths).Where(g => g.Last().From == "" && !list.Skip(list.IndexOf(g.Last()) + 1).Any(x => Paths.Equals(x.From, g.Key))).ToList();
            return new JsonObject
            {
                ["touched"] = Names(files.Where(g => g.Last().After is { } a && a != Print(g.Key)).Select(g => g.Key)),
            };
        }
    }

    /// <summary>Undo the changes of the answers after message <paramref name="msgIndex"/>, without cutting the conversation.</summary>
    public static JsonObject UndoAfter(string sessionId, int msgIndex)
    {
        lock (Lock)
        {
            var list = Load(sessionId);
            var r = Revert(sessionId, list, list.Where(e => e.MsgIndex > msgIndex), "t" + msgIndex);
            Save(sessionId, list);
            return r.Json();
        }
    }

    // undos are redone in the order of the conversation, each on top of the state it was made from
    static string? NextRedo(List<Entry> list) => list.Find(e => e.CanRedo) is { } e && !list.Skip(list.FindLastIndex(x => x.CanRedo) + 1).Any(x => !x.Reverted && !x.Dropped) ? e.Undo : null;

    /// <summary>Puts back what an undo removed. Files changed since that undo are only listed in "touched" unless <paramref name="force"/>.</summary>
    public static JsonObject Redo(string sessionId, string undo, bool force)
    {
        lock (Lock)
        {
            var list = Load(sessionId);
            if (undo == "" || NextRedo(list) != undo) throw new Exception("Ces modifications ne peuvent plus être rétablies.");
            var files = list.Where(e => e.CanRedo && e.Undo == undo).GroupBy(e => e.Path, Paths).ToList();
            var touched = files.Where(g => Print(g.Key) != (g.First().Existed ? Print(Copy(sessionId, g.First().Before)) : "")).Select(g => g.Key).ToList();
            if (touched.Count > 0 && !force) return new JsonObject { ["touched"] = Names(touched) };
            var r = new Result();
            foreach (var g in files)
            {
                var first = g.First();
                try { Put(sessionId, first.Path, first.Redo); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { r.Failed.Add(first.Path); continue; }
                g.Last().After = Print(first.Path);
                Forget(sessionId, first.Redo);
                foreach (var e in g) { e.Reverted = false; e.CanRedo = false; e.Undo = ""; e.Redo = ""; }
                r.Files.Add(first.Path);
            }
            Save(sessionId, list);
            return r.Json();
        }
    }

    /// <summary>For the model: its messages still say that these files were written.</summary>
    public static string Prompt(string sessionId)
    {
        List<string> files;
        lock (Lock)
            files = Load(sessionId).Where(e => !e.Dropped).GroupBy(e => e.Path, Paths).Where(g => g.Last() is { Reverted: true, Undo: not "" }).Select(g => g.Key).ToList();
        return files.Count == 0 ? "" :
            "L'utilisateur a annulé tes dernières modifications de ces fichiers, revenus à leur état d'avant (relis-les avant d'y toucher, et ne refais pas ces modifications sans qu'il le demande) :\n"
            + string.Concat(files.Take(30).Select(f => "- " + f + "\n")) + (files.Count > 30 ? $"… et {files.Count - 30} autres\n" : "");
    }
}
