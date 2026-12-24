using System.Text.Json;
using MicaAgenda.App.Services;

namespace MicaAgenda.Tests;

/// <summary>多地址 MCP 客户端配置 JSON：勾选组网 + 局域网地址时每个地址一个条目。</summary>
public sealed class McpClientConfigTests
{
    [Fact]
    public void Build_CopiesUrlAndBearerHeader()
    {
        var json = McpClientConfig.Build("192.168.1.8", 17804, "secret-token");
        using var document = JsonDocument.Parse(json);
        var server = document.RootElement.GetProperty("mcpServers").GetProperty("desktop_todo_Calendar");

        Assert.Equal("http", server.GetProperty("type").GetString());
        Assert.Equal("http://192.168.1.8:17804/mcp", server.GetProperty("url").GetString());
        Assert.Equal("Bearer secret-token", server.GetProperty("headers").GetProperty("Authorization").GetString());
    }

    [Fact]
    public void Build_WithoutToken_OmitsAuthorizationHeader()
    {
        var json = McpClientConfig.Build("127.0.0.1", 17804, "  ");
        using var document = JsonDocument.Parse(json);
        var server = document.RootElement.GetProperty("mcpServers").GetProperty("desktop_todo_Calendar");

        Assert.False(server.TryGetProperty("headers", out _));
        Assert.Equal("http://127.0.0.1:17804/mcp", server.GetProperty("url").GetString());
    }

    [Fact]
    public void Build_MultipleAddresses_GeneratesOneEntryPerAddress()
    {
        var json = McpClientConfig.Build(
            ["10.0.0.3", "100.64.0.75", "192.168.1.50"],
            17804,
            "secret-token");
        using var document = JsonDocument.Parse(json);
        var servers = document.RootElement.GetProperty("mcpServers");

        Assert.Equal(3, servers.EnumerateObject().Count());
        Assert.Equal("http://10.0.0.3:17804/mcp", servers.GetProperty("desktop_todo_Calendar").GetProperty("url").GetString());
        Assert.Equal("http://100.64.0.75:17804/mcp", servers.GetProperty("desktop_todo_Calendar_2").GetProperty("url").GetString());
        Assert.Equal("http://192.168.1.50:17804/mcp", servers.GetProperty("desktop_todo_Calendar_3").GetProperty("url").GetString());
        Assert.Equal(
            "Bearer secret-token",
            servers.GetProperty("desktop_todo_Calendar_2").GetProperty("headers").GetProperty("Authorization").GetString());
    }

    [Fact]
    public void Build_MultipleAddresses_DeduplicatesAndFallsBackToLoopback()
    {
        var duplicated = McpClientConfig.Build(["192.168.1.50", " 192.168.1.50 "], 17804, null);
        using (var document = JsonDocument.Parse(duplicated))
        {
            var servers = document.RootElement.GetProperty("mcpServers");
            var only = Assert.Single(servers.EnumerateObject());
            Assert.Equal("desktop_todo_Calendar", only.Name);
            Assert.False(only.Value.TryGetProperty("headers", out _));
        }

        var empty = McpClientConfig.Build([], 17804, null);
        using (var document = JsonDocument.Parse(empty))
        {
            var server = document.RootElement.GetProperty("mcpServers").GetProperty("desktop_todo_Calendar");
            Assert.Equal("http://127.0.0.1:17804/mcp", server.GetProperty("url").GetString());
        }
    }
}
