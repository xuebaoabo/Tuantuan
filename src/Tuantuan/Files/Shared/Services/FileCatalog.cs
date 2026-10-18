using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Tuantuan.Data;

namespace Tuantuan.Files;

/// <summary>文件管理的事务化数据边界；不移动、复制或删除磁盘原件。</summary>
internal sealed class FileCatalog
{
    private const string BoundedFileProjection = """
        f.Id,f.Path,f.Name,f.Extension,f.Size,f.ModifiedUtc,f.AddedUtc,f.LastOpenedUtc,f.Inbox,f.Starred,f.Missing,
        f.IsManaged,f.IntakeKind,f.LocationId,f.Note,f.ContentReadGranted,f.ContentState,
        substr(f.ContentText,1,1000) AS ContentText,f.ContentError,f.ContentSize,f.ContentModifiedUtc,
        length(f.ContentText)>1000 AS ContentIsPartial
        """;
    private const string PendingItemSql = """
        EXISTS(SELECT 1 FROM FileItemLinks p LEFT JOIN Todos todo ON p.Kind=1 AND todo.Id=p.TargetId
        LEFT JOIN Reminders reminder ON p.Kind=2 AND reminder.Id=p.TargetId WHERE p.FileId=f.Id AND
        ((p.Kind=1 AND todo.IsCompleted=0) OR (p.Kind=2 AND (reminder.IsEnabled=1 OR
        EXISTS(SELECT 1 FROM ReminderOccurrences ro WHERE ro.ReminderId=reminder.Id AND ro.IsCancelled=0 AND ro.AcknowledgedUtc IS NULL)))))
        """;
    private readonly DataStore _store;
    private readonly DatabaseFile _database;

    public FileCatalog(DataStore store)
    {
        _store = store;
        _database = store.Database;
    }

    /// <summary>与现有事项窗口共用提交通知；回调线程由调用方调度。</summary>
    public event Action? Changed { add => _store.Changed += value; remove => _store.Changed -= value; }
    public string DataDirectory => _store.DataDirectory;

    #region 文件身份与分页查询

    /// <summary>查询已管理文件；所有筛选在数据库内执行，关联按当前页批量读取。</summary>
    public IReadOnlyList<ManagedFile> LoadFiles(FileQuery? query = null)
    {
        query ??= new FileQuery();
        (string whereSql, (string, object?)[] parameters) = BuildFilter(query);
        string orderSql = BuildFileOrder(query);
        string projection = query.IncludeContent ? "f.*" : BoundedFileProjection;
        if (!query.IncludeContent && query.SearchContent && query.Search.Length > 0)
            projection = projection.Replace("substr(f.ContentText,1,1000)", "substr(f.ContentText,max(1,instr(lower(f.ContentText),lower(@search))-100),1000)", StringComparison.Ordinal);
        return _database.Read(connection => EnrichFiles(connection, null, Query(connection, null,
            $"SELECT {projection} FROM ManagedFiles f WHERE {whereSql} ORDER BY {orderSql} LIMIT @limit OFFSET @offset;",
            ReadFile, [.. parameters, ("@limit", Math.Clamp(query.Limit, 1, 2000)), ("@offset", Math.Max(0, query.Offset))])));
    }

    /// <summary>统计相同筛选范围；不受分页限制。</summary>
    public int CountFiles(FileQuery? query = null)
    {
        (string whereSql, (string, object?)[] parameters) = BuildFilter(query ?? new FileQuery());
        return _database.Read(connection => Convert.ToInt32(Scalar(connection, null,
            $"SELECT COUNT(*) FROM ManagedFiles f WHERE {whereSql};", parameters)));
    }

    /// <summary>返回文件在相同筛选和排序下的零基位置，不受分页限制；不在范围内返回 -1。</summary>
    public int FindFileOffset(FileQuery query, string fileId)
    {
        (string whereSql, (string, object?)[] parameters) = BuildFilter(query);
        string orderSql = BuildFileOrder(query);
        object? offset = _database.Read(connection => Scalar(connection, null, $"""
            SELECT Position FROM (
                SELECT f.Id,ROW_NUMBER() OVER(ORDER BY {orderSql})-1 AS Position
                FROM ManagedFiles f WHERE {whereSql}
            ) WHERE Id=@targetFile;
            """, [.. parameters, ("@targetFile", fileId)]));
        return offset is null or DBNull ? -1 : Convert.ToInt32(offset);
    }

    /// <summary>读取稳定身份，包括失联及取消管理的文件。</summary>
    public ManagedFile? FindFile(string id, bool includeContent = true) => _database.Read(connection =>
        EnrichFiles(connection, null, Query(connection, null,
            $"SELECT {(includeContent ? "f.*" : BoundedFileProjection)} FROM ManagedFiles f WHERE f.Id=@id;", ReadFile, ("@id", id))).SingleOrDefault());

    /// <summary>规范化绝对路径后按 Windows 路径大小写规则查找。</summary>
    public ManagedFile? FindByPath(string path)
    {
        string fullPath = NormalizePath(path);
        return _database.Read(connection => EnrichFiles(connection, null, Query(connection, null,
            "SELECT * FROM ManagedFiles WHERE PathKey=@path;", ReadFile, ("@path", fullPath.ToUpperInvariant()))).SingleOrDefault());
    }

