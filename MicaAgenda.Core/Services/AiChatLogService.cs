using System.IO;
using System.Text;
using System.Text.Json;

namespace MicaAgenda.App.Services;

/// <summary>一条 AI 对话日志（谁说的、什么时候、内容）。</summary>
public sealed record AiChatLogEntry(DateTime Time, string Role, string Content);

/// <summary>
/// AI 对话日志：只跟随「当前最新的一段对话」，不保留历史。
/// 所有记录写在单个文件（%APPDATA%\MicaAgenda\ai-logs\ai-chat-current.jsonl）里，
/// 用户点「＋」新开对话（或重新打开面板 / 程序启动）时调用 <see cref="Reset"/> 直接清空；
/// 旧版本按天拆分的 ai-chat-yyyyMMdd.jsonl 历史文件也会在读写时顺手删除。
/// 记录失败永远不影响对话主流程（静默吞掉）。
/// </summary>
public static class AiChatLogService
{
    private static readonly object Gate = new();

    private const string CurrentFileName = "ai-chat-current.jsonl";

    public static string LogDirectory
    {
        get
        {
            var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            return Path.Combine(appData, "MicaAgenda", "ai-logs");
        }
    }

    private static string CurrentFile => Path.Combine(LogDirectory, CurrentFileName);

    /// <summary>追加一条日志到当前对话。任何异常（磁盘/权限/序列化）都静默吞掉。</summary>
    public static void Append(string role, string content)
    {
        if (string.IsNullOrWhiteSpace(content))
        {
            return;
        }

        try
        {
            lock (Gate)
            {
                var directory = LogDirectory;
                Directory.CreateDirectory(directory);
                DeleteLegacyFiles(directory);

                var entry = new AiChatLogEntry(DateTime.Now, role, content);
                var line = JsonSerializer.Serialize(entry);
                File.AppendAllText(CurrentFile, line + Environment.NewLine, new UTF8Encoding(false));
            }
        }
        catch
        {
            // 日志写不进去不影响对话主流程
        }
    }

    /// <summary>
    /// 清空当前对话日志（新开对话 / 面板初始化时调用）：删除当前日志文件与旧版按天保存的历史日志。
    /// </summary>
    public static void Reset()
    {
        try
        {
            lock (Gate)
            {
                var directory = LogDirectory;
                if (!Directory.Exists(directory))
                {
                    return;
                }

                if (File.Exists(CurrentFile))
                {
                    File.Delete(CurrentFile);
                }

                DeleteLegacyFiles(directory);
            }
        }
        catch
        {
            // 清不掉也不影响对话
        }
    }

    /// <summary>读取当前对话的全部日志（按时间升序），返回可直接展示的多行文本。</summary>
    public static string ReadAll()
    {
        try
        {
            lock (Gate)
            {
                var directory = LogDirectory;
                if (!Directory.Exists(directory))
                {
                    return string.Empty;
                }

                // 顺手清掉旧版按天保存的历史日志：用户要求历史不再保留
                DeleteLegacyFiles(directory);

                if (!File.Exists(CurrentFile))
                {
                    return string.Empty;
                }

                var lines = new List<(DateTime Time, string Text)>();
                foreach (var line in File.ReadLines(CurrentFile))
                {
                    if (string.IsNullOrWhiteSpace(line))
                    {
                        continue;
                    }

                    try
                    {
                        var entry = JsonSerializer.Deserialize<AiChatLogEntry>(line);
                        if (entry is not null)
                        {
                            lines.Add((entry.Time, Format(entry)));
                        }
                    }
                    catch
                    {
                        // 单行损坏跳过，不影响其余日志
                    }
                }

                return string.Join(
                    Environment.NewLine,
                    lines.OrderBy(item => item.Time).Select(item => item.Text));
            }
        }
        catch
        {
            return string.Empty;
        }
    }

    private static string Format(AiChatLogEntry entry)
    {
        var who = entry.Role switch
        {
            "user" => "我",
            "assistant" => "AI",
            var other => other
        };

        return $"[{entry.Time:MM-dd HH:mm}] {who}：{entry.Content.Replace("\r", " ").Replace("\n", " ")}";
    }

    /// <summary>删除旧版本按天拆分的 ai-chat-yyyyMMdd.jsonl 历史日志（只保留当前对话文件）。</summary>
    private static void DeleteLegacyFiles(string directory)
    {
        try
        {
            foreach (var file in Directory.GetFiles(directory, "ai-chat-*.jsonl"))
            {
                if (string.Equals(Path.GetFileName(file), CurrentFileName, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                File.Delete(file);
            }
        }
        catch
        {
            // 单个删不掉不影响当前日志
        }
    }
}
