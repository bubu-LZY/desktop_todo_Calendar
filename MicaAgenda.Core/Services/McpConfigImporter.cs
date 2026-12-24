using System.Text;
using System.Text.Json;
using MicaAgenda.App.Models;

namespace MicaAgenda.App.Services;

/// <summary>
/// 把常见的 MCP 配置 JSON 片段解析成外部 MCP 服务配置。
/// 兼容主流客户端的 <c>{"mcpServers": { ... }}</c> 结构（Claude Desktop / Cursor / Cherry Studio 等），
/// 也兼容直接给出的「服务名 → 配置」映射、单个服务对象或服务数组。
///
/// 支持两种服务形态：
/// - stdio：<c>{"command":"npx","args":["-y","..."],"env":{"KEY":"VALUE"}}</c>
/// - http ：<c>{"type":"http","url":"https://.../mcp","headers":{"Authorization":"Bearer xxx"}}</c>
/// </summary>
public static class McpConfigImporter
{
    public sealed record ImportResult(
        List<ExternalMcpServerConfig> Servers,
        List<string> Warnings);

    private static readonly JsonDocumentOptions DocumentOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    /// <summary>
    /// 解析粘贴的 JSON。解析不出任何有效服务时抛 <see cref="InvalidOperationException"/>，
    /// 消息可直接展示给用户；部分条目有问题时跳过坏条目并把原因记进 <see cref="ImportResult.Warnings"/>。
    /// </summary>
    public static ImportResult Parse(string? json)
    {
        var text = (json ?? string.Empty).Trim();
        if (text.Length == 0)
        {
            throw new InvalidOperationException("请先粘贴 MCP 配置 JSON。");
        }

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(text, DocumentOptions);
        }
        catch (JsonException ex)
        {
            throw new InvalidOperationException("JSON 格式不正确：" + ex.Message);
        }

        using (doc)
        {
            var root = doc.RootElement;
            var servers = new List<ExternalMcpServerConfig>();
            var warnings = new List<string>();

            if (root.ValueKind == JsonValueKind.Array)
            {
                // 形式一：[{ "name": "...", "command"|"url": ... }, ...]
                foreach (var item in root.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object)
                    {
                        warnings.Add("数组里有一项不是对象，已跳过。");
                        continue;
                    }

                    var name = TryGetString(item, "name") ?? TryGetString(item, "id");
                    ParseServer(name, item, servers, warnings);
                }
            }
            else if (root.ValueKind == JsonValueKind.Object)
            {
                // 形式二（最常见）：{ "mcpServers": { "服务名": {...}, ... } }
                if (TryGetProperty(root, "mcpServers", out var serversEl) && serversEl.ValueKind == JsonValueKind.Object)
                {
                    ParseServerMap(serversEl, servers, warnings);
                }
                else if (TryGetProperty(root, "servers", out var serversEl2) && serversEl2.ValueKind == JsonValueKind.Object)
                {
                    // 少数客户端用 "servers" 作为外层键
                    ParseServerMap(serversEl2, servers, warnings);
                }
                else if (LooksLikeServer(root))
                {
                    // 形式三：单个服务对象 { "command": ... } / { "url": ... }
                    ParseServer(TryGetString(root, "name"), root, servers, warnings);
                }
                else
                {
                    // 形式四：直接就是「服务名 → 配置」的映射
                    ParseServerMap(root, servers, warnings);
                }
            }
            else
            {
                throw new InvalidOperationException("无法识别的 MCP 配置：顶层需要是对象或数组。");
            }

            if (servers.Count == 0)
            {
                var detail = warnings.Count > 0 ? "（" + string.Join("；", warnings) + "）" : string.Empty;
                throw new InvalidOperationException("没有解析到可用的 MCP 服务" + detail + "。需要包含 mcpServers 或带 command / url 的服务配置。");
            }