    /// <summary>登记实际文件；重复收纳不覆盖分类与事项，目录扫描不会重新接管已取消管理的身份。</summary>
    public ManagedFile RegisterFile(string path, bool inbox = true, FileIntakeKind intakeKind = FileIntakeKind.Reference, string? locationId = null)
    {
        string fullPath = NormalizePath(path);
        var fileInfo = new FileInfo(fullPath);
        if (!fileInfo.Exists) throw new FileNotFoundException("文件不存在或不可访问。", fullPath);
        ManagedFile? unchanged = _database.Read(connection =>
        {
            ManagedFile? existing = Query(connection, null, "SELECT * FROM ManagedFiles WHERE PathKey=@path;", ReadFile,
                ("@path", fullPath.ToUpperInvariant())).SingleOrDefault();
            if (existing is null || existing.Size != fileInfo.Length || existing.ModifiedUtc.UtcTicks != fileInfo.LastWriteTimeUtc.Ticks
                || existing.Missing || (existing.LocationId is null && locationId is not null)
                || (!existing.IsManaged && intakeKind != FileIntakeKind.Location)) return null;
            return EnrichFiles(connection, null, [existing])[0];
        });
        if (unchanged is not null) return unchanged;
        string id = _database.Write((connection, transaction) =>
        {
            ManagedFile? existing = Query(connection, transaction, "SELECT * FROM ManagedFiles WHERE PathKey=@path;", ReadFile, ("@path", fullPath.ToUpperInvariant())).SingleOrDefault();
            if (existing is not null)
            {
                Execute(connection, transaction, """
                    UPDATE ManagedFiles SET Size=@size,ModifiedUtc=@modified,Missing=0,
                    ContentState=CASE WHEN Size<>@size OR ModifiedUtc<>@modified THEN @stale ELSE ContentState END,
                    ContentText=CASE WHEN Size<>@size OR ModifiedUtc<>@modified THEN '' ELSE ContentText END,
                    IsManaged=CASE WHEN @manual=1 THEN 1 ELSE IsManaged END,
                    LocationId=COALESCE(LocationId,@location) WHERE Id=@id;
                    """, ("@id", existing.Id), ("@size", fileInfo.Length), ("@modified", fileInfo.LastWriteTimeUtc.Ticks),
                    ("@stale", (int)FileContentState.Stale), ("@manual", intakeKind != FileIntakeKind.Location), ("@location", locationId));
                return existing.Id;
            }
            string newId = Guid.NewGuid().ToString("N");
            Execute(connection, transaction, """
                INSERT INTO ManagedFiles(Id,Path,PathKey,Name,Extension,Size,ModifiedUtc,AddedUtc,Inbox,IntakeKind,LocationId)
                VALUES(@id,@path,@pathKey,@name,@extension,@size,@modified,@added,@inbox,@intake,@location);
                """, ("@id", newId), ("@path", fullPath), ("@pathKey", fullPath.ToUpperInvariant()), ("@name", fileInfo.Name), ("@extension", fileInfo.Extension.ToLowerInvariant()),
                ("@size", fileInfo.Length), ("@modified", fileInfo.LastWriteTimeUtc.Ticks), ("@added", DateTimeOffset.UtcNow.UtcTicks),
                ("@inbox", inbox), ("@intake", (int)intakeKind), ("@location", locationId));
            return newId;
        });
        _store.NotifyFileChanges();
        return FindFile(id)!;
    }

    /// <summary>真实移动或重定位成功后更新同一身份；目标冲突失败时保持数据库原样。</summary>
    public void UpdateFileLocation(string id, string path)
    {
        string fullPath = NormalizePath(path);
        var fileInfo = new FileInfo(fullPath);
        if (!fileInfo.Exists) throw new FileNotFoundException("新位置不可访问。", fullPath);
        _database.Write((connection, transaction) =>
        {
            RequireFile(connection, transaction, id);
            FileLocation? targetLocation = ReadLocations(connection, transaction)
                .Where(location => location.CanIndexMetadata && FilePathPolicy.IsWithinLocation(fullPath, location))
                .OrderByDescending(location => location.Path.Length).FirstOrDefault();
            return Execute(connection, transaction, """
                UPDATE ManagedFiles SET Path=@path,PathKey=@pathKey,Name=@name,Extension=@extension,Size=@size,ModifiedUtc=@modified,
                Missing=0,ContentState=@state,ContentText='',ContentError='',ContentSize=NULL,ContentModifiedUtc=NULL,
                LocationId=@location,IntakeKind=CASE WHEN @location IS NULL AND IntakeKind=@scan THEN @move ELSE IntakeKind END WHERE Id=@id;
                """, ("@id", id), ("@path", fullPath), ("@pathKey", fullPath.ToUpperInvariant()), ("@name", fileInfo.Name),
                ("@extension", fileInfo.Extension.ToLowerInvariant()), ("@size", fileInfo.Length), ("@modified", fileInfo.LastWriteTimeUtc.Ticks),
                ("@state", (int)FileContentState.Stale), ("@location", targetLocation?.Id), ("@scan", (int)FileIntakeKind.Location), ("@move", (int)FileIntakeKind.Move));
        });
        _store.NotifyFileChanges();
    }

    /// <summary>扫描更新元数据；文件发生变化后立即失效正文，保留分类与用户状态。</summary>
    public void UpdateFileMetadata(string id, long size, DateTimeOffset modifiedUtc) => WriteFile(id, """
        UPDATE ManagedFiles SET Size=@size,ModifiedUtc=@modified,Missing=0,
        ContentState=CASE WHEN Size<>@size OR ModifiedUtc<>@modified THEN @stale ELSE ContentState END,
        ContentText=CASE WHEN Size<>@size OR ModifiedUtc<>@modified THEN '' ELSE ContentText END WHERE Id=@id;
        """, ("@size", size), ("@modified", modifiedUtc.UtcTicks), ("@stale", (int)FileContentState.Stale));

