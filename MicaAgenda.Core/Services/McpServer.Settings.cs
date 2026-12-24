using System.Text.Json;
using MicaAgenda.App.Models;

namespace MicaAgenda.App.Services;

/// <summary>
/// McpServer 的「提醒 / 推送 / 报告设置」工具：让 AI 与外部 MCP 客户端能查看并修改
/// 飞书 / 企业微信 webhook、每日汇总提醒时间、逾期预警、定时报告周期与渠道，
/// 以及立即推送一条自定义消息。
///
/// 之前 AI 只能查任务，用户说「每天下午 1 点用飞书 webhook 推送」时只能回复"做不到"；
/// 现在这些设置都通过 <see cref="McpHostActions.SaveConfigAsync"/> 落盘，改完立即生效
/// （ReminderService / ReportService 每轮都从 configProvider 实时读配置）。
/// </summary>
public sealed partial class McpServer
{
    // ===== 查询设置 =====

    private object GetNotificationSettings()
    {
        var config = RequireConfig();
        return BuildSettingsDto(config);
    }

    private AppConfig RequireConfig()
        => _configProvider?.Invoke()
           ?? throw new InvalidOperationException("设置能力未就绪：宿主未注入 configProvider。");

    private static object BuildSettingsDto(AppConfig config) => new
    {
        reminderEnabled = config.ReminderEnabled,
        reminderTime = config.ReminderTime,
        overdueWarnEnabled = config.OverdueWarnEnabled,
        overdueWarnTime = config.OverdueWarnTime,
        feishuWebhookConfigured = !string.IsNullOrWhiteSpace(config.FeishuWebhook),
        feishuWebhook = MaskWebhook(config.FeishuWebhook),
        weComWebhookConfigured = !string.IsNullOrWhiteSpace(config.WeComWebhook),
        weComWebhook = MaskWebhook(config.WeComWebhook),
        reportEnabled = config.ReportEnabled,
        reportSchedule = config.ReportSchedule,
        reportTime = config.ReportTime,
        reportDayOfWeek = config.ReportDayOfWeek,
        reportDayOfMonth = config.ReportDayOfMonth,
        reportSendToFeishu = config.ReportSendToFeishu,
        reportSendToWeCom = config.ReportSendToWeCom,
        reportCustomWebhookConfigured = !string.IsNullOrWhiteSpace(config.ReportCustomWebhook),
        reportCustomWebhook = MaskWebhook(config.ReportCustomWebhook),
        note = "webhook 属于凭据，这里只显示脱敏摘要；修改请调用 update_notification_settings。"
    };

    /// <summary>把 webhook 脱敏成「主机 + 尾号」，既能确认已配置，又不会把凭据回显给模型 / 日志。</summary>
    internal static string MaskWebhook(string? webhook)
    {
        var url = (webhook ?? string.Empty).Trim();
        if (url.Length == 0)
        {
            return "未配置";
        }

        var tail = url.Length <= 4 ? url : url[^4..];
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            return $"{uri.Scheme}://{uri.Host}/…{tail}";
        }

