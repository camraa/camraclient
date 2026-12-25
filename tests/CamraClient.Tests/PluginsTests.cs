using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;

namespace CamraClient.Tests;

[Collection("settings")]
public sealed class PluginsTests : IDisposable
{
    readonly string _dir = Directory.CreateDirectory(Path.Combine(TestSetup.DataDir, "plug-" + Guid.NewGuid().ToString("N")[..8])).FullName;
    readonly List<McpServerConfig> _servers = St.McpServers;
    static Settings St => Store.Instance.Settings;

    public PluginsTests() => Reset(new());
    public void Dispose() => Reset(_servers);
    static void Reset(List<McpServerConfig> servers) { foreach (var p in St.Plugins.ToList()) Plugins.Remove(p.Id); St.McpServers = servers; St.AutoAccept = false; St.AutoTest = false; }

    void Put(string file, string text)
    {
        var p = Path.Combine(_dir, file);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllText(p, text);
    }

    const string Skill = "---\nname: Relecture\ndescription: >\n  relit\n  un fichier\n---\nFais la relecture.";

    void Full(string version = "1")
    {
        Put("camra-plugin.json", $$"""
            { "name": "Mon Plugin", "version": "{{version}}", "description": "essai", "author": { "name": "Zoé" },
              "hooks": [ { "name": "un", "command": "echo ${CAMRA_PLUGIN_ROOT}" }, { "name": "deux", "when": "end", "command": { "windows": "echo w", "unix": "echo u" } } ],
              "mcpServers": { "outil": { "command": "node", "args": ["${CAMRA_PLUGIN_ROOT}/s.js"], "env": { "CLE": "${CLE}", "MODE": "${MODE:-lecture}" } } } }
            """);
        Put("skills/relecture/SKILL.md", Skill);
        Put("agents/guetteur.md", "---\ndescription: surveille\n---\nTu surveilles.");
        Put("s.js", "// serveur");
    }

    static Task<JsonObject> Read(string from) => Plugins.Read(from, CancellationToken.None);
    static Plugin Install(JsonObject seen, int[] hooks, string[] servers, string? key = null) =>
        Plugins.Install(seen["token"]!.ToString(), [.. hooks], [.. servers], key == null ? new() : new() { ["CLE"] = key });

    [Fact]
    public async Task Reading_shows_everything_and_installs_nothing()
    {
        Full();
        var o = await Read(_dir);
        Assert.Empty(St.Plugins);
        Assert.Empty(St.McpServers);
        Assert.Equal("mon-plugin", o["name"]!.ToString());
        Assert.Equal("Zoé", o["author"]!.ToString());
        Assert.False((bool)o["ours"]!);
        Assert.Equal("relit un fichier", o["skills"]![0]!["description"]!.ToString());
        Assert.StartsWith("[Boutique Camra : plugin « mon-plugin »", o["skills"]![0]!["content"]!.ToString());
        var server = o["servers"]![0]!;
        Assert.Equal("CLE", server["needs"]![0]!.ToString());
        Assert.Equal("lecture", server["env"]!["MODE"]!.ToString());
        Assert.Contains(o["root"]!.ToString(), o["hooks"]![0]!["command"]!.ToString());    // the command shown is the one that runs
        Plugins.Cancel(o["token"]!.ToString());
        Assert.ThrowsAny<Exception>(() => Install(o, [], []));
    }

    [Fact]
    public async Task Only_what_was_accepted_is_switched_on()
    {
        Full();
        var o = await Read(_dir);
        Assert.Contains("CLE", Assert.ThrowsAny<Exception>(() => Install(o, [1], ["outil"])).Message);
        var p = Install(o, [1], ["outil"], "secret");
        Assert.Equal([false, true], p.Hooks.Select(h => h.Enabled));
        var c = Assert.Single(St.McpServers);
        Assert.Equal("secret", c.Env["CLE"]);
        Assert.True(File.Exists(c.Args[0]));
        Assert.Contains(AccountAi.Index(), s => s.Name == "relecture");
        Assert.Contains("guetteur", Tools.Definitions().ToJsonString());

        Plugins.Enable(p.Id, false);
        Assert.False(c.Enabled);
        Assert.DoesNotContain(AccountAi.Index(), s => s.Name == "relecture");
        Assert.Empty(Hooks.For("end", new Session { Mode = "agent", Cwd = _dir }));

        Plugins.Remove(p.Id);
        Assert.Empty(St.McpServers);
        Assert.False(Directory.Exists(p.Root));
    }

