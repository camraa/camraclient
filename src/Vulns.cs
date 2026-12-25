using System.Collections.Concurrent;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace CamraClient;

/// <summary>
/// Vulnerable dependencies: the names and versions read by <see cref="Deps"/> are looked up in osv.dev (public database, kept up to
/// date by GitHub, PyPA, RustSec, Go…), then updated to the closest version without a known vulnerability. No model is used.
/// Only the names and versions of packages from public registries are sent, when the user asks for it.
/// </summary>
public static class Vulns
{
    // CAMRA_OSV_URL: the tests' own server
    static string Api => (Environment.GetEnvironmentVariable("CAMRA_OSV_URL") is { Length: > 0 } u ? u : "https://api.osv.dev").TrimEnd('/');
    static readonly HttpClient Http = new(new SocketsHttpHandler { ConnectCallback = Net.Connect, AutomaticDecompression = System.Net.DecompressionMethods.All }) { Timeout = TimeSpan.FromSeconds(60) };
    static readonly ConcurrentDictionary<string, JsonObject> Known = new();     // id -> advisory
    const int Batch = 500, MaxAdvisories = 2000;

    public sealed record Hole(string Id, string Cve, string Summary, string Severity, string Fixed);
    public sealed record Item(Deps.Dep Dep, List<Hole> Holes, string Target)
    {
        public bool Major => Target != "" && Deps.Major(Dep.Version, Target);
        public string Severity => Holes.Select(h => h.Severity).OrderBy(Order).FirstOrDefault() ?? "";
    }
    public static int Order(string severity) => severity switch { "critical" => 0, "high" => 1, "moderate" => 2, "low" => 3, _ => 4 };

    // ------------------------------------------------------------------ the database

