namespace MicaAgenda.App.Models;

/// <summary>
/// 外部 MCP 服务配置：让桌面 AI 作为 MCP 客户端接入其他 MCP Server，
/// 模型可以自行决定调用哪个工具、自行填写参数，从外部系统获取数据（搜索、网页、文件、数据库等）。
///
/// 支持两种传输：
/// - http：Streamable HTTP（JSON-RPC over POST，兼容多数远程 / 局域网 MCP 服务）；
/// - stdio：本地子进程（如 npx / uvx / python 启动的 MCP Server）。
/// </summary>
public sealed class ExternalMcpServerConfig
{
    /// <summary>显示名，同时用作工具名前缀的一部分（mcp__名称__工具名），需唯一。</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>传输方式：http 或 stdio。</summary>
    public string Transport { get; set; } = "http";

    /// <summary>HTTP 传输：MCP 端点地址（如 https://example.com/mcp 或 http://127.0.0.1:3000/mcp）。</summary>
    public string Url { get; set; } = string.Empty;

    /// <summary>stdio 传输：启动命令（如 npx、uvx、python）。</summary>
    public string Command { get; set; } = string.Empty;

    /// <summary>stdio 传输：命令参数，按空格分隔，支持用双引号包住带空格的参数。</summary>
    public string Args { get; set; } = string.Empty;

    /// <summary>stdio 传输：附加环境变量，每行一个 KEY=VALUE。</summary>
    public string Env { get; set; } = string.Empty;

    /// <summary>HTTP 传输：可选 Bearer Token（也兼容放在 URL 查询串里的服务）。</summary>
    public string Token { get; set; } = string.Empty;

    /// <summary>是否启用该服务。</summary>
    public bool Enabled { get; set; } = true;

    public bool IsStdio => string.Equals(Transport?.Trim(), "stdio", StringComparison.OrdinalIgnoreCase);

    /// <summary>给列表展示用的简述。</summary>
    public string DescribeTarget()
        => IsStdio
            ? $"stdio · {Command} {Args}".Trim()
            : $"http · {Url}";

    public ExternalMcpServerConfig Clone() => (ExternalMcpServerConfig)MemberwiseClone();
}
