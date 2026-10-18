using Microsoft.Data.Sqlite;
using Tuantuan.Data;
using Tuantuan.Files;
using Xunit;

namespace Tuantuan.Tests;

/// <summary>只使用独立临时目录与数据库，不读取或修改用户业务文件。</summary>
public sealed class FileCatalogTests : IDisposable
{
    private readonly string _testDirectory = Path.Combine(Path.GetTempPath(), "TuantuanFileCatalogTests", Guid.NewGuid().ToString("N"));
    private readonly DataStore _store;
    private readonly FileCatalog _catalog;

    public FileCatalogTests()
    {
        _store = new DataStore(Path.Combine(_testDirectory, "database"));
        _store.Initialize();
        _catalog = new FileCatalog(_store);
    }

    [Fact]
    public void RegisterFile_SamePathOrCaseVariant_PreservesIdentityAndClassifiedState()
    {
        string path = WriteFile("ÉTÉ-报告.TXT", "正文");
        ManagedFile file = _catalog.RegisterFile(path);
        FileCollection collection = _catalog.CreateCollection("我的资料");
        _catalog.ConfirmCollection(file.Id, collection.Id);
        _catalog.SetNote(file.Id, "必须保留");
        _catalog.SetStarred(file.Id, true);

        ManagedFile registered = _catalog.RegisterFile(path.ToLowerInvariant());

        Assert.Equal(file.Id, registered.Id);
        Assert.False(registered.Inbox);
        Assert.True(registered.Starred);
        Assert.Equal("必须保留", registered.Note);
        Assert.Equal(collection.Id, Assert.Single(registered.Collections).Id);
        Assert.Equal(1, _catalog.CountFiles());
    }

    [Fact]
    public void RegisterFile_EqualContentDifferentPaths_CreatesIndependentIdentityWithoutLinks()
    {
        ManagedFile original = _catalog.RegisterFile(WriteFile("原件.txt", "same"));
        var todo = new TodoItem { Title = "处理原件" };
        _store.SaveTodo(todo);
        _catalog.LinkItem(original.Id, FileLinkKind.Todo, todo.Id);
        ManagedFile copy = _catalog.RegisterFile(WriteFile("副本.txt", "same"), intakeKind: FileIntakeKind.Copy);
        Assert.NotEqual(original.Id, copy.Id);
        Assert.Empty(copy.Links);
        Assert.Single(_catalog.FindFile(original.Id)!.Links);
    }

    [Fact]
    public void ConfirmCollection_MultipleCollectionsAndPendingTodo_PreservesOriginalAndOtherRelations()
    {
        string path = WriteFile("归类.txt", "unchanged");
        ManagedFile file = _catalog.RegisterFile(path);
        FileCollection first = _catalog.CreateCollection("工作");
        FileCollection second = _catalog.CreateCollection("报销");
        var todo = new TodoItem { Title = "交付" };
        _store.SaveTodo(todo);
        _catalog.LinkItem(file.Id, FileLinkKind.Todo, todo.Id);
        _catalog.SetCollection(file.Id, first.Id, true);
        Assert.True(_catalog.FindFile(file.Id)!.Inbox);

        _catalog.ConfirmCollection(file.Id, second.Id);

        ManagedFile classified = _catalog.FindFile(file.Id)!;
        Assert.False(classified.Inbox);
        Assert.Equal(2, classified.Collections.Count);
        Assert.Equal(1, classified.PendingItemCount);
        Assert.False(Assert.Single(_store.LoadTodos()).IsCompleted);
        Assert.Equal("unchanged", File.ReadAllText(path));
        _catalog.DeleteCollection(first.Id);
        Assert.Equal(second.Id, Assert.Single(_catalog.FindFile(file.Id)!.Collections).Id);
        Assert.Equal(1, Assert.Single(_catalog.LoadCollections()).FileCount);
    }

