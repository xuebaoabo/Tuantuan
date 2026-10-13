using System.Reflection;
using Microsoft.Data.Sqlite;
using Tuantuan.Data;
using Xunit;

namespace Tuantuan.Tests;

/// <summary>隔离验证多级分组、父表重建、整棵子树删除和备份恢复；不访问真实数据。</summary>
public sealed class ContentGroupHierarchyStoreTests : IDisposable
{
    private readonly string _testDirectory = Directory.CreateTempSubdirectory("Tuantuan.GroupHierarchy.Tests-").FullName;
    private readonly DataStore _store;

    public ContentGroupHierarchyStoreTests()
    {
        _store = new DataStore(_testDirectory);
        _store.Initialize();
    }

    [Fact]
    public void CreateAndRenameGroups_DifferentParents_AllowSameNameButRejectSiblingDuplicates()
    {
        ContentGroup firstParent = _store.CreateGroup(ContentGroupKind.Notes, "项目一");
        ContentGroup secondParent = _store.CreateGroup(ContentGroupKind.Notes, "项目二");
        ContentGroup first = _store.CreateGroup(ContentGroupKind.Notes, "计划", firstParent.Id);
        ContentGroup second = _store.CreateGroup(ContentGroupKind.Notes, "计划", secondParent.Id);
        ContentGroup grandchild = _store.CreateGroup(ContentGroupKind.Notes, "计划", first.Id);
        ContentGroup root = _store.CreateGroup(ContentGroupKind.Notes, "计划");
        ContentGroup another = _store.CreateGroup(ContentGroupKind.Notes, "其他", firstParent.Id);

        Assert.Throws<InvalidOperationException>(() => _store.CreateGroup(ContentGroupKind.Notes, "计划", firstParent.Id));
        Assert.Throws<InvalidOperationException>(() => _store.RenameGroup(another.Id, "计划"));
        _store.RenameGroup(second.Id, "其他");

        var reopened = new DataStore(_testDirectory);
        reopened.Initialize();
        Assert.Equal(firstParent.Id, Assert.Single(reopened.LoadGroups(ContentGroupKind.Notes), group => group.Id == first.Id).ParentId);
        Assert.Equal(first.Id, Assert.Single(reopened.LoadGroups(ContentGroupKind.Notes), group => group.Id == grandchild.Id).ParentId);
        Assert.Null(Assert.Single(reopened.LoadGroups(ContentGroupKind.Notes), group => group.Id == root.Id).ParentId);
    }

    [Fact]
    public void GroupHierarchy_InvalidParentAndCycles_RejectWithoutMutatingAnyGroup()
    {
        ContentGroup root = _store.CreateGroup(ContentGroupKind.Notes, "根");
        ContentGroup child = _store.CreateGroup(ContentGroupKind.Notes, "子", root.Id);
        ContentGroup leaf = _store.CreateGroup(ContentGroupKind.Notes, "孙", child.Id);
        ContentGroup otherKind = _store.CreateGroup(ContentGroupKind.Todos, "待办根");
        ContentGroup[] originalGroupArray = _store.LoadGroups(ContentGroupKind.Notes).ToArray();
        int changes = 0;
        _store.Changed += () => changes++;

        Assert.Throws<KeyNotFoundException>(() => _store.CreateGroup(ContentGroupKind.Notes, "孤立", "missing"));
        Assert.Throws<InvalidOperationException>(() => _store.CreateGroup(ContentGroupKind.Notes, "跨类型", otherKind.Id));
        Assert.Throws<KeyNotFoundException>(() => _store.MoveGroup(root.Id, "missing"));
        Assert.Throws<KeyNotFoundException>(() => _store.MoveGroup("missing", null));
        Assert.Throws<InvalidOperationException>(() => _store.MoveGroup(root.Id, root.Id));
        Assert.Throws<InvalidOperationException>(() => _store.MoveGroup(root.Id, leaf.Id));
        Assert.Throws<InvalidOperationException>(() => _store.MoveGroup(child.Id, leaf.Id));
        Assert.Throws<InvalidOperationException>(() => _store.MoveGroup(root.Id, otherKind.Id));

        Assert.Equal(originalGroupArray, _store.LoadGroups(ContentGroupKind.Notes));
        Assert.Equal(0, changes);
    }

