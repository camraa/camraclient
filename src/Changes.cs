using System.Text.Json;
using System.Text.Json.Nodes;

namespace CamraClient;

/// <summary>Snapshots of files before the agent writes them, so every change can be reviewed and undone.</summary>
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
        public bool Reverted { get; set; }
        public bool Dropped { get; set; }   // left as is by a rewind ("revenir ici" without restoring files): never undone by a later rewind
    }

    static readonly object Lock = new();
    static string Dir(string sessionId) => System.IO.Path.Combine(Store.Instance.DataDir, "changes", new string(sessionId.Where(char.IsLetterOrDigit).ToArray()));
    static string IndexPath(string sessionId) => System.IO.Path.Combine(Dir(sessionId), "index.json");

    static List<Entry> Load(string sessionId)
    {
        try { return JsonSerializer.Deserialize<List<Entry>>(File.ReadAllText(IndexPath(sessionId)), Store.Json) ?? new(); }
        catch { return new(); }
    }

    static void Save(string sessionId, List<Entry> list)
    {
        Directory.CreateDirectory(Dir(sessionId));
        File.WriteAllText(IndexPath(sessionId), JsonSerializer.Serialize(list, Store.Json));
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
            Directory.CreateDirectory(Dir(s.Id));
            if (e.Existed && new FileInfo(path).Length <= 20_000_000)
            {
                e.Before = e.Id + ".bak";
                File.Copy(path, System.IO.Path.Combine(Dir(s.Id), e.Before), true);
            }
            list.Add(e);
            Save(s.Id, list);
        }
    }

    public static JsonArray List(string sessionId)
    {
        lock (Lock)
        {
            var arr = new JsonArray();
            foreach (var e in Load(sessionId))
                arr.Add(new JsonObject
                {
                    ["id"] = e.Id, ["path"] = e.Path, ["existed"] = e.Existed, ["ts"] = e.Ts,
                    ["msgIndex"] = e.MsgIndex, ["tool"] = e.Tool, ["reverted"] = e.Reverted, ["dropped"] = e.Dropped,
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
            var before = e.Existed && e.Before != "" ? ReadText(System.IO.Path.Combine(Dir(sessionId), e.Before)) : "";
            var next = list.Skip(i + 1).FirstOrDefault(x => string.Equals(x.Path, e.Path, StringComparison.OrdinalIgnoreCase));
            var after = next != null ? (next.Existed && next.Before != "" ? ReadText(System.IO.Path.Combine(Dir(sessionId), next.Before)) : "") : ReadText(e.Path);
            return new JsonObject { ["path"] = e.Path, ["before"] = before, ["after"] = after, ["existed"] = e.Existed };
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
            var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int k = list.Count - 1; k >= 0; k--)
            {
                var e = list[k];
                if (e.MsgIndex <= msgIndex || e.Reverted || e.Dropped) continue;
                if (!restore) { e.Dropped = true; continue; }
                if (e.Existed && e.Before != "")
                {
                    Directory.CreateDirectory(System.IO.Path.GetDirectoryName(e.Path)!);
                    File.Copy(System.IO.Path.Combine(Dir(sessionId), e.Before), e.Path, true);
                }
                else if (!e.Existed && File.Exists(e.Path)) File.Delete(e.Path);
                e.Reverted = true;
                files.Add(e.Path);
            }
            Save(sessionId, list);
            return files.Count;
        }
    }

    /// <summary>Undo this change and every later change (latest first).</summary>
    public static int RevertFrom(string sessionId, string id)
    {
        lock (Lock)
        {
            var list = Load(sessionId);
            var i = list.FindIndex(x => x.Id == id);
            if (i < 0) throw new Exception("Modification introuvable.");
            int n = 0;
            for (int k = list.Count - 1; k >= i; k--)
            {
                var e = list[k];
                if (e.Reverted) continue;
                if (e.Existed && e.Before != "")
                {
                    Directory.CreateDirectory(System.IO.Path.GetDirectoryName(e.Path)!);
                    File.Copy(System.IO.Path.Combine(Dir(sessionId), e.Before), e.Path, true);
                }
                else if (!e.Existed && File.Exists(e.Path)) File.Delete(e.Path);
                e.Reverted = true;
                n++;
            }
            Save(sessionId, list);
            return n;
        }
    }
}