    [Fact]
    public void UpdateFileLocation_MoveThenMissing_PreservesIdentityAndExistingItemLinksAcrossRestart()
    {
        ManagedFile file = _catalog.RegisterFile(WriteFile("before.txt", "content"));
        var note = new Note { Title = "移动后继续关联" };
        _store.SaveNote(note);
        _catalog.LinkItem(file.Id, FileLinkKind.Note, note.Id);
        string destination = Path.Combine(_testDirectory, "after.txt");
        File.Move(file.Path, destination);
        _catalog.UpdateFileLocation(file.Id, destination);
        File.Delete(destination);
        _catalog.SetMissing(file.Id, true);

        FileCatalog reopened = Reopen();
        ManagedFile missing = Assert.Single(reopened.LoadLinkedFiles(FileLinkKind.Note, note.Id));
        Assert.Equal(file.Id, missing.Id);
        Assert.Equal(destination, missing.Path);
        Assert.True(missing.Missing);
        reopened.UnlinkItem(file.Id, FileLinkKind.Note, note.Id);
        Assert.Single(_store.LoadNotes());
    }

    [Fact]
    public void ForgetFile_RescanDoesNotRestoreButExplicitIntakeCanRestore()
    {
        var location = new FileLocation { Path = _testDirectory, CanIndexMetadata = true, IsMonitoring = true };
        _catalog.SaveLocation(location);
        string path = WriteFile("managed.txt", "content");
        ManagedFile file = _catalog.RegisterFile(path, false, FileIntakeKind.Location, location.Id);
        _catalog.SetNote(file.Id, "取消管理仍保留");
        _catalog.ForgetFile(file.Id);

        ManagedFile scanned = Reopen().RegisterFile(path, true, FileIntakeKind.Location, location.Id);

        Assert.False(scanned.IsManaged);
        Assert.False(scanned.Inbox);
        Assert.Equal("取消管理仍保留", scanned.Note);
        Assert.Empty(_catalog.LoadFiles());
        Assert.True(_catalog.RegisterFile(path).IsManaged);
    }

    [Fact]
    public void SaveContent_FileChangesOrPermissionRevoked_RejectsStaleTextAndSearch()
    {
        ManagedFile file = _catalog.RegisterFile(WriteFile("正文.txt", "mixed 中文 needle"));
        _catalog.SetContentReadGranted(file.Id, true);
        Assert.True(_catalog.SaveContent(file.Id, FileContentState.Ready, "mixed 中文 needle", sourceSize: file.Size, sourceModifiedUtc: file.ModifiedUtc));
        Assert.Single(_catalog.LoadFiles(new FileQuery { Search = "中文", SearchContent = true }));
        File.AppendAllText(file.Path, " changed");
        ManagedFile changed = _catalog.RegisterFile(file.Path);
        Assert.Equal(FileContentState.Stale, changed.ContentState);
        Assert.Empty(changed.ContentText);
        Assert.False(_catalog.SaveContent(file.Id, FileContentState.Ready, "stale", sourceSize: file.Size, sourceModifiedUtc: file.ModifiedUtc));
        Assert.Empty(_catalog.LoadFiles(new FileQuery { Search = "needle", SearchContent = true }));
        _catalog.SetContentReadGranted(file.Id, false);
        Assert.False(_catalog.SaveContent(file.Id, FileContentState.Ready, "unauthorized", sourceSize: changed.Size, sourceModifiedUtc: changed.ModifiedUtc));
        Assert.Empty(_catalog.FindFile(file.Id)!.ContentText);
    }

    [Fact]
    public void SetMissing_ReadyContent_IsInvalidatedAndExcludedFromContentSearch()
    {
        ManagedFile file = _catalog.RegisterFile(WriteFile("offline.txt", "unique keyword"));
        _catalog.SetContentReadGranted(file.Id, true);
        Assert.True(_catalog.SaveContent(file.Id, FileContentState.Ready, "unique keyword", sourceSize: file.Size, sourceModifiedUtc: file.ModifiedUtc));
        Assert.Single(_catalog.LoadFiles(new FileQuery { Search = "keyword", SearchContent = true }));

        _catalog.SetMissing(file.Id, true);

        ManagedFile missing = _catalog.FindFile(file.Id)!;
        Assert.Empty(missing.ContentText);
        Assert.Equal(FileContentState.Stale, missing.ContentState);
        Assert.Empty(_catalog.LoadFiles(new FileQuery { Search = "keyword", SearchContent = true }));
        Assert.False(_catalog.SaveContent(file.Id, FileContentState.Ready, "late keyword", sourceSize: file.Size, sourceModifiedUtc: file.ModifiedUtc));
    }