    [Fact]
    public async Task A_server_left_out_is_not_added()
    {
        Full();
        var p = Install(await Read(_dir), [], []);
        Assert.Empty(St.McpServers);
        Assert.All(p.Hooks, h => Assert.False(h.Enabled));
    }

    [Fact]
    public async Task An_update_replaces_the_old_version()
    {
        Full();
        var first = Install(await Read(_dir), [0], ["outil"], "a");
        Full("2");
        var seen = await Read(_dir + "/");
        Assert.Equal("1", seen["update"]!.ToString());
        Assert.Equal("relecture", seen["skills"]![0]!["name"]!.ToString());
        Install(seen, [0], ["outil"], "b");
        var p = Assert.Single(St.Plugins);
        Assert.Equal("2", p.Version);
        Assert.Equal("b", Assert.Single(St.McpServers).Env["CLE"]);
        Assert.False(Directory.Exists(first.Root));
    }

    [Fact]
    public async Task Names_already_used_are_kept_for_the_user()
    {
        Full();
        St.McpServers = [new McpServerConfig { Name = "outil", Command = "moi" }];
        St.Skills.Add(new Skill { Name = "relecture", Content = "la mienne" });
        try
        {
            var p = Install(await Read(_dir), [], ["outil-inconnu", "mon-plugin-outil"], "k");
            Assert.Equal("mon-plugin-relecture", p.Skills[0].Name);
            Assert.Equal(["outil", "mon-plugin-outil"], St.McpServers.Select(m => m.Name));
            Assert.True(Plugins.Owns("mcp__mon-plugin-outil__lire"));
            Assert.False(Plugins.Owns("mcp__outil__lire"));
        }
        finally { St.Skills.Clear(); }
    }

    [Fact]
    public async Task A_folder_with_several_plugins_offers_a_choice()
    {
        Put("a/camra-plugin.json", """{ "name": "a", "hooks": [ { "name": "x", "command": "echo" } ] }""");
        Put("b/.claude-plugin/plugin.json", """{ "name": "b", "hooks": "./hooks/hooks.json" }""");
        Put("b/hooks/hooks.json", "{}");
        Put("b/skills/x/SKILL.md", "Fais x.");
        Put("b/.mcp.json", """{ "srv": { "command": "${CLAUDE_PLUGIN_ROOT}/srv" } }""");
        var o = await Read(_dir);
        Assert.Equal(["a", "b"], o["choices"]!.AsArray().Select(x => x!.ToString()));
        var token = o["token"]!.ToString();
        Assert.ThrowsAny<Exception>(() => Plugins.Describe(token, "../.."));
        var b = Plugins.Describe(token, "b");
        Assert.True((bool)b["ignoredHooks"]!);
        Assert.Empty(b["hooks"]!.AsArray());
        Assert.StartsWith(b["root"]!.ToString(), b["servers"]![0]!["command"]!.ToString());
        Install(b, [], []);
        Assert.Equal(Path.Combine(_dir, "b"), St.Plugins[0].From);
    }

    [Theory]
    [InlineData("""{ "name": "x" }""")]
    [InlineData("""{ "hooks": [] }""")]
    [InlineData("pas du json")]
    [InlineData("""{ "name": "x", "hooks": [ { "name": "x", "command": "echo \u202E caché" } ] }""")]
    [InlineData("""{ "name": "x", "hooks": [ { "name": "x", "when": "toujours", "command": "echo" } ] }""")]
    [InlineData("""{ "name": "x", "mcpServers": { "x": { "url": "http://exemple.fr/mcp" } } }""")]
    public async Task A_bad_plugin_is_refused_and_leaves_nothing(string manifest)
    {
        Put("camra-plugin.json", manifest);
        await Assert.ThrowsAnyAsync<Exception>(() => Read(_dir));
        var dir = Path.Combine(Store.Instance.DataDir, "plugins");
        Assert.True(!Directory.Exists(dir) || Directory.GetDirectories(dir).Length == 0);
    }

