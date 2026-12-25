using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using MicaAgenda.App.Models;

namespace MicaAgenda.App.Services;

/// <summary>外部 MCP 服务暴露的一个工具（FullName 带 mcp__服务名__工具名 前缀，避免与内置工具重名）。</summary>
public sealed record ExternalMcpTool(
    string ServerName,
    string ToolName,
    string FullName,
    string Description,
    string InputSchemaJson);

/// <summary>一次外部 MCP 工具调用的结果。</summary>
public sealed record ExternalMcpToolResult(bool IsError, string Text);

/// <summary>外部 MCP 连接测试结果。</summary>
public sealed record ExternalMcpTestResult(bool Ok, string Message, int ToolCount, IReadOnlyList<string> ToolNames);

/// <summary>
/// 轻量 MCP 客户端（只依赖 BCL，无第三方 SDK）：实现 initialize / tools/list / tools/call 三个核心方法，
/// 支持 Streamable HTTP 与 stdio 子进程两种传输。
///
/// 设计取舍参考 MCP 官方「Client Best Practices」：
/// - 工具循环由调用方封顶（AiAgentService.MaxToolRounds）；
/// - 工具报错以 isError 文本回填给模型，而不是抛异常中断对话；
/// - 每次操作独立建连、用完即关，服务器重启/断开不会留下脏连接；
/// - HTTP 传输保留 Mcp-Session-Id 并兼容 SSE 响应格式。
/// </summary>
public static class ExternalMcpClient
{
    private const string ProtocolVersion = "2024-11-05";
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(40);
    private const string DefaultSchema = "{\"type\":\"object\",\"properties\":{}}";

    /// <summary>工具名只允许字母/数字/下划线/连字符，其它字符替换为下划线，并限制长度。</summary>
    public static string Sanitize(string? name)
    {
        var raw = (name ?? string.Empty).Trim();
        if (raw.Length == 0)
        {
            return "tool";
        }

        var sb = new StringBuilder(raw.Length);
        foreach (var ch in raw)
        {
            sb.Append(char.IsLetterOrDigit(ch) || ch is '_' or '-' ? ch : '_');
        }

        var result = sb.ToString();
        return result.Length <= 40 ? result : result[..40];
    }

    public static string BuildToolName(string serverName, string toolName)
        => $"mcp__{Sanitize(serverName)}__{Sanitize(toolName)}";

    /// <summary>拆分命令行参数：按空白分隔，支持用双引号包住带空格的参数。</summary>
    public static List<string> SplitArgs(string? args)
    {
        var result = new List<string>();
        var text = args ?? string.Empty;
        var current = new StringBuilder();
        var inQuotes = false;
        foreach (var ch in text)
        {
            if (ch == '"')
            {
                inQuotes = !inQuotes;
                continue;
            }

            if (char.IsWhiteSpace(ch) && !inQuotes)
            {
                if (current.Length > 0)
                {
                    result.Add(current.ToString());
                    current.Clear();
                }

                continue;
            }

            current.Append(ch);
        }

        if (current.Length > 0)
        {
            result.Add(current.ToString());
        }

        return result;
    }

