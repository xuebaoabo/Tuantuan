using Microsoft.Data.Sqlite;
using Tuantuan.Data;
using Xunit;

namespace Tuantuan.Tests;

/// <summary>全部测试使用独立临时目录，验证真实 SQLite 提交与恢复行为。</summary>
public sealed class DataStoreTests : IDisposable
{
    private readonly string _testDirectory = Path.Combine(Path.GetTempPath(), "TuantuanTests", Guid.NewGuid().ToString("N"));
    private readonly DataStore _store;

    public DataStoreTests()
    {
        _store = new DataStore(_testDirectory);
        _store.Initialize();
    }

    [Fact]
    public void SaveNote_RestartSearchAndDeleteUndo_PreservesText()
    {
        Note note = new() { Title = "中文备忘", Body = "报告 100% 和 _ 字符", IsPinned = true };
        _store.SaveNote(note);
        DataStore reopened = new(_testDirectory);
        reopened.Initialize();
        Assert.Equal(note.Body, Assert.Single(reopened.LoadNotes("100%")).Body);
        reopened.SaveNote(note with { Body = "编辑后的正文" });
        reopened.DeleteNote(note.Id);
        Assert.Empty(reopened.LoadNotes());
        reopened.RestoreNote(note.Id);
        Assert.Equal("编辑后的正文", Assert.Single(reopened.LoadNotes()).Body);
    }

    [Fact]
    public void CheckDue_OnceRestartSnoozeAndAcknowledge_PreservesSeparateStates()
    {
        DateTimeOffset due = new(2026, 10, 7, 8, 0, 0, TimeSpan.Zero);
        Reminder reminder = new() { Title = "提交报告", DueUtc = due };
        _store.SaveReminder(reminder);
        Assert.Empty(_store.CheckDue(due.AddMilliseconds(-1)));
        ReminderOccurrence occurrence = Assert.Single(_store.CheckDue(due));
        _store.MarkDisplayed(occurrence.Id, due);
        Assert.NotNull(Assert.Single(_store.LoadPendingOccurrences()).DisplayedUtc);
        _store.Snooze(occurrence.Id, due.AddMinutes(10));
        DataStore reopened = new(_testDirectory);
        reopened.Initialize();
        Assert.Empty(reopened.CheckDue(due.AddMinutes(9)));
        ReminderOccurrence pending = Assert.Single(reopened.CheckDue(due.AddMinutes(10)));
        Assert.Equal(occurrence.Id, pending.Id);
        Assert.Null(pending.AcknowledgedUtc);
        Assert.Null(pending.DisplayedUtc);
        reopened.Acknowledge(pending.Id, due.AddMinutes(10));
        Assert.Empty(reopened.CheckDue(due.AddDays(2)));
    }

