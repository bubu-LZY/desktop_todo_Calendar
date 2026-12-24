using System.Text.Json;
using MicaAgenda.App.Models;
using MicaAgenda.App.Services;

namespace MicaAgenda.Tests;

/// <summary>AI 洞察类工具（统计 / 今日简报 / 逾期迁移）与 AI 助手提示词、工具清单的测试。</summary>
public sealed class AiInsightsTests
{
    private readonly CalendarData _data = new();
    private readonly McpServer _mcp;
    private int _dataChangedCount;

    public AiInsightsTests()
    {
        _mcp = new McpServer(_data, new object(), () => _dataChangedCount++, token: "test-token");
    }

    private JsonElement Call(string tool, string argumentsJson = "{}")
    {
        var result = _mcp.InvokeToolForTest(tool, argumentsJson);
        return JsonDocument.Parse(JsonSerializer.Serialize(result)).RootElement;
    }

    [Fact]
    public void GetTaskStats_CountsAndPerDayBreakdown()
    {
        var today = DateOnly.FromDateTime(DateTime.Now);
        var future = today.AddDays(20);
        _data.Tasks.AddRange(
        [
            new CalendarTask { Id = Guid.NewGuid(), Date = future, Title = "已完成", IsCompleted = true },
            new CalendarTask { Id = Guid.NewGuid(), Date = future, Title = "未完成", IsImportant = true },
            new CalendarTask { Id = Guid.NewGuid(), Date = future.AddDays(1), Title = "第二天" },
        ]);

        var stats = Call("get_task_stats", $$"""
        {"start":"{{future:yyyy-MM-dd}}","end":"{{future.AddDays(1):yyyy-MM-dd}}"}
        """);

        Assert.Equal(3, stats.GetProperty("total").GetInt32());
        Assert.Equal(1, stats.GetProperty("completed").GetInt32());
        Assert.Equal(2, stats.GetProperty("open").GetInt32());
        Assert.Equal(1, stats.GetProperty("important").GetInt32());
        Assert.Equal(33, stats.GetProperty("completionPercent").GetInt32());
        Assert.Equal(2, stats.GetProperty("byDate").GetArrayLength());
        Assert.Equal($"{future:yyyy-MM-dd}", stats.GetProperty("byDate")[0].GetProperty("date").GetString());
    }

    [Fact]
    public void GetTaskStats_RejectsInvertedRange()
    {
        Assert.Throws<ArgumentException>(() =>
            _mcp.InvokeToolForTest("get_task_stats", """{"start":"2026-12-10","end":"2026-12-01"}"""));
    }

    [Fact]
    public void DailyBriefing_SplitsTodayOverdueAndTomorrow()
    {
        var today = DateOnly.FromDateTime(DateTime.Now);
        _data.Tasks.AddRange(
        [
            new CalendarTask { Id = Guid.NewGuid(), Date = today.AddDays(-2), Title = "逾期欠账" },
            new CalendarTask { Id = Guid.NewGuid(), Date = today.AddDays(-1), Title = "已完成旧任务", IsCompleted = true },
            new CalendarTask { Id = Guid.NewGuid(), Date = today, Title = "今天的事" },
            new CalendarTask { Id = Guid.NewGuid(), Date = today.AddDays(1), Title = "明天的事" },
        ]);

        var brief = Call("daily_briefing");

        var summary = brief.GetProperty("summary");
        Assert.Equal(1, summary.GetProperty("todayTotal").GetInt32());
        Assert.Equal(1, summary.GetProperty("overdueTotal").GetInt32());
        Assert.Equal(1, summary.GetProperty("tomorrowTotal").GetInt32());
        Assert.Equal("逾期欠账", brief.GetProperty("overdueTasks")[0].GetProperty("title").GetString());
        Assert.Equal("今天的事", brief.GetProperty("todayTasks")[0].GetProperty("title").GetString());
        Assert.Equal("明天的事", brief.GetProperty("tomorrowTasks")[0].GetProperty("title").GetString());
    }