    [Fact]
    public void MoveGroup_NewParentOrRoot_PreservesChildAndItemIdentitiesAndRejectsNameConflict()
    {
        ContentGroup firstParent = _store.CreateGroup(ContentGroupKind.Todos, "第一父组");
        ContentGroup secondParent = _store.CreateGroup(ContentGroupKind.Todos, "第二父组");
        ContentGroup child = _store.CreateGroup(ContentGroupKind.Todos, "工作", firstParent.Id);
        ContentGroup leaf = _store.CreateGroup(ContentGroupKind.Todos, "进行中内容", child.Id);
        ContentGroup conflict = _store.CreateGroup(ContentGroupKind.Todos, "WORK", secondParent.Id);
        ContentGroup moving = _store.CreateGroup(ContentGroupKind.Todos, "Work", firstParent.Id);
        _store.SaveTodo(new TodoItem { Title = "保留内容", GroupId = leaf.Id, IsInProgress = true });
        TodoItem originalTodo = Assert.Single(_store.LoadTodos());

        Assert.Throws<InvalidOperationException>(() => _store.MoveGroup(moving.Id, secondParent.Id));
        Assert.Equal(firstParent.Id, Assert.Single(_store.LoadGroups(ContentGroupKind.Todos), group => group.Id == moving.Id).ParentId);
        _store.MoveGroup(child.Id, secondParent.Id);
        _store.MoveGroup(child.Id, null);

        Assert.Null(Assert.Single(_store.LoadGroups(ContentGroupKind.Todos), group => group.Id == child.Id).ParentId);
        Assert.Equal(leaf, Assert.Single(_store.LoadGroups(ContentGroupKind.Todos), group => group.Id == leaf.Id));
        Assert.Equal(conflict, Assert.Single(_store.LoadGroups(ContentGroupKind.Todos), group => group.Id == conflict.Id));
        Assert.Equal(originalTodo, Assert.Single(_store.LoadTodos()));
    }

    [Fact]
    public void PartialUniqueIndexes_RejectDuplicateRootsAndSiblingsButAllowDifferentParents()
    {
        ContentGroup parent = _store.CreateGroup(ContentGroupKind.Notes, "父组");
        _store.CreateGroup(ContentGroupKind.Notes, "Work");
        _store.CreateGroup(ContentGroupKind.Notes, "Work", parent.Id);

        Assert.Throws<SqliteException>(() => ExecuteSql(_store.DatabasePath,
            "INSERT INTO ContentGroups(Id,Kind,Name,ParentId) VALUES('duplicate-root',0,'WORK',NULL);"));
        using SqliteConnection connection = OpenConnection(_store.DatabasePath);
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "INSERT INTO ContentGroups(Id,Kind,Name,ParentId) VALUES('duplicate-child',0,'WORK',@parent);";
        command.Parameters.AddWithValue("@parent", parent.Id);
        Assert.Throws<SqliteException>(() => command.ExecuteNonQuery());
        Assert.Equal(3, _store.LoadGroups(ContentGroupKind.Notes).Count);
    }