    /// <summary>解析环境变量文本：每行一个 KEY=VALUE，忽略空行与 # 注释。</summary>
    public static Dictionary<string, string> ParseEnv(string? text)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var rawLine in (text ?? string.Empty).Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith('#'))
            {
                continue;
            }

            var eq = line.IndexOf('=');
            if (eq <= 0)
            {
                continue;
            }

            result[line[..eq].Trim()] = line[(eq + 1)..].Trim();
        }

        return result;
    }

    /// <summary>测试连接并列出工具数量。</summary>
    public static async Task<ExternalMcpTestResult> TestAsync(ExternalMcpServerConfig server, CancellationToken ct = default)
    {
        try
        {
            await using var conn = await ConnectAsync(server, ct);
            var tools = await conn.ListToolsAsync(ct);
            var preview = tools.Count == 0
                ? string.Empty
                : $"（如 {string.Join("、", tools.Take(5).Select(t => t.Name))}{(tools.Count > 5 ? " 等" : string.Empty)}）";
            return new ExternalMcpTestResult(
                true,
                $"连接成功 ✓ 发现 {tools.Count} 个工具{preview}",
                tools.Count,
                tools.Select(t => t.Name).ToList());
        }
        catch (Exception ex)
        {
            return new ExternalMcpTestResult(false, "连接失败：" + ex.Message, 0, []);
        }
    }

    /// <summary>连接并列出全部工具（带 mcp__ 前缀的完整名）。</summary>
    public static async Task<List<ExternalMcpTool>> ListToolsAsync(ExternalMcpServerConfig server, CancellationToken ct = default)
    {
        await using var conn = await ConnectAsync(server, ct);
        var tools = await conn.ListToolsAsync(ct);
        return tools.Select(t => new ExternalMcpTool(
                server.Name,
                t.Name,
                BuildToolName(server.Name, t.Name),
                string.IsNullOrWhiteSpace(t.Description) ? t.Name : t.Description!,
                string.IsNullOrWhiteSpace(t.InputSchemaJson) ? DefaultSchema : t.InputSchemaJson!))
            .ToList();
    }

    /// <summary>调用外部 MCP 工具。任何失败都包装成 isError 结果文本返回，不抛异常。</summary>
    public static async Task<ExternalMcpToolResult> CallToolAsync(
        ExternalMcpServerConfig server, string toolName, string argumentsJson, CancellationToken ct = default)
    {
        try
        {
            await using var conn = await ConnectAsync(server, ct);
            return await conn.CallToolAsync(toolName, argumentsJson, ct);
        }
        catch (Exception ex)
        {
            return new ExternalMcpToolResult(true, $"调用外部 MCP「{server.Name}」失败：{ex.Message}");
        }
    }

    private static async Task<IMcpConnection> ConnectAsync(ExternalMcpServerConfig server, CancellationToken ct)
    {
        IMcpConnection conn = server.IsStdio
            ? new StdioMcpConnection(server)
            : new HttpMcpConnection(server);

        try
        {
            await conn.InitializeAsync(ct);
            return conn;
        }
        catch
        {
            await conn.DisposeAsync();
            throw;
        }
    }

    internal sealed record McpToolInfo(string Name, string? Description, string? InputSchemaJson);

    internal static ExternalMcpToolResult ParseToolResult(JsonElement result)
    {
        var isError = result.ValueKind == JsonValueKind.Object
                      && result.TryGetProperty("isError", out var errEl)
                      && errEl.ValueKind == JsonValueKind.True;

        var sb = new StringBuilder();
        if (result.ValueKind == JsonValueKind.Object
            && result.TryGetProperty("content", out var content)
            && content.ValueKind == JsonValueKind.Array)
        {
            foreach (var block in content.EnumerateArray())
            {
                var type = block.TryGetProperty("type", out var typeEl) ? typeEl.GetString() : null;
                if (string.Equals(type, "text", StringComparison.OrdinalIgnoreCase)
                    && block.TryGetProperty("text", out var textEl)
                    && textEl.ValueKind == JsonValueKind.String)
                {
                    if (sb.Length > 0)
                    {
                        sb.Append('\n');
                    }

                    sb.Append(textEl.GetString());
                }
                else
                {
                    // 图片 / 资源等非文本块：保留一份结构化描述，至少让模型知道返回了什么
                    if (sb.Length > 0)
                    {
                        sb.Append('\n');
                    }

                    sb.Append('[').Append(type ?? "content").Append("] ").Append(Truncate(block.GetRawText(), 400));
                }
            }
        }

        if (sb.Length == 0 && result.ValueKind == JsonValueKind.Object
            && result.TryGetProperty("structuredContent", out var structured))
        {
            sb.Append(structured.GetRawText());
        }

        if (sb.Length == 0)
        {
            sb.Append(result.ValueKind == JsonValueKind.Undefined ? string.Empty : result.GetRawText());
        }

        return new ExternalMcpToolResult(isError, sb.ToString());
    }

    internal static JsonElement ParseToolListResult(JsonElement result, out List<McpToolInfo> tools)
    {
        tools = [];
        if (result.ValueKind != JsonValueKind.Object
            || !result.TryGetProperty("tools", out var toolsEl)
            || toolsEl.ValueKind != JsonValueKind.Array)
        {
            return result;
        }

        foreach (var tool in toolsEl.EnumerateArray())
        {
            if (tool.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var name = tool.TryGetProperty("name", out var nameEl) ? nameEl.GetString() : null;
            if (string.IsNullOrWhiteSpace(name))
            {
                continue;
            }

            var description = tool.TryGetProperty("description", out var descEl) && descEl.ValueKind == JsonValueKind.String
                ? descEl.GetString()
                : null;
            var schema = tool.TryGetProperty("inputSchema", out var schemaEl)
                ? schemaEl.GetRawText()
                : null;
            tools.Add(new McpToolInfo(name!, description, schema));
        }

        return result;
    }

    internal static string Truncate(string? text, int max)
    {
        text ??= string.Empty;
        return text.Length <= max ? text : text[..max] + "…";
    }
}

