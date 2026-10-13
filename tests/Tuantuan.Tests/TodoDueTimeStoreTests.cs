using System.Globalization;
using Microsoft.Data.Sqlite;
using Tuantuan.Data;
using Xunit;

namespace Tuantuan.Tests;

/// <summary>仅使用隔离数据库，验证本地截止时间往返、版本升级与旧备份恢复保护。</summary>
public sealed class TodoDueTimeStoreTests : IDisposable
{
    private readonly string _testDirectory = Directory.CreateTempSubdirectory("Tuantuan.TodoTime.Tests-").FullName;
    private readonly DataStore _store;

    public TodoDueTimeStoreTests()
    {
        _store = new DataStore(_testDirectory);
        _store.Initialize();
    }

    [Theory]
    [InlineData("00:00:00")]
    [InlineData("09:30:45")]
    [InlineData("23:59:59")]
    public void SaveTodo_LocalDueTime_RestartsWithExactSecondsAndNoImplicitReminder(string time)
    {
        var todo = new TodoItem
        {
            Title = "有具体时间的待办", Details = "保持本地时间", DueDate = new DateOnly(2026, 10, 9),
            DueTime = TimeOnly.ParseExact(time, "HH:mm:ss", CultureInfo.InvariantCulture), Priority = 2
        };
        _store.SaveTodo(todo);

        var reopened = new DataStore(_testDirectory);
        reopened.Initialize();
        TodoItem restored = Assert.Single(reopened.LoadTodos());
        Assert.Equal(todo.Id, restored.Id);
        Assert.Equal(todo.DueDate, restored.DueDate);
        Assert.Equal(todo.DueTime, restored.DueTime);
        Assert.Equal(todo.Details, restored.Details);
        Assert.Equal(todo.Priority, restored.Priority);
        Assert.Equal(time, ReadScalar(_store.DatabasePath, "SELECT DueTime FROM Todos;"));
        Assert.Empty(reopened.LoadReminders());
    }

    [Fact]
    public void SaveTodo_ClearTimeThenDate_PreservesDateOnlyAndUndatedSemantics()
    {
        var todo = new TodoItem { Title = "可清除时间", DueDate = new DateOnly(2026, 10, 9), DueTime = new TimeOnly(0, 0) };
        _store.SaveTodo(todo);
        _store.SaveTodo(todo with { DueTime = null });
        TodoItem dateOnly = Assert.Single(_store.LoadTodos());
        Assert.Equal(todo.DueDate, dateOnly.DueDate);
        Assert.Null(dateOnly.DueTime);
        Assert.Equal(DBNull.Value, ReadScalar(_store.DatabasePath, "SELECT DueTime FROM Todos;"));

        _store.SaveTodo(dateOnly with { DueDate = null });
        TodoItem undated = Assert.Single(_store.LoadTodos());
        Assert.Null(undated.DueDate);
        Assert.Null(undated.DueTime);
    }

    [Fact]
    public void SaveTodo_TimeWithoutDate_RejectsBeforeUpdatingOrCancellingReminder()
    {
        var todo = new TodoItem { Title = "原待办", DueDate = new DateOnly(2026, 10, 9), DueTime = new TimeOnly(9, 30) };
        _store.SaveTodo(todo);
        _store.SaveReminder(new Reminder { Title = "原提醒", TodoId = todo.Id });
        TodoItem original = Assert.Single(_store.LoadTodos());
        int changes = 0;
        _store.Changed += () => changes++;

        ArgumentException exception = Assert.Throws<ArgumentException>(() => _store.SaveTodo(original with { DueDate = null, IsCompleted = true }));

        Assert.Contains("先选择截止日期", exception.Message);
        Assert.Equal(original, Assert.Single(_store.LoadTodos()));
        Assert.True(Assert.Single(_store.LoadReminders()).IsEnabled);
        Assert.Equal(0, changes);
    }

    [Fact]
    public void SaveTodo_FractionalSeconds_RejectsInsteadOfSilentlyTruncatingTime()
    {
        var todo = new TodoItem { Title = "不丢失精度", DueDate = new DateOnly(2026, 10, 9), DueTime = new TimeOnly(9, 30, 0, 1) };

        Assert.Throws<ArgumentException>(() => _store.SaveTodo(todo));

        Assert.Empty(_store.LoadTodos());
    }

    [Fact]
    public void Initialize_VersionOne_BacksUpBeforeUpgradeAndPreservesExistingData()
    {
        string directory = Path.Combine(_testDirectory, "legacy");
        string path = Path.Combine(directory, "tuantuan.db");
        CreateLegacyDatabase(path);
        var store = new DataStore(directory);

        store.Initialize();

        Assert.Equal(5L, ReadScalar(path, "PRAGMA user_version;"));
        TodoItem dated = Assert.Single(store.LoadTodos(), todo => todo.Id == "legacy-todo");
        Assert.Equal(new DateOnly(2026, 10, 9), dated.DueDate);
        Assert.Null(dated.DueTime);
        TodoItem undated = Assert.Single(store.LoadTodos(), todo => todo.Id == "undated-todo");
        Assert.Null(undated.DueDate);
        Assert.Null(undated.DueTime);
        Assert.Equal("旧备忘正文", Assert.Single(store.LoadNotes()).Body);
        Assert.Equal(dated.Id, Assert.Single(store.LoadReminders()).TodoId);
        Assert.Equal("旧设置", store.GetSetting("legacy", ""));
        string backup = Assert.Single(Directory.GetFiles(Path.Combine(directory, "backups"), "before-migration-*.db"));
        Assert.Equal(1L, ReadScalar(backup, "PRAGMA user_version;"));
        Assert.Equal(0L, ReadScalar(backup, "SELECT COUNT(*) FROM pragma_table_info('Todos') WHERE name='DueTime';"));
        Assert.Equal(2L, ReadScalar(backup, "SELECT COUNT(*) FROM Todos;"));

        store.SaveTodo(dated with { DueTime = new TimeOnly(0, 0) });
        store.Initialize();
        Assert.Equal(new TimeOnly(0, 0), Assert.Single(store.LoadTodos(), todo => todo.Id == dated.Id).DueTime);
        Assert.Single(Directory.GetFiles(Path.Combine(directory, "backups"), "before-migration-*.db"));
    }

