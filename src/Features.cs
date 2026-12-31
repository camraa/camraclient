using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace CamraClient;

/// <summary>v0.3 features: usage stats, git, worktrees (parallel agents), project rules, web tools, dictation, preview.</summary>
public static class Features
{
    // ------------------------------------------------------------------ usage stats
    /// <summary>One row per (local day, model, session) with token counts, from the local conversation history.</summary>
    public static JsonObject Stats()
    {
        var rows = new Dictionary<(string day, string model, string sid), (long p, long c, int n)>();
        var titles = new JsonObject();
        foreach (var sum in Store.Instance.ListSessions())
        {
            var s = Store.Instance.Peek(sum["id"]!.ToString()); // not kept in memory
            if (s == null) continue;
            titles[s.Id] = s.Title;
            JsonNode[] msgs;
            lock (s) msgs = s.Messages.Where(m => m != null).Select(m => m!).ToArray();
            foreach (var m in msgs)
            {
                if (m["role"]?.ToString() is not ("assistant" or "tool") || m["usage"] is not JsonObject u) continue;
                var ts = m["ts"]?.GetValue<long>() ?? s.UpdatedAt;
                var day = DateTimeOffset.FromUnixTimeMilliseconds(ts).LocalDateTime.ToString("yyyy-MM-dd");
                var model = m["model"]?.ToString() ?? s.Model;
                var key = (day, model, s.Id);
                rows.TryGetValue(key, out var v);
                rows[key] = (v.p + (u["prompt"]?.GetValue<long>() ?? 0), v.c + (u["completion"]?.GetValue<long>() ?? 0), v.n + 1);
            }
        }
        var arr = new JsonArray();
        foreach (var kv in rows.OrderBy(k => k.Key.day))
            arr.Add(new JsonObject
            {
                ["day"] = kv.Key.day, ["model"] = kv.Key.model, ["session"] = kv.Key.sid,
                ["prompt"] = kv.Value.p, ["completion"] = kv.Value.c, ["calls"] = kv.Value.n,
            });
        return new JsonObject { ["rows"] = arr, ["titles"] = titles };
    }

    // ------------------------------------------------------------------ git
    public static Task<(int code, string output)> Git(string cwd, params string[] args) => Git(cwd, TimeSpan.FromSeconds(90), args);

    public static async Task<(int code, string output)> Git(string cwd, TimeSpan max, params string[] args)
    {
        var (code, output) = await Exec("git", cwd, max, args);
        return code != NotFound ? (code, output) : (-1, (OperatingSystem.IsWindows() ? "git introuvable : installe Git pour Windows (https://git-scm.com). " : "git introuvable : installe Git (https://git-scm.com). ") + output);
    }

    const int NotFound = int.MinValue;

    /// <summary>Runs git or gh without a window and without ever waiting for an answer typed in a console.</summary>
    public static async Task<(int code, string output)> Exec(string exe, string cwd, TimeSpan max, params string[] args)
    {
        var psi = new ProcessStartInfo(exe)
        {
            WorkingDirectory = cwd,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        psi.Environment["GIT_TERMINAL_PROMPT"] = "0";
        psi.Environment["GIT_EDITOR"] = "true";
        psi.Environment["GH_PROMPT_DISABLED"] = "1";
        Process p;
        try { p = Process.Start(psi)!; }
        catch (Exception ex) { return (NotFound, ex.Message); }
        using (p)
        {
            StringBuilder o = new(), e = new();
            var read = Task.WhenAll(Pump(p.StandardOutput, o), Pump(p.StandardError, e));
            using var cts = new CancellationTokenSource(max);
            try { await p.WaitForExitAsync(cts.Token); }
            catch (OperationCanceledException) { try { p.Kill(true); } catch { } return (-1, exe + " : délai dépassé."); }
            // a hook may leave a program running that keeps the output open: what is there is enough
            try { await read.WaitAsync(TimeSpan.FromSeconds(5)); } catch (TimeoutException) { }
            lock (o) lock (e) return (p.ExitCode, o.ToString() + e);
        }
    }

    static async Task Pump(StreamReader from, StringBuilder to)
    {
        var buf = new char[8192];
        try { for (int n; (n = await from.ReadAsync(buf)) > 0;) lock (to) to.Append(buf, 0, n); }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException) { } // closed with the process
    }

