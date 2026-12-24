using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace CamraClient;

/// <summary>
/// Writing styles: how the answers are written. The ready-made ones and the account's own come from camra.fr, the same as in
/// CAMRA Web (camra-api, styles.js); the conversation keeps the id of its style.
/// </summary>
public static class Styles
{
    static readonly object Lock = new();
    static Dictionary<string, string> _texts = new();   // id -> instruction
    static string _key = "";
    static long _at;

    /// <summary>"" = the normal style.</summary>
    public static bool Valid(string id) => Regex.IsMatch(id, @"^(?:concise|explain|formal|u[1-9]\d{0,14})?\z");

    /// <summary>The next turn reads the account again (a style was changed).</summary>
    public static void Invalidate() => Interlocked.Exchange(ref _at, 0);

    /// <summary>At most every 2 minutes, and only for a conversation that has a style. Offline, the last answer is kept.</summary>
    public static async Task Refresh(Session s, CancellationToken ct)
    {
        var key = Store.Instance.ApiKey;
        lock (Lock) if (key != _key) { _key = key; _texts = new(); _at = 0; }
        if (key == "" || s.Style == "" || (_at != 0 && Environment.TickCount64 - _at < 120_000)) return;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(5));
        try { Load(await SiteClient.Styles("/api/styles", null, cts.Token)); Interlocked.Exchange(ref _at, Environment.TickCount64); }
        catch when (!ct.IsCancellationRequested) { }
    }

    internal static void Load(JsonNode? answer)
    {
        if (answer is not JsonObject o) return;
        var texts = new Dictionary<string, string>();
        foreach (var list in new[] { o["presets"], o["mine"] })
            foreach (var x in list as JsonArray ?? new())
                if (x?["id"]?.ToString() is { Length: > 0 } id) texts[id] = x["text"]?.ToString() ?? "";
        lock (Lock) _texts = texts;
    }

    /// <summary>Same text as on the site. A style deleted since = the normal one.</summary>
    public static string Prompt(Session s)
    {
        string? text;
        lock (Lock) if (!_texts.TryGetValue(s.Style, out text) || text == "") return "";
        return "\n\nStyle d'écriture choisi par l'utilisateur, pour le ton, la longueur et la présentation de tes réponses (pas pour le code, ni pour les faits). S'il demande autre chose dans un message, sa demande passe avant.\n" + text + "\n";
    }
}