    [Fact]
    public void RegisterFile_UnchangedRescan_DoesNotPublishWriteNotification()
    {
        ManagedFile file = _catalog.RegisterFile(WriteFile("unchanged.txt", "content"));
        int changeCount = 0;
        _catalog.Changed += () => changeCount++;
        Assert.Equal(file.Id, _catalog.RegisterFile(file.Path, intakeKind: FileIntakeKind.Location).Id);
        Assert.Equal(0, changeCount);
        File.AppendAllText(file.Path, "more");
        _catalog.RegisterFile(file.Path, intakeKind: FileIntakeKind.Location);
        Assert.Equal(1, changeCount);
    }

    [Fact]
    public void LoadFiles_LargeIndexedContent_ReturnsBoundedSnippetWithoutTruncatingSearchOrDetail()
    {
        string content = new string('中', 15000) + "only-at-tail";
        ManagedFile file = _catalog.RegisterFile(WriteFile("large-content.txt", content));
        _catalog.SetContentReadGranted(file.Id, true);
        Assert.True(_catalog.SaveContent(file.Id, FileContentState.Ready, content, sourceSize: file.Size, sourceModifiedUtc: file.ModifiedUtc));

        ManagedFile result = Assert.Single(_catalog.LoadFiles(new FileQuery { SearchContent = true, Search = "only-at-tail" }));

        Assert.True(result.ContentIsPartial);
        Assert.InRange(result.ContentText.Length, 1, 1000);
        Assert.Contains("only-at-tail", result.ContentText);
        Assert.Equal(1000, Assert.Single(_catalog.LoadFiles()).ContentText.Length);
        Assert.Equal(content, _catalog.FindFile(file.Id)!.ContentText);
        Assert.True(_catalog.FindFile(file.Id, includeContent: false)!.ContentIsPartial);
        Assert.Equal(content, _catalog.FindByPath(file.Path)!.ContentText);
        ManagedFile fullResult = Assert.Single(_catalog.LoadFiles(new FileQuery { IncludeContent = true }));
        Assert.False(fullResult.ContentIsPartial);
        Assert.Equal(content, fullResult.ContentText);
    }

    [Fact]
    public void LoadFiles_CombinedFilterLiteralSearchAndPagination_ReturnsOnlyMatchingScope()
    {
        FileTag tag = _catalog.CreateTag("中文 100% _ tag");
        FileCollection collection = _catalog.CreateCollection("搜索集合");
        for (int index = 0; index < 7; index++)
        {
            ManagedFile file = _catalog.RegisterFile(WriteFile($"{index:00}.txt", new string('a', index + 1)));
            if (index % 2 == 0)
            {
                _catalog.SetTag(file.Id, tag.Id, true);
                _catalog.SetCollection(file.Id, collection.Id, true);
            }
        }
        var filter = new FileQuery { Search = "100% _", TagId = tag.Id, CollectionId = collection.Id, MinimumSize = 3, Extension = "txt", SortBy = "name", Descending = false, Limit = 2 };
        Assert.Equal(3, _catalog.CountFiles(filter));
        Assert.Equal(["02.txt", "04.txt"], _catalog.LoadFiles(filter).Select(file => file.Name));
        Assert.Equal("06.txt", Assert.Single(_catalog.LoadFiles(filter with { Offset = 2 })).Name);
        Assert.Empty(_catalog.LoadFiles(filter with { Search = "100_any" }));
    }

