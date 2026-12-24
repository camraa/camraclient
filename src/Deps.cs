using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace CamraClient;

/// <summary>
/// Which packages a project uses, read from its lock files (or from the project file when it holds exact versions), without
/// running anything. Vulns.cs looks them up in the public database of vulnerabilities and updates them.
/// </summary>
public static class Deps
{
    /// <param name="Eco">Name of the ecosystem at osv.dev: npm, PyPI, crates.io, Go, NuGet, Packagist, RubyGems, Maven.</param>
    /// <param name="File">Where it was read, relative to the project.</param>
    /// <param name="Tool">What updates it (Vulns.cs).</param>
    /// <param name="Direct">Asked by the project itself, not by another package.</param>
    /// <param name="Workspace">npm: the folder of the package of the project that asks for it.</param>
    public sealed record Dep(string Eco, string Name, string Version, string File, string Tool, bool Direct, bool Dev = false, string Workspace = "");

    public sealed class Found
    {
        public readonly List<Dep> List = [];
        public readonly List<string> Files = [];     // read
        public readonly List<string> NoLock = [];    // exact versions unknown: no lock file, or not a readable one
        public int Private;                          // from another registry than the public one: their names are not sent
        public int Loose;                            // written without an exact version
    }

    const int MaxManifests = 200, MaxBytes = 40_000_000;

    // the names and versions come from files anyone may have written, and some end up in a command (between single quotes): nothing else than this
    static readonly Regex GoodName = new(@"^@?[A-Za-z0-9_][A-Za-z0-9_./:~-]*$"), GoodVersion = new(@"^[0-9][A-Za-z0-9.+!_-]*$");
    internal static bool Safe(string name, string version) => name.Length < 215 && version.Length < 100 && GoodName.IsMatch(name) && !name.Contains("..") && GoodVersion.IsMatch(version);