    static void RequireDir(string cwd)
    {
        if (string.IsNullOrEmpty(cwd) || !Directory.Exists(cwd)) throw new Exception("Choisis d'abord un dossier de projet.");
    }

    public static async Task<JsonObject> GitStatus(string cwd)
    {
        RequireDir(cwd);
        var (code, outp) = await Git(cwd, "-c", "core.quotepath=off", "status", "--porcelain=v1", "-b", "-uall");
        if (code != 0) return new JsonObject { ["repo"] = false, ["error"] = outp.Trim() };
        var files = new JsonArray();
        string branch = "", tracking = "";
        foreach (var line in outp.Split('\n'))
        {
            var l = line.TrimEnd('\r');
            if (l.StartsWith("## ")) { var b = l[3..]; var i = b.IndexOf("..."); branch = i >= 0 ? b[..i] : b; tracking = i >= 0 ? b[(i + 3)..] : ""; continue; }
            if (l.Length < 4) continue;
            files.Add(new JsonObject { ["xy"] = l[..2], ["path"] = l[3..].Trim('"') });
        }
        var (_, root) = await Git(cwd, "rev-parse", "--show-toplevel");
        var (_, log) = await Git(cwd, "log", "-8", "--pretty=format:%h\u001f%s\u001f%cr");
        var commits = new JsonArray();
        foreach (var l in log.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var f = l.Split('\u001f');
            if (f.Length == 3) commits.Add(new JsonObject { ["hash"] = f[0], ["subject"] = f[1], ["when"] = f[2].Trim() });
        }
        return new JsonObject { ["repo"] = true, ["branch"] = branch, ["tracking"] = tracking, ["root"] = root.Trim().Replace('/', Path.DirectorySeparatorChar), ["files"] = files, ["commits"] = commits };
    }

    /// <param name="from">Compare with this commit instead of the last one.</param>
    /// <param name="skip">New files to leave out.</param>
    public static async Task<string> GitDiff(string cwd, string? path, string? from = null, List<string>? skip = null)
    {
        RequireDir(cwd);
        var args = new List<string> { "diff", from ?? "HEAD", "--no-color", "--no-ext-diff" };
        if (!string.IsNullOrEmpty(path)) { args.Add("--"); args.Add(path); }
        var (code, d) = await Git(cwd, args.ToArray());
        if (code != 0)
        {
            // repository without commits yet
            args[1] = "--cached";
            (code, d) = await Git(cwd, args.ToArray());
        }
        // untracked files are shown as new files
        var (_, untracked) = await Git(cwd, "-c", "core.quotepath=off", "ls-files", "--others", "--exclude-standard");
        var sb = new StringBuilder(d);
        foreach (var f in untracked.Split('\n', StringSplitOptions.RemoveEmptyEntries).Take(50))
        {
            if (!string.IsNullOrEmpty(path) && !f.Trim().Equals(path, StringComparison.OrdinalIgnoreCase)) continue;
            if (skip != null && skip.Contains(f.Trim())) continue;
            var full = Path.Combine(cwd, f.Trim());
            try
            {
                if ((File.GetAttributes(full) & FileAttributes.ReparsePoint) != 0) continue; // a link could show a file from anywhere
                if (new FileInfo(full).Length > 200_000) { sb.Append($"diff --git a/{f} b/{f}\nnew file (trop gros pour être affiché)\n"); continue; }
                sb.Append($"diff --git a/{f.Trim()} b/{f.Trim()}\nnew file\n--- /dev/null\n+++ b/{f.Trim()}\n");
                foreach (var line in TextFile.Lines(TextFile.Read(full).Text)) sb.Append('+').Append(line).Append('\n');
            }
            catch { }
        }
        var s = sb.ToString();
        return s.Length > 400_000 ? s[..400_000] + "\n… (diff tronqué)" : s;
    }