            return new ImportResult(servers, warnings);
        }
    }

    private static void ParseServerMap(JsonElement map, List<ExternalMcpServerConfig> servers, List<string> warnings)
    {
        foreach (var property in map.EnumerateObject())
        {
            if (property.Value.ValueKind != JsonValueKind.Object)
            {
                warnings.Add($"服务「{property.Name}」不是对象，已跳过。");
                continue;
            }

            ParseServer(property.Name, property.Value, servers, warnings);
        }
    }

    private static void ParseServer(
        string? rawName, JsonElement obj, List<ExternalMcpServerConfig> servers, List<string> warnings)
    {
        var name = (rawName ?? string.Empty).Trim();
        if (name.Length == 0)
        {
            name = $"mcp{servers.Count + 1}";
        }

        var command = TryGetString(obj, "command")?.Trim();
        var url = TryGetString(obj, "url")?.Trim();
        var transport = (TryGetString(obj, "type") ?? TryGetString(obj, "transport") ?? string.Empty).Trim().ToLowerInvariant();

        var server = new ExternalMcpServerConfig
        {
            Name = name,
            Enabled = !(TryGetBool(obj, "disabled") ?? false) && (TryGetBool(obj, "enabled") ?? true)
        };

        if (command is { Length: > 0 } && transport != "http" && transport != "streamable-http" && transport != "sse")
        {
            server.Transport = "stdio";
            server.Command = command;
            server.Args = ReadArgs(obj);
            server.Env = ReadEnv(obj);
            servers.Add(server);
            return;
        }

        if (url is { Length: > 0 })
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)
                || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            {
                warnings.Add($"服务「{name}」的 url 需要以 http:// 或 https:// 开头，已跳过。");
                return;
            }

            server.Transport = "http";
            server.Url = url;
            server.Token = ReadToken(obj);
            servers.Add(server);

            if (transport is "sse")
            {
                warnings.Add($"服务「{name}」标注为 sse，已按 http 导入（多数服务端同时支持 Streamable HTTP）。");
            }

            return;
        }

        if (command is { Length: > 0 })
        {
            // type 写了 http 但只给了 command：以 command 为准，别丢配置
            server.Transport = "stdio";
            server.Command = command;
            server.Args = ReadArgs(obj);
            server.Env = ReadEnv(obj);
            servers.Add(server);
            return;
        }

        warnings.Add($"服务「{name}」缺少 command 或 url，已跳过。");
    }

    private static bool LooksLikeServer(JsonElement obj)
        => TryGetProperty(obj, "command", out _) || TryGetProperty(obj, "url", out _);

    private static string ReadArgs(JsonElement obj)
    {
        if (!TryGetProperty(obj, "args", out var argsEl))
        {
            return string.Empty;
        }

        if (argsEl.ValueKind == JsonValueKind.String)
        {
            return (argsEl.GetString() ?? string.Empty).Trim();
        }

        if (argsEl.ValueKind != JsonValueKind.Array)
        {
            return string.Empty;
        }

        var parts = new List<string>();
        foreach (var item in argsEl.EnumerateArray())
        {
            var value = item.ValueKind == JsonValueKind.String ? item.GetString() : item.GetRawText();
            if (value is null)
            {
                continue;
            }

            // 参数里含空格或引号时用双引号包起来，与 ExternalMcpClient.SplitArgs 的约定一致
            parts.Add(value.Contains(' ') || value.Contains('"')
                ? "\"" + value.Replace("\"", string.Empty) + "\""
                : value);
        }

        return string.Join(' ', parts);
    }

    private static string ReadEnv(JsonElement obj)
    {
        if (!TryGetProperty(obj, "env", out var envEl))
        {
            return string.Empty;
        }

        if (envEl.ValueKind == JsonValueKind.String)
        {
            return (envEl.GetString() ?? string.Empty).Trim();
        }

        if (envEl.ValueKind != JsonValueKind.Object)
        {
            return string.Empty;
        }

        var sb = new StringBuilder();
        foreach (var property in envEl.EnumerateObject())
        {
            var value = property.Value.ValueKind == JsonValueKind.String
                ? property.Value.GetString() ?? string.Empty
                : property.Value.GetRawText();
            if (sb.Length > 0)
            {
                sb.Append('\n');
            }

            sb.Append(property.Name).Append('=').Append(value);
        }

        return sb.ToString();
    }

    private static string ReadToken(JsonElement obj)
    {
        // 1) 顶层 token / apiKey / api_key 字段
        foreach (var key in new[] { "token", "apiKey", "api_key" })
        {
            var value = TryGetString(obj, key);
            if (!string.IsNullOrWhiteSpace(value))
            {
                return value.Trim();
            }
        }

        // 2) headers.Authorization: Bearer xxx（也兼容 X-Auth-Token / X-Api-Key）
        if (!TryGetProperty(obj, "headers", out var headersEl) || headersEl.ValueKind != JsonValueKind.Object)
        {
            return string.Empty;
        }

        foreach (var property in headersEl.EnumerateObject())
        {
            var headerValue = property.Value.ValueKind == JsonValueKind.String
                ? property.Value.GetString() ?? string.Empty
                : property.Value.GetRawText();
            headerValue = headerValue.Trim();
            if (headerValue.Length == 0)
            {
                continue;
            }

            if (property.Name.Equals("Authorization", StringComparison.OrdinalIgnoreCase))
            {
                return headerValue.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)
                    ? headerValue["Bearer ".Length..].Trim()
                    : headerValue;
            }

            if (property.Name.Equals("X-Auth-Token", StringComparison.OrdinalIgnoreCase)
                || property.Name.Equals("X-Api-Key", StringComparison.OrdinalIgnoreCase))
            {
                return headerValue;
            }
        }

        return string.Empty;
    }

    private static bool TryGetProperty(JsonElement obj, string name, out JsonElement value)
    {
        if (obj.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in obj.EnumerateObject())
            {
                if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    value = property.Value;
                    return true;
                }
            }
        }

        value = default;
        return false;
    }

    private static string? TryGetString(JsonElement obj, string name)
        => TryGetProperty(obj, name, out var el) && el.ValueKind == JsonValueKind.String
            ? el.GetString()
            : null;

    private static bool? TryGetBool(JsonElement obj, string name)
        => TryGetProperty(obj, name, out var el) && el.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? el.GetBoolean()
            : null;
}
