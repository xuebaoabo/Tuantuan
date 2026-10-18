using Microsoft.Data.Sqlite;
using Tuantuan.AI;
using Tuantuan.Data;
using Xunit;

namespace Tuantuan.Tests;

/// <summary>使用隔离数据库验证分组命名、移动、删除保留内容、迁移和备份恢复。</summary>
public sealed class ContentGroupStoreTests : IDisposable
{
    private readonly string _testDirectory = Directory.CreateTempSubdirectory("Tuantuan.ContentGroup.Tests-").FullName;
    private readonly DataStore _store;

    public ContentGroupStoreTests()
    {
        _store = new DataStore(_testDirectory);
        _store.Initialize();
    }

    [Fact]
    public void CreateGroup_IndependentKinds_TrimNamesAndKeepStableIdentitiesAfterRenameAndRestart()
    {
        ContentGroup notes = _store.CreateGroup(ContentGroupKind.Notes, "  工作  ");
        ContentGroup todos = _store.CreateGroup(ContentGroupKind.Todos, "工作");
        ContentGroup archive = _store.CreateGroup(ContentGroupKind.Notes, "Archive");
        Assert.Equal("工作", notes.Name);
        Assert.NotEqual(notes.Id, todos.Id);
        _store.RenameGroup(notes.Id, "  Project  ");
        _store.RenameGroup(notes.Id, "project");

        var reopened = new DataStore(_testDirectory);
        reopened.Initialize();

        Assert.Equal(new[] { archive, notes with { Name = "project" } }, reopened.LoadGroups(ContentGroupKind.Notes));
        Assert.Equal(todos, Assert.Single(reopened.LoadGroups(ContentGroupKind.Todos)));
        Assert.Equal(6L, ReadScalar(_store.DatabasePath, "PRAGMA user_version;"));
    }

    [Theory]
    [InlineData("Work", "wOrK")]
    [InlineData("Résumé", "RÉSUMÉ")]
    public void CreateOrRenameGroup_CaseInsensitiveDuplicate_RejectsWithoutNotifying(string name, string duplicate)
    {
        ContentGroup original = _store.CreateGroup(ContentGroupKind.Notes, name);
        ContentGroup second = _store.CreateGroup(ContentGroupKind.Notes, "另一组");
        int changes = 0;
        _store.Changed += () => changes++;

        Assert.Throws<InvalidOperationException>(() => _store.CreateGroup(ContentGroupKind.Notes, duplicate));
        Assert.Throws<InvalidOperationException>(() => _store.RenameGroup(second.Id, duplicate));

        Assert.Equal(original, Assert.Single(_store.LoadGroups(ContentGroupKind.Notes), group => group.Id == original.Id));
        Assert.Equal(second, Assert.Single(_store.LoadGroups(ContentGroupKind.Notes), group => group.Id == second.Id));
        Assert.Equal(0, changes);
        Assert.Equal(duplicate, _store.CreateGroup(ContentGroupKind.Todos, duplicate).Name);
    }

    [Fact]
    public void CreateGroup_InvalidNamesOrKinds_RejectsBeforeAnyWrite()
    {
        ContentGroup group = _store.CreateGroup(ContentGroupKind.Notes, "有效名称");
        int changes = 0;
        _store.Changed += () => changes++;
        foreach (string? name in new[] { null, "", "   ", "第一行\n第二行", "\t名称", "名称\0", new string('长', 41) })
        {
            Assert.Throws<ArgumentException>(() => _store.CreateGroup(ContentGroupKind.Notes, name!));
            Assert.Throws<ArgumentException>(() => _store.RenameGroup(group.Id, name!));
        }
        Assert.Throws<ArgumentOutOfRangeException>(() => _store.CreateGroup((ContentGroupKind)7, "无效类型"));
        Assert.Throws<ArgumentOutOfRangeException>(() => _store.LoadGroups((ContentGroupKind)7));
        Assert.Equal(group, Assert.Single(_store.LoadGroups(ContentGroupKind.Notes)));
        Assert.Equal(0, changes);
        Assert.Equal(40, _store.CreateGroup(ContentGroupKind.Notes, new string('长', 40)).Name.Length);
    }