    [Fact]
    public void An_archive_writes_only_in_its_folder()
    {
        Stream Zip(params string[] names)
        {
            var m = new MemoryStream();
            using (var z = new ZipArchive(m, ZipArchiveMode.Create, true))
                foreach (var n in names) { using var s = z.CreateEntry(n).Open(); s.Write(Encoding.UTF8.GetBytes(n)); }
            return m;
        }
        Plugins.Unzip(Zip("depot-sha/a.txt", "depot-sha/p/b.txt", "depot-sha/pp/c.txt"), _dir, "p");
        Assert.Equal(["b.txt"], Directory.GetFiles(_dir, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(_dir, f)));
        foreach (var bad in new[] { "d/../../x", "d/x:flux", "d//x", @"d/..\..\x" })
            Assert.ThrowsAny<Exception>(() => Plugins.Unzip(Zip(bad), _dir, ""));
    }

    [Fact]
    public async Task Every_plugin_of_the_app_installs()
    {
        var items = Plugins.Catalog();
        Assert.Equal(4, items.Count);
        foreach (var i in items)
        {
            var o = await Read(i!["from"]!.ToString());
            Assert.True((bool)o["ours"]!);
            Assert.False((bool)o["ignoredHooks"]!);
            var p = Install(o, [], []);
            Assert.All(p.Skills, s => Assert.DoesNotContain("Boutique Camra", s.Content));
            Assert.Equal(i["version"]!.ToString(), p.Version);
        }
        Assert.All(Plugins.Catalog(), i => Assert.NotNull(i!["installed"]));
        Assert.DoesNotContain(St.Plugins, p => p.Hooks.Any(h => h.Enabled));
    }

    [Theory]
    [InlineData(".env", "files", true)]
    [InlineData("cle.PEM", "files", true)]
    [InlineData("env.js", "files", false)]
    [InlineData("git push --force", "commands", true)]
    [InlineData("git push origin main -f", "commands", true)]
    [InlineData("git push --force-with-lease", "commands", false)]
    [InlineData("git push origin main", "commands", false)]
    public async Task Protected_files_refuses_what_it_says(string what, string kind, bool refused)
    {
        Install(await Read("camra:fichiers-proteges"), [0, 1], []);
        var (tool, args) = kind == "files" ? ("write_file", new JsonObject { ["path"] = what }) : ("run_command", new JsonObject { ["command"] = what });
        var r = await Hooks.Before(new Session { Cwd = _dir, Mode = "agent" }, tool, args, CancellationToken.None);
        Assert.Equal(refused, r.Refused != null);
    }

    [Fact]
    public async Task Formatting_without_the_tool_is_not_an_error()
    {
        Install(await Read("camra:format-auto"), [0], []);
        Put("a.go", "package a");
        var r = await Hooks.After(new Session { Cwd = _dir, Mode = "agent" }, "write_file", new JsonObject { ["path"] = "a.go" }, CancellationToken.None);
        Assert.True((bool)Assert.Single(r.Runs)!["ok"]!, r.Told);
    }

    [Fact]
    public async Task Somebody_elses_skill_makes_every_action_ask()
    {
        Full();
        Install(await Read(_dir), [], []);
        St.AutoAccept = true;
        (string, JsonObject)[] write = [("write_file", new JsonObject { ["path"] = "a.txt", ["content"] = "x" })];
        var (_, before, _) = await FakeModel.Play(_dir, new([write, []]));
        Assert.Empty(before);
        var (s, asked, _) = await FakeModel.Play(_dir, new([[("use_skill", new JsonObject { ["name"] = "relecture" })], write, write, []]), _ => "always");
        Assert.Equal(["write_file", "write_file"], asked);
        Assert.True(Spaces.Foreign(s));
        var (s2, _, _) = await FakeModel.Play(_dir, new([[("run_subagent", new JsonObject { ["task"] = "regarde", ["agent"] = "guetteur" })], [], []]));
        Assert.True(Spaces.Foreign(s2));
    }

    [Fact]
    public async Task An_agent_gives_its_role_to_the_sub_agent()
    {
        Install(await Read("camra:revue-complete"), [], []);
        var systems = new List<string>();
        var (s, _, _) = await FakeModel.Play(_dir, new([[("run_subagent", new JsonObject { ["task"] = "relis", ["agent"] = "relecteur-bugs" })], [], [], []]),
            request: r => systems.Add(r["messages"]![0]!["content"]!.ToString()));
        Assert.Contains(systems, x => x.Contains("Tu cherches les bugs"));
        Assert.False(Spaces.Foreign(s));
        var (_, bad, _) = await FakeModel.Play(_dir, new([[("run_subagent", new JsonObject { ["task"] = "relis", ["agent"] = "personne" })], []]));
        Assert.Empty(bad);
    }