    public static async Task<string> GitCommit(string cwd, string message)
    {
        RequireDir(cwd);
        if (string.IsNullOrWhiteSpace(message)) throw new Exception("Message de commit vide.");
        var kept = await GitPublish.Stage(cwd);
        var (c2, o2) = await Git(cwd, "commit", "-m", message.Trim());
        if (c2 != 0) throw new Exception((o2.Contains("nothing to commit") || o2.Contains("nothing added to commit") ? L.T("Rien à committer.") : o2.Trim()) + GitPublish.LeftOut(kept));
        return o2.Trim() + GitPublish.LeftOut(kept);
    }

    public static async Task<string> GitBranch(string cwd, string name, bool create)
    {
        RequireDir(cwd);
        var (c, o) = create ? await Git(cwd, "switch", "-c", name) : await Git(cwd, "switch", name);
        if (c != 0) throw new Exception(o.Trim());
        return o.Trim();
    }

    public static async Task<JsonArray> GitBranches(string cwd)
    {
        RequireDir(cwd);
        var (_, o) = await Git(cwd, "branch", "--format=%(refname:short)");
        return new JsonArray(o.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(b => (JsonNode)b.Trim()).ToArray());
    }

    public static async Task<string> CommitMessage(string cwd, string model)
    {
        var (_, root) = await Git(cwd, "rev-parse", "--show-toplevel");
        if (Directory.Exists(root.Trim())) cwd = root.Trim(); // the commit takes the whole repository
        var diff = await GitDiff(cwd, null, null, await GitPublish.Secrets(cwd)); // a new .env never goes to the model
        if (diff.Trim() == "") throw new Exception("Aucune modification à décrire.");
        if (diff.Length > 30000) diff = diff[..30000] + "\n… (tronqué)";
        return await ApiClient.Complete(model,
            "Tu écris des messages de commit git. Réponds uniquement avec le message, sans bloc de code ni guillemets : " +
            "une première ligne au format conventionnel (feat:, fix:, refactor:, docs:, chore:…) de 72 caractères maximum, " +
            "puis une ligne vide et 1 à 4 puces qui expliquent le pourquoi. Écris dans la langue des commentaires du code, sinon en français.",
            "Diff :\n" + diff, CancellationToken.None);
    }

    // ------------------------------------------------------------------ worktrees (parallel agents)
    public static async Task<JsonObject> WorktreeCreate(string cwd, string name)
    {
        RequireDir(cwd);
        var (c, root) = await Git(cwd, "rev-parse", "--show-toplevel");
        if (c != 0) throw new Exception("Ce dossier n'est pas un dépôt git. Initialise-le (git init + un premier commit) pour lancer des agents en parallèle.");
        root = root.Trim().Replace('/', Path.DirectorySeparatorChar);
        var (ch, head) = await Git(root, "rev-parse", "--verify", "HEAD");
        if (ch != 0) throw new Exception("Le dépôt n'a encore aucun commit. Fais un premier commit avant de lancer des agents en parallèle.");
        var safe = Regex.Replace(name.ToLowerInvariant(), "[^a-z0-9-]+", "-").Trim('-');
        if (safe == "") safe = "agent";
        var stamp = DateTime.Now.ToString("MMdd-HHmmss");
        var branch = $"camra/{safe}-{stamp}";
        var parent = Path.GetDirectoryName(root)!;
        if (Path.GetFileName(parent) != ".camra-worktrees") parent = Path.Combine(parent, ".camra-worktrees"); // a copy of a copy (Swarm.cs) goes next to it
        var dir = Path.Combine(parent, Path.GetFileName(root) + "-" + safe + "-" + stamp);
        Directory.CreateDirectory(Path.GetDirectoryName(dir)!);
        var (cw, ow) = await Git(root, "worktree", "add", "-b", branch, dir, "HEAD");
        if (cw != 0) throw new Exception(ow.Trim());
        // carry over uncommitted work? no: each agent starts from the last commit, which keeps results comparable.
        return new JsonObject { ["path"] = dir, ["branch"] = branch, ["root"] = root, ["base"] = head.Trim() };
    }