    /// <summary>仅保存失联状态，保留备注、集合及事项。</summary>
    public void SetMissing(string id, bool missing) => WriteFile(id, """
        UPDATE ManagedFiles SET Missing=@value,ContentText=CASE WHEN @value=1 THEN '' ELSE ContentText END,
        ContentState=CASE WHEN @value=1 THEN @stale ELSE ContentState END,
        ContentSize=CASE WHEN @value=1 THEN NULL ELSE ContentSize END,
        ContentModifiedUtc=CASE WHEN @value=1 THEN NULL ELSE ContentModifiedUtc END WHERE Id=@id;
        """, ("@value", missing), ("@stale", (int)FileContentState.Stale));
    /// <summary>明确修改待整理状态，不改变磁盘文件及事项。</summary>
    public void SetInbox(string id, bool inbox) => WriteFile(id, "UPDATE ManagedFiles SET Inbox=@value WHERE Id=@id;", ("@value", inbox));
    /// <summary>保存星标。</summary>
    public void SetStarred(string id, bool starred) => WriteFile(id, "UPDATE ManagedFiles SET Starred=@value WHERE Id=@id;", ("@value", starred));
    /// <summary>备注写入管理库，不修改原文档。</summary>
    public void SetNote(string id, string note) => WriteFile(id, "UPDATE ManagedFiles SET Note=@value WHERE Id=@id;", ("@value", note));
    /// <summary>仅在团团成功打开原文件之后调用。</summary>
    public void MarkOpened(string id) => WriteFile(id, "UPDATE ManagedFiles SET LastOpenedUtc=@value WHERE Id=@id;", ("@value", DateTimeOffset.UtcNow.UtcTicks));
    /// <summary>取消管理并清除可重建正文；身份、分类、事项和历史保留，后续扫描不重新接管。</summary>
    public void ForgetFile(string id) => WriteFile(id, "UPDATE ManagedFiles SET IsManaged=0,ContentText='',ContentState=@state,ContentReadGranted=0 WHERE Id=@id;", ("@state", (int)FileContentState.Restricted));
    /// <summary>单文件正文读取授权；撤销同时清理正文。</summary>
    public void SetContentReadGranted(string id, bool granted) => WriteFile(id,
        "UPDATE ManagedFiles SET ContentReadGranted=@value,ContentText=CASE WHEN @value=0 THEN '' ELSE ContentText END,ContentState=CASE WHEN @value=0 THEN @restricted ELSE @empty END WHERE Id=@id;",
        ("@value", granted), ("@restricted", (int)FileContentState.Restricted), ("@empty", (int)FileContentState.NotExtracted));

    /// <summary>缓存版本与当前身份一致时才提交正文；版本过期返回 false。</summary>
    public bool SaveContent(string id, FileContentState state, string text = "", string error = "", long? sourceSize = null, DateTimeOffset? sourceModifiedUtc = null)
    {
        bool saved = _database.Write((connection, transaction) =>
        {
            if (state == FileContentState.Ready)
            {
                ManagedFile? file = Query(connection, transaction, "SELECT * FROM ManagedFiles WHERE Id=@id;", ReadFile, ("@id", id)).SingleOrDefault();
                if (file is null || !file.IsManaged || file.Missing) return false;
                bool contentAuthorized = file.ContentReadGranted || ReadLocations(connection, transaction).Any(location =>
                    location.CanIndexMetadata && location.CanReadContent && FilePathPolicy.IsWithinLocation(file.Path, location));
                if (contentAuthorized && FilePathPolicy.HasReparsePoint(file.Path)) contentAuthorized = false;
                if (!contentAuthorized) return false;
            }
            return Execute(connection, transaction, """
            UPDATE ManagedFiles SET ContentState=@state,ContentText=@text,ContentError=@error,ContentSize=@size,ContentModifiedUtc=@modified
            WHERE Id=@id AND IsManaged=1 AND (@state<>@ready OR Missing=0) AND (@size IS NULL OR Size=@size) AND (@modified IS NULL OR ModifiedUtc=@modified);
            """, ("@id", id), ("@state", (int)state), ("@text", state == FileContentState.Ready ? text : ""), ("@error", error),
            ("@size", sourceSize), ("@modified", sourceModifiedUtc?.UtcTicks), ("@ready", (int)FileContentState.Ready)) != 0;
        });
        if (saved) _store.NotifyFileChanges();
        return saved;
    }

    /// <summary>只清可重建正文，不动用户管理信息。</summary>
    public void ClearContentCache()
    {
        _database.Write((connection, transaction) => Execute(connection, transaction,
            "UPDATE ManagedFiles SET ContentState=0,ContentText='',ContentError='',ContentSize=NULL,ContentModifiedUtc=NULL;"));
        _store.NotifyFileChanges();
    }

    #endregion

    #region 集合与标签

    /// <summary>返回集合及已确认、仍在管理的文件数。</summary>
    public IReadOnlyList<FileCollection> LoadCollections() => _database.Read(connection => Query(connection, null, """
        SELECT c.Id,c.Name,COUNT(f.Id) AS FileCount FROM FileCollections c LEFT JOIN FileCollectionMembers m ON m.CollectionId=c.Id
        LEFT JOIN ManagedFiles f ON f.Id=m.FileId AND f.IsManaged=1 GROUP BY c.Id,c.Name ORDER BY c.Name COLLATE NOCASE,c.Id;
        """, reader => new FileCollection { Id = reader.GetString(0), Name = reader.GetString(1), FileCount = reader.GetInt32(2) }));

    /// <summary>返回标签及仍在管理的文件数。</summary>
    public IReadOnlyList<FileTag> LoadTags() => _database.Read(connection => Query(connection, null, """
        SELECT t.Id,t.Name,COUNT(f.Id) AS FileCount FROM FileTags t LEFT JOIN FileTagMembers m ON m.TagId=t.Id
        LEFT JOIN ManagedFiles f ON f.Id=m.FileId AND f.IsManaged=1 GROUP BY t.Id,t.Name ORDER BY t.Name COLLATE NOCASE,t.Id;
        """, reader => new FileTag { Id = reader.GetString(0), Name = reader.GetString(1), FileCount = reader.GetInt32(2) }));

