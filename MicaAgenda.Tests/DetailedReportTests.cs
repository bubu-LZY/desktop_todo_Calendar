using System.Text;
using System.Text.Json;
using MicaAgenda.App.Models;
using MicaAgenda.App.Services;

namespace MicaAgenda.Tests;

/// <summary>
/// 详细文字版报告 + MCP get_task_report：
/// 报告恢复为纯文字并尽可能详细；第三方 Agent 可通过 MCP 拿到文字或结构化数据自行画图。
/// </summary>
public sealed class DetailedReportTests
{
    private static readonly DateOnly Today = new(2026, 9, 20);

    private static TaskReport BuildReport(params CalendarTask[] extra)
    {
        var tasks = new List<CalendarTask>
        {
            Open("考前练车", new DateOnly(2026, 9, 21), new DateOnly(2026, 9, 18)),
            Open("模拟考试", new DateOnly(2026, 9, 22), new DateOnly(2026, 9, 18),
                completedAt: new DateTimeOffset(2026, 9, 20, 10, 0, 0, TimeSpan.FromHours(8))),
            Open("区间内到期", new DateOnly(2026, 9, 19), new DateOnly(2026, 9, 18)),
            Open("马克思-自考", new DateOnly(2026, 10, 24), new DateOnly(2026, 9, 20)),
        };
        tasks.AddRange(extra);

        var data = new CalendarData { Tasks = tasks };
        return TaskReportBuilder.Build(data, new object(), new DateOnly(2026, 9, 14), Today, isMonthly: false);
    }

    private static CalendarTask Open(
        string title,
        DateOnly date,
        DateOnly createdOn,
        DateTimeOffset? completedAt = null) => new()
    {
        Id = Guid.NewGuid(),
        Title = title,
        Date = date,
        CreatedAt = new DateTimeOffset(createdOn.ToDateTime(new TimeOnly(9, 0)), TimeSpan.FromHours(8)),
        IsCompleted = completedAt is not null,
        CompletedAt = completedAt
    };

    [Fact]
    public void RenderText_IsDetailedPlainTextWithDailyTrendAndDefinitions()
    {
        var text = TaskReportBuilder.RenderText(BuildReport(
            Open("<script>alert(1)</script>", new DateOnly(2026, 9, 19), new DateOnly(2026, 9, 18))));

        Assert.Contains("【桌面日历 · 周报】", text);
        Assert.Contains("📊 总览", text);
        Assert.Contains("📈 每日趋势（到期 / 完成 / 新建 / 累计完成率）", text);
        Assert.True(text.Contains("09/19：到期 2 · 完成 0 · 新建 0", StringComparison.Ordinal), text);
        Assert.Contains("📐 口径说明", text);
        Assert.Contains("耗时最长", text);
        Assert.Contains("至今未完成", text);
        Assert.Contains("还有 1 天到期", text);
        Assert.DoesNotContain("已拖", text);
        // 文字版按原样保留用户标题，不引入任何 HTML 标记
        Assert.Contains("<script>alert(1)</script>", text);
        Assert.DoesNotContain("<html", text);
    }

    [Fact]
    public void BothMarkdownDialects_CarryDailyTrendAndDefinitions()
    {
        var report = BuildReport();
        var wecom = TaskReportBuilder.RenderMarkdown(report);
        var feishu = TaskReportBuilder.RenderFeishuMarkdown(report);

        foreach (var body in new[] { wecom, feishu })
        {
            Assert.Contains("📈 每日趋势", body);
            Assert.Contains("09/19：到期", body);
            Assert.Contains("📐 口径说明", body);
            Assert.Contains("还有 1 天到期", body);
        }

        foreach (var raw in feishu.Split('\n'))
        {
            var line = raw.TrimStart();
            Assert.False(line.StartsWith('#'));
            Assert.False(line.StartsWith('>'));
            Assert.False(line.StartsWith("- "));
        }
    }

    [Fact]
    public void SplitByBytes_KeepsEverySegmentWithinLimitAndNoBrokenRune()
    {
        var text = string.Join("\n", Enumerable.Range(1, 30).Select(i => $"第{i}条：复习任务与统计分析详情"));
        var chunks = WebhookSender.SplitByBytes(text, 180);

        Assert.True(chunks.Count > 1);
        Assert.All(chunks, c => Assert.True(Encoding.UTF8.GetByteCount(c) <= 180));
        Assert.Equal(text, string.Join("\n", chunks));
        Assert.DoesNotContain('\uFFFD', string.Join(string.Empty, chunks));
    }