    [Theory]
    [InlineData(ContentGroupKind.Notes)]
    [InlineData(ContentGroupKind.Todos)]
    public void DeleteGroup_Subtree_UngroupsEveryDescendantItemWithoutChangingContentOrReminders(ContentGroupKind kind)
    {
        ContentGroup root = _store.CreateGroup(kind, "选中的根");
        ContentGroup child = _store.CreateGroup(kind, "子分组", root.Id);
        ContentGroup leaf = _store.CreateGroup(kind, "孙分组", child.Id);
        ContentGroup sibling = _store.CreateGroup(kind, "保留的根");
        ContentGroupKind otherKind = kind == ContentGroupKind.Notes ? ContentGroupKind.Todos : ContentGroupKind.Notes;
        ContentGroup other = _store.CreateGroup(otherKind, "另一类型保留");
        string[] descendantIdArray = [root.Id, child.Id, leaf.Id];
        if (kind == ContentGroupKind.Notes)
        {
            foreach (string groupId in descendantIdArray)
                _store.SaveNote(new Note { Title = "保留备忘", Body = "保留正文", GroupId = groupId, IsDeleted = groupId == leaf.Id });
            _store.SaveNote(new Note { Title = "相邻分组内容", GroupId = sibling.Id });
            _store.SaveTodo(new TodoItem { Title = "不动另一类型", GroupId = other.Id, IsInProgress = true });
        }
        else
        {
            _store.SaveTodo(new TodoItem { Title = "未开始", GroupId = root.Id });
            _store.SaveTodo(new TodoItem { Title = "进行中", GroupId = child.Id, IsInProgress = true });
            _store.SaveTodo(new TodoItem { Title = "已完成", GroupId = leaf.Id, IsCompleted = true });
            _store.SaveTodo(new TodoItem { Title = "相邻分组内容", GroupId = sibling.Id });
            _store.SaveNote(new Note { Title = "不动另一类型", GroupId = other.Id });
        }
        TodoItem progress = Assert.Single(_store.LoadTodos(), todo => todo.IsInProgress);
        DateTimeOffset now = DateTimeOffset.UtcNow;
        _store.SaveReminder(new Reminder { Title = "保留待确认", TodoId = progress.Id, DueUtc = now.AddMinutes(-1) });
        ReminderOccurrence pending = Assert.Single(_store.CheckDue(now));
        _store.SaveReminder(new Reminder { Title = "保留未来计划", TodoId = progress.Id, DueUtc = now.AddHours(1) });
        Note[] originalNoteArray = _store.LoadNotes(includeDeleted: true).ToArray();
        TodoItem[] originalTodoArray = _store.LoadTodos().ToArray();
        Reminder[] originalReminderArray = _store.LoadReminders().ToArray();

        _store.DeleteGroup(root.Id);

        Assert.Equal(sibling, Assert.Single(_store.LoadGroups(kind)));
        Assert.Equal(other, Assert.Single(_store.LoadGroups(otherKind)));
        Assert.Equal(originalNoteArray.Select(note => note.GroupId is string groupId && descendantIdArray.Contains(groupId) ? note with { GroupId = null } : note),
            _store.LoadNotes(includeDeleted: true));
        Assert.Equal(originalTodoArray.Select(todo => todo.GroupId is string groupId && descendantIdArray.Contains(groupId) ? todo with { GroupId = null } : todo), _store.LoadTodos());
        Assert.Equal(originalReminderArray, _store.LoadReminders());
        Assert.Equal(pending, Assert.Single(_store.LoadPendingOccurrences()));
    }

    [Fact]
    public void DeleteGroup_DeepDescendantUpdateFails_RollsBackEntireSubtreeAndMemberships()
    {
        ContentGroup root = _store.CreateGroup(ContentGroupKind.Notes, "根");
        ContentGroup child = _store.CreateGroup(ContentGroupKind.Notes, "子", root.Id);
        ContentGroup leaf = _store.CreateGroup(ContentGroupKind.Notes, "孙", child.Id);
        _store.SaveNote(new Note { Id = "root-note", Title = "根内容", GroupId = root.Id });
        _store.SaveNote(new Note { Id = "blocked-note", Title = "深层内容", GroupId = leaf.Id });
        Note[] originalNoteArray = _store.LoadNotes().ToArray();
        ContentGroup[] originalGroupArray = _store.LoadGroups(ContentGroupKind.Notes).ToArray();
        ExecuteSql(_store.DatabasePath,
            "CREATE TRIGGER reject_deep_ungroup BEFORE UPDATE OF GroupId ON Notes WHEN OLD.Id='blocked-note' BEGIN SELECT RAISE(ABORT,'isolated deep update failure'); END;");
        int changes = 0;
        _store.Changed += () => changes++;

        Assert.Throws<SqliteException>(() => _store.DeleteGroup(root.Id));

        Assert.Equal(originalGroupArray, _store.LoadGroups(ContentGroupKind.Notes));
        Assert.Equal(originalNoteArray, _store.LoadNotes());
        Assert.Equal(0, changes);
    }

