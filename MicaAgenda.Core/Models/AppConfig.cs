namespace MicaAgenda.App.Models;

/// <summary>
/// 应用级配置（独立于日历数据），存放 API、提醒、桌面嵌入等设置。
/// </summary>
public sealed class AppConfig
{
    /// <summary>是否开放 HTTP API（默认开启）。</summary>
    public bool ApiEnabled { get; set; } = true;

    /// <summary>API 监听端口。</summary>
    public int ApiPort { get; set; } = 17803;

    /// <summary>API 访问 Token（为空时首次运行自动生成）。</summary>
    public string ApiToken { get; set; } = string.Empty;

    /// <summary>是否开放 MCP 接口（供外部 AI 客户端连接）。</summary>
    public bool McpEnabled { get; set; } = true;

    /// <summary>MCP 监听端口。</summary>
    public int McpPort { get; set; } = 17804;

    /// <summary>MCP 独立访问口令（留空时沿用 <see cref="ApiToken"/>）。可单独重新生成。</summary>
    public string McpToken { get; set; } = string.Empty;

    /// <summary>设置面板中勾选的 MCP 连接地址（组网 / 局域网）；为空时按默认优先级自动选取。</summary>
    public List<string> McpAddresses { get; set; } = [];

    /// <summary>是否启用定时提醒（默认关闭，需配置 webhook 后开启）。</summary>
    public bool ReminderEnabled { get; set; }

    /// <summary>全局提醒时间，格式 HH:mm。</summary>
    public string ReminderTime { get; set; } = "09:00";

    /// <summary>
    /// 是否启用「逾期预警」（当天还有未完成任务时，在跨日之前提醒一次）。
    ///
    /// <para>逾期口径：跨过**任务当日的 24:00** 才算逾期。所以"今天"的任务即便时刻已经过了也仍是
    /// 当天待办，这条预警的意义就在于别让当天没做完的任务悄无声息地变成逾期欠账。</para>
    /// </summary>
    public bool OverdueWarnEnabled { get; set; } = true;

    /// <summary>「逾期预警」发送时间，格式 HH:mm。默认 21:00（跨日前留出处理时间）。</summary>
    public string OverdueWarnTime { get; set; } = "21:00";

    /// <summary>飞书机器人 webhook 地址。</summary>
    public string FeishuWebhook { get; set; } = string.Empty;

    /// <summary>企业微信机器人 webhook 地址。</summary>
    public string WeComWebhook { get; set; } = string.Empty;

    /// <summary>是否启用定时报告（任务完成情况周报 / 月报）。</summary>
    public bool ReportEnabled { get; set; }

    /// <summary>报告周期："Weekly"（每周）或 "Monthly"（每月）。</summary>
    public string ReportSchedule { get; set; } = "Weekly";

    /// <summary>报告发送时间，格式 HH:mm。</summary>
    public string ReportTime { get; set; } = "18:00";

    /// <summary>
    /// 周报在星期几发送。1=周一 … 7=周日。
    /// （与 .NET DayOfWeek 的 0=周日 约定不同，这里用 1..7 更贴近中文习惯，
    ///   转换统一在 ReportService 里做，避免各处各写一份。）
    /// </summary>
    public int ReportDayOfWeek { get; set; } = 5;

    /// <summary>月报在几号发送。超过当月天数时自动取当月最后一天。</summary>
    public int ReportDayOfMonth { get; set; } = 1;

    /// <summary>报告是否发送到飞书。</summary>
    public bool ReportSendToFeishu { get; set; }

    /// <summary>报告是否发送到企业微信。</summary>
    public bool ReportSendToWeCom { get; set; }

    /// <summary>
    /// 额外的自定义 webhook（飞书地址自动使用卡片；其他地址按企业微信 text 格式推送）。
    /// 用于接 Server 酱 / PushPlus 这类把消息转发到个人微信的中转服务。
    /// </summary>
    public string ReportCustomWebhook { get; set; } = string.Empty;

    /// <summary>是否启用自动备份（每天到点导出 JSON 到本地；配置了 WebDAV 时同时上传远端）。</summary>
    public bool BackupEnabled { get; set; }

    /// <summary>自动备份时间，格式 HH:mm。</summary>
    public string BackupTime { get; set; } = "23:00";

    /// <summary>WebDAV 服务根地址（如 https://dav.example.com/dav/ 或 http://127.0.0.1:5005）。</summary>
    public string WebDavUrl { get; set; } = string.Empty;

    /// <summary>WebDAV 用户名（留空表示匿名访问）。</summary>
    public string WebDavUsername { get; set; } = string.Empty;

    /// <summary>WebDAV 密码 / 应用专用密码。</summary>
    public string WebDavPassword { get; set; } = string.Empty;