    /// <summary>Commits the worktree's changes and merges its branch into the original repository's current branch.</summary>
    /// <returns>What to say about the new files that look like secrets: put in the project, but not in git. "" = none.</returns>
    public static async Task<string> WorktreeKeep(Session s)
    {
        if (s.Worktree == "") throw new Exception("Cette conversation n'utilise pas de copie de travail.");
        foreach (var dir in new[] { s.Worktree, s.WorktreeRoot })
            if (!Directory.Exists(dir)) throw new Exception("Dossier introuvable : " + dir);
        var secrets = new List<string>();
        var (_, st) = await Git(s.Worktree, "status", "--porcelain");
        if (st.Trim() != "")
        {
            secrets = await GitPublish.Stage(s.Worktree);
            var (cc, oc) = await Git(s.Worktree, "commit", "-m", "CAMRA : " + s.Title);
            // only secrets: nothing to commit, and that is fine
            if (cc != 0 && (secrets.Count == 0 || (await Git(s.Worktree, "status", "--porcelain", "--untracked-files=no")).output.Trim() != "")) throw new Exception(oc.Trim());
        }
        var (cs, ost) = await Git(s.WorktreeRoot, "status", "--porcelain", "--untracked-files=no");
        if (cs == 0 && ost.Trim() != "") throw new Exception("Le projet d'origine a des modifications non committées. Committe-les ou mets-les de côté avant de fusionner.");
        var (cm, om) = await Git(s.WorktreeRoot, "merge", "--no-ff", "-m", $"Fusion de {s.WorktreeBranch} ({s.Title})", s.WorktreeBranch);
        if (cm != 0)
        {
            var (_, both) = await Git(s.WorktreeRoot, "ls-files", "--unmerged");
            await Git(s.WorktreeRoot, "merge", "--abort");
            throw new Exception((both.Trim() != "" ? "Conflit pendant la fusion, rien n'a été modifié. Détail : " : "Fusion impossible, rien n'a été modifié. Détail : ") + om.Trim());
        }
        // the copy is deleted after this: the project gets these files too, outside git
        foreach (var f in secrets) CopyBeside(Path.Combine(s.Worktree, f), Path.Combine(s.WorktreeRoot, f));
        return GitPublish.LeftOut(secrets).Trim();
    }

    /// <summary>Never over another file: .agent, .agent2… is added to the name (GitPublish.LooksSecret knows them).</summary>
    static void CopyBeside(string from, string to)
    {
        if ((File.GetAttributes(from) & FileAttributes.ReparsePoint) != 0) return; // a link could point anywhere
        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        var name = to;
        for (var i = 1; File.Exists(name); i++)
        {
            if (File.ReadAllBytes(name).AsSpan().SequenceEqual(File.ReadAllBytes(from))) return;
            name = to + ".agent" + (i == 1 ? "" : i);
        }
        File.Copy(from, name);
    }

    public static async Task WorktreeRemove(Session s, bool deleteBranch)
    {
        if (s.Worktree == "") return;
        var (c, o) = await Git(s.WorktreeRoot, "worktree", "remove", "--force", s.Worktree);
        if (c != 0 && Directory.Exists(s.Worktree)) throw new Exception(o.Trim());
        await Git(s.WorktreeRoot, "worktree", "prune");
        if (deleteBranch) await Git(s.WorktreeRoot, "branch", "-D", s.WorktreeBranch);
    }

    // ------------------------------------------------------------------ project rules (CAMRA.md)
    public static readonly string[] RuleFiles = ["CAMRA.md", "AGENTS.md", "CLAUDE.md"];

    public static (string path, string text)? Rules(string cwd)
    {
        if (string.IsNullOrEmpty(cwd) || !Directory.Exists(cwd)) return null;
        foreach (var f in RuleFiles)
        {
            var p = Path.Combine(cwd, f);
            if (!File.Exists(p)) continue;
            try
            {
                var t = File.ReadAllText(p);
                return (p, t.Length > 20000 ? t[..20000] + "\n… (tronqué)" : t);
            }
            catch { }
        }
        return null;
    }

