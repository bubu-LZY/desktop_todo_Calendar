using System.Text.Json;
using MicaAgenda.App.Models;

namespace MicaAgenda.App.Services;

/// <summary>
/// McpServer 的「洞察 / 整理类」工具：任务统计、今日简报、逾期任务批量迁移。
/// 这些工具同时服务于外部 MCP 客户端与内置 AI 助手（AI 直接复用同一套工具逻辑），
/// 目的是让 AI 不必反复 query_tasks 拉全量数据就能回答「这周完成得怎么样」「今天有什么安排」
/// 这类高频问题，也能一步完成「把昨天没做完的挪到今天」。
/// </summary>
public sealed partial class McpServer
{
    /// <summary>把 range / start / end 解析成明确的闭区间。range 默认 week（自然周：周一→周日）。</summary>
    private static (DateOnly? Start, DateOnly? End, string Range) ResolveInsightRange(
        string? range, DateOnly? start, DateOnly? end, DateOnly today)
    {
        var normalized = (range ?? "week").Trim().ToLowerInvariant();
        if (start is { } s && end is { } e && s > e)
        {
            throw new ArgumentException("start date must not be later than end date");
        }

        if (start is not null || end is not null)
        {
            return (start, end, normalized);
        }

        return normalized switch
        {
            "today" => (today, today, normalized),
            "week" => (GetNaturalWeekStart(today), GetNaturalWeekStart(today).AddDays(6), normalized),
            "month" => (new DateOnly(today.Year, today.Month, 1),
                        new DateOnly(today.Year, today.Month, DateTime.DaysInMonth(today.Year, today.Month)), normalized),
            "year" => (new DateOnly(today.Year, 1, 1), new DateOnly(today.Year, 12, 31), normalized),
            "all" => ((DateOnly?)null, (DateOnly?)null, normalized),
            _ => throw new ArgumentException(
                $"unknown range: {normalized}; valid values: today, week, month, year, all")
        };
    }

    /// <summary>任务统计：总数 / 已完成 / 未完成 / 逾期 / 重要 / 完成率 + 按日分布。</summary>
    private object GetTaskStats(JsonElement args)
    {
        var today = DateOnly.FromDateTime(DateTime.Now);
        var nowLocal = DateTime.Now;
        var (start, end, range) = ResolveInsightRange(
            GetArgString(args, "range"), GetArgDate(args, "start"), GetArgDate(args, "end"), today);

        List<CalendarTask> tasks;
        lock (_syncRoot)
        {
            tasks = _data.Tasks
                .Where(t => (start is null || t.Date >= start.Value) && (end is null || t.Date <= end.Value))
                .ToList();
        }

        var total = tasks.Count;
        var completed = tasks.Count(t => t.IsCompleted);
        var open = total - completed;
        var overdue = tasks.Count(t => t.IsOverdueAt(nowLocal));
        var important = tasks.Count(t => t.IsImportant);
        var completionRate = total == 0 ? 0d : Math.Round((double)completed / total, 3);

        var byDate = tasks
            .GroupBy(t => t.Date)
            .OrderBy(g => g.Key)
            .Select(g => new
            {
                date = g.Key.ToString("yyyy-MM-dd"),
                weekday = WeekdayLabelOf(g.Key.DayOfWeek),
                total = g.Count(),
                completed = g.Count(t => t.IsCompleted),
                open = g.Count(t => !t.IsCompleted),
                overdue = g.Count(t => t.IsOverdueAt(nowLocal))
            })
            .ToList();

        return new
        {
            range,
            resolvedStart = start?.ToString("yyyy-MM-dd"),
            resolvedEnd = end?.ToString("yyyy-MM-dd"),
            today = today.ToString("yyyy-MM-dd"),
            total,
            completed,
            open,
            overdue,
            important,
            completionRate,
            completionPercent = total == 0 ? 0 : (int)Math.Round(completionRate * 100),
            byDate,
            note = total == 0 ? "该区间内没有任务" : null
        };
    }

