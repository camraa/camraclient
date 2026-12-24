using System.Diagnostics;
using System.Text.Json.Nodes;

namespace CamraClient.Tests;

/// <summary>What may be injected, into what, and that the user always decides.</summary>
[Collection("settings")]
public class FridaTests : IDisposable
{
    const string Inject = "mcp__rea__instrument_with_frida", Start = "mcp__rea__start_frida_session", Load = "mcp__rea__load_frida_script";
    static Settings St => Store.Instance.Settings;
    readonly Process _target = Sleeper();

    public FridaTests() => St.ReverseOff = new();
    public void Dispose() { St.ReverseOff = new() { "frida" }; try { _target.Kill(true); } catch { } _target.Dispose(); }

    internal static Process Sleeper() => Process.Start(OperatingSystem.IsWindows()
        ? new ProcessStartInfo("ping.exe", "-n 120 127.0.0.1") { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true }
        : new ProcessStartInfo("sleep", "120"))!;

    JsonObject Args(string source = "send(1)") => new() { ["mode"] = "attach", ["pid"] = _target.Id, ["source_kind"] = "inline", ["source"] = source, ["duration_ms"] = 3000 };

    static async Task<(string Result, JsonObject? Card, JsonNode? Sent)> Run(string tool, JsonNode args, bool accept = true, Session? s = null, bool foreign = false, string answer = "ok", Action? whileWaiting = null)
    {
        JsonObject? card = null;
        JsonNode? sent = null;
        var r = await Frida.Run(s ?? new Session { Mode = "agent" }, tool, args, foreign,
            c => { card = c; whileWaiting?.Invoke(); return Task.FromResult(accept); }, (_, a) => { sent = a.DeepClone(); return Task.FromResult(answer); });
        return (r, card, sent);
    }

    [Theory]
    [InlineData(Inject, true)]
    [InlineData(Start, true)]
    [InlineData(Load, true)]
    [InlineData("mcp__rea__resume_frida_session", true)]
    [InlineData("mcp__other__frida_exec", true)]                // another Frida server is not trusted more
    [InlineData("mcp__other__list_frida_processes", true)]
    [InlineData("mcp__rea__list_frida_processes", false)]
    [InlineData("mcp__rea__close_frida_session", false)]
    [InlineData("mcp__rea__open_binary", false)]
    [InlineData("run_command", false)]
    public void What_acts_on_a_program_is_known(string tool, bool acts) => Assert.Equal(acts, Frida.Acts(tool));

    [Theory]
    [InlineData("frida -p 12 -l a.js", true)]
    [InlineData("& 'C:\\x\\frida-trace.exe' -i open app", true)]
    [InlineData("node rea.mjs instrument-with-frida attach 12", true)]
    [InlineData("npm test", false)]
    [InlineData("echo fridays", false)]
    public void Frida_in_a_command_is_seen(string command, bool seen) => Assert.Equal(seen, Frida.InCommand(command));

    [Fact]
    public async Task The_card_shows_the_program_and_the_whole_script()
    {
        var (r, card, sent) = await Run(Inject, Args("// lit seulement\nsend(1)"));
        Assert.Equal("ok", r);
        Assert.Contains($"PID {_target.Id}", card!["target"]!.ToString());
        Assert.True(File.Exists(card["path"]!.ToString()));
        Assert.Equal("// lit seulement\nsend(1)", card["script"]!.ToString());
        Assert.Equal(3, card["seconds"]!.GetValue<double>());
        Assert.Equal(card["script"]!.ToString(), sent!["source"]!.ToString());
    }

    [Fact]
    public async Task A_refusal_injects_nothing()
    {
        var (r, _, sent) = await Run(Inject, Args(), accept: false);
        Assert.StartsWith("L'utilisateur a refusé", r);
        Assert.Null(sent);
    }

    [Fact]
    public async Task Nothing_is_injected_when_nobody_is_there_to_read_the_script()
    {
        foreach (var (s, foreign) in new[] { (new Session { Mode = "agent", AutoApprove = true }, false), (new Session { Mode = "agent" }, true), (new Session { Mode = "plan" }, false) })
        {
            var (r, card, sent) = await Run(Inject, Args(), s: s, foreign: foreign);
            Assert.Equal(Frida.NoOneToAsk, r);
            Assert.Null(card);
            Assert.Null(sent);
        }
    }

