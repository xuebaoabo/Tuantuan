using Microsoft.Data.Sqlite;

namespace Tuantuan.Data;

/// <summary>管理库文件和事务化建库；未知格式与未来版本始终保留原文件。</summary>
internal sealed class DatabaseFile(string dataDirectory)
{
    private const int SchemaVersion = 6;
    private const int ApplicationId = 0x5455414E;
    private const string FileSchemaSql = """
        CREATE TABLE FileLocations(Id TEXT PRIMARY KEY,Path TEXT NOT NULL,PathKey TEXT NOT NULL UNIQUE,Payload TEXT NOT NULL);
        CREATE TABLE ManagedFiles(Id TEXT PRIMARY KEY,Path TEXT NOT NULL,PathKey TEXT NOT NULL UNIQUE,Name TEXT NOT NULL,Extension TEXT NOT NULL,Size INTEGER NOT NULL,ModifiedUtc INTEGER NOT NULL,AddedUtc INTEGER NOT NULL,LastOpenedUtc INTEGER,Inbox INTEGER NOT NULL,Starred INTEGER NOT NULL DEFAULT 0,Missing INTEGER NOT NULL DEFAULT 0,IsManaged INTEGER NOT NULL DEFAULT 1,IntakeKind INTEGER NOT NULL,LocationId TEXT REFERENCES FileLocations(Id) ON DELETE SET NULL,Note TEXT NOT NULL DEFAULT '',ContentReadGranted INTEGER NOT NULL DEFAULT 0,ContentState INTEGER NOT NULL DEFAULT 0,ContentText TEXT NOT NULL DEFAULT '',ContentError TEXT NOT NULL DEFAULT '',ContentSize INTEGER,ContentModifiedUtc INTEGER);
        CREATE TABLE FileCollections(Id TEXT PRIMARY KEY,Name TEXT NOT NULL COLLATE NOCASE UNIQUE);
        CREATE TABLE FileCollectionMembers(FileId TEXT NOT NULL REFERENCES ManagedFiles(Id) ON DELETE CASCADE,CollectionId TEXT NOT NULL REFERENCES FileCollections(Id) ON DELETE CASCADE,PRIMARY KEY(FileId,CollectionId));
        CREATE TABLE FileTags(Id TEXT PRIMARY KEY,Name TEXT NOT NULL COLLATE NOCASE UNIQUE);
        CREATE TABLE FileTagMembers(FileId TEXT NOT NULL REFERENCES ManagedFiles(Id) ON DELETE CASCADE,TagId TEXT NOT NULL REFERENCES FileTags(Id) ON DELETE CASCADE,PRIMARY KEY(FileId,TagId));
        CREATE TABLE FileItemLinks(FileId TEXT NOT NULL REFERENCES ManagedFiles(Id) ON DELETE CASCADE,Kind INTEGER NOT NULL,TargetId TEXT NOT NULL,PRIMARY KEY(FileId,Kind,TargetId));
        CREATE TABLE FileRules(Id TEXT PRIMARY KEY,Priority INTEGER NOT NULL,Payload TEXT NOT NULL);
        CREATE TABLE FileOperations(Id TEXT PRIMARY KEY,UpdatedUtc INTEGER NOT NULL,Status INTEGER NOT NULL,SearchText TEXT NOT NULL,Payload TEXT NOT NULL);
        CREATE INDEX IX_ManagedFiles_List ON ManagedFiles(IsManaged,Inbox,AddedUtc DESC,Id);
        CREATE INDEX IX_ManagedFiles_Location ON ManagedFiles(LocationId,IsManaged);
        CREATE INDEX IX_FileCollectionMembers_Collection ON FileCollectionMembers(CollectionId,FileId);
        CREATE INDEX IX_FileTagMembers_Tag ON FileTagMembers(TagId,FileId);
        CREATE INDEX IX_FileItemLinks_Target ON FileItemLinks(Kind,TargetId,FileId);
        CREATE INDEX IX_FileOperations_Updated ON FileOperations(UpdatedUtc DESC,Id);
        PRAGMA user_version=6;
        """;
    private readonly object _fileLock = new();