    [Fact]
    public void LoadFiles_ExcludedDescendantCollections_ReturnsOnlyDirectMembersBeforePagination()
    {
        FileCollection parent = _catalog.CreateCollection("工作文档");
        FileCollection child = _catalog.CreateCollection("设备协议");
        FileCollection grandchild = _catalog.CreateCollection("设备协议 / 相机");
        ManagedFile directFirst = _catalog.RegisterFile(WriteFile("01-直属.txt", "first"));
        ManagedFile nested = _catalog.RegisterFile(WriteFile("02-子集合.txt", "nested"));
        ManagedFile directLast = _catalog.RegisterFile(WriteFile("03-直属.txt", "last"));
        ManagedFile deeplyNested = _catalog.RegisterFile(WriteFile("04-孙集合.txt", "deep"));
        ManagedFile unrelated = _catalog.RegisterFile(WriteFile("05-无关.txt", "unrelated"));
        foreach (ManagedFile file in new[] { directFirst, nested, directLast, deeplyNested })
            _catalog.SetCollection(file.Id, parent.Id, true);
        _catalog.SetCollection(nested.Id, child.Id, true);
        _catalog.SetCollection(deeplyNested.Id, grandchild.Id, true);
        var query = new FileQuery
        {
            CollectionId = parent.Id,
            ExcludeCollectionIds = [child.Id, grandchild.Id, child.Id],
            SortBy = "name", Descending = false, Limit = 1
        };

        Assert.Equal(2, _catalog.CountFiles(query));
        Assert.Equal(directFirst.Id, Assert.Single(_catalog.LoadFiles(query)).Id);
        Assert.Equal(directLast.Id, Assert.Single(_catalog.LoadFiles(query with { Offset = 1 })).Id);
        Assert.Equal(1, _catalog.FindFileOffset(query with { Offset = 100 }, directLast.Id));
        Assert.Equal(-1, _catalog.FindFileOffset(query, nested.Id));
        Assert.Equal(-1, _catalog.FindFileOffset(query, deeplyNested.Id));
        Assert.Equal(-1, _catalog.FindFileOffset(query, unrelated.Id));
        Assert.Equal(2, _catalog.CountFiles(query with { CollectionId = null, CollectionIds = [parent.Id, child.Id] }));
        Assert.Equal(4, _catalog.CountFiles(query with { ExcludeCollectionIds = [] }));
    }

    [Theory]
    [InlineData("name", false)]
    [InlineData("name", true)]
    [InlineData("size", false)]
    [InlineData("size", true)]
    [InlineData("opened", true)]
    [InlineData("added", true)]
    public void FindFileOffset_FilteredResult_UsesSameStableSortAndIgnoresPagination(string sortBy, bool descending)
    {
        FileCollection collection = _catalog.CreateCollection("分页定位");
        for (int index = 0; index < 9; index++)
        {
            ManagedFile file = _catalog.RegisterFile(WriteFile($"{index:00}-分页.txt", new string('a', index % 3 + 1)));
            _catalog.SetCollection(file.Id, collection.Id, true);
            if (index % 2 == 0) _catalog.SetStarred(file.Id, true);
            if (index % 3 == 0) _catalog.MarkOpened(file.Id);
        }
        var query = new FileQuery
        {
            CollectionIds = [collection.Id], Search = "分页", Starred = true,
            SortBy = sortBy, Descending = descending, Offset = 3, Limit = 1
        };
        IReadOnlyList<ManagedFile> orderedFiles = _catalog.LoadFiles(query with { Offset = 0, Limit = 200 });

        Assert.Equal(5, orderedFiles.Count);
        for (int index = 0; index < orderedFiles.Count; index++)
            Assert.Equal(index, _catalog.FindFileOffset(query, orderedFiles[index].Id));
        Assert.Equal(-1, _catalog.FindFileOffset(query, "missing-file"));
        Assert.Equal(-1, _catalog.FindFileOffset(query with { Search = "没有匹配" }, orderedFiles[0].Id));
        _catalog.ForgetFile(orderedFiles[0].Id);
        Assert.Equal(-1, _catalog.FindFileOffset(query, orderedFiles[0].Id));
        Assert.Equal(0, _catalog.FindFileOffset(query with { IncludeUnmanaged = true }, orderedFiles[0].Id));
    }

