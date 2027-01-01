using System.Windows;
using System.Windows.Controls;
using System.Net.Http;
using Microsoft.Win32;
using MicaAgenda.App.Models;
using MicaAgenda.App.Services;

namespace MicaAgenda.App;

public partial class SettingsWindow : Window
{
    private readonly AppConfig _config;
    private readonly AppConfigStore _configStore;
    private readonly Func<string> _apiBaseProvider;
    private readonly BackupService _backupService;
    private readonly ChinaHolidayService _holidayService;
    private readonly ReportService _reportService;
    private readonly List<(LocalAddressCandidate Candidate, CheckBox Box)> _mcpAddressChecks = [];
    private List<WebDavBackupEntry> _webDavBackups = [];
    private bool _guardMcpAddressChecks;

    /// <summary>
    /// 保存后触发：(更新后的配置, 保存前的配置快照)。
    /// 主窗体靠第二个参数判断"哪些设置项真的变了"——设置窗口和主窗体共用同一个 AppConfig
    /// 实例，保存时已经就地改写，只传新值的话新旧比较恒等，任何变化都判定不出来。
    /// </summary>
    public event Action<AppConfig, AppConfig>? ApplyRequested;

    /// <summary>导入任务后触发，用于刷新主界面。</summary>
    public event Action? TasksImported;

    /// <summary>手动触发节假日刷新时通知主窗体重新拉数据。</summary>
    public event Action? HolidayRefreshRequested;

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
        _ = RefreshHighPriorityStatusAsync();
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
        WebDavPasswordBox.Password = _config.WebDavPassword;
        WebDavDirBox.Text = _config.WebDavDirectory;
        WebDavPullDirBox.Text = _config.WebDavPullDirectory;
        McpEnabledBox.IsChecked = _config.McpEnabled;
        McpPortBox.Text = _config.McpPort.ToString();
        McpTokenBox.Text = string.IsNullOrWhiteSpace(_config.McpToken) ? _config.ApiToken : _config.McpToken;
        LoadMcpAddresses();
        McpPortBox.TextChanged += (_, _) => UpdateMcpEndpoint();
        McpTokenBox.TextChanged += (_, _) => UpdateMcpEndpoint();
        LockWindowBox.IsChecked = _config.LockWindow;
        AutoStartBox.IsChecked = _config.AutoStart;
        HighPriorityBox.IsChecked = _config.HighPriorityStartup;
        LoadAiValues();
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

    /// <summary>按当前选中的周期启用对应的下拉框，避免两个下拉都能选造成歧义。</summary>
    private void SyncScheduleControls()
    {
        var monthly = ReportMonthlyRadio.IsChecked == true;
        ReportDayOfWeekBox.IsEnabled = !monthly;
        ReportDayOfMonthBox.IsEnabled = monthly;
    }

    private void ReportSchedule_Changed(object sender, RoutedEventArgs e) => SyncScheduleControls();