        return $"…{tail}";
    }

    // ===== 修改设置 =====

    /// <summary>
    /// 修改提醒 / 推送 / 报告设置。只改传入的字段；全部参数先校验再统一写入，
    /// 避免改了一半留下不一致的配置。
    /// </summary>
    private object UpdateNotificationSettings(JsonElement args)
    {
        var config = RequireConfig();
        var updated = new List<string>();

        // 先把要改的值都算出来并校验（任何一项不合法就整体拒绝，不落盘）
        bool? reminderEnabled = GetArgBool(args, "reminderEnabled");
        string? reminderTime = null;
        if (TryGetArg(args, "reminderTime", out var rtEl) && rtEl.ValueKind == JsonValueKind.String)
        {
            reminderTime = NormalizeTime(rtEl.GetString(), "reminderTime");
        }

        bool? overdueWarnEnabled = GetArgBool(args, "overdueWarnEnabled");
        string? overdueWarnTime = null;
        if (TryGetArg(args, "overdueWarnTime", out var owEl) && owEl.ValueKind == JsonValueKind.String)
        {
            overdueWarnTime = NormalizeTime(owEl.GetString(), "overdueWarnTime");
        }

        bool? reportEnabled = GetArgBool(args, "reportEnabled");
        string? reportSchedule = null;
        if (TryGetArg(args, "reportSchedule", out var rsEl) && rsEl.ValueKind == JsonValueKind.String)
        {
            var raw = (rsEl.GetString() ?? string.Empty).Trim().ToLowerInvariant();
            reportSchedule = raw switch
            {
                "weekly" or "week" or "周报" => "Weekly",
                "monthly" or "month" or "月报" => "Monthly",
                _ => throw new ArgumentException("reportSchedule must be one of: weekly, monthly")
            };
        }

        string? reportTime = null;
        if (TryGetArg(args, "reportTime", out var rptEl) && rptEl.ValueKind == JsonValueKind.String)
        {
            reportTime = NormalizeTime(rptEl.GetString(), "reportTime");
        }

        int? reportDayOfWeek = null;
        if (TryGetArg(args, "reportDayOfWeek", out var dowEl) && dowEl.ValueKind == JsonValueKind.Number
            && dowEl.TryGetInt32(out var dow))
        {
            if (dow < 1 || dow > 7)
            {
                throw new ArgumentException("reportDayOfWeek must be between 1 (Monday) and 7 (Sunday)");
            }

            reportDayOfWeek = dow;
        }

        int? reportDayOfMonth = null;
        if (TryGetArg(args, "reportDayOfMonth", out var domEl) && domEl.ValueKind == JsonValueKind.Number
            && domEl.TryGetInt32(out var dom))
        {
            if (dom < 1 || dom > 31)
            {
                throw new ArgumentException("reportDayOfMonth must be between 1 and 31");
            }

            reportDayOfMonth = dom;
        }

        bool? reportSendToFeishu = GetArgBool(args, "reportSendToFeishu");
        bool? reportSendToWeCom = GetArgBool(args, "reportSendToWeCom");

        string? feishuWebhook = ReadWebhookArg(args, "feishuWebhook", out var feishuProvided);
        string? weComWebhook = ReadWebhookArg(args, "weComWebhook", out var weComProvided);
        string? reportCustomWebhook = ReadWebhookArg(args, "reportCustomWebhook", out var customProvided);

        // 安全门禁：写入新的 webhook 会把任务数据 / 通知内容发往该地址，
        // 必须确认是用户本人提供并同意的（防止任务标题里的提示注入偷偷改推送地址外泄数据）。
        // 清空 webhook（传空字符串）不需要 confirm。
        var writingWebhook = (feishuProvided && !string.IsNullOrEmpty(feishuWebhook))
                             || (weComProvided && !string.IsNullOrEmpty(weComWebhook))
                             || (customProvided && !string.IsNullOrEmpty(reportCustomWebhook));
        if (writingWebhook && (GetArgBool(args, "confirm") ?? false) != true)
        {
            throw new ArgumentException(
                "修改推送 webhook 属于敏感设置：请先确认该地址是用户本人提供并同意写入的，然后在参数里传 confirm=true 再调用（清空 webhook 不需要 confirm）。");
        }

        // ===== 校验通过，开始写入 =====
        if (reminderEnabled is { } re)
        {
            config.ReminderEnabled = re;
            updated.Add("reminderEnabled");
        }

        if (reminderTime is not null)
        {
            config.ReminderTime = reminderTime;
            updated.Add("reminderTime");
        }

        if (overdueWarnEnabled is { } owe)
        {
            config.OverdueWarnEnabled = owe;
            updated.Add("overdueWarnEnabled");
        }

        if (overdueWarnTime is not null)
        {
            config.OverdueWarnTime = overdueWarnTime;
            updated.Add("overdueWarnTime");
        }

        if (feishuProvided)
        {
            config.FeishuWebhook = feishuWebhook!;
            updated.Add("feishuWebhook");
        }

        if (weComProvided)
        {
            config.WeComWebhook = weComWebhook!;
            updated.Add("weComWebhook");
        }

        if (reportEnabled is { } rpe)
        {
            config.ReportEnabled = rpe;
            updated.Add("reportEnabled");
        }

        if (reportSchedule is not null)
        {
            config.ReportSchedule = reportSchedule;
            updated.Add("reportSchedule");
        }

        if (reportTime is not null)
        {
            config.ReportTime = reportTime;
            updated.Add("reportTime");
        }

        if (reportDayOfWeek is { } rdow)
        {
            config.ReportDayOfWeek = rdow;
            updated.Add("reportDayOfWeek");
        }

        if (reportDayOfMonth is { } rdom)
        {
            config.ReportDayOfMonth = rdom;
            updated.Add("reportDayOfMonth");
        }

        if (reportSendToFeishu is { } rsf)
        {
            config.ReportSendToFeishu = rsf;
            updated.Add("reportSendToFeishu");
        }

        if (reportSendToWeCom is { } rsw)
        {
            config.ReportSendToWeCom = rsw;
            updated.Add("reportSendToWeCom");
        }

        if (customProvided)
        {
            config.ReportCustomWebhook = reportCustomWebhook!;
            updated.Add("reportCustomWebhook");
        }

        if (updated.Count == 0)
        {
            throw new ArgumentException(
                "没有可修改的字段。可用字段：feishuWebhook、weComWebhook、reminderEnabled、reminderTime、overdueWarnEnabled、overdueWarnTime、reportEnabled、reportSchedule、reportTime、reportDayOfWeek、reportDayOfMonth、reportSendToFeishu、reportSendToWeCom、reportCustomWebhook");
        }

        PersistConfig();

        var warnings = new List<string>();
        if (config.ReminderEnabled
            && string.IsNullOrWhiteSpace(config.FeishuWebhook)
            && string.IsNullOrWhiteSpace(config.WeComWebhook))
        {
            warnings.Add("每日汇总提醒已开启，但还没有配置任何飞书 / 企业微信 webhook，提醒暂时无法送达；请配置 feishuWebhook 或 weComWebhook。");
        }

        var summary = BuildUpdateSummary(config, updated);
        if (warnings.Count > 0)
        {
            summary += " 注意：" + string.Join("；", warnings);
        }

        return new
        {
            ok = true,
            verified = true,
            updated,
            warnings,
            settings = BuildSettingsDto(config),
            message = summary
        };
    }

    private static string? ReadWebhookArg(JsonElement args, string key, out bool provided)
    {
        provided = TryGetArg(args, key, out var el);
        if (!provided)
        {
            return null;
        }

        if (el.ValueKind == JsonValueKind.Null)
        {
            return string.Empty;
        }

        if (el.ValueKind != JsonValueKind.String)
        {
            throw new ArgumentException($"{key} must be a string URL (or empty string to clear)");
        }

        var value = (el.GetString() ?? string.Empty).Trim();
        if (value.Length == 0)
        {
            return string.Empty;
        }

        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new ArgumentException($"{key} must start with http:// or https:// (or empty string to clear)");
        }

        return value;
    }

    private static string NormalizeTime(string? text, string field)
    {
        var value = (text ?? string.Empty).Trim();
        if (!TimeOnly.TryParse(value, out var time))
        {
            throw new ArgumentException($"{field} must be HH:mm, for example 13:00");
        }

        return time.ToString("HH:mm");
    }

    private void PersistConfig()
    {
        var save = _hostActions?.SaveConfigAsync
            ?? throw new InvalidOperationException("设置保存能力未就绪：宿主未注入保存配置的实现。");
        save().GetAwaiter().GetResult();
    }

    private static string BuildUpdateSummary(AppConfig config, IReadOnlyList<string> updated)
    {
        var parts = new List<string>();
        if (updated.Contains("feishuWebhook") || updated.Contains("weComWebhook"))
        {
            var channels = new List<string>();
            if (!string.IsNullOrWhiteSpace(config.FeishuWebhook))
            {
                channels.Add("飞书");
            }

            if (!string.IsNullOrWhiteSpace(config.WeComWebhook))
            {
                channels.Add("企业微信");
            }

            parts.Add(channels.Count > 0 ? "推送渠道：" + string.Join("、", channels) : "已清空推送渠道");
        }

        if (config.ReminderEnabled)
        {
            parts.Add($"每日汇总提醒已开启，每天 {config.ReminderTime} 推送今日任务汇总");
        }
        else if (updated.Contains("reminderEnabled"))
        {
            parts.Add("每日汇总提醒已关闭");
        }

        if (updated.Contains("reportEnabled") || updated.Contains("reportSchedule") || updated.Contains("reportTime"))
        {
            var schedule = string.Equals(config.ReportSchedule, "Monthly", StringComparison.OrdinalIgnoreCase)
                ? $"每月 {config.ReportDayOfMonth} 号"
                : $"每周{WeekdayLabelOf(config.ReportDayOfWeek)}";
            parts.Add($"定时报告：{(config.ReportEnabled ? "已开启" : "已关闭")}（{schedule} {config.ReportTime}）");
        }

        return parts.Count > 0 ? string.Join("；", parts) + "。" : "设置已更新。";
    }

    private static string WeekdayLabelOf(int mondayBasedDay) => mondayBasedDay switch
    {
        1 => "一",
        2 => "二",
        3 => "三",
        4 => "四",
        5 => "五",
        6 => "六",
        _ => "日"
    };

    // ===== 立即推送一条消息 =====

    /// <summary>立即把一条自定义消息推送到已配置的飞书 / 企业微信 webhook。</summary>
    private object SendPushMessage(JsonElement args)
    {
        var message = GetArgString(args, "message");
        if (string.IsNullOrWhiteSpace(message))
        {
            throw new ArgumentException("message is required");
        }

        var title = (GetArgString(args, "title") ?? string.Empty).Trim();
        var channel = (GetArgString(args, "channel") ?? "auto").Trim().ToLowerInvariant();
        if (channel is not ("auto" or "all" or "feishu" or "wecom"))
        {
            throw new ArgumentException("channel must be one of: auto, all, feishu, wecom");
        }

        var config = RequireConfig();
        var feishu = !string.IsNullOrWhiteSpace(config.FeishuWebhook) && channel is "auto" or "all" or "feishu";
        var wecom = !string.IsNullOrWhiteSpace(config.WeComWebhook) && channel is "auto" or "all" or "wecom";

        if (!feishu && !wecom)
        {
            var hint = channel is "feishu" or "wecom"
                ? $"未配置{(channel == "feishu" ? "飞书" : "企业微信")} webhook，请先调用 update_notification_settings 配置。"
                : "未配置飞书 / 企业微信 webhook，请先调用 update_notification_settings 配置。";
            throw new InvalidOperationException(hint);
        }

        var text = title.Length > 0 ? $"{title}\n{message.Trim()}" : message.Trim();
        var sent = new List<string>();
        var errors = new List<string>();

        using var sender = new WebhookSender();
        if (feishu)
        {
            try
            {
                sender.SendFeishuTextAsync(config.FeishuWebhook, text).GetAwaiter().GetResult();
                sent.Add("feishu");
            }
            catch (Exception ex)
            {
                errors.Add($"飞书推送失败：{ex.Message}");
            }
        }

        if (wecom)
        {
            try
            {
                sender.SendWeComTextAsync(config.WeComWebhook, text).GetAwaiter().GetResult();
                sent.Add("wecom");
            }
            catch (Exception ex)
            {
                errors.Add($"企业微信推送失败：{ex.Message}");
            }
        }

        return new
        {
            ok = errors.Count == 0,
            sent,
            errors,
            message = errors.Count == 0
                ? $"已推送到：{(sent.Contains("feishu") ? "飞书 " : string.Empty)}{(sent.Contains("wecom") ? "企业微信" : string.Empty)}".Trim()
                : "部分或全部渠道推送失败：" + string.Join("；", errors)
        };
    }
}
