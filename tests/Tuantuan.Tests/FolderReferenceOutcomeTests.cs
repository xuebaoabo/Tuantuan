using System.Diagnostics;
using Tuantuan.Data;
using Tuantuan.Files;
using Xunit;

namespace Tuantuan.Tests;

/// <summary>目录引用登记与归类分别成功或失败时，进度只计算实际处理的文件，不重复累加阶段结果。</summary>
public sealed class FolderReferenceOutcomeTests : IAsyncLifetime
{
    private readonly string _testDirectory = Path.Combine(Path.GetTempPath(), "TuantuanFolderReferenceOutcomeTests", Guid.NewGuid().ToString("N"));
    private readonly string _selectedDirectory;
    private readonly DataStore _store;
    private readonly FileAssistantService _service;
    private readonly List<FileReceipt> _receiptList = [];

    public FolderReferenceOutcomeTests()
    {
        _selectedDirectory = Path.Combine(_testDirectory, "selected");
        Directory.CreateDirectory(_selectedDirectory);
        _store = new DataStore(Path.Combine(_testDirectory, "state"));
        _store.Initialize();
        _service = new FileAssistantService(_store);
        _service.Receipt += receipt => _receiptList.Add(receipt);
    }

    public Task InitializeAsync() => Task.CompletedTask;

    [Fact]
    public async Task Intake_NewReferencesAndClassificationFailure_CountsEachFileOnceAndPersistsSeparateOutcomes()
    {
        string first = WriteFile("first.txt", "first original");
        string second = WriteFile("second.txt", "second original");
        _store.SetSetting("files.folder-collections.v1", "invalid directory mapping");

        await _service.IntakeAsync([_selectedDirectory]);

        Assert.Equal(2, _service.Catalog.CountFiles());
        Assert.All(_service.Catalog.LoadFiles(), file => { Assert.True(file.Inbox); Assert.Empty(file.Collections); });
        Assert.Equal("first original", File.ReadAllText(first));
        Assert.Equal("second original", File.ReadAllText(second));
        Assert.Equal(2, Assert.Single(_service.Tasks).Completed);
        FileOperationRecord[] references = _service.Catalog.LoadOperations(kind: FileActionKind.Reference)
            .Where(record => record.FileId.Length > 0).ToArray();
        Assert.Equal(2, references.Length);
        Assert.All(references, record => Assert.Equal(FileOperationStatus.Succeeded, record.Status));
        IReadOnlyList<FileOperationRecord> classificationFailures = _service.Catalog.LoadOperations(kind: FileActionKind.ClassifyFolder);
        Assert.Equal(2, classificationFailures.Count);
        Assert.All(classificationFailures, record =>
        {
            Assert.Equal(FileOperationStatus.Failed, record.Status);
            Assert.Equal(record.FileId, record.ResultFileId);
            Assert.Contains(record.FileId, references.Select(reference => reference.FileId));
            Assert.Contains("重试归类", record.Message);
        });
        FileReceipt receipt = Assert.Single(_receiptList);
        Assert.True(receipt.IsError);
        Assert.Contains("已处理 2 份", receipt.Message);
        Assert.Contains("新增 2", receipt.Message);
        Assert.Contains("引用失败 0", receipt.Message);
        Assert.Contains("归类失败 2", receipt.Message);

        var reopened = new DataStore(_store.DataDirectory);
        reopened.Initialize();
        var reopenedCatalog = new FileCatalog(reopened);
        Assert.Equal(2, reopenedCatalog.CountFiles());
        Assert.Equal(2, reopenedCatalog.LoadOperations(kind: FileActionKind.ClassifyFolder, status: FileOperationStatus.Failed).Count);
        Assert.DoesNotContain(reopenedCatalog.LoadOperations(kind: FileActionKind.Reference), record => record.Status == FileOperationStatus.Failed);
    }

    [Fact]
    public async Task Intake_ExistingReferenceClassificationFailure_DoesNotReportNewReferenceOrDoubleProgress()
    {
        string path = WriteFile("existing.txt", "existing original");
        ManagedFile original = _service.Catalog.RegisterFile(path);
        FileCollection collection = _service.Catalog.CreateCollection("已有归属");
        _service.Catalog.SetCollection(original.Id, collection.Id, true);
        _service.Catalog.SetNote(original.Id, "原管理备注");
        _store.SetSetting("files.folder-collections.v1", "invalid directory mapping");

        await _service.IntakeAsync([_selectedDirectory]);

        ManagedFile unchanged = Assert.Single(_service.Catalog.LoadFiles());
        Assert.Equal(original.Id, unchanged.Id);
        Assert.True(unchanged.Inbox);
        Assert.Equal("原管理备注", unchanged.Note);
        Assert.Equal(collection.Id, Assert.Single(unchanged.Collections).Id);
        Assert.Equal(1, Assert.Single(_service.Tasks).Completed);
        FileOperationRecord reference = Assert.Single(_service.Catalog.LoadOperations(kind: FileActionKind.Reference), record => record.FileId == original.Id);
        Assert.Equal(FileOperationStatus.Skipped, reference.Status);
        FileOperationRecord failure = Assert.Single(_service.Catalog.LoadOperations(kind: FileActionKind.ClassifyFolder));
        Assert.Equal(FileOperationStatus.Failed, failure.Status);
        Assert.Equal(original.Id, failure.FileId);
        FileReceipt receipt = Assert.Single(_receiptList);
        Assert.Contains("新增 0", receipt.Message);
        Assert.Contains("已存在 1", receipt.Message);
        Assert.Contains("引用失败 0", receipt.Message);
        Assert.Contains("归类失败 1", receipt.Message);
        Assert.Equal("existing original", File.ReadAllText(path));
    }