    // ------------------------------------------------------------------ web tools
    static readonly HttpClient Web = new(new SocketsHttpHandler { ConnectCallback = Net.Connect, AutomaticDecompression = DecompressionMethods.All, AllowAutoRedirect = true, MaxAutomaticRedirections = 5 })
    { Timeout = TimeSpan.FromSeconds(25) };

    // pages: redirects are followed by hand, on the same site only (the user allowed that one)
    static readonly HttpClient Pages = new(new SocketsHttpHandler { ConnectCallback = Net.Connect, AutomaticDecompression = DecompressionMethods.All, AllowAutoRedirect = false })
    { Timeout = TimeSpan.FromSeconds(25) };

    /// <summary>The site an address really goes to ("https://www.a.com/x" → "a.com"); "" when web_fetch would refuse the address.</summary>
    public static string Site(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || (u.Scheme != "http" && u.Scheme != "https")) return "";
        var host = u.IdnHost.ToLowerInvariant();
        if (host.StartsWith("www.")) host = host[4..];
        return u.IsDefaultPort ? host : host + ":" + u.Port;
    }

    internal static HttpRequestMessage WebReq(string url)
    {
        var r = new HttpRequestMessage(HttpMethod.Get, url);
        r.Headers.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) CamraClient/" + Bridge.Version);
        r.Headers.AcceptLanguage.ParseAdd("fr-FR,fr;q=0.9,en;q=0.8");
        return r;
    }

    public static async Task<List<Research.Result>> SearchResults(string query, CancellationToken ct)
    {
        var url = (Environment.GetEnvironmentVariable("CAMRA_SEARCH_URL") is { Length: > 0 } su ? su : "https://html.duckduckgo.com/html/") + "?q=" + Uri.EscapeDataString(query);
        using var res = await Web.SendAsync(WebReq(url), ct);
        var html = await res.Content.ReadAsStringAsync(ct);
        var list = new List<Research.Result>();
        foreach (Match m in Regex.Matches(html, "<a[^>]+class=\"result__a\"[^>]+href=\"([^\"]+)\"[^>]*>(.*?)</a>.*?class=\"result__snippet\"[^>]*>(.*?)</(?:a|div|td)>", RegexOptions.Singleline | RegexOptions.IgnoreCase))
        {
            var href = WebUtility.HtmlDecode(m.Groups[1].Value);
            var uddg = Regex.Match(href, "[?&]uddg=([^&]+)");
            if (uddg.Success) href = Uri.UnescapeDataString(uddg.Groups[1].Value);
            if (href.StartsWith("//")) href = "https:" + href;
            list.Add(new(Clean(m.Groups[2].Value), href, Clean(m.Groups[3].Value)));
            if (list.Count >= 8) break;
        }
        return list;
    }

    public static async Task<string> WebSearch(string query, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(query)) return "Erreur : requête vide.";
        var list = await SearchResults(query, ct);
        if (list.Count == 0) return $"Aucun résultat pour « {query} » (ou le moteur de recherche n'a pas répondu).";
        var sb = new StringBuilder($"Résultats pour « {query} » :\n\n");
        for (int i = 0; i < list.Count; i++)
            sb.Append(i + 1).Append(". ").Append(list[i].Title).Append("\n   ").Append(list[i].Url).Append("\n   ").Append(list[i].Snippet).Append("\n\n");
        return sb.Append("Utilise web_fetch pour lire une page.").ToString();
    }

    const int MaxPage = 5_000_000;
    internal static TimeSpan PageTimeout = TimeSpan.FromSeconds(30);

    /// <summary>A page, read within 30 seconds and 5 MB: a site that never ends must not block the agent.</summary>
    public static async Task<string> WebFetch(string url, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(PageTimeout);
        try { return await FetchPage(url, limit.Token); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return $"Erreur : la page n'a pas répondu en {PageTimeout.TotalSeconds:0} secondes."; }
    }

    static async Task<string> FetchPage(string url, CancellationToken ct)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || (u.Scheme != "http" && u.Scheme != "https"))
            return "Erreur : URL invalide (http ou https uniquement).";
        var res = await Pages.SendAsync(WebReq(u.AbsoluteUri), HttpCompletionOption.ResponseHeadersRead, ct);
        for (int hop = 0; hop < 5 && (int)res.StatusCode is 301 or 302 or 303 or 307 or 308 && res.Headers.Location is { } to; hop++)
        {
            res.Dispose();
            var next = new Uri(u, to);
            if (Site(next.AbsoluteUri) != Site(u.AbsoluteUri) || (u.Scheme == "https" && next.Scheme != "https"))
                return $"Cette page renvoie vers une autre adresse : {next.AbsoluteUri}\nPour la lire, appelle web_fetch avec cette adresse.";
            u = next;
            res = await Pages.SendAsync(WebReq(u.AbsoluteUri), HttpCompletionOption.ResponseHeadersRead, ct);
        }
        using var _ = res;
        var type = res.Content.Headers.ContentType?.MediaType ?? "";
        if (!type.Contains("html") && !type.Contains("text") && !type.Contains("json") && !type.Contains("xml") && type != "")
            return $"{(int)res.StatusCode} — contenu non textuel ({type}), non lu.";
        var body = await ReadStart(res.Content, ct);
        var text = PageText(body, type);
        if (text.Length > 25000) text = text[..25000] + "\n… (page tronquée)";
        return $"{u} ({(int)res.StatusCode})\n\n{text}";
    }

    /// <summary>The first 5 MB of an answer, as text.</summary>
    static async Task<string> ReadStart(HttpContent content, CancellationToken ct)
    {
        await using var from = await content.ReadAsStreamAsync(ct);
        using var kept = new MemoryStream();
        var block = new byte[81920];
        for (int n; kept.Length < MaxPage && (n = await from.ReadAsync(block, ct)) > 0;) kept.Write(block, 0, n);
        using var start = new ByteArrayContent(kept.ToArray());
        start.Headers.ContentType = content.Headers.ContentType; // its charset
        return await start.ReadAsStringAsync(ct);
    }

    /// <summary>The readable text of a page.</summary>
    internal static string PageText(string body, string type)
    {
        if (body.Length > 3_000_000) body = body[..3_000_000];
        if (type.Contains("html") || body.TrimStart().StartsWith("<"))
        {
            var title = Regex.Match(body, "<title[^>]*>(.*?)</title>", RegexOptions.Singleline | RegexOptions.IgnoreCase).Groups[1].Value;
            var b = Regex.Replace(body, "<(script|style|noscript|svg|head|nav|footer)[^>]*>.*?</\\1>", " ", RegexOptions.Singleline | RegexOptions.IgnoreCase);
            b = Regex.Replace(b, "<(br|/p|/div|/li|/h[1-6]|/tr|/section|/article)[^>]*>", "\n", RegexOptions.IgnoreCase);
            b = Regex.Replace(b, "<li[^>]*>", "\n• ", RegexOptions.IgnoreCase);
            b = Regex.Replace(b, "<h([1-6])[^>]*>", m => "\n" + new string('#', int.Parse(m.Groups[1].Value)) + " ", RegexOptions.IgnoreCase);
            var text = Clean(b, keepLines: true);
            return title != "" ? "# " + Clean(title) + "\n\n" + text : text;
        }
        return body;
    }

    static string Clean(string html, bool keepLines = false)
    {
        var t = Regex.Replace(html, "<[^>]+>", " ");
        t = WebUtility.HtmlDecode(t);
        if (!keepLines) return Regex.Replace(t, "\\s+", " ").Trim();
        t = Regex.Replace(t, "[ \\t\\u00a0]+", " ");
        t = Regex.Replace(t, " *\\n[ \\n]*\\n *", "\n\n");
        return t.Trim();
    }

    // ------------------------------------------------------------------ preview: find local dev servers
    public static async Task<JsonArray> DetectServers()
    {
        int[] ports = [3000, 3001, 5173, 5174, 4200, 8080, 8000, 8888, 5000, 4321, 1313, 8081, 5500, 9000];
        var found = new JsonArray();
        var tasks = ports.Select(async port =>
        {
            using var c = new TcpClient();
            try
            {
                var t = c.ConnectAsync(IPAddress.Loopback, port);
                if (await Task.WhenAny(t, Task.Delay(300)) == t && c.Connected) return port;
            }
            catch { }
            return 0;
        }).ToList();
        foreach (var p in await Task.WhenAll(tasks)) if (p > 0) found.Add($"http://localhost:{p}");
        return found;
    }

    // ------------------------------------------------------------------ dictation
    public static string Culture(string lang) => lang switch
    {
        "fr" => "fr-FR", "en" => "en-US", "es" => "es-ES", "de" => "de-DE", "pt" => "pt-BR", "it" => "it-IT", "zh" => "zh-CN", "ru" => "ru-RU",
        _ => lang.Contains('-') ? lang : "fr-FR"
    };

    /// <summary>
    /// Engines: auto (local Whisper, then Windows), local, windows. The partner API has no transcription endpoint.
    /// </summary>
    public static async Task<JsonObject> Transcribe(byte[] wav, string lang, Action<double>? download = null, string prompt = "", bool partial = false)
    {
        var st = Store.Instance.Settings;
        var engine = st.DictationEngine;
        var culture = Culture(lang);
        string? firstError = null;
        if (engine is not ("local" or "windows")) engine = "auto"; // "api" (before v0.11.1) is gone
        if (partial && engine is ("auto" or "local") && !LocalWhisper.IsInstalled(st.WhisperModel))
        {
            // live preview before the model is there: start the download in the background, the final pass waits for it
            _ = LocalWhisper.EnsureModel(st.WhisperModel, download, CancellationToken.None).ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
            return new JsonObject { ["text"] = "", ["engine"] = "local", ["pending"] = true };
        }
        if (engine is "auto" or "local")
        {
            try
            {
                var text = await LocalWhisper.Transcribe(wav, culture[..2], st.WhisperModel, download, CancellationToken.None, prompt, partial);
                return new JsonObject { ["text"] = text, ["engine"] = "local" };
            }
            catch (Exception ex) when (engine == "auto") { firstError = ex.Message; }
        }
#if WINDOWS
        try
        {
            var text = await Task.Run(() => WindowsSpeech(wav, culture));
            return new JsonObject { ["text"] = text, ["engine"] = "windows", ["localError"] = firstError };
        }
        catch (Exception ex)
        {
            throw new Exception(firstError != null ? $"Transcription impossible. Whisper : {firstError} — Windows : {ex.Message}" : ex.Message);
        }
#else
        throw new Exception("Transcription impossible. Whisper : " + (firstError ?? "moteur non choisi"));
#endif
    }