    [Fact]
    public void SaveLocation_PathAuthorizationRevoked_ClearsManualIntakeContentWithoutOverridingIndividualGrant()
    {
        ManagedFile file = _catalog.RegisterFile(WriteFile("manual.txt", "content"));
        ManagedFile individuallyGranted = _catalog.RegisterFile(WriteFile("individual.txt", "content"));
        _catalog.SetContentReadGranted(individuallyGranted.Id, true);
        var location = new FileLocation { Path = _testDirectory, CanIndexMetadata = true, CanReadContent = true };
        _catalog.SaveLocation(location);
        Assert.Null(file.LocationId);
        Assert.True(_catalog.SaveContent(file.Id, FileContentState.Ready, "authorized by path", sourceSize: file.Size, sourceModifiedUtc: file.ModifiedUtc));
        Assert.True(_catalog.SaveContent(individuallyGranted.Id, FileContentState.Ready, "individual", sourceSize: individuallyGranted.Size, sourceModifiedUtc: individuallyGranted.ModifiedUtc));

        _catalog.SaveLocation(location with { CanReadContent = false });

        Assert.Empty(_catalog.FindFile(file.Id)!.ContentText);
        Assert.Equal(FileContentState.Restricted, _catalog.FindFile(file.Id)!.ContentState);
        Assert.False(_catalog.SaveContent(file.Id, FileContentState.Ready, "late result", sourceSize: file.Size, sourceModifiedUtc: file.ModifiedUtc));
        Assert.Equal("individual", _catalog.FindFile(individuallyGranted.Id)!.ContentText);
    }

    [Fact]
    public void LoadItemLinks_ReminderDeliveredButUnacknowledged_RemainsPendingUntilOriginalSystemAcknowledges()
    {
        ManagedFile file = _catalog.RegisterFile(WriteFile("提醒.txt", "content"));
        DateTimeOffset due = DateTimeOffset.UtcNow.AddMinutes(-1);
        var reminder = new Reminder { Title = "看文件", DueUtc = due };
        _store.SaveReminder(reminder);
        _catalog.LinkItem(file.Id, FileLinkKind.Reminder, reminder.Id);
        ReminderOccurrence occurrence = Assert.Single(_store.CheckDue(DateTimeOffset.UtcNow));
        Assert.False(Assert.Single(_store.LoadReminders()).IsEnabled);
        Assert.Equal(1, _catalog.FindFile(file.Id)!.PendingItemCount);
        Assert.Single(_catalog.LoadFiles(new FileQuery { HasPendingItems = true }));
        _store.Acknowledge(occurrence.Id, DateTimeOffset.UtcNow);
        Assert.True(Assert.Single(_catalog.LoadItemLinks(file.Id)).IsCompleted);
        Assert.Empty(_catalog.LoadFiles(new FileQuery { HasPendingItems = true }));
    }

    [Fact]
    public void BackupRestore_PreservesFilesRulesPermissionsLinksAndOperationUpdates()
    {
        var location = new FileLocation { Path = _testDirectory, CanReadContent = true, CanAutoOrganize = true, IsMonitoring = true, ExcludePatterns = ["*.tmp"] };
        _catalog.SaveLocation(location);
        ManagedFile file = _catalog.RegisterFile(WriteFile("backup.txt", "content"), locationId: location.Id);
        _catalog.SetNote(file.Id, "备份里的备注");
        var rule = new FileRule { Name = "规则", SourceDirectory = _testDirectory, Priority = 3, AuthorizedUtc = DateTimeOffset.UtcNow, AuthorizationFingerprint = "saved authorization" };
        _catalog.SaveRule(rule);
        var operation = new FileOperationRecord { FileId = file.Id, SourcePath = file.Path, Kind = FileActionKind.Move, Status = FileOperationStatus.Running };
        _catalog.AppendOperation(operation);
        _catalog.AppendOperation(operation with { Status = FileOperationStatus.Failed, Message = "权限不足" });
        Assert.Equal(FileOperationStatus.Failed, _catalog.FindOperation(operation.Id)!.Status);
        string backupPath = Path.Combine(_testDirectory, "backup.db");
        _store.CreateBackup(backupPath);
        _catalog.SetNote(file.Id, "后来的备注");
        _catalog.DeleteRule(rule.Id);
        _store.RestoreBackup(backupPath);

        FileCatalog reopened = Reopen();
        Assert.Equal("备份里的备注", reopened.FindFile(file.Id)!.Note);
        Assert.Equal(rule.AuthorizationFingerprint, Assert.Single(reopened.LoadRules()).AuthorizationFingerprint);
        Assert.True(Assert.Single(reopened.LoadLocations()).CanAutoOrganize);
        FileOperationRecord saved = Assert.Single(reopened.LoadOperations(search: "权限不足"));
        Assert.Equal(operation.Id, saved.Id);
        Assert.Equal(FileOperationStatus.Failed, saved.Status);
    }