internal interface IMcpConnection : IAsyncDisposable
{
    Task InitializeAsync(CancellationToken ct);
    Task<List<ExternalMcpClient.McpToolInfo>> ListToolsAsync(CancellationToken ct);
    Task<ExternalMcpToolResult> CallToolAsync(string toolName, string argumentsJson, CancellationToken ct);
}

/// <summary>Streamable HTTP 传输：JSON-RPC over POST，兼容 application/json 与 text/event-stream 两种响应。</summary>
internal sealed class HttpMcpConnection : IMcpConnection
{
    private readonly string _url;
    private readonly string? _token;
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(40) };
    private string? _sessionId;
    private int _nextId;

    public HttpMcpConnection(ExternalMcpServerConfig server)
    {
        _url = (server.Url ?? string.Empty).Trim();
        if (_url.Length == 0 || !Uri.TryCreate(_url, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new InvalidOperationException("HTTP MCP 服务需要填写 http:// 或 https:// 开头的地址。");
        }

        _token = string.IsNullOrWhiteSpace(server.Token) ? null : server.Token.Trim();
    }

    public async Task InitializeAsync(CancellationToken ct)
    {
        await SendRpcAsync("initialize", new
        {
            protocolVersion = "2024-11-05",
            capabilities = new { },
            clientInfo = new { name = "MicaAgenda", version = "6.0.1" }
        }, ct);

        await SendNotificationAsync("notifications/initialized", new { }, ct);
    }

    public async Task<List<ExternalMcpClient.McpToolInfo>> ListToolsAsync(CancellationToken ct)
    {
        var result = await SendRpcAsync("tools/list", new { }, ct);
        ExternalMcpClient.ParseToolListResult(result, out var tools);
        return tools;
    }

    public async Task<ExternalMcpToolResult> CallToolAsync(string toolName, string argumentsJson, CancellationToken ct)
    {
        var args = ParseArguments(argumentsJson);
        var result = await SendRpcAsync("tools/call", new { name = toolName, arguments = args }, ct);
        return ExternalMcpClient.ParseToolResult(result);
    }

    private static JsonElement ParseArguments(string? argumentsJson)
    {
        if (string.IsNullOrWhiteSpace(argumentsJson))
        {
            using var empty = JsonDocument.Parse("{}");
            return empty.RootElement.Clone();
        }

        try
        {
            using var doc = JsonDocument.Parse(argumentsJson);
            return doc.RootElement.Clone();
        }
        catch
        {
            using var empty = JsonDocument.Parse("{}");
            return empty.RootElement.Clone();
        }
    }

    private async Task<JsonElement> SendRpcAsync(string method, object parameters, CancellationToken ct)
    {
        var id = Interlocked.Increment(ref _nextId);
        var payload = JsonSerializer.Serialize(new { jsonrpc = "2.0", id, method, @params = parameters });
        var body = await PostAsync(payload, ct);
        return ExtractResult(body, id);
    }

    private async Task SendNotificationAsync(string method, object parameters, CancellationToken ct)
    {
        var payload = JsonSerializer.Serialize(new { jsonrpc = "2.0", method, @params = parameters });
        await PostAsync(payload, ct);
    }

    private async Task<string> PostAsync(string json, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, _url)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        if (_token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _token);
        }

        if (!string.IsNullOrWhiteSpace(_sessionId))
        {
            request.Headers.TryAddWithoutValidation("Mcp-Session-Id", _sessionId);
        }

        using var response = await _http.SendAsync(request, ct);
        if (response.Headers.TryGetValues("Mcp-Session-Id", out var sessionValues))
        {
            _sessionId = sessionValues.FirstOrDefault();
        }

        var body = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException($"HTTP {(int)response.StatusCode}：{ExternalMcpClient.Truncate(body, 200)}");
        }

        return body;
    }

    private static JsonElement ExtractResult(string body, int requestId)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return default;
        }

        var contentType = body.TrimStart();
        var payloads = new List<string>();
        if (contentType.StartsWith("event:", StringComparison.OrdinalIgnoreCase)
            || contentType.StartsWith("data:", StringComparison.OrdinalIgnoreCase)
            || body.Contains("\ndata:", StringComparison.Ordinal))
        {
            // SSE 响应：把每个事件的 data 行拼起来逐个解析
            var data = new StringBuilder();
            foreach (var rawLine in body.Split('\n'))
            {
                var line = rawLine.TrimEnd('\r');
                if (line.StartsWith("data:", StringComparison.Ordinal))
                {
                    if (data.Length > 0)
                    {
                        data.Append('\n');
                    }

                    data.Append(line["data:".Length..].TrimStart());
                }
                else if (line.Length == 0 && data.Length > 0)
                {
                    payloads.Add(data.ToString());
                    data.Clear();
                }
            }

            if (data.Length > 0)
            {
                payloads.Add(data.ToString());
            }
        }
        else
        {
            payloads.Add(body);
        }

        JsonElement fallback = default;
        foreach (var payload in payloads)
        {
            try
            {
                using var doc = JsonDocument.Parse(payload);
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                // 通知 / 进度事件没有 id，跳过
                if (!root.TryGetProperty("id", out var idEl) || idEl.ValueKind != JsonValueKind.Number)
                {
                    continue;
                }

                if (idEl.GetInt32() != requestId)
                {
                    fallback = root.Clone();
                    continue;
                }

                if (root.TryGetProperty("error", out var errEl) && errEl.ValueKind == JsonValueKind.Object)
                {
                    var message = errEl.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.String
                        ? m.GetString()
                        : errEl.GetRawText();
                    throw new InvalidOperationException($"MCP 错误：{message}");
                }

                return root.TryGetProperty("result", out var resultEl) ? resultEl.Clone() : default;
            }
            catch (JsonException)
            {
                // 单个事件不是合法 JSON：忽略，继续找下一个
            }
        }

        return fallback;
    }

    public ValueTask DisposeAsync()
    {
        _http.Dispose();
        return ValueTask.CompletedTask;
    }
}