#if WINDOWS
    static string WindowsSpeech(byte[] wav, string culture)
    {
        var recs = System.Speech.Recognition.SpeechRecognitionEngine.InstalledRecognizers();
        var info = recs.FirstOrDefault(r => r.Culture.Name.Equals(culture, StringComparison.OrdinalIgnoreCase))
                   ?? recs.FirstOrDefault(r => r.Culture.TwoLetterISOLanguageName == culture[..2]);
        if (info == null)
            throw new Exception($"Aucune reconnaissance vocale Windows pour {culture}. Ajoute-la dans Paramètres > Heure et langue > Langue (option « Reconnaissance vocale »).");
        using var eng = new System.Speech.Recognition.SpeechRecognitionEngine(info);
        eng.LoadGrammar(new System.Speech.Recognition.DictationGrammar());
        using var ms = new MemoryStream(wav);
        eng.SetInputToWaveStream(ms);
        var sb = new StringBuilder();
        using var done = new ManualResetEventSlim();
        eng.SpeechRecognized += (_, e) => sb.Append(e.Result.Text).Append(' ');
        eng.RecognizeCompleted += (_, _) => done.Set();
        eng.RecognizeAsync(System.Speech.Recognition.RecognizeMode.Multiple);
        if (!done.Wait(TimeSpan.FromSeconds(120))) eng.RecognizeAsyncCancel();
        return sb.ToString().Trim();
    }
#endif
}
