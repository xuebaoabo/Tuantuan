using System.Text.Json;
using Microsoft.Data.Sqlite;
using Tuantuan.Data;
using Tuantuan.Files;
using Xunit;

namespace Tuantuan.Tests;

/// <summary>目录收纳分类的持久映射与执行边界；文件和数据库全部由测试在独立临时目录创建。</summary>
public sealed class FolderIntakeClassificationTests : IDisposable
{
    private const string FolderCollectionSettingKey = "files.folder-collections.v1";
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "TuantuanFolderClassificationTests", Guid.NewGuid().ToString("N"));
    private DataStore _store;
    private FileAssistantService _service;

    public FolderIntakeClassificationTests()
    {
        Directory.CreateDirectory(_directory);
        _store = new DataStore(Path.Combine(_directory, "state"));
        _store.Initialize();
        _service = new FileAssistantService(_store);
    }

    #region 引用分类与范围

    [Fact]
    public async Task IntakeAsync_SelectedDirectory_ClassifiesRootAndRelativeParentAndEndsInbox()
    {
        string root = Path.Combine(_directory, "selected", "Project");
        string first = WriteFile("selected/Project/root.txt", "root");
        string child = WriteFile("selected/Project/Child/nested.txt", "child");
        string deep = WriteFile("selected/Project/Child/Deep/leaf.txt", "deep");

        await _service.IntakeAsync([root]);

        Assert.Equal(3, _service.Catalog.CountFiles());
        AssertCollections(FindFile(first), "Project");
        AssertCollections(FindFile(child), "Project", "Project / Child");
        ManagedFile deepFile = FindFile(deep);
        Assert.Contains(deepFile.Collections, collection => collection.Name == "Project");
        Assert.Contains(deepFile.Collections, collection => collection.Name == "Project / Child / Deep");
        Assert.All(_service.Catalog.LoadFiles(), file =>
        {
            Assert.False(file.Inbox);
            Assert.Null(file.LocationId);
            Assert.False(file.ContentReadGranted);
            Assert.Equal(FileContentState.NotExtracted, file.ContentState);
            Assert.Equal(FileIntakeKind.Reference, file.IntakeKind);
            Assert.True(File.Exists(file.Path));
        });
        Assert.Empty(_service.Catalog.LoadLocations());
    }

    [Fact]
    public async Task IntakeAsync_RecursionDisabled_ClassifiesOnlySelectedDirectoryFiles()
    {
        string root = Path.Combine(_directory, "selected", "Project");
        string first = WriteFile("selected/Project/root.txt", "root");
        string nested = WriteFile("selected/Project/Child/nested.txt", "child");

        await _service.IntakeAsync([root], includeSubdirectories: false);

        AssertCollections(FindFile(first), "Project");
        Assert.False(FindFile(first).Inbox);
        Assert.Null(_service.Catalog.FindByPath(nested));
        Assert.Equal("Project", Assert.Single(_service.Catalog.LoadCollections()).Name);
    }

    [Fact]
    public async Task IntakeAsync_ClassificationDisabled_PreservesInboxStateAndCreatesNoCollections()
    {
        string first = WriteFile("selected/Project/root.txt", "root");
        string child = WriteFile("selected/Project/Child/nested.txt", "child");
        _service.Catalog.RegisterFile(first, inbox: false);

        await _service.IntakeAsync([Path.GetDirectoryName(first)!], classifyByFolder: false);

        Assert.Equal(2, _service.Catalog.CountFiles());
        Assert.False(FindFile(first).Inbox);
        Assert.True(FindFile(child).Inbox);
        Assert.Empty(FindFile(first).Collections);
        Assert.Empty(FindFile(child).Collections);
        Assert.Empty(_service.Catalog.LoadCollections());
        Assert.Empty(LoadFolderMappings());
    }

    [Fact]
    public async Task IntakeAsync_DirectFileSelection_DoesNotClassifyItsParent()
    {
        string source = WriteFile("selected/Project/Child/report.txt", "direct selection");

        await _service.IntakeAsync([source]);

        ManagedFile file = FindFile(source);
        Assert.True(file.Inbox);
        Assert.Empty(file.Collections);
        Assert.Empty(_service.Catalog.LoadCollections());
        Assert.Empty(LoadFolderMappings());
    }

    [Fact]
    public async Task IntakeAsync_OverlappingSelections_UsesOutermostDirectoryOnce()
    {
        string root = Path.Combine(_directory, "selected", "Project");
        string child = Path.Combine(root, "Child");
        string source = WriteFile("selected/Project/Child/report.txt", "nested");

        await _service.IntakeAsync([source, child, root, Path.Combine(root, "."), root.ToUpperInvariant()]);

        Assert.Equal(1, _service.Catalog.CountFiles());
        AssertCollections(FindFile(source), "Project", "Project / Child");
        Assert.Equal(2, _service.Catalog.LoadCollections().Count);
    }

    [Fact]
    public async Task IntakeAsync_ExistingMetadata_ClassifiesWithoutCompletingLinkedTodo()
    {
        string source = WriteFile("selected/Project/report.txt", "preserve metadata");
        ManagedFile before = RegisterWithMetadata(source);
        TodoItem todoBefore = Assert.Single(_store.LoadTodos());

        await _service.IntakeAsync([Path.GetDirectoryName(source)!]);

        ManagedFile after = FindFile(source);
        Assert.False(after.Inbox);
        AssertCollections(after, "Existing collection", "Project");
        AssertMetadataPreserved(before, after);
        Assert.Equal(todoBefore, Assert.Single(_store.LoadTodos()));
        Assert.False(Assert.Single(after.Links).IsCompleted);
        Assert.Equal(1, after.PendingItemCount);
        Assert.Equal("preserve metadata", File.ReadAllText(source));
    }

    [Fact]
    public async Task IntakeAsync_EmptyDirectory_DoesNotCreateCollectionsOrMappings()
    {
        string empty = Directory.CreateDirectory(Path.Combine(_directory, "selected", "Empty", "Child")).Parent!.FullName;

        await _service.IntakeAsync([empty]);
        FileOperationPlan preview = await _service.PreviewIntakeAsync([empty], FileIntakeKind.Copy, Path.Combine(_directory, "copies"));
        await _service.ExecuteIntakeAsync(preview);

        Assert.Empty(_service.Catalog.LoadFiles());
        Assert.Empty(_service.Catalog.LoadCollections());
        Assert.Empty(LoadFolderMappings());
        Assert.Empty(preview.FolderClassifications);
        Assert.False(Directory.Exists(Path.Combine(_directory, "copies")));
    }

    #endregion

    #region 持久目录映射与集合命名

    [Fact]
    public async Task FindFolderCollectionId_CollectionLifecycle_OnlyReadsExistingMapping()
    {
        string source = WriteFile("selected/Project/report.txt", "read-only mapping lookup");
        string root = Path.GetDirectoryName(source)!;

        Assert.Null(_service.FindFolderCollectionId(root));
        Assert.Null(_store.GetSetting<string?>(FolderCollectionSettingKey, null));
        Assert.Empty(_service.Catalog.LoadCollections());
        Assert.Empty(_service.Catalog.LoadOperations());
        Assert.Empty(_service.Catalog.LoadFiles());

        await _service.IntakeAsync([root]);
        string collectionId = Assert.Single(FindFile(source).Collections).Id;
        Assert.Equal(collectionId, _service.FindFolderCollectionId(root));
        _service.Catalog.RenameCollection(collectionId, "Renamed for lookup");
        Assert.Equal(collectionId, _service.FindFolderCollectionId(Path.Combine(root.ToUpperInvariant(), ".")));
        Assert.Equal("Renamed for lookup", Assert.Single(_service.Catalog.LoadCollections()).Name);

        _service.Catalog.DeleteCollection(collectionId);
        string mappingsBeforeLookup = JsonSerializer.Serialize(LoadFolderMappings());
        string operationsBeforeLookup = JsonSerializer.Serialize(_service.Catalog.LoadOperations());

        Assert.Null(_service.FindFolderCollectionId(root));
        Assert.Equal(mappingsBeforeLookup, JsonSerializer.Serialize(LoadFolderMappings()));
        Assert.Equal(operationsBeforeLookup, JsonSerializer.Serialize(_service.Catalog.LoadOperations()));
        Assert.Empty(_service.Catalog.LoadCollections());
        Assert.Empty(FindFile(source).Collections);
        Assert.Equal("read-only mapping lookup", File.ReadAllText(source));
    }

    [Fact]
    public async Task IntakeAsync_NormalizedDirectoryAfterRestart_ReusesPersistedCollection()
    {
        string root = Path.Combine(_directory, "selected", "Project");
        string first = WriteFile("selected/Project/first.txt", "first");
        await _service.IntakeAsync([root]);
        string collectionId = Assert.Single(FindFile(first).Collections).Id;
        RestartService();
        string second = WriteFile("selected/Project/second.txt", "second");

        await _service.IntakeAsync([Path.Combine(root.ToUpperInvariant(), ".") + Path.DirectorySeparatorChar]);

        Assert.Equal(collectionId, Assert.Single(FindFile(second).Collections).Id);
        Assert.Equal(collectionId, Assert.Single(_service.Catalog.LoadCollections()).Id);
        Assert.Equal(2, Assert.Single(_service.Catalog.LoadCollections()).FileCount);
        Dictionary<string, string> mappings = LoadFolderMappings();
        Assert.Equal(collectionId, mappings[Path.GetFullPath(root).ToUpperInvariant()]);
    }

    [Fact]
    public async Task IntakeAsync_RenamedCollectionAfterRestart_RetainsMappedIdentityAndName()
    {
        string root = Path.Combine(_directory, "selected", "Project");
        string first = WriteFile("selected/Project/first.txt", "first");
        await _service.IntakeAsync([root]);
        string collectionId = Assert.Single(FindFile(first).Collections).Id;
        _service.Catalog.RenameCollection(collectionId, "Renamed by user");
        RestartService();
        string second = WriteFile("selected/Project/second.txt", "second");

        await _service.IntakeAsync([root]);

        FileCollection collection = Assert.Single(_service.Catalog.LoadCollections());
        Assert.Equal(collectionId, collection.Id);
        Assert.Equal("Renamed by user", collection.Name);
        Assert.Equal(collectionId, Assert.Single(FindFile(second).Collections).Id);
        Assert.False(FindFile(second).Inbox);
    }

    [Fact]
    public async Task IntakeAsync_PreviouslyNestedDirectorySelectedAsRoot_ReusesDirectoryMapping()
    {
        string root = Path.Combine(_directory, "selected", "Project");
        string child = Path.Combine(root, "Child");
        string first = WriteFile("selected/Project/Child/first.txt", "first");
        await _service.IntakeAsync([root]);
        string childCollectionId = Assert.Single(FindFile(first).Collections, collection => collection.Name == "Project / Child").Id;
        RestartService();
        string second = WriteFile("selected/Project/Child/second.txt", "second");

        await _service.IntakeAsync([child]);

        Assert.Equal(childCollectionId, Assert.Single(FindFile(second).Collections).Id);
        AssertCollections(FindFile(second), "Project / Child");
        Assert.False(FindFile(second).Inbox);
        Assert.Equal(2, _service.Catalog.LoadCollections().Count);
    }

    [Fact]
    public async Task IntakeAsync_DeletedMappedCollection_RecreatesCollectionWithNewIdentity()
    {
        string root = Path.Combine(_directory, "selected", "Project");
        string source = WriteFile("selected/Project/report.txt", "still exists");
        await _service.IntakeAsync([root]);
        string deletedId = Assert.Single(FindFile(source).Collections).Id;
        _service.Catalog.DeleteCollection(deletedId);
        RestartService();

        await _service.IntakeAsync([root]);

        FileCollection recreated = Assert.Single(_service.Catalog.LoadCollections());
        Assert.NotEqual(deletedId, recreated.Id);
        Assert.Equal("Project", recreated.Name);
        Assert.Equal(recreated.Id, Assert.Single(FindFile(source).Collections).Id);
        Assert.DoesNotContain(deletedId, LoadFolderMappings().Values);
        Assert.Equal("still exists", File.ReadAllText(source));
    }

    [Fact]
    public async Task IntakeAsync_DifferentDirectoriesWithSameName_UsesSeparateCollections()
    {
        string left = WriteFile("selected/Left/Project/report.txt", "left");
        string right = WriteFile("selected/Right/Project/report.txt", "right");
        await _service.IntakeAsync([Path.GetDirectoryName(left)!]);

        await _service.IntakeAsync([Path.GetDirectoryName(right)!]);

        FileCollection leftCollection = Assert.Single(FindFile(left).Collections);
        FileCollection rightCollection = Assert.Single(FindFile(right).Collections);
        Assert.NotEqual(leftCollection.Id, rightCollection.Id);
        Assert.Equal("Project", leftCollection.Name);
        Assert.Equal("Project (2)", rightCollection.Name);
        Assert.All(_service.Catalog.LoadCollections(), collection => Assert.Equal(1, collection.FileCount));
        RestartService();
        await _service.IntakeAsync([Path.GetDirectoryName(right)!, Path.GetDirectoryName(left)!]);
        Assert.Equal(leftCollection.Id, Assert.Single(FindFile(left).Collections).Id);
        Assert.Equal(rightCollection.Id, Assert.Single(FindFile(right).Collections).Id);
    }

    [Fact]
    public async Task IntakeAsync_ManualCollectionWithSameName_DoesNotReuseOrPolluteIt()
    {
        FileCollection manual = _service.Catalog.CreateCollection("Project");
        string manualPath = WriteFile("selected/Manual/report.txt", "manual");
        ManagedFile manualFile = _service.Catalog.RegisterFile(manualPath);
        _service.Catalog.SetCollection(manualFile.Id, manual.Id, true);
        string source = WriteFile("selected/Project/report.txt", "classified");

        await _service.IntakeAsync([Path.GetDirectoryName(source)!]);

        FileCollection classified = Assert.Single(FindFile(source).Collections);
        Assert.NotEqual(manual.Id, classified.Id);
        Assert.Equal("Project (2)", classified.Name);
        Assert.Equal(manual.Id, Assert.Single(FindFile(manualPath).Collections).Id);
        Assert.Equal(1, Assert.Single(_service.Catalog.LoadCollections(), collection => collection.Id == manual.Id).FileCount);
    }

    [Fact]
    public async Task IntakeAsync_OverlongSimilarDirectoryNames_UsesDistinctBoundedStableNames()
    {
        string sharedPrefix = new('a', 105);
        string first = WriteFile($"selected/{sharedPrefix}A/report.txt", "first");
        string second = WriteFile($"selected/{sharedPrefix}B/report.txt", "second");

        await _service.IntakeAsync([Path.GetDirectoryName(first)!, Path.GetDirectoryName(second)!]);

        FileCollection firstCollection = Assert.Single(FindFile(first).Collections);
        FileCollection secondCollection = Assert.Single(FindFile(second).Collections);
        Assert.NotEqual(firstCollection.Id, secondCollection.Id);
        Assert.NotEqual(firstCollection.Name, secondCollection.Name);
        Assert.All(_service.Catalog.LoadCollections(), collection =>
        {
            Assert.InRange(collection.Name.Length, 1, 100);
            Assert.StartsWith(new string('a', 80), collection.Name);
            Assert.Matches(@"\[[0-9a-fA-F]{8}\]$", collection.Name);
        });
        RestartService();
        await _service.IntakeAsync([Path.GetDirectoryName(first)!, Path.GetDirectoryName(second)!]);
        Assert.Equal(firstCollection.Id, Assert.Single(FindFile(first).Collections).Id);
        Assert.Equal(secondCollection.Id, Assert.Single(FindFile(second).Collections).Id);
        Assert.Equal(2, _service.Catalog.LoadCollections().Count);
    }

    #endregion

    #region 只读预览与磁盘执行

    [Fact]
    public async Task PreviewIntakeAsync_ExistingMetadata_LeavesDatabaseAndDiskUnchanged()
    {
        string root = Path.Combine(_directory, "selected", "Project");
        string source = WriteFile("selected/Project/Child/report.txt", "unchanged");
        ManagedFile before = RegisterWithMetadata(source);
        string metadataBefore = JsonSerializer.Serialize(before);
        string todosBefore = JsonSerializer.Serialize(_store.LoadTodos());
        string collectionsBefore = JsonSerializer.Serialize(_service.Catalog.LoadCollections());
        string tagsBefore = JsonSerializer.Serialize(_service.Catalog.LoadTags());
        string target = Path.Combine(_directory, "copies");

        FileOperationPlan preview = await _service.PreviewIntakeAsync([root], FileIntakeKind.Copy, target);

        FileIntakeFolderClassification classification = Assert.Single(preview.FolderClassifications);
        Assert.Equal(source, classification.SourcePath);
        Assert.Equal(root, classification.SelectedDirectory);
        Assert.Equal(Path.GetDirectoryName(source), classification.DirectoryPath);
        Assert.Equal(metadataBefore, JsonSerializer.Serialize(FindFile(source)));
        Assert.Equal(todosBefore, JsonSerializer.Serialize(_store.LoadTodos()));
        Assert.Equal(collectionsBefore, JsonSerializer.Serialize(_service.Catalog.LoadCollections()));
        Assert.Equal(tagsBefore, JsonSerializer.Serialize(_service.Catalog.LoadTags()));
        Assert.Empty(_service.Catalog.LoadOperations());
        Assert.Empty(_service.Catalog.LoadLocations());
        Assert.Empty(LoadFolderMappings());
        Assert.False(Directory.Exists(target));
        Assert.Equal("unchanged", File.ReadAllText(source));
    }

    [Fact]
    public async Task ExecuteIntakeAsync_SerializedPreviewAfterRestart_RetainsSourceDirectoryClassification()
    {
        string root = Path.Combine(_directory, "selected", "Project");
        string source = WriteFile("selected/Project/Child/report.txt", "copy after restart");
        string target = Path.Combine(_directory, "copies");
        FileOperationPlan preview = await _service.PreviewIntakeAsync([root], FileIntakeKind.Copy, target);
        string json = JsonSerializer.Serialize(preview);
        RestartService();
        FileOperationPlan restored = Assert.IsType<FileOperationPlan>(JsonSerializer.Deserialize<FileOperationPlan>(json));

        FileOperationRecord record = Assert.Single(await _service.ExecuteIntakeAsync(restored));

        Assert.Equal(FileOperationStatus.Succeeded, record.Status);
        Assert.Equal(source, Assert.Single(restored.FolderClassifications).SourcePath);
        ManagedFile copy = Assert.IsType<ManagedFile>(_service.Catalog.FindFile(record.ResultFileId));
        Assert.Equal(Path.Combine(target, "Project", "Child", "report.txt"), copy.Path);
        AssertCollections(copy, "Project", "Project / Child");
        Assert.False(copy.Inbox);
        Assert.False(FindFile(source).IsManaged);
        Dictionary<string, string> mappings = LoadFolderMappings();
        Assert.Contains(Path.GetFullPath(root).ToUpperInvariant(), mappings.Keys);
        Assert.Contains(Path.GetDirectoryName(source)!.ToUpperInvariant(), mappings.Keys);
        Assert.DoesNotContain(mappings.Keys, path => FilePathPolicy.IsPathWithin(path, target));
    }

    [Fact]
    public async Task ExecuteIntakeAsync_CopyDirectory_ClassifiesOnlySuccessfulCopyAndPreservesOriginalMetadata()
    {
        string source = WriteFile("selected/Project/Child/report.txt", "independent copy");
        ManagedFile before = RegisterWithMetadata(source);
        string metadataBefore = JsonSerializer.Serialize(before);
        TodoItem todoBefore = Assert.Single(_store.LoadTodos());
        FileOperationPlan preview = await _service.PreviewIntakeAsync(
            [Path.Combine(_directory, "selected", "Project")], FileIntakeKind.Copy, Path.Combine(_directory, "copies"));

        FileOperationRecord record = Assert.Single(await _service.ExecuteIntakeAsync(preview));

        Assert.Equal(FileOperationStatus.Succeeded, record.Status);
        Assert.Equal(before.Id, record.FileId);
        Assert.NotEqual(before.Id, record.ResultFileId);
        Assert.Equal(metadataBefore, JsonSerializer.Serialize(FindFile(source)));
        Assert.Equal(todoBefore, Assert.Single(_store.LoadTodos()));
        ManagedFile copy = Assert.IsType<ManagedFile>(_service.Catalog.FindFile(record.ResultFileId));
        AssertCollections(copy, "Project", "Project / Child");
        Assert.False(copy.Inbox);
        Assert.Empty(copy.Tags);
        Assert.Empty(copy.Links);
        Assert.Empty(copy.Note);
        Assert.False(copy.Starred);
        Assert.False(copy.ContentReadGranted);
        Assert.Equal(FileIntakeKind.Copy, copy.IntakeKind);
        Assert.Equal("independent copy", File.ReadAllText(source));
        Assert.Equal("independent copy", File.ReadAllText(copy.Path));
    }

    [Fact]
    public async Task ExecuteIntakeAsync_MoveDirectory_AddsClassificationAndPreservesIdentityAndTodo()
    {
        string source = WriteFile("selected/Project/Child/report.txt", "move with metadata");
        ManagedFile before = RegisterWithMetadata(source);
        TodoItem todoBefore = Assert.Single(_store.LoadTodos());
        FileOperationPlan preview = await _service.PreviewIntakeAsync(
            [Path.Combine(_directory, "selected", "Project")], FileIntakeKind.Move, Path.Combine(_directory, "moved"));

        FileOperationRecord record = Assert.Single(await _service.ExecuteIntakeAsync(preview));

        Assert.Equal(FileOperationStatus.Succeeded, record.Status);
        Assert.Equal(before.Id, record.ResultFileId);
        ManagedFile moved = Assert.IsType<ManagedFile>(_service.Catalog.FindFile(before.Id));
        AssertCollections(moved, "Existing collection", "Project", "Project / Child");
        Assert.False(moved.Inbox);
        AssertMetadataPreserved(before, moved);
        Assert.Equal(todoBefore, Assert.Single(_store.LoadTodos()));
        Assert.False(Assert.Single(moved.Links).IsCompleted);
        Assert.False(File.Exists(source));
        Assert.Equal(record.TargetPath, moved.Path);
        Assert.Equal("move with metadata", File.ReadAllText(moved.Path));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteIntakeAsync_ClassificationDisabled_KeepsSuccessfulTargetsInInbox(bool move)
    {
        string source = WriteFile("selected/Project/Child/report.txt", "unclassified");
        FileIntakeKind kind = move ? FileIntakeKind.Move : FileIntakeKind.Copy;
        FileOperationPlan preview = await _service.PreviewIntakeAsync(
            [Path.Combine(_directory, "selected", "Project")], kind, Path.Combine(_directory, "target"), classifyByFolder: false);

        FileOperationRecord record = Assert.Single(await _service.ExecuteIntakeAsync(preview));

        Assert.Equal(FileOperationStatus.Succeeded, record.Status);
        Assert.Empty(preview.FolderClassifications);
        ManagedFile target = Assert.IsType<ManagedFile>(_service.Catalog.FindFile(record.ResultFileId));
        Assert.True(target.Inbox);
        Assert.Empty(target.Collections);
        Assert.Empty(_service.Catalog.LoadCollections());
        Assert.Empty(LoadFolderMappings());
        Assert.Equal(!move, File.Exists(source));
    }

    [Fact]
    public async Task ExecuteIntakeAsync_DirectFileSelection_DoesNotClassifySourceOrTargetParent()
    {
        string source = WriteFile("selected/Project/Child/report.txt", "direct copy");
        FileOperationPlan preview = await _service.PreviewIntakeAsync([source], FileIntakeKind.Copy, Path.Combine(_directory, "target"));

        FileOperationRecord record = Assert.Single(await _service.ExecuteIntakeAsync(preview));

        Assert.Equal(FileOperationStatus.Succeeded, record.Status);
        Assert.Empty(preview.FolderClassifications);
        ManagedFile copy = Assert.IsType<ManagedFile>(_service.Catalog.FindFile(record.ResultFileId));
        Assert.True(copy.Inbox);
        Assert.Empty(copy.Collections);
        Assert.Empty(_service.Catalog.LoadCollections());
        Assert.Empty(LoadFolderMappings());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteIntakeAsync_PartialFailureSkipAndExclusion_ClassifiesOnlySuccessfulResult(bool move)
    {
        string root = Path.Combine(_directory, "selected", "Project");
        string success = WriteFile("selected/Project/Good/success.txt", "success");
        string missing = WriteFile("selected/Project/Missing/missing.txt", "missing");
        string skipped = WriteFile("selected/Project/Skipped/skip.txt", "original conflict");
        string excluded = WriteFile("selected/Project/Excluded/exclude.txt", "excluded");
        string target = Path.Combine(_directory, "target");
        string conflictTarget = WriteFile("target/Project/Skipped/skip.txt", "keep existing target");
        ManagedFile[] originalArray = [.. new[] { success, missing, skipped, excluded }.Select(path => _service.Catalog.RegisterFile(path))];
        FileOperationPlan preview = await _service.PreviewIntakeAsync([root], move ? FileIntakeKind.Move : FileIntakeKind.Copy, target);
        Assert.Single(preview.Steps, step => step.SourcePath == excluded).IsExcluded = true;
        File.Delete(missing);

        IReadOnlyList<FileOperationRecord> records = await _service.ExecuteIntakeAsync(preview);

        Assert.Equal(4, records.Count);
        Assert.Contains(records, record => record.SourcePath == missing && record.Status == FileOperationStatus.Failed);
        Assert.Contains(records, record => record.SourcePath == skipped && record.Status == FileOperationStatus.Skipped);
        Assert.Contains(records, record => record.SourcePath == excluded && record.Status == FileOperationStatus.Skipped);
        FileOperationRecord succeeded = Assert.Single(records, record => record.Status == FileOperationStatus.Succeeded);
        Assert.Equal(success, succeeded.SourcePath);
        ManagedFile result = Assert.IsType<ManagedFile>(_service.Catalog.FindFile(succeeded.ResultFileId));
        AssertCollections(result, "Project", "Project / Good");
        Assert.False(result.Inbox);
        Assert.Equal(2, _service.Catalog.LoadCollections().Count);
        Assert.Equal(2, LoadFolderMappings().Count);
        Assert.All(_service.Catalog.LoadCollections(), collection => Assert.Equal(1, collection.FileCount));
        Assert.All(originalArray.Where(file => !move || file.Path != success), original =>
        {
            ManagedFile unchanged = Assert.IsType<ManagedFile>(_service.Catalog.FindFile(original.Id));
            Assert.True(unchanged.Inbox);
            Assert.Empty(unchanged.Collections);
        });
        Assert.Equal("keep existing target", File.ReadAllText(conflictTarget));
        Assert.Equal("original conflict", File.ReadAllText(skipped));
        Assert.Equal("excluded", File.ReadAllText(excluded));
        Assert.False(File.Exists(Path.Combine(target, "Project", "Missing", "missing.txt")));
        Assert.False(File.Exists(Path.Combine(target, "Project", "Excluded", "exclude.txt")));
    }

    [Fact]
    public async Task ExecuteIntakeAsync_NoSuccessfulSteps_CreatesNoCollectionsOrMappings()
    {
        string source = WriteFile("selected/Project/missing.txt", "removed after preview");
        FileOperationPlan preview = await _service.PreviewIntakeAsync(
            [Path.GetDirectoryName(source)!], FileIntakeKind.Copy, Path.Combine(_directory, "target"));
        File.Delete(source);

        FileOperationRecord record = Assert.Single(await _service.ExecuteIntakeAsync(preview));

        Assert.Equal(FileOperationStatus.Failed, record.Status);
        Assert.Empty(_service.Catalog.LoadCollections());
        Assert.Empty(LoadFolderMappings());
        Assert.False(Directory.Exists(Path.Combine(_directory, "target")));
    }

    [Fact]
    public async Task ExecuteIntakeAsync_ClassificationFailsAfterCopy_ReportsDiskSuccessAndSeparateClassificationFailure()
    {
        string source = WriteFile("selected/Project/report.txt", "copy remains successful");
        ManagedFile original = RegisterWithMetadata(source);
        string metadataBefore = JsonSerializer.Serialize(original);
        TodoItem todoBefore = Assert.Single(_store.LoadTodos());
        string target = Path.Combine(_directory, "copies");
        FileOperationPlan preview = await _service.PreviewIntakeAsync([Path.GetDirectoryName(source)!], FileIntakeKind.Copy, target);
        bool hasCorruptedMapping = false;

        void CorruptMappingAfterCopy()
        {
            if (hasCorruptedMapping || !_service.Catalog.LoadOperations().Any(record => record.BatchId == preview.Id &&
                record.Kind == FileActionKind.Copy && record.Status == FileOperationStatus.Succeeded)) return;
            // 设置会再次触发 Changed；先标记，且仅在真实磁盘成功回执出现后注入分类故障。
            hasCorruptedMapping = true;
            _store.SetSetting(FolderCollectionSettingKey, "invalid dictionary");
        }

        IReadOnlyList<FileOperationRecord> records;
        _service.Changed += CorruptMappingAfterCopy;
        try
        {
            records = await _service.ExecuteIntakeAsync(preview);
        }
        finally
        {
            _service.Changed -= CorruptMappingAfterCopy;
        }

        Assert.True(hasCorruptedMapping);
        Assert.Equal(2, records.Count);
        FileOperationRecord copy = Assert.Single(records, record => record.Kind == FileActionKind.Copy);
        FileOperationRecord classification = Assert.Single(records, record => record.Kind == FileActionKind.ClassifyFolder);
        Assert.Equal(FileOperationStatus.Succeeded, copy.Status);
        Assert.Equal(FileOperationStatus.Failed, classification.Status);
        Assert.Contains("归类未完成", copy.Message);
        Assert.Contains("归类失败", classification.Message);
        Assert.Equal(copy.ResultFileId, classification.FileId);
        Assert.Equal(copy.ResultFileId, classification.ResultFileId);
        Assert.Equal(preview.Id, classification.BatchId);
        Assert.Equal("copy remains successful", File.ReadAllText(source));
        Assert.Equal("copy remains successful", File.ReadAllText(copy.TargetPath));
        Assert.Equal(copy.TargetPath, Assert.Single(Directory.GetFiles(target, "*", SearchOption.AllDirectories)));
        Assert.Single(_service.Catalog.LoadOperations(), record => record.BatchId == preview.Id && record.Kind == FileActionKind.Copy);
        Assert.Equal(metadataBefore, JsonSerializer.Serialize(FindFile(source)));
        Assert.Equal(todoBefore, Assert.Single(_store.LoadTodos()));
        ManagedFile copiedFile = Assert.IsType<ManagedFile>(_service.Catalog.FindFile(copy.ResultFileId));
        Assert.NotEqual(original.Id, copiedFile.Id);
        Assert.True(copiedFile.Inbox);
        Assert.Empty(copiedFile.Collections);
        Assert.Equal("Existing collection", Assert.Single(_service.Catalog.LoadCollections()).Name);
    }

    #endregion

    public void Dispose()
    {
        _service.Dispose();
        SqliteConnection.ClearAllPools();
        string allowedRoot = Path.Combine(Path.GetTempPath(), "TuantuanFolderClassificationTests");
        Assert.True(FilePathPolicy.IsPathWithin(_directory, allowedRoot));
        Assert.NotEqual(Path.GetFullPath(allowedRoot), Path.GetFullPath(_directory));
        if (Directory.Exists(_directory)) Directory.Delete(_directory, true);
    }

    #region 隔离数据与断言

    private string WriteFile(string relativePath, string contents)
    {
        string path = Path.Combine(_directory, relativePath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, contents);
        return path;
    }

    private ManagedFile FindFile(string path) => Assert.IsType<ManagedFile>(_service.Catalog.FindByPath(path));

    private Dictionary<string, string> LoadFolderMappings() => _store.GetSetting(FolderCollectionSettingKey, new Dictionary<string, string>());

    private void RestartService()
    {
        _service.Dispose();
        _store = new DataStore(Path.Combine(_directory, "state"));
        _store.Initialize();
        _service = new FileAssistantService(_store);
    }

    private ManagedFile RegisterWithMetadata(string path)
    {
        ManagedFile file = _service.Catalog.RegisterFile(path);
        FileCollection collection = _service.Catalog.CreateCollection("Existing collection");
        FileTag tag = _service.Catalog.CreateTag("Existing tag");
        _service.Catalog.SetCollection(file.Id, collection.Id, true);
        _service.Catalog.SetTag(file.Id, tag.Id, true);
        _service.Catalog.SetStarred(file.Id, true);
        _service.Catalog.SetNote(file.Id, "Keep the existing note");
        _service.Catalog.SetContentReadGranted(file.Id, true);
        var todo = new TodoItem { Title = "Existing todo", Details = "Keep the existing details", IsInProgress = true, Priority = 2 };
        _store.SaveTodo(todo);
        _service.Catalog.LinkItem(file.Id, FileLinkKind.Todo, todo.Id);
        return FindFile(path);
    }

    private static void AssertCollections(ManagedFile file, params string[] collectionNames) =>
        Assert.Equal(collectionNames.Order(StringComparer.Ordinal).ToArray(), file.Collections.Select(collection => collection.Name).Order(StringComparer.Ordinal).ToArray());

    private static void AssertMetadataPreserved(ManagedFile before, ManagedFile after)
    {
        Assert.Equal(before.Id, after.Id);
        Assert.Equal(before.Note, after.Note);
        Assert.Equal(before.Starred, after.Starred);
        Assert.Equal(before.ContentReadGranted, after.ContentReadGranted);
        Assert.Equal(before.Tags, after.Tags);
        Assert.Equal(before.Links, after.Links);
        Assert.All(before.Collections, original => Assert.Contains(after.Collections, collection => collection.Id == original.Id));
    }

    #endregion
}
