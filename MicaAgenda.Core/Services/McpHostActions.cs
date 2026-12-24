namespace MicaAgenda.App.Services;

/// <summary>
/// 宿主能力桥：MCP / AI 里那些需要访问宿主服务（定时报告、自动备份）的工具，
/// 通过这个委托包注入 —— McpServer 不直接依赖具体服务类型，单测也能替换成假实现。
///
/// 字段全部可空：未注入时对应工具会返回明确的"未就绪"错误，而不是抛 NRE。
/// 注意这些委托在**调用时**才求值，所以宿主可以先构造本对象、后创建服务实例。
/// </summary>
public sealed class McpHostActions
{
    /// <summary>立即发送报告到已配置渠道（飞书卡片 / 企微 markdown / 自定义 webhook）。返回 (是否成功, 说明)。</summary>
    public Func<Task<(bool Sent, string Message)>>? SendReportAsync { get; init; }

    /// <summary>预览当前周期报告文本（不发送）。</summary>
    public Func<string>? PreviewReport { get; init; }

    /// <summary>立即执行一次备份（导出今年任务 JSON 保存本地，并在配置了 WebDAV 时上传远端）。返回结果说明。</summary>
    public Func<Task<string>>? RunBackupAsync { get; init; }

    /// <summary>
    /// 把配置（提醒 / 推送 webhook / 报告周期等）落盘。AI 或 MCP 通过 update_notification_settings
    /// 改完配置后调用；提醒与报告服务每轮都实时读配置，保存后立即生效。
    /// </summary>
    public Func<Task>? SaveConfigAsync { get; init; }

    /// <summary>列出 WebDAV 远端备份（最新在前）。</summary>
    public Func<Task<List<WebDavBackupEntry>>>? ListWebDavBackupsAsync { get; init; }

    /// <summary>按文件名从 WebDAV 拉取备份并导入；replaceExisting=true 为覆盖恢复。返回导入条数。</summary>
    public Func<string, bool, Task<int>>? ImportWebDavBackupAsync { get; init; }

    /// <summary>立即联网刷新节假日数据并应用到日历。返回结果说明。</summary>
    public Func<Task<string>>? RefreshHolidaysAsync { get; init; }

    /// <summary>
    /// 把备份结果拼成一句可读回执。放在这里而不是各宿主各写一遍，
    /// 保证两个宿主给 AI / MCP 的回执口径一致。
    /// </summary>
    public static string DescribeBackup(BackupResult result)
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(result.LocalPath))
        {
            parts.Add($"已保存到本地：{result.LocalPath}");
        }

        if (result.WebDavUploaded)
        {
            var remote = string.IsNullOrWhiteSpace(result.WebDavRemotePath)
                ? "已上传到 WebDAV"
                : $"已上传到 WebDAV：{result.WebDavRemotePath}";
            parts.Add(remote);
        }

        if (result.Errors.Count > 0)
        {
            parts.Add("失败：" + string.Join("；", result.Errors));
        }

        return parts.Count == 0
            ? "备份完成，但既未生成本地文件也没有上传成功（请检查备份设置）。"
            : string.Join("；", parts);
    }
}
