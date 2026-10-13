using System.Text.Json;
using Microsoft.Data.Sqlite;
using Tuantuan.AI;
using Tuantuan.Data;
using Xunit;

namespace Tuantuan.Tests;

/// <summary>仅使用隔离库，验证三态待办、提醒事务、旧版迁移及备份恢复。</summary>
public sealed class TodoStatusStoreTests : IDisposable
{
    private readonly string _testDirectory = Directory.CreateTempSubdirectory("Tuantuan.TodoStatus.Tests-").FullName;
    private readonly DataStore _store;

    public TodoStatusStoreTests()
    {
        _store = new DataStore(_testDirectory);
        _store.Initialize();
    }

    [Theory]
    [InlineData(false, false, TodoStatus.NotStarted)]
    [InlineData(false, true, TodoStatus.InProgress)]
    [InlineData(true, false, TodoStatus.Completed)]
    [InlineData(true, true, TodoStatus.Completed)]
    public void SaveTodo_StatusFlags_ReopensWithCompletedPrecedenceAndPreservedFields(bool completed, bool inProgress, TodoStatus expected)
    {
        var todo = new TodoItem
        {
            Title = "三态待办", Details = "保留正文", DueDate = new DateOnly(2036, 2, 3),
            DueTime = new TimeOnly(14, 25, 36), Priority = 2, IsCompleted = completed, IsInProgress = inProgress
        };
        Assert.Equal(expected, todo.Status);

        _store.SaveTodo(todo);
        var reopened = new DataStore(_testDirectory);
        reopened.Initialize();

        TodoItem saved = Assert.Single(reopened.LoadTodos());
        Assert.Equal(expected, saved.Status);
        Assert.Equal(completed, saved.IsCompleted);
        Assert.Equal(inProgress && !completed, saved.IsInProgress);
        Assert.Equal(todo.Title, saved.Title);
        Assert.Equal(todo.Details, saved.Details);
        Assert.Equal(todo.DueDate, saved.DueDate);
        Assert.Equal(todo.DueTime, saved.DueTime);
        Assert.Equal(todo.Priority, saved.Priority);
        Assert.Equal(5L, ReadScalar(_store.DatabasePath, "PRAGMA user_version;"));
        Assert.Equal(1L, ReadScalar(_store.DatabasePath, "SELECT COUNT(*) FROM pragma_table_info('Todos') WHERE name='IsInProgress' AND [notnull]=1 AND dflt_value='0';"));
    }

    [Fact]
    public void TodoItem_JsonDraft_PreservesFlagsWithoutDuplicatingDerivedStatus()
    {
        TodoItem legacy = JsonSerializer.Deserialize<TodoItem>("{\"Id\":\"old-draft\",\"Title\":\"旧草稿\",\"IsCompleted\":true}")!;
        Assert.Equal(TodoStatus.Completed, legacy.Status);
        Assert.False(legacy.IsInProgress);
        var progress = new TodoItem { Title = "进行中草稿", IsInProgress = true };
        string json = JsonSerializer.Serialize(progress);
        using JsonDocument document = JsonDocument.Parse(json);
        Assert.False(document.RootElement.TryGetProperty("Status", out _));
        Assert.True(document.RootElement.GetProperty("IsInProgress").GetBoolean());
        Assert.Equal(TodoStatus.InProgress, JsonSerializer.Deserialize<TodoItem>(json)!.Status);
    }