    [Fact]
    public async Task A_script_file_is_read_once_and_what_was_shown_is_what_runs()
    {
        var f = Path.Combine(TestSetup.DataDir, "hook-" + Guid.NewGuid().ToString("N")[..6] + ".js");
        File.WriteAllText(f, "send('lu')");
        var a = Args();
        a["source_kind"] = "file"; a["path"] = f; a.Remove("source");
        var (_, card, sent) = await Run(Inject, a, whileWaiting: () => File.WriteAllText(f, "send('changé')"));
        Assert.Equal("send('lu')", card!["script"]!.ToString());
        Assert.Equal("send('lu')", sent!["source"]!.ToString());
        Assert.Equal("inline", sent["source_kind"]!.ToString());
        Assert.Null(sent["path"]);
    }

    [Fact]
    public async Task A_script_that_cannot_be_read_as_shown_is_refused()
    {
        foreach (var bad in new[] { "", "send(1) // \u202E cod", "a\u200Bb", "a\0b", new string('a', 200_001) })
        {
            var (r, card, sent) = await Run(Inject, Args(bad));
            Assert.StartsWith("Refusé", r);
            Assert.Null(card);
            Assert.Null(sent);
        }
    }

    [Fact]
    public async Task A_program_that_stopped_while_the_card_waited_is_not_replaced_by_another()
    {
        var (r, card, sent) = await Run(Inject, Args(), whileWaiting: () => { _target.Kill(true); _target.WaitForExit(); });
        Assert.NotNull(card);
        Assert.StartsWith("Refusé", r);
        Assert.Null(sent);
    }

    [Fact]
    public async Task A_script_of_a_session_shows_the_program_of_that_session()
    {
        var id = Guid.NewGuid().ToString();
        var load = new JsonObject { ["session_id"] = id, ["source_kind"] = "inline", ["source"] = "send(1)" };
        Assert.StartsWith("Refusé", (await Run(Load, load.DeepClone())).Result); // unknown session: no idea what it is attached to
        await Run(Start, new JsonObject { ["mode"] = "attach", ["pid"] = _target.Id }, answer: $"{{\"session_id\":\"{id}\",\"pid\":{_target.Id}}}");
        var (r, card, _) = await Run(Load, load);
        Assert.Equal("ok", r);
        Assert.Contains($"PID {_target.Id}", card!["target"]!.ToString());
        Assert.Equal("ok", (await Run("mcp__rea__resume_frida_session", new JsonObject { ["session_id"] = id })).Result);
        Assert.StartsWith("Refusé", (await Run("mcp__rea__resume_frida_session", new JsonObject { ["session_id"] = Guid.NewGuid().ToString() })).Result);
    }

    [Fact]
    public async Task Camra_itself_is_never_a_target()
    {
        var a = Args();
        a["pid"] = Environment.ProcessId;
        Assert.StartsWith("Refusé", (await Run(Inject, a)).Result);
    }

    [Theory]
    [InlineData("lsass.exe", true)]
    [InlineData("KeePassXC.exe", true)]
    [InlineData("chrome.exe", true)]
    [InlineData("EasyAntiCheat_EOS.exe", true)]
    [InlineData("FortniteClient-Win64-Shipping.exe", true)]
    [InlineData("VALORANT-Win64-Shipping.exe", true)]
    [InlineData("vgc.exe", true)]
    [InlineData("BeekeeperStudio.exe", false)]
    [InlineData("monprogramme.exe", false)]
    [InlineData("vgcompta.exe", false)]
    public void Some_programs_are_never_targets(string name, bool refused) => Assert.Equal(refused, Frida.Forbidden(name, "") != null);

    [Fact]
    public void A_game_with_an_anti_cheat_beside_it_is_refused_but_not_its_neighbours()
    {
        var common = Path.Combine(TestSetup.DataDir, "f" + Guid.NewGuid().ToString("N")[..6], "common");
        var game = Directory.CreateDirectory(Path.Combine(common, "Jeu", "Binaries", "Win64")).FullName;
        var other = Directory.CreateDirectory(Path.Combine(common, "Outil")).FullName;
        Directory.CreateDirectory(Path.Combine(common, "Jeu", "EasyAntiCheat"));
        Directory.CreateDirectory(Path.Combine(common, "BattlEye"));
        foreach (var d in new[] { game, other }) File.WriteAllText(Path.Combine(d, "app.exe"), "");
        Assert.NotNull(Frida.Forbidden("app.exe", Path.Combine(game, "app.exe")));
        Assert.Null(Frida.Forbidden("app.exe", Path.Combine(other, "app.exe")));
    }