    /// <param name="files">Files of the project, relative, with "/".</param>
    public static Found Read(string root, IEnumerable<string> files)
    {
        var found = new Found();
        var byDir = files.GroupBy(f => f.LastIndexOf('/') is var i and >= 0 ? f[..i] : "").ToDictionary(g => g.Key, g => g.Select(f => f[(f.LastIndexOf('/') + 1)..]).ToHashSet());
        var count = 0;
        foreach (var (dir, names) in byDir.OrderBy(d => d.Key, StringComparer.Ordinal))
        {
            string Rel(string n) => dir == "" ? n : dir + "/" + n;
            string Text(string n)
            {
                try
                {
                    var p = Path.Combine(root, Rel(n));
                    return names.Contains(n) && new FileInfo(p).Length < MaxBytes && !Tools.IsLink(p) ? TextFile.Read(p).Text : "";
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return ""; }
            }
            void Take(string n, Action<string, string> read)
            {
                if (!names.Contains(n) || ++count > MaxManifests) return;
                var before = found.List.Count;
                try { read(Text(n), Rel(n)); found.Files.Add(Rel(n)); }
                catch (Exception ex) when (ex is JsonException or XmlException or InvalidOperationException or FormatException or ArgumentException)
                {
                    found.List.RemoveRange(before, found.List.Count - before);
                    found.NoLock.Add(Rel(n));
                }
            }
            void Add(string eco, string name, string version, string file, string tool, bool direct, bool dev = false, string ws = "")
            {
                if (Safe(name, version)) found.List.Add(new(eco, name, version, file, tool, direct, dev, ws));
                else found.Loose++;
            }

            // ---------------- JavaScript: one lock file by folder
            var js = new[] { "package-lock.json", "npm-shrinkwrap.json", "pnpm-lock.yaml", "yarn.lock", "bun.lock" }.FirstOrDefault(names.Contains);
            if (js != null)
            {
                var asked = names.Contains("package.json") ? NpmAsked(Text("package.json")) : [];
                Take(js, (t, f) =>
                {
                    if (js == "yarn.lock") Yarn(t, f, asked, found, Add);
                    else if (js == "pnpm-lock.yaml") Pnpm(t, f, asked, Add);
                    else if (js == "bun.lock") Bun(t, f, asked, Add);
                    else Npm(t, f, found, Add);
                });
            }
            else if (names.Contains("package.json") && NpmAsked(Text("package.json")).Count > 0 && !HasLockAbove(byDir, dir)) found.NoLock.Add(Rel("package.json"));

            // ---------------- Python
            foreach (var n in names.Where(n => Regex.IsMatch(n, @"^requirements[\w.-]*\.txt$", RegexOptions.IgnoreCase)).Order()) Take(n, (t, f) => Requirements(t, f, found, Add));
            var py = names.Contains("pyproject.toml") ? Text("pyproject.toml") : "";
            Take("poetry.lock", (t, f) => TomlPackages(t, p => { if (Block(p, "source") is { } src && !src.Contains("pypi.org")) found.Private++; else Add("PyPI", Pip(p.Name), p.Version, f, "poetry", PyAsked(py, p.Name)); }));
            Take("uv.lock", (t, f) => TomlPackages(t, p =>
            {
                if (Regex.IsMatch(p.Body, @"(?m)^source = \{ (editable|virtual|directory|path)")) return;   // the project itself
                if (!p.Body.Contains("https://pypi.org/simple")) found.Private++;
                else Add("PyPI", Pip(p.Name), p.Version, f, "uv", PyAsked(py, p.Name));
            }));
            Take("Pipfile.lock", (t, f) =>
            {
                var pipfile = Text("Pipfile");
                foreach (var part in new[] { "default", "develop" })
                    foreach (var (n, v) in Json(t)[part] as JsonObject ?? [])
                        if (v?["version"]?.ToString() is { } ver) Add("PyPI", Pip(n), ver.TrimStart('=', ' '), f, "pipenv", PyAsked(pipfile, n), part == "develop");
            });

            // ---------------- Rust, Go, PHP, Ruby, Java
            Take("Cargo.lock", (t, f) =>
            {
                var toml = string.Join('\n', byDir.Where(d => d.Value.Contains("Cargo.toml") && (dir == "" || d.Key == dir || d.Key.StartsWith(dir + "/", StringComparison.Ordinal)))
                    .Take(200).Select(d => { try { return File.ReadAllText(Path.Combine(root, d.Key, "Cargo.toml")); } catch { return ""; } }));
                TomlPackages(t, p =>
                {
                    if (!p.Body.Contains("\nsource = ")) return;            // a crate of the project
                    if (!p.Body.Contains("github.com/rust-lang/crates.io-index") && !p.Body.Contains("index.crates.io")) found.Private++;
                    else Add("crates.io", p.Name, p.Version, f, "cargo", Regex.IsMatch(toml, $@"(?m)^\s*(\[.*dependencies\.)?""?{Regex.Escape(p.Name)}""?\s*[=\].]"));
                });
            });
            Take("go.mod", (t, f) => Go(t, f, Add));
            Take("composer.lock", (t, f) =>
            {
                var asked = Json(Text("composer.json") is { Length: > 0 } c ? c : "{}");
                foreach (var part in new[] { "packages", "packages-dev" })
                    foreach (var p in (Json(t)[part] as JsonArray ?? []).OfType<JsonObject>())
                    {
                        var n = p["name"]?.ToString() ?? "";
                        if (!(p["notification-url"]?.ToString() ?? "").Contains("packagist.org")) { found.Private++; continue; }
                        Add("Packagist", n, (p["version"]?.ToString() ?? "").TrimStart('v'), f, "composer", (asked["require"] as JsonObject)?.ContainsKey(n) == true || (asked["require-dev"] as JsonObject)?.ContainsKey(n) == true, part == "packages-dev");
                    }
            });
            Take("Gemfile.lock", (t, f) => Gems(t, f, found, Add));
            Take("pom.xml", (t, f) => Maven(t, f, found, Add));

            // ---------------- .NET
            var nugetLock = names.Contains("packages.lock.json");
            Take("packages.lock.json", (t, f) =>
            {
                foreach (var (_, tfm) in Json(t)["dependencies"] as JsonObject ?? [])
                    foreach (var (n, v) in tfm as JsonObject ?? [])
                        if (v?["type"]?.ToString() is "Transitive" && v["resolved"]?.ToString() is { } r) Add("NuGet", n, r, f, "nuget-lock", false);
            });
            foreach (var n in names.Where(n => Regex.IsMatch(n, @"\.(cs|fs|vb)proj$", RegexOptions.IgnoreCase) || n is "Directory.Packages.props" or "Directory.Build.props").Order())
                Take(n, (t, f) =>
                {
                    foreach (var e in Xml(t).Descendants().Where(e => e.Name.LocalName is "PackageReference" or "PackageVersion" or "GlobalPackageReference"))
                    {
                        var name = Attr(e, "Include") is { Length: > 0 } i ? i : Attr(e, "Update");
                        var v = Attr(e, "Version") is { Length: > 0 } a ? a : Attr(e, "VersionOverride") is { Length: > 0 } o ? o : e.Elements().FirstOrDefault(x => x.Name.LocalName == "Version")?.Value ?? "";
                        if (v != "") Add("NuGet", name, v.Trim().Trim('[', ']'), f, "nuget", true);
                    }
                });
            Take("packages.config", (t, f) =>
            {
                foreach (var e in Xml(t).Descendants().Where(e => e.Name.LocalName == "package")) Add("NuGet", Attr(e, "id"), Attr(e, "version"), f, "nuget-config", true);
            });
        }
        var distinct = found.List.Distinct().ToList();
        found.List.Clear();
        found.List.AddRange(distinct);
        return found;
    }

