using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using MicaAgenda.App.Helpers;
using MicaAgenda.App.Models;

namespace MicaAgenda.App.Services;

/// <summary>
/// 自动备份：定时导出全年任务为 JSON，保存到本地，并在配置了 WebDAV 时自动上传到远端。
/// 同时提供 JSON 的导入/导出、WebDAV 备份列表拉取与快速导入能力。
/// </summary>
public sealed class BackupService : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly CalendarData _data;
    private readonly object _syncRoot;
    private readonly Func<AppConfig> _configProvider;
    private readonly System.Threading.Timer _timer;
    private readonly WebDavClient _webDav = new();
    private readonly object _stateLock = new();
    private DateOnly _lastBackupDate;
    private int _backing;
    private DateTime _nextRetryAt = DateTime.MinValue;

    public BackupService(CalendarData data, object syncRoot, Func<AppConfig> configProvider)
    {
        _data = data;
        _syncRoot = syncRoot;
        _configProvider = configProvider;
        _lastBackupDate = LoadLastBackupDate();
        // 立即执行一次（处理开机补备份），随后每 30 秒检查一次
        _timer = new System.Threading.Timer(_ => _ = CheckAsync(), null, TimeSpan.Zero, TimeSpan.FromSeconds(30));
    }

    /// <summary>每个周期最多保留的备份文件数，超出后从最旧开始删。</summary>
    private const int MaxBackupFiles = 30;

    /// <summary>获取本地备份目录。</summary>
    public static string GetBackupDirectory()
    {
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        return Path.Combine(appData, "MicaAgenda", "backups");
    }

    private static void RotateBackups(string dir)
    {
        try
        {
            if (!Directory.Exists(dir))
            {
                return;
            }

            var files = new DirectoryInfo(dir)
                .GetFiles("micaagenda-backup-*.json")
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .ToList();

            for (var i = MaxBackupFiles; i < files.Count; i++)
            {
                try
                {
                    files[i].Delete();
                }
                catch
                {
                    // 单个删不掉不能影响其它文件
                }
            }
        }
        catch
        {
            // 轮转是"卫生"，不是核心流程；失败了还有最坏情况
        }
    }

    private async Task CheckAsync()
    {
        // 备份耗时可能超过 30 秒的定时器周期，用原子标记防止重入重复备份
        if (Interlocked.Exchange(ref _backing, 1) == 1)
        {
            return;
        }

        try
        {
            var config = _configProvider();
            if (!config.BackupEnabled)
            {
                return;
            }

            if (!TimeOnly.TryParse(config.BackupTime, out var backupTime))
            {
                return;
            }

            var now = DateTime.Now;
            var today = DateOnly.FromDateTime(now);
            var currentTime = TimeOnly.FromDateTime(now);

            // 今天已备份过，跳过
            if (GetLastBackupDate() == today)
            {
                return;
            }

            // 还没到备份时间，等待
            if (currentTime < backupTime)
            {
                return;
            }

            // 上次失败后的冷却期内不重试，避免 WebDAV 不可达时每 30 秒重复上传
            if (now < _nextRetryAt)
            {
                return;
            }

            // 已到（或已过）备份时间：执行备份。
            // 判定"今天已备份"必须所有已启用的目标都成功：本地保存成功，且（未配置 WebDAV 或 WebDAV 上传成功）。
            // 否则 5 分钟后重试，而不是把失败的一天当成已完成。
            var result = await RunBackupAsync();
            var localOk = !string.IsNullOrWhiteSpace(result.LocalPath);
            var webDavConfigured = !string.IsNullOrWhiteSpace(config.WebDavUrl);
            var webDavOk = !webDavConfigured || result.WebDavUploaded;

            if (localOk && webDavOk)
            {
                _nextRetryAt = DateTime.MinValue;
                SetLastBackupDate(today);
            }
            else
            {
                _nextRetryAt = DateTime.Now.AddMinutes(5);
                AppLog.Error(null, "BackupService: 备份未完全成功，5 分钟后重试：" + string.Join("；", result.Errors));
            }
        }
        catch (Exception ex)
        {
            // 定时器回调是 async Task（线程池），异常不会终止进程，但仍有必要记日志兜底
            AppLog.Error(ex, "BackupService");
        }
        finally
        {
            Interlocked.Exchange(ref _backing, 0);
        }
    }

    private DateOnly GetLastBackupDate()
    {
        lock (_stateLock)
        {
            return _lastBackupDate;
        }
    }

    private void SetLastBackupDate(DateOnly date)
    {
        lock (_stateLock)
        {
            _lastBackupDate = date;
        }

        SaveLastBackupDate(date);
    }

    private static string GetStatePath()
    {
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        return Path.Combine(appData, "MicaAgenda", "backup-state.json");
    }

    private static DateOnly LoadLastBackupDate()
    {
        try
        {
            var path = GetStatePath();
            if (!File.Exists(path))
            {
                return DateOnly.MinValue;
            }

            var json = File.ReadAllText(path);
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("lastBackupDate", out var el) &&
                DateOnly.TryParse(el.GetString(), out var date))
            {
                return date;
            }
        }
        catch
        {
            // 忽略读取失败
        }

        return DateOnly.MinValue;
    }

    private static void SaveLastBackupDate(DateOnly date)
    {
        try
        {
            var path = GetStatePath();
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrWhiteSpace(dir))
            {
                Directory.CreateDirectory(dir);
            }

            var json = JsonSerializer.Serialize(new { lastBackupDate = date.ToString("yyyy-MM-dd") });
            File.WriteAllText(path, json);
        }
        catch
        {
            // 忽略写入失败
        }
    }

    /// <summary>
    /// 立即执行一次备份：导出全年任务 JSON，保存到本地；配置了 WebDAV 时再上传到远端。
    /// 上传失败不会影响本地备份，失败原因记在 <see cref="BackupResult.Errors"/> 里。
    /// </summary>
    public async Task<BackupResult> RunBackupAsync()
    {
        var config = _configProvider();
        var result = new BackupResult();

        // 1. 导出 JSON（时间戳只取一次：本地文件与 WebDAV 远端文件名必须完全一致）
        string json;
        var now = DateTime.Now;
        var year = now.Year;
        var fileName = BuildBackupFileName(year, now);
        lock (_syncRoot)
        {
            json = BuildExportJson(year);
        }

        // 2. 保存到本地文件
        try
        {
            var dir = GetBackupDirectory();
            Directory.CreateDirectory(dir);
            var filePath = Path.Combine(dir, fileName);
            await File.WriteAllTextAsync(filePath, json, new UTF8Encoding(false));
            result.LocalPath = filePath;

            // 写完顺手轮转：每天一份没限制，一年下来 365 个 ~1MB 文件就是 300MB+，
            // 默认保留最近 30 份够用户回看历史又不会把磁盘撑爆。
            RotateBackups(dir);
        }
        catch (Exception ex)
        {
            result.Errors.Add($"本地保存失败: {ex.Message}");
        }

        // 3. 上传到 WebDAV（配置了地址才执行）
        if (!string.IsNullOrWhiteSpace(config.WebDavUrl))
        {
            try
            {
                await _webDav.UploadAsync(
                    config.WebDavUrl,
                    config.WebDavUsername,
                    config.WebDavPassword,
                    config.WebDavDirectory,
                    fileName,
                    json);
                result.WebDavUploaded = true;
                result.WebDavRemotePath = BuildRemoteDisplayPath(config.WebDavDirectory, fileName);
            }
            catch (Exception ex)
            {
                result.Errors.Add($"WebDAV 上传失败: {ex.Message}");
            }
        }

        return result;
    }

    /// <summary>备份文件名：micaagenda-backup-年份-yyyyMMdd-HHmmss.json。</summary>
    public static string BuildBackupFileName(int year, DateTime timestamp)
        => $"micaagenda-backup-{year}-{timestamp:yyyyMMdd-HHmmss}.json";

    /// <summary>拼给界面展示的远端路径（不含服务器地址，避免日志里带出主机信息）。</summary>
    public static string BuildRemoteDisplayPath(string? directory, string fileName)
    {
        var dir = (directory ?? string.Empty).Trim().Replace('\\', '/').Trim('/');
        return dir.Length == 0 ? fileName : $"{dir}/{fileName}";
    }

    /// <summary>导出全年任务为 JSON 字符串。</summary>
    public string ExportYearJson(int year)
    {
        lock (_syncRoot)
        {
            return BuildExportJson(year);
        }
    }

    /// <summary>
    /// 从 JSON 导入任务。
    /// <paramref name="replaceExisting"/> = false：按 Id 合并，已存在的跳过，返回新增数量；
    /// = true：先清空现有全部任务再导入（覆盖恢复），返回导入数量。
    /// </summary>
    public int ImportJson(string json, bool replaceExisting = false)
    {
        // 先确认确实是本程序的备份结构（含 tasks 字段），避免把任意 JSON 当成"0 条任务"静默导入
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object
                || !doc.RootElement.TryGetProperty("tasks", out var tasksEl)
                || tasksEl.ValueKind != JsonValueKind.Array)
            {
                throw new InvalidOperationException("备份文件内容无法识别：缺少 tasks 数组。");
            }
        }
        catch (JsonException ex)
        {
            throw new InvalidOperationException("备份文件不是合法的 JSON：" + ex.Message);
        }

        var imported = JsonSerializer.Deserialize<BackupFile>(json, JsonOptions);
        if (imported?.Tasks is null)
        {
            throw new InvalidOperationException("备份文件内容无法识别：缺少 tasks 字段。");
        }

        if (imported.Tasks.Count == 0 && !replaceExisting)
        {
            return 0;
        }

        int added = 0;
        lock (_syncRoot)
        {
            if (replaceExisting)
            {
                _data.Tasks.Clear();
            }

            var existingIds = _data.Tasks.Select(t => t.Id).ToHashSet();
            foreach (var task in imported.Tasks.OfType<CalendarTask>())
            {
                if (string.IsNullOrWhiteSpace(task.Title))
                {
                    continue;
                }

                task.Title = task.Title.Trim();
                if (existingIds.Contains(task.Id))
                {
                    continue;
                }

                _data.Tasks.Add(task);
                existingIds.Add(task.Id);
                added++;
            }
        }

        return added;
    }

    // ===== WebDAV：测试 / 列出 / 拉取导入 =====

    /// <summary>用面板当前填写的值测试 WebDAV 连接（不必先保存配置）。</summary>
    public Task<WebDavTestResult> TestWebDavAsync(string url, string? userName, string? password, string? directory)
        => _webDav.TestAsync(url, userName, password, directory);

    /// <summary>按已保存的配置列出远端备份（最新在前）。</summary>
    public Task<List<WebDavBackupEntry>> ListWebDavBackupsAsync()
    {
        var config = _configProvider();
        // 拉取目录与备份目录分开配置：留空时沿用备份目录，兼容旧配置
        var pullDir = string.IsNullOrWhiteSpace(config.WebDavPullDirectory)
            ? config.WebDavDirectory
            : config.WebDavPullDirectory;
        return ListWebDavBackupsAsync(config.WebDavUrl, config.WebDavUsername, config.WebDavPassword, pullDir);
    }

    /// <summary>按面板当前填写的值列出远端备份（不必先保存配置）。</summary>
    public Task<List<WebDavBackupEntry>> ListWebDavBackupsAsync(
        string url, string? userName, string? password, string? directory)
        => _webDav.ListBackupsAsync(url, userName, password, directory);

    /// <summary>
    /// 从 WebDAV 拉取指定备份并导入。
    /// <paramref name="replaceExisting"/> = false 合并导入；= true 清空现有任务后覆盖恢复。
    /// 返回导入的任务数。
    /// </summary>
    public async Task<int> ImportWebDavBackupAsync(WebDavBackupEntry entry, bool replaceExisting = false)
    {
        var config = _configProvider();
        var pullDir = string.IsNullOrWhiteSpace(config.WebDavPullDirectory)
            ? config.WebDavDirectory
            : config.WebDavPullDirectory;
        return await ImportWebDavBackupAsync(
            entry, replaceExisting, config.WebDavUrl, config.WebDavUsername, config.WebDavPassword, pullDir);
    }

    /// <summary>按面板当前填写的值从 WebDAV 拉取指定备份并导入。</summary>
    public async Task<int> ImportWebDavBackupAsync(
        WebDavBackupEntry entry, bool replaceExisting,
        string url, string? userName, string? password, string? directory)
    {
        var json = await _webDav.DownloadAsync(url, userName, password, directory, entry);
        return ImportJson(json, replaceExisting);
    }

    private string BuildExportJson(int year)
    {
        var tasks = _data.Tasks
            .Where(t => t.Date.Year == year)
            .OrderBy(t => t.Date)
            .ThenBy(t => t.CreatedAt)
            .ToList();

        var file = new BackupFile
        {
            App = "MicaAgenda",
            Version = 1,
            ExportedAt = DateTimeOffset.Now,
            Year = year,
            Tasks = tasks
        };

        return JsonSerializer.Serialize(file, JsonOptions);
    }

    public void Dispose()
    {
        _timer.Dispose();
        _webDav.Dispose();
    }

    /// <summary>导出文件的结构。</summary>
    public sealed class BackupFile
    {
        public string App { get; set; } = "MicaAgenda";
        public int Version { get; set; } = 1;
        public DateTimeOffset ExportedAt { get; set; }
        public int Year { get; set; }
        public List<CalendarTask> Tasks { get; set; } = [];
    }
}

/// <summary>备份执行结果。</summary>
public sealed class BackupResult
{
    public bool WebDavUploaded { get; set; }
    public string? WebDavRemotePath { get; set; }
    public string? LocalPath { get; set; }
    public List<string> Errors { get; } = [];
}