    [Fact]
    public void SetTodoStatus_AllTransitions_StoresMutuallyExclusiveFlagsAndNotifiesAfterCommit()
    {
        var todo = new TodoItem { Title = "可切换状态", Details = "状态更新不改正文" };
        _store.SaveTodo(todo);
        var committedStatusList = new List<TodoStatus>();
        _store.Changed += () => committedStatusList.Add(Assert.Single(_store.LoadTodos()).Status);
        TodoStatus[] transitionArray =
        [
            TodoStatus.InProgress, TodoStatus.Completed, TodoStatus.InProgress,
            TodoStatus.NotStarted, TodoStatus.Completed, TodoStatus.NotStarted
        ];

        foreach (TodoStatus status in transitionArray)
        {
            _store.SetTodoStatus(todo.Id, status);
            var reopened = new DataStore(_testDirectory);
            reopened.Initialize();
            TodoItem saved = Assert.Single(reopened.LoadTodos());
            Assert.Equal(status, saved.Status);
            Assert.False(saved.IsCompleted && saved.IsInProgress);
            Assert.Equal(todo.Details, saved.Details);
        }

        Assert.Equal(transitionArray, committedStatusList);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(3)]
    [InlineData(int.MaxValue)]
    public void SetTodoStatus_InvalidValue_LeavesDataAndNotificationsUnchanged(int invalidStatus)
    {
        var todo = new TodoItem { Title = "保留进行中", IsInProgress = true };
        _store.SaveTodo(todo);
        TodoItem original = Assert.Single(_store.LoadTodos());
        int changes = 0;
        _store.Changed += () => changes++;

        Assert.Throws<ArgumentOutOfRangeException>(() => _store.SetTodoStatus(todo.Id, (TodoStatus)invalidStatus));

        Assert.Equal(original, Assert.Single(_store.LoadTodos()));
        Assert.Equal(0, changes);
    }

    [Fact]
    public void SetTodoStatus_MissingRecord_DoesNotCreateNewTodoOrNotify()
    {
        int changes = 0;
        _store.Changed += () => changes++;
        Assert.Throws<KeyNotFoundException>(() => _store.SetTodoStatus("missing-id", TodoStatus.InProgress));
        Assert.Empty(_store.LoadTodos());
        Assert.Equal(0, changes);
    }

    [Fact]
    public void SetTodoStatus_ProgressAndNotStarted_PreservePlansUntilCompletedAndNeverResurrectThem()
    {
        var todo = new TodoItem { Title = "带关联提醒" };
        _store.SaveTodo(todo);
        DateTimeOffset now = DateTimeOffset.UtcNow;
        _store.SaveReminder(new Reminder { Title = "已到期提醒", TodoId = todo.Id, DueUtc = now.AddMinutes(-1) });
        ReminderOccurrence pending = Assert.Single(_store.CheckDue(now));
        _store.SaveReminder(new Reminder { Title = "未来提醒", TodoId = todo.Id, DueUtc = now.AddHours(1) });
        Reminder[] originalPlanArray = _store.LoadReminders().ToArray();

        foreach (TodoStatus status in new[] { TodoStatus.InProgress, TodoStatus.NotStarted })
        {
            _store.SetTodoStatus(todo.Id, status);
            Assert.Equal(originalPlanArray, _store.LoadReminders());
            Assert.Equal(pending, Assert.Single(_store.LoadPendingOccurrences()));
        }
        _store.SetTodoStatus(todo.Id, TodoStatus.Completed);
        Assert.All(_store.LoadReminders(), reminder => Assert.False(reminder.IsEnabled));
        Assert.Empty(_store.LoadPendingOccurrences());
        _store.SetTodoStatus(todo.Id, TodoStatus.InProgress);
        _store.SetTodoStatus(todo.Id, TodoStatus.NotStarted);
        Assert.All(_store.LoadReminders(), reminder => Assert.False(reminder.IsEnabled));
        Assert.Empty(_store.LoadPendingOccurrences());
    }

