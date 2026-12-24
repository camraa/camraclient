using System.Net;
using System.Text;
using System.Text.Json.Nodes;

namespace CamraClient.Tests;

[Collection("settings")]
public sealed class SecurityTests : IDisposable
{
    readonly string _dir = Directory.CreateDirectory(Path.Combine(TestSetup.DataDir, "sec-" + Guid.NewGuid().ToString("N")[..8])).FullName;
    public void Dispose() => Store.Instance.Settings.ProjectTests.Clear();

    string Put(string file, string text)
    {
        var p = Path.Combine(_dir, file);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllText(p, text);
        return p;
    }
    Deps.Found Read(params string[] files) => Deps.Read(_dir, files);
    static string Show(Deps.Found f) => string.Join("; ", f.List.Select(d => $"{d.Name} {d.Version}{(d.Direct ? "!" : "")}{(d.Dev ? " dev" : "")}{(d.Workspace == "" ? "" : " in " + d.Workspace)}"));

    // ---------------------------------------------------------------- dependencies

    [Fact]
    public void Npm_direct_indirect_workspace_and_private_packages()
    {
        Put("package-lock.json", """
            {"lockfileVersion":3,"packages":{
              "":{"dependencies":{"lodash":"^4"},"devDependencies":{"@babel/core":"7"},"workspaces":["apps/*"]},
              "apps/web":{"dependencies":{"react":"18"}},
              "node_modules/web":{"resolved":"apps/web","link":true},
              "node_modules/react":{"version":"18.0.0","resolved":"https://registry.npmjs.org/react/-/react-18.0.0.tgz"},
              "node_modules/lodash":{"version":"4.17.20","resolved":"https://registry.npmjs.org/lodash/-/lodash-4.17.20.tgz"},
              "node_modules/@babel/core":{"version":"7.1.0","dev":true},
              "node_modules/@babel/core/node_modules/lodash":{"version":"3.0.0","dev":true},
              "node_modules/secret-thing":{"version":"1.0.0","resolved":"https://npm.entreprise.fr/secret-thing.tgz"},
              "node_modules/evil":{"version":"1.0.0'; rm -rf ~; '"}}}
            """);
        var f = Read("package-lock.json");
        Assert.Equal("react 18.0.0! in apps/web; lodash 4.17.20!; @babel/core 7.1.0! dev; lodash 3.0.0 dev", Show(f));
        Assert.Equal(1, f.Private);
    }

    [Fact]
    public void Yarn_pnpm_and_bun()
    {
        Put("a/package.json", """{"dependencies":{"@babel/core":"^7.0.0"}}""");
        Put("a/yarn.lock", "# yarn lockfile v1\n\n\"@babel/core@^7.0.0\", \"@babel/core@^7.1.0\":\n  version \"7.1.0\"\n  resolved \"https://registry.yarnpkg.com/x\"\n\nms@2.0.0:\n  version \"2.0.0\"\n  resolved \"https://intern/ms\"\n");
        Put("b/package.json", """{"dependencies":{"ms":"^2"}}""");
        Put("b/yarn.lock", "__metadata:\n  version: 6\n\n\"ms@npm:^2.0.0\":\n  version: 2.0.0\n  resolution: \"ms@npm:2.0.0\"\n\n\"app@workspace:.\":\n  version: 0.0.0-use.local\n  resolution: \"app@workspace:.\"\n");
        Put("c/pnpm-lock.yaml", "lockfileVersion: '9.0'\n\nimporters:\n\n  .:\n    dependencies: {}\n\npackages:\n\n  '@babel/core@7.1.0':\n    resolution: {}\n\n  ms@2.0.0:\n    resolution: {}\n\n  /old/1.2.3:\n    x: 1\n\n  /mid@1.0.0(react@18.0.0):\n    x: 1\n\nsnapshots:\n\n  zz@1.0.0: {}\n");
        Put("d/bun.lock", "{\n \"packages\": {\n  \"ms\": [\"ms@2.0.0\", \"\", {}, \"sha\"],\n },\n}");
        Assert.Equal("@babel/core 7.1.0!; ms 2.0.0!; @babel/core 7.1.0; ms 2.0.0; old 1.2.3; mid 1.0.0; ms 2.0.0", Show(Read("a/package.json", "a/yarn.lock", "b/package.json", "b/yarn.lock", "c/pnpm-lock.yaml", "d/bun.lock")));
    }

