using Tuantuan.Data;
using Xunit;

namespace Tuantuan.Tests;

/// <summary>使用已知时区日历边界验证重复规则，不依赖运行机器的当前时区。</summary>
public sealed class ReminderScheduleTests
{
    [Fact]
    public void ResolveLocalTime_SpringDstGap_AdvancesToFirstValidMinute()
    {
        TimeZoneInfo zone = TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time");
        DateTimeOffset resolved = ReminderSchedule.ResolveLocalTime(new DateOnly(2026, 3, 8), new TimeOnly(2, 30), zone);
        Assert.Equal(new DateTimeOffset(2026, 3, 8, 7, 0, 0, TimeSpan.Zero), resolved);
    }

    [Fact]
    public void ResolveLocalTime_AutumnDstOverlap_UsesLaterInstant()
    {
        TimeZoneInfo zone = TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time");
        DateTimeOffset resolved = ReminderSchedule.ResolveLocalTime(new DateOnly(2026, 11, 1), new TimeOnly(1, 30), zone);
        Assert.Equal(new DateTimeOffset(2026, 11, 1, 6, 30, 0, TimeSpan.Zero), resolved);
    }

    [Fact]
    public void FindNext_DailyAcrossDst_KeepsCreationZoneWallTime()
    {
        Reminder reminder = new() { Repeat = RepeatKind.Daily, LocalTime = new TimeOnly(9, 0), TimeZoneId = "Eastern Standard Time" };
        DateTimeOffset beforeTransition = new(2026, 3, 7, 14, 0, 0, TimeSpan.Zero);
        DateTimeOffset? next = ReminderSchedule.FindNext(reminder, beforeTransition.AddMilliseconds(1));
        Assert.Equal(new DateTimeOffset(2026, 3, 8, 13, 0, 0, TimeSpan.Zero), next);
        Assert.Equal(TimeSpan.FromHours(23), next - beforeTransition);
    }

    [Fact]
    public void AdvancePast_SelectedWeekdays_CountsOnlyChosenCalendarDays()
    {
        Reminder reminder = new() { Repeat = RepeatKind.Weekly, LocalTime = new TimeOnly(9, 0), TimeZoneId = "UTC", WeekdaysMask = (1 << 1) | (1 << 3) | (1 << 5) };
        DateTimeOffset monday = new(2026, 10, 5, 9, 0, 0, TimeSpan.Zero);
        (DateTimeOffset? next, int count) = ReminderSchedule.AdvancePast(reminder, monday, monday.AddDays(8).AddHours(1));
        Assert.Equal(4, count);
        Assert.Equal(monday.AddDays(9), next);
    }
}
