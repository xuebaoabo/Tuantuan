using Microsoft.Data.Sqlite;
using Tuantuan.AI;
using Tuantuan.Data;
using Xunit;

namespace Tuantuan.Tests;

/// <summary>仅使用独立临时库，验证确认创建、收据原子性和重放后的当前状态。</summary>
public sealed class AiActionStoreTests : IDisposable
{
    private readonly string _testDirectory = Path.Combine(Path.GetTempPath(), "TuantuanTests", Guid.NewGuid().ToString("N"));
    private readonly DataStore _store;
    private readonly DateTimeOffset _now = new(2026, 10, 7, 0, 0, 0, TimeSpan.Zero);

    public AiActionStoreTests()
    {
        _store = new DataStore(_testDirectory);
        _store.Initialize();
    }

    [Fact]
    public void CreateAiAction_Note_CommitsTargetAndReceiptBeforeChangedAndSurvivesRestart()
    {
        AiActionProposal proposal = CreateProposal(AiActionKind.Note) with { Title = "  中文备忘  ", Body = "第一行\n100% 和 _" };
        int changes = 0;
        _store.Changed += () =>
        {
            changes++;
            AiActionReceipt committed = Assert.IsType<AiActionReceipt>(_store.GetAiActionReceipt(proposal.Id));
            Assert.Equal(committed.RecordId, Assert.Single(_store.LoadNotes()).Id);
        };

        AiActionReceipt receipt = _store.CreateAiAction(proposal, _now);

        Assert.Equal(proposal.Id, receipt.ProposalId);
        Assert.Equal(AiActionKind.Note, receipt.Kind);
        Assert.Equal(_now, receipt.CreatedUtc);
        Assert.Equal(1, changes);
        DataStore reopened = new(_testDirectory);
        reopened.Initialize();
        Assert.Equal(receipt, reopened.GetAiActionReceipt(proposal.Id));
        Note note = Assert.Single(reopened.LoadNotes());
        Assert.Equal(receipt.RecordId, note.Id);
        Assert.Equal("中文备忘", note.Title);
        Assert.Equal(proposal.Body, note.Body);
        Assert.Equal(_now, note.UpdatedUtc);
        Assert.False(note.IsPinned);
        Assert.False(note.IsDeleted);
        Assert.Equal(6L, ReadScalar("PRAGMA user_version;"));
    }