    [Fact]
    public void Initialize_NonEmptyVersionFour_PreservesEveryGroupMembershipAndOriginalBackup()
    {
        string directory = Path.Combine(_testDirectory, "version-four");
        string path = Path.Combine(directory, "tuantuan.db");
        CreateVersionFourDatabase(path);
        var store = new DataStore(directory);
        Note[] originalNoteArray = store.LoadNotes().ToArray();
        TodoItem[] originalTodoArray = store.LoadTodos().ToArray();
        Reminder[] originalReminderArray = store.LoadReminders().ToArray();
        ReminderOccurrence[] originalOccurrenceArray = store.LoadPendingOccurrences().ToArray();

        store.Initialize();
        store.Initialize();

        Assert.Equal(5L, ReadScalar(path, "PRAGMA user_version;"));
        Assert.Equal(originalNoteArray, store.LoadNotes());
        Assert.Equal(originalTodoArray, store.LoadTodos());
        Assert.Equal(originalReminderArray, store.LoadReminders());
        Assert.Equal(originalOccurrenceArray, store.LoadPendingOccurrences());
        Assert.Null(Assert.Single(store.LoadGroups(ContentGroupKind.Notes)).ParentId);
        Assert.Null(Assert.Single(store.LoadGroups(ContentGroupKind.Todos)).ParentId);
        Assert.Equal("notes-group", Assert.Single(store.LoadNotes()).GroupId);
        Assert.All(store.LoadTodos(), todo => Assert.Equal("todos-group", todo.GroupId));
        Assert.Equal(0L, ReadScalar(path, "SELECT COUNT(*) FROM pragma_foreign_key_check;"));
        string backup = Assert.Single(Directory.GetFiles(Path.Combine(directory, "backups"), "before-migration-*.db"));
        Assert.Equal(4L, ReadScalar(backup, "PRAGMA user_version;"));
        Assert.Equal("notes-group", ReadScalar(backup, "SELECT GroupId FROM Notes;"));
        Assert.Equal(0L, ReadScalar(backup, "SELECT COUNT(*) FROM pragma_table_info('ContentGroups') WHERE name='ParentId';"));
        Assert.Throws<SqliteException>(() => ExecuteSql(path,
            "INSERT INTO ContentGroups(Id,Kind,Name,ParentId) VALUES('invalid-parent',0,'错误父组','missing');"));
    }

    [Fact]
    public void UpgradeDatabase_FailureAfterParentTableRebuild_RollsBackMembershipsAndRestoresForeignKeys()
    {
        string directory = Path.Combine(_testDirectory, "failed-rebuild");
        string path = Path.Combine(directory, "tuantuan.db");
        CreateVersionFourDatabase(path);
        // 在重建父表后创建新索引时制造冲突，覆盖最易误清空内容 GroupId 的失败位置。
        ExecuteSql(path, "CREATE INDEX IX_ContentGroups_RootName ON Notes(Title);");
        byte[] originalByteArray = File.ReadAllBytes(path);
        var database = new DatabaseFile(directory);
        using (SqliteConnection connection = OpenConnection(path))
        {
            MethodInfo migration = typeof(DatabaseFile).GetMethod("UpgradeDatabase", BindingFlags.Instance | BindingFlags.NonPublic)!;

            TargetInvocationException exception = Assert.Throws<TargetInvocationException>(() => migration.Invoke(database, [connection]));

            Assert.IsType<SqliteException>(exception.InnerException);
            using SqliteCommand foreignKeys = connection.CreateCommand();
            foreignKeys.CommandText = "PRAGMA foreign_keys;";
            Assert.Equal(1L, foreignKeys.ExecuteScalar());
        }
        // 先在原迁移连接上验证约束恢复，再释放 SQLite 文件句柄后比较完整回滚内容。
        Assert.Equal(originalByteArray, File.ReadAllBytes(path));
        Assert.Equal(4L, ReadScalar(path, "PRAGMA user_version;"));
        Assert.Equal("notes-group", ReadScalar(path, "SELECT GroupId FROM Notes;"));
        Assert.Equal(2L, ReadScalar(path, "SELECT COUNT(*) FROM Todos WHERE GroupId='todos-group';"));
        Assert.Equal(0L, ReadScalar(path, "SELECT COUNT(*) FROM pragma_table_info('ContentGroups') WHERE name='ParentId';"));
        Assert.Equal(0L, ReadScalar(path, "SELECT COUNT(*) FROM sqlite_master WHERE name='ContentGroups_HierarchyMigration';"));
        Assert.Single(Directory.GetFiles(Path.Combine(directory, "backups"), "before-migration-*.db"));
    }

