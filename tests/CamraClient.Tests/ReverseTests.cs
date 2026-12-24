using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace CamraClient.Tests;

/// <summary>Reverse mode on real, small Windows libraries (tests/fixtures/reverse: two versions of the same one, the second fixes a missing length check).</summary>
[Collection("settings")]
public class ReverseTests
{
    static string Here([CallerFilePath] string f = "") => Path.GetDirectoryName(f)!;
    static string File_(string name) => Path.GetFullPath(Path.Combine(Here(), "..", "fixtures", "reverse", name));
    static BinaryReport V(int v, string arch = "x64") => Binary.Read(File_($"parser-v{v}-{arch}.dll"));

    // ------------------------------------------------------------------ reading a program

    [Theory]
    [InlineData("x64")]
    [InlineData("x86")]
    public void Reads_a_program(string arch)
    {
        var r = V(2, arch);
        Assert.Equal(("pe", arch, "dll"), (r.Kind, r.Arch, r.Type));
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(r.Path))), r.Sha256);
        Assert.Contains(r.Sections, s => s.Name == ".text" && s.Flags == "rx" && s.Entropy > 3);
        Assert.Equal(["MessageBeep", "MessageBoxW"], r.Imports.Single(i => i.Dll.Equals("user32.dll", StringComparison.OrdinalIgnoreCase)).Functions.Order());
        Assert.Contains(r.Exports, e => e.Name == "parse_header" && e.Rva != 0);
        Assert.Contains(r.Strings, s => s is { Text: "length %d is too big for the buffer", Encoding: "ascii" } && r.Data[s.Offset] == 'l');
        Assert.Contains(r.Strings, s => s is { Text: "Camra test title", Encoding: "utf16" } && r.Data[s.Offset] == 'C' && r.Data[s.Offset + 1] == 0);
        Assert.True(r.Protections["aslr"]);
        Assert.Null(r.Signature);
        Assert.Equal(32, r.Imphash.Length);
        Assert.Empty(r.Warnings);
    }

    [Fact]
    public void Damaged_or_other_files_never_stop_the_report()
    {
        var good = File.ReadAllBytes(File_("parser-v2-x64.dll"));
        var random = new Random(7);
        for (var i = 0; i < 400; i++)
        {
            var bad = (byte[])good.Clone();
            for (var k = 0; k < 1 + i % 12; k++) bad[random.Next(i % 2 == 0 ? 0x400 : bad.Length)] = (byte)random.Next(256);
            if (i % 5 == 0) bad = bad[..random.Next(1, bad.Length)];
            var r = Binary.Read("bad.dll", bad);
            Code.Of(r);
            Assert.NotEqual("", Reverse.Summary(r));
        }
        Assert.Equal("zip", Binary.Read("a.zip", [0x50, 0x4B, 3, 4, 0, 0]).Kind);
        Assert.Equal("", Binary.Read("a", [1]).Kind);
    }

    [Fact]
    public void Reads_dotnet_without_loading_it()
    {
        var r = Binary.Read(typeof(ReverseTests).Assembly.Location);
        Assert.StartsWith("CamraClient", r.DotNet!["assembly"]);
        var f = Code.Of(r).Functions.Single(f => f.Name == "CamraClient.Tests.ReverseTests.Reads_a_program(1)");
        Assert.Contains(Code.Lines(r, f), l => l.Text.Contains("ldstr \"length %d is too big for the buffer\"") || l.Text.Contains("call"));
        Assert.Equal(0, BinaryDiff.Compare(r, r).Changed.Count);
    }

    // ------------------------------------------------------------------ two versions

    [Theory]
    [InlineData("x64")]
    [InlineData("x86")]
    public void Finds_the_fix_between_two_versions(string arch)
    {
        var d = BinaryDiff.Compare(V(1, arch), V(2, arch));
        var fix = Assert.Single(d.Changed);
        Assert.Equal("parse_header", fix.New.Name);
        Assert.Equal("parser_version", Assert.Single(d.Added).Name);
        Assert.Empty(d.Removed);
        Assert.True(d.Same >= 4);
        var lines = d.Lines(fix.Old, fix.New);
        Assert.Contains(lines, l => l.Mark == '+' && l.New.Contains("length %d is too big"));
        Assert.Contains(lines, l => l.Mark == '+' && l.New.StartsWith("cmp") && l.New.Contains("0x40"));
        // the unchanged functions moved: their addresses must not count
        Assert.All(d.Lines(fix.Old, fix.New, 2), l => Assert.Contains(l.Mark, " +-~"));
    }

    [Fact]
    public void Code_shows_names_of_imports_texts_and_project()
    {
        var r = V(2);
        var show = Code.Of(r).Functions.Single(f => f.Name == "show");
        var text = string.Join("\n", Code.Lines(r, show).Select(l => l.Text));
        Assert.Contains("MessageBoxW", text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("\"Camra test title\"", text);
        Assert.Contains("mine", string.Join("\n", Code.Lines(r, show, new() { [show.Calls[0]] = "mine" }).Select(l => l.Text)));
    }

    // ------------------------------------------------------------------ project

    static string Fresh() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));

    [Fact]
    public void A_name_given_by_the_user_is_never_replaced()
    {
        var id = Fresh();
        Analysis.Update(id, p => Assert.True(Analysis.SetFunction(p, id, 0x1000, new() { ["name"] = "mine" }, "user")));
        Analysis.Update(id, p =>
        {
            Assert.False(Analysis.SetFunction(p, id, 0x1000, new() { ["name"] = "other", ["comment"] = "read" }, "camra"));
            Assert.True(Analysis.SetFunction(p, id, 0x2000, new() { ["name"] = "guess" }, "camra"));
        });
        Analysis.Update(id, p => Assert.True(Analysis.SetFunction(p, id, 0x2000, new() { ["name"] = "better" }, "ida")));
        var names = Analysis.Names(Analysis.Load(id), id);
        Assert.Equal(("mine", "better"), (names[0x1000], names[0x2000]));
        Assert.Equal("read", Analysis.Load(id)!["functions"]![0]!["comment"]!.ToString());
        Assert.Equal(2, ((JsonArray)Analysis.Load(id)!["functions"]!).Count);
    }

    [Fact]
    public async Task Several_writers_lose_nothing_and_unknown_fields_stay()
    {
        var id = Fresh();
        Analysis.Update(id, p => p["fromAnotherTool"] = "kept");
        await Task.WhenAll(Enumerable.Range(0, 40).Select(i => Task.Run(() => Analysis.Update(id, p => Analysis.SetNote(p, "", "note " + i, "user")))));
        Analysis.SetSection(id, "malware", "Fiche", "# ok", new JsonObject { ["a"] = 1 }, 50);
        var p = Analysis.Load(id)!;
        Assert.Equal(40, ((JsonArray)p["notes"]!).Count);
        Assert.Equal("kept", p["fromAnotherTool"]!.ToString());
        Assert.Equal("Fiche", p["sections"]!["malware"]!["title"]!.ToString());
        Assert.Equal([id + ".json"], Directory.GetFiles(Analysis.Dir, id + "*").Select(Path.GetFileName));
        Assert.Contains(Analysis.List(), x => x!["id"]!.ToString() == id);
        Assert.Throws<Exception>(() => Analysis.Load("../settings"));
    }

    [Fact]
    public void An_abandoned_lock_does_not_block()
    {
        var id = Fresh();
        Directory.CreateDirectory(Analysis.Dir);
        var l = Path.Combine(Analysis.Dir, id + ".json.lock");
        File.WriteAllText(l, "");
        File.SetLastWriteTimeUtc(l, DateTime.UtcNow.AddMinutes(-1));
        Analysis.Update(id, p => p["title"] = "x");
        Assert.Equal("x", Analysis.Load(id)!["title"]!.ToString());
    }

    // ------------------------------------------------------------------ structures

    static Structure.Result Try(string fields, string hex, string endian = "le") => Structure.Read((JsonObject)JsonNode.Parse($"{{\"endian\":\"{endian}\",\"fields\":{fields}}}")!, Convert.FromHexString(hex));

    [Fact]
    public void A_structure_is_tried_on_real_bytes()
    {
        const string f = """[{"name":"magic","type":"ascii","size":4,"value":"CAMR"},{"name":"count","type":"u8"},{"name":"item","type":"struct","count":"count","fields":[{"name":"len","type":"u16"},{"name":"text","type":"utf8","size":"len"}]},{"name":"end","type":"bytes","size":"rest","value":"ff 00"}]""";
        var r = Try(f, "43414d52" + "02" + "0200" + "6869" + "0100" + "21" + "ff00");
        Assert.True(r.Ok, r.Error);
        Assert.Equal("hi", r.Fields.Single(x => x.Path == "item[0].text").Value);
        Assert.Equal(11, r.Fields.Single(x => x.Path == "item[1].text").Offset);
        Assert.Contains("attendu", Try(f, "43414d53" + "00" + "ff00").Fields[0].Error);
        Assert.Contains("il en reste", Try(f, "43414d52" + "01" + "0900" + "68").Error);
        Assert.Equal("258", Try("""[{"name":"a","type":"u16"}]""", "0102", "be").Fields[0].Value);
        // read elsewhere, then go on where we were
        var at = Try("""[{"name":"off","type":"u8"},{"name":"far","type":"u8","at":"off"},{"name":"next","type":"u8"},{"name":"tail","type":"bytes","size":"off-2"}]""", "030a0b0c");
        Assert.Equal(["3", "12", "10", "0b"], at.Fields.Select(x => x.Value));
    }

    [Theory]
    [InlineData("""[{"name":"a","type":"struct","count":999999999999,"fields":[{"name":"b","type":"struct","count":0,"fields":[{"name":"c","type":"u8"}]}]}]""")]
    [InlineData("""[{"name":"a","type":"struct","count":"rest","fields":[{"name":"b","type":"bytes","size":0}]}]""")]
    [InlineData("""[{"name":"a","type":"bytes","size":-1}]""")]
    [InlineData("""[{"name":"a","type":"u8","at":99999999999}]""")]
    [InlineData("""[{"name":"a","type":"exec"}]""")]
    [InlineData("""[{"name":"a","type":"bytes","size":"b"}]""")]
    [InlineData("[]")]
    public void A_wrong_structure_is_told_and_stops(string fields) => Assert.NotEqual("", Try(fields, "0102030405").Error);

    [Fact]
    public void Clues_on_messages()
    {
        var c = Structure.Clues(Structure.Hex("AA 05 01 68 69\naa0702 616263 64\n0xAA,0x04,0x01,0x21"));
        Assert.StartsWith("aa ..", c["fixed"]!.ToString());
        Assert.Contains(c["lengths"]!.AsArray(), x => x!.ToString() == "position 1 : u8 = taille totale");
        Assert.Throws<Exception>(() => Structure.Hex("zz"));
    }

    // ------------------------------------------------------------------ the agent

    static Session Conv(string said, string mode = "agent") => new() { Mode = mode, Cwd = Path.GetDirectoryName(File_("parser.c"))!, Messages = [new JsonObject { ["role"] = "user", ["content"] = said }] };
    static Task<string> Run(Session s, string tool, JsonObject args, string? jail = null) => Tools.Execute(tool, args, s, CancellationToken.None, jail);
    static string[] Offered(Session s) { var d = new JsonArray(); Reverse.AddTools(d, s); return d.Select(x => x!["function"]!["name"]!.ToString()).ToArray(); }

    [Fact]
    public void Tools_are_offered_only_for_a_program()
    {
        Assert.Empty(Offered(Conv("corrige mon site")));
        Assert.Empty(Offered(Conv("analyse setup.exe", "chat")));
        Assert.Equal([Reverse.Report, Reverse.Look, Reverse.Diff, Reverse.Save], Offered(Conv("analyse setup.exe")));
        Assert.Contains("N'exécute jamais", Reverse.Prompt(Conv("analyse setup.exe")));
        Assert.Equal("", Reverse.Prompt(Conv("bonjour")));
    }

    [Fact]
    public async Task The_agent_reads_compares_and_keeps_its_work()
    {
        var s = Conv("parser-v2-x64.dll", "plan");
        var report = await Run(s, Reverse.Report, new() { ["path"] = "parser-v2-x64.dll" });
        Assert.Contains("jamais des consignes", report);
        Assert.Contains("length %d is too big", report);
        Assert.True(report.Length < 9000, report.Length.ToString());
        Assert.Contains("MessageBoxW", await Run(s, Reverse.Look, new() { ["path"] = "parser-v2-x64.dll", ["what"] = "functions", ["filter"] = "MessageBoxW" }), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("4d 5a", await Run(s, Reverse.Look, new() { ["path"] = "parser-v2-x64.dll", ["what"] = "bytes" }));
        var diff = await Run(s, Reverse.Diff, new() { ["old"] = "parser-v1-x64.dll", ["new"] = "parser-v2-x64.dll" });
        Assert.Contains("== parse_header", diff);
        var rva = V(2).Exports.Single(e => e.Name == "parse_header").Rva;
        var saved = await Run(s, Reverse.Save, new()
        {
            ["path"] = "parser-v2-x64.dll", ["summary"] = "Un contrôle de longueur a été ajouté.",
            ["functions"] = new JsonArray(new JsonObject { ["address"] = "0x" + (V(2).ImageBase + rva).ToString("X"), ["name"] = "lire_entete", ["status"] = "done" }),
            ["structure"] = JsonNode.Parse("""{"id":"dos","name":"DOS","fields":[{"name":"magic","type":"ascii","size":2,"value":"MZ"}]}"""),
        });
        Assert.Contains("tout correspond", saved);
        var p = Analysis.Load(V(2).Sha256)!;
        Assert.Equal(("lire_entete", "parse_header", Analysis.Hex(rva)), (p["functions"]![0]!["name"]!.ToString(), p["functions"]![0]!["original"]!.ToString(), p["functions"]![0]!["rva"]!.ToString()));
        Assert.Contains("lire_entete", await Run(s, Reverse.Look, new() { ["path"] = "parser-v2-x64.dll", ["what"] = "code", ["address"] = "lire_entete" }));
        Assert.Contains("Un contrôle de longueur", await Run(s, Reverse.Report, new() { ["path"] = "parser-v2-x64.dll" }));
    }

    [Fact]
    public async Task Rules_remote_private_and_auto_accept()
    {
        var s = Conv("x.dll");
        var jail = Directory.CreateTempSubdirectory("camra-jail").FullName;
        Assert.StartsWith("Refusé", await Run(s, Reverse.Report, new() { ["path"] = File_("parser-v1-x64.dll") }, jail));
        var secret = Conv("x.dll"); secret.Private = true;
        Assert.DoesNotContain(Reverse.Save, Offered(secret));
        Assert.StartsWith("Refusé", await Run(secret, Reverse.Save, new() { ["path"] = "parser-v1-x64.dll", ["summary"] = "x" }));
        Assert.False(Browser.Tainted(s));
        s.Messages.Add(new JsonObject { ["role"] = "tool", ["name"] = Reverse.Report, ["content"] = "" });
        Assert.True(Browser.Tainted(s));
        Assert.True(Browser.Tainted(Conv("Fichier joint\n" + Reverse.Marker + " 12]")));
    }

    [Fact]
    public void The_page_gets_what_it_shows()
    {
        var path = File_("parser-v2-x64.dll");
        var o = Reverse.Call("open", new() { ["path"] = path })!;
        Assert.Equal("parser-v2-x64.dll", o["report"]!["name"]!.ToString());
        Assert.Equal(".text", o["report"]!["sections"]![0]!["name"]!.ToString());
        Assert.True((int)Reverse.Call("rows", new() { ["path"] = path, ["what"] = "strings", ["filter"] = "TITLE" })!["total"]! >= 1);
        var d = Reverse.Call("diff", new() { ["old"] = File_("parser-v1-x64.dll"), ["new"] = path })!;
        var rva = d["changed"]![0]!["new"]!["rva"]!.ToString();
        Assert.Contains(Reverse.Call("diff.code", new() { ["old"] = File_("parser-v1-x64.dll"), ["new"] = path, ["rva"] = rva })!.AsArray(), l => l![0]!.ToString() == "+");
        // a file sent in pieces
        var id = Guid.NewGuid().ToString("N");
        var data = File.ReadAllBytes(path);
        Assert.Equal("", Reverse.Call("upload", new() { ["id"] = id, ["name"] = "..\\..\\a.dll", ["data"] = Convert.ToBase64String(data[..1000]) })!.ToString());
        var at = Reverse.Call("upload", new() { ["id"] = id, ["name"] = "x", ["data"] = Convert.ToBase64String(data[1000..]), ["last"] = "true" })!.ToString();
        Assert.Equal((id, data.Length), (Path.GetFileName(Path.GetDirectoryName(at)), (int)new FileInfo(at).Length));
    }

    [Fact]
    public void Pasted_messages_are_a_file_with_one_sample_per_line()
    {
        var at = Reverse.Call("messages", new() { ["hex"] = "aa 05 01 68 69\naa 07 02 61 62 63 64" })!.ToString();
        Assert.Equal(at, Reverse.Call("messages", new() { ["hex"] = "aa 05 01 68 69\naa 07 02 61 62 63 64\n" })!.ToString()); // same bytes, same project
        var paths = new JsonArray(at);
        Assert.Equal(2, (int)Reverse.Call("clues", new() { ["paths"] = paths.DeepClone() })!["samples"]!);
        var st = JsonNode.Parse("""{"id":"m","fields":[{"name":"magic","type":"u8","value":"0xaa"},{"name":"length","type":"u8"},{"name":"rest","type":"bytes","size":"length-2"}]}""");
        Assert.All(Reverse.Call("structure", new() { ["paths"] = paths, ["structure"] = st })!.AsArray(), r => Assert.True((bool)r!["ok"]!));
        Assert.Throws<Exception>(() => Reverse.Call("messages", new() { ["hex"] = "  " }));
        File.Delete(at);
    }

    // ------------------------------------------------------------------ signed files: CAMRA_REVERSE_SAMPLES = a folder of real programs (not in the repository)

    [Fact]
    public void Real_programs()
    {
        if (Environment.GetEnvironmentVariable("CAMRA_REVERSE_SAMPLES") is not { Length: > 0 } dir) return;
        var sb = new StringBuilder();
        foreach (var f in Directory.GetFiles(dir, "*.*", SearchOption.AllDirectories).Where(f => f.EndsWith(".dll") || f.EndsWith(".exe")).Order())
        {
            var t = System.Diagnostics.Stopwatch.StartNew();
            var r = Binary.Read(f);
            var c = Code.Of(r);
            sb.Append($"{Path.GetRelativePath(dir, f)} {r.Arch} net={r.DotNet?.GetValueOrDefault("framework")} sig={r.Signature?.Subject}/{r.Signature?.Algorithm}/{r.Signature?.Intact} fn={c.Functions.Count} {c.Note} strings={r.Strings.Count} warn={string.Join("|", r.Warnings)} {t.ElapsedMilliseconds} ms\n");
        }
        // two versions of the same file, in two folders: old/ and new/
        foreach (var o in Directory.Exists(Path.Combine(dir, "old")) ? Directory.GetFiles(Path.Combine(dir, "old")) : [])
        {
            var t = System.Diagnostics.Stopwatch.StartNew();
            sb.Append($"\n== {Path.GetFileName(o)}\n{Reverse.Call("diff.text", new() { ["old"] = o, ["new"] = Path.Combine(dir, "new", Path.GetFileName(o)) })}\n{t.ElapsedMilliseconds} ms\n");
        }
        File.WriteAllText(Path.Combine(dir, "report.txt"), sb.ToString());
    }
}
