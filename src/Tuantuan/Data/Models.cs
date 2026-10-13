using System.Text.Json.Serialization;

namespace Tuantuan.Data;

/// <summary>备忘与待办分别维护分组树，分组不能跨内容类型共用。</summary>
public enum ContentGroupKind { Notes, Todos }

/// <summary>按内容类型和父节点独立命名的分组；删除分组树不会删除其中的记录。</summary>
public sealed record ContentGroup
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public ContentGroupKind Kind { get; init; }
    public string Name { get; init; } = "";
    /// <summary>父分组标识；null 表示根分组，父分组必须属于相同内容类型。</summary>
    public string? ParentId { get; init; }
}

/// <summary>独立保存的纯文本备忘；删除为可撤销的软删除。</summary>
public sealed record Note
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public string Title { get; init; } = "";
    public string Body { get; init; } = "";
    public bool IsPinned { get; init; }
    public bool IsDeleted { get; init; }
    /// <summary>所属备忘分组；null 表示未分组。</summary>
    public string? GroupId { get; init; }
    public DateTimeOffset UpdatedUtc { get; init; } = DateTimeOffset.UtcNow;
}

/// <summary>待办的三个互斥状态；完成优先于旧数据或草稿中的进行中标记。</summary>
public enum TodoStatus { NotStarted, InProgress, Completed }

/// <summary>待办的本地截止日期、可选时间与提醒计划分别保存。</summary>
public sealed record TodoItem
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public string Title { get; init; } = "";
    public string Details { get; init; } = "";
    public DateOnly? DueDate { get; init; }
    /// <summary>截止日期对应的本地墙上时间，精确到秒；null 表示未指定时间。</summary>
    public TimeOnly? DueTime { get; init; }
    public int Priority { get; init; }
    public bool IsCompleted { get; init; }
    /// <summary>未完成事项是否正在进行；保存已完成事项时会清除此标记。</summary>
    public bool IsInProgress { get; init; }
    /// <summary>所属待办分组；null 表示未分组。</summary>
    public string? GroupId { get; init; }
    /// <summary>由兼容标记计算的当前状态，不作为独立字段写入 JSON 草稿。</summary>
    [JsonIgnore]
    public TodoStatus Status => (IsCompleted, IsInProgress) switch
    {
        (true, _) => TodoStatus.Completed,
        (false, true) => TodoStatus.InProgress,
        _ => TodoStatus.NotStarted
    };
    public DateTimeOffset UpdatedUtc { get; init; } = DateTimeOffset.UtcNow;
}

/// <summary>Weekly 按 WeekdaysMask 指定的星期运行（星期日为 bit 0）。</summary>
public enum RepeatKind { Once, Daily, Weekly }

/// <summary>计划保留创建时区；每日和每周按当地墙上时间计算。</summary>
public sealed record Reminder
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public string Title { get; init; } = "";
    public string? TodoId { get; init; }
    public RepeatKind Repeat { get; init; }
    public DateTimeOffset DueUtc { get; init; } = DateTimeOffset.UtcNow.AddHours(1);
    public TimeOnly LocalTime { get; init; } = TimeOnly.FromDateTime(DateTime.Now);
    public string TimeZoneId { get; init; } = TimeZoneInfo.Local.Id;
    public int WeekdaysMask { get; init; } = 127;
    public bool IsEnabled { get; init; } = true;
    public int PlanVersion { get; init; } = 1;
    public DateTimeOffset? NextDueUtc { get; init; }
}

/// <summary>到期与展示均不代表确认；稍后时间独立于重复计划。</summary>
public sealed record ReminderOccurrence
{
    public string Id { get; init; } = "";
    public string ReminderId { get; init; } = "";
    public string Title { get; init; } = "";
    public DateTimeOffset ScheduledUtc { get; init; }
    public DateTimeOffset? DisplayedUtc { get; init; }
    public DateTimeOffset? AcknowledgedUtc { get; init; }
    public DateTimeOffset? SnoozedUntilUtc { get; init; }
    public bool IsCancelled { get; init; }
    public int MissedCount { get; init; } = 1;
}