    [Fact]
    public void SetTodoCompleted_LegacyCalls_MapToCompletedOrNotStartedAndClearProgress()
    {
        var todo = new TodoItem { Title = "兼容勾选", IsInProgress = true };
        _store.SaveTodo(todo);
        _store.SetTodoCompleted(todo.Id, false);
        Assert.Equal(TodoStatus.NotStarted, Assert.Single(_store.LoadTodos()).Status);
        _store.SetTodoStatus(todo.Id, TodoStatus.InProgress);
        _store.SetTodoCompleted(todo.Id, true);
        TodoItem completed = Assert.Single(_store.LoadTodos());
        Assert.Equal(TodoStatus.Completed, completed.Status);
        Assert.False(completed.IsInProgress);
        _store.SetTodoCompleted(todo.Id, false);
        Assert.Equal(TodoStatus.NotStarted, Assert.Single(_store.LoadTodos()).Status);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CompleteTodo_ReminderUpdateFails_RollsBackStatusAndOccurrenceCancellation(bool saveWholeTodo)
    {
        var todo = new TodoItem { Title = "不能部分提交", IsInProgress = true };
        _store.SaveTodo(todo);
        DateTimeOffset now = DateTimeOffset.UtcNow;
        _store.SaveReminder(new Reminder { Title = "待确认提醒", TodoId = todo.Id, DueUtc = now.AddMinutes(-1) });
        ReminderOccurrence pending = Assert.Single(_store.CheckDue(now));
        TodoItem original = Assert.Single(_store.LoadTodos());
        Reminder originalReminder = Assert.Single(_store.LoadReminders());
        ExecuteSql(_store.DatabasePath, """
            CREATE TRIGGER reject_reminder_cancellation BEFORE UPDATE ON Reminders
            BEGIN SELECT RAISE(ABORT,'isolated cancellation failure'); END;
            """);
        int changes = 0;
        _store.Changed += () => changes++;

        Assert.Throws<SqliteException>(() =>
        {
            if (saveWholeTodo) _store.SaveTodo(original with { IsCompleted = true });
            else _store.SetTodoStatus(todo.Id, TodoStatus.Completed);
        });

        Assert.Equal(original, Assert.Single(_store.LoadTodos()));
        Assert.Equal(originalReminder, Assert.Single(_store.LoadReminders()));
        Assert.Equal(pending, Assert.Single(_store.LoadPendingOccurrences()));
        Assert.Equal(0, changes);
    }

    [Fact]
    public void CreateAiAction_Todo_DefaultsToNotStartedAndReceiptReflectsProgress()
    {
        var proposal = new AiActionProposal { Kind = AiActionKind.Todo, Title = "AI 创建的待办" };
        AiActionReceipt receipt = _store.CreateAiAction(proposal);
        TodoItem created = Assert.Single(_store.LoadTodos());
        Assert.Equal(TodoStatus.NotStarted, created.Status);
        Assert.False(created.IsInProgress);
        Assert.Contains("未完成", _store.GetAiActionRecordStatus(receipt));

        _store.SetTodoStatus(created.Id, TodoStatus.InProgress);

        Assert.Contains("进行中", _store.GetAiActionRecordStatus(receipt));
        Assert.Equal(receipt, _store.CreateAiAction(proposal));
        Assert.Equal(TodoStatus.InProgress, Assert.Single(_store.LoadTodos()).Status);
        _store.SetTodoStatus(created.Id, TodoStatus.Completed);
        Assert.Contains("已完成", _store.GetAiActionRecordStatus(receipt));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void Initialize_LegacySchema_UpgradesOnceAndKeepsOriginalBackupAndCompletion(int version)
    {
        string directory = Path.Combine(_testDirectory, "legacy-" + version);
        string path = Path.Combine(directory, "tuantuan.db");
        CreateLegacyDatabase(path, version);
        var store = new DataStore(directory);

        store.Initialize();
        store.Initialize();

        Assert.Equal(5L, ReadScalar(path, "PRAGMA user_version;"));
        Assert.Equal(1L, ReadScalar(path, "SELECT COUNT(*) FROM pragma_table_info('Todos') WHERE name='DueTime';"));
        Assert.Equal(1L, ReadScalar(path, "SELECT COUNT(*) FROM pragma_table_info('Todos') WHERE name='IsInProgress';"));
        Assert.All(store.LoadTodos(), todo => Assert.False(todo.IsInProgress));
        Assert.Equal(TodoStatus.Completed, Assert.Single(store.LoadTodos(), todo => todo.Id == "completed").Status);
        TodoItem pending = Assert.Single(store.LoadTodos(), todo => todo.Id == "pending");
        Assert.Equal(TodoStatus.NotStarted, pending.Status);
        TimeOnly? expectedTime = version == 2 ? new TimeOnly(9, 30, 45) : null;
        Assert.Equal(expectedTime, pending.DueTime);
        Assert.Equal("旧正文", Assert.Single(store.LoadNotes()).Body);
        Assert.Equal("旧配置", store.GetSetting("legacy", ""));
        string backup = Assert.Single(Directory.GetFiles(Path.Combine(directory, "backups"), "before-migration-*.db"));
        Assert.Equal((long)version, ReadScalar(backup, "PRAGMA user_version;"));
        Assert.Equal(0L, ReadScalar(backup, "SELECT COUNT(*) FROM pragma_table_info('Todos') WHERE name='IsInProgress';"));
        Assert.Equal(1L, ReadScalar(backup, "SELECT IsCompleted FROM Todos WHERE Id='completed';"));
    }

    [Fact]
    public void Initialize_SecondMigrationStepFails_RollsBackFirstColumnAndVersion()
    {
        string directory = Path.Combine(_testDirectory, "conflicting-legacy");
        string path = Path.Combine(directory, "tuantuan.db");
        CreateLegacyDatabase(path, 1);
        ExecuteSql(path, "ALTER TABLE Todos ADD COLUMN IsInProgress INTEGER NOT NULL DEFAULT 0;");
        byte[] originalByteArray = File.ReadAllBytes(path);

        Assert.Throws<SqliteException>(() => new DataStore(directory).Initialize());

        Assert.Equal(originalByteArray, File.ReadAllBytes(path));
        Assert.Equal(1L, ReadScalar(path, "PRAGMA user_version;"));
        Assert.Equal(0L, ReadScalar(path, "SELECT COUNT(*) FROM pragma_table_info('Todos') WHERE name='DueTime';"));
        string backup = Assert.Single(Directory.GetFiles(Path.Combine(directory, "backups"), "before-migration-*.db"));
        Assert.Equal(1L, ReadScalar(backup, "PRAGMA user_version;"));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void RestoreBackup_LegacySchema_UpgradesCopyAndPreservesCurrentProgressBackup(int version)
    {
        _store.SaveTodo(new TodoItem { Title = "恢复前进行中", IsInProgress = true });
        string sourcePath = Path.Combine(_testDirectory, "legacy-backup-" + version + ".db");
        CreateLegacyDatabase(sourcePath, version);
        byte[] sourceByteArray = File.ReadAllBytes(sourcePath);

        string currentBackup = _store.RestoreBackup(sourcePath);

        Assert.Equal(sourceByteArray, File.ReadAllBytes(sourcePath));
        Assert.Equal((long)version, ReadScalar(sourcePath, "PRAGMA user_version;"));
        Assert.Equal(5L, ReadScalar(_store.DatabasePath, "PRAGMA user_version;"));
        Assert.All(_store.LoadTodos(), todo => Assert.False(todo.IsInProgress));
        Assert.Equal(1L, ReadScalar(currentBackup, "SELECT IsInProgress FROM Todos;"));
        Assert.Empty(Directory.GetFiles(_testDirectory, ".restore-*.db"));

        _store.RestoreBackup(currentBackup);

        Assert.Equal(TodoStatus.InProgress, Assert.Single(_store.LoadTodos()).Status);
        Assert.Equal("恢复前进行中", Assert.Single(_store.LoadTodos()).Title);
    }

    [Fact]
    public void RestoreBackup_VersionTwoUpgradeFails_PreservesSourceAndCurrentDatabase()
    {
        _store.SaveTodo(new TodoItem { Title = "保留当前记录", IsInProgress = true });
        string sourcePath = Path.Combine(_testDirectory, "conflicting-version-two.db");
        CreateLegacyDatabase(sourcePath, 2);
        ExecuteSql(sourcePath, "ALTER TABLE Todos ADD COLUMN IsInProgress INTEGER NOT NULL DEFAULT 0;");
        byte[] sourceByteArray = File.ReadAllBytes(sourcePath);
        byte[] currentByteArray = File.ReadAllBytes(_store.DatabasePath);

        Assert.Throws<SqliteException>(() => _store.RestoreBackup(sourcePath));

        Assert.Equal(sourceByteArray, File.ReadAllBytes(sourcePath));
        Assert.Equal(currentByteArray, File.ReadAllBytes(_store.DatabasePath));
        Assert.Equal(TodoStatus.InProgress, Assert.Single(_store.LoadTodos()).Status);
        Assert.Empty(Directory.GetFiles(_testDirectory, ".restore-*.db"));
        Assert.Empty(Directory.GetFiles(Path.Combine(_testDirectory, "backups"), "before-restore-*.db"));
    }

    [Fact]
    public void RestoreBackup_ForgedVersionThreeWithoutColumn_RejectsBeforeReplacingCurrent()
    {
        _store.SaveTodo(new TodoItem { Title = "完整的当前库", IsInProgress = true });
        string sourcePath = Path.Combine(_testDirectory, "forged-version-three.db");
        CreateLegacyDatabase(sourcePath, 2);
        ExecuteSql(sourcePath, "PRAGMA user_version=3;");
        byte[] currentByteArray = File.ReadAllBytes(_store.DatabasePath);

        Assert.Throws<SqliteException>(() => _store.RestoreBackup(sourcePath));

        Assert.Equal(currentByteArray, File.ReadAllBytes(_store.DatabasePath));
        Assert.Equal(TodoStatus.InProgress, Assert.Single(_store.LoadTodos()).Status);
    }

    private static void CreateLegacyDatabase(string path, int version)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        ExecuteSql(path, """
            CREATE TABLE Notes(Id TEXT PRIMARY KEY,Title TEXT NOT NULL,Body TEXT NOT NULL,IsPinned INTEGER NOT NULL,IsDeleted INTEGER NOT NULL,UpdatedUtc INTEGER NOT NULL);
            CREATE TABLE Todos(Id TEXT PRIMARY KEY,Title TEXT NOT NULL,Details TEXT NOT NULL,DueDate TEXT,Priority INTEGER NOT NULL,IsCompleted INTEGER NOT NULL,UpdatedUtc INTEGER NOT NULL);
            CREATE TABLE Reminders(Id TEXT PRIMARY KEY,Title TEXT NOT NULL,TodoId TEXT REFERENCES Todos(Id) ON DELETE SET NULL,Repeat INTEGER NOT NULL,DueUtc INTEGER NOT NULL,LocalTime TEXT NOT NULL,TimeZoneId TEXT NOT NULL,WeekdaysMask INTEGER NOT NULL,IsEnabled INTEGER NOT NULL,PlanVersion INTEGER NOT NULL,NextDueUtc INTEGER);
            CREATE TABLE ReminderOccurrences(Id TEXT PRIMARY KEY,ReminderId TEXT NOT NULL REFERENCES Reminders(Id) ON DELETE CASCADE,Title TEXT NOT NULL,PlanVersion INTEGER NOT NULL,ScheduledUtc INTEGER NOT NULL,DisplayedUtc INTEGER,AcknowledgedUtc INTEGER,SnoozedUntilUtc INTEGER,IsCancelled INTEGER NOT NULL DEFAULT 0,MissedCount INTEGER NOT NULL DEFAULT 1,UNIQUE(ReminderId,PlanVersion,ScheduledUtc));
            CREATE TABLE Settings(Key TEXT PRIMARY KEY,Value TEXT NOT NULL);
            CREATE INDEX IX_Reminders_NextDue ON Reminders(IsEnabled,NextDueUtc);
            CREATE INDEX IX_Occurrences_Pending ON ReminderOccurrences(IsCancelled,AcknowledgedUtc,SnoozedUntilUtc);
            INSERT INTO Notes VALUES('legacy-note','旧备忘','旧正文',1,0,1760000000000);
            INSERT INTO Todos VALUES('pending','旧未完成待办','保留截止时间','2036-01-02',1,0,1760000000000);
            INSERT INTO Todos VALUES('completed','旧已完成待办','保留完成标记',NULL,0,1,1760000000000);
            INSERT INTO Reminders VALUES('legacy-reminder','旧关联提醒','pending',0,2080000000000,'09:30:00','UTC',127,1,1,2080000000000);
            INSERT INTO Settings VALUES('legacy','"旧配置"');
            PRAGMA application_id=1414873422;
            PRAGMA user_version=1;
            """);
        if (version == 2)
            ExecuteSql(path, "ALTER TABLE Todos ADD COLUMN DueTime TEXT; UPDATE Todos SET DueTime='09:30:45' WHERE Id='pending'; PRAGMA user_version=2;");
    }

    private static void ExecuteSql(string path, string sql)
    {
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        connection.Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static object? ReadScalar(string path, string sql)
    {
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path, Mode = SqliteOpenMode.ReadOnly, Pooling = false
        }.ToString());
        connection.Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }

    public void Dispose()
    {
        string absoluteDirectory = Path.GetFullPath(_testDirectory);
        string tempRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath())) + Path.DirectorySeparatorChar;
        if (!absoluteDirectory.StartsWith(tempRoot, StringComparison.OrdinalIgnoreCase)
            || !Path.GetFileName(absoluteDirectory).StartsWith("Tuantuan.TodoStatus.Tests-", StringComparison.Ordinal))
            throw new InvalidOperationException("隔离数据库不在预期临时目录内，未执行清理。");
        Directory.Delete(absoluteDirectory, true);
    }
}
