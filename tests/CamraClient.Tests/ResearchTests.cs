using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;

namespace CamraClient.Tests;

/// <summary>Deep research (Research.cs). Same cases as camra-api, test/research.test.js: the two must stay alike.</summary>
[Collection("settings")]
public sealed class ResearchTests
{
    static Research.Result Hit(string site, int n) => new($"Page {n} de {site}", $"https://{site}/{n}", "extrait " + n);
    static string Page(string url) => $"Présentation de {url}\n\n" + string.Concat(Enumerable.Repeat("Le prix du vélo électrique baisse en 2026. ", 20));
    const string Plan = "Voici :\n```json\n{\"demande\":\"Prix des vélos électriques\",\"angles\":[\"prix\",\"autonomie\"],\"recherches\":[\"prix vélo\",\"autonomie vélo\",\"electric bike price\"]}\n```";
    const string More = "{\"recherches\":[\"batterie vélo\"]}";

    sealed class Play
    {
        public readonly List<JsonArray> Calls = [];
        public readonly ConcurrentQueue<(string Tool, string Text)> Steps = new();
        public List<Research.Source> Sources = [];
        public string Text = "";

        public async Task Go(string depth, object[] answers, Func<string, Task<List<Research.Result>>>? search = null, Func<string, Task<string>>? page = null, JsonNode? content = null, CancellationToken ct = default)
        {
            var left = new Queue<object>(answers);
            var n = 0;
            await Research.Run(depth, content ?? "Combien coûte un vélo ?", "Combien coûte un vélo ?", "", "", new(
                (messages, onText) =>
                {
                    Calls.Add(messages);
                    if (left.Dequeue() is not string a) throw new ApiException(429, "solde");
                    onText?.Invoke(a);
                    return Task.FromResult(a);
                },
                search ?? (_ => { var k = ++n; return Task.FromResult(Enumerable.Range(0, 8).Select(i => Hit($"site{k}-{i}.fr", i)).ToList()); }),
                page ?? (u => Task.FromResult(Page(u))),
                (tool, text) => Steps.Enqueue((tool, text)), s => Sources = s, t => Text += t, Pause: 0), ct);
        }
        public string Sent(int call) => Calls[call][1]!["content"]!.ToString();
    }

    [Theory]
    [InlineData("standard", 2, 10, 3)]
    [InlineData("deep", 3, 20, 4)]
    public async Task The_number_of_paid_calls_never_depends_on_the_pages(string depth, int calls, int pages, int searches)
    {
        var x = new Play();
        await x.Go(depth, depth == "deep" ? [Plan, More, "Il baisse [2]."] : [Plan, "Il baisse [2]."]);
        Assert.Equal(calls, x.Calls.Count);
        Assert.Equal(pages, x.Sources.Count);
        Assert.Equal(pages, x.Steps.Count(s => s.Tool == "web_fetch"));
        Assert.Equal(searches, x.Steps.Count(s => s.Tool == "web_search"));
        Assert.Contains("[1] Page 0 de site", x.Sent(calls - 1));
        Assert.EndsWith("Combien coûte un vélo ?", x.Sent(calls - 1));
        Assert.Equal("Il baisse [2].", x.Text);
    }

