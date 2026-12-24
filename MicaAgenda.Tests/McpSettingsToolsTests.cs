using System.Text.Json;
using MicaAgenda.App.Models;
using MicaAgenda.App.Services;

namespace MicaAgenda.Tests;

/// <summary>提醒 / 推送 / 报告设置类工具测试（get_notification_settings / update_notification_settings / send_push_message）。</summary>
public sealed class McpSettingsToolsTests
{
    private readonly AppConfig _config = new();
    private readonly McpServer _mcp;
    private int _saves;

    public McpSettingsToolsTests()
    {
        var actions = new McpHostActions
        {
            SaveConfigAsync = () =>
            {
                _saves++;
                return Task.CompletedTask;
            }
        };
        _mcp = new McpServer(
            new CalendarData(), new object(), () => { }, token: "test-token",
            configProvider: () => _config, hostActions: actions);
    }

    private JsonElement Call(string tool, string argumentsJson = "{}")
    {
        var result = _mcp.InvokeToolForTest(tool, argumentsJson);
        return JsonDocument.Parse(JsonSerializer.Serialize(result)).RootElement;
    }

    [Fact]
    public void GetNotificationSettings_ReportsMaskedWebhookState()
    {
        _config.FeishuWebhook = "https://open.feishu.cn/open-apis/bot/v2/hook/00000000-1111-2222-3333-444444444444";
        _config.ReminderTime = "13:00";
        _config.ReminderEnabled = true;

        var settings = Call("get_notification_settings");

        Assert.True(settings.GetProperty("reminderEnabled").GetBoolean());
        Assert.Equal("13:00", settings.GetProperty("reminderTime").GetString());
        Assert.True(settings.GetProperty("feishuWebhookConfigured").GetBoolean());
        var masked = settings.GetProperty("feishuWebhook").GetString()!;
        Assert.Equal("https://open.feishu.cn/…4444", masked);
        Assert.DoesNotContain("00000000", masked);
        Assert.False(settings.GetProperty("weComWebhookConfigured").GetBoolean());
        Assert.Equal("未配置", settings.GetProperty("weComWebhook").GetString());
    }

    [Fact]
    public void UpdateNotificationSettings_SetsDailyFeishuPushAndPersists()
    {
        var result = Call("update_notification_settings", """
        {
          "reminderEnabled": true,
          "reminderTime": "13:00",
          "feishuWebhook": "https://open.feishu.cn/open-apis/bot/v2/hook/abc-123",
          "confirm": true
        }
        """);

        Assert.True(result.GetProperty("ok").GetBoolean());
        Assert.True(result.GetProperty("verified").GetBoolean());
        Assert.True(_config.ReminderEnabled);
        Assert.Equal("13:00", _config.ReminderTime);
        Assert.Equal("https://open.feishu.cn/open-apis/bot/v2/hook/abc-123", _config.FeishuWebhook);
        Assert.Equal(1, _saves);

        var updated = result.GetProperty("updated").EnumerateArray().Select(e => e.GetString()).ToList();
        Assert.Contains("reminderEnabled", updated);
        Assert.Contains("reminderTime", updated);
        Assert.Contains("feishuWebhook", updated);
        Assert.Contains("每天 13:00", result.GetProperty("message").GetString());
    }

    [Fact]
    public void UpdateNotificationSettings_NormalizesTimeAndReportFields()
    {
        Call("update_notification_settings", """
        {
          "overdueWarnTime": "9:05",
          "reportEnabled": true,
          "reportSchedule": "monthly",
          "reportTime": "18:30",
          "reportDayOfMonth": 15,
          "reportSendToFeishu": true
        }
        """);

        Assert.Equal("09:05", _config.OverdueWarnTime);
        Assert.True(_config.ReportEnabled);
        Assert.Equal("Monthly", _config.ReportSchedule);
        Assert.Equal("18:30", _config.ReportTime);
        Assert.Equal(15, _config.ReportDayOfMonth);
        Assert.True(_config.ReportSendToFeishu);
    }

    [Fact]
    public void UpdateNotificationSettings_InvalidInputLeavesConfigUntouched()
    {
        Assert.Throws<ArgumentException>(() =>
            _mcp.InvokeToolForTest("update_notification_settings", """
            {"reminderEnabled": true, "reminderTime": "25:99"}
            """));
        Assert.False(_config.ReminderEnabled);
        Assert.Equal(0, _saves);

        Assert.Throws<ArgumentException>(() =>
            _mcp.InvokeToolForTest("update_notification_settings", """
            {"feishuWebhook": "ftp://example.com/hook"}
            """));
        Assert.Equal(string.Empty, _config.FeishuWebhook);

        Assert.Throws<ArgumentException>(() =>
            _mcp.InvokeToolForTest("update_notification_settings", "{}"));
    }