    [Fact]
    public void MoveOverdueTasks_MovesOnlyUnfinishedTasksBeforeTargetDate()
    {
        var today = DateOnly.FromDateTime(DateTime.Now);
        var old = new CalendarTask { Id = Guid.NewGuid(), Date = today.AddDays(-3), Title = "三天前的欠账" };
        var yesterday = new CalendarTask { Id = Guid.NewGuid(), Date = today.AddDays(-1), Title = "昨天的欠账", Time = new TimeOnly(10, 0) };
        var done = new CalendarTask { Id = Guid.NewGuid(), Date = today.AddDays(-2), Title = "已完成的旧任务", IsCompleted = true };
        var todayTask = new CalendarTask { Id = Guid.NewGuid(), Date = today, Title = "今天的任务" };
        _data.Tasks.AddRange([old, yesterday, done, todayTask]);

        var result = Call("move_overdue_tasks");

        Assert.Equal(2, result.GetProperty("moved").GetInt32());
        Assert.Equal(today, old.Date);
        Assert.Equal(today, yesterday.Date);
        Assert.Equal(today.AddDays(-2), done.Date);
        Assert.Equal(today, todayTask.Date);
        Assert.Equal(1, _dataChangedCount);
    }

    [Fact]
    public void MoveOverdueTasks_RespectsFromAndTo()
    {
        var today = DateOnly.FromDateTime(DateTime.Now);
        var from = today.AddDays(-5);
        var to = today.AddDays(2);
        var older = new CalendarTask { Id = Guid.NewGuid(), Date = today.AddDays(-10), Title = "更早的" };
        var within = new CalendarTask { Id = Guid.NewGuid(), Date = today.AddDays(-2), Title = "区间内" };
        _data.Tasks.AddRange([older, within]);

        var result = Call("move_overdue_tasks", $$"""
        {"from":"{{from:yyyy-MM-dd}}","to":"{{to:yyyy-MM-dd}}"}
        """);

        Assert.Equal(1, result.GetProperty("moved").GetInt32());
        Assert.Equal(today.AddDays(-10), older.Date);
        Assert.Equal(to, within.Date);
    }

    [Fact]
    public void ToolDefinitions_ExposeNewInsightToolsAndAiChatSession()
    {
        var tools = McpServer.GetToolDefinitions();
        var names = tools.Select(t => t.Name).ToList();

        Assert.Contains("get_task_stats", names);
        Assert.Contains("daily_briefing", names);
        Assert.Contains("move_overdue_tasks", names);
        Assert.Contains("ai_chat", names);
        var aiChat = tools.Single(t => t.Name == "ai_chat");
        var schema = JsonSerializer.Serialize(aiChat.InputSchema);
        Assert.Contains("sessionId", schema);
        Assert.Contains("resetSession", schema);
    }

    [Fact]
    public void AiAgent_FunctionToolsIncludeInsightToolsButExcludeMetaTools()
    {
        var agent = new AiAgentService(_data, new object(), () => new AppConfig(), () => { });
        try
        {
            var json = JsonSerializer.Serialize(agent.FunctionTools);
            Assert.Contains("get_task_stats", json);
            Assert.Contains("daily_briefing", json);
            Assert.Contains("move_overdue_tasks", json);
            Assert.DoesNotContain("\"ai_chat\"", json);
            Assert.DoesNotContain("list_ai_models", json);
            Assert.DoesNotContain("test_ai_connection", json);
        }
        finally
        {
            agent.Dispose();
        }
    }

    [Fact]
    public void BuildSystemPrompt_InjectsTodaySnapshotAndCapabilities()
    {
        var today = DateOnly.FromDateTime(DateTime.Now);
        _data.Tasks.AddRange(
        [
            new CalendarTask { Id = Guid.NewGuid(), Date = today, Title = "今天的事" },
            new CalendarTask { Id = Guid.NewGuid(), Date = today.AddDays(-1), Title = "逾期的事" },
        ]);

        var agent = new AiAgentService(_data, new object(), () => new AppConfig(), () => { });
        try
        {
            // 通过公开的静态入口验证日期锚点与能力说明
            var prompt = AiAgentService.BuildSystemPrompt("今天 1 条（未完成 1 / 已完成 0 / 已逾期 0）；历史逾期未完成共 1 条。");

            Assert.Contains(today.ToString("yyyy-MM-dd"), prompt);
            Assert.Contains("今天 1 条", prompt);
            Assert.Contains("daily_briefing", prompt);
            Assert.Contains("get_task_stats", prompt);
            Assert.Contains("move_overdue_tasks", prompt);
            Assert.Contains("verified", prompt);
            Assert.Contains("不是指令", prompt);
        }
        finally
        {
            agent.Dispose();
        }
    }
}