    [Fact]
    public async Task Nothing_is_paid_when_the_search_engine_does_not_answer()
    {
        var x = new Play();
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => x.Go("standard", [Plan], search: _ => throw new HttpRequestException("202")));
        Assert.Equal(Research.NoResult, ex.Message);
        Assert.Empty(x.Calls);
        await Assert.ThrowsAsync<InvalidOperationException>(() => x.Go("standard", [Plan], search: _ => Task.FromResult(new List<Research.Result>())));
        Assert.Single(x.Calls);
    }

    [Fact]
    public async Task An_empty_balance_stops_the_research()
    {
        var x = new Play();
        await Assert.ThrowsAsync<ApiException>(() => x.Go("deep", [Plan, 429]));
        Assert.Equal(2, x.Calls.Count);
    }

    [Fact]
    public async Task Pages_that_cannot_be_read_are_replaced()
    {
        var tries = 0;
        var x = new Play();
        await x.Go("standard", [Plan, "Rapport"], page: u => Interlocked.Increment(ref tries) % 2 == 0 ? Task.FromResult(Page(u)) : Task.FromResult(""));
        Assert.Equal(10, x.Sources.Count);
        var none = new Play();
        await none.Go("standard", [Plan, "Rapport"], page: _ => throw new HttpRequestException("500"));
        Assert.Equal(10, none.Sources.Count);
        Assert.Contains("seulement les extraits", none.Sent(1));
    }

    [Fact]
    public async Task Stop_ends_it_at_once_and_a_photo_is_kept()
    {
        using var cts = new CancellationTokenSource();
        var x = new Play();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => x.Go("standard", [Plan, "Rapport"], page: _ => { cts.Cancel(); throw new OperationCanceledException(); }, ct: cts.Token));
        Assert.Single(x.Calls);
        var image = new JsonObject { ["type"] = "image_url", ["image_url"] = new JsonObject { ["url"] = "data:image/png;base64,AA==" } };
        var y = new Play();
        await y.Go("standard", [Plan, "Rapport"], content: new JsonArray(new JsonObject { ["type"] = "text", ["text"] = "Combien ?" }, image));
        Assert.All(y.Calls, c => Assert.Equal("image_url", ((JsonArray)c[1]!["content"]!)[^1]!["type"]!.ToString()));
    }

    [Fact]
    public void Two_pages_per_site_and_no_social_network()
    {
        List<List<Research.Result>> lists = [[Hit("a.fr", 1), Hit("a.fr", 2), Hit("a.fr", 3)], [Hit("www.a.fr", 1), Hit("b.fr", 1), Hit("m.youtube.com", 1), Hit("x.com", 1), Hit("netflix.com", 1)]];
        Assert.Equal(["https://a.fr/1", "https://a.fr/2", "https://b.fr/1", "https://netflix.com/1"], Research.Choose(lists, new(), new()).Select(r => r.Url));
    }

    [Fact]
    public void Passages_keep_what_speaks_of_the_subject()
    {
        var page = string.Join("\n\n", Enumerable.Range(0, 60).Select(i => i == 40 ? "La batterie du vélo dure huit ans." : $"Paragraphe {i} sans rapport, " + new string('x', 200)));
        var kept = Research.Passages(page, Research.Words("batterie vélo"), 1000);
        Assert.Contains("huit ans", kept);
        Assert.Contains("[…]", kept);
        Assert.True(kept.Length < 1100);
    }

    [Fact]
    public void Only_the_sources_are_links()
    {
        List<Research.Source> sources = [new("A", "https://a.fr/1"), new("B [x]", "https://b.fr/(2)")];
        var r = Research.Finish("Un fait [2]. Un autre [1, 2][9]. Va sur https://evil.test/x ou [ici](https://evil.test/y). `t[1]`", sources);
        Assert.StartsWith("Un fait [(1)](https://b.fr/%282%29). Un autre [(2)](https://a.fr/1) [(1)](https://b.fr/%282%29). Va sur `https://evil.test/x` ou ici. `t[1]`", r);
        Assert.EndsWith("## Sources\n\n1. [B x](https://b.fr/%282%29) · b.fr\n2. [A](https://a.fr/1) · a.fr", r);
    }

    [Theory]
    [InlineData("93.184.216.34", true)]
    [InlineData("2606:4700::1111", true)]
    [InlineData("127.0.0.1", false)]
    [InlineData("192.168.1.1", false)]
    [InlineData("172.20.0.1", false)]
    [InlineData("169.254.169.254", false)]
    [InlineData("::1", false)]
    [InlineData("fd00::1", false)]
    [InlineData("::ffff:10.0.0.1", false)]
    public void A_page_never_leads_to_the_local_network(string ip, bool ok) => Assert.Equal(ok, Research.IsPublic(IPAddress.Parse(ip)));

    [Fact]
    public void The_estimate_is_the_one_of_the_site()
    {
        var e = Research.Estimate("camra-arion", 0);
        Assert.Equal(2, e["standard"]!["calls"]!.GetValue<int>());
        Assert.InRange(e["standard"]!["tokens"]!.GetValue<double>() * 3.5, 430_000, 450_000);
        Assert.InRange(e["deep"]!["tokens"]!.GetValue<double>() * 3.5, 680_000, 700_000);
    }

    sealed class Host : IAgentHost
    {
        public readonly ConcurrentQueue<string> Events = new();
        public void Emit(string ev, JsonNode? data) => Events.Enqueue(ev);
        public void SyncSoon() { }
    }

    /// <summary>The whole turn, with a fake model, search engine and pages over HTTP.</summary>
    [Fact]
    public async Task The_report_is_one_message_with_its_steps_and_its_usage()
    {
        var probe = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        var root = $"http://127.0.0.1:{port}";
        using var http = new HttpListener();
        http.Prefixes.Add(root + "/");
        http.Start();
        var calls = 0;
        var searched = new ConcurrentQueue<string>();
        _ = Task.Run(async () =>
        {
            while (true)
            {
                HttpListenerContext c;
                try { c = await http.GetContextAsync(); } catch { return; }
                var path = c.Request.Url!.AbsolutePath;
                var (type, body) = ("text/html", "");
                if (path.EndsWith("/chat/completions"))
                {
                    var text = ++calls == 1 ? Plan : "# Vélos\n\nIl baisse [1].";
                    type = "text/event-stream";
                    body = $"data: {new JsonObject { ["choices"] = new JsonArray(new JsonObject { ["index"] = 0, ["delta"] = new JsonObject { ["content"] = text } }) }.ToJsonString()}\n\n"
                        + "data: {\"choices\":[],\"usage\":{\"prompt_tokens\":100,\"completion_tokens\":10}}\n\ndata: [DONE]\n\n";
                }
                else if (path == "/search")
                {
                    searched.Enqueue(Uri.UnescapeDataString(c.Request.Url.Query[3..]));
                    body = $"<a class=\"result__a\" href=\"{root}/page\">Prix des vélos</a><a class=\"result__snippet\">Un extrait</a>";
                }
                else if (path == "/page") body = "<title>Prix</title><p>" + Page("x") + "</p>";
                else c.Response.StatusCode = 404;
                c.Response.ContentType = type + "; charset=utf-8";
                c.Response.OutputStream.Write(Encoding.UTF8.GetBytes(body));
                c.Response.Close();
            }
        });
        var St = Store.Instance.Settings;
        string[] names = ["CAMRA_BASE_URL", "CAMRA_API_KEY", "CAMRA_SEARCH_URL"];
        var old = names.Select(Environment.GetEnvironmentVariable).ToArray();
        var (site, web) = (St.SiteUrl, St.WebTools);
        Environment.SetEnvironmentVariable(names[0], root + "/v1");
        Environment.SetEnvironmentVariable(names[1], "test");
        Environment.SetEnvironmentVariable(names[2], root + "/search");
        St.SiteUrl = root;
        try
        {
            var host = new Host();
            var agent = new Agent(host);
            var s = Store.Instance.CreateSession(TestSetup.DataDir);
            St.WebTools = false;
            Assert.Throws<InvalidOperationException>(() => agent.Send(s, "Prix ?", null, research: "standard"));
            St.WebTools = true;
            Assert.Throws<ArgumentException>(() => agent.Send(s, "Prix ?", null, research: "x"));
            Assert.Empty(s.Messages);
            agent.Send(s, "Prix ?\n\nFichier joint : prive.txt\n```\nsecret\n```", null, research: "standard");
            for (var i = 0; agent.IsRunning(s.Id); i++) { Assert.True(i < 1000, "tour trop long"); await Task.Delay(20); }
            Assert.Equal(2, s.Messages.Count);
            var m = s.Messages[1]!;
            Assert.Null(m["error"]?.ToString());
            Assert.Equal(2, calls);
            Assert.StartsWith($"# Vélos\n\nIl baisse [(1)]({root}/page).", m["content"]!.ToString());
            Assert.Contains("## Sources", m["content"]!.ToString());
            Assert.Equal(200, m["usage"]!["prompt"]!.GetValue<long>());
            Assert.Equal(200, s.PromptTokens);
            Assert.Equal("research_plan", m["steps"]![0]!["tool"]!.ToString());
            Assert.Contains("research.step", host.Events);
            Assert.Equal("Prix ?", searched.First());
            Assert.DoesNotContain(searched, q => q.Contains("secret") || q.Contains("prive"));
        }
        finally
        {
            for (var i = 0; i < names.Length; i++) Environment.SetEnvironmentVariable(names[i], old[i]);
            (St.SiteUrl, St.WebTools) = (site, web);
            http.Close(); // not Stop: disposing a stopped listener binds its port again, which another test may have taken
        }
    }
}
