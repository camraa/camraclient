using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;

namespace CamraClient.Tests;

/// <summary>A whole turn of the agent, with a fake API and real tools.</summary>
static class FakeModel
{
    static Settings St => Store.Instance.Settings;

    sealed class Host : IAgentHost
    {
        public readonly ConcurrentQueue<JsonNode> Approvals = new();
        public void Emit(string ev, JsonNode? data) { if (ev == "tool.approval") Approvals.Enqueue(data!); }
        public void SyncSoon() { }
    }

    /// <summary>Plays the model: each answer is a list of (tool, args), empty = "Fini.".</summary>
    public static async Task<(Session S, List<string> Approvals, int Calls)> Play(string dir, Queue<(string, JsonObject)[]> answers, Func<string, string>? approve = null, string message = "Corrige add", List<McpServerConfig>? servers = null, Action<JsonObject>? request = null)
    {
        var probe = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        using var http = new HttpListener();
        http.Prefixes.Add($"http://127.0.0.1:{port}/");
        http.Start();
        var calls = 0;
        _ = Task.Run(async () =>
        {
            while (true)
            {
                HttpListenerContext c;
                try { c = await http.GetContextAsync(); } catch { return; }
                if (!c.Request.Url!.AbsolutePath.EndsWith("/chat/completions")) { c.Response.StatusCode = 404; c.Response.Close(); continue; }
                calls++;
                if (request != null) { using var r = new StreamReader(c.Request.InputStream, Encoding.UTF8); request(JsonNode.Parse(await r.ReadToEndAsync())!.AsObject()); }
                var next = answers.Count > 0 ? answers.Dequeue() : [];
                var delta = new JsonObject { ["role"] = "assistant", ["content"] = next.Length == 0 ? "Fini." : "" };
                if (next.Length > 0) delta["tool_calls"] = new JsonArray(next.Select((x, i) => (JsonNode)new JsonObject
                {
                    ["index"] = i, ["id"] = $"c{calls}_{i}", ["type"] = "function",
                    ["function"] = new JsonObject { ["name"] = x.Item1, ["arguments"] = x.Item2.ToJsonString() },
                }).ToArray());
                var line = new JsonObject { ["choices"] = new JsonArray(new JsonObject { ["index"] = 0, ["delta"] = delta }) };
                c.Response.ContentType = "text/event-stream";
                c.Response.OutputStream.Write(Encoding.UTF8.GetBytes($"data: {line.ToJsonString()}\n\ndata: [DONE]\n\n"));
                c.Response.Close();
            }
        });
        var (oldUrl, oldKey) = (Environment.GetEnvironmentVariable("CAMRA_BASE_URL"), Environment.GetEnvironmentVariable("CAMRA_API_KEY"));
        var (web, mcp) = (St.WebTools, St.McpServers);
        var site = St.SiteUrl;
        Environment.SetEnvironmentVariable("CAMRA_BASE_URL", $"http://127.0.0.1:{port}/v1");
        Environment.SetEnvironmentVariable("CAMRA_API_KEY", "test");
        St.SiteUrl = $"http://127.0.0.1:{port}";
        St.McpServers = servers ?? new();
        try
        {
            var host = new Host();
            var agent = new Agent(host);
            var s = Store.Instance.CreateSession(dir);
            s.Mode = "agent";
            var asked = new List<string>();
            agent.Send(s, message, null);
            for (var i = 0; agent.IsRunning(s.Id); i++)
            {
                if (i > 6000) throw new TimeoutException("tour trop long");
                while (host.Approvals.TryDequeue(out var d))
                {
                    var name = d["name"]!.ToString();
                    asked.Add(name);
                    agent.Approve(s.Id, d["callId"]!.ToString(), approve?.Invoke(name) ?? "allow");
                }
                await Task.Delay(20);
            }
            Assert.Null(s.Messages.OfType<JsonObject>().FirstOrDefault(m => m["error"] != null)?["error"]?.ToString());
            return (s, asked, calls);
        }
        finally
        {
            Environment.SetEnvironmentVariable("CAMRA_BASE_URL", oldUrl);
            Environment.SetEnvironmentVariable("CAMRA_API_KEY", oldKey);
            St.SiteUrl = site;
            St.McpServers = mcp;
            http.Stop();
        }
    }
}