    [Fact]
    public void RestoreBackup_VersionOne_UpgradesCopyAndPreservesSourceAndCurrentBackup()
    {
        var currentTodo = new TodoItem { Title = "恢复前的待办", DueDate = new DateOnly(2026, 10, 10), DueTime = new TimeOnly(13, 14, 15) };
        _store.SaveTodo(currentTodo);
        string sourcePath = Path.Combine(_testDirectory, "old-backup.db");
        CreateLegacyDatabase(sourcePath);
        byte[] sourceByteArray = File.ReadAllBytes(sourcePath);

        string currentBackup = _store.RestoreBackup(sourcePath);

        Assert.Equal(5L, ReadScalar(_store.DatabasePath, "PRAGMA user_version;"));
        Assert.All(_store.LoadTodos(), todo => Assert.Null(todo.DueTime));
        Assert.Equal("旧备忘正文", Assert.Single(_store.LoadNotes()).Body);
        Assert.Equal("legacy-todo", Assert.Single(_store.LoadReminders()).TodoId);
        Assert.Equal(sourceByteArray, File.ReadAllBytes(sourcePath));
        Assert.Equal(1L, ReadScalar(sourcePath, "PRAGMA user_version;"));
        Assert.Equal("13:14:15", ReadScalar(currentBackup, "SELECT DueTime FROM Todos;"));
        Assert.Empty(Directory.GetFiles(_testDirectory, ".restore-*.db"));

        _store.RestoreBackup(currentBackup);
        TodoItem restoredCurrent = Assert.Single(_store.LoadTodos());
        Assert.Equal(currentTodo.Id, restoredCurrent.Id);
        Assert.Equal(currentTodo.DueTime, restoredCurrent.DueTime);
    }

    [Fact]
    public void RestoreBackup_LegacyUpgradeFails_LeavesCurrentAndSourceFilesUnchanged()
    {
        _store.SaveTodo(new TodoItem { Title = "必须保留", DueDate = new DateOnly(2026, 10, 9), DueTime = new TimeOnly(0, 0) });
        string sourcePath = Path.Combine(_testDirectory, "conflicting-old-backup.db");
        CreateLegacyDatabase(sourcePath);
        ExecuteSql(sourcePath, "ALTER TABLE Todos ADD COLUMN DueTime TEXT;");
        byte[] sourceByteArray = File.ReadAllBytes(sourcePath);
        byte[] currentByteArray = File.ReadAllBytes(_store.DatabasePath);

        Assert.Throws<SqliteException>(() => _store.RestoreBackup(sourcePath));

        Assert.Equal(sourceByteArray, File.ReadAllBytes(sourcePath));
        Assert.Equal(currentByteArray, File.ReadAllBytes(_store.DatabasePath));
        Assert.Equal(new TimeOnly(0, 0), Assert.Single(_store.LoadTodos()).DueTime);
        Assert.Empty(Directory.GetFiles(_testDirectory, ".restore-*.db"));
        Assert.Empty(Directory.GetFiles(Path.Combine(_testDirectory, "backups"), "before-restore-*.db"));
    }

    [Fact]
    public void Initialize_FutureVersion_RejectsWithoutChangingOriginalFile()
    {
        string directory = Path.Combine(_testDirectory, "future");
        string path = Path.Combine(directory, "tuantuan.db");
        CreateLegacyDatabase(path);
        ExecuteSql(path, "PRAGMA user_version=999;");
        byte[] originalByteArray = File.ReadAllBytes(path);

        Assert.Throws<InvalidDataException>(() => new DataStore(directory).Initialize());

        Assert.Equal(originalByteArray, File.ReadAllBytes(path));
        Assert.Equal(999L, ReadScalar(path, "PRAGMA user_version;"));
        Assert.Empty(Directory.GetFiles(Path.Combine(directory, "backups")));
    }

    private static void CreateLegacyDatabase(string path)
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
            INSERT INTO Notes VALUES('legacy-note','旧备忘','旧备忘正文',1,0,1760000000000);
            INSERT INTO Todos VALUES('legacy-todo','旧日期待办','旧详情','2026-10-09',2,0,1760000000000);
            INSERT INTO Todos VALUES('undated-todo','旧无日期待办','保留空日期',NULL,0,0,1760000000000);
            INSERT INTO Reminders VALUES('legacy-reminder','旧关联提醒','legacy-todo',0,2000000000000,'09:30:00','UTC',127,1,1,2000000000000);
            INSERT INTO Settings VALUES('legacy','"旧设置"');
            PRAGMA application_id=1414873422;
            PRAGMA user_version=1;
            """);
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
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
        connection.Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }

    public void Dispose()
    {
        if (Directory.Exists(_testDirectory) && Path.GetFileName(_testDirectory).StartsWith("Tuantuan.TodoTime.Tests-", StringComparison.Ordinal))
            Directory.Delete(_testDirectory, true);
    }
}