    [Fact]
    public void LoadCurrentReminderOccurrences_OnceSnoozeRestartAndConfirm_PreservesReadableLifecycle()
    {
        DateTimeOffset due = new(2026, 10, 7, 8, 0, 0, TimeSpan.Zero);
        _store.SaveReminder(new Reminder { Title = "一次提醒状态", DueUtc = due });
        Assert.Empty(_store.LoadCurrentReminderOccurrences());

        ReminderOccurrence occurrence = Assert.Single(_store.CheckDue(due));
        Assert.False(Assert.Single(_store.LoadReminders()).IsEnabled);
        Assert.Equal(occurrence, Assert.Single(_store.LoadCurrentReminderOccurrences()));
        _store.MarkDisplayed(occurrence.Id, due);
        _store.Snooze(occurrence.Id, due.AddMinutes(10));

        DataStore reopened = new(_testDirectory);
        reopened.Initialize();
        Assert.Empty(reopened.CheckDue(due.AddMinutes(9)));
        ReminderOccurrence snoozed = Assert.Single(reopened.LoadCurrentReminderOccurrences());
        Assert.Equal(occurrence.Id, snoozed.Id);
        Assert.Equal(due.AddMinutes(10), snoozed.SnoozedUntilUtc);
        Assert.Null(snoozed.DisplayedUtc);
        Assert.Null(snoozed.AcknowledgedUtc);

        Assert.Equal(occurrence.Id, Assert.Single(reopened.CheckDue(due.AddMinutes(10))).Id);
        reopened.Acknowledge(occurrence.Id, due.AddMinutes(11));
        Assert.Empty(reopened.LoadPendingOccurrences());
        DataStore confirmedStore = new(_testDirectory);
        confirmedStore.Initialize();
        ReminderOccurrence confirmed = Assert.Single(confirmedStore.LoadCurrentReminderOccurrences());
        Assert.Equal(occurrence.Id, confirmed.Id);
        Assert.Equal(due.AddMinutes(11), confirmed.AcknowledgedUtc);
        Assert.Null(confirmed.SnoozedUntilUtc);
        Assert.False(confirmed.IsCancelled);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LoadCurrentReminderOccurrences_ManuallyPausedPlan_ExcludesPreviousPendingOrConfirmedVersion(bool acknowledgeFirst)
    {
        DateTimeOffset due = new(2026, 10, 7, 8, 0, 0, TimeSpan.Zero);
        _store.SaveReminder(new Reminder { Title = "手动暂停状态", DueUtc = due });
        ReminderOccurrence oldOccurrence = Assert.Single(_store.CheckDue(due));
        if (acknowledgeFirst) _store.Acknowledge(oldOccurrence.Id, due.AddMinutes(1));
        else _store.Snooze(oldOccurrence.Id, due.AddMinutes(10));
        Assert.Equal(oldOccurrence.Id, Assert.Single(_store.LoadCurrentReminderOccurrences()).Id);

        Reminder oldPlan = Assert.Single(_store.LoadReminders());
        _store.SaveReminder(oldPlan with { IsEnabled = false });
        DataStore reopened = new(_testDirectory);
        reopened.Initialize();
        Reminder pausedPlan = Assert.Single(reopened.LoadReminders());
        Assert.False(pausedPlan.IsEnabled);
        Assert.Equal(oldPlan.PlanVersion + 1, pausedPlan.PlanVersion);
        Assert.Empty(reopened.LoadCurrentReminderOccurrences());

        using (SqliteConnection connection = new($"Data Source={reopened.DatabasePath};Mode=ReadOnly;Pooling=False"))
        {
            connection.Open();
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "SELECT IsCancelled FROM ReminderOccurrences WHERE Id=@id;";
            command.Parameters.AddWithValue("@id", oldOccurrence.Id);
            Assert.Equal(acknowledgeFirst ? 0L : 1L, command.ExecuteScalar());
        }

        reopened.SaveReminder(pausedPlan with { IsEnabled = true, DueUtc = due.AddHours(1) });
        Assert.Empty(reopened.LoadCurrentReminderOccurrences());
        ReminderOccurrence newOccurrence = Assert.Single(reopened.CheckDue(due.AddHours(1)));
        Assert.NotEqual(oldOccurrence.Id, newOccurrence.Id);
        Assert.Equal(newOccurrence, Assert.Single(reopened.LoadCurrentReminderOccurrences()));
    }

    [Fact]
    public void LoadCurrentReminderOccurrences_RepeatingPlan_ReturnsOnlyUnconfirmedCurrentOccurrence()
    {
        DateTimeOffset due = new(2026, 10, 7, 9, 0, 0, TimeSpan.Zero);
        _store.SaveReminder(new Reminder
        {
            Title = "重复计划状态", DueUtc = due, Repeat = RepeatKind.Daily,
            LocalTime = new TimeOnly(9, 0), TimeZoneId = "UTC"
        });
        ReminderOccurrence first = Assert.Single(_store.CheckDue(due));
        Assert.Equal(first, Assert.Single(_store.LoadCurrentReminderOccurrences()));
        _store.Acknowledge(first.Id, due.AddMinutes(1));
        Assert.True(Assert.Single(_store.LoadReminders()).IsEnabled);
        Assert.Empty(_store.LoadCurrentReminderOccurrences());

        ReminderOccurrence next = Assert.Single(_store.CheckDue(due.AddDays(1)));
        Assert.NotEqual(first.Id, next.Id);
        Assert.Equal(next, Assert.Single(_store.LoadCurrentReminderOccurrences()));
        _store.Acknowledge(next.Id, due.AddDays(1).AddMinutes(1));
        Assert.Empty(_store.LoadCurrentReminderOccurrences());
    }

    [Fact]
    public void CheckDue_RepeatedRecovery_CoalescesMissedOccurrencesAndDeduplicates()
    {
        DateTimeOffset due = new(2026, 10, 1, 9, 0, 0, TimeSpan.Zero);
        _store.SaveReminder(new Reminder { Title = "每日喝水", DueUtc = due, LocalTime = new TimeOnly(9, 0), TimeZoneId = "UTC", Repeat = RepeatKind.Daily });
        DateTimeOffset now = due.AddDays(6).AddHours(2);
        ReminderOccurrence first = Assert.Single(_store.CheckDue(now));
        Assert.Equal(7, first.MissedCount);
        Assert.Equal(first, Assert.Single(_store.CheckDue(now)));
        ReminderOccurrence merged = Assert.Single(_store.CheckDue(now.AddDays(2)));
        Assert.Equal(first.Id, merged.Id);
        Assert.Equal(9, merged.MissedCount);
        Assert.Equal(due.AddDays(9), Assert.Single(_store.LoadReminders()).NextDueUtc);
    }

    [Fact]
    public void SetTodoCompleted_ThenUndo_DoesNotReactivateOldReminder()
    {
        TodoItem todo = new() { Title = "买牛奶", DueDate = new DateOnly(2026, 10, 9), Priority = 2 };
        _store.SaveTodo(todo);
        DateTimeOffset due = DateTimeOffset.UtcNow.AddHours(1);
        _store.SaveReminder(new Reminder { Title = "买牛奶", TodoId = todo.Id, DueUtc = due });
        _store.SetTodoCompleted(todo.Id, true);
        _store.SetTodoCompleted(todo.Id, false);
        DataStore reopened = new(_testDirectory);
        reopened.Initialize();
        Assert.False(Assert.Single(reopened.LoadTodos()).IsCompleted);
        Reminder stored = Assert.Single(reopened.LoadReminders());
        Assert.Equal(todo.Id, stored.TodoId);
        Assert.False(stored.IsEnabled);
        Assert.Empty(reopened.CheckDue(due.AddHours(1)));
    }

    [Fact]
    public void SaveReminder_EditPlan_CancelsOldPendingAndUsesNewVersion()
    {
        DateTimeOffset due = DateTimeOffset.UtcNow;
        Reminder reminder = new() { Title = "旧计划", DueUtc = due };
        _store.SaveReminder(reminder);
        string oldId = Assert.Single(_store.CheckDue(due)).Id;
        _store.SaveReminder(reminder with { Title = "新计划", DueUtc = due.AddHours(1) });
        Assert.Empty(_store.LoadPendingOccurrences());
        ReminderOccurrence updated = Assert.Single(_store.CheckDue(due.AddHours(1)));
        Assert.NotEqual(oldId, updated.Id);
        Assert.Equal("新计划", updated.Title);
        Assert.Equal(2, Assert.Single(_store.LoadReminders()).PlanVersion);
    }

    [Fact]
    public void SaveReminder_MissingTodo_RollsBackWithoutCancellingExistingOccurrence()
    {
        DateTimeOffset due = DateTimeOffset.UtcNow;
        Reminder reminder = new() { Title = "原计划", DueUtc = due };
        _store.SaveReminder(reminder);
        ReminderOccurrence occurrence = Assert.Single(_store.CheckDue(due));
        Assert.Throws<ArgumentException>(() => _store.SaveReminder(reminder with { TodoId = "missing" }));
        Assert.Equal(occurrence.Id, Assert.Single(_store.LoadPendingOccurrences()).Id);
    }

    [Fact]
    public void RestoreBackup_ValidSnapshot_BacksUpCurrentAndRestoresRelations()
    {
        TodoItem todo = new() { Title = "关联待办" };
        _store.SaveTodo(todo);
        _store.SaveReminder(new Reminder { Title = "关联提醒", TodoId = todo.Id });
        _store.SaveNote(new Note { Title = "原始备忘" });
        string backupPath = Path.Combine(_testDirectory, "snapshot.db");
        _store.CreateBackup(backupPath);
        _store.SaveNote(new Note { Title = "新增备忘" });
        string beforeRestore = _store.RestoreBackup(backupPath);
        Assert.True(File.Exists(beforeRestore));
        Assert.Single(_store.LoadNotes());
        Assert.Equal(todo.Id, Assert.Single(_store.LoadReminders()).TodoId);
        _store.RestoreBackup(beforeRestore);
        Assert.Equal(2, _store.LoadNotes().Count);
    }

    [Fact]
    public void RestoreBackup_CorruptOrFutureVersion_LeavesCurrentDataUnchanged()
    {
        _store.SaveNote(new Note { Title = "必须保留" });
        string corruptPath = Path.Combine(_testDirectory, "broken.db");
        File.WriteAllText(corruptPath, "this is not SQLite");
        Assert.Throws<SqliteException>(() => _store.RestoreBackup(corruptPath));
        string futurePath = Path.Combine(_testDirectory, "future.db");
        _store.CreateBackup(futurePath);
        using (SqliteConnection connection = new($"Data Source={futurePath};Pooling=False"))
        {
            connection.Open();
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "PRAGMA user_version=999;";
            command.ExecuteNonQuery();
        }
        Assert.Throws<InvalidDataException>(() => _store.RestoreBackup(futurePath));
        Assert.Equal("必须保留", Assert.Single(_store.LoadNotes()).Title);
    }

    [Fact]
    public void Initialize_CorruptExistingDatabase_DoesNotEraseFile()
    {
        string directory = Path.Combine(_testDirectory, "damaged");
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "tuantuan.db");
        byte[] originalBytes = "preserve damaged evidence"u8.ToArray();
        File.WriteAllBytes(path, originalBytes);
        Assert.Throws<SqliteException>(() => new DataStore(directory).Initialize());
        Assert.Equal(originalBytes, File.ReadAllBytes(path));
    }