    /// <summary>创建唯一命名集合；重名报错。</summary>
    public FileCollection CreateCollection(string name)
    {
        var collection = new FileCollection { Name = NormalizeName(name) };
        WriteNamedEntry("FileCollections", collection.Id, collection.Name, false);
        return collection;
    }
    /// <summary>创建唯一命名标签；重名报错。</summary>
    public FileTag CreateTag(string name)
    {
        var tag = new FileTag { Name = NormalizeName(name) };
        WriteNamedEntry("FileTags", tag.Id, tag.Name, false);
        return tag;
    }
    /// <summary>重命名集合；所有文件保留同一集合身份。</summary>
    public void RenameCollection(string id, string name) => WriteNamedEntry("FileCollections", id, NormalizeName(name), true);
    /// <summary>重命名共享标签；所有文件同步使用新名称。</summary>
    public void RenameTag(string id, string name) => WriteNamedEntry("FileTags", id, NormalizeName(name), true);
    /// <summary>仅删除集合及其关系，不删除文件、标签或事项。</summary>
    public void DeleteCollection(string id) => DeleteNamedEntry("FileCollections", id);
    /// <summary>仅删除标签及其关系。</summary>
    public void DeleteTag(string id) => DeleteNamedEntry("FileTags", id);
    /// <summary>切换单个关系，不覆盖其他集合，不改变待整理状态。</summary>
    public void SetCollection(string fileId, string collectionId, bool included) => SetMembership("FileCollectionMembers", "CollectionId", fileId, collectionId, included);
    /// <summary>切换单个标签关系，不改变分类状态或原文档。</summary>
    public void SetTag(string fileId, string tagId, bool included) => SetMembership("FileTagMembers", "TagId", fileId, tagId, included);

    /// <summary>添加可选集合并结束待整理，在一个事务中保存；不完成事项或移动文件。</summary>
    public void ConfirmCollection(string fileId, string? collectionId)
    {
        _database.Write((connection, transaction) =>
        {
            RequireFile(connection, transaction, fileId);
            if (collectionId is not null) Execute(connection, transaction,
                "INSERT OR IGNORE INTO FileCollectionMembers(FileId,CollectionId) VALUES(@file,@collection);", ("@file", fileId), ("@collection", collectionId));
            return Execute(connection, transaction, "UPDATE ManagedFiles SET Inbox=0 WHERE Id=@id;", ("@id", fileId));
        });
        _store.NotifyFileChanges();
    }

    #endregion

    #region 现有事项关联

    /// <summary>关联必须存在的原事项；相同关系幂等，事项本身不复制。</summary>
    public void LinkItem(string fileId, FileLinkKind kind, string targetId)
    {
        string table = kind switch { FileLinkKind.Note => "Notes", FileLinkKind.Todo => "Todos", FileLinkKind.Reminder => "Reminders", _ => throw new ArgumentOutOfRangeException(nameof(kind)) };
        _database.Write((connection, transaction) =>
        {
            RequireFile(connection, transaction, fileId);
            if (Scalar(connection, transaction, $"SELECT Id FROM {table} WHERE Id=@id;", ("@id", targetId)) is null)
                throw new ArgumentException("关联事项不存在。", nameof(targetId));
            return Execute(connection, transaction, "INSERT OR IGNORE INTO FileItemLinks(FileId,Kind,TargetId) VALUES(@file,@kind,@target);",
                ("@file", fileId), ("@kind", (int)kind), ("@target", targetId));
        });
        _store.NotifyFileChanges();
    }

    /// <summary>只解除关联，不删除原事项。</summary>
    public void UnlinkItem(string fileId, FileLinkKind kind, string targetId)
    {
        _database.Write((connection, transaction) => Execute(connection, transaction,
            "DELETE FROM FileItemLinks WHERE FileId=@file AND Kind=@kind AND TargetId=@target;", ("@file", fileId), ("@kind", (int)kind), ("@target", targetId)));
        _store.NotifyFileChanges();
    }
    /// <summary>读取文件关联及原事项的当前状态；失效关系保留为不可用。</summary>
    public IReadOnlyList<FileItemLink> LoadItemLinks(string fileId) => _database.Read(connection => ReadLinks(connection, null, "l.FileId=@file", [("@file", fileId)]));

    /// <summary>用于原事项页面打开关联文件，包括失联及取消管理的记录。</summary>
    public IReadOnlyList<ManagedFile> LoadLinkedFiles(FileLinkKind kind, string targetId) => _database.Read(connection => EnrichFiles(connection, null,
        Query(connection, null, $"SELECT {BoundedFileProjection} FROM ManagedFiles f JOIN FileItemLinks l ON l.FileId=f.Id WHERE l.Kind=@kind AND l.TargetId=@target ORDER BY f.Name,f.Id;",
            ReadFile, ("@kind", (int)kind), ("@target", targetId))));

    /// <summary>共同集合或共同事项的其他已管理文件；每个文件只出现一次。</summary>
    public IReadOnlyList<ManagedFile> LoadRelatedFiles(string fileId) => _database.Read(connection => EnrichFiles(connection, null, Query(connection, null, $"""
        SELECT {BoundedFileProjection} FROM ManagedFiles f WHERE f.IsManaged=1 AND f.Id<>@id AND
        (EXISTS(SELECT 1 FROM FileCollectionMembers a JOIN FileCollectionMembers b ON b.CollectionId=a.CollectionId WHERE a.FileId=@id AND b.FileId=f.Id)
        OR EXISTS(SELECT 1 FROM FileItemLinks a JOIN FileItemLinks b ON b.Kind=a.Kind AND b.TargetId=a.TargetId WHERE a.FileId=@id AND b.FileId=f.Id))
        ORDER BY f.Name COLLATE NOCASE,f.Id LIMIT 100;
        """, ReadFile, ("@id", fileId))));