/// <summary>stdio 传输：把 MCP Server 作为子进程启动，按行读写 JSON-RPC（换行分隔）。</summary>
internal sealed class StdioMcpConnection : IMcpConnection
{
    private readonly Process _process;
    private readonly ConcurrentDictionary<int, TaskCompletionSource<JsonElement>> _pending = new();
    private readonly StringBuilder _stderr = new();
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private int _nextId;
    private bool _disposed;

    public StdioMcpConnection(ExternalMcpServerConfig server)
    {
        var command = (server.Command ?? string.Empty).Trim();
        if (command.Length == 0)
        {
            throw new InvalidOperationException("stdio MCP 服务需要填写启动命令（如 npx）。");
        }

        var psi = new ProcessStartInfo
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            StandardInputEncoding = new UTF8Encoding(false)
        };

        var args = ExternalMcpClient.SplitArgs(server.Args);
        if (OperatingSystem.IsWindows() && NeedsCmdWrapper(command))
        {
            psi.FileName = "cmd.exe";
            psi.ArgumentList.Add("/c");
            psi.ArgumentList.Add(command);
            foreach (var arg in args)
            {
                psi.ArgumentList.Add(arg);
            }
        }
        else
        {
            psi.FileName = command;
            foreach (var arg in args)
            {
                psi.ArgumentList.Add(arg);
            }
        }

        foreach (var pair in ExternalMcpClient.ParseEnv(server.Env))
        {
            psi.Environment[pair.Key] = pair.Value;
        }

        _process = Process.Start(psi)
                   ?? throw new InvalidOperationException($"无法启动 MCP 进程：{command}");

