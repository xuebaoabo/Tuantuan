namespace Tuantuan.Data;

/// <summary>创建时区中的日历调度。夏令时空洞前移到首个有效分钟；重叠时刻选择较晚的 UTC 瞬间。</summary>
public static class ReminderSchedule
{
    /// <summary>将当地墙上时间转换为确定的 UTC 瞬间。</summary>
    public static DateTimeOffset ResolveLocalTime(DateOnly date, TimeOnly time, TimeZoneInfo zone)
    {
        DateTime localTime = date.ToDateTime(time, DateTimeKind.Unspecified);
        while (zone.IsInvalidTime(localTime))
        {
            localTime = localTime.AddMinutes(1);
        }

        TimeSpan offset = zone.IsAmbiguousTime(localTime)
            ? zone.GetAmbiguousTimeOffsets(localTime).Min()
            : zone.GetUtcOffset(localTime);
        return new DateTimeOffset(localTime, offset).ToUniversalTime();
    }

    /// <summary>返回不早于指定瞬间的下一次计划；一次性提醒可返回 null。</summary>
    public static DateTimeOffset? FindNext(Reminder reminder, DateTimeOffset atOrAfter)
    {
        if (reminder.Repeat == RepeatKind.Once)
        {
            return reminder.DueUtc >= atOrAfter ? reminder.DueUtc : null;
        }

        TimeZoneInfo zone = TimeZoneInfo.FindSystemTimeZoneById(reminder.TimeZoneId);
        DateOnly date = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(atOrAfter, zone).DateTime);
        for (int dayOffset = 0; dayOffset <= 8; dayOffset++)
        {
            DateOnly candidateDate = date.AddDays(dayOffset);
            if (!IsScheduledDate(reminder, candidateDate)) continue;
            DateTimeOffset candidateUtc = ResolveLocalTime(candidateDate, reminder.LocalTime, zone);
            if (candidateUtc >= atOrAfter) return candidateUtc;
        }

        throw new InvalidOperationException("重复提醒至少需要选择一个有效星期。");
    }

    /// <summary>按日历合并错过的次数，计算严格晚于 now 的计划。</summary>
    public static (DateTimeOffset? NextUtc, int MissedCount) AdvancePast(Reminder reminder, DateTimeOffset firstDue, DateTimeOffset now)
    {
        if (reminder.Repeat == RepeatKind.Once) return (null, 1);
        TimeZoneInfo zone = TimeZoneInfo.FindSystemTimeZoneById(reminder.TimeZoneId);
        DateOnly firstDate = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(firstDue, zone).DateTime);
        DateOnly lastDate = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
        if (ResolveLocalTime(lastDate, reminder.LocalTime, zone) > now) lastDate = lastDate.AddDays(-1);
        int days = Math.Max(0, lastDate.DayNumber - firstDate.DayNumber + 1);
        int missedCount;
        if (reminder.Repeat == RepeatKind.Daily)
        {
            missedCount = days;
        }
        else
        {
            int weekdays = System.Numerics.BitOperations.PopCount((uint)(reminder.WeekdaysMask & 127));
            missedCount = days / 7 * weekdays;
            for (int dayOffset = days / 7 * 7; dayOffset < days; dayOffset++)
            {
                if (IsScheduledDate(reminder, firstDate.AddDays(dayOffset))) missedCount++;
            }
        }

        return (FindNext(reminder, now.AddMilliseconds(1)), Math.Max(1, missedCount));
    }

    private static bool IsScheduledDate(Reminder reminder, DateOnly date) =>
        reminder.Repeat == RepeatKind.Daily || (reminder.WeekdaysMask & (1 << (int)date.DayOfWeek)) != 0;
}
