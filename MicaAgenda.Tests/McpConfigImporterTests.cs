using MicaAgenda.App.Services;

namespace MicaAgenda.Tests;

/// <summary>MCP JSON 快速导入解析器测试。</summary>
public sealed class McpConfigImporterTests
{
    [Fact]
    public void Parse_StdioServersFromMcpServersFormat()
    {
        const string json = """
        {
          // 常见客户端配置：注释与尾逗号也能容忍
          "mcpServers": {
            "filesystem": {
              "command": "npx",
              "args": ["-y", "@modelcontextprotocol/server-filesystem", "C:\\My Docs"],
              "env": { "ROOT": "C:\\data", "DEBUG": true }
            },
            "search": {
              "command": "uvx",
              "args": ["mcp-server-brave-search"],
              "disabled": true
            },
          }
        }
        """;

        var result = McpConfigImporter.Parse(json);

        Assert.Equal(2, result.Servers.Count);
        var fs = result.Servers[0];
        Assert.Equal("filesystem", fs.Name);
        Assert.Equal("stdio", fs.Transport);
        Assert.True(fs.IsStdio);
        Assert.Equal("npx", fs.Command);
        Assert.Equal("-y @modelcontextprotocol/server-filesystem \"C:\\My Docs\"", fs.Args);
        Assert.Contains("ROOT=C:\\data", fs.Env);
        Assert.Contains("DEBUG=true", fs.Env);
        Assert.True(fs.Enabled);

        var search = result.Servers[1];
        Assert.False(search.Enabled);
        Assert.Equal("uvx", search.Command);
    }

    [Fact]
    public void Parse_HttpServersWithBearerTokenFromHeaders()
    {
        const string json = """
        {
          "mcpServers": {
            "remote": {
              "type": "http",
              "url": "https://mcp.example.com/mcp",
              "headers": { "Authorization": "Bearer secret-token" }
            },
            "plain": {
              "url": "http://127.0.0.1:3000/mcp"
            }
          }
        }
        """;

        var result = McpConfigImporter.Parse(json);

        Assert.Equal(2, result.Servers.Count);
        Assert.Equal("http", result.Servers[0].Transport);
        Assert.Equal("https://mcp.example.com/mcp", result.Servers[0].Url);
        Assert.Equal("secret-token", result.Servers[0].Token);
        Assert.Equal("http://127.0.0.1:3000/mcp", result.Servers[1].Url);
        Assert.Equal(string.Empty, result.Servers[1].Token);
    }

    [Fact]
    public void Parse_AcceptsServersKeySingleObjectAndArrayForms()
    {
        var serversKey = McpConfigImporter.Parse("""
        {"servers":{"a":{"command":"python","args":"server.py"}}}
        """);
        Assert.Equal("a", Assert.Single(serversKey.Servers).Name);
        Assert.Equal("server.py", serversKey.Servers[0].Args);

        var single = McpConfigImporter.Parse("""
        {"name":"solo","url":"https://example.com/mcp","token":"tk"}
        """);
        Assert.Equal("tk", Assert.Single(single.Servers).Token);

        var array = McpConfigImporter.Parse("""
        [{"name":"one","command":"npx","args":["-y","pkg"]},{"name":"two","url":"https://example.com/mcp"}]
        """);
        Assert.Equal(2, array.Servers.Count);
        Assert.Equal("one", array.Servers[0].Name);
        Assert.Equal("two", array.Servers[1].Name);
    }

    [Fact]
    public void Parse_SkipsBadEntriesWithWarnings()
    {
        var result = McpConfigImporter.Parse("""
        {
          "mcpServers": {
            "good": { "url": "https://example.com/mcp" },
            "noTarget": { "type": "http" },
            "badUrl": { "url": "ftp://example.com/mcp" },
            "notObject": "oops"
          }
        }
        """);

        var server = Assert.Single(result.Servers);
        Assert.Equal("good", server.Name);
        Assert.Equal(3, result.Warnings.Count);
    }

    [Fact]
    public void Parse_ThrowsReadableErrors()
    {
        Assert.Throws<InvalidOperationException>(() => McpConfigImporter.Parse("   "));
        Assert.Throws<InvalidOperationException>(() => McpConfigImporter.Parse("{not json"));
        Assert.Throws<InvalidOperationException>(() => McpConfigImporter.Parse("""{"foo":1}"""));
        Assert.Throws<InvalidOperationException>(() => McpConfigImporter.Parse("""{"mcpServers":{}}"""));
    }
}