        _ = Task.Run(ReadLoopAsync);
        _ = Task.Run(ReadStderrAsync);
    }

    private static bool NeedsCmdWrapper(string command)
    {
        var name = Path.GetFileName(command);
        if (name.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith(".bat", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        // Windows 上 npx / npm 等通常是 .cmd 包装脚本，直接 Process.Start 会找不到可执行文件
        return name.Equals("npx", StringComparison.OrdinalIgnoreCase)
               || name.Equals("npm", StringComparison.OrdinalIgnoreCase)
               || name.Equals("pnpm", StringComparison.OrdinalIgnoreCase)
               || name.Equals("yarn", StringComparison.OrdinalIgnoreCase);
    }

    public async Task InitializeAsync(CancellationToken ct)
    {
        await SendRpcAsync("initialize", new
        {
            protocolVersion = "2024-11-05",
            capabilities = new { },
            clientInfo = new { name = "MicaAgenda", version = "6.0.1" }
        }, ct);

        await WriteLineAsync(JsonSerializer.Serialize(new
        {
            jsonrpc = "2.0",
            method = "notifications/initialized",
            @params = new { }
        }), ct);
    }

    public async Task<List<ExternalMcpClient.McpToolInfo>> ListToolsAsync(CancellationToken ct)
    {
        var result = await SendRpcAsync("tools/list", new { }, ct);
        ExternalMcpClient.ParseToolListResult(result, out var tools);
        return tools;
    }

    public async Task<ExternalMcpToolResult> CallToolAsync(string toolName, string argumentsJson, CancellationToken ct)
    {
        JsonElement args;
        try
        {
            using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(argumentsJson) ? "{}" : argumentsJson);
            args = doc.RootElement.Clone();
        }
        catch
        {
            using var empty = JsonDocument.Parse("{}");
            args = empty.RootElement.Clone();
        }

        var result = await SendRpcAsync("tools/call", new { name = toolName, arguments = args }, ct);
        return ExternalMcpClient.ParseToolResult(result);
    }

    private async Task<JsonElement> SendRpcAsync(string method, object parameters, CancellationToken ct)
    {
        var id = Interlocked.Increment(ref _nextId);
        var tcs = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = tcs;

        try
        {
            var line = JsonSerializer.Serialize(new { jsonrpc = "2.0", id, method, @params = parameters });
            await WriteLineAsync(line, ct);
            return await tcs.Task.WaitAsync(TimeSpan.FromSeconds(40), ct);
        }
        finally
        {
            _pending.TryRemove(id, out _);
        }
    }

    private async Task WriteLineAsync(string line, CancellationToken ct)
    {
        await _writeLock.WaitAsync(ct);
        try
        {
            if (_process.HasExited)
            {
                throw new InvalidOperationException("MCP 进程已退出：" + StderrTail());
            }

            await _process.StandardInput.WriteLineAsync(line.AsMemory(), ct);
            await _process.StandardInput.FlushAsync(ct);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private async Task ReadLoopAsync()
    {
        try
        {
            while (await _process.StandardOutput.ReadLineAsync() is { } line)
            {
                if (string.IsNullOrWhiteSpace(line))
                {
                    continue;
                }

                try
                {
                    using var doc = JsonDocument.Parse(line);
                    var root = doc.RootElement;
                    if (root.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }

                    if (!root.TryGetProperty("id", out var idEl) || idEl.ValueKind != JsonValueKind.Number)
                    {
                        continue; // 服务端通知 / 日志，忽略
                    }

                    if (!_pending.TryRemove(idEl.GetInt32(), out var tcs))
                    {
                        continue;
                    }

                    if (root.TryGetProperty("error", out var errEl) && errEl.ValueKind == JsonValueKind.Object)
                    {
                        var message = errEl.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.String
                            ? m.GetString()
                            : errEl.GetRawText();
                        tcs.TrySetException(new InvalidOperationException($"MCP 错误：{message}"));
                    }
                    else if (root.TryGetProperty("result", out var resultEl))
                    {
                        tcs.TrySetResult(resultEl.Clone());
                    }
                    else
                    {
                        tcs.TrySetResult(default);
                    }
                }
                catch (JsonException)
                {
                    // 非 JSON 行（个别服务端会往 stdout 打日志）：跳过
                }
            }
        }
        catch
        {
            // 进程退出导致的读取异常统一在下面收尾
        }
        finally
        {
            FailAllPending("MCP 进程已结束输出：" + StderrTail());
        }
    }

    private async Task ReadStderrAsync()
    {
        try
        {
            while (await _process.StandardError.ReadLineAsync() is { } line)
            {
                lock (_stderr)
                {
                    if (_stderr.Length > 4000)
                    {
                        _stderr.Remove(0, _stderr.Length - 2000);
                    }

                    _stderr.AppendLine(line);
                }
            }
        }
        catch
        {
            // 忽略
        }
    }

    private string StderrTail()
    {
        lock (_stderr)
        {
            var text = _stderr.ToString().Trim();
            return text.Length == 0 ? "（无错误输出）" : ExternalMcpClient.Truncate(text, 300);
        }
    }

    private void FailAllPending(string reason)
    {
        foreach (var pair in _pending)
        {
            if (_pending.TryRemove(pair.Key, out var tcs))
            {
                tcs.TrySetException(new InvalidOperationException(reason));
            }
        }
    }

    public ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return ValueTask.CompletedTask;
        }

        _disposed = true;
        try
        {
            if (!_process.HasExited)
            {
                _process.Kill(entireProcessTree: true);
            }
        }
        catch
        {
            // 忽略关闭异常
        }

        try
        {
            _process.Dispose();
        }
        catch
        {
            // 忽略
        }

        _writeLock.Dispose();
        return ValueTask.CompletedTask;
    }
}
