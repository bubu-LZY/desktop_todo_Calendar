using System;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Runtime.Versioning;
using System.Text;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Input.Platform;
using Avalonia.Platform.Storage;
using MicaAgenda.App.Helpers;
using MicaAgenda.App.Models;
using MicaAgenda.App.Services;

namespace MicaAgenda.Desktop;

/// <summary>
/// 设置窗口（Avalonia 版，对齐 WPF SettingsWindow 的配置项与动作）。
/// 与 WPF 的差异：用内联状态文字替代 Toast；用 Avalonia 模态窗替代 MessageBox；
/// 用 StorageProvider 替代 Win32 文件对话框；开机自启（注册表/schtasks，Windows 专属）未移植。
/// </summary>
public partial class SettingsWindow : Window
{
    private AppConfig _config = null!;
    private AppConfigStore _configStore = null!;
    private Func<string> _apiBaseProvider = null!;
    private BackupService _backupService = null!;
    private ChinaHolidayService _holidayService = null!;
    private ReportService _reportService = null!;
    private readonly List<(LocalAddressCandidate Candidate, CheckBox Box)> _mcpAddressChecks = [];
    private List<WebDavBackupEntry> _webDavBackups = [];
    private bool _loadingExternalMcp;
    private bool _guardMcpAddressChecks;

    /// <summary>保存后触发，参数为更新后的配置（主窗体据此重启服务 / 应用嵌入锁定）。</summary>
    public Action<AppConfig>? ApplyRequested { get; set; }

    /// <summary>导入任务后触发，主窗体刷新界面。</summary>
    public Action? TasksImported { get; set; }

    /// <summary>手动刷新节假日后触发，主窗体重新拉数据。</summary>
    public Action? HolidayRefreshRequested { get; set; }

    /// <summary>请求主窗体清空所有任务，返回删除数。</summary>
    public Func<int>? DeleteAllTasksRequested { get; set; }

    /// <summary>
    /// 请求主窗体走一遍「检查更新 → 询问 → 后台下载 → 提示重启」流程，返回结果文本。
    /// <paramref name="progress"/> 用于把「当前阶段」（正在检查 / 正在后台下载…）实时回传给设置面板，
    /// 否则静默下载期间状态文字会一直停在"正在检查…"，用户误以为卡住了。
    /// </summary>
    public Func<IProgress<string>, Task<string>>? UpdateCheckRequested { get; set; }

    // Avalonia XAML 编译器要求根类型存在公共无参构造函数（仅供编译期/设计期）；
    // 运行时一律使用下面的有参构造注入依赖。
    public SettingsWindow()
    {
        InitializeComponent();
    }

    public SettingsWindow(
        AppConfig config,
        AppConfigStore configStore,
        Func<string> apiBaseProvider,
        BackupService backupService,
        ChinaHolidayService holidayService,
        ReportService reportService)
    {
        InitializeComponent();
        _config = config;
        _configStore = configStore;
        _apiBaseProvider = apiBaseProvider;
        _backupService = backupService;
        _holidayService = holidayService;
        _reportService = reportService;

        LoadValues();
        _ = LoadHolidayStatusAsync();
    }

    private void LoadValues()
    {
        ApiEnabledBox.IsChecked = _config.ApiEnabled;
        ApiPortBox.Text = _config.ApiPort.ToString();
        ApiTokenBox.Text = _config.ApiToken;
        ReminderEnabledBox.IsChecked = _config.ReminderEnabled;
        ReminderTimeBox.Text = _config.ReminderTime;
        OverdueWarnEnabledBox.IsChecked = _config.OverdueWarnEnabled;
        OverdueWarnTimeBox.Text = _config.OverdueWarnTime;
        FeishuWebhookBox.Text = _config.FeishuWebhook;
        WeComWebhookBox.Text = _config.WeComWebhook;
        BackupEnabledBox.IsChecked = _config.BackupEnabled;
        BackupTimeBox.Text = _config.BackupTime;
        WebDavUrlBox.Text = _config.WebDavUrl;
        WebDavUserBox.Text = _config.WebDavUsername;
        WebDavPasswordBox.Text = _config.WebDavPassword;
        WebDavDirBox.Text = _config.WebDavDirectory;
        WebDavPullDirBox.Text = _config.WebDavPullDirectory;
        McpEnabledBox.IsChecked = _config.McpEnabled;
        McpPortBox.Text = _config.McpPort.ToString();
        McpTokenBox.Text = string.IsNullOrWhiteSpace(_config.McpToken) ? _config.ApiToken : _config.McpToken;
        LoadMcpAddresses();
        McpPortBox.TextChanged += (_, _) => UpdateMcpEndpoint();
        McpTokenBox.TextChanged += (_, _) => UpdateMcpEndpoint();
        McpEnabledBox.IsCheckedChanged += (_, _) => UpdateMcpEndpoint();
        LockWindowBox.IsChecked = _config.LockWindow;
        LoadAiValues();
        if (OperatingSystem.IsWindows())
        {
            AutoStartBox.IsChecked = _config.AutoStart;
            HighPriorityBox.IsChecked = _config.HighPriorityStartup;
            _ = RefreshHighPriorityStatusAsync();
        }
        else
        {
            // 非 Windows：整块隐藏，不呈现「点了没反应」的开关
            StartupOptionsPanel.IsVisible = false;
        }
        UpdateVersionText.Text = $"当前版本 v{UpdateService.Normalize(UpdateService.CurrentAppVersion())}";
        AutoCheckUpdateBox.IsChecked = _config.AutoCheckUpdate;
        SkipUpdateTodayBox.IsChecked = IsUpdateSkippedToday();
        UpdateMirrorBox.Text = _config.UpdateMirrorPrefix;

        LoadReportValues();
        UpdateApiHint();
        UpdateMcpEndpoint();
    }

    // ===== 定时报告 =====

    private void LoadReportValues()
    {
        ReportDayOfWeekBox.ItemsSource = new[] { "周一", "周二", "周三", "周四", "周五", "周六", "周日" };
        ReportDayOfMonthBox.ItemsSource = Enumerable.Range(1, 28).Select(d => d.ToString()).ToList();

        ReportEnabledBox.IsChecked = _config.ReportEnabled;
        ReportTimeBox.Text = _config.ReportTime;
        ReportSendFeishuBox.IsChecked = _config.ReportSendToFeishu;
        ReportSendWeComBox.IsChecked = _config.ReportSendToWeCom;
        ReportCustomWebhookBox.Text = _config.ReportCustomWebhook;

        var monthly = string.Equals(_config.ReportSchedule, "Monthly", StringComparison.OrdinalIgnoreCase);
        ReportMonthlyRadio.IsChecked = monthly;
        ReportWeeklyRadio.IsChecked = !monthly;

        ReportDayOfWeekBox.SelectedIndex = Math.Clamp(_config.ReportDayOfWeek, 1, 7) - 1;
        ReportDayOfMonthBox.SelectedIndex = Math.Clamp(_config.ReportDayOfMonth, 1, 28) - 1;

        SyncScheduleControls();
    }

    private void SyncScheduleControls()
    {
        var monthly = ReportMonthlyRadio.IsChecked == true;
        ReportDayOfWeekBox.IsEnabled = !monthly;
        ReportDayOfMonthBox.IsEnabled = monthly;
    }