    [Fact]
    public void SaveNote_ReadOnlyDatabase_ThrowsAndDoesNotClaimSaved()
    {
        int changes = 0;
        _store.Changed += () => changes++;
        File.SetAttributes(_store.DatabasePath, FileAttributes.ReadOnly);
        try
        {
            Assert.Throws<SqliteException>(() => _store.SaveNote(new Note { Title = "写入失败" }));
            Assert.Equal(0, changes);
            Assert.Empty(_store.LoadNotes());
        }
        finally
        {
            File.SetAttributes(_store.DatabasePath, FileAttributes.Normal);
        }
    }

    [Fact]
    public void CheckDue_ConcurrentCalls_RegistersOneOccurrence()
    {
        DateTimeOffset due = DateTimeOffset.UtcNow;
        _store.SaveReminder(new Reminder { Title = "唯一提醒", DueUtc = due });
        Parallel.For(0, 8, _ => _store.CheckDue(due));
        Assert.Single(_store.LoadPendingOccurrences());
    }

    [Fact]
    public void GetSetting_Restart_RestoresIndependentDrafts()
    {
        _store.SetSetting("draft.notes", "备忘草稿");
        _store.SetSetting("draft.translation", "翻译草稿");
        DataStore reopened = new(_testDirectory);
        reopened.Initialize();
        Assert.Equal("备忘草稿", reopened.GetSetting("draft.notes", ""));
        Assert.Equal("翻译草稿", reopened.GetSetting("draft.translation", ""));
    }

