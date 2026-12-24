using System.Text.Json;
using MicaAgenda.App.Models;

namespace MicaAgenda.App.Services;

/// <summary>
/// McpServer 的「其余应用设置」工具：补齐提醒 / 推送之外，AI 还能直接触达的设置项 ——
/// 应用状态（版本 / API / MCP 地址）、备份与 WebDAV 配置及远端备份导入、AI 自身参数（模型 / 温度 / 思考）、
/// 桌面行为（锁定位置 / 开机自启）、节假日刷新、清空全部任务。
/// </summary>
public sealed partial class McpServer
{
    // ===== 应用状态（只读）=====

    private object GetAppStatus()
    {
        var config = RequireConfig();
        var addresses = (config.McpAddresses is { Count: > 0 } ? config.McpAddresses : LocalAddressCatalog.GetCandidates().Select(c => c.Address).ToList());
        var autoStart = false;
        try
        {
            autoStart = OperatingSystem.IsWindows() && AutoStartService.IsEnabled();
        }
        catch
        {
            // 读注册表失败按未开启处理
        }

        return new
        {
            version = UpdateService.Normalize(UpdateService.CurrentAppVersion()),
            api = new
            {
                enabled = config.ApiEnabled,
                port = config.ApiPort,
                tokenConfigured = !string.IsNullOrWhiteSpace(config.ApiToken)
            },
            mcp = new
            {
                enabled = config.McpEnabled,
                port = config.McpPort,
                tokenConfigured = !string.IsNullOrWhiteSpace(string.IsNullOrWhiteSpace(config.McpToken) ? config.ApiToken : config.McpToken),
                addresses,
                endpoint = $"http://<地址>:{config.McpPort}/mcp"
            },
            ai = new
            {
                enabled = config.AiEnabled,
                model = config.AiModel,
                baseUrl = config.AiBaseUrl,
                thinkingEnabled = config.AiThinkingEnabled,
                temperature = config.AiTemperature,
                externalMcpServers = (config.ExternalMcpServers ?? []).Count(s => s.Enabled)
            },
            desktop = new
            {
                lockWindow = config.LockWindow,
                autoStart,
                autoStartSupported = OperatingSystem.IsWindows()
            },
            backup = new
            {
                enabled = config.BackupEnabled,
                time = config.BackupTime,
                webDavConfigured = !string.IsNullOrWhiteSpace(config.WebDavUrl),
                webDavDirectory = config.WebDavDirectory
            },
            reminder = new
            {
                enabled = config.ReminderEnabled,
                time = config.ReminderTime,
                overdueWarnEnabled = config.OverdueWarnEnabled,
                overdueWarnTime = config.OverdueWarnTime
            },
            report = new
            {
                enabled = config.ReportEnabled,
                schedule = config.ReportSchedule,
                time = config.ReportTime,
                dayOfWeek = config.ReportDayOfWeek,
                dayOfMonth = config.ReportDayOfMonth
            },
            update = new
            {
                autoCheckUpdate = config.AutoCheckUpdate,
                mirrorConfigured = !string.IsNullOrWhiteSpace(config.UpdateMirrorPrefix)
            }
        };
    }

    // ===== 备份与 WebDAV 设置 =====

    private object GetBackupSettings()
    {
        var config = RequireConfig();
        return BuildBackupSettingsDto(config);
    }

    private static object BuildBackupSettingsDto(AppConfig config) => new
    {
        backupEnabled = config.BackupEnabled,
        backupTime = config.BackupTime,
        webDavConfigured = !string.IsNullOrWhiteSpace(config.WebDavUrl),
        webDavUrl = config.WebDavUrl,
        webDavUsername = config.WebDavUsername,
        webDavPasswordConfigured = !string.IsNullOrEmpty(config.WebDavPassword),
        webDavPassword = string.IsNullOrEmpty(config.WebDavPassword) ? "未配置" : "已配置（已隐藏）",
        webDavDirectory = config.WebDavDirectory,
        localBackupDirectory = BackupService.GetBackupDirectory(),
        note = "WebDAV 密码属于凭据，这里不回显；修改请调用 update_backup_settings 并传 webDavPassword。"
    };

    private object UpdateBackupSettings(JsonElement args)
    {
        var config = RequireConfig();
        var updated = new List<string>();