    [Fact]
    public void Python()
    {
        Put("requirements.txt", "# x\nDjango==3.2.1 ; python_version > '3'\nrequests[socks] == 2.19.0  # note\nflask>=1\n-r other.txt\n");
        Put("p/pyproject.toml", "[tool.poetry.dependencies]\njinja2 = \"^2\"\n");
        Put("p/poetry.lock", "[[package]]\nname = \"Jinja2\"\nversion = \"2.10\"\n\n[package.dependencies]\nMarkupSafe = \">=0.23\"\n\n[[package]]\nname = \"intern\"\nversion = \"1.0\"\n\n[package.source]\ntype = \"legacy\"\nurl = \"https://pypi.intern\"\n");
        Put("u/pyproject.toml", "[project]\ndependencies = [\"urllib3>=1\"]\n");
        Put("u/uv.lock", "version = 1\n\n[[package]]\nname = \"app\"\nversion = \"0.1.0\"\nsource = { virtual = \".\" }\n\n[[package]]\nname = \"urllib3\"\nversion = \"1.26.0\"\nsource = { registry = \"https://pypi.org/simple\" }\n");
        var f = Read("requirements.txt", "p/pyproject.toml", "p/poetry.lock", "u/pyproject.toml", "u/uv.lock");
        Assert.Equal("django 3.2.1!; requests 2.19.0!; jinja2 2.10!; urllib3 1.26.0!", Show(f));
        Assert.Equal((1, 1), (f.Loose, f.Private));
    }

    [Fact]
    public void The_other_ecosystems()
    {
        Put("Cargo.toml", "[dependencies]\ntime = \"0.1\"\n");
        Put("Cargo.lock", "[[package]]\nname = \"app\"\nversion = \"0.1.0\"\n\n[[package]]\nname = \"time\"\nversion = \"0.1.40\"\nsource = \"registry+https://github.com/rust-lang/crates.io-index\"\n");
        Put("go.mod", "module x\n\ngo 1.22\n\nrequire (\n\tgolang.org/x/text v0.3.5\n\tgolang.org/x/net v0.1.0 // indirect\n\texample.com/fork v1.0.0\n)\n\nreplace example.com/fork => ../fork\n");
        Put("App.csproj", "<Project><ItemGroup><PackageReference Include=\"Newtonsoft.Json\" Version=\"12.0.1\" /><PackageReference Include=\"X\" Version=\"$(V)\" /><PackageReference Include=\"Y\"><Version>1.0.0</Version></PackageReference></ItemGroup></Project>");
        Put("Gemfile.lock", "GEM\n  remote: https://rubygems.org/\n  specs:\n    nokogiri (1.10.0-x86_64-linux)\n    rack (2.0.0)\n      nokogiri (>= 1)\n\nDEPENDENCIES\n  rack (~> 2)\n");
        Put("pom.xml", "<project><properties><l.v>2.14.0</l.v></properties><dependencies><dependency><groupId>org.apache.logging.log4j</groupId><artifactId>log4j-core</artifactId><version>${l.v}</version></dependency></dependencies></project>");
        Assert.Equal("time 0.1.40!; golang.org/x/text 0.3.5!; golang.org/x/net 0.1.0; rack 2.0.0!; org.apache.logging.log4j:log4j-core 2.14.0!; Newtonsoft.Json 12.0.1!; Y 1.0.0!",
            Show(Read("Cargo.toml", "Cargo.lock", "go.mod", "App.csproj", "Gemfile.lock", "pom.xml")).Replace("nokogiri 1.10.0; ", ""));
    }