    delegate void AddDep(string eco, string name, string version, string file, string tool, bool direct, bool dev = false, string ws = "");

    static readonly JsonDocumentOptions Loose = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
    static JsonObject Json(string t) => JsonNode.Parse(t, null, Loose) as JsonObject ?? throw new JsonException("not an object");
    static string Attr(XElement e, string name) => e.Attributes().FirstOrDefault(a => a.Name.LocalName == name)?.Value.Trim() ?? "";

    static XDocument Xml(string t)
    {
        using var r = XmlReader.Create(new StringReader(t.TrimStart('\uFEFF')), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
        return XDocument.Load(r);
    }

    static bool HasLockAbove(Dictionary<string, HashSet<string>> dirs, string dir)
    {
        while (dir != "")
        {
            dir = dir.LastIndexOf('/') is var i and >= 0 ? dir[..i] : "";
            if (dirs.TryGetValue(dir, out var n) && (n.Contains("package-lock.json") || n.Contains("yarn.lock") || n.Contains("pnpm-lock.yaml") || n.Contains("bun.lock"))) return true;
        }
        return false;
    }

    // ---------------- JavaScript

    static readonly string[] NpmKinds = ["dependencies", "devDependencies", "optionalDependencies"];

    static HashSet<string> NpmAsked(string json)
    {
        try { var o = Json(json); return NpmKinds.SelectMany(k => (o[k] as JsonObject ?? []).Select(x => x.Key)).ToHashSet(); }
        catch (JsonException) { return []; }
    }

    static bool PublicNpm(string? url) => string.IsNullOrEmpty(url) || (Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Host is "registry.npmjs.org" or "registry.yarnpkg.com");

    static void Npm(string text, string file, Found found, AddDep add)
    {
        var o = Json(text);
        if (o["packages"] is JsonObject packages)       // npm 7 and later
        {
            var asked = new Dictionary<string, string>();
            foreach (var (key, p) in packages)
                if (!key.Contains("node_modules/"))     // "" = the project, others = its workspaces
                    foreach (var k in NpmKinds) foreach (var (n, _) in p?[k] as JsonObject ?? [])
                        if (packages.ContainsKey((key == "" ? "" : key + "/") + "node_modules/" + n)) asked.TryAdd((key == "" ? "" : key + "/") + "node_modules/" + n, key);
                        else asked.TryAdd("node_modules/" + n, key);
            foreach (var (key, p) in packages)
            {
                var i = key.LastIndexOf("node_modules/", StringComparison.Ordinal);
                if (i < 0 || p == null || p["link"]?.ToString() == "true" || p["version"] == null) continue;
                if (!PublicNpm(p["resolved"]?.ToString())) { found.Private++; continue; }
                var alias = key[(i + 13)..];
                var name = p["name"]?.ToString() ?? alias;
                var direct = asked.TryGetValue(key, out var ws) && name == alias;
                add("npm", name, p["version"]!.ToString(), file, "npm", direct, p["dev"]?.ToString() == "true", direct ? ws! : "");
            }
            return;
        }
        void Walk(JsonObject deps, int depth)           // npm 6: which ones the project asks for is only in package.json
        {
            foreach (var (n, p) in deps)
            {
                if (p?["version"]?.ToString() is not { } v) continue;
                if (PublicNpm(p["resolved"]?.ToString())) add("npm", n, v, file, "npm", false, p["dev"]?.ToString() == "true"); else found.Private++;
                if (depth < 50 && p["dependencies"] is JsonObject inside) Walk(inside, depth + 1);
            }
        }
        if (o["dependencies"] is JsonObject d) Walk(d, 0);
    }

    static void Yarn(string text, string file, HashSet<string> asked, Found found, AddDep add)
    {
        var berry = text.Contains("__metadata:");
        foreach (Match m in Regex.Matches(text.Replace("\r", ""), @"(?m)^""?(?<name>@?[^@\s""]+)@[^\n]*:\n(?<body>(?:[ \t]+[^\n]*\n?)+)"))
        {
            var body = m.Groups["body"].Value;
            var v = Regex.Match(body, @"(?m)^  version:? ""?([^""\s]+)""?").Groups[1].Value;
            var name = m.Groups["name"].Value;
            if (v == "") continue;
            if (berry)
            {
                var r = Regex.Match(body, @"(?m)^  resolution: ""?(@?[^@""\s]+)@([a-z]+):");
                if (!r.Success || r.Groups[2].Value != "npm") continue;     // workspace:, patch:, link:
                name = r.Groups[1].Value;
            }
            else if (!PublicNpm(Regex.Match(body, @"(?m)^  resolved ""([^""]+)""").Groups[1].Value)) { found.Private++; continue; }
            add("npm", name, v, file, berry ? "yarn-berry" : "yarn", asked.Contains(name));
        }
    }

    static void Pnpm(string text, string file, HashSet<string> asked, AddDep add)
    {
        var inside = false;
        foreach (var line in TextFile.Lines(text))
        {
            if (line.Length > 0 && !char.IsWhiteSpace(line[0])) { inside = line.StartsWith("packages:"); continue; }
            if (!inside) continue;
            // /name/1.0.0: (5), /name@1.0.0(peer@2): (6), 'name@1.0.0': (9)
            var m = Regex.Match(line, @"^  '?/?(?<n>@?[^@/'\s]+(?:/[^@/'\s]+)?)[@/](?<v>\d[^(_:'\s]*)(?:[(_][^']*)?'?:\s*$");
            if (m.Success) add("npm", m.Groups["n"].Value, m.Groups["v"].Value, file, "pnpm", asked.Contains(m.Groups["n"].Value));
        }
    }

    static void Bun(string text, string file, HashSet<string> asked, AddDep add)
    {
        foreach (var (_, p) in Json(text)["packages"] as JsonObject ?? [])
            if ((p as JsonArray)?[0]?.ToString() is { } id && id.LastIndexOf('@') is var i and > 0 && char.IsDigit(id.ElementAtOrDefault(i + 1)))
                add("npm", id[..i], id[(i + 1)..], file, "bun", asked.Contains(id[..i]));
    }

    // ---------------- Python

    /// <summary>The name as PyPI and osv.dev write it.</summary>
    static string Pip(string name) => Regex.Replace(name.Trim().ToLowerInvariant(), "[-_.]+", "-");
    static string PipAny(string name) => string.Join("[-_.]+", Regex.Split(name, "[-_.]+").Select(Regex.Escape));

    static bool PyAsked(string toml, string name) => Regex.IsMatch(toml, $@"(?im)(^\s*""?{PipAny(name)}""?\s*=|[""']{PipAny(name)}\s*[\[<>=~!;""'@ ])");

    /// <summary>A line of requirements.txt with an exact version: name, extras, version.</summary>
    internal static readonly Regex Pinned = new(@"^(?<a>\s*(?<n>[A-Za-z0-9][\w.-]*)\s*(?:\[[^\]]*\])?\s*===?\s*)(?<v>[^\s;,#\\*]+)(?=\s*(?:[;#\\]|--hash|$))");

    static void Requirements(string text, string file, Found found, AddDep add)
    {
        // hashes would all have to be computed again, and another index may hold packages whose names are not public
        var hashed = text.Contains("--hash=");
        if (Regex.IsMatch(text, @"(?m)^\s*(-i|--index-url|--extra-index-url)[ =](?!\s*https://pypi\.org/)")) { found.Private += TextFile.Lines(text).Count(l => Pinned.IsMatch(l)); return; }
        foreach (var line in TextFile.Lines(text))
        {
            var m = Pinned.Match(line);
            if (m.Success) add("PyPI", Pip(m.Groups["n"].Value), m.Groups["v"].Value, file, hashed ? "pip-hash" : "pip", true);
            else if (Regex.IsMatch(line, @"^\s*[A-Za-z0-9]")) found.Loose++;
        }
    }

    // ---------------- TOML lock files (always written by the tool, with the same layout)

    sealed record Pack(string Name, string Version, string Body);

    static void TomlPackages(string text, Action<Pack> each)
    {
        foreach (var body in text.Replace("\r", "").Split("[[package]]\n").Skip(1))
        {
            var own = body.Split("\n[")[0];
            string V(string k) => Regex.Match(own, $@"(?m)^{k} = ""([^""]*)""").Groups[1].Value;
            if (V("name") != "" && V("version") != "") each(new(V("name"), V("version"), "\n" + body));
        }
    }

    static string? Block(Pack p, string name) => p.Body.Split($"\n[package.{name}]\n") is { Length: > 1 } parts ? parts[1].Split("\n[")[0] : null;

    // ---------------- the others

    static void Go(string text, string file, AddDep add)
    {
        var replaced = Regex.Matches(text, @"(?m)^\s*(?:replace\s+)?(\S+)(?:\s+v\S+)?\s+=>").Select(m => m.Groups[1].Value).ToHashSet();
        var block = "";
        foreach (var raw in TextFile.Lines(text))
        {
            var line = raw.Trim();
            if (Regex.Match(line, @"^(\w+)\s*\($") is { Success: true } open) { block = open.Groups[1].Value; continue; }
            if (line == ")") { block = ""; continue; }
            if (block == "" && line.StartsWith("require ")) line = line[8..].Trim(); else if (block != "require") continue;
            var m = Regex.Match(line, @"^(\S+)\s+v(\S+)(.*)$");
            if (m.Success && !replaced.Contains(m.Groups[1].Value)) add("Go", m.Groups[1].Value, m.Groups[2].Value.Replace("+incompatible", ""), file, "go", !m.Groups[3].Value.Contains("indirect"));
        }
    }

    static void Gems(string text, string file, Found found, AddDep add)
    {
        text = text.Replace("\r", "");
        var asked = Regex.Match(text, @"(?ms)^DEPENDENCIES\n(.*?)(\n\n|\z)").Groups[1].Value.Split('\n').Select(l => l.Trim().Split(' ')[0].TrimEnd('!')).ToHashSet();
        foreach (Match part in Regex.Matches(text, @"(?ms)^GEM\n(.*?)(?=^\S|\z)"))
        {
            var gems = Regex.Matches(part.Value, @"(?m)^    (\S+) \(([^)\s]+)\)$");
            if (!Regex.IsMatch(part.Value, @"(?m)^  remote: https://rubygems\.org/?$")) { found.Private += gems.Count; continue; }
            foreach (Match g in gems) add("RubyGems", g.Groups[1].Value, g.Groups[2].Value.Split('-')[0], file, "bundler", asked.Contains(g.Groups[1].Value));
        }
    }

    static void Maven(string text, string file, Found found, AddDep add)
    {
        var doc = Xml(text);
        string Child(XElement e, string n) => e.Elements().FirstOrDefault(x => x.Name.LocalName == n)?.Value.Trim() ?? "";
        var props = doc.Descendants().Where(e => e.Name.LocalName == "properties").SelectMany(e => e.Elements()).GroupBy(e => e.Name.LocalName).ToDictionary(g => g.Key, g => g.First().Value.Trim());
        foreach (var e in doc.Descendants().Where(e => e.Name.LocalName == "dependency"))
        {
            var v = Child(e, "version");
            if (Regex.Match(v, @"^\$\{([^}]+)\}$") is { Success: true } p) v = props.GetValueOrDefault(p.Groups[1].Value, "");
            if (v == "") found.Loose++; else add("Maven", Child(e, "groupId") + ":" + Child(e, "artifactId"), v, file, "maven", true, Child(e, "scope") == "test");
        }
    }

    // ---------------- versions

    /// <summary>Order of two versions, close enough to the rules of every ecosystem: numbers first, "1.0-rc1" before "1.0", "1.0.post1" after.</summary>
    public static int Compare(string a, string b)
    {
        var (x, y) = (Parts(a), Parts(b));
        for (var i = 0; i < Math.Max(x.Count, y.Count); i++)
        {
            var c = Rank(x.ElementAtOrDefault(i)).CompareTo(Rank(y.ElementAtOrDefault(i)));
            if (c != 0) return c;
        }
        return 0;
    }

    static List<string> Parts(string v) => Regex.Matches(v.TrimStart('v', 'V').Split('+')[0].ToLowerInvariant(), @"[0-9]+|[a-z]+").Select(m => m.Value).ToList();

    // missing = 0: 1.0 and 1.0.0 are the same, a word that announces a version comes before it
    static (int Kind, System.Numerics.BigInteger Number, string Word) Rank(string? p) =>
        p == null || p is "final" or "ga" or "release" or "jre" or "android" ? (1, 0, "")
        : char.IsAsciiDigit(p[0]) ? (System.Numerics.BigInteger.Parse(p) is var n && n.IsZero ? 1 : 2, n, "")
        : p is "post" or "sp" or "patch" or "pl" or "p" ? (2, 0, p)
        : (0, 0, p switch { "dev" => "0", "a" or "alpha" => "1", "b" or "beta" => "2", "m" or "milestone" => "3", "rc" or "c" or "cr" => "5", "snapshot" => "6", _ => "4" + p });

    /// <summary>A change that may break the code: first number, or second one under 1.0.</summary>
    public static bool Major(string from, string to)
    {
        var (a, b) = (Parts(from), Parts(to));
        string N(List<string> l, int i) => l.ElementAtOrDefault(i) ?? "0";
        return N(a, 0) != N(b, 0) || (N(a, 0) == "0" && N(a, 1) != N(b, 1));
    }
}
