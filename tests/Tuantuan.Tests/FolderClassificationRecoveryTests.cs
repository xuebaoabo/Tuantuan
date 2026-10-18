using System.Text.Json;
using Microsoft.Data.Sqlite;
using Tuantuan.Data;
using Tuantuan.Files;
using Xunit;

namespace Tuantuan.Tests;

/// <summary>目录分类日志的持久恢复与重入边界；磁盘和数据库均限于测试自建临时目录。</summary>
public sealed class FolderClassificationRecoveryTests : IDisposable
{
    private const string FolderCollectionSettingKey = "files.folder-collections.v1";
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "TuantuanFolderRecoveryTests", Guid.NewGuid().ToString("N"));
    private DataStore _store;
    private FileAssistantService _service;

    public FolderClassificationRecoveryTests()
    {
        Directory.CreateDirectory(_directory);
        _store = new DataStore(Path.Combine(_directory, "state"));
        _store.Initialize();
        _service = new FileAssistantService(_store);
    }

    #region 已完成操作的幂等性

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteIntakeAsync_ReplayedJsonPlanAndCompletedResume_PreserveLaterUserMetadata(bool move)
    {
        string source = WriteFile("selected/Project/Child/report.txt", "one physical operation");
        string target = Path.Combine(_directory, "target");
        FileOperationPlan preview = await _service.PreviewIntakeAsync(
            [Path.Combine(_directory, "selected", "Project")], move ? FileIntakeKind.Move : FileIntakeKind.Copy, target);
        string savedPlan = JsonSerializer.Serialize(preview);

        FileOperationRecord disk = Assert.Single(await _service.ExecuteIntakeAsync(preview));
        Assert.Equal(FileOperationStatus.Succeeded, disk.Status);
        FileOperationRecord classification = FindOperation(disk.Id + ":folder");
        Assert.Equal(FileActionKind.ClassifyFolder, classification.Kind);
        Assert.Equal(FileOperationStatus.Succeeded, classification.Status);
        ManagedFile file = FindFile(disk.ResultFileId);
        Assert.Equal(2, file.Collections.Count);
        Assert.False(file.Inbox);
        foreach (FileCollection collection in file.Collections) _service.Catalog.SetCollection(file.Id, collection.Id, false);
        _service.Catalog.SetInbox(file.Id, true);
        string metadataAfterUserEdit = JsonSerializer.Serialize(FindFile(file.Id));
        RestartService();

        FileOperationPlan restoredPlan = Assert.IsType<FileOperationPlan>(JsonSerializer.Deserialize<FileOperationPlan>(savedPlan));
        FileOperationRecord replayed = Assert.Single(await _service.ExecuteIntakeAsync(restoredPlan));
        FileOperationRecord resumed = await _service.ResumeFolderClassificationAsync(classification.Id);

        Assert.Equal(disk.Id, replayed.Id);
        Assert.Equal(classification.Id, resumed.Id);
        Assert.Equal(FileOperationStatus.Succeeded, resumed.Status);
        Assert.Equal(metadataAfterUserEdit, JsonSerializer.Serialize(FindFile(file.Id)));
        Assert.Equal(disk.TargetPath, Assert.Single(Directory.GetFiles(target, "*", SearchOption.AllDirectories)));
        Assert.Equal("one physical operation", File.ReadAllText(disk.TargetPath));
        Assert.Equal(!move, File.Exists(source));
        Assert.Single(_service.Catalog.LoadOperations(), record => record.Kind == disk.Kind);
        Assert.Single(_service.Catalog.LoadOperations(), record => record.Kind == FileActionKind.ClassifyFolder);
    }

    [Theory]
    [InlineData("Failed")]
    [InlineData("NeedsReview")]
    public async Task ExecuteIntakeAsync_PendingClassificationReplay_RequiresExplicitMetadataResume(string statusName)
    {
        (FileOperationPlan preview, FileOperationRecord disk, FileOperationRecord intent) = await PrepareInterruptedClassificationAsync();
        FileOperationStatus status = Enum.Parse<FileOperationStatus>(statusName);
        _service.Catalog.AppendOperation(intent with { Status = status, Message = "归类等待明确恢复" });
        string savedPlan = JsonSerializer.Serialize(preview);
        FileOperationPlan restoredPlan = Assert.IsType<FileOperationPlan>(JsonSerializer.Deserialize<FileOperationPlan>(savedPlan));

        IReadOnlyList<FileOperationRecord> replayed = await _service.ExecuteIntakeAsync(restoredPlan);

        Assert.Equal(status, FindOperation(intent.Id).Status);
        Assert.Contains(replayed, record => record.Id == intent.Id && record.Status == status);
        Assert.Empty(FindFile(disk.ResultFileId).Collections);
        Assert.True(FindFile(disk.ResultFileId).Inbox);
        Assert.Empty(_service.Catalog.LoadCollections());
        Assert.Single(_service.Catalog.LoadOperations(), record => record.Kind == FileActionKind.Copy);

        FileOperationRecord resumed = await _service.ResumeFolderClassificationAsync(intent.Id);

        Assert.Equal(FileOperationStatus.Succeeded, resumed.Status);
        Assert.Equal(2, FindFile(disk.ResultFileId).Collections.Count);
        Assert.False(FindFile(disk.ResultFileId).Inbox);
        Assert.Equal(disk.TargetPath, Assert.Single(Directory.GetFiles(Path.Combine(_directory, "target"), "*", SearchOption.AllDirectories)));
    }

    #endregion

    #region 中断恢复与关联校验

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ResumeFolderClassificationAsync_InterruptedAfterDiskSuccess_RestoresOnlyMetadata(bool move)
    {
        (_, FileOperationRecord disk, FileOperationRecord intent) = await PrepareInterruptedClassificationAsync(move);
        Assert.Empty(FindFile(disk.ResultFileId).Collections);
        RestartService();

        Assert.Equal(1, _service.Operations.RecoverInterruptedOperations());
        Assert.Equal(FileOperationStatus.NeedsReview, FindOperation(intent.Id).Status);
        Assert.Empty(_service.Catalog.LoadCollections());
        FileOperationRecord recovered = await _service.ResumeFolderClassificationAsync(intent.Id);

        Assert.Equal(FileOperationStatus.Succeeded, recovered.Status);
        Assert.Equal(intent.Id, recovered.Id);
        Assert.Equal(disk.ResultFileId, recovered.ResultFileId);
        ManagedFile file = FindFile(disk.ResultFileId);
        Assert.Equal(["Project", "Project / Child"], file.Collections.Select(collection => collection.Name).Order(StringComparer.Ordinal));
        Assert.False(file.Inbox);
        FileOperationRecord existingDisk = FindOperation(disk.Id);
        Assert.Equal(FileOperationStatus.Succeeded, existingDisk.Status);
        Assert.Equal(disk.ResultFileId, existingDisk.ResultFileId);
        Assert.Equal(disk.SourcePath, existingDisk.SourcePath);
        Assert.Equal(disk.TargetPath, existingDisk.TargetPath);
        Assert.Equal(disk.SourceVersion, existingDisk.SourceVersion);
        Assert.Equal(disk.TargetVersion, existingDisk.TargetVersion);
        Assert.Single(_service.Catalog.LoadOperations(), record => record.Kind == disk.Kind);
        Assert.Single(_service.Catalog.LoadOperations(), record => record.Kind == FileActionKind.ClassifyFolder);
        Assert.Equal(disk.TargetPath, Assert.Single(Directory.GetFiles(Path.Combine(_directory, "target"), "*", SearchOption.AllDirectories)));
        Assert.Equal("recover the completed copy", File.ReadAllText(disk.TargetPath));
        Assert.Equal(!move, File.Exists(disk.SourcePath));
        Assert.Empty(_service.Catalog.LoadLocations());
        Assert.False(file.ContentReadGranted);
    }

    [Fact]
    public async Task ResumeFolderClassificationAsync_ReferenceFailureWithoutIntent_RequiresNewIntake()
    {
        string source = WriteFile("selected/Project/report.txt", "reference only");
        ManagedFile file = _service.Catalog.RegisterFile(source);
        FileOperationRecord referenceFailure = new()
        {
            Kind = FileActionKind.ClassifyFolder, FileId = file.Id, ResultFileId = file.Id,
            SourcePath = source, Status = FileOperationStatus.Failed, TargetValue = ""
        };
        _service.Catalog.AppendOperation(referenceFailure);

        InvalidOperationException exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => _service.ResumeFolderClassificationAsync(referenceFailure.Id));

        Assert.Contains("收纳", exception.Message);
        Assert.Empty(await _service.Operations.RetryAsync([referenceFailure.Id]));
        await Assert.ThrowsAsync<InvalidOperationException>(() => _service.Operations.ReconcileOperationAsync(referenceFailure.Id));
        Assert.Empty(FindFile(file.Id).Collections);
        Assert.True(FindFile(file.Id).Inbox);
        Assert.Empty(_service.Catalog.LoadCollections());
        Assert.Equal("reference only", File.ReadAllText(source));
        Assert.Single(_service.Catalog.LoadOperations());
    }

    [Theory]
    [InlineData("NeedsReview")]
    [InlineData("Failed")]
    [InlineData("Cancelled")]
    [InlineData("Skipped")]
    [InlineData("Undone")]
    [InlineData("Missing")]
    public async Task ResumeFolderClassificationAsync_DiskNotConfirmedSuccessful_RejectsWithoutClassification(string statusName)
    {
        (_, FileOperationRecord disk, FileOperationRecord intent) = await PrepareInterruptedClassificationAsync();
        if (statusName == "Missing")
        {
            FileFolderClassificationIntent payload = ReadIntent(intent);
            intent = intent with { TargetValue = JsonSerializer.Serialize(payload with { DiskOperationId = "missing-disk-operation" }) };
            _service.Catalog.AppendOperation(intent);
        }
        else _service.Catalog.AppendOperation(disk with { Status = Enum.Parse<FileOperationStatus>(statusName) });
        string diskBeforeResume = JsonSerializer.Serialize(FindOperation(disk.Id));

        InvalidOperationException exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => _service.ResumeFolderClassificationAsync(intent.Id));

        if (statusName == "NeedsReview") Assert.Contains("核对", exception.Message);
        Assert.Empty(FindFile(disk.ResultFileId).Collections);
        Assert.True(FindFile(disk.ResultFileId).Inbox);
        Assert.Empty(_service.Catalog.LoadCollections());
        Assert.NotEqual(FileOperationStatus.Succeeded, FindOperation(intent.Id).Status);
        Assert.Equal(diskBeforeResume, JsonSerializer.Serialize(FindOperation(disk.Id)));
        Assert.Equal("recover the completed copy", File.ReadAllText(disk.TargetPath));
        Assert.Single(_service.Catalog.LoadOperations(), record => record.Kind == FileActionKind.Copy);
    }

    [Theory]
    [InlineData("Empty")]
    [InlineData("Unknown")]
    [InlineData("Forgotten")]
    public async Task ResumeFolderClassificationAsync_InvalidResultIdentity_RejectsWithoutReactivatingFile(string invalidIdentity)
    {
        (_, FileOperationRecord disk, FileOperationRecord intent) = await PrepareInterruptedClassificationAsync();
        if (invalidIdentity == "Forgotten") _service.Catalog.ForgetFile(disk.ResultFileId);
        else _service.Catalog.AppendOperation(disk with { ResultFileId = invalidIdentity == "Empty" ? "" : "missing-file-identity" });
        string fileBeforeResume = JsonSerializer.Serialize(FindFile(disk.ResultFileId));

        await Assert.ThrowsAsync<InvalidOperationException>(() => _service.ResumeFolderClassificationAsync(intent.Id));

        Assert.Equal(fileBeforeResume, JsonSerializer.Serialize(FindFile(disk.ResultFileId)));
        Assert.Empty(_service.Catalog.LoadCollections());
        Assert.NotEqual(FileOperationStatus.Succeeded, FindOperation(intent.Id).Status);
        Assert.Equal("recover the completed copy", File.ReadAllText(disk.TargetPath));
        Assert.Single(_service.Catalog.LoadOperations(), record => record.Kind == FileActionKind.Copy);
    }

    [Fact]
    public async Task ResumeFolderClassificationAsync_ConcurrentBackgroundWork_WaitsForSharedGate()
    {
        (_, FileOperationRecord disk, FileOperationRecord intent) = await PrepareInterruptedClassificationAsync();
        TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<int> blocker = _service.RunBackgroundAsync("测试独占后台任务", async (_, _) =>
        {
            entered.SetResult();
            await release.Task;
            return 1;
        });
        await entered.Task;
        Task<FileOperationRecord>? resumed = null;
        try
        {
            resumed = _service.ResumeFolderClassificationAsync(intent.Id);
            Assert.False(resumed.IsCompleted);
            Assert.Empty(FindFile(disk.ResultFileId).Collections);
        }
        finally
        {
            release.TrySetResult();
            await blocker;
            if (resumed is not null) await resumed;
        }
        Assert.Equal(FileOperationStatus.Succeeded, FindOperation(intent.Id).Status);
    }

    [Fact]
    public async Task ResumeFolderClassificationAsync_MetadataFailure_CanRetryWithoutRepeatingDiskOperation()
    {
        (_, FileOperationRecord disk, FileOperationRecord intent) = await PrepareInterruptedClassificationAsync();
        _store.SetSetting(FolderCollectionSettingKey, "invalid directory mapping");

        FileOperationRecord failed = await _service.ResumeFolderClassificationAsync(intent.Id);

        Assert.Equal(FileOperationStatus.Failed, failed.Status);
        Assert.Equal(FileOperationStatus.Succeeded, FindOperation(disk.Id).Status);
        Assert.Empty(FindFile(disk.ResultFileId).Collections);
        _store.SetSetting(FolderCollectionSettingKey, new Dictionary<string, string>());
        FileOperationRecord recovered = await _service.ResumeFolderClassificationAsync(intent.Id);

        Assert.Equal(FileOperationStatus.Succeeded, recovered.Status);
        Assert.Equal(intent.Id, recovered.Id);
        Assert.False(FindFile(disk.ResultFileId).Inbox);
        Assert.Single(_service.Catalog.LoadOperations(), record => record.Kind == FileActionKind.Copy);
        Assert.Equal(disk.TargetPath, Assert.Single(Directory.GetFiles(Path.Combine(_directory, "target"), "*", SearchOption.AllDirectories)));
    }

    #endregion

    #region 持久顺序与未成功磁盘步骤

    [Fact]
    public async Task ExecuteIntakeAsync_DiskStarts_AlreadyHasPersistedRunningClassificationIntent()
    {
        string source = WriteFile("selected/Project/report.txt", "intent before disk");
        FileOperationPlan preview = await _service.PreviewIntakeAsync([Path.GetDirectoryName(source)!], FileIntakeKind.Copy, Path.Combine(_directory, "target"));
        FileOperationStep step = Assert.Single(preview.Steps);
        bool sawIntentBeforeDiskRecord = false;
        bool sawRunningDisk = false;
        bool diskStartedWithoutIntent = false;
        void ObservePersistence()
        {
            FileOperationRecord? disk = _service.Catalog.FindOperation(step.Id);
            FileOperationRecord? intent = _service.Catalog.FindOperation(step.Id + ":folder");
            if (disk is null && intent?.Status == FileOperationStatus.Running) sawIntentBeforeDiskRecord = true;
            if (disk?.Status != FileOperationStatus.Running) return;
            sawRunningDisk = true;
            if (intent?.Kind != FileActionKind.ClassifyFolder || intent.Status != FileOperationStatus.Running)
                diskStartedWithoutIntent = true;
        }
        _service.Changed += ObservePersistence;
        try { await _service.ExecuteIntakeAsync(preview); }
        finally { _service.Changed -= ObservePersistence; }

        Assert.True(sawIntentBeforeDiskRecord);
        Assert.True(sawRunningDisk);
        Assert.False(diskStartedWithoutIntent);
        FileFolderClassificationIntent savedIntent = ReadIntent(FindOperation(step.Id + ":folder"));
        Assert.Equal(step.Id, savedIntent.DiskOperationId);
        Assert.Equal(Assert.Single(preview.FolderClassifications), savedIntent.Classification);
    }

    [Theory]
    [InlineData("Failed")]
    [InlineData("Skipped")]
    [InlineData("NeedsReview")]
    public async Task ExecuteIntakeAsync_UnsuccessfulDiskStep_DoesNotCreateCollections(string statusName)
    {
        string source = WriteFile("selected/Project/report.txt", "unchanged source");
        FileOperationPlan preview = await _service.PreviewIntakeAsync([Path.GetDirectoryName(source)!], FileIntakeKind.Copy, Path.Combine(_directory, "target"));
        FileOperationStep step = Assert.Single(preview.Steps);
        if (statusName == "Failed") File.Delete(source);
        else if (statusName == "Skipped") step.IsExcluded = true;
        else _service.Catalog.AppendOperation(new FileOperationRecord
        {
            Id = step.Id, BatchId = preview.Id, Kind = step.Kind, SourcePath = step.SourcePath,
            TargetPath = step.TargetPath, SourceVersion = step.SourceVersion, Status = FileOperationStatus.NeedsReview
        });

        IReadOnlyList<FileOperationRecord> records = await _service.ExecuteIntakeAsync(preview);

        Assert.Equal(Enum.Parse<FileOperationStatus>(statusName), Assert.Single(records, record => record.Id == step.Id).Status);
        FileOperationStatus expectedClassification = statusName == "NeedsReview" ? FileOperationStatus.NeedsReview : FileOperationStatus.Skipped;
        Assert.Equal(expectedClassification, FindOperation(step.Id + ":folder").Status);
        Assert.Empty(_service.Catalog.LoadCollections());
        Assert.Empty(_store.GetSetting(FolderCollectionSettingKey, new Dictionary<string, string>()));
        Assert.False(File.Exists(step.TargetPath));
        Assert.All(_service.Catalog.LoadFiles(), file => Assert.Empty(file.Collections));
    }

    [Fact]
    public async Task ExecuteIntakeAsync_CancelAfterFirstSuccessfulCopy_ClassifiesOnlyCompletedTarget()
    {
        string first = WriteFile("selected/Project/First/first.txt", "first completed");
        string second = WriteFile("selected/Project/Second/second.txt", "second untouched");
        FileOperationPlan preview = await _service.PreviewIntakeAsync([Path.Combine(_directory, "selected", "Project")], FileIntakeKind.Copy, Path.Combine(_directory, "target"));
        preview.Steps.Sort((left, right) => StringComparer.Ordinal.Compare(left.SourcePath, right.SourcePath));
        using CancellationTokenSource cancellation = new();
        void CancelAfterDiskSuccess()
        {
            if (_service.Catalog.FindOperation(preview.Steps[0].Id)?.Status == FileOperationStatus.Succeeded) cancellation.Cancel();
        }
        _service.Changed += CancelAfterDiskSuccess;
        IReadOnlyList<FileOperationRecord> records;
        try { records = await _service.ExecuteIntakeAsync(preview, cancellation.Token); }
        finally { _service.Changed -= CancelAfterDiskSuccess; }

        Assert.True(cancellation.IsCancellationRequested);
        FileOperationRecord completed = Assert.Single(records, record => record.Kind == FileActionKind.Copy && record.Status == FileOperationStatus.Succeeded);
        FileOperationRecord cancelled = Assert.Single(records, record => record.Kind == FileActionKind.Copy && record.Status == FileOperationStatus.Cancelled);
        Assert.Equal(first, completed.SourcePath);
        Assert.Equal(second, cancelled.SourcePath);
        Assert.Equal(FileOperationStatus.Succeeded, FindOperation(completed.Id + ":folder").Status);
        Assert.Equal(FileOperationStatus.Cancelled, FindOperation(cancelled.Id + ":folder").Status);
        Assert.Equal(["Project", "Project / First"], FindFile(completed.ResultFileId).Collections.Select(collection => collection.Name).Order(StringComparer.Ordinal));
        Assert.DoesNotContain(_service.Catalog.LoadCollections(), collection => collection.Name.Contains("Second", StringComparison.Ordinal));
        Assert.False(FindFile(completed.ResultFileId).Inbox);
        Assert.False(File.Exists(cancelled.TargetPath));
        Assert.Equal("first completed", File.ReadAllText(first));
        Assert.Equal("second untouched", File.ReadAllText(second));
    }

    [Theory]
    [InlineData("Failed")]
    [InlineData("Cancelled")]
    [InlineData("NeedsReview")]
    public async Task Operations_ClassificationRecord_NeverReplaysItAsDiskAction(string statusName)
    {
        (_, FileOperationRecord disk, FileOperationRecord intent) = await PrepareInterruptedClassificationAsync();
        _service.Catalog.AppendOperation(intent with { Status = Enum.Parse<FileOperationStatus>(statusName) });
        string diskBeforeRetry = JsonSerializer.Serialize(FindOperation(disk.Id));

        Assert.Empty(await _service.Operations.RetryAsync([intent.Id]));
        await Assert.ThrowsAsync<InvalidOperationException>(() => _service.Operations.ReconcileOperationAsync(intent.Id));

        Assert.Equal(diskBeforeRetry, JsonSerializer.Serialize(FindOperation(disk.Id)));
        Assert.Empty(_service.Catalog.LoadCollections());
        Assert.Equal(2, _service.Catalog.LoadOperations().Count);
        Assert.Equal(disk.TargetPath, Assert.Single(Directory.GetFiles(Path.Combine(_directory, "target"), "*", SearchOption.AllDirectories)));
        Assert.Equal("recover the completed copy", File.ReadAllText(disk.TargetPath));
    }

    #endregion

    public void Dispose()
    {
        _service.Dispose();
        SqliteConnection.ClearAllPools();
        string allowedRoot = Path.Combine(Path.GetTempPath(), "TuantuanFolderRecoveryTests");
        Assert.True(FilePathPolicy.IsPathWithin(_directory, allowedRoot));
        Assert.NotEqual(Path.GetFullPath(allowedRoot), Path.GetFullPath(_directory));
        if (Directory.Exists(_directory)) Directory.Delete(_directory, true);
    }

    #region 隔离数据与持久日志准备

    private async Task<(FileOperationPlan Preview, FileOperationRecord Disk, FileOperationRecord Intent)> PrepareInterruptedClassificationAsync(bool move = false)
    {
        string source = WriteFile("selected/Project/Child/report.txt", "recover the completed copy");
        ManagedFile file = _service.Catalog.RegisterFile(source);
        FileOperationPlan preview = await _service.PreviewIntakeAsync([Path.Combine(_directory, "selected", "Project")],
            move ? FileIntakeKind.Move : FileIntakeKind.Copy, Path.Combine(_directory, "target"));
        FileOperationStep step = Assert.Single(preview.Steps);
        FileIntakeFolderClassification classification = Assert.Single(preview.FolderClassifications);
        FileOperationRecord intent = new()
        {
            Id = step.Id + ":folder", BatchId = preview.Id, FileId = file.Id,
            Kind = FileActionKind.ClassifyFolder, Status = FileOperationStatus.Running,
            SourcePath = step.SourcePath, TargetPath = step.TargetPath,
            TargetValue = JsonSerializer.Serialize(new FileFolderClassificationIntent { DiskOperationId = step.Id, Classification = classification })
        };
        // 只执行真实磁盘服务，模拟磁盘回执持久后、目录元数据提交前进程中断。
        _service.Catalog.AppendOperation(intent);
        FileOperationRecord disk = Assert.Single(await _service.Operations.ExecuteAsync(preview));
        Assert.Equal(FileOperationStatus.Succeeded, disk.Status);
        return (preview, disk, intent);
    }

    private string WriteFile(string relativePath, string contents)
    {
        string path = Path.Combine(_directory, relativePath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, contents);
        return path;
    }

    private ManagedFile FindFile(string id) => Assert.IsType<ManagedFile>(_service.Catalog.FindFile(id));

    private FileOperationRecord FindOperation(string id) => Assert.IsType<FileOperationRecord>(_service.Catalog.FindOperation(id));

    private static FileFolderClassificationIntent ReadIntent(FileOperationRecord record) =>
        Assert.IsType<FileFolderClassificationIntent>(JsonSerializer.Deserialize<FileFolderClassificationIntent>(record.TargetValue));

    private void RestartService()
    {
        _service.Dispose();
        _store = new DataStore(Path.Combine(_directory, "state"));
        _store.Initialize();
        _service = new FileAssistantService(_store);
    }

    #endregion
}