    private void ReportPreview_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            ReportPreviewBox.Text = _reportService.Preview();
            ReportPreviewBox.Visibility = Visibility.Visible;
            ReportActionStatus.Text = "预览已生成（内容取自当前数据，未推送）。";
        }
        catch (Exception ex)
        {
            App.LogError(ex, "SettingsWindow.ReportPreview");
            ReportActionStatus.Text = "预览失败：" + ex.Message;
        }
    }

    private async void ReportSendNow_Click(object sender, RoutedEventArgs e)
    {
        // 立即发送用的是「界面上还没保存的值」，所以先把报告相关的字段写回内存配置，
        // 免得用户填了 webhook、勾了渠道，点发送却按旧配置走空渠道。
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
            ReportActionStatus.Foreground = sent
                ? System.Windows.Media.Brushes.Green
                : System.Windows.Media.Brushes.IndianRed;
        }
        catch (Exception ex)
        {
            App.LogError(ex, "SettingsWindow.ReportSendNow");
            ReportActionStatus.Text = "推送异常：" + ex.Message;
        }
        finally
        {
            ReportSendNowButton.IsEnabled = true;
        }
    }

    /// <summary>把报告相关控件的值写回 _config；返回是否通过校验。</summary>
    private bool TryApplyReportValues(bool showErrors)
    {
        var timeText = ReportTimeBox.Text.Trim();
        if (ReportEnabledBox.IsChecked == true && !TimeOnly.TryParse(timeText, out _))
        {
            if (showErrors)
            {
                MessageBox.Show(this, "报告发送时间格式应为 HH:mm，例如 18:00", "输入错误", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            else
            {
                ReportActionStatus.Text = "报告发送时间格式应为 HH:mm，例如 18:00";
            }

            return false;
        }

        var customHook = ReportCustomWebhookBox.Text.Trim();
        if (!string.IsNullOrWhiteSpace(customHook))
        {
            // 只要求是 http/https 的完整地址：内网自建的中转服务也常见，不强制 https
            var isUrl = Uri.TryCreate(customHook, UriKind.Absolute, out var parsed)
                        && (parsed.Scheme == Uri.UriSchemeHttp || parsed.Scheme == Uri.UriSchemeHttps);
            if (!isUrl)
            {
                const string message = "自定义 webhook 必须是 http:// 或 https:// 开头的完整地址。";
                if (showErrors)
                {
                    MessageBox.Show(this, message, "输入错误", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
                else
                {
                    ReportActionStatus.Text = message;
                }

                return false;
            }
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

    // ===== AI 助手 =====

    private void LoadAiValues()
    {
        AiEnabledBox.IsChecked = _config.AiEnabled;
        AiBaseUrlBox.Text = _config.AiBaseUrl;
        AiApiKeyBox.Text = _config.AiApiKey;
        AiModelBox.Text = _config.AiModel;
        AiAutoCompleteUrlBox.IsChecked = _config.AiAutoCompleteUrl;
    }

    private async void RetrieveAiModels_Click(object sender, RoutedEventArgs e)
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

    private async void TestAiConnection_Click(object sender, RoutedEventArgs e)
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
            box.Checked += (_, _) => UpdateMcpEndpoint();
            box.Unchecked += (_, _) =>
            {
                if (_guardMcpAddressChecks) return;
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
    /// 每个「启用」的网卡地址各一个复制按钮：一键复制该地址的独立 MCP JSON
    /// （单个 mcpServers 条目，不合并多个网卡）。没检测到 / 没勾选的网络不显示。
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
                Content = $"复制 MCP JSON（{KindLabelOf(candidate)}）",
                Style = (Style)FindResource("ActionButton"),
                Margin = new Thickness(0, 0, 8, 4),
                ToolTip = $"http://{captured.Address}:{port}/mcp"
            };
            button.Click += (_, _) =>
            {
                var text = McpClientConfig.BuildForAddress(captured.Address, port, token);
                if (Helpers.ClipboardHelper.TrySetText(text))
                {
                    Helpers.ToastHelper.Show($"已复制 {KindLabelOf(captured)} 版 MCP JSON（{captured.Address}）", this);
                }
                else
                {
                    ShowManualCopyFallback(text, $"MCP 配置 JSON（{KindLabelOf(captured)}）");
                }
            };
            McpCopyPanel.Children.Add(button);
        }
    }

    /// <summary>按钮上显示的网络标签：组网显示具体软件名（EasyTier / Tailscale…），其余显示网段类型。</summary>
    private static string KindLabelOf(LocalAddressCandidate candidate) => candidate.Kind switch
    {
        LocalAddressKind.Loopback => "本机",
        LocalAddressKind.Lan => "局域网",
        LocalAddressKind.Mesh => string.IsNullOrWhiteSpace(candidate.Label) || candidate.Label == "组网地址"
            ? "组网"
            : candidate.Label,
        _ => string.IsNullOrWhiteSpace(candidate.Label) ? "本机" : candidate.Label,
    };

    private void RegenerateMcpToken_Click(object sender, RoutedEventArgs e)
    {
        McpTokenBox.Text = Guid.NewGuid().ToString("N");
    }

    private void UpdateApiHint()
    {
        var baseUrl = _apiBaseProvider();
        ApiHint.Text = $"Agent 调用示例：curl -H \"X-Auth-Token: <token>\" {baseUrl}/api/tasks?range=today";
    }

    private void CopyToken_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(ApiTokenBox.Text)) return;
        if (Helpers.ClipboardHelper.TrySetText(ApiTokenBox.Text))
        {
            Helpers.ToastHelper.Show("Token 已复制", this);
        }
        else
        {
            ShowManualCopyFallback(ApiTokenBox.Text, "Token");
        }
    }

    /// <summary>
    /// 剪贴板被其他程序占用、自动复制失败时的兜底：弹出可手动复制（Ctrl+C）的窗口，
    /// 保证任何情况下用户都能拿到内容，而不是只看到一个 0x800401D0 报错。
    /// </summary>
    private void ShowManualCopyFallback(string text, string label)
    {
        try
        {
            var win = new Window
            {
                Title = $"复制失败 - 请手动复制{label}",
                Width = 520,
                Height = 320,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = this,
                ResizeMode = ResizeMode.CanResize,
                ShowInTaskbar = false
            };
            var grid = new Grid();
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            var hint = new TextBlock
            {
                Text = "自动复制失败（剪贴板被其他程序占用）。请手动选择下方内容后按 Ctrl+C 复制：",
                Margin = new Thickness(12, 12, 12, 8),
                TextWrapping = TextWrapping.Wrap
            };
            Grid.SetRow(hint, 0);

            var box = new TextBox
            {
                Text = text,
                Margin = new Thickness(12, 0, 12, 12),
                AcceptsReturn = true,
                TextWrapping = TextWrapping.Wrap,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                IsReadOnly = true
            };
            Grid.SetRow(box, 1);

            grid.Children.Add(hint);
            grid.Children.Add(box);
            win.Content = grid;
            win.Loaded += (_, _) => { box.Focus(); box.SelectAll(); };
            win.ShowDialog();
        }
        catch
        {
            MessageBox.Show(this, "复制失败，内容如下：\n\n" + text, "复制失败");
        }
    }

    private void RegenerateToken_Click(object sender, RoutedEventArgs e)
    {
        var result = MessageBox.Show(
            this,
            "重新生成 Token 后，旧的 Token 将立即失效，需要重新告知所有调用方。确定重新生成？",
            "确认",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);

        if (result == MessageBoxResult.Yes)
        {
            ApiTokenBox.Text = Guid.NewGuid().ToString("N");
        }
    }

    private async void BackupNow_Click(object sender, RoutedEventArgs e)
    {
        BackupNowButton.IsEnabled = false;
        try
        {
            var result = await _backupService.RunBackupAsync();
            var sb = new System.Text.StringBuilder();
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

            MessageBox.Show(this, sb.ToString(), "备份", MessageBoxButton.OK, MessageBoxImage.Information);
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
            WebDavPasswordBox.Password ?? string.Empty,
            (WebDavDirBox.Text ?? string.Empty).Trim());

    /// <summary>拉取目录：留空时回退到备份目录（与旧配置兼容）。</summary>
    private string CurrentWebDavPullDir()
    {
        var pull = (WebDavPullDirBox.Text ?? string.Empty).Trim();
        return pull.Length > 0 ? pull : (WebDavDirBox.Text ?? string.Empty).Trim();
    }

    private async void TestWebDav_Click(object sender, RoutedEventArgs e)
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

    private async void RefreshWebDavBackups_Click(object sender, RoutedEventArgs e)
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

    private async void ImportWebDavMerge_Click(object sender, RoutedEventArgs e)
    {
        await ImportSelectedWebDavBackupAsync(replaceExisting: false);
    }

    private async void ImportWebDavRestore_Click(object sender, RoutedEventArgs e)
    {
        var confirm = MessageBox.Show(this,
            "确定要用所选备份覆盖当前全部任务吗？\n当前所有任务会被清空，然后替换为该备份里的内容，且无法撤销。",
            "覆盖导入", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (confirm != MessageBoxResult.Yes)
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
            WebDavImportStatus.Text = "导入失败：" + ex.Message;
        }
        finally
        {
            ImportWebDavMergeButton.IsEnabled = true;
            ImportWebDavRestoreButton.IsEnabled = true;
        }
    }

    private void OpenBackupFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var backupDir = Services.BackupService.GetBackupDirectory();
            if (!System.IO.Directory.Exists(backupDir))
            {
                System.IO.Directory.CreateDirectory(backupDir);
            }
            System.Diagnostics.Process.Start("explorer.exe", backupDir);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"打开文件夹失败：{ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void ExportJson_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Title = "导出任务 JSON",
            Filter = "JSON 文件 (*.json)|*.json",
            FileName = $"micaagenda-tasks-{DateTime.Now:yyyyMMdd}.json"
        };

        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        try
        {
            var json = _backupService.ExportYearJson(DateTime.Now.Year);
            System.IO.File.WriteAllText(dialog.FileName, json, new System.Text.UTF8Encoding(false));
            Helpers.ToastHelper.Show("导出成功", this);
        }
        catch (Exception ex)
        {
            Helpers.ToastHelper.Show($"导出失败：{ex.Message}", this);
        }
    }

    private void ImportJson_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "导入任务 JSON",
            Filter = "JSON 文件 (*.json)|*.json"
        };

        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        try
        {
            var json = System.IO.File.ReadAllText(dialog.FileName);
            var added = _backupService.ImportJson(json);
            TasksImported?.Invoke();
            Helpers.ToastHelper.Show($"导入完成，新增 {added} 条任务", this);
        }
        catch (Exception ex)
        {
            Helpers.ToastHelper.Show($"导入失败：{ex.Message}", this);
        }
    }

    private void CopySkillDoc_Click(object sender, RoutedEventArgs e)
    {
        var endpoint = $"http://{SelectedMcpAddresses()[0].Address}:{DraftMcpPort()}/mcp";
        var text = McpDocsProvider.BuildSkillDoc(endpoint, DraftMcpToken());
        if (Helpers.ClipboardHelper.TrySetText(text))
        {
            Helpers.ToastHelper.Show("Skill 文档已复制", this);
        }
        else
        {
            ShowManualCopyFallback(text, "Skill 文档");
        }
    }

    private void CopyMcpConfig_Click(object sender, RoutedEventArgs e)
    {
        var addresses = SelectedMcpAddresses().Select(candidate => candidate.Address).ToList();
        var text = McpClientConfig.Build(addresses, DraftMcpPort(), DraftMcpToken());
        if (Helpers.ClipboardHelper.TrySetText(text))
        {
            Helpers.ToastHelper.Show("MCP 配置已复制", this);
        }
        else
        {
            ShowManualCopyFallback(text, "MCP 配置 JSON");
        }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    private void DeleteAllTasks_Click(object sender, RoutedEventArgs e)
    {
        DeleteAllTasksButton.IsEnabled = false;
        try
        {
            var answer = MessageBox.Show(
                this,
                "确定要删除数据库中的所有任务吗？\n" +
                "本操作会清空今日 / 本周 / 日历格 / 备份里的全部任务，且无法恢复。\n" +
                "继续之前请确认这些任务不再需要。",
                "一键删除所有任务",
                MessageBoxButton.OKCancel,
                MessageBoxImage.Warning,
                MessageBoxResult.Cancel);

            if (answer != MessageBoxResult.OK)
            {
                return;
            }

            // 点击 handler 就在 UI 线程上，没必要走 TaskCompletionSource。
            // 直接同步调订阅者即可；没订阅者时给 0，不再像之前那样挂起。
            var count = DeleteAllTasksRequested?.Invoke() ?? 0;
            DeleteAllTasksStatus.Text = $"已删除 {count} 条任务。请点保存以应用其他修改（或直接关闭）。";
        }
        finally
        {
            DeleteAllTasksButton.IsEnabled = true;
        }
    }

    /// <summary>通知主窗体执行清空所有任务；返回删除的任务数。</summary>
    public event Func<int>? DeleteAllTasksRequested;

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            // 历史 bug：这里曾经写了两遍 SaveCore()，第一次已把 DialogResult 设为 true
            // 并 Close()，第二次再设 DialogResult 就抛"只能在创建 Window 并且作为对话框
            // 显示之后才能设置 DialogResult"，导致每次保存都弹错误框。
            SaveCore();
        }
        catch (Exception ex)
        {
            // 任何异常都必须就地消化：设置面板出错不应导致整个程序退出
            App.LogError(ex, "SettingsWindow.Save");
            try
            {
                MessageBox.Show(this, $"保存设置时出错：{ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            catch
            {
                // 连提示都失败时不再处理
            }
        }
    }

    private void SaveCore()
    {
        // 先留一份"保存前"的快照：下面都是一句句就地改写 _config，而这个实例与主窗体共用，
        // 改完再传过去就分不出新旧了（嵌入桌面/锁定位置这些"保存即生效"的判断会全部失效）。
        var previous = _config.Clone();

        // 校验端口
        if (!int.TryParse(ApiPortBox.Text.Trim(), out var port) || port <= 0 || port > 65535)
        {
            MessageBox.Show(this, "端口必须是 1-65535 之间的数字", "输入错误", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        // 校验提醒时间格式
        var timeText = ReminderTimeBox.Text.Trim();
        if (ReminderEnabledBox.IsChecked == true && !TimeOnly.TryParse(timeText, out _))
        {
            MessageBox.Show(this, "汇总时间格式应为 HH:mm，例如 09:00", "输入错误", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        // 校验逾期预警时间格式
        var overdueWarnTimeText = OverdueWarnTimeBox.Text.Trim();
        if (OverdueWarnEnabledBox.IsChecked == true && !TimeOnly.TryParse(overdueWarnTimeText, out _))
        {
            MessageBox.Show(this, "逾期预警时间格式应为 HH:mm，例如 21:00", "输入错误", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (ReminderEnabledBox.IsChecked == true
            && OverdueWarnEnabledBox.IsChecked == true
            && TimeOnly.TryParse(timeText, out var digestAt)
            && TimeOnly.TryParse(overdueWarnTimeText, out var warnAt)
            && warnAt <= digestAt)
        {
            // 预警是「当天快过完了还没做完」的催办，排得比汇总还早就失去意义了。
            MessageBox.Show(this, "逾期预警时间应当晚于汇总时间（例如汇总 09:00、预警 21:00）。", "输入错误", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        // 校验备份时间格式
        var backupTimeText = BackupTimeBox.Text.Trim();
        if (BackupEnabledBox.IsChecked == true && !TimeOnly.TryParse(backupTimeText, out _))
        {
            MessageBox.Show(this, "备份时间格式应为 HH:mm，例如 23:00", "输入错误", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var webDavUrlText = (WebDavUrlBox.Text ?? string.Empty).Trim();
        if (webDavUrlText.Length > 0
            && (!Uri.TryCreate(webDavUrlText, UriKind.Absolute, out var webDavUri)
                || (webDavUri.Scheme != Uri.UriSchemeHttp && webDavUri.Scheme != Uri.UriSchemeHttps)))
        {
            MessageBox.Show(this, "WebDAV 地址需要以 http:// 或 https:// 开头（留空表示仅本地备份）。", "输入错误", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        // 校验 MCP 端口
        if (!int.TryParse(McpPortBox.Text.Trim(), out var mcpPort) || mcpPort <= 0 || mcpPort > 65535)
        {
            MessageBox.Show(this, "MCP 端口必须是 1-65535 之间的数字", "输入错误", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        // Webhook 只允许 http/https，避免 file:// 或其它 scheme 造成意外本地行为。
        if (!IsValidWebhookUrl(FeishuWebhookBox.Text) || !IsValidWebhookUrl(WeComWebhookBox.Text))
        {
            MessageBox.Show(this, "飞书 / 企业微信 webhook 必须是 http:// 或 https:// 开头的完整地址（留空表示不启用）。",
                "输入错误", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        // 写回配置
        _config.ApiEnabled = ApiEnabledBox.IsChecked == true;
        _config.ApiPort = port;
        _config.ApiToken = ApiTokenBox.Text.Trim();
        _config.ReminderEnabled = ReminderEnabledBox.IsChecked == true;
        _config.ReminderTime = timeText;
        _config.OverdueWarnEnabled = OverdueWarnEnabledBox.IsChecked == true;
        _config.OverdueWarnTime = overdueWarnTimeText;
        _config.FeishuWebhook = FeishuWebhookBox.Text.Trim();
        _config.WeComWebhook = WeComWebhookBox.Text.Trim();
        _config.BackupEnabled = BackupEnabledBox.IsChecked == true;
        _config.BackupTime = backupTimeText;
        _config.WebDavUrl = (WebDavUrlBox.Text ?? string.Empty).Trim();
        _config.WebDavUsername = (WebDavUserBox.Text ?? string.Empty).Trim();
        _config.WebDavPassword = WebDavPasswordBox.Password ?? string.Empty;
        _config.WebDavDirectory = (WebDavDirBox.Text ?? string.Empty).Trim();
        _config.WebDavPullDirectory = (WebDavPullDirBox.Text ?? string.Empty).Trim();
        _config.McpEnabled = McpEnabledBox.IsChecked == true;
        _config.McpPort = mcpPort;
        _config.McpToken = (McpTokenBox.Text ?? string.Empty).Trim();
        _config.McpAddresses = SelectedMcpAddresses().Select(candidate => candidate.Address).ToList();
        _config.EmbedDesktop = true; // 只支持真正的桌面层
        _config.LockWindow = LockWindowBox.IsChecked == true;
        _config.AiEnabled = AiEnabledBox.IsChecked == true;
        _config.AiBaseUrl = (AiBaseUrlBox.Text ?? string.Empty).Trim();
        _config.AiApiKey = (AiApiKeyBox.Text ?? string.Empty).Trim();
        _config.AiModel = (AiModelBox.Text ?? string.Empty).Trim();
        _config.AiAutoCompleteUrl = AiAutoCompleteUrlBox.IsChecked == true;

        // 报告相关字段单独校验并写回（校验不通过时直接 return，不落盘、不关闭窗口）
        if (!TryApplyReportValues(showErrors: true))
        {
            return;
        }

        var newAutoStart = AutoStartBox.IsChecked == true;
        var newHighPriority = HighPriorityBox.IsChecked == true;

        // 开机启动相关必须在关窗之前办完：登记计划任务需要管理员授权，
        // 只有窗口还活着才能把 UAC 授权框挂到正确的父窗口上；
        // 也只有这样才有机会在失败时把选项回滚，而不是留下一个"勾着但没生效"的假象。
        var startupNotes = ApplyStartupOptions(newAutoStart, newHighPriority);

        if (newHighPriority && !Services.HighPriorityStartupService.IsEnabled())
        {
            // 计划任务最终没登记成功：把选项退回关闭，并如实说明原因。
            newHighPriority = false;
            MessageBox.Show(this, string.Join("\n\n", startupNotes), "高优先级启动未生效",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        else if (startupNotes.Count > 0)
        {
            MessageBox.Show(this, string.Join("\n", startupNotes), "开机启动",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        _config.AutoStart = newAutoStart;
        _config.HighPriorityStartup = newHighPriority;
        _ = _configStore.SaveAsync(_config);
        ApplyRequested?.Invoke(_config, previous);

        DialogResult = true;
        Close();
    }

    private static bool IsValidWebhookUrl(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return true;
        }

        return Uri.TryCreate(text.Trim(), UriKind.Absolute, out var uri)
               && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
    }

    /// <summary>
    /// 落实开机启动相关选项，返回需要提示给用户的说明（一切正常时返回空列表）。
    /// 「高优先级启动」要登记计划任务，这一步必须有管理员权限：先在普通权限下试一次，
    /// 被拒绝就弹 UAC 再试一次；用户取消授权、或最终没登记成功，都会如实返回，绝不静默吞掉。
    /// </summary>
    private static List<string> ApplyStartupOptions(bool autoStart, bool highPriority)
    {
        var notes = new List<string>();

        try
        {
            Services.AutoStartService.SetEnabled(autoStart);
        }
        catch (Exception ex)
        {
            App.LogError(ex, "AutoStartService");
            notes.Add("写入开机自启注册表项失败：" + ex.Message);
        }

        try
        {
            if (highPriority)
            {
                // 先把当前进程的优先级提上去：这一步不需要任何权限，立刻生效。
                // 启动瞬间用 High，15 秒后自动回落到 AboveNormal 常驻（见 ApplyProcessPriorityWithFallback）。
                Services.HighPriorityStartupService.ApplyProcessPriorityWithFallback(true);

                var result = Services.HighPriorityStartupService.Enable(allowElevation: true);
                if (!result.TaskRegistered)
                {
                    notes.Add(result.Message
                        + "\n\n本次运行期间程序仍会以高优先级运行，但做不到「开机自动启动」。"
                        + "\n如果只是想在开机时自动启动，可以改用「开机自启动」（不需要管理员权限）。");
                }
            }
            else
            {
                var result = Services.HighPriorityStartupService.Disable(allowElevation: true);
                if (result.Status is Services.HighPriorityStartupService.SetupStatus.Failed
                    or Services.HighPriorityStartupService.SetupStatus.Cancelled
                    or Services.HighPriorityStartupService.SetupStatus.NeedsElevation)
                {
                    notes.Add(result.Message);
                }
            }
        }
        catch (Exception ex)
        {
            App.LogError(ex, "HighPriorityStartupService");
            notes.Add("设置高优先级启动失败：" + ex.Message);
        }

        return notes;
    }

    /// <summary>
    /// 显示开机任务的真实状态：直接查询任务计划程序，而不是读配置里的「愿望值」。
    /// 查询要起一个 schtasks 进程，放到线程池里做，避免拖慢设置窗口打开。
    /// </summary>
    private async Task RefreshHighPriorityStatusAsync()
    {
        var registered = await Task.Run(Services.HighPriorityStartupService.IsEnabled);
        if (HighPriorityStatus is null)
        {
            return;
        }

        HighPriorityStatus.Text = registered
            ? "已登记开机任务：登录时会以最高权限自动启动。"
            : "未登记开机任务：勾选并保存后会请求管理员授权（UAC）；不授权时程序仍会在运行期间保持高优先级。";
    }

    // ===== 节假日数据状态 =====

    private async Task LoadHolidayStatusAsync()
    {
        try
        {
            var status = await _holidayService.GetCacheStatusAsync();
            if (HolidayStatusText is null) return;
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
            if (HolidayStatusText is not null)
            {
                HolidayStatusText.Text = "读取节假日缓存失败：" + ex.Message;
            }
        }
    }

    private async void HolidayRefreshNow_Click(object sender, RoutedEventArgs e)
    {
        if (HolidayRefreshNowButton is null) return;
        HolidayRefreshNowButton.IsEnabled = false;
        HolidayRefreshStatus.Text = "正在刷新…";
        try
        {
            // 直接调用 Service 的 LoadAndRefreshAsync（当前可见年份取自 SelectedDate，这里用最近一年兜底）
            var year = DateTime.Now.Year;
            await _holidayService.LoadAndRefreshAsync(year);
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
            if (HolidayRefreshNowButton is not null) HolidayRefreshNowButton.IsEnabled = true;
        }
    }

    private void HolidayClearCache_Click(object sender, RoutedEventArgs e)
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
}