    [Fact]
    public void RestoreBackup_VersionFour_UpgradesReadonlySourceAndKeepsCurrentHierarchyRecoverable()
    {
        ContentGroup root = _store.CreateGroup(ContentGroupKind.Todos, "当前根");
        ContentGroup child = _store.CreateGroup(ContentGroupKind.Todos, "当前子组", root.Id);
        _store.SaveTodo(new TodoItem { Title = "当前深层待办", GroupId = child.Id, IsInProgress = true });
        TodoItem originalTodo = Assert.Single(_store.LoadTodos());
        string sourcePath = Path.Combine(_testDirectory, "v4-backup.db");
        CreateVersionFourDatabase(sourcePath);
        byte[] sourceByteArray = File.ReadAllBytes(sourcePath);

        string currentBackup = _store.RestoreBackup(sourcePath);

        Assert.Equal(sourceByteArray, File.ReadAllBytes(sourcePath));
        Assert.Equal(4L, ReadScalar(sourcePath, "PRAGMA user_version;"));
        Assert.Equal(5L, ReadScalar(_store.DatabasePath, "PRAGMA user_version;"));
        Assert.Equal("notes-group", Assert.Single(_store.LoadNotes()).GroupId);
        Assert.All(_store.LoadTodos(), todo => Assert.Equal("todos-group", todo.GroupId));
        Assert.Empty(Directory.GetFiles(_testDirectory, ".restore-*.db"));

        _store.RestoreBackup(currentBackup);

        Assert.Equal(originalTodo, Assert.Single(_store.LoadTodos()));
        Assert.Equal(child, Assert.Single(_store.LoadGroups(ContentGroupKind.Todos), group => group.Id == child.Id));
    }

    [Fact]
    public void RestoreBackup_RebuildFails_LeavesSourceAndCurrentHierarchyByteForByteUnchanged()
    {
        ContentGroup root = _store.CreateGroup(ContentGroupKind.Notes, "当前根");
        ContentGroup child = _store.CreateGroup(ContentGroupKind.Notes, "当前子组", root.Id);
        _store.SaveNote(new Note { Title = "当前深层备忘", GroupId = child.Id });
        string sourcePath = Path.Combine(_testDirectory, "failed-v4-backup.db");
        CreateVersionFourDatabase(sourcePath);
        ExecuteSql(sourcePath, "CREATE INDEX IX_ContentGroups_RootName ON Notes(Title);");
        byte[] sourceByteArray = File.ReadAllBytes(sourcePath);
        byte[] currentByteArray = File.ReadAllBytes(_store.DatabasePath);

        Assert.Throws<SqliteException>(() => _store.RestoreBackup(sourcePath));

        Assert.Equal(sourceByteArray, File.ReadAllBytes(sourcePath));
        Assert.Equal(currentByteArray, File.ReadAllBytes(_store.DatabasePath));
        Assert.Equal(child.Id, Assert.Single(_store.LoadNotes()).GroupId);
        Assert.Equal(root.Id, Assert.Single(_store.LoadGroups(ContentGroupKind.Notes), group => group.Id == child.Id).ParentId);
        Assert.Empty(Directory.GetFiles(_testDirectory, ".restore-*.db"));
        Assert.Empty(Directory.GetFiles(Path.Combine(_testDirectory, "backups"), "before-restore-*.db"));
    }