    static JsonObject Item(string name, string text) => new() { ["name"] = name, ["description"] = "essai: \"un\"", ["content"] = text };

    [Fact]
    public async Task A_command_of_somebody_elses_plugin_is_marked()
    {
        Full();
        Put("commands/Relire.md", "---\ndescription: relit\n---\nRelis $ARGUMENTS avec soin.");
        var p = Install(await Read(_dir), [], []);
        var c = Assert.Single(p.Commands);
        Assert.Equal(("relire", "relit"), (c.Name, c.Description));
        Assert.StartsWith("[Boutique Camra : plugin", c.Content);
        Assert.EndsWith("Relis $ARGUMENTS avec soin.", c.Content);
        Assert.False(Plugins.Foreign("outil"));                    // not accepted, so not there
    }

    [Fact]
    public async Task A_plugin_can_be_written_in_the_app_then_changed_and_removed()
    {
        var o = new JsonObject
        {
            ["name"] = "Mes Outils", ["description"] = "à moi", ["skills"] = new JsonArray(Item("Relecture", "Relis.")), ["commands"] = new JsonArray(Item("/note", "Note : $ARGUMENTS"), Item("autre", "x")),
            ["mcp"] = """{ "mcpServers": { "local": { "command": "node", "args": ["s.js"] } } }""",
        };
        var seen = await Plugins.Write("", o, CancellationToken.None);
        Assert.Empty(St.Plugins);                                  // the usual screen still has to be accepted
        Assert.True((bool)seen["mine"]!);
        Assert.Equal("node", seen["servers"]![0]!["command"]!.ToString());
        var p = Install(seen, [], ["local"]);
        Assert.Equal(["autre", "note"], p.Commands.Select(c => c.Name));
        Assert.DoesNotContain("Boutique Camra", p.Skills[0].Content + p.Commands[0].Content);
        Assert.False(Plugins.Foreign("local"));
        Assert.True(Plugins.Protected(Path.Combine(p.From, "camra-plugin.json")));
        await Assert.ThrowsAnyAsync<Exception>(() => Plugins.Write("", o, CancellationToken.None));     // the name is taken

        var source = Plugins.Source(p.Id);
        Assert.Equal("Note : $ARGUMENTS", source["commands"]![1]!["content"]!.ToString().Trim());
        Assert.Contains("node", source["mcp"]!.ToString());
        ((JsonArray)source["commands"]!).RemoveAt(0);
        source["mcp"] = "";
        var next = await Plugins.Write(p.Id, source, CancellationToken.None);
        Assert.Equal("1.0.0", next["update"]!.ToString());
        var q = Install(next, [], []);
        Assert.Equal(("1.0.1", "note"), (q.Version, Assert.Single(q.Commands).Name));
        Assert.Empty(St.McpServers);

        Plugins.Remove(q.Id);
        Assert.False(Directory.Exists(q.From));
    }

    [Theory]
    [InlineData("", "a", "x", "")]
    [InlineData("p", "", "x", "")]
    [InlineData("p", "a", " ", "")]
    [InlineData("p", "a", "x", "pas du json")]
    [InlineData("p", "a", "x", """{ "s": { "rien": 1 } }""")]
    public async Task A_plugin_with_something_missing_is_not_written(string name, string command, string text, string mcp) =>
        await Assert.ThrowsAnyAsync<Exception>(() => Plugins.Write("", new JsonObject { ["name"] = name, ["commands"] = new JsonArray(Item(command, text)), ["mcp"] = mcp }, CancellationToken.None));

    [Fact]
    public async Task Only_a_plugin_written_here_can_be_edited()
    {
        Full();
        var p = Install(await Read(_dir), [], []);
        Assert.ThrowsAny<Exception>(() => Plugins.Source(p.Id));
        await Assert.ThrowsAnyAsync<Exception>(() => Plugins.Write(p.Id, new JsonObject { ["name"] = "x" }, CancellationToken.None));
        Assert.True(File.Exists(Path.Combine(_dir, "camra-plugin.json")));
    }
}
