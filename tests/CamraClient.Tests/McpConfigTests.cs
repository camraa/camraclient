using System.Text.Json.Nodes;

namespace CamraClient.Tests;

[Collection("settings")]
public class McpConfigTests
{
    [Fact]
    public void Parse_reads_local_and_remote_servers()
    {
        var list = McpConfig.Parse("""
        {
          // comments and trailing commas are tolerated
          "mcpServers": {
            "ghidra": { "command": "bunx", "args": ["ghidra-mcp"] },
            "web": { "url": "https://example.com/mcp", "headers": { "X-Key": "k" } },
            "empty": { },
            "db": { "command": "npx", "args": ["-y", "x"], "env": { "A": "1" }, },
          }
        }
        """);
        Assert.Equal(new[] { "ghidra", "web", "db" }, list.Select(s => s.Name));
        Assert.Equal("bunx", list[0].Command);
        Assert.Equal(new[] { "ghidra-mcp" }, list[0].Args);
        Assert.Equal("https://example.com/mcp", list[1].Url);
        Assert.Equal("k", list[1].Headers["X-Key"]);
        Assert.Equal("1", list[2].Env["A"]);
        Assert.Empty(McpConfig.Parse(""));
        Assert.ThrowsAny<System.Text.Json.JsonException>(() => McpConfig.Parse("{ not json"));
    }

    [Fact]
    public void File_and_app_stay_in_sync_and_the_switch_stays_in_the_app()
    {
        var settings = Store.Instance.Settings;
        settings.McpServers = new() { new McpServerConfig { Name = "old", Command = "npx", Args = { "a" }, Enabled = true } };
        if (File.Exists(McpConfig.FilePath)) File.Delete(McpConfig.FilePath);

        // 1. missing file: written from the app's servers, without any enabled field
        McpConfig.Ensure();
        var json = JsonNode.Parse(File.ReadAllText(McpConfig.FilePath))!;
        Assert.Equal("npx", json["mcpServers"]!["old"]!["command"]!.ToString());
        Assert.Null(json["mcpServers"]!["old"]!["enabled"]);

        // 2. someone (the agent) adds a server and an extra field: it arrives switched off, "old" keeps its state
        json["mcpServers"]!["old"]!["tool_timeout_sec"] = 120;
        json["mcpServers"]!["ghidra"] = new JsonObject { ["command"] = "bunx", ["args"] = new JsonArray("ghidra-mcp"), ["enabled"] = true };
        json["mcpServers"]!["remote"] = new JsonObject { ["url"] = "https://example.com/mcp" };
        File.WriteAllText(McpConfig.FilePath, json.ToJsonString());
        Assert.True(McpConfig.Sync(force: true));
        Assert.Equal(new[] { "old", "ghidra", "remote" }, settings.McpServers.Select(s => s.Name));
        Assert.True(settings.McpServers[0].Enabled);
        Assert.False(settings.McpServers[1].Enabled);
        Assert.False(settings.McpServers[2].Enabled);
        Assert.False(McpConfig.Sync(force: true)); // nothing new

        // 3. the switch is turned on in the app: the file keeps extra fields and remote entries, still no enabled field
        settings.McpServers[1].Enabled = true;
        McpConfig.Save();
        json = JsonNode.Parse(File.ReadAllText(McpConfig.FilePath))!;
        Assert.Equal(120, json["mcpServers"]!["old"]!["tool_timeout_sec"]!.GetValue<int>());
        Assert.Null(json["mcpServers"]!["ghidra"]!["enabled"]);
        Assert.Equal("https://example.com/mcp", json["mcpServers"]!["remote"]!["url"]!.ToString());
        Assert.Null(json["mcpServers"]!["remote"]!["command"]);
        Assert.False(McpConfig.Sync(force: true));
        Assert.True(settings.McpServers[1].Enabled);

        // 4. a broken file never wipes the app's servers
        File.WriteAllText(McpConfig.FilePath, "{ broken");
        Assert.False(McpConfig.Sync(force: true));
        Assert.NotEqual("", McpConfig.LastError);
        Assert.Equal(3, settings.McpServers.Count);

        // 5. a server removed from the file disappears from the app
        File.WriteAllText(McpConfig.FilePath, """{ "mcpServers": { "ghidra": { "command": "bunx", "args": ["ghidra-mcp"] } } }""");
        Assert.True(McpConfig.Sync(force: true));
        Assert.Equal("ghidra", Assert.Single(settings.McpServers).Name);
        Assert.True(settings.McpServers[0].Enabled);
        settings.McpServers = new();
    }
}
