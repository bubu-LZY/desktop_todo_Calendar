using System.Text.Encodings.Web;
using System.Text.Json;

namespace MicaAgenda.App.Services;

/// <summary>
/// 生成可直接粘进 MCP 客户端的 JSON（借鉴 zhuoyangnotes）。
/// 只放连接所需的最小字段：Streamable HTTP 地址、传输类型，以及设置了口令时对应的 Authorization 头。
/// 勾选多个本机地址（例如同时勾选 EasyTier 组网 IP 和局域网 IP）时，
/// 每个地址生成一个条目，客户端可以按当前所在网络选用。
/// </summary>
public static class McpClientConfig
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static string Build(string address, int port, string? token)
        => Build([address], port, token);

    /// <summary>
    /// 单地址版本：JSON 里只有 <c>desktop_todo_Calendar</c> 一个条目，绝不会把多个网卡
    /// 合并成一个多 server 配置（一次复制多个条目会让客户端重复接入同一个功能）。
    /// 每个网卡地址各复制各的 —— 要哪个网络的版本就复制哪个。
    /// </summary>
    public static string BuildForAddress(string address, int port, string? token)
        => Build([string.IsNullOrWhiteSpace(address) ? "127.0.0.1" : address.Trim()], port, token);

    public static string Build(IReadOnlyList<string> addresses, int port, string? token)
    {
        var servers = new Dictionary<string, object?>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in addresses)
        {
            var address = raw?.Trim() ?? string.Empty;
            if (address.Length == 0 || !seen.Add(address))
            {
                continue;
            }

            var name = servers.Count == 0 ? "desktop_todo_Calendar" : $"desktop_todo_Calendar_{servers.Count + 1}";
            servers[name] = BuildServer(address, port, token);
        }

        if (servers.Count == 0)
        {
            servers["desktop_todo_Calendar"] = BuildServer("127.0.0.1", port, token);
        }

        return JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["mcpServers"] = servers
        }, JsonOptions);
    }

    private static Dictionary<string, object?> BuildServer(string address, int port, string? token)
    {
        var server = new Dictionary<string, object?>
        {
            ["type"] = "http",
            ["url"] = $"http://{address}:{port}/mcp"
        };

        if (!string.IsNullOrWhiteSpace(token))
        {
            server["headers"] = new Dictionary<string, string>
            {
                ["Authorization"] = "Bearer " + token.Trim()
            };
        }

        return server;
    }
}
