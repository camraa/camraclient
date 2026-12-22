using System.Collections.Concurrent;
using System.Text.Json.Nodes;

namespace CamraClient;

/// <summary>
/// Projects of the camra.fr account, the same as in CAMRA Web: instructions, files and conversations (camra-api, spaces.js).
/// The site knows which conversation is in which project and prepares what the model gets: a text for the system prompt and,
/// when the files are too big to be sent whole, two tools that run on the site. Not the folders the agent works in.
/// </summary>
public static class Spaces
{
    sealed record Context(string Prompt, JsonArray Tools);

    static readonly ConcurrentDictionary<string, Context> Known = new();   // session id -> what its project adds
    static string _key = "";

    /// <summary>Asked at every turn: a change made on another device counts at once. Offline, the last answer is kept.</summary>
    public static async Task Refresh(Session s, CancellationToken ct)
    {
        var key = Store.Instance.ApiKey;
        if (key != _key) { _key = key; Known.Clear(); }
        if (key == "") return;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(6));
        try { Load(s.Id, await SiteClient.SpaceContext(s.Id, cts.Token)); }
        catch when (!ct.IsCancellationRequested) { }
    }

    internal static void Load(string sessionId, JsonNode? answer)
    {
        if (answer is not JsonObject o || !o.ContainsKey("space")) return;
        if (o["space"] is JsonObject x) Known[sessionId] = new(x["prompt"]?.ToString() ?? "", x["tools"] as JsonArray ?? new());
        else Known.TryRemove(sessionId, out _);
    }

    public static string Prompt(Session s) => Known.TryGetValue(s.Id, out var c) ? c.Prompt : "";

    public static void AddTools(JsonArray defs, Session s)
    {
        if (!Known.TryGetValue(s.Id, out var c)) return;
        foreach (var t in c.Tools)
            if (Handles(t?["function"]?["name"]?.ToString() ?? "")) defs.Add(t!.DeepClone());
    }

    public static bool Handles(string tool) => tool is "search_project_files" or "read_project_file";

    public static async Task<string> Execute(string tool, JsonNode? args, Session s, CancellationToken ct)
    {
        try
        {
            var r = await SiteClient.SpaceTool(new JsonObject { ["conversation"] = s.Id, ["name"] = tool, ["args"] = args?.DeepClone() }, ct);
            return r?["text"]?.ToString() ?? "Erreur : réponse vide.";
        }
        catch (Exception ex) when (!ct.IsCancellationRequested) { return "Erreur : camra.fr n'a pas répondu (" + ex.Message + ")."; }
    }
}