    [Fact]
    public void CheckDue_ClockMovesBackward_DoesNotRepeatAcknowledgedOccurrence()
    {
        DateTimeOffset due = new(2026, 10, 7, 9, 0, 0, TimeSpan.Zero);
        _store.SaveReminder(new Reminder { Title = "每日例行", Repeat = RepeatKind.Daily, TimeZoneId = "UTC", LocalTime = new TimeOnly(9, 0), DueUtc = due });
        ReminderOccurrence occurrence = Assert.Single(_store.CheckDue(due));
        _store.Acknowledge(occurrence.Id, due);
        Assert.Empty(_store.CheckDue(due.AddHours(-2)));
        Assert.Empty(_store.CheckDue(due));
        Assert.NotEqual(occurrence.Id, Assert.Single(_store.CheckDue(due.AddDays(1))).Id);
    }

    [Fact]
    public void DeleteReminder_WithPendingOccurrence_RemovesFurtherDelivery()
    {
        Reminder reminder = new() { Title = "取消提醒", DueUtc = DateTimeOffset.UtcNow };
        _store.SaveReminder(reminder);
        Assert.Single(_store.CheckDue(reminder.DueUtc));
        _store.DeleteReminder(reminder.Id);
        Assert.Empty(_store.CheckDue(reminder.DueUtc.AddDays(1)));
        Assert.Empty(_store.LoadReminders());
    }

    [Fact]
    public void GetNextWakeUtc_SnoozeDeadlineAfterCheckedSnapshot_PreservesDeadlineAcrossClockRead()
    {
        DateTimeOffset checkedAt = new(2020, 1, 1, 9, 0, 0, TimeSpan.Zero);
        Reminder reminder = new() { Title = "跨检查时点的稍后提醒", DueUtc = checkedAt.AddMinutes(-10) };
        _store.SaveReminder(reminder);
        ReminderOccurrence occurrence = Assert.Single(_store.CheckDue(reminder.DueUtc));
        DateTimeOffset snoozeUntil = checkedAt.AddMilliseconds(1);
        _store.Snooze(occurrence.Id, snoozeUntil);

        Assert.Empty(_store.CheckDue(checkedAt));
        Assert.Equal(snoozeUntil, _store.GetNextWakeUtc(checkedAt));
        Assert.Equal(occurrence.Id, Assert.Single(_store.CheckDue(snoozeUntil)).Id);
        Assert.Null(_store.GetNextWakeUtc(snoozeUntil));
    }

