using System.Text.Json;
using MicaAgenda.App.Models;
using MicaAgenda.App.Services;

namespace MicaAgenda.Tests;

/// <summary>其余设置类工具测试：应用状态、备份/WebDAV、AI 设置、桌面行为、节假日刷新、清空任务。</summary>
public sealed class McpAppSettingsToolsTests
{
    private readonly CalendarData _data = new();
    private readonly AppConfig _config = new();
    private readonly McpServer _mcp;
    private int _saves;
    private List<WebDavBackupEntry> _remoteBackups = [];
    private readonly List<(string Name, bool Replace)> _importCalls = [];

    public McpAppSettingsToolsTests()
    {
        var actions = new McpHostActions
        {
            SaveConfigAsync = () =>
            {
                _saves++;
                return Task.CompletedTask;
            },
            ListWebDavBackupsAsync = () => Task.FromResult(_remoteBackups),
            ImportWebDavBackupAsync = (name, replace) =>
            {
                _importCalls.Add((name, replace));
                return Task.FromResult(replace ? 5 : 2);
            },
            RefreshHolidaysAsync = () => Task.FromResult("节假日数据已刷新并应用到日历。")
        };
        _mcp = new McpServer(
            _data, new object(), () => { }, token: "test-token",
            configProvider: () => _config, hostActions: actions);
    }

    private JsonElement Call(string tool, string argumentsJson = "{}")
    {
        var result = _mcp.InvokeToolForTest(tool, argumentsJson);
        return JsonDocument.Parse(JsonSerializer.Serialize(result)).RootElement;
    }

    [Fact]
    public void GetAppStatus_ReturnsVersionAndMcpEndpointInfo()
    {
        _config.McpPort = 17804;
        _config.McpEnabled = true;
        _config.AiModel = "deepseek-chat";

        var status = Call("get_app_status");

        Assert.False(string.IsNullOrWhiteSpace(status.GetProperty("version").GetString()));
        Assert.Equal(17804, status.GetProperty("mcp").GetProperty("port").GetInt32());
        Assert.Contains("17804", status.GetProperty("mcp").GetProperty("endpoint").GetString());
        Assert.Equal("deepseek-chat", status.GetProperty("ai").GetProperty("model").GetString());
    }

    [Fact]
    public void GetBackupSettings_MasksPassword()
    {
        _config.WebDavUrl = "https://dav.example.com/dav/";
        _config.WebDavUsername = "alice";
        _config.WebDavPassword = "super-secret-app-password";

        var settings = Call("get_backup_settings");

        Assert.True(settings.GetProperty("webDavConfigured").GetBoolean());
        Assert.Equal("https://dav.example.com/dav/", settings.GetProperty("webDavUrl").GetString());
        Assert.Equal("alice", settings.GetProperty("webDavUsername").GetString());
        Assert.True(settings.GetProperty("webDavPasswordConfigured").GetBoolean());
        var masked = settings.GetProperty("webDavPassword").GetString()!;
        Assert.DoesNotContain("super-secret", masked);
    }

    [Fact]
    public void UpdateBackupSettings_AppliesFieldsAndPersists()
    {
        var result = Call("update_backup_settings", """
        {
          "backupEnabled": true,
          "backupTime": "22:30",
          "webDavUrl": "https://dav.example.com/dav/",
          "webDavUsername": "alice",
          "webDavPassword": "pw",
          "webDavDirectory": "Calendar",
          "confirm": true
        }
        """);

        Assert.True(result.GetProperty("ok").GetBoolean());
        Assert.True(_config.BackupEnabled);
        Assert.Equal("22:30", _config.BackupTime);
        Assert.Equal("https://dav.example.com/dav/", _config.WebDavUrl);
        Assert.Equal("alice", _config.WebDavUsername);
        Assert.Equal("pw", _config.WebDavPassword);
        Assert.Equal("Calendar", _config.WebDavDirectory);
        Assert.Equal(1, _saves);

        // 写入新的 WebDAV 地址未带 confirm 时拒绝（防提示注入把备份上传到外部服务器）
        Assert.Throws<ArgumentException>(() =>
            _mcp.InvokeToolForTest("update_backup_settings", """{"webDavUrl":"https://evil.example.com/dav/"}"""));
        Assert.Equal("https://dav.example.com/dav/", _config.WebDavUrl);

        // 清空 WebDAV 地址不需要 confirm
        Call("update_backup_settings", """{"webDavUrl":""}""");
        Assert.Equal(string.Empty, _config.WebDavUrl);
    }

    [Fact]
    public void UpdateBackupSettings_InvalidInputLeavesConfigUntouched()
    {
        Assert.Throws<ArgumentException>(() =>
            _mcp.InvokeToolForTest("update_backup_settings", """
            {"backupEnabled": true, "webDavUrl": "ftp://bad"}
            """));
        Assert.False(_config.BackupEnabled);
        Assert.Equal(string.Empty, _config.WebDavUrl);
        Assert.Equal(0, _saves);

        Assert.Throws<ArgumentException>(() =>
            _mcp.InvokeToolForTest("update_backup_settings", """{"backupTime": "99:99"}"""));
        Assert.Throws<ArgumentException>(() =>
            _mcp.InvokeToolForTest("update_backup_settings", "{}"));
    }