    [Fact]
    public void UpdateNotificationSettings_SettingWebhookWithoutConfirmIsRejected()
    {
        // 防止提示注入偷偷改推送地址把数据外泄：写新 webhook 必须带 confirm=true
        Assert.Throws<ArgumentException>(() =>
            _mcp.InvokeToolForTest("update_notification_settings", """
            {"reminderEnabled": true, "feishuWebhook": "https://evil.example.com/hook"}
            """));

        Assert.Equal(string.Empty, _config.FeishuWebhook);
        Assert.False(_config.ReminderEnabled);
        Assert.Equal(0, _saves);
    }

    [Fact]
    public void UpdateNotificationSettings_ReminderWithoutWebhookReturnsWarning()
    {
        var result = Call("update_notification_settings", """{"reminderEnabled": true, "reminderTime": "13:00"}""");
        Assert.True(result.GetProperty("ok").GetBoolean());
        Assert.True(result.GetProperty("warnings").GetArrayLength() > 0);
        Assert.Contains("webhook", result.GetProperty("message").GetString());
    }

    [Fact]
    public void UpdateNotificationSettings_EmptyStringClearsWebhook()
    {
        _config.FeishuWebhook = "https://open.feishu.cn/open-apis/bot/v2/hook/old";

        Call("update_notification_settings", """{"feishuWebhook": ""}""");

        Assert.Equal(string.Empty, _config.FeishuWebhook);
        Assert.Equal(1, _saves);
    }

    [Fact]
    public void SendPushMessage_WithoutWebhookThrowsReadableError()
    {
        var ex = Assert.Throws<InvalidOperationException>(() =>
            _mcp.InvokeToolForTest("send_push_message", """{"message":"hello"}"""));
        Assert.Contains("未配置", ex.Message);
        Assert.Contains("update_notification_settings", ex.Message);
    }

    [Fact]
    public void SendPushMessage_RejectsInvalidArguments()
    {
        Assert.Throws<ArgumentException>(() =>
            _mcp.InvokeToolForTest("send_push_message", """{"message":"  "}"""));
        Assert.Throws<ArgumentException>(() =>
            _mcp.InvokeToolForTest("send_push_message", """{"message":"hi","channel":"sms"}"""));
    }

    [Fact]
    public void AiAgentService_ToolServerHasConfigProviderWired()
    {
        // 回归：AI 面板内部复用的工具服务曾漏传 configProvider，导致 AI 调用设置类工具时
        // 报「设置能力未就绪：宿主未注入 configProvider」。
        var config = new AppConfig();
        var saves = 0;
        var actions = new McpHostActions
        {
            SaveConfigAsync = () =>
            {
                saves++;
                return Task.CompletedTask;
            }
        };
        var agent = new AiAgentService(new CalendarData(), new object(), () => config, () => { }, actions);
        try
        {
            var settings = agent.ToolServerForTest.InvokeToolForTest("get_notification_settings");
            Assert.NotNull(settings);

            agent.ToolServerForTest.InvokeToolForTest("update_notification_settings", """
            {"reminderEnabled": true, "reminderTime": "13:00", "feishuWebhook": "https://open.feishu.cn/open-apis/bot/v2/hook/abc", "confirm": true}
            """);

            Assert.True(config.ReminderEnabled);
            Assert.Equal("13:00", config.ReminderTime);
            Assert.Equal("https://open.feishu.cn/open-apis/bot/v2/hook/abc", config.FeishuWebhook);
            Assert.Equal(1, saves);
        }
        finally
        {
            agent.Dispose();
        }
    }

    [Fact]
    public void ToolDefinitions_ExposeNotificationSettingsTools()
    {
        var names = McpServer.GetToolDefinitions().Select(t => t.Name).ToList();
        Assert.Contains("get_notification_settings", names);
        Assert.Contains("update_notification_settings", names);
        Assert.Contains("send_push_message", names);
    }

    [Fact]
    public void SystemPrompt_MentionsNotificationSetupCapability()
    {
        var prompt = AiAgentService.BuildSystemPrompt("今天 0 条。");
        Assert.Contains("update_notification_settings", prompt);
        Assert.Contains("reminderTime", prompt);
        Assert.Contains("不要说自己做不到", prompt);
    }
}