    /// <summary>今日简报：今天的任务、所有逾期未完成、明天的预览，以及一行汇总数字。</summary>
    private object DailyBriefing(JsonElement args)
    {
        var realToday = DateOnly.FromDateTime(DateTime.Now);
        var date = GetArgDate(args, "date") ?? realToday;
        var nowLocal = DateTime.Now;
        var tomorrow = date.AddDays(1);

        List<CalendarTask> todays;
        List<CalendarTask> overdue;
        int overdueTotal;
        List<CalendarTask> upcoming;
        lock (_syncRoot)
        {
            todays = _data.Tasks
                .Where(t => t.Date == date)
                .OrderBy(t => t.ScheduledAt)
                .ThenBy(t => t.CreatedAt)
                .ToList();

            var overdueQuery = _data.Tasks
                .Where(t => t.Date < date && !t.IsCompleted)
                .OrderBy(t => t.ScheduledAt)
                .ToList();
            overdueTotal = overdueQuery.Count;
            overdue = overdueQuery.Take(30).ToList();

            upcoming = _data.Tasks
                .Where(t => t.Date == tomorrow)
                .OrderBy(t => t.ScheduledAt)
                .ThenBy(t => t.CreatedAt)
                .ToList();
        }

        var todayOpen = todays.Count(t => !t.IsCompleted);
        var todayCompleted = todays.Count(t => t.IsCompleted);
        var todayOverdue = todays.Count(t => t.IsOverdueAt(nowLocal));

        return new
        {
            date = date.ToString("yyyy-MM-dd"),
            weekday = WeekdayLabelOf(date.DayOfWeek),
            today = realToday.ToString("yyyy-MM-dd"),
            summary = new
            {
                todayTotal = todays.Count,
                todayOpen,
                todayCompleted,
                todayOverdue,
                overdueTotal,
                tomorrowTotal = upcoming.Count
            },
            todayTasks = todays.Select(ToDto),
            overdueTotal,
            overdueTruncated = overdueTotal > overdue.Count,
            overdueTasks = overdue.Select(ToDto),
            tomorrowTasks = upcoming.Select(ToDto)
        };
    }

    /// <summary>
    /// 把「截止日前（不含）仍未完成」的任务整体改期到目标日期。
    /// 默认把今天之前（即真正逾期的欠账）挪到今天；也可以显式传 before / from / to。
    /// </summary>
    private object MoveOverdueTasks(JsonElement args)
    {
        var today = DateOnly.FromDateTime(DateTime.Now);
        var to = GetArgDate(args, "to") ?? today;
        var before = GetArgDate(args, "before") ?? today;
        var from = GetArgDate(args, "from");

        if (from is { } f && f > before)
        {
            throw new ArgumentException("from date must not be later than before date");
        }

        var moved = new List<CalendarTask>();
        lock (_syncRoot)
        {
            var candidates = _data.Tasks
                .Where(t => !t.IsCompleted
                            && t.Date < before
                            && (from is null || t.Date >= from.Value))
                .OrderBy(t => t.Date)
                .ThenBy(t => t.ScheduledAt)
                .ToList();

            foreach (var task in candidates)
            {
                task.Date = to;
                // 改期后按新日期重新计算提醒：旧日期的「已推」标记必须作废
                task.ResetReminder();
                task.SuppressMissedLeadReminders(DateTimeOffset.Now);
                moved.Add(task);
            }
        }

        if (moved.Count > 0)
        {
            _onDataChanged();
        }

        return new
        {
            ok = true,
            verified = true,
            moved = moved.Count,
            before = before.ToString("yyyy-MM-dd"),
            from = from?.ToString("yyyy-MM-dd"),
            to = to.ToString("yyyy-MM-dd"),
            message = moved.Count == 0
                ? $"没有日期早于 {before:yyyy-MM-dd} 的未完成任务，无需迁移。"
                : $"已把 {moved.Count} 条未完成任务迁移到 {to:yyyy-MM-dd}。",
            tasks = moved.Select(t => new
            {
                id = t.Id,
                title = t.Title,
                date = t.Date.ToString("yyyy-MM-dd"),
                time = t.Time?.ToString("HH:mm")
            })
        };
    }
}