    [Fact]
    public void A_broken_file_is_said_not_ignored()
    {
        Put("package-lock.json", "{ pas du json");
        Put("App.csproj", "<!DOCTYPE x [<!ENTITY a \"b\">]><Project/>");
        Put("web/package.json", """{"dependencies":{"a":"^1"}}""");
        Assert.Equal(["App.csproj", "package-lock.json", "web/package.json"], Read("package-lock.json", "App.csproj").NoLock.Concat(Read("web/package.json").NoLock).Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("1.0", "1.0.0", 0)]
    [InlineData("1.10.0", "1.9.9", 1)]
    [InlineData("1.0.0-rc.1", "1.0.0", -1)]
    [InlineData("1.0rc1", "1.0a5", 1)]
    [InlineData("1.0.post1", "1.0", 1)]
    [InlineData("v1.2.3", "1.2.3", 0)]
    [InlineData("2.0.0-beta.2", "2.0.0-beta.11", -1)]
    [InlineData("1.0.dev1", "1.0a1", -1)]
    [InlineData("31.1-jre", "31.1", 0)]
    [InlineData("0", "0.0.1", -1)]
    public void Versions_are_ordered(string a, string b, int expected)
    {
        Assert.Equal(expected, Math.Sign(Deps.Compare(a, b)));
        Assert.Equal(-expected, Math.Sign(Deps.Compare(b, a)));
    }

    [Fact]
    public void The_fix_is_on_the_branch_of_the_installed_version()
    {
        var v = JsonNode.Parse("""
            {"id":"A","affected":[{"package":{"ecosystem":"npm","name":"x"},"ranges":[{"type":"SEMVER","events":[{"introduced":"0"},{"fixed":"1.2.5"},{"introduced":"2.0.0"},{"fixed":"2.1.0"}]}]},
             {"package":{"ecosystem":"npm","name":"y"},"ranges":[{"type":"SEMVER","events":[{"introduced":"0"},{"last_affected":"3.0.0"}]}]}]}
            """)!.AsObject();
        Assert.Equal("1.2.5", Vulns.Fix(v, "npm", "x", "1.0.0"));
        Assert.Equal("2.1.0", Vulns.Fix(v, "npm", "x", "2.0.3"));
        Assert.Equal("", Vulns.Fix(v, "npm", "y", "1.0.0"));
    }

    static Vulns.Item Item(string tool, string name, string from, string to, bool direct = true, string file = "f", string ws = "") =>
        new(new Deps.Dep(tool, name, from, file, tool, direct, Workspace: ws), [], to);

    [Fact]
    public void Commands_are_quoted_and_grouped()
    {
        string P(params Vulns.Item[] i) => string.Join(" | ", Vulns.Plan(_dir, i).Select(s => s.Dir + ":" + (s.Command != "" ? s.Command : s.File))).Replace(".cmd", "");
        Assert.Equal("web:npm install 'a@1.1.0' '@s/b@2.0.0' | web:npm install 'c@3.0.0' -w 'apps/x' | web:npm update 'd'",
            P(Item("npm", "a", "1.0.0", "1.1.0", file: "web/package-lock.json"), Item("npm", "@s/b", "1.0.0", "2.0.0", file: "web/package-lock.json"),
              Item("npm", "c", "1.0.0", "3.0.0", file: "web/package-lock.json", ws: "apps/x"), Item("npm", "d", "1.0.0", "1.0.1", false, "web/package-lock.json")));
        Assert.Equal(":go get 'g/x@v1.1.0'; go mod tidy", P(Item("go", "g/x", "1.0.0", "1.1.0")));
        Assert.Equal(":cargo update -p 'a@1.0.0' --precise '1.0.1' | :cargo update -p 'a@2.0.0' --precise '2.0.1'", P(Item("cargo", "a", "1.0.0", "1.0.1"), Item("cargo", "a", "2.0.0", "2.0.1")));
        Assert.Equal(":App.csproj | :dotnet restore", P(Item("nuget", "A", "1", "2", file: "App.csproj")));
        Assert.Equal("", P(Item("yarn", "a", "1", "2", false), Item("npm", "a", "1", ""), Item("npm", "a", "1", "2", ws: "x' ; y")));
    }

    [Fact]
    public void Only_the_version_changes_in_a_file()
    {
        Assert.Equal("Django==3.2.25 ; python_version > '3'\r\nother==3.2.1\r\n",
            Vulns.Edit("Django==3.2.1 ; python_version > '3'\r\nother==3.2.1\r\n", "pip", [Item("pip", "django", "3.2.1", "3.2.25")]));
        Assert.Equal("<PackageReference Include=\"A\" Version=\"2.0\" /><PackageReference Include=\"B\" Version=\"1.0\" /><PackageReference Include=\"A\"><Version>2.0</Version></PackageReference>",
            Vulns.Edit("<PackageReference Include=\"A\" Version=\"1.0\" /><PackageReference Include=\"B\" Version=\"1.0\" /><PackageReference Include=\"A\"><Version>1.0</Version></PackageReference>", "nuget", [Item("nuget", "A", "1.0", "2.0")]));
        Assert.Equal("<v>2</v><dependency><groupId>g</groupId><artifactId>a</artifactId><version>${v}</version></dependency>",
            Vulns.Edit("<v>1</v><dependency><groupId>g</groupId><artifactId>a</artifactId><version>${v}</version></dependency>", "maven", [Item("maven", "g:a", "1", "2")]));
    }

    [Fact]
    public async Task From_the_scan_to_the_update_and_back()
    {
        // one advisory under two names; the version that fixes it has another one, fixed later
        const string npm = "\"package\":{\"ecosystem\":\"PyPI\",\"name\":\"demo\"},\"ranges\":[{\"type\":\"ECOSYSTEM\",\"events\":";
        var advisories = new Dictionary<string, string>
        {
            ["GHSA-1"] = "{\"id\":\"GHSA-1\",\"aliases\":[\"CVE-2026-1\"],\"summary\":\"Trou\",\"database_specific\":{\"severity\":\"HIGH\"},\"affected\":[{" + npm + "[{\"introduced\":\"0\"},{\"fixed\":\"1.1\"}]}]}]}",
            ["PYSEC-1"] = "{\"id\":\"PYSEC-1\",\"aliases\":[\"CVE-2026-1\"],\"affected\":[{" + npm + "[{\"introduced\":\"0\"},{\"fixed\":\"1.1\"}]}]}]}",
            ["GHSA-2"] = "{\"id\":\"GHSA-2\",\"summary\":\"Autre\",\"database_specific\":{\"severity\":\"LOW\"},\"affected\":[{" + npm + "[{\"introduced\":\"1.1\"},{\"fixed\":\"1.2\"}]}]}]}",
        };
        var asked = new List<string>();
        using var osv = new Server(ctx =>
        {
            var path = ctx.Request.Url!.AbsolutePath;
            if (path.StartsWith("/v1/vulns/")) return advisories[path[10..]];
            var body = JsonNode.Parse(new StreamReader(ctx.Request.InputStream).ReadToEnd())!;
            return new JsonObject
            {
                ["results"] = new JsonArray(body["queries"]!.AsArray().Select(q =>
                {
                    lock (asked) asked.Add($"{q!["package"]!["name"]} {q["version"]}");
                    string[] ids = q["package"]!["name"]!.ToString() != "demo" ? [] : q["version"]!.ToString() switch { "1.0" => ["GHSA-1", "PYSEC-1"], "1.1" => ["GHSA-2"], _ => [] };
                    return (JsonNode)(ids.Length == 0 ? new JsonObject() : new JsonObject { ["vulns"] = new JsonArray(ids.Select(i => (JsonNode)new JsonObject { ["id"] = i }).ToArray()) });
                }).ToArray()),
            }.ToJsonString();
        });
        Environment.SetEnvironmentVariable("CAMRA_OSV_URL", osv.Url);
        try
        {
            var file = Put("requirements.txt", "demo==1.0\nsafe==2.0\n");
            Store.Instance.Settings.ProjectTests.Add(new ProjectTests { Cwd = _dir, Command = "exit 0" });
            Task<JsonNode?> Call(string m, params int[] picks) => Security.Call("security." + m, new JsonObject { ["cwd"] = _dir, ["picks"] = new JsonArray(picks.Select(i => (JsonNode)i).ToArray()) }, (_, _) => { });
            var r = (await Call("deps"))!;
            var item = Assert.Single(r["items"]!.AsArray())!;
            Assert.Equal(("demo", "1.2", "high", 2), (item["name"]!.ToString(), item["target"]!.ToString(), item["severity"]!.ToString(), r["count"]!.GetValue<int>()));
            var hole = Assert.Single(item["holes"]!.AsArray())!;
            Assert.Equal(("GHSA-1", "CVE-2026-1", "Trou"), (hole["id"]!.ToString(), hole["cve"]!.ToString(), hole["summary"]!.ToString()));

            Assert.Equal("requirements.txt", (await Call("plan", 0))![0]!["file"]!.ToString());
            Assert.Equal("demo==1.0\nsafe==2.0\n", File.ReadAllText(file));            // a plan changes nothing
            var u = (await Call("update", 0))!;
            Assert.Equal("demo==1.2\nsafe==2.0\n", File.ReadAllText(file));
            Assert.Equal(("demo 1.0 → 1.2", true, true), (u["done"]![0]!.ToString(), u["tests"]!["before"]!.GetValue<bool>(), u["tests"]!["after"]!.GetValue<bool>()));
            Assert.True((await Call("undo"))!["ok"]!.GetValue<bool>());
            Assert.Equal("demo==1.0\nsafe==2.0\n", File.ReadAllText(file));

            var good = osv.Answer;
            var failed = 0;
            osv.Answer = c => failed++ == 0 ? throw new Exception() : good(c);
            Assert.Single((await Call("deps"))!["items"]!.AsArray());                      // a busy server is asked again
            Assert.True(failed > 1);
            osv.Answer = _ => "{\"results\":[]}";
            await Assert.ThrowsAnyAsync<Exception>(() => Call("deps"));                    // an incomplete answer is never "nothing found"
        }
        finally { Environment.SetEnvironmentVariable("CAMRA_OSV_URL", null); }
    }

    // ---------------------------------------------------------------- code

    static string[] Rules(string file, params string[] lines) => Audit.Lines(file, Path.GetExtension(file), [.. lines], true, false).Leads.Select(l => l.Rule).ToArray();

    [Theory]
    [InlineData("a.js", "db.query(\"SELECT * FROM users WHERE id=\" + req.params.id)", "sql")]
    [InlineData("a.js", "db.query(`SELECT * FROM users WHERE id=${id}`)", "sql")]
    [InlineData("a.py", "cur.execute(f\"SELECT * FROM users WHERE id={uid}\")", "sql")]
    [InlineData("a.cs", "var q = $\"DELETE FROM users WHERE id={id}\";", "sql")]
    [InlineData("a.js", "db.query(\"SELECT * FROM users WHERE id=$1\", [id])", "")]
    [InlineData("a.py", "subprocess.run(cmd, shell=True)", "command")]
    [InlineData("a.js", "exec(`ping ${host}`)", "command")]
    [InlineData("a.js", "const m = re.exec(text)", "")]
    [InlineData("a.py", "yaml.load(f)", "deserialize")]
    [InlineData("a.py", "yaml.load(f, Loader=yaml.SafeLoader)", "")]
    [InlineData("a.js", "el.innerHTML = name", "xss")]
    [InlineData("a.js", "el.innerHTML = \"\"", "")]
    [InlineData("a.js", "https.request({ rejectUnauthorized: false })", "tls")]
    [InlineData("a.js", "// eval(x) est interdit", "")]
    [InlineData("a.js", "const token = Math.random().toString(36)", "random")]
    [InlineData("a.js", "res.sendFile(path.join(dir, req.query.f))", "path")]
    [InlineData("a.c", "strcpy(buf, name);", "c-buffer")]
    [InlineData("a.js", "strcpy(buf, name);", "")]
    [InlineData("drv.h", "#define IOCTL_X CTL_CODE(FILE_DEVICE_UNKNOWN, 0x800, METHOD_NEITHER, FILE_ANY_ACCESS)", "ioctl")]
    [InlineData("a.js", "const password = \"hunter2-Prod!\"", "password")]
    [InlineData("a.js", "const password = \"changeme-please1\"", "")]
    [InlineData("a.js", "const password = process.env.PASSWORD", "")]
    [InlineData("a.js", "label: { password: \"Mot-de-passe\" }", "")]
    [InlineData("a.js", "const db = \"postgres://app:s3cretPw@db.site.fr/x\"", "url-password")]
    public void Patterns(string file, string line, string expected) => Assert.Equal(expected == "" ? [] : [expected], Rules(file, line));

    [Fact]
    public async Task Secrets_never_leave_the_pc()
    {
        var key = "ghp_" + new string('a', 30) + "123456";
        Put("app.js", $"const token = \"{key}\";\napp.get('/x', (req, res) => db.query('SELECT 1 FROM t WHERE a=' + req.query.a));\n");
        Put("server.key", "-----BEGIN PRIVATE KEY-----\nabc\n");
        var scan = await Audit.Run(_dir, default);
        var r = Audit.Build(scan, "quick", "français");
        Assert.Contains("[SECRET]", r.User);
        Assert.Contains("req.query.a", r.User);
        Assert.DoesNotContain(key, r.User + string.Concat(scan.Leads.Select(l => l.Text)));
        Assert.DoesNotContain("BEGIN PRIVATE", r.User);
        Assert.Contains(scan.Leads, l => l.Rule == "cloud-key" && l.Secret);
    }

    [Fact]
    public async Task A_big_project_stays_within_the_budget()
    {
        for (var i = 0; i < 40; i++) Put($"src/f{i}.js", string.Concat(Enumerable.Range(0, 400).Select(n => $"const v{n} = compute({n}, 'aaaaaaaaaaaaaaaaaaaa');\n")) + (i == 7 ? "exec(`ping ${req.query.h}`)\n" : ""));
        var scan = await Audit.Run(_dir, default);
        var quick = Audit.Build(scan, "quick", "français");
        Assert.InRange(quick.User.Length, 1, Audit.Depths["quick"] + 5000);
        Assert.Contains("src/f7.js:401 command", quick.User);
        Assert.StartsWith("src/f7.js", quick.Sent.Keys.First());
        Assert.True(Audit.Tokens("camra-gpt", quick) > 27_000);
    }

    const string Answer = "RESUME: Une faille grave.\nFAUSSES: 2, 99\n### FAILLE\nFICHIER: ./app.js\nLIGNE: 2\nGRAVITE: Critical\nTITRE: Injection SQL\nRISQUE: Un visiteur lit la base.\nCORRECTIF: Passer la valeur en paramètre.\n" +
        "<<<<<<< AVANT\n  db.query('SELECT ' + id);\n=======\n  db.query('SELECT $1', [id]);\n>>>>>>> APRES\n### FAILLE\nFICHIER: inconnu.js\nLIGNE: 1\nGRAVITE: high\nTITRE: Inventée\n### FAILLE\nFICHIER: app.js\nLIGNE: 1\nGRAVITE: low\nTITRE: Coupée\nRISQUE: x\nCORRECTIF: y\n<<<<<<< AVANT\nfunction";

    [Fact]
    public async Task Fixes_are_applied_exactly_and_can_be_undone()
    {
        const string code = "function f(id) {\r\n  db.query('SELECT ' + id);\r\n}\r\n";
        var path = Put("app.js", code);
        var scan = await Audit.Run(_dir, default);
        var asked = Audit.Build(scan, "quick", "français") with { Leads = [new("sql", "high", "app.js", 2, "", false), new("sql", "high", "app.js", 2, "", false)] };
        var audit = Audit.Read(Answer, asked);
        var f = audit["findings"]!.AsArray();
        Assert.Equal((2, 1), (f.Count, audit["rejected"]!.GetValue<int>()));          // the file it invented is left out
        Assert.Equal(["ready", "manual"], f.Select(x => Audit.State(_dir, x!)));

        var s = Store.Instance.CreateSession(_dir);
        s.Messages.Add(new JsonObject { ["role"] = "user", ["content"] = "Audit" });
        s.Messages.Add(new JsonObject { ["role"] = "assistant", ["content"] = Audit.Report(audit, [], asked, null), ["audit"] = new JsonObject { ["findings"] = f.DeepClone() } });
        var r = (await Security.Call("security.apply", new JsonObject { ["id"] = s.Id, ["index"] = 1, ["picks"] = new JsonArray(0, 1, 7) }, (_, _) => { }))!;
        Assert.Equal(1, r["applied"]!.GetValue<int>());
        Assert.Equal("function f(id) {\r\n  db.query('SELECT $1', [id]);\r\n}\r\n", File.ReadAllText(path));
        Assert.Equal(["done", "manual"], r["states"]!.AsArray().Select(x => x!.ToString()));
        Changes.UndoAfter(s.Id, 0);
        Assert.Equal(code, File.ReadAllText(path));
        Assert.Equal("ready", Audit.State(_dir, f[0]!));
    }

    [Fact]
    public void A_fix_stays_in_the_project()
    {
        File.WriteAllText(Path.Combine(TestSetup.DataDir, "dehors.js"), "abc");
        Assert.Equal("manual", Audit.State(_dir, new JsonObject { ["file"] = "../dehors.js", ["old"] = "abc", ["new"] = "x" }));
    }

    [Fact]
    public void An_unreadable_answer_is_an_error() => Assert.Throws<Exception>(() => Audit.Read("Je ne peux pas.", new("", "", [], [], 0, 0)));

    sealed class Server : IDisposable
    {
        readonly HttpListener _l = new();
        public readonly string Url;
        public Func<HttpListenerContext, string> Answer;
        public Server(Func<HttpListenerContext, string> answer)
        {
            Answer = answer;
            for (var tries = 0; ; tries++)
            {
                Url = $"http://127.0.0.1:{Random.Shared.Next(20000, 60000)}";
                try { _l.Prefixes.Clear(); _l.Prefixes.Add(Url + "/"); _l.Start(); break; } catch (HttpListenerException) when (tries < 20) { }
            }
            _ = Task.Run(async () =>
            {
                while (_l.IsListening)
                {
                    HttpListenerContext c;
                    try { c = await _l.GetContextAsync(); } catch { return; }
                    try { var b = Encoding.UTF8.GetBytes(Answer(c)); c.Response.ContentType = "application/json"; c.Response.OutputStream.Write(b); } catch { c.Response.StatusCode = 500; }
                    c.Response.Close();
                }
            });
        }
        public void Dispose() => _l.Close();
    }
}