    [Fact]
    public async Task ReminderScheduler_SnoozeExpiresDuringDelivery_DeliversWithoutWaitingForValidationInterval()
    {
        DateTimeOffset due = DateTimeOffset.UtcNow.AddMinutes(-1);
        Reminder snoozedReminder = new() { Title = "本轮检查中到期", DueUtc = due };
        Reminder initialReminder = new() { Title = "保持首轮投递", DueUtc = due };
        _store.SaveReminder(snoozedReminder);
        _store.SaveReminder(initialReminder);
        ReminderOccurrence snoozedOccurrence = _store.CheckDue(DateTimeOffset.UtcNow).Single(occurrence => occurrence.ReminderId == snoozedReminder.Id);
        DateTimeOffset snoozeUntil = DateTimeOffset.UtcNow.AddSeconds(2);
        _store.Snooze(snoozedOccurrence.Id, snoozeUntil);
        TaskCompletionSource<bool> initialDelivery = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<ReminderOccurrence> laterDelivery = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using ManualResetEventSlim continueDelivery = new();
        using ReminderScheduler scheduler = new(_store);
        scheduler.Due += occurrences =>
        {
            ReminderOccurrence? later = occurrences.FirstOrDefault(occurrence => occurrence.Id == snoozedOccurrence.Id);
            if (later is not null) laterDelivery.TrySetResult(later);
            else
            {
                initialDelivery.TrySetResult(true);
                // 仅阻塞测试拥有的后台回调，使截止时刻落在 CheckDue 与下一次唤醒查询之间。
                if (!continueDelivery.Wait(TimeSpan.FromSeconds(5))) throw new TimeoutException("测试未及时释放首轮投递。");
            }
        };
        scheduler.Error += exception =>
        {
            initialDelivery.TrySetException(exception);
            laterDelivery.TrySetException(exception);
        };
        scheduler.Start();
        try
        {
            await initialDelivery.Task.WaitAsync(TimeSpan.FromSeconds(3));
            TimeSpan untilDeadline = snoozeUntil - DateTimeOffset.UtcNow;
            if (untilDeadline > TimeSpan.Zero) await Task.Delay(untilDeadline);
            await Task.Delay(30);
            continueDelivery.Set();
            ReminderOccurrence later = await laterDelivery.Task.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.Equal(snoozedOccurrence.Id, later.Id);
            Assert.True(DateTimeOffset.UtcNow >= snoozeUntil);
        }
        finally { continueDelivery.Set(); }
    }

    [Fact]
    public async Task ReminderScheduler_WithoutAnyWindow_DeliversAndPersistsOneOccurrence()
    {
        TaskCompletionSource<ReminderOccurrence> delivered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using ReminderScheduler scheduler = new(_store);
        scheduler.Due += occurrences => delivered.TrySetResult(Assert.Single(occurrences));
        scheduler.Error += exception => delivered.TrySetException(exception);
        scheduler.Start();
        _store.SaveReminder(new Reminder { Title = "后台提醒", DueUtc = DateTimeOffset.UtcNow.AddMilliseconds(250) });
        ReminderOccurrence occurrence = await delivered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("后台提醒", occurrence.Title);
        Assert.Null(Assert.Single(_store.LoadPendingOccurrences()).AcknowledgedUtc);
    }

    [Fact]
    public async Task ReminderScheduler_SnoozeAndRecheck_DeliversAgainOnlyAfterSnooze()
    {
        TaskCompletionSource<ReminderOccurrence> initialDelivery = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<ReminderOccurrence> laterDelivery = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int deliveryCount = 0;
        using ReminderScheduler scheduler = new(_store);
        scheduler.Due += occurrences =>
        {
            if (Interlocked.Increment(ref deliveryCount) == 1) initialDelivery.TrySetResult(Assert.Single(occurrences));
            else laterDelivery.TrySetResult(Assert.Single(occurrences));
        };
        scheduler.Start();
        _store.SaveReminder(new Reminder { Title = "稍后测试", DueUtc = DateTimeOffset.UtcNow });
        ReminderOccurrence occurrence = await initialDelivery.Task.WaitAsync(TimeSpan.FromSeconds(5));
        DateTimeOffset snoozeUntil = DateTimeOffset.UtcNow.AddMilliseconds(350);
        _store.Snooze(occurrence.Id, snoozeUntil);
        scheduler.Recheck();
        ReminderOccurrence second = await laterDelivery.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(occurrence.Id, second.Id);
        Assert.True(DateTimeOffset.UtcNow >= snoozeUntil);
        Assert.Equal(2, Volatile.Read(ref deliveryCount));
    }

    public void Dispose()
    {
        if (Directory.Exists(_testDirectory)) Directory.Delete(_testDirectory, true);
    }
}