    #endregion

    #region 目录、规则与操作记录

    /// <summary>读取用户明确登记的目录及各项独立授权。</summary>
    public IReadOnlyList<FileLocation> LoadLocations() => _database.Read(connection => ReadLocations(connection, null));

    /// <summary>保存目录授权；路径唯一。撤销正文授权会同步清除该目录索引缓存。</summary>
    public void SaveLocation(FileLocation location)
    {
        location = location with { Path = NormalizePath(location.Path) };
        _database.Write((connection, transaction) =>
        {
            Execute(connection, transaction, "INSERT INTO FileLocations(Id,Path,PathKey,Payload) VALUES(@id,@path,@pathKey,@payload) ON CONFLICT(Id) DO UPDATE SET Path=excluded.Path,PathKey=excluded.PathKey,Payload=excluded.Payload;",
                ("@id", location.Id), ("@path", location.Path), ("@pathKey", location.Path.ToUpperInvariant()), ("@payload", JsonSerializer.Serialize(location)));
            ClearUnauthorizedContent(connection, transaction);
            return 0;
        });
        _store.NotifyFileChanges();
    }

    /// <summary>撤销目录后停止其文件的管理与缓存，保留文件身份、原件及所有事项。</summary>
    public void DeleteLocation(string id)
    {
        _database.Write((connection, transaction) =>
        {
            Execute(connection, transaction, "UPDATE ManagedFiles SET IsManaged=0,ContentText='',ContentState=@state WHERE LocationId=@id AND IntakeKind=@intake;",
                ("@id", id), ("@state", (int)FileContentState.Restricted), ("@intake", (int)FileIntakeKind.Location));
            int changed = Execute(connection, transaction, "DELETE FROM FileLocations WHERE Id=@id;", ("@id", id));
            ClearUnauthorizedContent(connection, transaction);
            return changed;
        });
        _store.NotifyFileChanges();
    }