    /// <summary>WebDAV 远端备份目录（上传自动备份用；相对根地址，留空 = 根目录；默认 MicaAgenda）。</summary>
    public string WebDavDirectory { get; set; } = "MicaAgenda";

    /// <summary>WebDAV 拉取目录（列出 / 导入远端备份用；留空 = 与备份目录相同）。</summary>
    public string WebDavPullDirectory { get; set; } = string.Empty;

    /// <summary>是否锁定窗口位置（禁止拖动/缩放）。</summary>
    public bool LockWindow { get; set; } = false;

    /// <summary>是否开机自启动。</summary>
    public bool AutoStart { get; set; }

    /// <summary>是否以高优先级开机启动。</summary>
    public bool HighPriorityStartup { get; set; }

    /// <summary>是否启用真正的桌面层（始终为桌面宿主的子窗口，贴在壁纸之上、普通窗口之下）。
    /// 本程序只支持桌面层，不存在置顶或其他层级，保留该字段仅为兼容既有配置序列化。</summary>
    public bool EmbedDesktop { get; set; } = true;

    /// <summary>启动时自动向 GitHub Releases 检查新版本（默认开启；关掉后只能手动点「检查更新」）。</summary>
    public bool AutoCheckUpdate { get; set; } = true;

    /// <summary>
    /// 更新流程的**加速前缀**（可选，留空 = 直连 GitHub）。
    ///
    /// <para>存在的理由：GitHub 的发布文件在国外的 CDN 上，国内直连的速率完全取决于链路，
    /// 这不是程序能改的。填一个自建 / 第三方镜像前缀后，实际请求会变成
    /// <c>前缀 + 原始地址</c>（例如 <c>https://example.com/</c> + <c>https://github.com/…/x.exe</c>）。</para>
    ///
    /// <para>同时作用于<b>版本检查</b>与<b>安装包下载</b>。早先只对下载生效、检查直连 api.github.com，
    /// 而 api.github.com 在国内被 DNS 污染 / 连接重置，检查这步就先卡死、根本走不到下载，
    /// 用户看到的就是"一直检查更新、前缀白填"。前缀必须以 http:// 或 https:// 开头，
    /// 否则按无效处理、自动忽略 —— 宁可不加速，也不要拼出一个必然失败的地址。</para>
    /// </summary>
    public string UpdateMirrorPrefix { get; set; } = string.Empty;

    /// <summary>
    /// 「今日内不再提示更新」记住的那一天（本地日期 yyyy-MM-dd）。
    /// 为空或不是今天时照常提示；是今天就静默跳过自动检查的弹窗（手动点「检查更新」仍会提示）。
    /// </summary>
    public string UpdateSkipDate { get; set; } = string.Empty;

    // ===== AI 助手（OpenAI 兼容）配置 =====

    /// <summary>是否启用 AI 助手（顶栏 AI 对话窗 + 自然语言增删改查任务）。</summary>
    public bool AiEnabled { get; set; }

    /// <summary>OpenAI 兼容 API 的基础 URL（如 https://api.openai.com 或 https://xxx/v1，可为完整端点）。</summary>
    public string AiBaseUrl { get; set; } = string.Empty;

    /// <summary>API Key。</summary>
    public string AiApiKey { get; set; } = string.Empty;

    /// <summary>使用的模型名（可点输入框自动检索，也支持手动输入）。</summary>
    public string AiModel { get; set; } = string.Empty;

    /// <summary>是否自动补全链接：开启后若 URL 不完整，自动补全到 /v1/chat/completions。</summary>
    public bool AiAutoCompleteUrl { get; set; } = true;

    /// <summary>
    /// 是否启用深度思考模式（默认关闭）。关闭时不向模型发送任何思考参数；
    /// 开启后向模型传递 reasoning_effort / enable_thinking / thinking 等思考参数（仅部分模型支持）。
    /// </summary>
    public bool AiThinkingEnabled { get; set; }

    /// <summary>采样温度（0~2）：越低回答越稳定，越高越发散。默认 0.7。</summary>
    public double AiTemperature { get; set; } = 0.7;

    /// <summary>
    /// 外部 MCP 服务列表：AI 可作为 MCP 客户端连接这些服务，自行决定调用哪个工具并填写参数，
    /// 从外部系统获取数据（搜索、网页、文件、数据库等）。
    /// </summary>
    public List<ExternalMcpServerConfig> ExternalMcpServers { get; set; } = [];

    /// <summary>
    /// 复制一份配置快照。设置窗口与主窗体共用同一个 AppConfig 实例，保存时是「就地改写」，
    /// 所以主窗体要判断"哪些设置项变了"必须先拿到改写前的快照——否则新旧值永远相同，
    /// 「保存后立即生效」的分支永远不执行（只能重启程序才生效）。
    /// </summary>
    public AppConfig Clone() => (AppConfig)MemberwiseClone();
}
