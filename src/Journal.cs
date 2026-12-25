namespace CamraClient;

/// <summary>
/// Technical journal of the app, attached to a bug report if the user keeps it (BugReport.cs, report.js): starts, turns, tools
/// by name, errors. Never a message, an answer, a command or the content of a file. Kept in DataDir/journal.log, two files of
/// <see cref="MaxBytes"/> at most; nothing leaves the PC unless the user sends it.
/// </summary>
public static class Journal
{
    internal const int MaxBytes = 200_000;
    const int MaxDetail = 300;
    static readonly object Gate = new();

    static string FilePath => Path.Combine(Store.Instance.DataDir, "journal.log");

    /// <param name="detail">The error message; masked by Crash.Scrub.</param>
    public static void Add(string what, string detail = "")
    {
        try
        {
            var at = DateTime.Now;
            detail = Crash.Scrub(detail).ReplaceLineEndings(" ");
            if (detail.Length > MaxDetail) detail = detail[..MaxDetail] + "…";
            lock (Gate)
            {
                if (File.Exists(FilePath) && new FileInfo(FilePath).Length > MaxBytes) File.Move(FilePath, FilePath + ".old", true);
                File.AppendAllText(FilePath, $"{at:yyyy-MM-dd HH:mm:ss} {what}{(detail == "" ? "" : " : " + detail)}\n");
            }
        }
        catch { /* the journal never gets in the way */ }
    }

    /// <summary>The end of the journal, <paramref name="max"/> characters at most, from the start of a line.</summary>
    public static string Tail(int max = 40_000)
    {
        lock (Gate)
        {
            var text = "";
            foreach (var f in new[] { FilePath + ".old", FilePath })
                try { if (File.Exists(f)) text += File.ReadAllText(f); } catch { }
            if (text.Length <= max) return text;
            text = text[^max..];
            return text[(text.IndexOf('\n') + 1)..];
        }
    }
}