    private static void CreateVersionFourDatabase(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        ExecuteSql(path, """
            CREATE TABLE ContentGroups(Id TEXT PRIMARY KEY,Kind INTEGER NOT NULL,Name TEXT NOT NULL,UNIQUE(Kind,Name COLLATE NOCASE));
            CREATE TABLE Notes(Id TEXT PRIMARY KEY,Title TEXT NOT NULL,Body TEXT NOT NULL,IsPinned INTEGER NOT NULL,IsDeleted INTEGER NOT NULL,GroupId TEXT REFERENCES ContentGroups(Id) ON DELETE SET NULL,UpdatedUtc INTEGER NOT NULL);
            CREATE TABLE Todos(Id TEXT PRIMARY KEY,Title TEXT NOT NULL,Details TEXT NOT NULL,DueDate TEXT,DueTime TEXT,Priority INTEGER NOT NULL,IsCompleted INTEGER NOT NULL,IsInProgress INTEGER NOT NULL DEFAULT 0,GroupId TEXT REFERENCES ContentGroups(Id) ON DELETE SET NULL,UpdatedUtc INTEGER NOT NULL);
            CREATE TABLE Reminders(Id TEXT PRIMARY KEY,Title TEXT NOT NULL,TodoId TEXT REFERENCES Todos(Id) ON DELETE SET NULL,Repeat INTEGER NOT NULL,DueUtc INTEGER NOT NULL,LocalTime TEXT NOT NULL,TimeZoneId TEXT NOT NULL,WeekdaysMask INTEGER NOT NULL,IsEnabled INTEGER NOT NULL,PlanVersion INTEGER NOT NULL,NextDueUtc INTEGER);
            CREATE TABLE ReminderOccurrences(Id TEXT PRIMARY KEY,ReminderId TEXT NOT NULL REFERENCES Reminders(Id) ON DELETE CASCADE,Title TEXT NOT NULL,PlanVersion INTEGER NOT NULL,ScheduledUtc INTEGER NOT NULL,DisplayedUtc INTEGER,AcknowledgedUtc INTEGER,SnoozedUntilUtc INTEGER,IsCancelled INTEGER NOT NULL DEFAULT 0,MissedCount INTEGER NOT NULL DEFAULT 1,UNIQUE(ReminderId,PlanVersion,ScheduledUtc));
            CREATE TABLE Settings(Key TEXT PRIMARY KEY,Value TEXT NOT NULL);
            INSERT INTO ContentGroups VALUES('notes-group',0,'旧备忘分组');
            INSERT INTO ContentGroups VALUES('todos-group',1,'旧待办分组');
            INSERT INTO Notes VALUES('note','旧备忘','原正文',1,0,'notes-group',1760000000000);
            INSERT INTO Todos VALUES('active','旧进行中','原详情','2036-01-02','09:30:45',1,0,1,'todos-group',1760000000000);
            INSERT INTO Todos VALUES('completed','旧已完成','原完成状态',NULL,NULL,0,1,0,'todos-group',1760000000000);
            INSERT INTO Reminders VALUES('reminder','原提醒','active',0,2080000000000,'09:30:00','UTC',127,1,1,2080000000000);
            INSERT INTO ReminderOccurrences VALUES('occurrence','reminder','原待确认',1,1760000000000,NULL,NULL,NULL,0,1);
            PRAGMA application_id=1414873422;
            PRAGMA user_version=4;
            """);
    }

    private static SqliteConnection OpenConnection(string path)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false, ForeignKeys = true }.ToString());
        connection.Open();
        return connection;
    }

    private static void ExecuteSql(string path, string sql)
    {
        using SqliteConnection connection = OpenConnection(path);
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static object? ReadScalar(string path, string sql)
    {
        using SqliteConnection connection = OpenConnection(path);
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }

    public void Dispose()
    {
        string absoluteDirectory = Path.GetFullPath(_testDirectory);
        string tempRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath())) + Path.DirectorySeparatorChar;
        if (!absoluteDirectory.StartsWith(tempRoot, StringComparison.OrdinalIgnoreCase)
            || !Path.GetFileName(absoluteDirectory).StartsWith("Tuantuan.GroupHierarchy.Tests-", StringComparison.Ordinal))
            throw new InvalidOperationException("隔离数据库不在预期临时目录内，未执行清理。");
        Directory.Delete(absoluteDirectory, true);
    }
}