    [Fact]
    public void Initialize_VersionFive_MigratesInPlaceAndPreservesOriginalDataAndBackup()
    {
        var todo = new TodoItem { Title = "升级前已有待办" };
        _store.SaveTodo(todo);
        _store.SetSetting("files.window", new[] { 20, 30, 900, 700 });
        using (var connection = new SqliteConnection($"Data Source={_store.DatabasePath};Pooling=False;Foreign Keys=False"))
        {
            connection.Open();
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = """
                DROP TABLE FileCollectionMembers; DROP TABLE FileTagMembers; DROP TABLE FileItemLinks;
                DROP TABLE ManagedFiles; DROP TABLE FileCollections; DROP TABLE FileTags; DROP TABLE FileLocations;
                DROP TABLE FileRules; DROP TABLE FileOperations; PRAGMA user_version=5;
                """;
            command.ExecuteNonQuery();
        }

        FileCatalog reopened = Reopen();

        Assert.Equal(todo.Id, Assert.Single(_store.LoadTodos()).Id);
        Assert.Equal(new[] { 20, 30, 900, 700 }, _store.GetSetting("files.window", Array.Empty<int>()));
        Assert.Empty(reopened.LoadFiles());
        Assert.Single(Directory.GetFiles(Path.Combine(_store.DataDirectory, "backups"), "before-migration-*.db"));
        Assert.NotNull(reopened.RegisterFile(WriteFile("after-upgrade.txt", "success")));
    }

    [Fact]
    public void SaveCollection_InvalidRelation_RollsBackWithoutClearingInbox()
    {
        ManagedFile file = _catalog.RegisterFile(WriteFile("rollback.txt", "content"));
        Assert.Throws<SqliteException>(() => _catalog.ConfirmCollection(file.Id, "missing collection"));
        Assert.True(_catalog.FindFile(file.Id)!.Inbox);
        Assert.Empty(_catalog.FindFile(file.Id)!.Collections);
    }

    [Fact]
    public void LoadOperations_RecycleAndStatusFilters_AreAppliedBeforePagination()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var recycled = new FileOperationRecord { Kind = FileActionKind.Recycle, Status = FileOperationStatus.Succeeded, UpdatedUtc = now.AddMinutes(-2), SourcePath = "recycled.txt" };
        _catalog.AppendOperation(recycled);
        _catalog.AppendOperation(new FileOperationRecord { Kind = FileActionKind.Recycle, Status = FileOperationStatus.Failed, UpdatedUtc = now.AddMinutes(-1) });
        _catalog.AppendOperation(new FileOperationRecord { Kind = FileActionKind.Move, Status = FileOperationStatus.Succeeded, UpdatedUtc = now });

        FileOperationRecord result = Assert.Single(_catalog.LoadOperations(limit: 1, kind: FileActionKind.Recycle, status: FileOperationStatus.Succeeded));

        Assert.Equal(recycled.Id, result.Id);
        Assert.Empty(_catalog.LoadOperations(offset: 1, limit: 1, kind: FileActionKind.Recycle, status: FileOperationStatus.Succeeded));
    }

    private FileCatalog Reopen()
    {
        var reopened = new DataStore(_store.DataDirectory);
        reopened.Initialize();
        return new FileCatalog(reopened);
    }

    private string WriteFile(string name, string text)
    {
        string path = Path.Combine(_testDirectory, name);
        File.WriteAllText(path, text);
        return path;
    }

    public void Dispose()
    {
        if (Directory.Exists(_testDirectory)) Directory.Delete(_testDirectory, true);
    }
}