    public string DataDirectory { get; } = Path.GetFullPath(dataDirectory);
    public string DatabasePath => Path.Combine(DataDirectory, "tuantuan.db");

    public void Initialize()
    {
        lock (_fileLock)
        {
            Directory.CreateDirectory(DataDirectory);
            Directory.CreateDirectory(Path.Combine(DataDirectory, "backups"));
            bool existed = File.Exists(DatabasePath);
            using SqliteConnection connection = OpenConnection(DatabasePath);
            long version = ReadInteger(connection, "PRAGMA user_version;");
            long applicationId = ReadInteger(connection, "PRAGMA application_id;");
            if (version != 0 || applicationId != 0)
            {
                ValidateDatabase(connection);
                if (version < SchemaVersion) UpgradeDatabase(connection);
                return;
            }

            if (ReadInteger(connection, "SELECT COUNT(*) FROM sqlite_master WHERE type='table';") != 0)
                throw new InvalidDataException("该数据库没有团团的版本标记。原文件已保留，未尝试重建。");

            // 已存在的空库也先备份，再通过同一事务创建当前版本结构。
            if (existed) BackupConnection(connection, NewBackupPath("before-migration"));
            using SqliteTransaction transaction = connection.BeginTransaction();
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                CREATE TABLE ContentGroups(Id TEXT PRIMARY KEY,Kind INTEGER NOT NULL,Name TEXT NOT NULL,ParentId TEXT REFERENCES ContentGroups(Id) ON DELETE CASCADE);
                CREATE UNIQUE INDEX IX_ContentGroups_RootName ON ContentGroups(Kind,Name COLLATE NOCASE) WHERE ParentId IS NULL;
                CREATE UNIQUE INDEX IX_ContentGroups_SiblingName ON ContentGroups(Kind,ParentId,Name COLLATE NOCASE) WHERE ParentId IS NOT NULL;
                CREATE TABLE Notes(Id TEXT PRIMARY KEY,Title TEXT NOT NULL,Body TEXT NOT NULL,IsPinned INTEGER NOT NULL,IsDeleted INTEGER NOT NULL,GroupId TEXT REFERENCES ContentGroups(Id) ON DELETE SET NULL,UpdatedUtc INTEGER NOT NULL);
                CREATE TABLE Todos(Id TEXT PRIMARY KEY,Title TEXT NOT NULL,Details TEXT NOT NULL,DueDate TEXT,DueTime TEXT,Priority INTEGER NOT NULL,IsCompleted INTEGER NOT NULL,IsInProgress INTEGER NOT NULL DEFAULT 0,GroupId TEXT REFERENCES ContentGroups(Id) ON DELETE SET NULL,UpdatedUtc INTEGER NOT NULL);
                CREATE TABLE Reminders(Id TEXT PRIMARY KEY,Title TEXT NOT NULL,TodoId TEXT REFERENCES Todos(Id) ON DELETE SET NULL,Repeat INTEGER NOT NULL,DueUtc INTEGER NOT NULL,LocalTime TEXT NOT NULL,TimeZoneId TEXT NOT NULL,WeekdaysMask INTEGER NOT NULL,IsEnabled INTEGER NOT NULL,PlanVersion INTEGER NOT NULL,NextDueUtc INTEGER);
                CREATE TABLE ReminderOccurrences(Id TEXT PRIMARY KEY,ReminderId TEXT NOT NULL REFERENCES Reminders(Id) ON DELETE CASCADE,Title TEXT NOT NULL,PlanVersion INTEGER NOT NULL,ScheduledUtc INTEGER NOT NULL,DisplayedUtc INTEGER,AcknowledgedUtc INTEGER,SnoozedUntilUtc INTEGER,IsCancelled INTEGER NOT NULL DEFAULT 0,MissedCount INTEGER NOT NULL DEFAULT 1,UNIQUE(ReminderId,PlanVersion,ScheduledUtc));
                CREATE TABLE Settings(Key TEXT PRIMARY KEY,Value TEXT NOT NULL);
                CREATE INDEX IX_Reminders_NextDue ON Reminders(IsEnabled,NextDueUtc);
                CREATE INDEX IX_Occurrences_Pending ON ReminderOccurrences(IsCancelled,AcknowledgedUtc,SnoozedUntilUtc);
                PRAGMA application_id=1414873422;
                PRAGMA user_version=5;
                """;
            command.ExecuteNonQuery();
            command.CommandText = FileSchemaSql;
            command.ExecuteNonQuery();
            transaction.Commit();
            ValidateDatabase(connection);
        }
    }

    public T Read<T>(Func<SqliteConnection, T> readDatabase)
    {
        lock (_fileLock)
        {
            using SqliteConnection connection = OpenConnection(DatabasePath, SqliteOpenMode.ReadWrite);
            return readDatabase(connection);
        }
    }

    public T Write<T>(Func<SqliteConnection, SqliteTransaction, T> updateDatabase)
    {
        lock (_fileLock)
        {
            using SqliteConnection connection = OpenConnection(DatabasePath, SqliteOpenMode.ReadWrite);
            using SqliteTransaction transaction = connection.BeginTransaction();
            T value = updateDatabase(connection, transaction);
            transaction.Commit();
            return value;
        }
    }

    public void CreateBackup(string path)
    {
        lock (_fileLock)
        {
            string backupPath = Path.GetFullPath(path);
            if (string.Equals(backupPath, DatabasePath, StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("备份位置不能是正在使用的数据库。", nameof(path));
            if (File.Exists(backupPath)) throw new IOException("备份目标已存在，请选择新文件名。");
            using SqliteConnection connection = OpenConnection(DatabasePath, SqliteOpenMode.ReadWrite);
            BackupConnection(connection, backupPath);
        }
    }

    public string RestoreBackup(string path)
    {
        lock (_fileLock)
        {
            string sourcePath = Path.GetFullPath(path);
            if (string.Equals(sourcePath, DatabasePath, StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("请选择独立备份文件。", nameof(path));
            using SqliteConnection source = OpenConnection(sourcePath, SqliteOpenMode.ReadOnly);
            // 延迟只读事务锁定验证的同一快照，避免验证后源文件变化再被恢复。
            using SqliteTransaction sourceTransaction = source.BeginTransaction(deferred: true);
            ValidateDatabase(source, transaction: sourceTransaction);
            string? upgradePath = ReadInteger(source, "PRAGMA user_version;", sourceTransaction) < SchemaVersion
                ? Path.Combine(DataDirectory, $".restore-{Guid.NewGuid():N}.db") : null;
            try
            {
                // 旧备份只读；先在副本中完成升级，失败时当前库仍保持原样。
                if (upgradePath is not null) BackupConnection(source, upgradePath);
                using SqliteConnection? upgraded = upgradePath is null ? null : OpenConnection(upgradePath, SqliteOpenMode.ReadWrite);
                if (upgraded is not null) UpgradeDatabase(upgraded);
                // BackupDatabase 将已验证的整个源库作为一致快照写入目标，避免半恢复状态。
                using SqliteConnection current = OpenConnection(DatabasePath, SqliteOpenMode.ReadWrite);
                string currentBackup = NewBackupPath("before-restore");
                BackupConnection(current, currentBackup);
                (upgraded ?? source).BackupDatabase(current);
                ValidateDatabase(current);
                sourceTransaction.Commit();
                return currentBackup;
            }
            finally
            {
                if (upgradePath is not null) File.Delete(upgradePath);
            }
        }
    }

    private void UpgradeDatabase(SqliteConnection connection)
    {
        long version = ReadInteger(connection, "PRAGMA user_version;");
        BackupConnection(connection, NewBackupPath("before-migration"));
        // SQLite 重建父表时必须在事务外暂停本连接的外键，否则 DROP 会把内容的 GroupId 清空。
        using (SqliteCommand foreignKeys = connection.CreateCommand())
        {
            foreignKeys.CommandText = "PRAGMA foreign_keys=OFF;";
            foreignKeys.ExecuteNonQuery();
        }
        try
        {
            if (ReadInteger(connection, "PRAGMA foreign_keys;") != 0)
                throw new InvalidOperationException("无法安全进入数据库迁移，原数据未修改。");
            using SqliteTransaction transaction = connection.BeginTransaction();
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            // 所有版本升级共享一次事务；任一步失败，前面新增的结构和版本号也一并回滚。
            if (version == 1)
            {
                command.CommandText = "ALTER TABLE Todos ADD COLUMN DueTime TEXT; PRAGMA user_version=2;";
                command.ExecuteNonQuery();
                version = 2;
            }
            if (version == 2)
            {
                command.CommandText = "ALTER TABLE Todos ADD COLUMN IsInProgress INTEGER NOT NULL DEFAULT 0; PRAGMA user_version=3;";
                command.ExecuteNonQuery();
                version = 3;
            }
            if (version == 3)
            {
                command.CommandText = """
                    CREATE TABLE ContentGroups(Id TEXT PRIMARY KEY,Kind INTEGER NOT NULL,Name TEXT NOT NULL,UNIQUE(Kind,Name COLLATE NOCASE));
                    ALTER TABLE Notes ADD COLUMN GroupId TEXT REFERENCES ContentGroups(Id) ON DELETE SET NULL;
                    ALTER TABLE Todos ADD COLUMN GroupId TEXT REFERENCES ContentGroups(Id) ON DELETE SET NULL;
                    PRAGMA user_version=4;
                    """;
                command.ExecuteNonQuery();
                version = 4;
            }
            if (version == 4)
            {
                command.CommandText = """
                    CREATE TABLE ContentGroups_HierarchyMigration(Id TEXT PRIMARY KEY,Kind INTEGER NOT NULL,Name TEXT NOT NULL,ParentId TEXT REFERENCES ContentGroups(Id) ON DELETE CASCADE);
                    INSERT INTO ContentGroups_HierarchyMigration(Id,Kind,Name,ParentId) SELECT Id,Kind,Name,NULL FROM ContentGroups;
                    DROP TABLE ContentGroups;
                    ALTER TABLE ContentGroups_HierarchyMigration RENAME TO ContentGroups;
                    CREATE UNIQUE INDEX IX_ContentGroups_RootName ON ContentGroups(Kind,Name COLLATE NOCASE) WHERE ParentId IS NULL;
                    CREATE UNIQUE INDEX IX_ContentGroups_SiblingName ON ContentGroups(Kind,ParentId,Name COLLATE NOCASE) WHERE ParentId IS NOT NULL;
                    PRAGMA user_version=5;
                    """;
                command.ExecuteNonQuery();
                version = 5;
            }
            if (version == 5)
            {
                command.CommandText = FileSchemaSql;
                command.ExecuteNonQuery();
            }
            // foreign_key_check 即使暂停约束仍会检查引用，必须在提交父表重建前确认所有内容归属有效。
            ValidateDatabase(connection, transaction: transaction);
            transaction.Commit();
        }
        finally
        {
            // try 内的事务已提交或释放回滚；此时再恢复约束，不能在活跃事务内设置此 PRAGMA。
            using SqliteCommand foreignKeys = connection.CreateCommand();
            foreignKeys.CommandText = "PRAGMA foreign_keys=ON;";
            foreignKeys.ExecuteNonQuery();
        }
    }

    private string NewBackupPath(string reason) => Path.Combine(DataDirectory, "backups", $"{reason}-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.db");

    private static SqliteConnection OpenConnection(string path, SqliteOpenMode mode = SqliteOpenMode.ReadWriteCreate)
    {
        SqliteConnection connection = new(new SqliteConnectionStringBuilder
        {
            DataSource = path, Mode = mode, Pooling = false, ForeignKeys = true, DefaultTimeout = 5
        }.ToString());
        try
        {
            connection.Open();
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    private static void BackupConnection(SqliteConnection source, string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        using (new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { }
        using SqliteConnection destination = OpenConnection(path);
        source.BackupDatabase(destination);
        ValidateDatabase(destination, allowEmpty: true);
    }

    private static long ReadInteger(SqliteConnection connection, string sql, SqliteTransaction? transaction = null)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        return Convert.ToInt64(command.ExecuteScalar());
    }

    private static void ValidateDatabase(SqliteConnection connection, bool allowEmpty = false, SqliteTransaction? transaction = null)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "PRAGMA integrity_check;";
        if (!string.Equals(command.ExecuteScalar()?.ToString(), "ok", StringComparison.Ordinal))
            throw new InvalidDataException("数据库完整性校验失败，原文件未被清空。");
        long version = ReadInteger(connection, "PRAGMA user_version;", transaction);
        long applicationId = ReadInteger(connection, "PRAGMA application_id;", transaction);
        if (allowEmpty && version == 0 && applicationId == 0) return;
        if (version is < 1 or > SchemaVersion || applicationId != ApplicationId)
            throw new InvalidDataException("数据库格式或版本不受当前团团支持，原文件已保留。");
        command.CommandText = "PRAGMA foreign_key_check;";
        using (SqliteDataReader reader = command.ExecuteReader())
        {
            if (reader.Read()) throw new InvalidDataException("数据库关联校验失败。");
        }
        // 验证表与关键列，避免只有伪造版本号的文件覆盖可用库。
        command.CommandText = "SELECT n.Id,n.Title,n.Body,n.IsPinned,n.IsDeleted,n.UpdatedUtc,t.Id,t.Title,t.Details,t.DueDate,t.Priority,t.IsCompleted,t.UpdatedUtc,r.Id,r.Title,r.TodoId,r.Repeat,r.DueUtc,r.LocalTime,r.TimeZoneId,r.WeekdaysMask,r.IsEnabled,r.PlanVersion,r.NextDueUtc,o.Id,o.ReminderId,o.Title,o.PlanVersion,o.ScheduledUtc,o.DisplayedUtc,o.AcknowledgedUtc,o.SnoozedUntilUtc,o.IsCancelled,o.MissedCount,s.Key,s.Value FROM Notes n,Todos t,Reminders r,ReminderOccurrences o,Settings s LIMIT 0;";
        command.ExecuteNonQuery();
        if (version >= 2)
        {
            command.CommandText = "SELECT DueTime FROM Todos LIMIT 0;";
            command.ExecuteNonQuery();
        }
        if (version >= 3)
        {
            command.CommandText = "SELECT IsInProgress FROM Todos LIMIT 0;";
            command.ExecuteNonQuery();
        }
        if (version >= 4)
        {
            command.CommandText = "SELECT g.Id,g.Kind,g.Name,n.GroupId,t.GroupId FROM ContentGroups g,Notes n,Todos t LIMIT 0;";
            command.ExecuteNonQuery();
        }
        if (version >= 5)
        {
            command.CommandText = "SELECT ParentId FROM ContentGroups LIMIT 0;";
            command.ExecuteNonQuery();
        }
        if (version >= 6)
        {
            command.CommandText = "SELECT f.Id,f.Path,f.PathKey,f.Name,f.Extension,f.Size,f.ModifiedUtc,f.AddedUtc,f.LastOpenedUtc,f.Inbox,f.Starred,f.Missing,f.IsManaged,f.IntakeKind,f.LocationId,f.Note,f.ContentReadGranted,f.ContentState,f.ContentText,f.ContentError,f.ContentSize,f.ContentModifiedUtc,c.Id,c.Name,cm.FileId,cm.CollectionId,t.Id,t.Name,tm.FileId,tm.TagId,l.FileId,l.Kind,l.TargetId,d.Id,d.Path,d.PathKey,d.Payload,r.Id,r.Priority,r.Payload,o.Id,o.UpdatedUtc,o.Status,o.SearchText,o.Payload FROM ManagedFiles f,FileCollections c,FileCollectionMembers cm,FileTags t,FileTagMembers tm,FileItemLinks l,FileLocations d,FileRules r,FileOperations o LIMIT 0;";
            command.ExecuteNonQuery();
        }
    }
}
