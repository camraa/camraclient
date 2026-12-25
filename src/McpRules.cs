using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace CamraClient;

/// <summary>A tool of an MCP server that does not ask any more in one project folder.</summary>
public sealed class McpRule
{
    public string Cwd { get; set; } = "";
    public string Server { get; set; } = "";
    public string Key { get; set; } = "";    // what the server runs: another program under the same name asks again
    public string Tool { get; set; } = "";
}

/// <summary>
/// "Toujours dans ce projet" for the tools of MCP servers. "Tout autoriser" keeps the tools that the server has at that moment, one by
/// one: a tool that appears later asks. Never used for a turn asked from camra.fr, nor for somebody else's assistant, skill or plugin (Agent.cs).
/// </summary>
public static class McpRules
{
    static List<McpRule> All => Store.Instance.Settings.McpRules;

    static string Folder(string cwd) { var f = cwd.Trim().TrimEnd('\\', '/'); return OperatingSystem.IsLinux() ? f : f.ToLowerInvariant(); }

    static string KeyOf(McpServerConfig c) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
        string.Join("\n", new[] { c.Url, c.Command }.Concat(c.Args).Concat(c.Env.Keys.Order(StringComparer.Ordinal))))))[..24];

    static bool Is(McpRule r, string cwd, McpServerConfig c) => Folder(r.Cwd) == Folder(cwd) && r.Server == c.Name && r.Key == KeyOf(c);

    public static bool Allowed(string cwd, string fullName) =>
        cwd != "" && Mcp.Instance.Named(fullName) is var (c, tool) && All.Any(r => r.Tool == tool && Is(r, cwd, c));

    public static void Add(string cwd, string fullName)
    {
        if (Mcp.Instance.Named(fullName) is var (c, tool)) Set(cwd, c.Name, [tool], true);
    }

    /// <param name="tools">null = every tool the server has now (or, to take back, had).</param>
    public static void Set(string cwd, string server, IReadOnlyCollection<string>? tools, bool on)
    {
        if (string.IsNullOrWhiteSpace(cwd)) throw new Exception("Choisis d'abord un dossier de projet.");
        // to take back, the server may be gone or changed: its name is enough
        var kept = All.Where(r => !(Folder(r.Cwd) == Folder(cwd) && r.Server == server && (tools == null || tools.Contains(r.Tool)))).ToList();
        if (on)
        {
            var c = Store.Instance.Settings.McpServers.Find(x => x.Name == server) ?? throw new Exception("Serveur MCP introuvable.");
            if (Plugins.Foreign(server)) throw new Exception("Ce serveur vient d'un plugin écrit par une autre personne : chaque appel demande ton accord.");
            var now = Mcp.Instance.ToolsOf(server);
            if (now.Count == 0) throw new Exception("Ce serveur n'est pas démarré : ses outils ne sont pas encore connus.");
            kept.AddRange((tools ?? now).Where(now.Contains).Distinct().Select(t => new McpRule { Cwd = cwd, Server = server, Key = KeyOf(c), Tool = t }));
        }
        // a new list rather than a changed one: a turn may be reading it
        Store.Instance.ChangeSettings(st => st.McpRules = kept);
    }

    /// <summary>For the screen: the tools allowed in this folder by server, and the other folders that have rules.</summary>
    public static JsonObject List(string cwd)
    {
        var servers = new JsonObject();
        foreach (var c in Store.Instance.Settings.McpServers)
            servers[c.Name] = new JsonObject
            {
                ["foreign"] = Plugins.Foreign(c.Name),
                ["allowed"] = new JsonArray(All.Where(r => cwd != "" && Is(r, cwd, c)).Select(r => (JsonNode)r.Tool).ToArray()),
            };
        return new JsonObject
        {
            ["servers"] = servers,
            ["others"] = new JsonArray(All.Where(r => Folder(r.Cwd) != Folder(cwd)).GroupBy(r => (Folder(r.Cwd), r.Server))
                .Select(g => (JsonNode)new JsonObject { ["cwd"] = g.First().Cwd, ["server"] = g.Key.Server, ["tools"] = g.Count() }).ToArray()),
        };
    }
}