        bool? backupEnabled = GetArgBool(args, "backupEnabled");
        string? backupTime = null;
        if (TryGetArg(args, "backupTime", out var btEl) && btEl.ValueKind == JsonValueKind.String)
        {
            backupTime = NormalizeTime(btEl.GetString(), "backupTime");
        }

        // 先校验 webDavUrl（空字符串 = 清空配置）
        string? webDavUrl = null;
        var urlProvided = false;
        if (TryGetArg(args, "webDavUrl", out var urlEl))
        {
            urlProvided = true;
            var value = urlEl.ValueKind == JsonValueKind.Null ? string.Empty : (urlEl.GetString() ?? string.Empty).Trim();
            if (value.Length > 0
                && (!Uri.TryCreate(value, UriKind.Absolute, out var uri)
                    || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)))
            {
                throw new ArgumentException("webDavUrl must start with http:// or https:// (or empty string to clear)");
            }

            webDavUrl = value;
        }

        // 安全门禁：写入新的 WebDAV 地址后，run_backup 会把全年任务 JSON 上传到该服务器；
        // 必须确认是用户本人提供并同意的，防止提示注入把备份导到外部地址。清空地址不需要 confirm。
        if (urlProvided && !string.IsNullOrEmpty(webDavUrl) && (GetArgBool(args, "confirm") ?? false) != true)
        {
            throw new ArgumentException(
                "修改 WebDAV 地址属于敏感设置（备份会上传到该服务器）：请确认该地址是用户本人提供并同意写入的，然后在参数里传 confirm=true 再调用（清空地址不需要 confirm）。");
        }

        string? webDavUsername = null;
        var userProvided = TryGetArg(args, "webDavUsername", out var userEl);
        if (userProvided)
        {
            webDavUsername = (userEl.GetString() ?? string.Empty).Trim();
        }

        string? webDavPassword = null;
        var passProvided = TryGetArg(args, "webDavPassword", out var passEl);
        if (passProvided)
        {
            webDavPassword = passEl.ValueKind == JsonValueKind.Null ? string.Empty : (passEl.GetString() ?? string.Empty);
        }

        string? webDavDirectory = null;
        var dirProvided = TryGetArg(args, "webDavDirectory", out var dirEl);
        if (dirProvided)
        {
            webDavDirectory = (dirEl.GetString() ?? string.Empty).Trim();
        }

        if (backupEnabled is { } be)
        {
            config.BackupEnabled = be;
            updated.Add("backupEnabled");
        }

        if (backupTime is not null)
        {
            config.BackupTime = backupTime;
            updated.Add("backupTime");
        }

        if (urlProvided)
        {
            config.WebDavUrl = webDavUrl!;
            updated.Add("webDavUrl");
        }

        if (userProvided)
        {
            config.WebDavUsername = webDavUsername!;
            updated.Add("webDavUsername");
        }

        if (passProvided)
        {
            config.WebDavPassword = webDavPassword!;
            updated.Add("webDavPassword");
        }

        if (dirProvided)
        {
            config.WebDavDirectory = webDavDirectory!;
            updated.Add("webDavDirectory");
        }

        if (updated.Count == 0)
        {
            throw new ArgumentException(
                "没有可修改的字段。可用字段：backupEnabled、backupTime、webDavUrl、webDavUsername、webDavPassword、webDavDirectory");
        }

        PersistConfig();