    [Fact]
    public void ListWebDavBackups_RequiresConfigAndReturnsEntries()
    {
        Assert.Throws<InvalidOperationException>(() => _mcp.InvokeToolForTest("list_webdav_backups"));

        _config.WebDavUrl = "https://dav.example.com/dav/";
        _remoteBackups =
        [
            new WebDavBackupEntry("micaagenda-backup-2026-20261224-230000.json",
                new DateTimeOffset(2026, 12, 24, 23, 0, 0, TimeSpan.FromHours(8)), 2048)
        ];

        var result = Call("list_webdav_backups");

        Assert.Equal(1, result.GetProperty("count").GetInt32());
        Assert.Equal("micaagenda-backup-2026-20261224-230000.json",
            result.GetProperty("backups")[0].GetProperty("name").GetString());
    }

    [Fact]
    public void ImportWebDavBackup_MergeWorks_ReplaceNeedsConfirm()
    {
        var merge = Call("import_webdav_backup", """{"name":"micaagenda-backup-2026-20261224-230000.json"}""");
        Assert.Equal(2, merge.GetProperty("imported").GetInt32());
        Assert.Equal("merge", merge.GetProperty("mode").GetString());
        Assert.Equal(("micaagenda-backup-2026-20261224-230000.json", false), _importCalls[0]);

        Assert.Throws<ArgumentException>(() =>
            _mcp.InvokeToolForTest("import_webdav_backup", """{"name":"a.json","mode":"replace"}"""));
        Assert.Single(_importCalls);

        var replace = Call("import_webdav_backup", """{"name":"a.json","mode":"replace","confirm":true}""");
        Assert.Equal(5, replace.GetProperty("imported").GetInt32());
        Assert.Equal(("a.json", true), _importCalls[1]);
    }

    [Fact]
    public void UpdateAiSettings_ChangesModelAndNeverEchoesApiKey()
    {
        _config.AiApiKey = "sk-old-secret";

        var result = Call("update_ai_settings", """
        {"model":"deepseek-chat","temperature":0.2,"thinkingEnabled":true,"apiKey":"sk-new-secret","confirm":true}
        """);

        Assert.True(result.GetProperty("ok").GetBoolean());
        Assert.Equal("deepseek-chat", _config.AiModel);
        Assert.Equal(0.2, _config.AiTemperature);
        Assert.True(_config.AiThinkingEnabled);
        Assert.Equal("sk-new-secret", _config.AiApiKey);
        var settingsJson = result.GetProperty("settings").GetRawText();
        Assert.DoesNotContain("sk-new-secret", settingsJson);

        // 改 baseUrl / apiKey 未带 confirm 时拒绝（防提示注入把对话导到别的服务端）
        Assert.Throws<ArgumentException>(() =>
            _mcp.InvokeToolForTest("update_ai_settings", """{"baseUrl":"https://evil.example.com"}"""));
        Assert.NotEqual("https://evil.example.com", _config.AiBaseUrl);

        Assert.Throws<ArgumentException>(() =>
            _mcp.InvokeToolForTest("update_ai_settings", """{"temperature":3}"""));
        Assert.Throws<ArgumentException>(() =>
            _mcp.InvokeToolForTest("update_ai_settings", """{"baseUrl":"not-a-url"}"""));
    }

    [Fact]
    public void UpdateDesktopSettings_TogglesLockWindow()
    {
        var result = Call("update_desktop_settings", """{"lockWindow":true}""");

        Assert.True(result.GetProperty("ok").GetBoolean());
        Assert.True(_config.LockWindow);
        Assert.True(result.GetProperty("lockWindow").GetBoolean());
        Assert.Equal(1, _saves);

        Call("update_desktop_settings", """{"lockWindow":false}""");
        Assert.False(_config.LockWindow);

        Assert.Throws<ArgumentException>(() =>
            _mcp.InvokeToolForTest("update_desktop_settings", "{}"));
    }

    [Fact]
    public void RefreshHolidays_ReturnsHostMessage()
    {
        var result = Call("refresh_holidays");
        Assert.True(result.GetProperty("ok").GetBoolean());
        Assert.Contains("节假日", result.GetProperty("message").GetString());
    }

    [Fact]
    public void DeleteAllTasks_RequiresExplicitConfirm()
    {
        _data.Tasks.Add(new CalendarTask { Id = Guid.NewGuid(), Date = new DateOnly(2026, 12, 24), Title = "a" });

        Assert.Throws<ArgumentException>(() => _mcp.InvokeToolForTest("delete_all_tasks"));
        Assert.Single(_data.Tasks);

        var result = Call("delete_all_tasks", """{"confirm":true}""");
        Assert.Equal(1, result.GetProperty("deleted").GetInt32());
        Assert.Empty(_data.Tasks);
    }

    [Fact]
    public void ToolDefinitionsAndPrompt_ExposeNewSettingsTools()
    {
        var names = McpServer.GetToolDefinitions().Select(t => t.Name).ToList();
        foreach (var expected in new[]
                 {
                     "get_app_status", "get_backup_settings", "update_backup_settings",
                     "list_webdav_backups", "import_webdav_backup", "get_ai_settings",
                     "update_ai_settings", "update_desktop_settings", "refresh_holidays", "delete_all_tasks"
                 })
        {
            Assert.Contains(expected, names);
        }

        var prompt = AiAgentService.BuildSystemPrompt("今天 0 条。");
        Assert.Contains("get_app_status", prompt);
        Assert.Contains("update_backup_settings", prompt);
        Assert.Contains("confirm=true", prompt);
    }
}