    [Fact]
    public void CreateGroup_DatabaseUniqueConstraint_RejectsSameKindAsciiDuplicate()
    {
        _store.CreateGroup(ContentGroupKind.Notes, "Work");
        Assert.Throws<SqliteException>(() => ExecuteSql(_store.DatabasePath,
            "INSERT INTO ContentGroups(Id,Kind,Name) VALUES('raw-duplicate',0,'WORK');"));
        Assert.Single(_store.LoadGroups(ContentGroupKind.Notes));
    }

    [Fact]
    public void MoveItems_OnlyGroupChanges_PreserveContentStateDatesAndReminders()
    {
        ContentGroup notesGroup = _store.CreateGroup(ContentGroupKind.Notes, "备忘分组");
        ContentGroup todosGroup = _store.CreateGroup(ContentGroupKind.Todos, "待办分组");
        var note = new Note { Title = "长正文", Body = "第一行\n第二行", IsPinned = true };
        var todo = new TodoItem
        {
            Title = "进行中的待办", Details = "保留详情", IsInProgress = true, Priority = 2,
            DueDate = new DateOnly(2036, 2, 3), DueTime = new TimeOnly(9, 10, 11)
        };
        _store.SaveNote(note);
        _store.SaveTodo(todo);
        _store.SaveReminder(new Reminder { Title = "关联提醒", TodoId = todo.Id, DueUtc = DateTimeOffset.UtcNow.AddHours(1) });
        Note originalNote = Assert.Single(_store.LoadNotes());
        TodoItem originalTodo = Assert.Single(_store.LoadTodos());
        Reminder originalReminder = Assert.Single(_store.LoadReminders());

        _store.MoveNoteToGroup(note.Id, notesGroup.Id);
        _store.MoveTodoToGroup(todo.Id, todosGroup.Id);

        Assert.Equal(originalNote with { GroupId = notesGroup.Id }, Assert.Single(_store.LoadNotes()));
        Assert.Equal(originalTodo with { GroupId = todosGroup.Id }, Assert.Single(_store.LoadTodos()));
        Assert.Equal(originalReminder, Assert.Single(_store.LoadReminders()));
        _store.SetTodoStatus(todo.Id, TodoStatus.NotStarted);
        Assert.Equal(todosGroup.Id, Assert.Single(_store.LoadTodos()).GroupId);
        _store.MoveNoteToGroup(note.Id, null);
        _store.MoveTodoToGroup(todo.Id, null);
        Assert.Equal(originalNote, Assert.Single(_store.LoadNotes()));
        Assert.Null(Assert.Single(_store.LoadTodos()).GroupId);
        Assert.Equal(originalReminder, Assert.Single(_store.LoadReminders()));
    }

    [Fact]
    public void SaveItems_ValidGroup_PersistsMembershipAcrossRestart()
    {
        ContentGroup notesGroup = _store.CreateGroup(ContentGroupKind.Notes, "项目笔记");
        ContentGroup todosGroup = _store.CreateGroup(ContentGroupKind.Todos, "项目事项");
        _store.SaveNote(new Note { Title = "分组中的备忘", GroupId = notesGroup.Id });
        _store.SaveTodo(new TodoItem { Title = "分组中的待办", IsInProgress = true, GroupId = todosGroup.Id });

        var reopened = new DataStore(_testDirectory);
        reopened.Initialize();

        Assert.Equal(notesGroup.Id, Assert.Single(reopened.LoadNotes()).GroupId);
        Assert.Equal(todosGroup.Id, Assert.Single(reopened.LoadTodos()).GroupId);
        Assert.Equal(TodoStatus.InProgress, Assert.Single(reopened.LoadTodos()).Status);
    }

