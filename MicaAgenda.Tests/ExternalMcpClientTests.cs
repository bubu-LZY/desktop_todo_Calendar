using System.Text.Json;
using MicaAgenda.App.Models;
using MicaAgenda.App.Services;

namespace MicaAgenda.Tests;

/// <summary>外部 MCP 客户端（MCP Client 能力）的纯逻辑测试：命名、参数拆分、环境变量、结果解析与配置校验。</summary>
public sealed class ExternalMcpClientTests
{
    [Fact]
    public void BuildToolName_SanitizesAndPrefixes()
    {
        Assert.Equal("mcp__brave_search__web_search",
            ExternalMcpClient.BuildToolName("brave search", "web-search".Replace('-', '_')));
        Assert.Equal("mcp__my_server__tool_1", ExternalMcpClient.BuildToolName("my.server", "tool 1"));
        Assert.StartsWith("mcp__", ExternalMcpClient.BuildToolName("s", "t"));
    }

    [Fact]
    public void Sanitize_HandlesEmptyAndLongNames()
    {
        Assert.Equal("tool", ExternalMcpClient.Sanitize(null));
        Assert.Equal("tool", ExternalMcpClient.Sanitize("   "));
        Assert.Equal(40, ExternalMcpClient.Sanitize(new string('a', 80)).Length);
    }

    [Fact]
    public void SplitArgs_RespectsDoubleQuotes()
    {
        var args = ExternalMcpClient.SplitArgs("-y \"@modelcontextprotocol/server-filesystem\" \"C:\\My Docs\"");
        Assert.Equal(["-y", "@modelcontextprotocol/server-filesystem", "C:\\My Docs"], args);
        Assert.Empty(ExternalMcpClient.SplitArgs("   "));
    }

    [Fact]
    public void ParseEnv_ParsesLinesAndSkipsComments()
    {
        var env = ExternalMcpClient.ParseEnv("API_KEY=abc=123\n# comment\n\nEMPTY=\n  FOO = bar ");
        Assert.Equal("abc=123", env["API_KEY"]);
        Assert.Equal(string.Empty, env["EMPTY"]);
        Assert.Equal("bar", env["FOO"]);
        Assert.False(env.ContainsKey("# comment"));
    }

    [Fact]
    public void ParseToolResult_JoinsTextBlocksAndFlagsErrors()
    {
        using var doc = JsonDocument.Parse("""
        {"content":[{"type":"text","text":"第一段"},{"type":"text","text":"第二段"}],"isError":true}
        """);
        var result = ExternalMcpClient.ParseToolResult(doc.RootElement);
        Assert.True(result.IsError);
        Assert.Equal("第一段\n第二段", result.Text);
    }

    [Fact]
    public void ParseToolResult_KeepsNonTextBlocksAndStructuredContent()
    {
        using (var doc = JsonDocument.Parse("""
        {"content":[{"type":"image","data":"aGVsbG8=","mimeType":"image/png"}]}
        """))
        {
            var result = ExternalMcpClient.ParseToolResult(doc.RootElement);
            Assert.False(result.IsError);
            Assert.Contains("[image]", result.Text);
        }

        using (var doc = JsonDocument.Parse("""{"structuredContent":{"answer":42}}"""))
        {
            var result = ExternalMcpClient.ParseToolResult(doc.RootElement);
            Assert.Contains("42", result.Text);
        }
    }

    [Fact]
    public async Task TestAsync_InvalidHttpUrlFailsFastWithReadableMessage()
    {
        var result = await ExternalMcpClient.TestAsync(new ExternalMcpServerConfig
        {
            Name = "bad",
            Transport = "http",
            Url = "ftp://example.com/mcp"
        });

        Assert.False(result.Ok);
        Assert.Contains("http", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task TestAsync_EmptyStdioCommandFailsFast()
    {
        var result = await ExternalMcpClient.TestAsync(new ExternalMcpServerConfig
        {
            Name = "empty",
            Transport = "stdio",
            Command = "   "
        });

        Assert.False(result.Ok);
        Assert.Contains("启动命令", result.Message);
    }

    [Fact]
    public async Task Manager_WithNoConfiguredServers_ReturnsEmptyWithoutError()
    {
        var config = new AppConfig();
        var manager = new ExternalMcpManager(() => config);

        var tools = await manager.GetToolsAsync();

        Assert.Empty(tools);
        Assert.Empty(manager.LastErrors);
    }

    [Fact]
    public async Task Manager_CallUnknownTool_ReturnsErrorResult()
    {
        var manager = new ExternalMcpManager(() => new AppConfig());

        var result = await manager.CallToolAsync("mcp__nope__missing", "{}");

        Assert.True(result.IsError);
        Assert.Contains("找不到外部 MCP 工具", result.Text);
    }

    [Fact]
    public void BuildSystemPrompt_IncludesExternalToolsHintWhenProvided()
    {
        var prompt = AiAgentService.BuildSystemPrompt(
            "今天 0 条。",
            "已接入外部 MCP 服务：web-search（共 2 个外部工具，工具名以 mcp__ 开头）。");

        Assert.Contains("已接入外部 MCP 服务：web-search", prompt);
        Assert.Contains("mcp__", prompt);
    }
}
