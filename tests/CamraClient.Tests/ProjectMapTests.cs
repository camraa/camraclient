using System.Text.Json.Nodes;

namespace CamraClient.Tests;

[Collection("settings")]
public class ProjectMapTests : IDisposable
{
    readonly string _dir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "camra-map-" + Guid.NewGuid().ToString("N")[..8])).FullName;

    public void Dispose()
    {
        foreach (var f in Directory.GetFiles(_dir, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal); // .git objects are read-only
        Directory.Delete(_dir, true);
    }

    void Write(string rel, string text)
    {
        var p = Path.Combine(_dir, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllText(p, text);
    }

    // through Tools.Execute, as the agent calls it
    Task<string> Map(string path = "", string symbol = "", string? jail = null, string mode = "agent") =>
        Tools.Execute(ProjectMap.Tool, new JsonObject { ["path"] = path, ["symbol"] = symbol }, new Session { Cwd = _dir, Mode = mode }, CancellationToken.None, jail);

    static string Names(string ext, string code) => string.Join(",", ProjectMap.Symbols(ext, code).Select(s => s.Name));

    [Theory]
    [InlineData(".cs", "public sealed class Foo(Bar b)\n{\n    static string Join(string a) => a;\n    async Task<(int a, string b)> Two<T>(T x)\n    {\n        return Other(x);\n        var y = Call(x);\n        await Go(y);\n        throw new Oops(y);\n    }\n    public Foo() { }\n}\npublic record struct P(int X);", "Foo,Join,Two,Foo,P")]
    [InlineData(".cs", "// class Nope\n/// <summary>class Nope2</summary>\nelse if (Test(a))\nnew Thing(1);\nenum Kind { A }", "Kind")]
    [InlineData(".cs", "public static (string Text, int N) Read(string p) => Decode(p);\nreadonly (int a, int b) _x = Make(1);\nvoid A(Func<int> f, Bar baz) { }", "Read,A")]
    [InlineData(".js", "export default async function load(a) {\n}\nconst go = async (x) => x;\nconst LIMIT = 3;\nconst fs = require('fs');\nclass A extends B {\n  run(x) {\n    if (x) {\n    }\n    items.forEach(i => {\n    });\n  }\n}\ndescribe('a', () => {\n});", "load,go,LIMIT,A,run")]
    [InlineData(".ts", "export interface User {\n}\nexport type Id = string;\nexport const f = (a: string): number => 1;", "User,Id,f")]
    [InlineData(".py", "class A:\n    async def b(self):\n        pass\ndef c(): pass\n# def d(): pass", "A,b,c")]
    [InlineData(".go", "type S struct {\n}\nfunc (s *S) Run(a int) error {\n}\nfunc main() {}", "S,Run,main")]
    [InlineData(".rs", "pub(crate) async fn run() {}\nimpl A {\n    fn x(&self) {}\n}\n#[derive(Debug)]\npub struct A;", "run,x,A")]
    [InlineData(".java", "public class A {\n    private static final int X = f();\n    public A(int b) {\n    }\n    List<String> all(int c) {\n    }\n}", "A,A,all")]
    [InlineData(".cpp", "class Engine : public Base {\n};\nstatic int add(int a, int b) {\n    return mul(a, b);\n}\nvoid Engine::run()\n{\n}\nint later(int);", "Engine,add,run")]
    [InlineData(".php", "<?php\nabstract class A {\n  public static function go($a) {}\n}", "A,go")]
    [InlineData(".lua", "local function a()\nend\nfunction M.b:c()\nend\nM.d = function()\nend", "a,c,d")]
    [InlineData(".sql", "CREATE TABLE IF NOT EXISTS users (id int);\ncreate index u on users(id);", "users,u")]
    public void Finds_definitions(string ext, string code, string expected) => Assert.Equal(expected, Names(ext, code));

    [Fact]
    public void Ranges_stop_at_the_next_definition_of_the_same_level()
    {
        var s = ProjectMap.Symbols(".cs", "class A\n{\n    void X()\n    {\n    }\n    void Y()\n    {\n    }\n}\nclass B\n{\n}");
        Assert.Equal([("A", 1, 9), ("X", 3, 5), ("Y", 6, 9), ("B", 10, 12)], s.Select(x => (x.Name, x.Line, x.End)));
    }

    [Fact]
    public async Task Symbol_gives_definition_and_uses_and_follows_edits()
    {
        Write("src/Store.cs", "class Store\n{\n    public void SaveAll()\n    {\n    }\n}\n");
        Write("src/Other.cs", "class Other\n{\n    public void SaveAll()\n    {\n    }\n}\n");
        Write("src/App.cs", "class App\n{\n    void Go(Store s) => s.SaveAll();\n}\n");
        var r = await Map(symbol: "Store.SaveAll");
        Assert.Contains("Défini (1)", r);
        Assert.Contains("src/Store.cs:3-6", r);
        Assert.Contains("src/App.cs:3 ", r);
        Assert.Contains("Défini (2)", await Map(symbol: "SaveAll"));
        Assert.Contains("Noms proches", await Map(symbol: "SaveA"));
        Assert.Contains("nulle part", await Map(symbol: "Missing"));

        Write("src/Store.cs", "// one more line\nclass Store\n{\n    public void SaveAll()\n    {\n    }\n}\n");
        Assert.Contains("src/Store.cs:4-7", await Map(symbol: "Store.SaveAll"));
        File.Delete(Path.Combine(_dir, "src/Other.cs"));
        Assert.Contains("Défini (1)", await Map(symbol: "SaveAll"));
    }

    [Fact]
    public async Task Outline_and_folder_and_errors()
    {
        Write("a/One.cs", "class OneThing\n{\n    void Act() { }\n}\n");
        Write("b/Two.cs", "class Two\n{\n    OneThing t;\n}\n");
        var o = await Map("a/One.cs");
        Assert.Contains("1-4 class OneThing", o);
        Assert.Contains("b/Two.cs : OneThing", o);
        Assert.Contains("One.cs", await Map("a"));
        Assert.DoesNotContain("Two.cs", await Map("a"));
        Assert.Contains("introuvable", await Map("nope"));
        Assert.Contains("hors du dossier", await Map(".."));
        Assert.Contains("One.cs", await Map(mode: "plan"));
        Assert.StartsWith("Refusé", await Map(mode: "chat"));
    }

    [Fact]
    public async Task Prompt_only_for_a_real_project_and_stays_the_same_when_lines_move()
    {
        Write("Core.cs", "class CoreThing\n{\n}\n");
        await ProjectMap.Refresh(_dir, null, CancellationToken.None);
        Assert.Equal("", ProjectMap.Prompt(_dir, null));

        for (int i = 0; i < 400; i++) Write($"m{i % 9}/File{i}.cs", $"class Page{i}\n{{\n    CoreThing c;\n}}\n");
        await ProjectMap.Refresh(_dir, null, CancellationToken.None);
        var p = ProjectMap.Prompt(_dir, null);
        Assert.Contains("Core.cs : CoreThing", p);
        Assert.Contains("401 fichiers de code", p);
        Assert.InRange(p.Length, 1000, 5000);

        Write("Core.cs", "\n\n\nclass CoreThing\n{\n}\n");
        await ProjectMap.Refresh(_dir, null, CancellationToken.None);
        Assert.Equal(p, ProjectMap.Prompt(_dir, null));

        Store.Instance.Settings.ProjectMap = false;
        try
        {
            Assert.Equal("", ProjectMap.Prompt(_dir, null));
            Assert.DoesNotContain(ProjectMap.Tool, Tools.Definitions("agent").ToJsonString());
        }
        finally { Store.Instance.Settings.ProjectMap = true; }
        Assert.Contains(ProjectMap.Tool, Tools.Definitions("plan").ToJsonString());
        Assert.Contains(ProjectMap.Tool, Tools.SubAgentDefinitions(true).ToJsonString());
    }

    [Fact]
    public async Task Git_ignored_files_are_left_out()
    {
        Assert.Equal(0, (await Features.Git(_dir, "init")).code);
        Write(".gitignore", "secret/\n");
        Write("secret/Hidden.cs", "class HiddenThing { }");
        Write("node_modules/x/index.js", "function fromLibrary() {}");
        Write("été/Vu.cs", "class Seen { }");
        Assert.Contains("été/Vu.cs:1", await Map(symbol: "Seen"));
        Assert.Contains("nulle part", await Map(symbol: "HiddenThing"));
        Assert.Contains("nulle part", await Map(symbol: "fromLibrary"));
    }

    [Fact]
    public async Task From_camra_fr_only_the_chosen_folder()
    {
        Write("in/A.cs", "class Inside { }");
        Write("out/B.cs", "class Outside { }");
        var jail = Path.Combine(_dir, "in");
        Assert.Equal("", ProjectMap.Prompt(_dir, jail));
        Assert.DoesNotContain("Outside {", await Map(symbol: "Outside", jail: jail));
        Assert.StartsWith("Refusé", await Map("out/B.cs", jail: jail));
        try { Directory.CreateSymbolicLink(Path.Combine(jail, "link"), Path.Combine(_dir, "out")); }
        catch (IOException) { return; }   // Windows without the right to create links
        var r = await Tools.Execute(ProjectMap.Tool, new JsonObject { ["symbol"] = "Outside" }, new Session { Cwd = jail, Mode = "agent" }, CancellationToken.None, jail);
        Assert.Contains("nulle part", r);
    }
}