    [Fact]
    public void CreateAiAction_Todo_PreservesEditedContentAndDoesNotCreateImplicitReminder()
    {
        AiActionProposal proposal = CreateProposal(AiActionKind.Todo) with
        {
            Title = "确认前修改的标题", Body = "确认前修改的详情", Priority = 2, DueDate = new DateOnly(2026, 10, 9)
        };

        AiActionReceipt receipt = _store.CreateAiAction(proposal, _now);

        TodoItem todo = Assert.Single(_store.LoadTodos());
        Assert.Equal(receipt.RecordId, todo.Id);
        Assert.Equal(AiActionKind.Todo, receipt.Kind);
        Assert.Equal(proposal.Title, todo.Title);
        Assert.Equal(proposal.Body, todo.Details);
        Assert.Equal(proposal.DueDate, todo.DueDate);
        Assert.Null(todo.DueTime);
        Assert.Equal(2, todo.Priority);
        Assert.False(todo.IsCompleted);
        Assert.Empty(_store.LoadReminders());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void CreateAiAction_Reminder_UsesLocalCalendarScheduleAndFirstPlanVersion(int repeat)
    {
        AiActionProposal proposal = CreateProposal(AiActionKind.Reminder) with { Repeat = (RepeatKind)repeat, WeekdaysMask = (1 << 1) | (1 << 5) };

        AiActionReceipt receipt = _store.CreateAiAction(proposal, _now);

        Reminder reminder = Assert.Single(_store.LoadReminders());
        Assert.Equal(receipt.RecordId, reminder.Id);
        Assert.Equal(AiActionKind.Reminder, receipt.Kind);
        Assert.Equal(ReminderSchedule.ResolveLocalTime(proposal.ReminderDate!.Value, proposal.ReminderTime!.Value, TimeZoneInfo.Local), reminder.DueUtc);
        Assert.Equal(ReminderSchedule.FindNext(reminder, reminder.DueUtc), reminder.NextDueUtc);
        Assert.Equal(TimeZoneInfo.Local.Id, reminder.TimeZoneId);
        Assert.Equal(proposal.ReminderTime, reminder.LocalTime);
        Assert.True(reminder.NextDueUtc > _now);
        Assert.Equal(1, reminder.PlanVersion);
        Assert.True(reminder.IsEnabled);
        Assert.Null(reminder.TodoId);
        Assert.Empty(_store.LoadPendingOccurrences());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void CreateAiAction_QuotedSqlText_RemainsLiteralContent(int kind)
    {
        const string title = "标题'); DELETE FROM Notes; --";
        const string body = "正文'); DROP TABLE Settings; --\n中文";
        AiActionReceipt receipt = _store.CreateAiAction(CreateProposal((AiActionKind)kind) with { Title = title, Body = body }, _now);

        Assert.Equal(receipt, _store.GetAiActionReceipt(receipt.ProposalId));
        Assert.Contains(title, _store.GetAiActionRecordStatus(receipt, _now));
        if (receipt.Kind == AiActionKind.Note) Assert.Equal(body, Assert.Single(_store.LoadNotes()).Body);
        if (receipt.Kind == AiActionKind.Todo) Assert.Equal(body, Assert.Single(_store.LoadTodos()).Details);
    }

    [Fact]
    public void CreateAiAction_ReplayedNoteAfterEditAndSoftDelete_DoesNotOverwriteOrRestore()
    {
        AiActionProposal proposal = CreateProposal(AiActionKind.Note);
        AiActionReceipt receipt = _store.CreateAiAction(proposal, _now);
        Note note = Assert.Single(_store.LoadNotes());
        _store.SaveNote(note with { Title = "用户改过的标题", Body = "保留用户编辑", IsPinned = true });
        _store.DeleteNote(note.Id);
        int changes = 0;
        _store.Changed += () => changes++;
        AiActionProposal obsoleteProposal = proposal with { Kind = AiActionKind.Reminder, Title = "", Status = AiActionStatus.Created, RecordId = receipt.RecordId };

        Assert.Equal(receipt, _store.CreateAiAction(obsoleteProposal, _now.AddYears(1)));

        Assert.Equal(0, changes);
        Note deleted = Assert.Single(_store.LoadNotes(includeDeleted: true));
        Assert.Equal("用户改过的标题", deleted.Title);
        Assert.Equal("保留用户编辑", deleted.Body);
        Assert.True(deleted.IsPinned);
        Assert.True(deleted.IsDeleted);
        Assert.Empty(_store.LoadReminders());
        Assert.Contains("用户改过的标题", _store.GetAiActionRecordStatus(receipt));
        Assert.Contains("已删除", _store.GetAiActionRecordStatus(receipt));
    }

    [Fact]
    public void CreateAiAction_ReplayedTodoAfterCompletionAndDeletion_DoesNotRecreateOrReactivateReminder()
    {
        AiActionProposal proposal = CreateProposal(AiActionKind.Todo);
        AiActionReceipt receipt = _store.CreateAiAction(proposal, _now);
        _store.SaveReminder(new Reminder { Title = "用户后来关联的提醒", TodoId = receipt.RecordId, DueUtc = _now.AddHours(1) });
        _store.SetTodoCompleted(receipt.RecordId, true);
        Reminder stoppedReminder = Assert.Single(_store.LoadReminders());
        int changes = 0;
        _store.Changed += () => changes++;

        Assert.Equal(receipt, _store.CreateAiAction(proposal, _now));
        Assert.True(Assert.Single(_store.LoadTodos()).IsCompleted);
        Assert.Equal(stoppedReminder, Assert.Single(_store.LoadReminders()));
        Assert.Contains("已完成", _store.GetAiActionRecordStatus(receipt));
        Assert.Equal(0, changes);

        _store.DeleteTodo(receipt.RecordId);
        Reminder deletedTodoReminder = Assert.Single(_store.LoadReminders());
        changes = 0;
        Assert.Equal(receipt, _store.CreateAiAction(proposal, _now));
        Assert.Empty(_store.LoadTodos());
        Assert.Equal(deletedTodoReminder, Assert.Single(_store.LoadReminders()));
        Assert.False(deletedTodoReminder.IsEnabled);
        Assert.Contains("已删除", _store.GetAiActionRecordStatus(receipt));
        Assert.Equal(0, changes);
    }

    [Fact]
    public void CreateAiAction_ReplayedReminderAfterEditAndDeletion_DoesNotChangePlanVersionOrRecreate()
    {
        AiActionProposal proposal = CreateProposal(AiActionKind.Reminder);
        AiActionReceipt receipt = _store.CreateAiAction(proposal, _now);
        Reminder reminder = Assert.Single(_store.LoadReminders());
        _store.SaveReminder(reminder with { Title = "新提醒标题", IsEnabled = false });
        Reminder editedReminder = Assert.Single(_store.LoadReminders());
        int changes = 0;
        _store.Changed += () => changes++;

        Assert.Equal(receipt, _store.CreateAiAction(proposal, _now.AddYears(1)));
        Assert.Equal(editedReminder, Assert.Single(_store.LoadReminders()));
        Assert.Equal("提醒：新提醒标题 · 已停用", _store.GetAiActionRecordStatus(receipt));
        Assert.Equal(0, changes);

        _store.DeleteReminder(receipt.RecordId);
        changes = 0;
        Assert.Equal(receipt, _store.CreateAiAction(proposal, _now.AddYears(1)));
        Assert.Empty(_store.LoadReminders());
        Assert.Contains("已删除", _store.GetAiActionRecordStatus(receipt));
        Assert.Equal(0, changes);
    }

    [Fact]
    public void GetAiActionRecordStatus_OnceReminderPendingSnoozedAndAcknowledged_ReflectsCurrentOccurrence()
    {
        AiActionProposal proposal = CreateProposal(AiActionKind.Reminder);
        AiActionReceipt receipt = _store.CreateAiAction(proposal, _now);
        Reminder reminder = Assert.Single(_store.LoadReminders());
        Assert.Contains("已启用", _store.GetAiActionRecordStatus(receipt, _now));
        ReminderOccurrence occurrence = Assert.Single(_store.CheckDue(reminder.DueUtc));
        Assert.Contains("待确认", _store.GetAiActionRecordStatus(receipt, reminder.DueUtc));
        _store.Snooze(occurrence.Id, reminder.DueUtc.AddMinutes(10));
        Assert.Contains("稍后提醒", _store.GetAiActionRecordStatus(receipt, reminder.DueUtc.AddMinutes(1)));
        Assert.Contains("待确认", _store.GetAiActionRecordStatus(receipt, reminder.DueUtc.AddMinutes(10)));

        Assert.Equal(receipt, _store.CreateAiAction(proposal, reminder.DueUtc.AddDays(1)));
        Assert.Equal(reminder.DueUtc.AddMinutes(10), Assert.Single(_store.LoadPendingOccurrences()).SnoozedUntilUtc);
        Assert.Equal(1, Assert.Single(_store.LoadReminders()).PlanVersion);

        _store.Acknowledge(occurrence.Id, reminder.DueUtc.AddMinutes(11));
        Assert.Contains("已确认", _store.GetAiActionRecordStatus(receipt, reminder.DueUtc.AddMinutes(11)));
        Assert.Empty(_store.LoadPendingOccurrences());
    }

    [Fact]
    public void CreateAiAction_ConcurrentConfirmationsAcrossStores_CreatesExactlyOneRecordAndOneReceipt()
    {
        AiActionProposal proposal = CreateProposal(AiActionKind.Reminder);
        int changes = 0;
        var receiptArray = new AiActionReceipt[8];

        Parallel.For(0, receiptArray.Length, index =>
        {
            DataStore concurrentStore = new(_testDirectory);
            concurrentStore.Changed += () => Interlocked.Increment(ref changes);
            receiptArray[index] = concurrentStore.CreateAiAction(proposal, _now);
        });

        Assert.All(receiptArray, receipt => Assert.Equal(receiptArray[0], receipt));
        Assert.Single(_store.LoadReminders());
        Assert.Equal(1, Assert.Single(_store.LoadReminders()).PlanVersion);
        Assert.Equal(1, changes);
        Assert.Equal(1L, ReadScalar("SELECT COUNT(*) FROM Settings WHERE Key LIKE 'ai.created.%';"));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void CreateAiAction_ReceiptInsertFails_RollsBackTargetAndAllowsSafeRetry(int kind)
    {
        AiActionProposal proposal = CreateProposal((AiActionKind)kind);
        ExecuteSql("CREATE TRIGGER FailAiReceipt BEFORE INSERT ON Settings WHEN NEW.Key LIKE 'ai.created.%' BEGIN SELECT RAISE(ABORT,'test receipt failure'); END;");
        int changes = 0;
        _store.Changed += () => changes++;

        Assert.Throws<SqliteException>(() => _store.CreateAiAction(proposal, _now));

        AssertNoTargetsOrReceipts();
        Assert.Null(_store.GetAiActionReceipt(proposal.Id));
        Assert.Equal(0, changes);
        ExecuteSql("DROP TRIGGER FailAiReceipt;");
        AiActionReceipt receipt = _store.CreateAiAction(proposal, _now);
        Assert.Equal(receipt, _store.GetAiActionReceipt(proposal.Id));
        Assert.Equal(1, changes);
        Assert.Equal(1L, ReadScalar("SELECT (SELECT COUNT(*) FROM Notes)+(SELECT COUNT(*) FROM Todos)+(SELECT COUNT(*) FROM Reminders);"));
    }

    [Fact]
    public void CreateAiAction_ChangedSubscriberThrows_ReceiptRecoversCommittedResultWithoutDuplicate()
    {
        AiActionProposal proposal = CreateProposal(AiActionKind.Note);
        Action failedSubscriber = () => throw new InvalidOperationException("test subscriber failure");
        _store.Changed += failedSubscriber;

        Assert.Throws<InvalidOperationException>(() => _store.CreateAiAction(proposal, _now));

        _store.Changed -= failedSubscriber;
        AiActionReceipt committed = Assert.IsType<AiActionReceipt>(_store.GetAiActionReceipt(proposal.Id));
        Assert.Equal(committed, _store.CreateAiAction(proposal, _now));
        Assert.Equal(committed.RecordId, Assert.Single(_store.LoadNotes()).Id);
    }

    [Fact]
    public void CreateAiAction_ReadOnlyDatabase_DoesNotCreateReceiptOrRaiseChanged()
    {
        AiActionProposal proposal = CreateProposal(AiActionKind.Todo);
        int changes = 0;
        _store.Changed += () => changes++;
        File.SetAttributes(_store.DatabasePath, FileAttributes.ReadOnly);
        try
        {
            Assert.Throws<SqliteException>(() => _store.CreateAiAction(proposal, _now));
            AssertNoTargetsOrReceipts();
            Assert.Equal(0, changes);
        }
        finally { File.SetAttributes(_store.DatabasePath, FileAttributes.Normal); }
    }

    [Theory]
    [InlineData("empty_id")]
    [InlineData("blank_title")]
    [InlineData("long_title")]
    [InlineData("long_body")]
    [InlineData("unknown_kind")]
    [InlineData("bad_priority")]
    [InlineData("missing_date")]
    [InlineData("missing_time")]
    [InlineData("past_once")]
    [InlineData("past_daily")]
    [InlineData("past_weekly")]
    [InlineData("unknown_repeat")]
    [InlineData("missing_weekdays")]
    [InlineData("invalid_weekdays")]
    [InlineData("changed_zone")]
    public void CreateAiAction_InvalidCandidate_RejectsWithoutWriting(string scenario)
    {
        AiActionProposal proposal = CreateProposal(AiActionKind.Reminder);
        proposal = scenario switch
        {
            "empty_id" => proposal with { Id = Guid.Empty.ToString("N") },
            "blank_title" => proposal with { Title = "  " },
            "long_title" => proposal with { Title = new string('x', AiActionProtocol.MaximumTitleCharacters + 1) },
            "long_body" => proposal with { Body = new string('x', AiActionProtocol.MaximumBodyCharacters + 1) },
            "unknown_kind" => proposal with { Kind = (AiActionKind)99 },
            "bad_priority" => proposal with { Kind = AiActionKind.Todo, Priority = 3 },
            "missing_date" => proposal with { ReminderDate = null },
            "missing_time" => proposal with { ReminderTime = null },
            "past_once" => proposal with { ReminderDate = new DateOnly(2020, 1, 1) },
            "past_daily" => proposal with { ReminderDate = new DateOnly(2020, 1, 1), Repeat = RepeatKind.Daily },
            "past_weekly" => proposal with { ReminderDate = new DateOnly(2020, 1, 1), Repeat = RepeatKind.Weekly },
            "unknown_repeat" => proposal with { Repeat = (RepeatKind)99 },
            "missing_weekdays" => proposal with { Repeat = RepeatKind.Weekly, WeekdaysMask = 0 },
            "invalid_weekdays" => proposal with { WeekdaysMask = 128 },
            "changed_zone" => proposal with { TimeZoneId = TimeZoneInfo.Local.Id == "UTC" ? "Eastern Standard Time" : "UTC" },
            _ => throw new InvalidOperationException("Unknown test scenario.")
        };
        int changes = 0;
        _store.Changed += () => changes++;

        Assert.ThrowsAny<ArgumentException>(() => _store.CreateAiAction(proposal, _now));

        AssertNoTargetsOrReceipts();
        Assert.Equal(0, changes);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void CreateAiAction_AlreadyProcessedCandidateWithoutReceipt_DoesNotCreate(int status)
    {
        AiActionProposal proposal = CreateProposal(AiActionKind.Note) with { Status = (AiActionStatus)status };

        Assert.Throws<InvalidOperationException>(() => _store.CreateAiAction(proposal, _now));

        AssertNoTargetsOrReceipts();
    }

    [Fact]
    public void GetAiActionReceipt_CorruptedReceipt_DoesNotCreateReplacementTarget()
    {
        AiActionProposal proposal = CreateProposal(AiActionKind.Note);
        _store.SetSetting("ai.created." + proposal.Id, new AiActionReceipt { ProposalId = proposal.Id, Kind = AiActionKind.Note, RecordId = "corrupted" });

        Assert.Throws<InvalidDataException>(() => _store.GetAiActionReceipt(proposal.Id));
        Assert.Throws<InvalidDataException>(() => _store.CreateAiAction(proposal, _now));

        Assert.Empty(_store.LoadNotes());
        Assert.Equal(1L, ReadScalar("SELECT COUNT(*) FROM Settings WHERE Key LIKE 'ai.created.%';"));
    }

    private static AiActionProposal CreateProposal(AiActionKind kind) => new()
    {
        Kind = kind, Title = "需要用户确认的记录", Body = "候选内容", ReminderDate = new DateOnly(2026, 10, 9),
        ReminderTime = new TimeOnly(9, 30), TimeZoneId = TimeZoneInfo.Local.Id, WeekdaysMask = 127
    };

    private void AssertNoTargetsOrReceipts()
    {
        Assert.Empty(_store.LoadNotes(includeDeleted: true));
        Assert.Empty(_store.LoadTodos());
        Assert.Empty(_store.LoadReminders());
        Assert.Equal(0L, ReadScalar("SELECT COUNT(*) FROM Settings WHERE Key LIKE 'ai.created.%';"));
    }

    private long ReadScalar(string sql)
    {
        using SqliteConnection connection = new($"Data Source={_store.DatabasePath};Mode=ReadOnly;Pooling=False");
        connection.Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToInt64(command.ExecuteScalar());
    }

    private void ExecuteSql(string sql)
    {
        using SqliteConnection connection = new($"Data Source={_store.DatabasePath};Pooling=False");
        connection.Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    public void Dispose()
    {
        if (Directory.Exists(_testDirectory)) Directory.Delete(_testDirectory, true);
    }
}