    private void ReportSchedule_Changed(object? sender, RoutedEventArgs e) => SyncScheduleControls();

    private void ReportPreview_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            ReportPreviewBox.Text = _reportService.Preview();
            ReportPreviewBox.IsVisible = true;
            ReportActionStatus.Text = "预览已生成（内容取自当前数据，未推送）。";
        }
        catch (Exception ex)
        {
            AppLog.Error(ex, "SettingsWindow.ReportPreview");
            ReportActionStatus.Text = "预览失败：" + ex.Message;
        }
    }

    private async void ReportSendNow_Click(object? sender, RoutedEventArgs e)
    {
        // 立即发送用界面上未保存的值，先写回内存配置，免得按旧配置走空渠道。
        if (!TryApplyReportValues(showErrors: false))
        {
            return;
        }

        ReportSendNowButton.IsEnabled = false;
        ReportActionStatus.Text = "正在推送…";
        try
        {
            var (sent, message) = await _reportService.RunOnceAsync();
            ReportActionStatus.Text = message;
            ReportActionStatus.Foreground = sent ? Brushes.Green : Brushes.IndianRed;
        }
        catch (Exception ex)
        {
            AppLog.Error(ex, "SettingsWindow.ReportSendNow");
            ReportActionStatus.Text = "推送异常：" + ex.Message;
        }
        finally
        {
            ReportSendNowButton.IsEnabled = true;
        }
    }

    private bool TryApplyReportValues(bool showErrors)
    {
        var timeText = ReportTimeBox.Text?.Trim() ?? string.Empty;
        if (ReportEnabledBox.IsChecked == true && !TimeOnly.TryParse(timeText, out _))
        {
            ReportFail(showErrors, "报告发送时间格式应为 HH:mm，例如 18:00");
            return false;
        }

        var customHook = ReportCustomWebhookBox.Text?.Trim() ?? string.Empty;
        if (!string.IsNullOrWhiteSpace(customHook) && !IsHttpUrl(customHook))
        {
            ReportFail(showErrors, "自定义 webhook 必须是 http:// 或 https:// 开头的完整地址。");
            return false;
        }

        _config.ReportEnabled = ReportEnabledBox.IsChecked == true;
        _config.ReportTime = timeText;
        _config.ReportSchedule = ReportMonthlyRadio.IsChecked == true ? "Monthly" : "Weekly";
        _config.ReportDayOfWeek = Math.Clamp(ReportDayOfWeekBox.SelectedIndex + 1, 1, 7);
        _config.ReportDayOfMonth = Math.Clamp(ReportDayOfMonthBox.SelectedIndex + 1, 1, 31);
        _config.ReportSendToFeishu = ReportSendFeishuBox.IsChecked == true;
        _config.ReportSendToWeCom = ReportSendWeComBox.IsChecked == true;
        _config.ReportCustomWebhook = customHook;
        return true;
    }

    private void ReportFail(bool showErrors, string message)
    {
        if (showErrors)
        {
            _ = ShowInfoAsync("输入错误", message);
        }
        else
        {
            ReportActionStatus.Text = message;
        }
    }

    private void LoadMcpAddresses()
    {
        var candidates = LocalAddressCatalog.GetCandidates();
        var saved = _config.McpAddresses ?? [];
        var hasSaved = candidates.Any(c => saved.Contains(c.Address, StringComparer.OrdinalIgnoreCase));
        var defaultCheckAllMesh = candidates.Any(c => c.Kind == LocalAddressKind.Mesh);

        McpAddressPanel.Children.Clear();
        _mcpAddressChecks.Clear();
        for (var i = 0; i < candidates.Count; i++)
        {
            var candidate = candidates[i];
            var box = new CheckBox
            {
                Content = candidate.Display,
                IsChecked = hasSaved
                    ? saved.Contains(candidate.Address, StringComparer.OrdinalIgnoreCase)
                    : (defaultCheckAllMesh ? candidate.Kind == LocalAddressKind.Mesh : i == 0),
                Margin = new Thickness(0, 0, 14, 2)
            };
            box.IsCheckedChanged += (_, _) =>
            {
                if (_guardMcpAddressChecks)
                {
                    return;
                }

                // 至少保留一个地址，避免连接地址与 MCP JSON 变空。
                if (_mcpAddressChecks.All(entry => entry.Box.IsChecked != true))
                {
                    _guardMcpAddressChecks = true;
                    box.IsChecked = true;
                    _guardMcpAddressChecks = false;
                    return;
                }

                UpdateMcpEndpoint();
            };
            _mcpAddressChecks.Add((candidate, box));
            McpAddressPanel.Children.Add(box);
        }
    }

    private List<LocalAddressCandidate> SelectedMcpAddresses()
    {
        var selected = _mcpAddressChecks
            .Where(entry => entry.Box.IsChecked == true)
            .Select(entry => entry.Candidate)
            .ToList();
        return selected.Count > 0 ? selected : [LocalAddressCatalog.GetCandidates()[0]];
    }

    private int DraftMcpPort() =>
        int.TryParse((McpPortBox.Text ?? string.Empty).Trim(), out var port) ? port : _config.McpPort;

    private string DraftMcpToken() =>
        string.IsNullOrWhiteSpace(McpTokenBox.Text) ? _config.ApiToken : McpTokenBox.Text.Trim();

    private void UpdateMcpEndpoint()
    {
        var selected = SelectedMcpAddresses();
        var port = DraftMcpPort();
        var prefix = McpEnabledBox.IsChecked == true ? "智能体连接地址：" : "智能体连接地址（启用后生效）：";
        var lines = selected
            .Select(candidate => $"http://{candidate.Address}:{port}/mcp（{candidate.Label}）")
            .ToList();
        McpEndpointBox.Text = lines.Count == 1
            ? prefix + lines[0]
            : prefix + Environment.NewLine + string.Join(Environment.NewLine, lines.Select(line => "  " + line));

        RebuildMcpCopyButtons(selected, port);
    }

    /// <summary>
    /// 每个「启用」的网卡地址各生成一个复制按钮：复制的是这个地址的独立 MCP JSON
    /// （单个 mcpServers 条目），点一下直接进剪贴板，不弹窗、不把多个网卡合并。
    /// 没检测到 / 没勾选的网络不显示按钮。
    /// </summary>
    private void RebuildMcpCopyButtons(List<LocalAddressCandidate> selected, int port)
    {
        McpCopyPanel.Children.Clear();
        var token = DraftMcpToken();
        foreach (var candidate in selected)
        {
            var captured = candidate;
            var button = new Button
            {
                // 「EasyTier 版 / Tailscale 版 / 局域网 版 / 本机 版」直接写在按钮上
                Content = $"复制 MCP JSON（{KindLabelOf(candidate)}）",
                Classes = { "actionButton" },
                Margin = new Thickness(0, 0, 8, 4)
            };
            ToolTip.SetTip(button, $"http://{captured.Address}:{port}/mcp");
            button.Click += async (_, _) =>
                await CopyToClipboardAsync(
                    McpClientConfig.BuildForAddress(captured.Address, port, token),
                    $"MCP 配置 JSON（{KindLabelOf(captured)} · {captured.Address}）");
            McpCopyPanel.Children.Add(button);
        }
    }

    /// <summary>按钮上显示的网络标签：组网显示具体软件名（EasyTier / Tailscale…），其余显示 网段类型。</summary>
    private static string KindLabelOf(LocalAddressCandidate candidate) => candidate.Kind switch
    {
        LocalAddressKind.Loopback => "本机",
        LocalAddressKind.Lan => "局域网",
        LocalAddressKind.Mesh => string.IsNullOrWhiteSpace(candidate.Label) || candidate.Label == "组网地址"
            ? "组网"
            : candidate.Label,
        _ => string.IsNullOrWhiteSpace(candidate.Label) ? "本机" : candidate.Label,
    };

    // ===== AI 助手 =====

    private void LoadAiValues()
    {
        AiEnabledBox.IsChecked = _config.AiEnabled;
        AiBaseUrlBox.Text = _config.AiBaseUrl;
        AiApiKeyBox.Text = _config.AiApiKey;
        AiModelBox.Text = _config.AiModel;
        AiAutoCompleteUrlBox.IsChecked = _config.AiAutoCompleteUrl;
        AiThinkingBox.IsChecked = _config.AiThinkingEnabled;
        AiTemperatureBox.Text = _config.AiTemperature.ToString("0.##", CultureInfo.InvariantCulture);
        _config.ExternalMcpServers ??= [];
        LoadExternalMcpServers();
    }

    // ===== 外部 MCP 服务配置（仅通过粘贴 MCP JSON 新增；列表选中后可删除 / 测试 / 启停）=====

    private void LoadExternalMcpServers()
    {
        _loadingExternalMcp = true;
        RefreshExternalMcpList(_config.ExternalMcpServers.Count > 0 ? 0 : -1);
        _loadingExternalMcp = false;
        UpdateExternalMcpSelectionState();
    }

    private void RefreshExternalMcpList(int selectIndex)
    {
        var wasLoading = _loadingExternalMcp;
        _loadingExternalMcp = true;
        ExternalMcpListBox.ItemsSource = _config.ExternalMcpServers
            .Select(server => $"{(string.IsNullOrWhiteSpace(server.Name) ? "(未命名)" : server.Name)}" +
                              $"{(server.Enabled ? string.Empty : " [已停用]")} · {server.DescribeTarget()}")
            .ToList();
        ExternalMcpListBox.SelectedIndex = selectIndex;
        _loadingExternalMcp = wasLoading;
        UpdateExternalMcpSelectionState();
    }

    private ExternalMcpServerConfig? SelectedExternalMcpServer()
    {
        var index = ExternalMcpListBox.SelectedIndex;
        return index >= 0 && index < _config.ExternalMcpServers.Count
            ? _config.ExternalMcpServers[index]
            : null;
    }

    private void UpdateExternalMcpSelectionState()
    {
        var selected = SelectedExternalMcpServer();
        var wasLoading = _loadingExternalMcp;
        _loadingExternalMcp = true;
        ExternalMcpEnabledBox.IsChecked = selected?.Enabled ?? false;
        ExternalMcpEnabledBox.IsEnabled = selected is not null;
        TestExternalMcpButton.IsEnabled = selected is not null;
        RemoveExternalMcpButton.IsEnabled = selected is not null;
        _loadingExternalMcp = wasLoading;
    }

    private void ExternalMcpListBox_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_loadingExternalMcp)
        {
            return;
        }

        ExternalMcpStatus.Text = string.Empty;
        UpdateExternalMcpSelectionState();
    }

    private void ExternalMcpEnabledBox_Changed(object? sender, RoutedEventArgs e)
    {
        if (_loadingExternalMcp)
        {
            return;
        }

        var selected = SelectedExternalMcpServer();
        if (selected is null)
        {
            return;
        }

        selected.Enabled = ExternalMcpEnabledBox.IsChecked == true;
        RefreshExternalMcpList(ExternalMcpListBox.SelectedIndex);
        ExternalMcpStatus.Text = selected.Enabled ? "已启用（保存设置后生效）。" : "已停用（保存设置后生效）。";
    }

    private void RemoveExternalMcp_Click(object? sender, RoutedEventArgs e)
    {
        var index = ExternalMcpListBox.SelectedIndex;
        if (index < 0 || index >= _config.ExternalMcpServers.Count)
        {
            return;
        }

        _config.ExternalMcpServers.RemoveAt(index);
        var next = _config.ExternalMcpServers.Count == 0
            ? -1
            : Math.Min(index, _config.ExternalMcpServers.Count - 1);
        _loadingExternalMcp = true;
        RefreshExternalMcpList(next);
        _loadingExternalMcp = false;
        UpdateExternalMcpSelectionState();
        ExternalMcpStatus.Text = "已删除（保存设置后生效）。";
    }

    private async void TestExternalMcp_Click(object? sender, RoutedEventArgs e)
    {
        var server = SelectedExternalMcpServer();
        if (server is null)
        {
            ExternalMcpStatus.Text = "请先在列表中选择一个服务。";
            return;
        }

        TestExternalMcpButton.IsEnabled = false;
        ExternalMcpStatus.Text = "正在测试连接…";
        try
        {
            var result = await ExternalMcpClient.TestAsync(server);
            ExternalMcpStatus.Text = result.Message;
        }
        catch (Exception ex)
        {
            ExternalMcpStatus.Text = "连接失败：" + ex.Message;
        }
        finally
        {
            TestExternalMcpButton.IsEnabled = SelectedExternalMcpServer() is not null;
        }
    }

    private void ImportExternalMcpJson_Click(object? sender, RoutedEventArgs e)
    {
        var json = ExternalMcpJsonBox.Text ?? string.Empty;
        if (string.IsNullOrWhiteSpace(json))
        {
            ExternalMcpJsonStatus.Text = "请先粘贴 MCP 配置 JSON。";
            return;
        }

        try
        {
            var parsed = McpConfigImporter.Parse(json);

            var added = 0;
            var updated = 0;
            foreach (var incoming in parsed.Servers)
            {
                var existing = _config.ExternalMcpServers.FirstOrDefault(server =>
                    string.Equals(server.Name, incoming.Name, StringComparison.OrdinalIgnoreCase));
                if (existing is null)
                {
                    _config.ExternalMcpServers.Add(incoming);
                    added++;
                }
                else
                {
                    existing.Transport = incoming.Transport;
                    existing.Url = incoming.Url;
                    existing.Command = incoming.Command;
                    existing.Args = incoming.Args;
                    existing.Env = incoming.Env;
                    existing.Token = incoming.Token;
                    existing.Enabled = incoming.Enabled;
                    updated++;
                }
            }

            var selectIndex = _config.ExternalMcpServers.Count - 1;
            _loadingExternalMcp = true;
            RefreshExternalMcpList(selectIndex);
            _loadingExternalMcp = false;
            UpdateExternalMcpSelectionState();

            ExternalMcpJsonBox.Text = string.Empty;
            var warnings = parsed.Warnings.Count > 0 ? "；提示：" + string.Join("；", parsed.Warnings) : string.Empty;
            ExternalMcpJsonStatus.Text = $"已导入 {parsed.Servers.Count} 个 MCP 服务（新增 {added}、更新 {updated}）{warnings}。保存设置后生效。";
        }
        catch (Exception ex)
        {
            ExternalMcpJsonStatus.Text = "导入失败：" + ex.Message;
        }
    }

    private async void RetrieveAiModels_Click(object? sender, RoutedEventArgs e)
    {
        var url = (AiBaseUrlBox.Text ?? string.Empty).Trim();
        var key = (AiApiKeyBox.Text ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(url) || string.IsNullOrWhiteSpace(key))
        {
            AiStatus.Text = "请先填写 URL 和 API Key。";
            return;
        }

        RetrieveAiModelsButton.IsEnabled = false;
        AiStatus.Text = "正在检索模型…";
        try
        {
            using var client = new OpenAiClient();
            var models = await client.ListModelsAsync(url, key);
            AiModelBox.ItemsSource = models;
            AiStatus.Text = models.Count > 0 ? $"已列出 {models.Count} 个模型。" : "未返回任何模型。";
        }
        catch (Exception ex)
        {
            AiStatus.Text = "检索失败：" + ex.Message;
        }
        finally
        {
            RetrieveAiModelsButton.IsEnabled = true;
        }
    }

    private async void TestAiConnection_Click(object? sender, RoutedEventArgs e)
    {
        var url = (AiBaseUrlBox.Text ?? string.Empty).Trim();
        var key = (AiApiKeyBox.Text ?? string.Empty).Trim();
        var model = (AiModelBox.Text ?? string.Empty).Trim();

        TestAiButton.IsEnabled = false;
        AiStatus.Text = "正在测试连接…";
        try
        {
            using var client = new OpenAiClient();
            AiStatus.Text = await client.TestConnectionAsync(url, key, string.IsNullOrWhiteSpace(model) ? null : model);
        }
        catch (Exception ex)
        {
            AiStatus.Text = "测试失败：" + ex.Message;
        }
        finally
        {
            TestAiButton.IsEnabled = true;
        }
    }

    private void UpdateApiHint()
    {
        var baseUrl = _apiBaseProvider();
        ApiHint.Text = $"Agent 调用示例：curl -H \"X-Auth-Token: <token>\" {baseUrl}/api/tasks?range=today";
    }

    // ===== Token / 复制 =====

    private async void CopyToken_Click(object? sender, RoutedEventArgs e)
        => await CopyToClipboardAsync(ApiTokenBox.Text ?? string.Empty, "Token");

    private async void RegenerateToken_Click(object? sender, RoutedEventArgs e)
    {
        if (await ConfirmAsync("确认", "重新生成 Token 后，旧的 Token 将立即失效，需要重新告知所有调用方。确定重新生成？"))
        {
            ApiTokenBox.Text = Guid.NewGuid().ToString("N");
        }
    }

    private void RegenerateMcpToken_Click(object? sender, RoutedEventArgs e)
    {
        McpTokenBox.Text = Guid.NewGuid().ToString("N");
    }

    private async void CopySkillDoc_Click(object? sender, RoutedEventArgs e)
    {
        var endpoint = $"http://{SelectedMcpAddresses()[0].Address}:{DraftMcpPort()}/mcp";
        var text = McpDocsProvider.BuildSkillDoc(endpoint, DraftMcpToken());
        await CopyToClipboardAsync(text, "Skill 文档");
    }

    private async void CopyMcpConfig_Click(object? sender, RoutedEventArgs e)
    {
        // 兼容入口：默认复制第一个选中地址的独立 JSON（主按钮已改为按地址逐个复制）
        var first = SelectedMcpAddresses()[0];
        var text = McpClientConfig.BuildForAddress(first.Address, DraftMcpPort(), DraftMcpToken());
        await CopyToClipboardAsync(text, "MCP 配置 JSON");
    }

    /// <summary>
    /// 复制：优先直接写系统剪贴板（一键到位，不需要用户再按 Ctrl+C）；
    /// 剪贴板不可用时（极少数平台 / 权限问题）才退回「弹窗全选手动复制」的稳妥方式。
    /// </summary>
    private async Task CopyToClipboardAsync(string text, string label)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        try
        {
            if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
            {
                await clipboard.SetTextAsync(text);
                if (McpCopyStatus is { } status)
                {
                    status.Text = $"{label} 已复制到剪贴板";
                }
                return;
            }
        }
        catch
        {
            // 落入下面的弹窗兜底
        }

        await ShowCopyDialogAsync(text, label);
    }

    private async Task ShowCopyDialogAsync(string text, string label)
    {
        var box = new TextBox
        {
            Text = text,
            IsReadOnly = true,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            Height = 220,
            FontFamily = new FontFamily("Consolas,Microsoft YaHei")
        };
        var close = new Button { Content = "关闭", MinWidth = 72 };
        var win = new Window
        {
            Title = $"复制{label}",
            Width = 520,
            Height = 340,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            CanResize = true,
            Content = new StackPanel
            {
                Margin = new Thickness(12),
                Spacing = 8,
                Children =
                {
                    new TextBlock { Text = $"以下为{label}内容，已全选，按 Ctrl+C 复制：", TextWrapping = TextWrapping.Wrap },
                    box,
                    new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        HorizontalAlignment = HorizontalAlignment.Right,
                        Children = { close }
                    }
                }
            }
        };

        close.Click += (_, _) => win.Close();
        win.Opened += (_, _) => { box.Focus(); box.SelectAll(); };
        await win.ShowDialog(this);
    }

    // ===== 备份 =====

    private async void BackupNow_Click(object? sender, RoutedEventArgs e)
    {
        BackupNowButton.IsEnabled = false;
        try
        {
            var result = await _backupService.RunBackupAsync();
            var sb = new StringBuilder();
            sb.AppendLine("备份完成！");
            if (!string.IsNullOrWhiteSpace(result.LocalPath))
            {
                sb.AppendLine($"本地文件：{result.LocalPath}");
            }

            if (result.WebDavUploaded)
            {
                sb.AppendLine($"WebDAV：已上传到 {result.WebDavRemotePath}");
            }
            else if (string.IsNullOrWhiteSpace(_config.WebDavUrl))
            {
                sb.AppendLine("WebDAV：未配置，仅保存到本地。");
            }

            if (result.Errors.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("以下步骤失败：");
                foreach (var err in result.Errors)
                {
                    sb.AppendLine($"- {err}");
                }
            }

            await ShowInfoAsync("备份", sb.ToString());
        }
        catch (Exception ex)
        {
            AppLog.Error(ex, "SettingsWindow.BackupNow");
            await ShowInfoAsync("备份失败", ex.Message);
        }
        finally
        {
            BackupNowButton.IsEnabled = true;
        }
    }

    // ===== WebDAV 备份 =====

    private (string Url, string User, string Password, string Dir) CurrentWebDavValues()
        => ((WebDavUrlBox.Text ?? string.Empty).Trim(),
            (WebDavUserBox.Text ?? string.Empty).Trim(),
            WebDavPasswordBox.Text ?? string.Empty,
            (WebDavDirBox.Text ?? string.Empty).Trim());

    /// <summary>拉取目录：留空时回退到备份目录（与旧配置兼容）。</summary>
    private string CurrentWebDavPullDir()
    {
        var pull = (WebDavPullDirBox.Text ?? string.Empty).Trim();
        return pull.Length > 0 ? pull : (WebDavDirBox.Text ?? string.Empty).Trim();
    }

    private async void TestWebDav_Click(object? sender, RoutedEventArgs e)
    {
        TestWebDavButton.IsEnabled = false;
        WebDavTestStatus.Text = "正在测试连接…";
        try
        {
            var (url, user, password, dir) = CurrentWebDavValues();
            var result = await _backupService.TestWebDavAsync(url, user, password, dir);
            WebDavTestStatus.Text = result.Message;
            if (result.Ok)
            {
                await RefreshWebDavBackupsAsync();
            }
        }
        catch (Exception ex)
        {
            WebDavTestStatus.Text = "连接失败：" + ex.Message;
        }
        finally
        {
            TestWebDavButton.IsEnabled = true;
        }
    }

    private async void RefreshWebDavBackups_Click(object? sender, RoutedEventArgs e)
    {
        await RefreshWebDavBackupsAsync();
    }

    private async Task RefreshWebDavBackupsAsync()
    {
        var (url, user, password, dir) = CurrentWebDavValues();
        if (url.Length == 0)
        {
            WebDavImportStatus.Text = "请先填写 WebDAV 地址。";
            return;
        }

        RefreshWebDavButton.IsEnabled = false;
        WebDavImportStatus.Text = "正在读取远端备份列表…";
        try
        {
            var entries = await _backupService.ListWebDavBackupsAsync(url, user, password, CurrentWebDavPullDir());
            _webDavBackups = entries;
            WebDavBackupCombo.ItemsSource = entries.Select(entry => entry.DisplayText).ToList();
            if (entries.Count > 0)
            {
                WebDavBackupCombo.SelectedIndex = 0;
                WebDavImportStatus.Text = $"共找到 {entries.Count} 个远端备份（最新在前）。";
            }
            else
            {
                WebDavImportStatus.Text = "远端目录里还没有备份文件。";
            }
        }
        catch (Exception ex)
        {
            _webDavBackups = [];
            WebDavBackupCombo.ItemsSource = null;
            WebDavImportStatus.Text = "读取失败：" + ex.Message;
        }
        finally
        {
            RefreshWebDavButton.IsEnabled = true;
        }
    }

    private async void ImportWebDavMerge_Click(object? sender, RoutedEventArgs e)
    {
        await ImportSelectedWebDavBackupAsync(replaceExisting: false);
    }

    private async void ImportWebDavRestore_Click(object? sender, RoutedEventArgs e)
    {
        var ok = await ConfirmAsync(
            "覆盖导入",
            "确定要用所选备份覆盖当前全部任务吗？\n当前所有任务会被清空，然后替换为该备份里的内容，且无法撤销。");
        if (!ok)
        {
            return;
        }

        await ImportSelectedWebDavBackupAsync(replaceExisting: true);
    }

    private async Task ImportSelectedWebDavBackupAsync(bool replaceExisting)
    {
        var index = WebDavBackupCombo.SelectedIndex;
        if (index < 0 || index >= _webDavBackups.Count)
        {
            WebDavImportStatus.Text = "请先刷新列表并选择一个备份文件。";
            return;
        }

        var entry = _webDavBackups[index];
        var (url, user, password, dir) = CurrentWebDavValues();
        ImportWebDavMergeButton.IsEnabled = false;
        ImportWebDavRestoreButton.IsEnabled = false;
        WebDavImportStatus.Text = replaceExisting ? "正在拉取并覆盖导入…" : "正在拉取并合并导入…";
        try
        {
            var count = await _backupService.ImportWebDavBackupAsync(entry, replaceExisting, url, user, password, CurrentWebDavPullDir());
            TasksImported?.Invoke();
            WebDavImportStatus.Text = replaceExisting
                ? $"已覆盖导入 {entry.Name}：共 {count} 条任务。"
                : $"已合并导入 {entry.Name}：新增 {count} 条任务。";
        }
        catch (Exception ex)
        {
            AppLog.Error(ex, "SettingsWindow.ImportWebDavBackup");
            WebDavImportStatus.Text = "导入失败：" + ex.Message;
        }
        finally
        {
            ImportWebDavMergeButton.IsEnabled = true;
            ImportWebDavRestoreButton.IsEnabled = true;
        }
    }

    private void OpenBackupFolder_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            var dir = BackupService.GetBackupDirectory();
            if (!System.IO.Directory.Exists(dir))
            {
                System.IO.Directory.CreateDirectory(dir);
            }

            OpenExternal(dir);
        }
        catch (Exception ex)
        {
            _ = ShowInfoAsync("错误", $"打开文件夹失败：{ex.Message}");
        }
    }

    private async void ExportJson_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "导出任务 JSON",
                SuggestedFileName = $"micaagenda-tasks-{DateTime.Now:yyyyMMdd}.json",
                DefaultExtension = "json",
                FileTypeChoices = new[] { new FilePickerFileType("JSON 文件") { Patterns = new[] { "*.json" } } }
            });

            if (file is null)
            {
                return;
            }

            var json = _backupService.ExportYearJson(DateTime.Now.Year);
            var path = file.Path.LocalPath;
            await System.IO.File.WriteAllTextAsync(path, json, new UTF8Encoding(false));
            await ShowInfoAsync("导出成功", $"已导出到：{path}");
        }
        catch (Exception ex)
        {
            AppLog.Error(ex, "SettingsWindow.ExportJson");
            await ShowInfoAsync("导出失败", ex.Message);
        }
    }

    private async void ImportJson_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "导入任务 JSON",
                AllowMultiple = false,
                FileTypeFilter = new[] { new FilePickerFileType("JSON 文件") { Patterns = new[] { "*.json" } } }
            });

            var file = files.FirstOrDefault();
            if (file is null)
            {
                return;
            }

            var json = await System.IO.File.ReadAllTextAsync(file.Path.LocalPath);
            var added = _backupService.ImportJson(json);
            TasksImported?.Invoke();
            await ShowInfoAsync("导入完成", $"新增 {added} 条任务。");
        }
        catch (Exception ex)
        {
            AppLog.Error(ex, "SettingsWindow.ImportJson");
            await ShowInfoAsync("导入失败", ex.Message);
        }
    }

    // ===== 重置 =====

    private async void DeleteAllTasks_Click(object? sender, RoutedEventArgs e)
    {
        DeleteAllTasksButton.IsEnabled = false;
        try
        {
            var ok = await ConfirmAsync(
                "一键删除所有任务",
                "确定要删除数据库中的所有任务吗？\n本操作会清空今日 / 本周 / 日历格 / 备份里的全部任务，且无法恢复。\n继续之前请确认这些任务不再需要。");
            if (!ok)
            {
                return;
            }

            var count = DeleteAllTasksRequested?.Invoke() ?? 0;
            DeleteAllTasksStatus.Text = $"已删除 {count} 条任务。请点保存以应用其他修改（或直接关闭）。";
        }
        finally
        {
            DeleteAllTasksButton.IsEnabled = true;
        }
    }

    // ===== 节假日 =====

    private async Task LoadHolidayStatusAsync()
    {
        try
        {
            var status = await _holidayService.GetCacheStatusAsync();
            if (!status.HasCacheFile && status.OnlineYears.Count == 0)
            {
                HolidayStatusText.Text = "尚未联网拉取过节假日数据（首次启动会拉一次）。";
            }
            else
            {
                var years = status.OnlineYears.Count == 0
                    ? "（从未成功联网过，仅本地缓存/兜底）"
                    : string.Join("、", status.OnlineYears.OrderBy(y => y)) + " 年";
                var sizeKb = status.CacheFileSize / 1024.0;
                HolidayStatusText.Text =
                    $"数据源：{(string.IsNullOrEmpty(status.Source) ? "本地兜底 + 缓存" : status.Source)}\n" +
                    $"已联网拉取的年份：{years}\n" +
                    $"上次更新：{status.UpdatedAt:yyyy-MM-dd HH:mm}\n" +
                    $"缓存大小：{sizeKb:F1} KB";
            }

            HolidayRefreshStatus.Text = string.Empty;
        }
        catch (Exception ex)
        {
            HolidayStatusText.Text = "读取节假日缓存失败：" + ex.Message;
        }
    }

    private async void HolidayRefreshNow_Click(object? sender, RoutedEventArgs e)
    {
        HolidayRefreshNowButton.IsEnabled = false;
        HolidayRefreshStatus.Text = "正在刷新…";
        try
        {
            await _holidayService.LoadAndRefreshAsync(DateTime.Now.Year);
            HolidayRefreshStatus.Text = "刷新完成 ✓";
            HolidayRefreshRequested?.Invoke();
            await LoadHolidayStatusAsync();
        }
        catch (Exception ex)
        {
            HolidayRefreshStatus.Text = "刷新失败：" + ex.Message;
        }
        finally
        {
            HolidayRefreshNowButton.IsEnabled = true;
        }
    }

    private void HolidayClearCache_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            _holidayService.ClearCache();
            HolidayRefreshStatus.Text = "本地缓存已清空。下次切换年份时会重新联网拉取。";
            _ = LoadHolidayStatusAsync();
        }
        catch (Exception ex)
        {
            HolidayRefreshStatus.Text = "清空失败：" + ex.Message;
        }
    }

    // ===== 取消 / 保存 =====

    private void Cancel_Click(object? sender, RoutedEventArgs e) => Close();

    private async void Save_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            await SaveCoreAsync();
        }
        catch (Exception ex)
        {
            AppLog.Error(ex, "SettingsWindow.Save");
            await ShowInfoAsync("错误", $"保存设置时出错：{ex.Message}");
        }
    }

    private async Task SaveCoreAsync()
    {
        if (!int.TryParse((ApiPortBox.Text ?? string.Empty).Trim(), out var port) || port <= 0 || port > 65535)
        {
            await ShowInfoAsync("输入错误", "端口必须是 1-65535 之间的数字");
            return;
        }

        var timeText = (ReminderTimeBox.Text ?? string.Empty).Trim();
        if (ReminderEnabledBox.IsChecked == true && !TimeOnly.TryParse(timeText, out _))
        {
            await ShowInfoAsync("输入错误", "汇总时间格式应为 HH:mm，例如 09:00");
            return;
        }

        var overdueWarnTimeText = (OverdueWarnTimeBox.Text ?? string.Empty).Trim();
        if (OverdueWarnEnabledBox.IsChecked == true && !TimeOnly.TryParse(overdueWarnTimeText, out _))
        {
            await ShowInfoAsync("输入错误", "逾期预警时间格式应为 HH:mm，例如 21:00");
            return;
        }

        if (ReminderEnabledBox.IsChecked == true
            && OverdueWarnEnabledBox.IsChecked == true
            && TimeOnly.TryParse(timeText, out var digestAt)
            && TimeOnly.TryParse(overdueWarnTimeText, out var warnAt)
            && warnAt <= digestAt)
        {
            // 预警是「当天快过完了还没做完」的催办，排得比汇总还早就失去意义了。
            await ShowInfoAsync("输入错误", "逾期预警时间应当晚于汇总时间（例如汇总 09:00、预警 21:00）。");
            return;
        }

        var backupTimeText = (BackupTimeBox.Text ?? string.Empty).Trim();
        if (BackupEnabledBox.IsChecked == true && !TimeOnly.TryParse(backupTimeText, out _))
        {
            await ShowInfoAsync("输入错误", "备份时间格式应为 HH:mm，例如 23:00");
            return;
        }

        var webDavUrlText = (WebDavUrlBox.Text ?? string.Empty).Trim();
        if (webDavUrlText.Length > 0
            && (!Uri.TryCreate(webDavUrlText, UriKind.Absolute, out var webDavUri)
                || (webDavUri.Scheme != Uri.UriSchemeHttp && webDavUri.Scheme != Uri.UriSchemeHttps)))
        {
            await ShowInfoAsync("输入错误", "WebDAV 地址需要以 http:// 或 https:// 开头（留空表示仅本地备份）。");
            return;
        }

        if (!int.TryParse((McpPortBox.Text ?? string.Empty).Trim(), out var mcpPort) || mcpPort <= 0 || mcpPort > 65535)
        {
            await ShowInfoAsync("输入错误", "MCP 端口必须是 1-65535 之间的数字");
            return;
        }

        if (!IsValidWebhookUrl(FeishuWebhookBox.Text) || !IsValidWebhookUrl(WeComWebhookBox.Text))
        {
            await ShowInfoAsync("输入错误", "飞书 / 企业微信 webhook 必须是 http:// 或 https:// 开头的完整地址（留空表示不启用）。");
            return;
        }

        _config.ApiEnabled = ApiEnabledBox.IsChecked == true;
        _config.ApiPort = port;
        _config.ApiToken = (ApiTokenBox.Text ?? string.Empty).Trim();
        _config.ReminderEnabled = ReminderEnabledBox.IsChecked == true;
        _config.ReminderTime = timeText;
        _config.OverdueWarnEnabled = OverdueWarnEnabledBox.IsChecked == true;
        _config.OverdueWarnTime = overdueWarnTimeText;
        _config.FeishuWebhook = (FeishuWebhookBox.Text ?? string.Empty).Trim();
        _config.WeComWebhook = (WeComWebhookBox.Text ?? string.Empty).Trim();
        _config.BackupEnabled = BackupEnabledBox.IsChecked == true;
        _config.BackupTime = backupTimeText;
        _config.WebDavUrl = (WebDavUrlBox.Text ?? string.Empty).Trim();
        _config.WebDavUsername = (WebDavUserBox.Text ?? string.Empty).Trim();
        _config.WebDavPassword = WebDavPasswordBox.Text ?? string.Empty;
        _config.WebDavDirectory = (WebDavDirBox.Text ?? string.Empty).Trim();
        _config.WebDavPullDirectory = (WebDavPullDirBox.Text ?? string.Empty).Trim();
        _config.McpEnabled = McpEnabledBox.IsChecked == true;
        _config.McpPort = mcpPort;
        _config.McpToken = (McpTokenBox.Text ?? string.Empty).Trim();
        _config.McpAddresses = SelectedMcpAddresses().Select(candidate => candidate.Address).ToList();
        _config.EmbedDesktop = true;
        _config.LockWindow = LockWindowBox.IsChecked == true;
        if (!double.TryParse((AiTemperatureBox.Text ?? string.Empty).Trim(), NumberStyles.Float,
                CultureInfo.InvariantCulture, out var aiTemperature) || aiTemperature < 0 || aiTemperature > 2)
        {
            await ShowInfoAsync("输入错误", "AI 温度必须是 0~2 之间的数字（例如 0.7）。");
            return;
        }

        foreach (var server in _config.ExternalMcpServers)
        {
            if (string.IsNullOrWhiteSpace(server.Name))
            {
                await ShowInfoAsync("输入错误", "外部 MCP 服务的名称不能为空。");
                return;
            }

            if (_config.ExternalMcpServers.Count(x => string.Equals(x.Name, server.Name, StringComparison.OrdinalIgnoreCase)) > 1)
            {
                await ShowInfoAsync("输入错误", $"外部 MCP 服务名称重复：{server.Name}（名称必须唯一）。");
                return;
            }

            if (server.IsStdio)
            {
                if (string.IsNullOrWhiteSpace(server.Command))
                {
                    await ShowInfoAsync("输入错误", $"外部 MCP 服务「{server.Name}」使用 stdio 传输时必须填写启动命令。");
                    return;
                }
            }
            else if (!Uri.TryCreate(server.Url, UriKind.Absolute, out var extUri)
                     || (extUri.Scheme != Uri.UriSchemeHttp && extUri.Scheme != Uri.UriSchemeHttps))
            {
                await ShowInfoAsync("输入错误", $"外部 MCP 服务「{server.Name}」的 HTTP 地址需要以 http:// 或 https:// 开头。");
                return;
            }
        }

        _config.AiEnabled = AiEnabledBox.IsChecked == true;
        _config.AiBaseUrl = (AiBaseUrlBox.Text ?? string.Empty).Trim();
        _config.AiApiKey = (AiApiKeyBox.Text ?? string.Empty).Trim();
        _config.AiModel = (AiModelBox.Text ?? string.Empty).Trim();
        _config.AiAutoCompleteUrl = AiAutoCompleteUrlBox.IsChecked == true;
        _config.AiThinkingEnabled = AiThinkingBox.IsChecked == true;
        _config.AiTemperature = Math.Round(aiTemperature, 2);

        // 开机启动相关要在关窗之前办完：登记计划任务需要管理员授权，只有窗口还在才能把
        // UAC 授权框挂到正确的父窗口上，也才有机会在失败时回滚，而不是留下「勾着但没生效」的假象。
        if (OperatingSystem.IsWindows())
        {
            var newAutoStart = AutoStartBox.IsChecked == true;
            var newHighPriority = HighPriorityBox.IsChecked == true;
            var startupNotes = await ApplyStartupOptionsAsync(newAutoStart, newHighPriority);

            if (newHighPriority && !HighPriorityStartupService.IsEnabled())
            {
                // 计划任务最终没登记成功：把选项退回关闭，并如实说明原因
                newHighPriority = false;
                HighPriorityBox.IsChecked = false;
                await ShowInfoAsync("高优先级启动未生效", string.Join("\n\n", startupNotes));
            }
            else if (startupNotes.Count > 0)
            {
                await ShowInfoAsync("开机启动", string.Join("\n", startupNotes));
            }

            _config.AutoStart = newAutoStart;
            _config.HighPriorityStartup = newHighPriority;
        }

        if (!TryApplyReportValues(showErrors: true))
        {
            return;
        }

        _config.AutoCheckUpdate = AutoCheckUpdateBox.IsChecked == true;
        // 勾上就记今天、取消就清掉：这样「今日内不再提示」是用户随时能撤回的，
        // 不会到了明天还得再去改配置。
        _config.UpdateSkipDate = SkipUpdateTodayBox.IsChecked == true
            ? DateTime.Today.ToString("yyyy-MM-dd")
            : string.Empty;
        // 前缀按原样存：合法性交给 UpdateService.BuildDownloadUrl 判断（无效就忽略、退回直连），
        // 这样用户填错了也不会连"检查更新"都用不了。
        _config.UpdateMirrorPrefix = (UpdateMirrorBox.Text ?? string.Empty).Trim();

        await _configStore.SaveAsync(_config);
        ApplyRequested?.Invoke(_config);
        Close();
    }

    /// <summary>
    /// 落实开机启动相关选项，返回需要提示给用户的说明（一切正常时返回空列表）。
    /// 「高优先级启动」要登记计划任务，这一步必须有管理员权限：先在普通权限下试一次，
    /// 被拒绝就弹 UAC 再试一次；用户取消授权、或最终没登记成功，都会如实返回，绝不静默吞掉。
    /// </summary>
    private async Task<List<string>> ApplyStartupOptionsAsync(bool autoStart, bool highPriority)
    {
        var notes = new List<string>();
        if (!OperatingSystem.IsWindows())
        {
            return notes;
        }

        // 先办「高优先级开机任务」：它登记成功的话就已经包办开机启动了，
        // 决定了下面注册表那条到底写不写（两条都在 = 开机被拉起两个实例）。
        try
        {
            if (highPriority)
            {
                // 先把当前进程的优先级提上去：这一步不需要任何权限、立刻生效。
                // 启动瞬间用 High，15 秒后自动回落到 AboveNormal 常驻（见 ApplyProcessPriorityWithFallback）。
                HighPriorityStartupService.ApplyProcessPriorityWithFallback(true);

                // 登记任务要起 schtasks、可能弹 UAC：放到线程池，别堵住界面线程。
                var result = await Task.Run(EnableHighPriorityTask);
                if (!result.TaskRegistered)
                {
                    notes.Add(result.Message
                        + "\n\n本次运行期间程序仍会以高优先级运行，但做不到「开机自动启动」。"
                        + "\n如果只是想在开机时自动启动，可以改用「开机自启动」（不需要管理员权限）。");
                }
            }
            else
            {
                var result = await Task.Run(DisableHighPriorityTask);
                if (result.Status is HighPriorityStartupService.SetupStatus.Failed
                    or HighPriorityStartupService.SetupStatus.Cancelled
                    or HighPriorityStartupService.SetupStatus.NeedsElevation)
                {
                    notes.Add(result.Message);
                }
            }
        }
        catch (Exception ex)
        {
            AppLog.Error(ex, "HighPriorityStartupService");
            notes.Add("设置高优先级启动失败：" + ex.Message);
        }

        var taskRegistered = await Task.Run(HighPriorityStartupService.IsEnabled);

        // 开机启动只留一条路径（见 StartupPlan）：计划任务已经登记时，
        // 注册表那条既不再写、也要把旧的清掉 —— 留着就会在登录时被拉起两个实例。
        try
        {
            AutoStartService.SetEnabled(StartupPlan.ShouldWriteRunKey(autoStart, taskRegistered));
        }
        catch (Exception ex)
        {
            AppLog.Error(ex, "AutoStartService");
            notes.Add("写入开机自启注册表项失败：" + ex.Message);
        }

        await RefreshHighPriorityStatusAsync(taskRegistered);
        return notes;
    }

    /// <summary>登记高优先级开机任务（Windows 专属，调用点必须已判断平台）。</summary>
    [SupportedOSPlatform("windows")]
    private static HighPriorityStartupService.SetupResult EnableHighPriorityTask()
        => HighPriorityStartupService.Enable(allowElevation: true);

    /// <summary>移除高优先级开机任务（Windows 专属，调用点必须已判断平台）。</summary>
    [SupportedOSPlatform("windows")]
    private static HighPriorityStartupService.SetupResult DisableHighPriorityTask()
        => HighPriorityStartupService.Disable(allowElevation: true);

    /// <summary>
    /// 显示开机任务的真实状态：直接查询任务计划程序，而不是读配置里的「愿望值」。
    /// 查询要起一个 schtasks 进程，放到线程池里做，避免拖慢设置窗口打开。
    /// </summary>
    private async Task RefreshHighPriorityStatusAsync(bool? known = null)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        try
        {
            // 刚查过的就不要再起一次 schtasks 了（查询要拉起一个进程）。
            var registered = known ?? await Task.Run(HighPriorityStartupService.IsEnabled);
            HighPriorityStatus.Text = registered
                ? "开机任务：已登记（开机后会以高优先级启动）"
                : "开机任务：未登记（勾选并保存后会请求管理员授权登记）";
        }
        catch (Exception ex)
        {
            AppLog.Error(ex, "SettingsWindow.RefreshHighPriorityStatus");
        }
    }

    // ===== 工具方法 =====

    private static bool IsValidWebhookUrl(string? text)
        => string.IsNullOrWhiteSpace(text) || IsHttpUrl(text.Trim());

    private static bool IsHttpUrl(string text)
        => Uri.TryCreate(text, UriKind.Absolute, out var uri)
           && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);

    private static void OpenExternal(string pathOrUrl)
    {
        try
        {
            Process.Start(new ProcessStartInfo(pathOrUrl) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            AppLog.Error(ex, "SettingsWindow.OpenExternal");
        }
    }

    /// <summary>信息提示对话框（替代 WPF MessageBox）。</summary>
    private async Task ShowInfoAsync(string title, string message)
    {
        var ok = new Button { Content = "确定", MinWidth = 72 };
        var win = new Window
        {
            Title = title,
            Width = 420,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            CanResize = false,
            Content = new StackPanel
            {
                Margin = new Thickness(16),
                Spacing = 14,
                Children =
                {
                    new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
                    new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        HorizontalAlignment = HorizontalAlignment.Right,
                        Children = { ok }
                    }
                }
            }
        };

        ok.Click += (_, _) => win.Close();
        await win.ShowDialog(this);
    }

    // ===== 版本更新 =====

    /// <summary>用户是不是选了「今日内不再提示更新」。</summary>
    private bool IsUpdateSkippedToday() =>
        string.Equals(_config.UpdateSkipDate, DateTime.Today.ToString("yyyy-MM-dd"), StringComparison.Ordinal);

    private async void CheckUpdate_Click(object? sender, RoutedEventArgs e)
    {
        if (UpdateCheckRequested is null)
        {
            UpdateStatusText.Text = "更新服务不可用";
            return;
        }

        CheckUpdateButton.IsEnabled = false;
        UpdateStatusText.Text = "正在检查…";
        try
        {
            // 手动点击不受「今日内不再提示」影响：用户主动问的，就必须如实回答。
            // progress 把主窗体更新流程的"阶段"（正在检查 / 正在后台下载…）实时同步到状态栏，
            // 否则静默下载期间状态栏一直停在"正在检查…"，用户会误以为卡住。
            var progress = new Progress<string>(msg => UpdateStatusText.Text = msg);
            UpdateStatusText.Text = await UpdateCheckRequested(progress);
            // 手动检查返回的「已是最新」也要有回执；发现新版本时主窗体负责后续的下载与重启提示。
            _config.UpdateSkipDate = SkipUpdateTodayBox.IsChecked == true
                ? DateTime.Today.ToString("yyyy-MM-dd")
                : string.Empty;
        }
        catch (Exception ex)
        {
            AppLog.Error(ex, "SettingsWindow.CheckUpdate");
            UpdateStatusText.Text = "检查更新失败：" + ex.Message;
        }
        finally
        {
            CheckUpdateButton.IsEnabled = true;
        }
    }

    /// <summary>确认对话框（替代 WPF MessageBox YesNo/OKCancel）。</summary>
    private async Task<bool> ConfirmAsync(string title, string message)
    {
        var result = false;
        var yes = new Button { Content = "确定", MinWidth = 72 };
        var no = new Button { Content = "取消", MinWidth = 72 };
        var win = new Window
        {
            Title = title,
            Width = 420,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            CanResize = false,
            Content = new StackPanel
            {
                Margin = new Thickness(16),
                Spacing = 14,
                Children =
                {
                    new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
                    new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        HorizontalAlignment = HorizontalAlignment.Right,
                        Spacing = 8,
                        Children = { yes, no }
                    }
                }
            }
        };

        yes.Click += (_, _) => { result = true; win.Close(); };
        no.Click += (_, _) => { result = false; win.Close(); };
        await win.ShowDialog(this);
        return result;
    }

    // ===== 左侧固定目录：点击跳转 + 滚动时高亮当前章节 =====

    /// <summary>目录 Tag → 对应卡片。顺序就是目录顺序，滚动高亮也按它从上往下找。</summary>
    private static readonly (string Tag, string CardName)[] NavMap =
    [
        ("api", nameof(CardApi)),
        ("reminder", nameof(CardReminder)),
        ("report", nameof(CardReport)),
        ("backup", nameof(CardBackup)),
        ("mcp", nameof(CardMcp)),
        ("desktop", nameof(CardDesktop)),
        ("update", nameof(CardUpdate)),
        ("holiday", nameof(CardHoliday)),
        ("reset", nameof(CardReset))
    ];

    private Button? _activeNav;

    /// <summary>点击目录：把对应卡片滚到右侧滚动区顶部（留 4px 呼吸位）。</summary>
    private void Nav_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string tag } nav
            || this.FindControl<Border>(NavNameFor(tag)) is not { } card)
        {
            return;
        }

        SetActiveNav(nav);

        var top = card.TranslatePoint(new Point(0, 0), SettingsContent)?.Y ?? 0;
        var maxY = Math.Max(0, ContentScroll.Extent.Height - ContentScroll.Viewport.Height);
        ContentScroll.Offset = new Vector(0, Math.Clamp(top - 4, 0, maxY));
    }

    /// <summary>
    /// 滚动联动高亮：以视口上 1/3 处为基准线，最后一个顶边已越过该线的章节就是当前章。
    /// 滚到最底部时直接高亮最后一项（最后一张卡片通常够不到基准线）。
    /// </summary>
    private void ContentScroll_ScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        if (TocPanel is null)
        {
            return;
        }

        var offsetY = ContentScroll.Offset.Y;
        var atBottom = offsetY + ContentScroll.Viewport.Height >= ContentScroll.Extent.Height - 1;
        var anchorY = offsetY + ContentScroll.Viewport.Height / 3.0;

        string? activeTag = atBottom ? NavMap[^1].Tag : null;
        foreach (var (tag, cardName) in NavMap)
        {
            if (this.FindControl<Border>(cardName) is not { } card)
            {
                continue;
            }

            var top = card.TranslatePoint(new Point(0, 0), SettingsContent)?.Y ?? double.MaxValue;
            if (top <= anchorY)
            {
                activeTag = tag;
            }
        }

        if (activeTag is null)
        {
            return;
        }

        var nav = TocPanel.Children.OfType<Button>().FirstOrDefault(b => b.Tag as string == activeTag);
        SetActiveNav(nav);
    }

    private static string NavNameFor(string tag)
        => NavMap.First(item => item.Tag == tag).CardName;

    private void SetActiveNav(Button? nav)
    {
        if (nav is null || ReferenceEquals(nav, _activeNav))
        {
            return;
        }

        _activeNav?.Classes.Set("active", false);
        nav.Classes.Set("active", true);
        _activeNav = nav;
    }
}