        return new
        {
            ok = true,
            verified = true,
            updated,
            settings = BuildBackupSettingsDto(config),
            message = $"备份设置已更新（{string.Join("、", updated)}）。"
        };
    }

    // ===== WebDAV 远端备份：列表与导入 =====

    private object ListWebDavBackups()
    {
        var config = RequireConfig();
        if (string.IsNullOrWhiteSpace(config.WebDavUrl))
        {
            throw new InvalidOperationException("未配置 WebDAV 地址：请先调用 update_backup_settings 设置 webDavUrl（以及账号密码）。");
        }

        var list = _hostActions?.ListWebDavBackupsAsync
                   ?? throw new InvalidOperationException("WebDAV 备份能力未就绪：宿主未注入备份服务。");
        var entries = list().GetAwaiter().GetResult();
        return new
        {
            count = entries.Count,
            backups = entries.Select(e => new
            {
                name = e.Name,
                modifiedAt = e.ModifiedAt?.ToString("yyyy-MM-dd HH:mm"),
                size = e.Size,
                display = e.DisplayText
            }).ToList(),
            note = entries.Count == 0 ? "远端目录里还没有备份文件。" : "导入时把 name 传给 import_webdav_backup。"
        };
    }

    private object ImportWebDavBackup(JsonElement args)
    {
        _ = RequireConfig();
        var name = (GetArgString(args, "name") ?? string.Empty).Trim();
        if (name.Length == 0)
        {
            throw new ArgumentException("name is required（先用 list_webdav_backups 查看可用备份文件名）");
        }

        var mode = (GetArgString(args, "mode") ?? "merge").Trim().ToLowerInvariant();
        if (mode is not ("merge" or "replace"))
        {
            throw new ArgumentException("mode must be one of: merge, replace");
        }

        var replaceExisting = mode == "replace";
        if (replaceExisting && (GetArgBool(args, "confirm") ?? false) != true)
        {
            throw new ArgumentException(
                "覆盖导入（mode=replace）会先清空当前全部任务，不可撤销：请先向用户说明影响并征得明确同意，然后在参数里传 confirm=true。");
        }

        var import = _hostActions?.ImportWebDavBackupAsync
                     ?? throw new InvalidOperationException("WebDAV 备份能力未就绪：宿主未注入备份服务。");
        var count = import(name, replaceExisting).GetAwaiter().GetResult();
        return new
        {
            ok = true,
            name,
            mode,
            imported = count,
            message = replaceExisting
                ? $"已用远端备份 {name} 覆盖导入 {count} 条任务。"
                : $"已从远端备份 {name} 合并导入 {count} 条新任务。"
        };
    }

    // ===== AI 自身设置 =====

    private object GetAiSettings()
    {
        var config = RequireConfig();
        return BuildAiSettingsDto(config);
    }

    private static object BuildAiSettingsDto(AppConfig config) => new
    {
        enabled = config.AiEnabled,
        baseUrl = config.AiBaseUrl,
        model = config.AiModel,
        apiKeyConfigured = !string.IsNullOrWhiteSpace(config.AiApiKey),
        apiKey = string.IsNullOrWhiteSpace(config.AiApiKey) ? "未配置" : "已配置（已隐藏）",
        thinkingEnabled = config.AiThinkingEnabled,
        temperature = config.AiTemperature,
        autoCompleteUrl = config.AiAutoCompleteUrl,
        externalMcpServers = (config.ExternalMcpServers ?? []).Select(s => new { s.Name, s.Enabled }).ToList()
    };

    private object UpdateAiSettings(JsonElement args)
    {
        var config = RequireConfig();
        var updated = new List<string>();

        string? baseUrl = null;
        if (TryGetArg(args, "baseUrl", out var urlEl) && urlEl.ValueKind == JsonValueKind.String)
        {
            baseUrl = (urlEl.GetString() ?? string.Empty).Trim();
            if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri)
                || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            {
                throw new ArgumentException("baseUrl must start with http:// or https://");
            }
        }

        string? apiKey = null;
        if (TryGetArg(args, "apiKey", out var keyEl) && keyEl.ValueKind == JsonValueKind.String)
        {
            apiKey = (keyEl.GetString() ?? string.Empty).Trim();
            if (apiKey.Length == 0)
            {
                throw new ArgumentException("apiKey must not be empty");
            }
        }

        string? model = null;
        if (TryGetArg(args, "model", out var modelEl) && modelEl.ValueKind == JsonValueKind.String)
        {
            model = (modelEl.GetString() ?? string.Empty).Trim();
            if (model.Length == 0)
            {
                throw new ArgumentException("model must not be empty");
            }
        }

        double? temperature = null;
        if (TryGetArg(args, "temperature", out var tempEl) && tempEl.ValueKind == JsonValueKind.Number
            && tempEl.TryGetDouble(out var tempValue))
        {
            if (tempValue < 0 || tempValue > 2)
            {
                throw new ArgumentException("temperature must be between 0 and 2");
            }

            temperature = Math.Round(tempValue, 2);
        }

        bool? thinkingEnabled = GetArgBool(args, "thinkingEnabled");
        bool? autoCompleteUrl = GetArgBool(args, "autoCompleteUrl");

        // 安全门禁：改接口地址或 API Key 会让后续对话（含任务内容）发往新的服务端，
        // 必须确认是用户本人明确要求并提供的，防止提示注入把数据导走。
        if ((baseUrl is not null || apiKey is not null) && (GetArgBool(args, "confirm") ?? false) != true)
        {
            throw new ArgumentException(
                "修改 AI 接口地址（baseUrl）或 API Key 属于敏感设置：请确认是用户本人明确要求并提供的，然后在参数里传 confirm=true 再调用。");
        }

        if (baseUrl is not null)
        {
            config.AiBaseUrl = baseUrl;
            updated.Add("baseUrl");
        }

        if (apiKey is not null)
        {
            config.AiApiKey = apiKey;
            updated.Add("apiKey");
        }

        if (model is not null)
        {
            config.AiModel = model;
            updated.Add("model");
        }

        if (temperature is { } t)
        {
            config.AiTemperature = t;
            updated.Add("temperature");
        }

        if (thinkingEnabled is { } th)
        {
            config.AiThinkingEnabled = th;
            updated.Add("thinkingEnabled");
        }

        if (autoCompleteUrl is { } ac)
        {
            config.AiAutoCompleteUrl = ac;
            updated.Add("autoCompleteUrl");
        }

        if (updated.Count == 0)
        {
            throw new ArgumentException(
                "没有可修改的字段。可用字段：baseUrl、apiKey、model、temperature(0~2)、thinkingEnabled、autoCompleteUrl");
        }

        PersistConfig();

        return new
        {
            ok = true,
            verified = true,
            updated,
            settings = BuildAiSettingsDto(config),
            message = $"AI 设置已更新（{string.Join("、", updated)}），下一轮对话立即生效。"
        };
    }

    // ===== 桌面行为（锁定位置 / 开机自启）=====

    private object UpdateDesktopSettings(JsonElement args)
    {
        var config = RequireConfig();
        var updated = new List<string>();

        var lockWindow = GetArgBool(args, "lockWindow");
        var autoStart = GetArgBool(args, "autoStart");
        if (lockWindow is null && autoStart is null)
        {
            throw new ArgumentException("没有可修改的字段。可用字段：lockWindow、autoStart");
        }

        if (autoStart is not null && !OperatingSystem.IsWindows())
        {
            throw new InvalidOperationException("开机自启仅支持 Windows。");
        }

        if (lockWindow is { } lw)
        {
            config.LockWindow = lw;
            updated.Add("lockWindow");
        }

        if (autoStart is { } auto)
        {
            try
            {
                AutoStartService.SetEnabled(auto);
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException("设置开机自启失败：" + ex.Message);
            }

            config.AutoStart = auto;
            updated.Add("autoStart");
        }

        PersistConfig();

        var autoStartState = false;
        try
        {
            autoStartState = OperatingSystem.IsWindows() && AutoStartService.IsEnabled();
        }
        catch
        {
            // 忽略读取失败
        }

        return new
        {
            ok = true,
            verified = true,
            updated,
            lockWindow = config.LockWindow,
            autoStart = autoStartState,
            message = updated.Contains("lockWindow")
                ? (config.LockWindow ? "已锁定窗口位置（禁止拖动 / 缩放）。" : "已解锁窗口位置。")
                : (autoStartState ? "已开启开机自启动。" : "已关闭开机自启动。")
        };
    }

    // ===== 节假日刷新 =====

    private object RefreshHolidays()
    {
        _ = RequireConfig();
        var refresh = _hostActions?.RefreshHolidaysAsync
                      ?? throw new InvalidOperationException("节假日刷新能力未就绪：宿主未注入刷新实现。");
        var message = refresh().GetAwaiter().GetResult();
        return new { ok = true, message };
    }

    // ===== 清空全部任务（需显式确认）=====

    private object DeleteAllTasks(JsonElement args)
    {
        if ((GetArgBool(args, "confirm") ?? false) != true)
        {
            throw new ArgumentException(
                "清空全部任务不可撤销：请先向用户确认，得到明确同意后在参数里传 confirm=true 再调用。");
        }

        int removed;
        lock (_syncRoot)
        {
            removed = _data.Tasks.Count;
            _data.Tasks.Clear();
        }

        _onDataChanged();
        return new { ok = true, verified = true, deleted = removed, message = $"已清空全部任务（共 {removed} 条）。" };
    }
}