    /// <summary>按优先级及身份稳定排序规则，保留完整授权指纹。</summary>
    public IReadOnlyList<FileRule> LoadRules() => _database.Read(connection => Query(connection, null,
        "SELECT Payload FROM FileRules ORDER BY Priority,Id;", reader => Deserialize<FileRule>(reader.GetString(0))));
    /// <summary>持久化规则配置；规则引擎负责执行时复核配置、目录权限与授权指纹。</summary>
    public void SaveRule(FileRule rule)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rule.Id);
        _database.Write((connection, transaction) => Execute(connection, transaction,
            "INSERT INTO FileRules(Id,Priority,Payload) VALUES(@id,@priority,@payload) ON CONFLICT(Id) DO UPDATE SET Priority=excluded.Priority,Payload=excluded.Payload;",
            ("@id", rule.Id), ("@priority", rule.Priority), ("@payload", JsonSerializer.Serialize(rule))));
        _store.NotifyFileChanges();
    }
    /// <summary>移除规则；已执行操作及文件管理信息保留。</summary>
    public void DeleteRule(string id) => DeleteNamedEntry("FileRules", id);

    /// <summary>同一操作按身份更新；执行前可先写入运行中状态，异常重启后据此核对。</summary>
    public void AppendOperation(FileOperationRecord operation)
    {
        _database.Write((connection, transaction) => Execute(connection, transaction, """
            INSERT INTO FileOperations(Id,UpdatedUtc,Status,SearchText,Payload) VALUES(@id,@updated,@status,@search,@payload)
            ON CONFLICT(Id) DO UPDATE SET UpdatedUtc=excluded.UpdatedUtc,Status=excluded.Status,SearchText=excluded.SearchText,Payload=excluded.Payload;
            """, ("@id", operation.Id), ("@updated", operation.UpdatedUtc.UtcTicks), ("@status", (int)operation.Status),
            ("@search", $"{operation.SourcePath}\n{operation.TargetPath}\n{operation.Message}\n{operation.Kind}\n{operation.Status}"), ("@payload", JsonSerializer.Serialize(operation))));
        _store.NotifyFileChanges();
    }

    /// <summary>按最近操作分页；检索原路径、目标、类型、状态与原因，Offset 从零开始。</summary>
    public IReadOnlyList<FileOperationRecord> LoadOperations(int offset = 0, int limit = 200, string? search = null, FileActionKind? kind = null, FileOperationStatus? status = null) => _database.Read(connection => Query(connection, null,
        """
        SELECT Payload FROM FileOperations WHERE (@search='' OR instr(lower(SearchText),lower(@search))>0)
        AND (@kind IS NULL OR json_extract(Payload,'$.Kind')=@kind) AND (@status IS NULL OR Status=@status)
        ORDER BY UpdatedUtc DESC,Id LIMIT @limit OFFSET @offset;
        """, reader => Deserialize<FileOperationRecord>(reader.GetString(0)), ("@search", search ?? ""),
        ("@kind", kind.HasValue ? (int)kind.Value : null), ("@status", status.HasValue ? (int)status.Value : null),
        ("@limit", Math.Clamp(limit, 1, 2000)), ("@offset", Math.Max(0, offset))));

    /// <summary>按主键核对已执行步骤，避免重试时扫描全部历史。</summary>
    public FileOperationRecord? FindOperation(string id) => _database.Read(connection => Query(connection, null,
        "SELECT Payload FROM FileOperations WHERE Id=@id;", reader => Deserialize<FileOperationRecord>(reader.GetString(0)), ("@id", id)).SingleOrDefault());

    #endregion

    #region 数据库映射

    private static IReadOnlyList<FileLocation> ReadLocations(SqliteConnection connection, SqliteTransaction? transaction) => Query(connection, transaction,
        "SELECT Payload FROM FileLocations ORDER BY Path COLLATE NOCASE,Id;", reader => Deserialize<FileLocation>(reader.GetString(0)));

    private static void ClearUnauthorizedContent(SqliteConnection connection, SqliteTransaction transaction)
    {
        IReadOnlyList<FileLocation> locations = ReadLocations(connection, transaction);
        IReadOnlyList<(string Id, string Path)> candidates = Query(connection, transaction,
            "SELECT Id,Path FROM ManagedFiles WHERE ContentReadGranted=0 AND (ContentText<>'' OR ContentState IN (@queued,@extracting,@ready));",
            reader => (reader.GetString(0), reader.GetString(1)), ("@queued", (int)FileContentState.Queued),
            ("@extracting", (int)FileContentState.Extracting), ("@ready", (int)FileContentState.Ready));
        foreach ((string id, string path) in candidates)
        {
            if (locations.Any(location => location.CanIndexMetadata && location.CanReadContent && FilePathPolicy.IsWithinLocation(path, location))) continue;
            Execute(connection, transaction, "UPDATE ManagedFiles SET ContentText='',ContentState=@state,ContentSize=NULL,ContentModifiedUtc=NULL WHERE Id=@id;",
                ("@state", (int)FileContentState.Restricted), ("@id", id));
        }
    }

    private static string BuildFileOrder(FileQuery query)
    {
        string sortColumn = query.SortBy.ToLowerInvariant() switch
        {
            "name" => "f.Name COLLATE NOCASE", "type" or "extension" => "f.Extension",
            "size" => "f.Size", "modified" => "f.ModifiedUtc", "opened" => "f.LastOpenedUtc", _ => "f.AddedUtc"
        };
        string direction = query.Descending ? "DESC" : "ASC";
        return $"{sortColumn} {direction},f.Id";
    }

    private static (string Sql, (string, object?)[] Parameters) BuildFilter(FileQuery query)
    {
        var filterList = new List<string> { "(@unmanaged=1 OR f.IsManaged=1)" };
        var parameterList = new List<(string, object?)> { ("@unmanaged", query.IncludeUnmanaged) };
        void Add(string sql, string name, object? value) { filterList.Add(sql); parameterList.Add((name, value)); }
        if (query.Inbox.HasValue) Add("f.Inbox=@inbox", "@inbox", query.Inbox.Value);
        if (query.Starred.HasValue) Add("f.Starred=@starred", "@starred", query.Starred.Value);
        if (query.Missing.HasValue) Add("f.Missing=@missing", "@missing", query.Missing.Value);
        if (query.RecentlyOpened) filterList.Add("f.LastOpenedUtc IS NOT NULL");
        if (!string.IsNullOrWhiteSpace(query.Extension)) Add("f.Extension=@extension", "@extension", "." + query.Extension.Trim().TrimStart('.').ToLowerInvariant());
        if (query.Extensions.Count > 0)
            Add("f.Extension IN (SELECT value FROM json_each(@extensions))", "@extensions", JsonSerializer.Serialize(query.Extensions.Select(extension => "." + extension.Trim().TrimStart('.').ToLowerInvariant()).Distinct().ToArray()));
        if (query.ExcludeExtensions.Count > 0)
            Add("f.Extension NOT IN (SELECT value FROM json_each(@excludedExtensions))", "@excludedExtensions", JsonSerializer.Serialize(query.ExcludeExtensions.Select(extension => "." + extension.Trim().TrimStart('.').ToLowerInvariant()).Distinct().ToArray()));
        if (query.LocationId is not null) Add("f.LocationId=@location", "@location", query.LocationId);
        if (query.CollectionId is not null) Add("EXISTS(SELECT 1 FROM FileCollectionMembers m WHERE m.FileId=f.Id AND m.CollectionId=@collection)", "@collection", query.CollectionId);
        if (query.CollectionIds.Count > 0)
            Add("EXISTS(SELECT 1 FROM FileCollectionMembers m WHERE m.FileId=f.Id AND m.CollectionId IN (SELECT value FROM json_each(@collections)))", "@collections", JsonSerializer.Serialize(query.CollectionIds.Distinct(StringComparer.Ordinal).ToArray()));
        if (query.ExcludeCollectionIds.Count > 0)
            Add("NOT EXISTS(SELECT 1 FROM FileCollectionMembers m WHERE m.FileId=f.Id AND m.CollectionId IN (SELECT value FROM json_each(@excludedCollections)))", "@excludedCollections", JsonSerializer.Serialize(query.ExcludeCollectionIds.Distinct(StringComparer.Ordinal).ToArray()));
        if (query.TagId is not null) Add("EXISTS(SELECT 1 FROM FileTagMembers m WHERE m.FileId=f.Id AND m.TagId=@tag)", "@tag", query.TagId);
        if (query.MinimumSize.HasValue) Add("f.Size>=@min", "@min", query.MinimumSize.Value);
        if (query.MaximumSize.HasValue) Add("f.Size<=@max", "@max", query.MaximumSize.Value);
        if (query.ModifiedAfterUtc.HasValue) Add("f.ModifiedUtc>=@modifiedAfter", "@modifiedAfter", query.ModifiedAfterUtc.Value.UtcTicks);
        if (query.ModifiedBeforeUtc.HasValue) Add("f.ModifiedUtc<=@modifiedBefore", "@modifiedBefore", query.ModifiedBeforeUtc.Value.UtcTicks);
        if (query.AddedAfterUtc.HasValue) Add("f.AddedUtc>=@addedAfter", "@addedAfter", query.AddedAfterUtc.Value.UtcTicks);
        if (query.HasPendingItems.HasValue) filterList.Add(query.HasPendingItems.Value ? PendingItemSql : "NOT " + PendingItemSql);
        if (query.Search.Length != 0)
        {
            string searchSql = query.SearchContent
                ? $"f.Missing=0 AND f.ContentState={(int)FileContentState.Ready} AND f.ContentSize=f.Size AND f.ContentModifiedUtc=f.ModifiedUtc AND instr(lower(f.ContentText),lower(@search))>0"
                : """
                    (instr(lower(f.Name||char(10)||f.Path||char(10)||f.Note),lower(@search))>0
                    OR EXISTS(SELECT 1 FROM FileTagMembers m JOIN FileTags t ON t.Id=m.TagId WHERE m.FileId=f.Id AND instr(lower(t.Name),lower(@search))>0)
                    OR EXISTS(SELECT 1 FROM FileCollectionMembers m JOIN FileCollections c ON c.Id=m.CollectionId WHERE m.FileId=f.Id AND instr(lower(c.Name),lower(@search))>0))
                    """;
            Add("(" + searchSql + ")", "@search", query.Search);
        }
        return (string.Join(" AND ", filterList), parameterList.ToArray());
    }

    private static IReadOnlyList<ManagedFile> EnrichFiles(SqliteConnection connection, SqliteTransaction? transaction, IReadOnlyList<ManagedFile> files)
    {
        if (files.Count == 0) return files;
        (string, object?)[] parameters = files.Select((file, index) => ($"@f{index}", (object?)file.Id)).ToArray();
        string ids = string.Join(',', parameters.Select(parameter => parameter.Item1));
        IReadOnlyList<(string FileId, FileCollection Collection)> collections = Query(connection, transaction,
            $"SELECT m.FileId,c.Id,c.Name FROM FileCollectionMembers m JOIN FileCollections c ON c.Id=m.CollectionId WHERE m.FileId IN ({ids}) ORDER BY c.Name;",
            reader => (reader.GetString(0), new FileCollection { Id = reader.GetString(1), Name = reader.GetString(2) }), parameters);
        IReadOnlyList<(string FileId, FileTag Tag)> tags = Query(connection, transaction,
            $"SELECT m.FileId,t.Id,t.Name FROM FileTagMembers m JOIN FileTags t ON t.Id=m.TagId WHERE m.FileId IN ({ids}) ORDER BY t.Name;",
            reader => (reader.GetString(0), new FileTag { Id = reader.GetString(1), Name = reader.GetString(2) }), parameters);
        IReadOnlyList<FileItemLink> links = ReadLinks(connection, transaction, $"l.FileId IN ({ids})", parameters);
        ILookup<string, FileCollection> collectionLookup = collections.ToLookup(pair => pair.FileId, pair => pair.Collection);
        ILookup<string, FileTag> tagLookup = tags.ToLookup(pair => pair.FileId, pair => pair.Tag);
        ILookup<string, FileItemLink> linkLookup = links.ToLookup(link => link.FileId);
        return files.Select(file => file with { Collections = collectionLookup[file.Id].ToArray(), Tags = tagLookup[file.Id].ToArray(), Links = linkLookup[file.Id].ToArray() }).ToArray();
    }

    private static IReadOnlyList<FileItemLink> ReadLinks(SqliteConnection connection, SqliteTransaction? transaction, string whereSql, (string, object?)[] parameters) =>
        Query(connection, transaction, $"""
            SELECT l.FileId,l.Kind,l.TargetId,COALESCE(n.Title,t.Title,r.Title,'原事项已删除') AS Title,
            CASE WHEN l.Kind=0 THEN n.Id IS NOT NULL AND n.IsDeleted=0 WHEN l.Kind=1 THEN t.Id IS NOT NULL ELSE r.Id IS NOT NULL END AS Available,
            CASE WHEN l.Kind=1 THEN COALESCE(t.IsCompleted,0) WHEN l.Kind=2 THEN r.IsEnabled=0 AND NOT EXISTS(
            SELECT 1 FROM ReminderOccurrences o WHERE o.ReminderId=r.Id AND o.IsCancelled=0 AND o.AcknowledgedUtc IS NULL) ELSE 0 END AS Completed,
            r.DueUtc,t.DueDate,t.DueTime FROM FileItemLinks l LEFT JOIN Notes n ON l.Kind=0 AND n.Id=l.TargetId
            LEFT JOIN Todos t ON l.Kind=1 AND t.Id=l.TargetId LEFT JOIN Reminders r ON l.Kind=2 AND r.Id=l.TargetId WHERE {whereSql} ORDER BY l.Kind,l.TargetId;
            """, reader => new FileItemLink
            {
                FileId = reader.GetString(0), Kind = (FileLinkKind)reader.GetInt32(1), TargetId = reader.GetString(2), Title = reader.GetString(3),
                IsAvailable = !reader.IsDBNull(4) && reader.GetInt32(4) != 0, IsCompleted = !reader.IsDBNull(5) && reader.GetInt32(5) != 0,
                DueUtc = ReadItemDue(reader)
            }, parameters);

    private static DateTimeOffset? ReadItemDue(SqliteDataReader reader)
    {
        if (!reader.IsDBNull(6)) return DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(6));
        if (reader.IsDBNull(7)) return null;
        DateOnly date = DateOnly.ParseExact(reader.GetString(7), "yyyy-MM-dd", CultureInfo.InvariantCulture);
        TimeOnly time = reader.IsDBNull(8) ? TimeOnly.MinValue : TimeOnly.Parse(reader.GetString(8), CultureInfo.InvariantCulture);
        return new DateTimeOffset(date.ToDateTime(time, DateTimeKind.Local)).ToUniversalTime();
    }

    private static ManagedFile ReadFile(SqliteDataReader reader) => new()
    {
        Id = (string)reader["Id"], Path = (string)reader["Path"], Size = (long)reader["Size"], ModifiedUtc = ReadTime(reader, "ModifiedUtc"),
        AddedUtc = ReadTime(reader, "AddedUtc"), LastOpenedUtc = ReadNullableTime(reader, "LastOpenedUtc"), Inbox = (long)reader["Inbox"] != 0,
        Starred = (long)reader["Starred"] != 0, Missing = (long)reader["Missing"] != 0, IsManaged = (long)reader["IsManaged"] != 0,
        IntakeKind = (FileIntakeKind)Convert.ToInt32(reader["IntakeKind"]), LocationId = reader["LocationId"] as string, Note = (string)reader["Note"],
        ContentReadGranted = (long)reader["ContentReadGranted"] != 0, ContentState = (FileContentState)Convert.ToInt32(reader["ContentState"]),
        ContentText = (string)reader["ContentText"], ContentError = (string)reader["ContentError"], ContentSize = reader["ContentSize"] as long?,
        ContentIsPartial = reader.GetName(reader.FieldCount - 1) == "ContentIsPartial" && reader.GetInt32(reader.FieldCount - 1) != 0,
        ContentModifiedUtc = ReadNullableTime(reader, "ContentModifiedUtc")
    };

    private void WriteFile(string id, string sql, params (string, object?)[] parameters)
    {
        _database.Write((connection, transaction) =>
        {
            int changed = Execute(connection, transaction, sql, [.. parameters, ("@id", id)]);
            if (changed == 0) throw new ArgumentException("文件身份不存在。", nameof(id));
            return changed;
        });
        _store.NotifyFileChanges();
    }

    private void WriteNamedEntry(string table, string id, string name, bool update)
    {
        _database.Write((connection, transaction) =>
        {
            IReadOnlyList<(string Id, string Name)> namedEntries = Query(connection, transaction, $"SELECT Id,Name FROM {table};",
                reader => (reader.GetString(0), reader.GetString(1)));
            if (namedEntries.Any(entry => entry.Id != id && string.Equals(entry.Name, name, StringComparison.OrdinalIgnoreCase)))
                throw new ArgumentException("已存在同名集合或标签。", nameof(name));
            string sql = update ? $"UPDATE {table} SET Name=@name WHERE Id=@id;" : $"INSERT INTO {table}(Id,Name) VALUES(@id,@name);";
            int changed = Execute(connection, transaction, sql, ("@id", id), ("@name", name));
            if (changed == 0) throw new ArgumentException("集合或标签不存在。", nameof(id));
            return changed;
        });
        _store.NotifyFileChanges();
    }

    private void DeleteNamedEntry(string table, string id)
    {
        _database.Write((connection, transaction) => Execute(connection, transaction, $"DELETE FROM {table} WHERE Id=@id;", ("@id", id)));
        _store.NotifyFileChanges();
    }

    private void SetMembership(string table, string targetColumn, string fileId, string targetId, bool included)
    {
        _database.Write((connection, transaction) =>
        {
            RequireFile(connection, transaction, fileId);
            string sql = included ? $"INSERT OR IGNORE INTO {table}(FileId,{targetColumn}) VALUES(@file,@target);" : $"DELETE FROM {table} WHERE FileId=@file AND {targetColumn}=@target;";
            return Execute(connection, transaction, sql, ("@file", fileId), ("@target", targetId));
        });
        _store.NotifyFileChanges();
    }

    private static void RequireFile(SqliteConnection connection, SqliteTransaction transaction, string id)
    {
        if (Scalar(connection, transaction, "SELECT Id FROM ManagedFiles WHERE Id=@id;", ("@id", id)) is null) throw new ArgumentException("文件身份不存在。", nameof(id));
    }

    private static string NormalizeName(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        string normalizedName = name.Trim();
        if (normalizedName.Length > 100 || normalizedName.Any(char.IsControl)) throw new ArgumentException("名称不能超过 100 字，且不能包含控制字符。", nameof(name));
        return normalizedName;
    }

    private static string NormalizePath(string path) => System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(path));
    private static DateTimeOffset ReadTime(SqliteDataReader reader, string field) => new((long)reader[field], TimeSpan.Zero);
    private static DateTimeOffset? ReadNullableTime(SqliteDataReader reader, string field) => reader[field] is DBNull ? null : ReadTime(reader, field);
    private static T Deserialize<T>(string json) => JsonSerializer.Deserialize<T>(json) ?? throw new InvalidDataException("文件管理记录内容无效。");

    private static SqliteCommand Command(SqliteConnection connection, SqliteTransaction? transaction, string sql, params (string Name, object? Value)[] parameters)
    {
        SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        foreach ((string name, object? value) in parameters) command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return command;
    }

    private static object? Scalar(SqliteConnection connection, SqliteTransaction? transaction, string sql, params (string, object?)[] parameters)
    {
        using SqliteCommand command = Command(connection, transaction, sql, parameters);
        return command.ExecuteScalar();
    }

    private static int Execute(SqliteConnection connection, SqliteTransaction? transaction, string sql, params (string, object?)[] parameters)
    {
        using SqliteCommand command = Command(connection, transaction, sql, parameters);
        return command.ExecuteNonQuery();
    }

    private static IReadOnlyList<T> Query<T>(SqliteConnection connection, SqliteTransaction? transaction, string sql, Func<SqliteDataReader, T> readValue, params (string, object?)[] parameters)
    {
        using SqliteCommand command = Command(connection, transaction, sql, parameters);
        using SqliteDataReader reader = command.ExecuteReader();
        var valueList = new List<T>();
        while (reader.Read()) valueList.Add(readValue(reader));
        return valueList;
    }

    #endregion
}