    [Fact]
    public async Task Intake_MissingInputAndClassificationFailure_ReportsRegistrationAndClassificationSeparately()
    {
        string path = WriteFile("accessible.txt", "accessible original");
        string missingPath = Path.Combine(_testDirectory, "absent.txt");
        _store.SetSetting("files.folder-collections.v1", "invalid directory mapping");

        await _service.IntakeAsync([_selectedDirectory, missingPath]);

        Assert.Equal(path, Assert.Single(_service.Catalog.LoadFiles()).Path);
        Assert.Equal(1, Assert.Single(_service.Tasks).Completed);
        FileOperationRecord registrationFailure = Assert.Single(_service.Catalog.LoadOperations(kind: FileActionKind.Reference, status: FileOperationStatus.Failed));
        Assert.Equal(missingPath, registrationFailure.SourcePath);
        Assert.Single(_service.Catalog.LoadOperations(kind: FileActionKind.ClassifyFolder, status: FileOperationStatus.Failed));
        FileReceipt receipt = Assert.Single(_receiptList);
        Assert.Contains("引用失败 1", receipt.Message);
        Assert.Contains("归类失败 1", receipt.Message);
        Assert.Contains("已处理 1 份", receipt.Message);
        Assert.Equal("accessible original", File.ReadAllText(path));
        Assert.False(File.Exists(missingPath));
    }

    [Fact]
    public async Task Intake_CancelAfterCommittedReference_KeepsCompletedPhasesAndAccurateCancellationCounts()
    {
        string first = WriteFile("first.txt", "one");
        string second = WriteFile("second.txt", "two");
        _store.SetSetting("files.folder-collections.v1", "invalid directory mapping");
        using var cancellation = new CancellationTokenSource();
        void CancelAfterReferenceCommit()
        {
            if (!cancellation.IsCancellationRequested && _service.Catalog.LoadOperations(kind: FileActionKind.Reference, status: FileOperationStatus.Succeeded)
                .Any(record => record.FileId.Length > 0)) cancellation.Cancel();
        }
        _service.Catalog.Changed += CancelAfterReferenceCommit;
        try
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _service.IntakeAsync([_selectedDirectory], cancellation.Token));
        }
        finally { _service.Catalog.Changed -= CancelAfterReferenceCommit; }

        Assert.Equal(1, _service.Catalog.CountFiles());
        Assert.Equal(1, Assert.Single(_service.Tasks).Completed);
        Assert.Single(_service.Catalog.LoadOperations(kind: FileActionKind.Reference, status: FileOperationStatus.Succeeded), record => record.FileId.Length > 0);
        Assert.Single(_service.Catalog.LoadOperations(kind: FileActionKind.ClassifyFolder, status: FileOperationStatus.Failed));
        FileOperationRecord cancelled = Assert.Single(_service.Catalog.LoadOperations(kind: FileActionKind.Reference, status: FileOperationStatus.Cancelled));
        Assert.Contains("已处理 1 份", cancelled.Message);
        Assert.Contains("新增 1", cancelled.Message);
        Assert.Contains("引用失败 0", cancelled.Message);
        Assert.Contains("归类失败 1", cancelled.Message);
        Assert.Equal("one", File.ReadAllText(first));
        Assert.Equal("two", File.ReadAllText(second));
    }

    private string WriteFile(string name, string content)
    {
        string path = Path.Combine(_selectedDirectory, name);
        File.WriteAllText(path, content);
        return path;
    }

    public async Task DisposeAsync()
    {
        _service.Dispose();
        var stopwatch = Stopwatch.StartNew();
        while (_service.Tasks.Any(task => !task.IsFinished) && stopwatch.Elapsed < TimeSpan.FromSeconds(10)) await Task.Delay(25);
        Assert.All(_service.Tasks, task => Assert.True(task.IsFinished));
        string fullPath = Path.GetFullPath(_testDirectory);
        Assert.True(FilePathPolicy.IsPathWithin(fullPath, Path.Combine(Path.GetTempPath(), "TuantuanFolderReferenceOutcomeTests")));
        if (Directory.Exists(fullPath)) Directory.Delete(fullPath, true);
    }
}