    [Fact]
    public void SaveOrMoveItems_WrongKindOrMissingGroup_LeavesDataAndReminderUnchanged()
    {
        ContentGroup notesGroup = _store.CreateGroup(ContentGroupKind.Notes, "备忘组");
        ContentGroup todosGroup = _store.CreateGroup(ContentGroupKind.Todos, "待办组");
        _store.SaveNote(new Note { Title = "保留备忘", Body = "完整正文" });
        _store.SaveTodo(new TodoItem { Title = "保留待办", IsInProgress = true });
        Note note = Assert.Single(_store.LoadNotes());
        TodoItem todo = Assert.Single(_store.LoadTodos());
        _store.SaveReminder(new Reminder { Title = "不能被取消", TodoId = todo.Id });
        Reminder reminder = Assert.Single(_store.LoadReminders());
        int changes = 0;
        _store.Changed += () => changes++;

        Assert.Throws<InvalidOperationException>(() => _store.SaveNote(note with { GroupId = todosGroup.Id, Body = "不能写入" }));
        Assert.Throws<InvalidOperationException>(() => _store.SaveTodo(todo with { GroupId = notesGroup.Id, IsCompleted = true }));
        Assert.Throws<InvalidOperationException>(() => _store.MoveNoteToGroup(note.Id, todosGroup.Id));
        Assert.Throws<InvalidOperationException>(() => _store.MoveTodoToGroup(todo.Id, notesGroup.Id));
        Assert.Throws<KeyNotFoundException>(() => _store.MoveNoteToGroup(note.Id, "missing"));
        Assert.Throws<KeyNotFoundException>(() => _store.MoveTodoToGroup(todo.Id, "missing"));
        Assert.Throws<KeyNotFoundException>(() => _store.SaveNote(new Note { Title = "不能新增", GroupId = "missing" }));
        Assert.Throws<KeyNotFoundException>(() => _store.SaveTodo(new TodoItem { Title = "不能新增", GroupId = "missing" }));

        Assert.Equal(note, Assert.Single(_store.LoadNotes()));
        Assert.Equal(todo, Assert.Single(_store.LoadTodos()));
        Assert.Equal(reminder, Assert.Single(_store.LoadReminders()));
        Assert.Equal(0, changes);
    }

    [Fact]
    public void GroupOperations_MissingItemsOrDeletedNote_RejectWithoutCreatingOrNotifying()
    {
        ContentGroup group = _store.CreateGroup(ContentGroupKind.Notes, "可用分组");
        var note = new Note { Title = "已删除备忘", IsDeleted = true };
        _store.SaveNote(note);
        Note original = Assert.Single(_store.LoadNotes(includeDeleted: true));
        int changes = 0;
        _store.Changed += () => changes++;

        Assert.Throws<KeyNotFoundException>(() => _store.MoveNoteToGroup(note.Id, group.Id));
        Assert.Throws<KeyNotFoundException>(() => _store.MoveNoteToGroup("missing", null));
        Assert.Throws<KeyNotFoundException>(() => _store.MoveTodoToGroup("missing", null));
        Assert.Throws<KeyNotFoundException>(() => _store.RenameGroup("missing", "新名称"));
        Assert.Throws<KeyNotFoundException>(() => _store.DeleteGroup("missing"));

        Assert.Equal(original, Assert.Single(_store.LoadNotes(includeDeleted: true)));
        Assert.Empty(_store.LoadTodos());
        Assert.Equal(0, changes);
    }

