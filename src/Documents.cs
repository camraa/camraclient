using System.Collections.Concurrent;
using System.Text.Json.Nodes;

namespace CamraClient;

/// <summary>
/// Word, Excel, PowerPoint and PDF files made by the agent, and exact calculations on spreadsheets. The work is done by the page
/// (wwwroot/files.js, the same file as CAMRA Web): the model writes text only, nothing it writes is run. Here: which file, and saving it.
/// </summary>
internal static class Documents
{
    public const string Create = "create_document", Analyze = "analyze_data";
    static readonly TimeSpan Limit = TimeSpan.FromSeconds(120);

    sealed record Job(TaskCompletionSource<JsonObject> Done, string Root);
    static readonly ConcurrentDictionary<string, Job> Jobs = new();

    /// <summary>Sends a job to the page (Bridge.cs).</summary>
    public static Action<string, JsonNode?>? Emit;

    public static bool Handles(string name) => name is Create or Analyze;
    public static bool IsTable(string path) => Path.GetExtension(path).ToLowerInvariant() is ".csv" or ".tsv" or ".xlsx" or ".xlsm";
    static string? Format(string path) => Path.GetExtension(path).ToLowerInvariant() is ".docx" or ".xlsx" or ".pptx" or ".pdf" ? Path.GetExtension(path)[1..].ToLowerInvariant() : null;

    /// <summary>Extension of a file saved from the page (a document, or a chart as a picture); null = refused.</summary>
    public static (string Ext, string Filter)? Kind(string name) => Path.GetExtension(name).ToLowerInvariant() switch
    {
        ".docx" => (".docx", "Word|*.docx"),
        ".xlsx" => (".xlsx", "Excel|*.xlsx"),
        ".pptx" => (".pptx", "PowerPoint|*.pptx"),
        ".pdf" => (".pdf", "PDF|*.pdf"),
        ".png" => (".png", "PNG|*.png"),
        _ => null,
    };

    /// <param name="path">Already resolved, and inside the folder allowed for this turn (Tools.cs).</param>
    /// <param name="root">Where the charts of the document may look for a spreadsheet.</param>
    public static async Task<string> Execute(string name, string path, JsonNode? args, Session s, string root, CancellationToken ct)
    {
        if (name == Analyze)
        {
            if (!IsTable(path)) return "Erreur : analyze_data lit les fichiers .csv, .tsv, .xlsx et .xlsm.";
            if (!File.Exists(path)) return $"Erreur : fichier introuvable : {path}";
            var data = Convert.ToBase64String(await Task.Run(() => DocText.ReadShared(path), ct));
            var r = await Ask(new JsonObject { ["kind"] = "analyze", ["name"] = Path.GetFileName(path), ["data"] = data, ["queries"] = args?["queries"]?.DeepClone() }, root, ct);
            return r["text"]?.ToString() ?? "";
        }
        if (Format(path) is not { } type) return "Erreur : le nom du fichier doit finir par .docx, .xlsx, .pptx ou .pdf.";
        var content = args?["content"]?.ToString() ?? "";
        if (content.Trim() == "") return "Erreur : content est vide.";
        var title = args?["title"]?.ToString() is { Length: > 0 } t ? t : Path.GetFileNameWithoutExtension(path);
        var made = await Ask(new JsonObject { ["kind"] = "make", ["type"] = type, ["title"] = title, ["content"] = content }, root, ct);
        var bytes = Convert.FromBase64String(made["data"]?.ToString() ?? "");
        if (bytes.Length == 0) return "Erreur : le document n'a pas pu être créé.";
        Changes.Record(s, path, Create);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllBytesAsync(path, bytes, CancellationToken.None);
        }
        catch (IOException) when (File.Exists(path)) { return $"Erreur : {path} est sans doute ouvert dans un autre logiciel. Demande à l'utilisateur de le fermer, ou choisis un autre nom."; }
        finally { Changes.Done(s.Id, path); }
        var missing = made["errors"] is JsonArray { Count: > 0 } e ? "\nGraphiques manquants, à corriger : " + string.Join(" ; ", e.Select(x => x?.ToString())) : "";
        return $"Créé : {path} ({Math.Max(1, bytes.Length / 1024)} Ko){missing}";
    }

    static async Task<JsonObject> Ask(JsonObject job, string root, CancellationToken ct)
    {
        if (Emit is not { } emit) throw new Exception("la fenêtre de l'application n'est pas prête.");
        var id = Guid.NewGuid().ToString("N");
        var j = new Job(new(TaskCreationOptions.RunContinuationsAsynchronously), root);
        Jobs[id] = j;
        try
        {
            job["id"] = id;
            emit("docs.job", job);
            var r = await j.Done.Task.WaitAsync(Limit, ct);
            if (r["error"]?.ToString() is { Length: > 0 } bad) throw new Exception(bad);
            return r;
        }
        catch (TimeoutException) { throw new Exception("le document a pris trop de temps."); }
        finally { Jobs.TryRemove(id, out _); }
    }

    /// <summary>The answer of the page to a job.</summary>
    public static bool Answer(string id, JsonObject result) => Jobs.TryGetValue(id, out var j) && j.Done.TrySetResult((JsonObject)result.DeepClone());

    /// <summary>A spreadsheet of the project named by a chart: only a table, only inside the folder of the conversation (or of the job). null = none.</summary>
    public static byte[]? Read(string name, string job, Session? s)
    {
        var root = job != "" ? (Jobs.TryGetValue(job, out var j) ? j.Root : "") : s?.Cwd ?? "";
        if (root == "" || !IsTable(name)) return null;
        try
        {
            var path = Tools.Confine(root, Path.Combine(root, name));
            return File.Exists(path) ? DocText.ReadShared(path) : null;
        }
        catch { return null; }
    }
}