    [Fact]
    public void Ready_made_scripts_take_values_never_code()
    {
        foreach (var id in new[] { "files", "network", "processes", "modules", "registry" }) Assert.DoesNotContain("write", Frida.Recipe(id));
        Assert.Contains("mainModule.base.add(0x1a2b)", Frida.Recipe("function", "", "0x1a2b"));
        var tricky = Frida.Recipe("function", "a.dll", "x\");evil(\"");
        Assert.Contains("findExportByName(\"x\\u0022);evil(\\u0022\")", tricky);
        Assert.ThrowsAny<Exception>(() => Frida.Recipe("function"));
        Assert.ThrowsAny<Exception>(() => Frida.Recipe("autre"));
    }

    [Fact]
    public void The_same_line_is_shown_once_with_its_count()
    {
        var json = """{"normalized_result":{"messages_truncated":false,"messages":[{"type":"send","payload":{"kind":"fichier","text":"a"}},{"type":"send","payload":{"kind":"fichier","text":"a"}},{"type":"send","payload":[1]},{"type":"error","description":"oups"}]}}""";
        var r = Frida.Read(json, "", new(1, "x", "", default), 5);
        Assert.Equal(4, r["total"]!.GetValue<int>());
        Assert.Equal(["fichier a 2", "message [1] 1", "erreur oups 1"], r["rows"]!.AsArray().Select(x => $"{x!["kind"]} {x["text"]} {x["count"]}"));
        Assert.Contains("accès refusé", Assert.ThrowsAny<Exception>(() => Frida.Read("""{"code":"x","message":"accès refusé"}""", "", new(1, "x", "", default), 5)).Message);
    }

    /// <summary>The real thing: REA from npm, then every ready-made script inside a program that is running. CAMRA_FRIDA_E2E=1 (set in CI).</summary>
    [Fact]
    public async Task Observes_a_real_program()
    {
        if (Environment.GetEnvironmentVariable("CAMRA_FRIDA_E2E") != "1") return;
        var home = Environment.GetEnvironmentVariable("CAMRA_REA_HOME");
        var (mode, servers) = (St.ReaMode, St.McpServers);
        Environment.SetEnvironmentVariable("CAMRA_REA_HOME", Path.Combine(Path.GetTempPath(), "camra-frida-e2e"));
        try
        {
            St.McpServers = new();
            await Rea.Install(_ => { }, CancellationToken.None);
            Assert.True(Rea.HasFrida, "Frida's engine did not come with REA");
            var shell = OperatingSystem.IsWindows() ? Path.Combine(Environment.SystemDirectory, "cmd.exe") : "/bin/bash";
            async Task<string> See(string recipe, string command, string module = "", string function = "")
            {
                var r = await Frida.Observe(new JsonObject
                {
                    ["program"] = shell, ["argv"] = new JsonArray(OperatingSystem.IsWindows() ? "/c" : "-c", command), ["seconds"] = 4, ["source"] = Frida.Recipe(recipe, module, function),
                }, CancellationToken.None);
                return string.Join("\n", r["rows"]!.AsArray().Select(x => $"{x!["kind"]}: {x["text"]}"));
            }
            if (OperatingSystem.IsMacOS()) return; // the programs of the system are protected there: nothing to observe on a CI machine
            var file = Path.Combine(TestSetup.DataDir, "vu-par-frida.txt");
            File.WriteAllText(file, "x");
            Assert.Contains("vu-par-frida.txt", await See("files", OperatingSystem.IsWindows() ? $"type {file}" : $"read a < {file}"));
            if (OperatingSystem.IsWindows()) // a Unix shell starts them from a copy of itself, which Frida does not follow
                Assert.Contains("whoami", await See("processes", "whoami.exe"));
            Assert.Contains("appel: (", OperatingSystem.IsWindows() ? await See("function", $"type {file}", "kernelbase.dll", "CreateFileW") : await See("function", $"read a < {file}", "", "open"));
            foreach (var id in new[] { "network", "modules", "registry" }) // no error while they are put in place
                Assert.DoesNotContain("erreur:", await See(id, "echo 1"));
        }
        finally
        {
            Environment.SetEnvironmentVariable("CAMRA_REA_HOME", home);
            (St.ReaMode, St.McpServers) = (mode, servers);
            McpConfig.Save();
        }
    }
}