    [Fact]
    public void DeleteGroup_UngroupsAllItemsWithoutChangingContentCompletionOrReminders()
    {
        ContentGroup notesGroup = _store.CreateGroup(ContentGroupKind.Notes, "备忘组");
        ContentGroup todosGroup = _store.CreateGroup(ContentGroupKind.Todos, "待办组");
        _store.SaveNote(new Note { Title = "保留备忘", Body = "保留正文", IsPinned = true, GroupId = notesGroup.Id });
        _store.SaveNote(new Note { Title = "保留删除状态", IsDeleted = true, GroupId = notesGroup.Id });
        _store.SaveTodo(new TodoItem { Title = "保留进行中", IsInProgress = true, GroupId = todosGroup.Id });
        _store.SaveTodo(new TodoItem { Title = "保留完成", IsCompleted = true, GroupId = todosGroup.Id });
        TodoItem progressTodo = Assert.Single(_store.LoadTodos(), todo => todo.IsInProgress);
        DateTimeOffset now = DateTimeOffset.UtcNow;
        _store.SaveReminder(new Reminder { Title = "保留未确认提醒", TodoId = progressTodo.Id, DueUtc = now.AddMinutes(-1) });
        ReminderOccurrence pending = Assert.Single(_store.CheckDue(now));
        _store.SaveReminder(new Reminder { Title = "保留未来提醒", TodoId = progressTodo.Id, DueUtc = now.AddHours(1) });
        Note[] noteArray = _store.LoadNotes(includeDeleted: true).ToArray();
        TodoItem[] todoArray = _store.LoadTodos().ToArray();
        Reminder[] reminderArray = _store.LoadReminders().ToArray();

        _store.DeleteGroup(notesGroup.Id);
        _store.DeleteGroup(todosGroup.Id);

        Assert.Equal(noteArray.Select(note => note with { GroupId = null }), _store.LoadNotes(includeDeleted: true));
        Assert.Equal(todoArray.Select(todo => todo with { GroupId = null }), _store.LoadTodos());
        Assert.Equal(reminderArray, _store.LoadReminders());
        Assert.Equal(pending, Assert.Single(_store.LoadPendingOccurrences()));
        Assert.Empty(_store.LoadGroups(ContentGroupKind.Notes));
        Assert.Empty(_store.LoadGroups(ContentGroupKind.Todos));
    }

    [Theory]
    [InlineData(ContentGroupKind.Notes)]
    [InlineData(ContentGroupKind.Todos)]
    public void DeleteGroup_ForeignKeyUpdateFails_RollsBackGroupAndEveryMembership(ContentGroupKind kind)
    {
        ContentGroup group = _store.CreateGroup(kind, "事务测试");
        if (kind == ContentGroupKind.Notes)
        {
            _store.SaveNote(new Note { Id = "first", Title = "第一条", GroupId = group.Id });
            _store.SaveNote(new Note { Id = "blocked", Title = "第二条", GroupId = group.Id });
        }
        else
        {
            _store.SaveTodo(new TodoItem { Id = "first", Title = "第一条", IsInProgress = true, GroupId = group.Id });
            _store.SaveTodo(new TodoItem { Id = "blocked", Title = "第二条", IsCompleted = true, GroupId = group.Id });
        }
        Note[] noteArray = _store.LoadNotes().ToArray();
        TodoItem[] todoArray = _store.LoadTodos().ToArray();
        string table = kind == ContentGroupKind.Notes ? "Notes" : "Todos";
        ExecuteSql(_store.DatabasePath, $"CREATE TRIGGER reject_ungroup BEFORE UPDATE OF GroupId ON {table} WHEN OLD.Id='blocked' BEGIN SELECT RAISE(ABORT,'isolated membership failure'); END;");
        int changes = 0;
        _store.Changed += () => changes++;

        Assert.Throws<SqliteException>(() => _store.DeleteGroup(group.Id));

        Assert.Equal(group, Assert.Single(_store.LoadGroups(kind)));
        Assert.Equal(noteArray, _store.LoadNotes());
        Assert.Equal(todoArray, _store.LoadTodos());
        Assert.Equal(0, changes);
    }

