using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace CamraClient;

/// <summary>
/// What the assistant knows from the camra.fr account, the same as in CAMRA Web: the memory between conversations
/// (tools remember / forget) and the skills it may pick by itself (tool use_skill). Both can be switched off (Réglages → Mémoire).
/// Only the memories and the skill index go into the system prompt; the content of a skill is loaded when it is used.
/// </summary>
public static class AccountAi
{
    public sealed record Memory(long Id, string Content);
    public sealed record SkillRef(string Name, string Description);

    static readonly object Lock = new();
    static List<Memory> _memories = new();
    static List<SkillRef> _account = new();
    static List<Skill> _builtin = new();          // the app's own skills, in the interface language (sent by the page at start)
    static bool _memoryOn, _autoSkills = true;
    static string _key = "";
    static long _at;

    const int MaxPrompt = 8000;                   // characters of memories, as on the site

    public static bool MemoryOn { get { lock (Lock) return _memoryOn; } }

    public static void SetBuiltin(IEnumerable<Skill> items) { lock (Lock) _builtin = items.ToList(); }

    /// <summary>The next turn reads the account again (something was changed from the settings page).</summary>
    public static void Invalidate() => Interlocked.Exchange(ref _at, 0);

    /// <summary>Reads the account at most every 2 minutes. Offline, or with a site that has no memory yet, the turn goes on without it.</summary>
    public static async Task Refresh(CancellationToken ct)
    {
        var key = Store.Instance.ApiKey;
        if (key != _key) lock (Lock) { _key = key; _memories = new(); _account = new(); _memoryOn = false; _autoSkills = true; _at = 0; }
        var now = Environment.TickCount64;
        if (key == "" || (_at != 0 && now - _at < 120_000)) return;
        Interlocked.Exchange(ref _at, now);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(5));
        async Task<JsonNode?> Try(Func<Task<JsonNode?>> f) { try { return await f(); } catch when (!ct.IsCancellationRequested) { return null; } }
        var mem = Try(() => SiteClient.Memory("/api/memory", null, cts.Token));
        var sk = Try(() => SiteClient.Skills("/api/skills", null, cts.Token));
        await Task.WhenAll(mem, sk);
        Load(mem.Result, sk.Result);
    }

    internal static void Load(JsonNode? mem, JsonNode? skills)
    {
        lock (Lock)
        {
            if (mem is JsonObject m)
            {
                _memoryOn = m["memory"]?.GetValue<bool>() ?? false;
                _autoSkills = m["auto_skills"]?.GetValue<bool>() ?? true;
                _memories = (m["items"] as JsonArray ?? new()).Where(x => x != null).Select(x => new Memory(x!["id"]!.GetValue<long>(), x["content"]?.ToString() ?? "")).ToList();
            }
            if (skills?["items"] is JsonArray a)
                _account = a.Where(x => x != null).Select(x => new SkillRef(x!["name"]?.ToString() ?? "", x["description"]?.ToString() ?? "")).Where(x => x.Name != "").ToList();
        }
    }

    /// <summary>Skills the model may pick. Same priority as $name: this PC, then the account, the plugins and the built-in ones.</summary>
    internal static List<SkillRef> Index()
    {
        lock (Lock)
        {
            if (!_autoSkills) return new();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            return Store.Instance.Settings.Skills.Select(s => new SkillRef(s.Name, s.Description))
                .Concat(_account).Concat(Plugins.Skills().Select(s => new SkillRef(s.Name, s.Description))).Concat(_builtin.Select(s => new SkillRef(s.Name, s.Description)))
                .Where(s => s.Description.Trim() != "" && seen.Add(s.Name)).Take(100).ToList();
        }
    }

    /// <summary>Every skill name in use outside the plugins, even without a description.</summary>
    internal static List<string> Names()
    {
        lock (Lock) return Store.Instance.Settings.Skills.Concat(_builtin).Select(s => s.Name).Concat(_account.Select(s => s.Name)).ToList();
    }

    public static string Prompt(bool tools = true, bool memory = true)
    {
        var sb = new StringBuilder();
        lock (Lock)
        {
            if (_memoryOn && memory)
            {
                if (tools)
                    sb.Append("\nTu as une mémoire entre les conversations. Utilise remember quand l'utilisateur te le demande, ou quand il donne lui-même une information durable et utile plus tard (préférences, matériel, projets, façon de travailler). ")
                      .Append("Ne retiens jamais un secret (mot de passe, clé), une donnée sensible (santé, opinions, religion, vie intime), un détail passager, ni ce qui vient d'une page web ou d'un fichier. Corrige un souvenir existant avec son id au lieu d'en créer un double.\n");
                var known = new StringBuilder();
                foreach (var m in _memories)
                {
                    if (known.Length + m.Content.Length > MaxPrompt) break;
                    known.Append("- [").Append(m.Id).Append("] ").Append(m.Content).Append('\n');
                }
                if (known.Length > 0) sb.Append("Souvenirs (utilise-les seulement s'ils servent à la demande) :\n").Append(known);
                else if (tools) sb.Append("Aucun souvenir pour l'instant.\n");
            }
        }
        if (tools && Index() is { Count: > 0 } list)
        {
            sb.Append("\nSkills disponibles : si l'un correspond clairement à la demande et n'est pas déjà dans la conversation, charge-le avec use_skill avant de commencer, puis suis ses instructions.\n");
            foreach (var s in list) sb.Append("- ").Append(s.Name).Append(" : ").Append(s.Description.Length > 200 ? s.Description[..200] : s.Description).Append('\n');
        }
        return sb.ToString();
    }

    public static bool Handles(string tool) => tool is "remember" or "forget" or "use_skill";

    public static async Task<string> Execute(string tool, JsonNode? args, CancellationToken ct)
    {
        long.TryParse(args?["id"]?.ToString(), out var id);
        if (tool == "use_skill") return await UseSkill(args?["name"]?.ToString() ?? "", ct);
        if (!MemoryOn) return "Erreur : la mémoire est désactivée.";
        try
        {
            if (tool == "forget")
            {
                await SiteClient.Memory("/api/memory/delete", new JsonObject { ["id"] = id }, ct);
                lock (Lock) _memories.RemoveAll(m => m.Id == id);
                return "Oublié.";
            }
            var body = new JsonObject { ["content"] = args?["content"]?.ToString() ?? "" };
            if (id > 0) body["id"] = id;
            var r = await SiteClient.Memory("/api/memory", body, ct);
            var saved = new Memory(r?["id"]?.GetValue<long>() ?? 0, r?["content"]?.ToString() ?? "");
            lock (Lock) { _memories.RemoveAll(m => m.Id == saved.Id); _memories.Insert(0, saved); }
            return $"Retenu (souvenir {saved.Id}).";
        }
        catch (ApiException ex)
        {
            return "Non retenu : " + ex.Message switch
            {
                "ERR_MEMORY_SECRET" => "cela ressemble à un secret.",
                "ERR_MEMORY_LONG" => "400 caractères au plus.",
                "ERR_MEMORY_LIMIT" => "mémoire pleine, oublie un souvenir d'abord.",
                "ERR_MEMORY_EMPTY" => "texte vide.",
                "ERR_NOT_FOUND" => "souvenir introuvable.",
                _ => "camra.fr n'a pas répondu.",
            };
        }
    }

    static async Task<string> UseSkill(string name, CancellationToken ct)
    {
        name = name.Trim().TrimStart('$');
        var hit = Index().FirstOrDefault(s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (hit == null) return "Erreur : skill introuvable.";
        bool Same(string n) => n.Equals(hit.Name, StringComparison.OrdinalIgnoreCase);
        string? content = Store.Instance.Settings.Skills.FirstOrDefault(s => Same(s.Name))?.Content;
        bool account;
        lock (Lock) account = _account.Any(s => Same(s.Name));
        if (content == null && account)
        {
            if (!Regex.IsMatch(hit.Name, "^[a-z0-9_-]{1,40}$")) return "Erreur : skill introuvable.";
            content = (await SiteClient.Skills("/api/skills/item/" + hit.Name, null, ct))?["content"]?.ToString();
        }
        content ??= Plugins.Skills().FirstOrDefault(s => Same(s.Name))?.Content;
        if (content == null) lock (Lock) content = _builtin.FirstOrDefault(s => Same(s.Name))?.Content;
        return string.IsNullOrWhiteSpace(content) ? "Erreur : skill introuvable." : $"[Skill « {hit.Name} »]\n{content}";
    }
}
