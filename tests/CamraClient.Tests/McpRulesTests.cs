using System.Text.Json.Nodes;

namespace CamraClient.Tests;

/// <summary>MCP tools allowed for good in a project (McpRules.cs), with a real server.</summary>
[Collection("settings")]
public sealed class McpRulesTests : IDisposable
{
    readonly string _dir = Directory.CreateDirectory(Path.Combine(TestSetup.DataDir, "rules-" + Guid.NewGuid().ToString("N")[..8])).FullName;
    readonly List<McpServerConfig> _servers = St.McpServers;
    static Settings St => Store.Instance.Settings;

    public McpRulesTests() { St.McpRules = new(); St.AutoAccept = false; }
    public void Dispose() { St.McpRules = new(); St.McpServers = _servers; Mcp.Instance.StopAll(); }

    const string Js = """
        require('readline').createInterface({ input: process.stdin }).on('line', l => {
          const m = JSON.parse(l); if (m.id === undefined) return;
          const r = m.method === 'initialize' ? { protocolVersion: '2025-06-18', capabilities: { tools: {} }, serverInfo: { name: 't', version: '1' } }
            : m.method === 'tools/list' ? { tools: ['lire', 'ecrire'].map(name => ({ name, inputSchema: { type: 'object', properties: {} } })) }
            : { content: [{ type: 'text', text: 'fait' }] };
          console.log(JSON.stringify({ jsonrpc: '2.0', id: m.id, result: r }));
        });
        """;

    McpServerConfig Server(string extra = "")
    {
        var js = Path.Combine(_dir, "s.js");
        File.WriteAllText(js, Js);
        return new() { Name = "outil", Command = "node", Args = extra == "" ? [js] : [js, extra], Enabled = true };
    }

    static (string, JsonObject)[] Call(string tool) => [("mcp__outil__" + tool, new JsonObject())];
    Task<(Session S, List<string> Asked, int Calls)> Play(McpServerConfig c, string answer, string? dir = null, Action<Session>? setup = null) =>
        FakeModel.Play(dir ?? _dir, new([Call("lire"), Call("ecrire"), Call("lire"), []]), _ => answer, servers: [c], setup: setup);

    [Fact]
    public async Task Allowed_for_the_project_is_kept_and_can_be_taken_back()
    {
        var c = Server();
        var (s, asked, _) = await Play(c, "project");
        Assert.Equal(["mcp__outil__lire", "mcp__outil__ecrire"], asked);
        Assert.Equal(3, s.Messages.OfType<JsonObject>().Count(m => m["role"]?.ToString() == "tool" && m["content"]!.ToString().Contains("fait")));
        Assert.Empty((await Play(c, "deny")).Asked);                                 // another conversation, same folder

        var other = Directory.CreateDirectory(_dir + "-autre").FullName;
        Assert.Equal(3, (await Play(c, "allow", other)).Asked.Count);                // another project

        St.McpServers = [c];
        McpRules.Set(_dir, "outil", ["lire"], false);
        Assert.Equal(["ecrire"], McpRules.List(_dir)["servers"]!["outil"]!["allowed"]!.AsArray().Select(x => x!.ToString()));
        Assert.Equal(1, (int)McpRules.List(other)["others"]![0]!["tools"]!);
        Assert.Equal(["mcp__outil__lire", "mcp__outil__lire"], (await Play(c, "allow")).Asked);
        St.McpServers = [];                                                          // even when the server is gone
        McpRules.Set(_dir, "outil", null, false);
        Assert.Empty(St.McpRules);
    }

    [Fact]
    public async Task Allow_all_is_for_the_tools_and_the_program_of_today()
    {
        var c = Server();
        St.McpServers = [c];
        await Mcp.Instance.EnsureStarted();
        McpRules.Set(_dir, "outil", null, true);
        Assert.Equal(["ecrire", "lire"], St.McpRules.Select(r => r.Tool).Order());
        Assert.Empty((await Play(c, "deny")).Asked);
        Assert.Equal(3, (await Play(Server("--autre"), "allow")).Asked.Count);       // same name, another command
    }

    [Fact]
    public async Task Somebody_elses_assistant_still_asks_every_time()
    {
        var c = Server();
        St.McpServers = [c];
        await Mcp.Instance.EnsureStarted();
        McpRules.Set(_dir, "outil", null, true);
        var before = St.McpRules.Count;
        var (_, asked, _) = await Play(c, "project", setup: s => s.Messages.Add(new JsonObject { ["role"] = "user", ["content"] = "[Skill « x »]\n[Boutique Camra : x]\nfais" }));
        Assert.Equal(3, asked.Count);
        Assert.Equal(before, St.McpRules.Count);
    }

    [Fact]
    public void An_unknown_server_or_folder_is_refused()
    {
        St.McpServers = [];
        Assert.ThrowsAny<Exception>(() => McpRules.Set(_dir, "rien", null, true));
        Assert.ThrowsAny<Exception>(() => McpRules.Set("", "rien", null, true));
        Assert.False(McpRules.Allowed(_dir, "mcp__rien__lire"));
    }
}