    [Fact]
    public void CreateAiAction_DefaultMembership_IsUngroupedEvenWhenGroupsExist()
    {
        _store.CreateGroup(ContentGroupKind.Notes, "默认备忘组");
        _store.CreateGroup(ContentGroupKind.Todos, "默认待办组");
        _store.CreateAiAction(new AiActionProposal { Kind = AiActionKind.Note, Title = "AI 备忘" });
        _store.CreateAiAction(new AiActionProposal { Kind = AiActionKind.Todo, Title = "AI 待办" });
        Assert.Null(Assert.Single(_store.LoadNotes()).GroupId);
        Assert.Null(Assert.Single(_store.LoadTodos()).GroupId);
        Assert.Equal(TodoStatus.NotStarted, Assert.Single(_store.LoadTodos()).Status);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void Initialize_LegacySchema_UpgradesToCurrentWithNullGroupsAndOneOriginalBackup(int version)
    {
        string directory = Path.Combine(_testDirectory, "legacy-" + version);
        string path = Path.Combine(directory, "tuantuan.db");
        CreateLegacyDatabase(path, version);
        var store = new DataStore(directory);

        store.Initialize();
        store.Initialize();

        Assert.Equal(6L, ReadScalar(path, "PRAGMA user_version;"));
        Assert.Null(Assert.Single(store.LoadNotes()).GroupId);
        Assert.All(store.LoadTodos(), todo => Assert.Null(todo.GroupId));
        Assert.Equal(TodoStatus.Completed, Assert.Single(store.LoadTodos(), todo => todo.Id == "completed").Status);
        TodoItem active = Assert.Single(store.LoadTodos(), todo => todo.Id == "active");
        Assert.Equal(version == 3 ? TodoStatus.InProgress : TodoStatus.NotStarted, active.Status);
        TimeOnly? expectedTime = version >= 2 ? new TimeOnly(9, 30, 45) : null;
        Assert.Equal(expectedTime, active.DueTime);
        Assert.Empty(store.LoadGroups(ContentGroupKind.Notes));
        Assert.Empty(store.LoadGroups(ContentGroupKind.Todos));
        string backup = Assert.Single(Directory.GetFiles(Path.Combine(directory, "backups"), "before-migration-*.db"));
        Assert.Equal((long)version, ReadScalar(backup, "PRAGMA user_version;"));
        Assert.Equal(0L, ReadScalar(backup, "SELECT COUNT(*) FROM sqlite_master WHERE name='ContentGroups';"));
        Assert.Equal(0L, ReadScalar(backup, "SELECT COUNT(*) FROM pragma_table_info('Todos') WHERE name='GroupId';"));
        Assert.Equal(1L, ReadScalar(path, "SELECT COUNT(*) FROM pragma_foreign_key_list('Notes') WHERE [table]='ContentGroups' AND [from]='GroupId' AND on_delete='SET NULL';"));
        Assert.Equal(1L, ReadScalar(path, "SELECT COUNT(*) FROM pragma_foreign_key_list('Todos') WHERE [table]='ContentGroups' AND [from]='GroupId' AND on_delete='SET NULL';"));
    }

    [Fact]
    public void Initialize_GroupMigrationFails_RollsBackEarlierStatusAndTimeMigrations()
    {
        string directory = Path.Combine(_testDirectory, "conflicting-legacy");
        string path = Path.Combine(directory, "tuantuan.db");
        CreateLegacyDatabase(path, 1);
        ExecuteSql(path, "ALTER TABLE Todos ADD COLUMN GroupId TEXT;");
        byte[] originalByteArray = File.ReadAllBytes(path);

        Assert.Throws<SqliteException>(() => new DataStore(directory).Initialize());

        Assert.Equal(originalByteArray, File.ReadAllBytes(path));
        Assert.Equal(1L, ReadScalar(path, "PRAGMA user_version;"));
        Assert.Equal(0L, ReadScalar(path, "SELECT COUNT(*) FROM pragma_table_info('Todos') WHERE name IN ('DueTime','IsInProgress');"));
        Assert.Equal(0L, ReadScalar(path, "SELECT COUNT(*) FROM pragma_table_info('Notes') WHERE name='GroupId';"));
        Assert.Equal(0L, ReadScalar(path, "SELECT COUNT(*) FROM sqlite_master WHERE name='ContentGroups';"));
        Assert.Single(Directory.GetFiles(Path.Combine(directory, "backups"), "before-migration-*.db"));
    }

    [Fact]
    public void RestoreBackup_VersionThree_UpgradesCopyAndKeepsCurrentGroupsRecoverable()
    {
        ContentGroup group = _store.CreateGroup(ContentGroupKind.Todos, "恢复前分组");
        _store.SaveTodo(new TodoItem { Title = "恢复前进行中", IsInProgress = true, GroupId = group.Id });
        TodoItem originalTodo = Assert.Single(_store.LoadTodos());
        string sourcePath = Path.Combine(_testDirectory, "old-backup.db");
        CreateLegacyDatabase(sourcePath, 3);
        byte[] sourceByteArray = File.ReadAllBytes(sourcePath);

        string currentBackup = _store.RestoreBackup(sourcePath);

        Assert.Equal(sourceByteArray, File.ReadAllBytes(sourcePath));
        Assert.Equal(3L, ReadScalar(sourcePath, "PRAGMA user_version;"));
        Assert.Equal(6L, ReadScalar(_store.DatabasePath, "PRAGMA user_version;"));
        Assert.All(_store.LoadTodos(), todo => Assert.Null(todo.GroupId));
        Assert.Empty(_store.LoadGroups(ContentGroupKind.Todos));
        Assert.Equal(group.Id, ReadScalar(currentBackup, "SELECT GroupId FROM Todos;"));
        Assert.Empty(Directory.GetFiles(_testDirectory, ".restore-*.db"));

        _store.RestoreBackup(currentBackup);

        Assert.Equal(group, Assert.Single(_store.LoadGroups(ContentGroupKind.Todos)));
        Assert.Equal(originalTodo, Assert.Single(_store.LoadTodos()));
    }

    [Fact]
    public void RestoreBackup_GroupUpgradeFails_LeavesSourceAndCurrentMembershipUnchanged()
    {
        ContentGroup group = _store.CreateGroup(ContentGroupKind.Notes, "当前分组");
        _store.SaveNote(new Note { Title = "保留当前备忘", GroupId = group.Id });
        string sourcePath = Path.Combine(_testDirectory, "conflicting-backup.db");
        CreateLegacyDatabase(sourcePath, 3);
        ExecuteSql(sourcePath, "ALTER TABLE Todos ADD COLUMN GroupId TEXT;");
        byte[] sourceByteArray = File.ReadAllBytes(sourcePath);
        byte[] currentByteArray = File.ReadAllBytes(_store.DatabasePath);

        Assert.Throws<SqliteException>(() => _store.RestoreBackup(sourcePath));

        Assert.Equal(sourceByteArray, File.ReadAllBytes(sourcePath));
        Assert.Equal(currentByteArray, File.ReadAllBytes(_store.DatabasePath));
        Assert.Equal(group.Id, Assert.Single(_store.LoadNotes()).GroupId);
        Assert.Empty(Directory.GetFiles(_testDirectory, ".restore-*.db"));
        Assert.Empty(Directory.GetFiles(Path.Combine(_testDirectory, "backups"), "before-restore-*.db"));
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
            INSERT INTO Notes VALUES('legacy-note','旧备忘','旧正文',1,0,1760000000000);
            INSERT INTO Todos VALUES('active','旧待办','保留时间和状态','2036-01-02',1,0,1760000000000);
            INSERT INTO Todos VALUES('completed','旧已完成待办','保留完成标记',NULL,0,1,1760000000000);
            PRAGMA application_id=1414873422;
            PRAGMA user_version=1;
            """);
        if (version >= 2)
            ExecuteSql(path, "ALTER TABLE Todos ADD COLUMN DueTime TEXT; UPDATE Todos SET DueTime='09:30:45' WHERE Id='active'; PRAGMA user_version=2;");
        if (version >= 3)
            ExecuteSql(path, "ALTER TABLE Todos ADD COLUMN IsInProgress INTEGER NOT NULL DEFAULT 0; UPDATE Todos SET IsInProgress=1 WHERE Id='active'; PRAGMA user_version=3;");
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
            || !Path.GetFileName(absoluteDirectory).StartsWith("Tuantuan.ContentGroup.Tests-", StringComparison.Ordinal))
            throw new InvalidOperationException("隔离数据库不在预期临时目录内，未执行清理。");
        Directory.Delete(absoluteDirectory, true);
    }
}