    [Fact]
    public void GetTaskReport_IsExposedInToolDefinitions()
    {
        var tool = Assert.Single(McpServer.GetToolDefinitions(), t => t.Name == "get_task_report");
        var schema = JsonSerializer.Serialize(tool.InputSchema);
        Assert.Contains("period", schema);
        Assert.Contains("format", schema);
        Assert.Contains("start", schema);
        Assert.Contains("limit", schema);
    }

    [Fact]
    public void GetTaskReport_TextAndDailySeries()
    {
        var data = new CalendarData
        {
            Tasks =
            [
                Open("考前练车", new DateOnly(2026, 9, 21), new DateOnly(2026, 9, 18)),
                Open("区间内到期", new DateOnly(2026, 9, 19), new DateOnly(2026, 9, 18),
                    completedAt: new DateTimeOffset(2026, 9, 20, 10, 0, 0, TimeSpan.FromHours(8)))
            ]
        };
        var mcp = new McpServer(data, new object(), () => { }, "test-token");

        var result = JsonDocument.Parse(JsonSerializer.Serialize(mcp.InvokeToolForTest("get_task_report",
            """{"start":"2026-09-14","end":"2026-09-20","format":"text"}"""))).RootElement;

        Assert.True(result.GetProperty("ok").GetBoolean());
        Assert.Equal("2026-09-14", result.GetProperty("periodStart").GetString());
        Assert.Equal("2026-09-20", result.GetProperty("periodEnd").GetString());
        Assert.Equal("区间报告", result.GetProperty("kind").GetString());
        var report = result.GetProperty("report").GetString()!;
        Assert.Contains("📈 每日趋势", report);
        Assert.Contains("区间内到期", report);
        Assert.Contains("还有 1 天到期", report);
        Assert.Equal(7, result.GetProperty("daily").GetArrayLength());
        Assert.Equal(JsonValueKind.Null, result.GetProperty("data").ValueKind);
    }

    [Fact]
    public void GetTaskReport_JsonFormatReturnsStructuredDataForCharting()
    {
        var data = new CalendarData
        {
            Tasks =
            [
                Open("考前练车", new DateOnly(2026, 9, 21), new DateOnly(2026, 9, 18)),
                Open("区间内到期", new DateOnly(2026, 9, 19), new DateOnly(2026, 9, 18),
                    completedAt: new DateTimeOffset(2026, 9, 20, 10, 0, 0, TimeSpan.FromHours(8)))
            ]
        };
        var mcp = new McpServer(data, new object(), () => { }, "test-token");

        var result = JsonDocument.Parse(JsonSerializer.Serialize(mcp.InvokeToolForTest("get_task_report",
            """{"start":"2026-09-14","end":"2026-09-20","format":"json","limit":20}"""))).RootElement;

        Assert.Equal("json", result.GetProperty("format").GetString());
        Assert.Equal(20, result.GetProperty("limit").GetInt32());
        var payload = result.GetProperty("data");
        Assert.Equal(1, payload.GetProperty("summary").GetProperty("dueCount").GetInt32());
        Assert.Equal(1, payload.GetProperty("summary").GetProperty("dueCompletedCount").GetInt32());
        Assert.Equal(100, payload.GetProperty("summary").GetProperty("dueCompletionRate").GetDouble());
        Assert.Equal(7, payload.GetProperty("daily").GetArrayLength());
        Assert.Contains(payload.GetProperty("stillOpen").EnumerateArray(),
            e => e.GetProperty("title").GetString() == "考前练车" && e.GetProperty("delayText").GetString() == "还有 1 天到期");
        Assert.Equal(3, payload.GetProperty("notes").GetArrayLength());
    }

    [Fact]
    public void GetTaskReport_LimitControlsDetailCount()
    {
        var tasks = Enumerable.Range(1, 8)
            .Select(i => Open($"未来任务{i}", new DateOnly(2026, 9, 25), new DateOnly(2026, 9, 18)))
            .ToList();
        var mcp = new McpServer(new CalendarData { Tasks = tasks }, new object(), () => { }, "test-token");

        var result = JsonDocument.Parse(JsonSerializer.Serialize(mcp.InvokeToolForTest("get_task_report",
            """{"start":"2026-09-14","end":"2026-09-20","format":"json","limit":3}"""))).RootElement;

        Assert.Equal(3, result.GetProperty("data").GetProperty("stillOpen").GetArrayLength());
    }
}