    /// <summary>One check is dozens of requests: a cut connection or a busy server is tried again, twice, before giving up.</summary>
    static async Task<HttpResponseMessage> Send(Func<HttpRequestMessage> make, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                using var req = make();
                var r = await Http.SendAsync(req, ct);
                if (r.IsSuccessStatusCode || r.StatusCode == System.Net.HttpStatusCode.NotFound && req.Method == HttpMethod.Get) return r;
                var code = (int)r.StatusCode;
                r.Dispose();
                if (attempt == 3 || code is not (429 or >= 500)) throw new Exception($"La base de failles (osv.dev) a répondu {code}. Réessaie dans quelques minutes.");
            }
            catch (HttpRequestException) when (attempt < 3) { }
            await Task.Delay(attempt * 700, ct);
        }
    }

    static async Task<List<List<string>>> Query(List<(string Eco, string Name, string Version)> asked, CancellationToken ct)
    {
        var res = asked.Select(_ => new List<string>()).ToList();
        var todo = asked.Select((a, i) => (a, i, Page: "")).ToList();
        for (var round = 0; todo.Count > 0 && round < 20; round++)
        {
            var next = new List<((string Eco, string Name, string Version) a, int i, string Page)>();
            foreach (var part in todo.Chunk(Batch))
            {
                var body = new JsonObject
                {
                    ["queries"] = new JsonArray(part.Select(q =>
                    {
                        var o = new JsonObject { ["package"] = new JsonObject { ["name"] = q.a.Name, ["ecosystem"] = q.a.Eco }, ["version"] = q.a.Version };
                        if (q.Page != "") o["page_token"] = q.Page;
                        return (JsonNode)o;
                    }).ToArray()),
                };
                // StringContent: sent with its length, some proxies refuse chunked bodies
                using var r = await Send(() => new(HttpMethod.Post, Api + "/v1/querybatch") { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") }, ct);
                var results = (await r.Content.ReadFromJsonAsync<JsonObject>(ct))?["results"] as JsonArray;
                if (results?.Count != part.Length) throw new Exception("Réponse incomplète de la base de failles (osv.dev).");   // never "nothing found" by mistake
                for (var k = 0; k < part.Length; k++)
                {
                    foreach (var v in results[k]?["vulns"] as JsonArray ?? []) if (v?["id"]?.ToString() is { } id) res[part[k].i].Add(id);
                    if (results[k]?["next_page_token"]?.ToString() is { Length: > 0 } page) next.Add((part[k].a, part[k].i, page));
                }
            }
            todo = next;
        }
        return res;
    }

    static async Task Load(IEnumerable<string> ids, CancellationToken ct)
    {
        var missing = ids.Distinct().Where(i => !Known.ContainsKey(i) && Regex.IsMatch(i, @"^[\w.:-]+$")).ToList();
        if (missing.Count > MaxAdvisories) throw new Exception("Trop de failles à lire dans ce projet : ouvre un de ses sous-dossiers.");
        await Parallel.ForEachAsync(missing, new ParallelOptions { MaxDegreeOfParallelism = 10, CancellationToken = ct }, async (id, c) =>
        {
            using var r = await Send(() => new(HttpMethod.Get, Api + "/v1/vulns/" + id), c);
            if (r.StatusCode == System.Net.HttpStatusCode.NotFound) return;     // removed since
            if (await r.Content.ReadFromJsonAsync<JsonObject>(c) is { } o) Known[id] = o;
        });
    }

    static bool SamePackage(JsonNode? p, string eco, string name)
    {
        var e = p?["ecosystem"]?.ToString() ?? "";
        return (e == eco || e.StartsWith(eco + ":", StringComparison.Ordinal)) && (p?["name"]?.ToString() ?? "").Equals(name, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The first version without this vulnerability, on the branch of the installed one. "" = none is known.</summary>
    internal static string Fix(JsonObject advisory, string eco, string name, string version)
    {
        var fixes = new List<string>();
        foreach (var a in advisory["affected"] as JsonArray ?? [])
        {
            if (!SamePackage(a?["package"], eco, name)) continue;
            foreach (var r in a!["ranges"] as JsonArray ?? [])
            {
                if (r?["type"]?.ToString() == "GIT") continue;
                var events = (r?["events"] as JsonArray ?? []).OfType<JsonObject>().SelectMany(e => e).Select(e => (e.Key, V: e.Value?.ToString() ?? ""))
                    .OrderBy(e => e.V, Comparer<string>.Create(Deps.Compare)).ToList();
                var inside = false;
                foreach (var (kind, v) in events)
                {
                    if (kind == "introduced") { if (v == "0" || Deps.Compare(v, version) <= 0) inside = true; else if (!inside) break; }
                    else if (kind == "fixed" && Deps.Compare(v, version) <= 0) inside = false;
                    else if (kind == "last_affected" && Deps.Compare(v, version) < 0) inside = false;
                    else if (kind == "fixed" && inside) { if (Deps.Safe("x", v)) fixes.Add(v); break; }
                }
            }
        }
        return fixes.Order(Comparer<string>.Create(Deps.Compare)).FirstOrDefault() ?? "";
    }

    static string SeverityOf(JsonObject v) => (v["id"]?.ToString() ?? "").StartsWith("MAL-") ? "critical" : v["database_specific"]?["severity"]?.ToString().ToLowerInvariant() switch
    { "critical" => "critical", "high" => "high", "moderate" or "medium" => "moderate", "low" => "low", _ => "" };

    /// <summary>The same vulnerability often has several entries (GHSA, PYSEC, RUSTSEC…): one is kept, with the best severity.</summary>
    static List<Hole> Holes(IEnumerable<string> ids, string eco, string name, string version)
    {
        var groups = new List<(HashSet<string> Names, List<JsonObject> All)>();
        foreach (var v in ids.Select(i => Known.GetValueOrDefault(i)).OfType<JsonObject>().Where(v => v["withdrawn"] == null))
        {
            var names = (v["aliases"] as JsonArray ?? []).Select(a => a!.ToString()).Append(v["id"]!.ToString()).ToHashSet();
            var same = groups.Where(g => g.Names.Overlaps(names)).ToList();
            var all = same.SelectMany(g => g.All).Append(v).ToList();
            foreach (var g in same) { names.UnionWith(g.Names); groups.Remove(g); }
            groups.Add((names, all));
        }
        return groups.Select(g =>
        {
            var main = g.All.OrderBy(v => Order(SeverityOf(v))).ThenBy(v => v["id"]!.ToString(), StringComparer.Ordinal).First();
            var text = g.All.Select(v => v["summary"]?.ToString()).FirstOrDefault(s => !string.IsNullOrWhiteSpace(s)) ?? main["details"]?.ToString().Split('\n')[0] ?? "";
            var fixes = g.All.Select(v => Fix(v, eco, name, version)).Where(f => f != "").Order(Comparer<string>.Create(Deps.Compare)).ToList();
            return new Hole(main["id"]!.ToString(), g.Names.Where(n => n.StartsWith("CVE-")).Order(StringComparer.Ordinal).FirstOrDefault() ?? "", text.Length > 220 ? text[..220] + "…" : text, SeverityOf(main), fixes.LastOrDefault() ?? "");
        }).OrderBy(h => Order(h.Severity)).ThenBy(h => h.Id, StringComparer.Ordinal).ToList();
    }

    /// <summary>The vulnerable ones among these packages, each with the version to move to ("" = no fixed version).</summary>
    public static async Task<List<Item>> Check(IEnumerable<Deps.Dep> deps, CancellationToken ct)
    {
        var list = deps.ToList();
        var asked = list.Select(d => (d.Eco, d.Name, d.Version)).Distinct().ToList();
        var ids = await Query(asked, ct);
        await Load(ids.SelectMany(x => x), ct);
        var holes = asked.Select((a, i) => (a, H: Holes(ids[i], a.Eco, a.Name, a.Version))).Where(x => x.H.Count > 0).ToDictionary(x => x.a, x => x.H);
        static string Best(List<Hole> h) => h.Select(x => x.Fixed).Where(f => f != "").Order(Comparer<string>.Create(Deps.Compare)).LastOrDefault() ?? "";
        var target = holes.ToDictionary(h => h.Key, h => Best(h.Value));
        // the fixed version may itself have a vulnerability, found later: go on until a clean one
        var look = target.Where(t => t.Value != "").Select(t => t.Key).ToList();
        for (var round = 0; look.Count > 0 && round < 6; round++)
        {
            var q = look.Select(k => (k.Eco, k.Name, Version: target[k])).ToList();
            var more = await Query(q, ct);
            await Load(more.SelectMany(x => x), ct);
            var again = new List<(string, string, string)>();
            for (var i = 0; i < look.Count; i++)
                if (Best(Holes(more[i], q[i].Eco, q[i].Name, q[i].Version)) is { Length: > 0 } better && Deps.Compare(better, q[i].Version) > 0) { target[look[i]] = better; again.Add(look[i]); }
            look = again;
        }
        return list.Where(d => holes.ContainsKey((d.Eco, d.Name, d.Version)))
            .Select(d => new Item(d, holes[(d.Eco, d.Name, d.Version)], target[(d.Eco, d.Name, d.Version)]))
            .OrderBy(i => Order(i.Severity)).ThenByDescending(i => i.Dep.Direct).ThenBy(i => i.Dep.Name, StringComparer.Ordinal).ToList();
    }

    // ------------------------------------------------------------------ updating

    /// <summary>One thing to do: a command in a folder, or versions to change in a file.</summary>
    public sealed record Step(string Dir, string Command, string File, List<Item> Items);

    static string Dir(string file) => file.LastIndexOf('/') is var i and >= 0 ? file[..i] : "";
    static string Cmd(string tool) => Tools.WindowsPowerShell && tool is "npm" or "pnpm" or "yarn" ? tool + ".cmd" : tool;

    /// <summary>Why CAMRA cannot update this one by itself, "" = it can.</summary>
    public static string Manual(Item i) => i.Target == "" ? "nofix" : i.Dep switch
    {
        { Tool: "yarn" or "bun", Direct: false } => "indirect",
        { Tool: "nuget-lock" } => "indirect",
        { Tool: "nuget-config" or "pip-hash" } => "format",
        { Tool: "npm", Workspace: { Length: > 0 } w } when !Regex.IsMatch(w, @"^[A-Za-z0-9_@.][A-Za-z0-9_@./-]*$") => "format",
        _ => "",
    };

    /// <summary>What to do for these updates. Names and versions were checked by <see cref="Deps.Safe"/>; quotes for PowerShell, where @ has a meaning.</summary>
    public static List<Step> Plan(string root, IEnumerable<Item> items)
    {
        var steps = new List<Step>();
        foreach (var g in items.Where(i => Manual(i) == "").GroupBy(i => (i.Dep.File, i.Dep.Tool)))
        {
            var (file, tool) = g.Key;
            var dir = Dir(file);
            // two versions of the same package: the highest target is right for both
            var all = g.GroupBy(i => (i.Dep.Name, i.Dep.Direct, i.Dep.Workspace)).Select(x => x.OrderBy(i => i.Target, Comparer<string>.Create(Deps.Compare)).Last()).ToList();
            var direct = all.Where(i => i.Dep.Direct).ToList();
            var other = all.Where(i => !i.Dep.Direct).ToList();
            string Q(IEnumerable<Item> l, Func<Item, string> f) => string.Join(' ', l.Select(f).Distinct().Select(x => $"'{x}'"));
            string At(Item i) => i.Dep.Name + "@" + i.Target;
            void Add(string command, List<Item> list) { if (list.Count > 0) steps.Add(new(dir, command, "", g.Where(x => list.Any(y => y.Dep.Name == x.Dep.Name && y.Dep.Direct == x.Dep.Direct)).ToList())); }
            switch (tool)
            {
                case "npm":
                    foreach (var w in direct.GroupBy(i => i.Dep.Workspace)) Add($"{Cmd("npm")} install {Q(w, At)}" + (w.Key == "" ? "" : $" -w '{w.Key}'"), w.ToList());
                    Add($"{Cmd("npm")} update {Q(other, i => i.Dep.Name)}", other);
                    break;
                case "pnpm":
                    Add($"{Cmd("pnpm")} update {Q(direct, At)}", direct);
                    Add($"{Cmd("pnpm")} update --depth Infinity {Q(other, i => i.Dep.Name)}", other);
                    break;
                case "yarn": Add($"{Cmd("yarn")} upgrade {Q(direct, At)}", direct); break;
                case "yarn-berry":
                    Add($"{Cmd("yarn")} up {Q(direct, At)}", direct);
                    Add($"{Cmd("yarn")} up -R {Q(other, i => i.Dep.Name)}", other);
                    break;
                case "bun": Add($"bun update {Q(direct, At)}", direct); break;
                case "poetry": Add($"poetry update {Q(all, i => i.Dep.Name)}", all); break;
                case "pipenv": Add($"pipenv update {Q(all, i => i.Dep.Name)}", all); break;
                case "uv": Add($"uv lock {string.Join(' ', all.Select(i => $"--upgrade-package '{i.Dep.Name}=={i.Target}'"))}; uv sync", all); break;
                case "cargo": foreach (var i in g) steps.Add(new(dir, $"cargo update -p '{i.Dep.Name}@{i.Dep.Version}' --precise '{i.Target}'", "", [i])); break;
                case "go": Add($"go get {Q(all, i => i.Dep.Name + "@v" + i.Target)}; go mod tidy", all); break;
                case "composer": Add($"composer update {Q(all, i => i.Dep.Name)} --with-dependencies", all); break;
                case "bundler": Add($"bundle update {Q(all, i => i.Dep.Name)} --conservative", all); break;
                case "pip" or "nuget" or "maven":
                    steps.Add(new(dir, "", file, g.ToList()));
                    if (tool == "nuget") steps.Add(new(dir, "dotnet restore", "", []));
                    if (tool == "pip" && Venv(root, dir) is { } python) steps.Add(new(dir, $"{python} -m pip install -r '{file[(file.LastIndexOf('/') + 1)..]}'", "", []));
                    break;
            }
        }
        return steps.DistinctBy(s => (s.Dir, s.Command, s.File)).ToList();
    }

    // only inside the project's own environment: never the Python of the PC
    static string? Venv(string root, string dir) => new[] { ".venv", "venv" }.SelectMany(v => new[] { (v, "Scripts", "python.exe"), (v, "bin", "python") })
        .Where(p => File.Exists(Path.Combine(root, dir, p.Item1, p.Item2, p.Item3))).Select(p => OperatingSystem.IsWindows() ? $@".\{p.Item1}\{p.Item2}\{p.Item3}" : $"./{p.Item1}/{p.Item2}/{p.Item3}").FirstOrDefault();

    /// <summary>The versions changed in a text file, everything else as it was.</summary>
    internal static string Edit(string text, string tool, IEnumerable<Item> items)
    {
        foreach (var i in items)
        {
            string name = i.Dep.Name, old = Regex.Escape(i.Dep.Version);
            if (tool == "pip")
                text = string.Join('\n', text.Split('\n').Select(line => Deps.Pinned.Match(line) is { Success: true } m && m.Groups["v"].Value == i.Dep.Version
                    && Regex.Replace(m.Groups["n"].Value.ToLowerInvariant(), "[-_.]+", "-") == name ? m.Groups["a"].Value + i.Target + line[m.Length..] : line));
            else if (tool == "nuget")
                text = Regex.Replace(text, $@"<(PackageReference|PackageVersion|GlobalPackageReference)\b[^>]*\b(Include|Update)\s*=\s*""\s*{Regex.Escape(name)}\s*""[^>]*?(/>|>.*?</\1\s*>)",
                    m => Regex.Replace(m.Value, $@"((?:\bVersion(?:Override)?\s*=\s*""|<Version>)\s*\[?){old}(?=\s*\]?\s*(""|</Version>))", x => x.Groups[1].Value + i.Target), RegexOptions.Singleline);
            else if (tool == "maven")
            {
                var id = name.Split(':');
                var property = "";
                text = Regex.Replace(text, @"<dependency>.*?</dependency>", m =>
                {
                    if (!Regex.IsMatch(m.Value, $@"<groupId>\s*{Regex.Escape(id[0])}\s*</groupId>") || !Regex.IsMatch(m.Value, $@"<artifactId>\s*{Regex.Escape(id[1])}\s*</artifactId>")) return m.Value;
                    if (Regex.Match(m.Value, @"<version>\s*\$\{([\w.-]+)\}\s*</version>") is { Success: true } p) property = p.Groups[1].Value;
                    return Regex.Replace(m.Value, $@"(<version>\s*){old}(?=\s*</version>)", x => x.Groups[1].Value + i.Target);
                }, RegexOptions.Singleline);
                if (property != "") text = Regex.Replace(text, $@"(<{Regex.Escape(property)}>\s*){old}(?=\s*</{Regex.Escape(property)}>)", x => x.Groups[1].Value + i.Target);
            }
        }
        return text;
    }

    // everything an update may write, to put it back
    static readonly Regex Written = new(@"^(package(-lock)?\.json|npm-shrinkwrap\.json|yarn\.lock|pnpm-lock\.yaml|pnpm-workspace\.yaml|bun\.lock|requirements[\w.-]*\.txt|pyproject\.toml|poetry\.lock|uv\.lock|Pipfile(\.lock)?|Cargo\.(toml|lock)|go\.(mod|sum)|composer\.(json|lock)|Gemfile(\.lock)?|pom\.xml|packages\.lock\.json|Directory\.(Packages|Build)\.props|.*\.(cs|fs|vb)proj)$", RegexOptions.IgnoreCase);

    public static Dictionary<string, byte[]> Snapshot(string root, IEnumerable<string> files) =>
        files.Where(f => Written.IsMatch(f[(f.LastIndexOf('/') + 1)..])).Select(f => Path.Combine(root, f)).Where(File.Exists).ToDictionary(p => p, File.ReadAllBytes);

    /// <summary>Puts the installed packages back in line with the files, after they were restored.</summary>
    public static List<Step> Reinstall(IEnumerable<Step> done, IEnumerable<Item> items)
    {
        var tools = items.ToDictionary(i => i, i => i.Dep.Tool);
        return done.Where(s => s.Command != "").Select(s => (s.Dir, Command: (s.Items.Count > 0 ? s.Items[0].Dep.Tool : "") switch
        {
            "npm" => Cmd("npm") + " ci", "pnpm" => Cmd("pnpm") + " install --frozen-lockfile", "yarn" => Cmd("yarn") + " install --frozen-lockfile", "yarn-berry" => Cmd("yarn") + " install --immutable",
            "bun" => "bun install --frozen-lockfile", "poetry" => "poetry install", "pipenv" => "pipenv sync", "uv" => "uv sync --frozen", "composer" => "composer install", "bundler" => "bundle install",
            "cargo" or "go" => "",
            _ => s.Command,     // dotnet restore, pip install: the same
        })).Where(s => s.Command != "").Distinct().Select(s => new Step(s.Dir, s.Command, "", [])).ToList();
    }
}
