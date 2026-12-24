using MicaAgenda.App.Models;

namespace MicaAgenda.App.Services;

/// <summary>
/// 外部 MCP 服务管理器：负责按配置发现外部 MCP 工具、维护「完整工具名 → 服务 + 原始工具名」映射，
/// 并把调用路由到对应服务。工具清单带短 TTL 缓存，避免每轮对话都去连一遍所有服务。
/// </summary>
public sealed class ExternalMcpManager
{
    private static readonly TimeSpan CacheTtl = TimeSpan.FromMinutes(2);

    private readonly Func<AppConfig> _configProvider;
    private readonly object _gate = new();
    private List<ExternalMcpTool> _cachedTools = [];
    private Dictionary<string, (ExternalMcpServerConfig Server, string ToolName)> _routes = new(StringComparer.Ordinal);
    private DateTimeOffset _cacheAt = DateTimeOffset.MinValue;
    private string _cacheSignature = string.Empty;

    public ExternalMcpManager(Func<AppConfig> configProvider)
    {
        _configProvider = configProvider;
    }

    /// <summary>最近一次发现工具时的错误（服务连不上等），供设置界面 / 日志排查。</summary>
    public IReadOnlyList<string> LastErrors { get; private set; } = [];

    /// <summary>
    /// 获取全部外部 MCP 工具（带缓存）。配置变化（地址 / 命令 / 启停）会立刻让缓存失效。
    /// 单个服务连不上不会影响其它服务，错误收进 <see cref="LastErrors"/>。
    /// </summary>
    public async Task<IReadOnlyList<ExternalMcpTool>> GetToolsAsync(bool forceRefresh = false, CancellationToken ct = default)
    {
        var config = _configProvider();
        var enabled = (config.ExternalMcpServers ?? [])
            .Where(s => s.Enabled && !string.IsNullOrWhiteSpace(s.Name))
            .ToList();

        var signature = string.Join("|", enabled.Select(s =>
            $"{s.Name}~{s.Transport}~{s.Url}~{s.Command}~{s.Args}~{s.Env}~{s.Token}~{s.Enabled}"));

        lock (_gate)
        {
            if (!forceRefresh
                && signature == _cacheSignature
                && DateTimeOffset.UtcNow - _cacheAt < CacheTtl)
            {
                return _cachedTools;
            }
        }

        if (enabled.Count == 0)
        {
            lock (_gate)
            {
                _cachedTools = [];
                _routes = new Dictionary<string, (ExternalMcpServerConfig, string)>(StringComparer.Ordinal);
                _cacheSignature = signature;
                _cacheAt = DateTimeOffset.UtcNow;
                LastErrors = [];
            }

            return [];
        }

        var tools = new List<ExternalMcpTool>();
        var routes = new Dictionary<string, (ExternalMcpServerConfig, string)>(StringComparer.Ordinal);
        var errors = new List<string>();

        foreach (var server in enabled)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var serverTools = await ExternalMcpClient.ListToolsAsync(server, ct);
                foreach (var tool in serverTools)
                {
                    // 同名工具（不同服务里同名 / 清理后撞名）：跳过并记一条错误，避免模型调用时路由歧义
                    if (routes.ContainsKey(tool.FullName))
                    {
                        errors.Add($"服务「{server.Name}」的工具 {tool.ToolName} 与已有工具重名，已跳过。");
                        continue;
                    }

                    routes[tool.FullName] = (server, tool.ToolName);
                    tools.Add(tool);
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                errors.Add($"服务「{server.Name}」不可用：{ex.Message}");
            }
        }

        lock (_gate)
        {
            _cachedTools = tools;
            _routes = routes;
            _cacheSignature = signature;
            _cacheAt = DateTimeOffset.UtcNow;
            LastErrors = errors;
        }

        return tools;
    }

    /// <summary>按完整工具名（mcp__服务__工具）调用外部 MCP 工具，参数由模型以 JSON 字符串传入。</summary>
    public async Task<ExternalMcpToolResult> CallToolAsync(string fullName, string argumentsJson, CancellationToken ct = default)
    {
        ExternalMcpServerConfig? server = null;
        string? toolName = null;
        lock (_gate)
        {
            if (_routes.TryGetValue(fullName, out var route))
            {
                server = route.Server;
                toolName = route.ToolName;
            }
        }

        if (server is null || toolName is null)
        {
            // 缓存里没有：可能缓存过期或服务刚启用，刷新一次再找
            await GetToolsAsync(forceRefresh: true, ct);
            lock (_gate)
            {
                if (_routes.TryGetValue(fullName, out var route))
                {
                    server = route.Server;
                    toolName = route.ToolName;
                }
            }
        }

        if (server is null || toolName is null)
        {
            return new ExternalMcpToolResult(true, $"找不到外部 MCP 工具：{fullName}（服务可能已停用或不可用）");
        }

        return await ExternalMcpClient.CallToolAsync(server, toolName, argumentsJson, ct);
    }

    /// <summary>让缓存失效（设置保存后调用）。</summary>
    public void Invalidate()
    {
        lock (_gate)
        {
            _cacheAt = DateTimeOffset.MinValue;
            _cacheSignature = string.Empty;
        }
    }

    /// <summary>用当前配置测试某个服务（不影响缓存）。</summary>
    public Task<ExternalMcpTestResult> TestAsync(ExternalMcpServerConfig server, CancellationToken ct = default)
        => ExternalMcpClient.TestAsync(server, ct);
}
