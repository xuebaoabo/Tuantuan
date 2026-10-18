using System.Diagnostics;
using Tuantuan.Data;
using Tuantuan.Files;
using Xunit;

namespace Tuantuan.Tests;

/// <summary>仅以自有临时文件验证移除管理关系；不调用系统回收站或使用真实用户数据库。</summary>
public sealed class FileRemovalTests : IAsyncLifetime
{
    private readonly string _testDirectory = Path.Combine(Path.GetTempPath(), "TuantuanFileRemovalTests", Guid.NewGuid().ToString("N"));
    private readonly string _filesDirectory;
    private readonly DataStore _store;
    private readonly FileAssistantService _service;

    public FileRemovalTests()
    {
        _filesDirectory = Path.Combine(_testDirectory, "files");
        Directory.CreateDirectory(_filesDirectory);
        _store = new DataStore(Path.Combine(_testDirectory, "state"));
        _store.Initialize();
        _service = new FileAssistantService(_store);
    }

    public Task InitializeAsync() => Task.CompletedTask;

    [Fact]
    public async Task RemoveIntake_ReferenceWithClassificationsAndItems_PreservesOriginalAndRelationsAcrossRestart()
    {
        string path = WriteFile("原件.txt", "原件内容：不得移动、改名或回收。");
        byte[] originalBytes = File.ReadAllBytes(path);
        DateTime originalWriteTime = File.GetLastWriteTimeUtc(path);
        ManagedFile file = _service.Catalog.RegisterFile(path);
        FileCollection firstCollection = _service.Catalog.CreateCollection("工作资料");
        FileCollection secondCollection = _service.Catalog.CreateCollection("待报销");
        FileTag tag = _service.Catalog.CreateTag("保留关联");
        _service.Catalog.SetCollection(file.Id, firstCollection.Id, true);
        _service.Catalog.SetCollection(file.Id, secondCollection.Id, true);
        _service.Catalog.SetTag(file.Id, tag.Id, true);
        _service.Catalog.SetStarred(file.Id, true);
        _service.Catalog.SetNote(file.Id, "管理备注仍要保留");
        _service.Catalog.SetContentReadGranted(file.Id, true);
        Assert.True(_service.Catalog.SaveContent(file.Id, FileContentState.Ready, "可重建正文缓存", sourceSize: file.Size, sourceModifiedUtc: file.ModifiedUtc));
        var note = new Note { Title = "原有备忘", Body = "备忘正文" };
        var todo = new TodoItem { Title = "原有未完成待办", Details = "待办详情" };
        var reminder = new Reminder { Title = "原有提醒", DueUtc = new DateTimeOffset(2030, 1, 1, 12, 0, 0, TimeSpan.Zero) };
        _store.SaveNote(note);
        _store.SaveTodo(todo);
        _store.SaveReminder(reminder);
        _service.Catalog.LinkItem(file.Id, FileLinkKind.Note, note.Id);
        _service.Catalog.LinkItem(file.Id, FileLinkKind.Todo, todo.Id);
        _service.Catalog.LinkItem(file.Id, FileLinkKind.Reminder, reminder.Id);

        await _service.RemoveIntakeAsync([file.Id]);

        Assert.Equal(originalBytes, File.ReadAllBytes(path));
        Assert.Equal(originalWriteTime, File.GetLastWriteTimeUtc(path));
        Assert.Equal(path, _service.Catalog.FindFile(file.Id)!.Path);
        Assert.Empty(_service.Catalog.LoadFiles());
        Assert.Equal(0, _service.Catalog.CountFiles(new FileQuery { Starred = true }));
        Assert.All(_service.Catalog.LoadCollections(), collection => Assert.Equal(0, collection.FileCount));
        Assert.Equal(0, Assert.Single(_service.Catalog.LoadTags()).FileCount);

        var reopenedStore = new DataStore(_store.DataDirectory);
        reopenedStore.Initialize();
        var reopenedCatalog = new FileCatalog(reopenedStore);
        ManagedFile removed = reopenedCatalog.FindFile(file.Id)!;
        Assert.False(removed.IsManaged);
        Assert.False(removed.Missing);
        Assert.True(removed.Starred);
        Assert.Equal("管理备注仍要保留", removed.Note);
        Assert.Equal(2, removed.Collections.Count);
        Assert.Equal(tag.Id, Assert.Single(removed.Tags).Id);
        Assert.Equal(3, removed.Links.Count);
        Assert.Empty(removed.ContentText);
        Assert.False(removed.ContentReadGranted);
        Assert.Equal(FileContentState.Restricted, removed.ContentState);
        Assert.Equal(note.Id, Assert.Single(reopenedStore.LoadNotes()).Id);
        Assert.Equal("备忘正文", Assert.Single(reopenedStore.LoadNotes()).Body);
        Assert.Equal(todo.Id, Assert.Single(reopenedStore.LoadTodos()).Id);
        Assert.False(Assert.Single(reopenedStore.LoadTodos()).IsCompleted);
        Assert.Equal(reminder.Id, Assert.Single(reopenedStore.LoadReminders()).Id);
        Assert.True(Assert.Single(reopenedStore.LoadReminders()).IsEnabled);
        Assert.Equal(file.Id, Assert.Single(reopenedCatalog.LoadLinkedFiles(FileLinkKind.Note, note.Id)).Id);
        Assert.Equal(file.Id, Assert.Single(reopenedCatalog.LoadLinkedFiles(FileLinkKind.Todo, todo.Id)).Id);
        Assert.Equal(file.Id, Assert.Single(reopenedCatalog.LoadLinkedFiles(FileLinkKind.Reminder, reminder.Id)).Id);
        FileOperationRecord record = Assert.Single(reopenedCatalog.LoadOperations(kind: FileActionKind.Forget));
        Assert.Equal(FileOperationStatus.Succeeded, record.Status);
        Assert.Equal(path, record.SourcePath);
        Assert.False(record.CanUndo);
        Assert.Empty(reopenedCatalog.LoadOperations(kind: FileActionKind.Recycle));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RemoveIntake_AfterCopyOrMove_DoesNotUndoPriorDiskOperation(bool move)
    {
        FileIntakeKind intakeKind = move ? FileIntakeKind.Move : FileIntakeKind.Copy;
        string sourcePath = WriteFile("之前收纳.txt", "先前已确认的文件操作结果必须保留。");
        string destinationDirectory = Path.Combine(_testDirectory, "destination");
        Directory.CreateDirectory(destinationDirectory);
        FileOperationPlan preview = await _service.PreviewIntakeAsync([sourcePath], intakeKind, destinationDirectory);
        FileOperationRecord priorOperation = Assert.Single(await _service.ExecuteIntakeAsync(preview));
        Assert.Equal(FileOperationStatus.Succeeded, priorOperation.Status);
        ManagedFile managed = Assert.Single(_service.Catalog.LoadFiles());
        string destinationPath = Path.Combine(destinationDirectory, Path.GetFileName(sourcePath));
        Assert.Equal(destinationPath, managed.Path);
        byte[] destinationBytes = File.ReadAllBytes(destinationPath);

        await _service.RemoveIntakeAsync([managed.Id]);

        Assert.Equal(destinationBytes, File.ReadAllBytes(destinationPath));
        Assert.Equal(intakeKind == FileIntakeKind.Copy, File.Exists(sourcePath));
        Assert.Equal(destinationPath, _service.Catalog.FindFile(managed.Id)!.Path);
        Assert.False(_service.Catalog.FindFile(managed.Id)!.IsManaged);
        Assert.Equal(FileOperationStatus.Succeeded, _service.Catalog.FindOperation(priorOperation.Id)!.Status);
        Assert.DoesNotContain(_service.Catalog.LoadOperations(), operation => operation.Status == FileOperationStatus.Undone);
        Assert.Empty(_service.Catalog.LoadOperations(kind: FileActionKind.Recycle));
    }

    [Fact]
    public async Task RemoveIntake_ManagedDirectoryRescanKeepsRemoved_ExplicitIntakeRestoresOriginalIdentity()
    {
        string path = WriteFile("目录收纳.txt", "原来的内容");
        var location = new FileLocation { Path = _filesDirectory, CanIndexMetadata = true, CanReadContent = true };
        _service.Catalog.SaveLocation(location);
        await _service.ScanLocationAsync(location.Id);
        ManagedFile file = Assert.Single(_service.Catalog.LoadFiles());
        FileCollection collection = _service.Catalog.CreateCollection("重新收纳时恢复");
        _service.Catalog.ConfirmCollection(file.Id, collection.Id);
        _service.Catalog.SetNote(file.Id, "不能因扫描或再次收纳丢掉");
        _service.Catalog.SetStarred(file.Id, true);

        await _service.RemoveIntakeAsync([file.Id]);
        File.AppendAllText(path, "，移除后在外部更新");
        await _service.ScanLocationAsync(location.Id);

        ManagedFile stillRemoved = _service.Catalog.FindFile(file.Id)!;
        Assert.False(stillRemoved.IsManaged);
        Assert.Empty(stillRemoved.ContentText);
        Assert.Empty(_service.Catalog.LoadFiles());
        Assert.Equal(0, Assert.Single(_service.Catalog.LoadCollections()).FileCount);

        await _service.IntakeAsync([path]);

        ManagedFile restored = Assert.Single(_service.Catalog.LoadFiles());
        Assert.Equal(file.Id, restored.Id);
        Assert.Equal(path, restored.Path);
        Assert.Equal(collection.Id, Assert.Single(restored.Collections).Id);
        Assert.Equal("不能因扫描或再次收纳丢掉", restored.Note);
        Assert.True(restored.Starred);
        Assert.False(restored.Inbox);
        Assert.Equal(1, Assert.Single(_service.Catalog.LoadCollections()).FileCount);
        Assert.Equal(1, _service.Catalog.CountFiles(new FileQuery { Starred = true }));
        Assert.Equal("原来的内容，移除后在外部更新", File.ReadAllText(path));
    }

    [Fact]
    public async Task RemoveIntake_DuplicateRemovedAndUnknownIds_RecordsExplicitPerItemResultsWithoutTouchingFiles()
    {
        ManagedFile first = _service.Catalog.RegisterFile(WriteFile("重复选择.txt", "first"));
        ManagedFile alreadyRemoved = _service.Catalog.RegisterFile(WriteFile("先前已移除.txt", "second"));
        _service.Catalog.ForgetFile(alreadyRemoved.Id);
        const string unknownId = "test-unknown-file-id";

        await _service.RemoveIntakeAsync([first.Id, first.Id, alreadyRemoved.Id, unknownId]);

        IReadOnlyList<FileOperationRecord> records = _service.Catalog.LoadOperations(kind: FileActionKind.Forget);
        Assert.Equal(4, records.Count);
        Assert.Single(records, record => record.FileId == first.Id && record.Status == FileOperationStatus.Succeeded);
        Assert.Contains(records, record => record.FileId == first.Id && record.Status == FileOperationStatus.Skipped);
        Assert.Contains(records, record => record.FileId == alreadyRemoved.Id && record.Status == FileOperationStatus.Skipped);
        Assert.Contains(records, record => record.FileId == unknownId && record.Status is FileOperationStatus.Skipped or FileOperationStatus.Failed);
        Assert.All(records, record => Assert.False(string.IsNullOrWhiteSpace(record.Message)));
        Assert.Equal("first", File.ReadAllText(first.Path));
        Assert.Equal("second", File.ReadAllText(alreadyRemoved.Path));
        Assert.Null(_service.Catalog.FindFile(unknownId));
        Assert.Empty(_service.Catalog.LoadOperations(kind: FileActionKind.Recycle));
    }

    [Fact]
    public async Task RemoveIntake_CancelAfterFirstCommit_PreservesFinishedRemovalAndDoesNotChangeLaterFiles()
    {
        ManagedFile first = _service.Catalog.RegisterFile(WriteFile("cancel-1.txt", "one"));
        ManagedFile second = _service.Catalog.RegisterFile(WriteFile("cancel-2.txt", "two"));
        ManagedFile third = _service.Catalog.RegisterFile(WriteFile("cancel-3.txt", "three"));
        using var cancellation = new CancellationTokenSource();
        void CancelAfterCommittedRemoval()
        {
            if (!cancellation.IsCancellationRequested && _service.Catalog.FindFile(first.Id, includeContent: false)?.IsManaged == false)
                cancellation.Cancel();
        }
        _service.Catalog.Changed += CancelAfterCommittedRemoval;
        try
        {
            try { await _service.RemoveIntakeAsync([first.Id, second.Id, third.Id], cancellation.Token); }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        }
        finally { _service.Catalog.Changed -= CancelAfterCommittedRemoval; }

        Assert.True(cancellation.IsCancellationRequested);
        Assert.False(_service.Catalog.FindFile(first.Id)!.IsManaged);
        Assert.True(_service.Catalog.FindFile(second.Id)!.IsManaged);
        Assert.True(_service.Catalog.FindFile(third.Id)!.IsManaged);
        Assert.Equal("one", File.ReadAllText(first.Path));
        Assert.Equal("two", File.ReadAllText(second.Path));
        Assert.Equal("three", File.ReadAllText(third.Path));
        IReadOnlyList<FileOperationRecord> records = _service.Catalog.LoadOperations(kind: FileActionKind.Forget);
        Assert.Contains(records, record => record.FileId == first.Id && record.Status == FileOperationStatus.Succeeded);
        Assert.DoesNotContain(records, record => record.FileId != first.Id && record.Status == FileOperationStatus.Succeeded);
        Assert.Contains(records, record => record.Status == FileOperationStatus.Cancelled);
        Assert.Contains(_service.Tasks, task => task.IsFinished && task.Status.Contains("已取消", StringComparison.Ordinal));
    }

    [Fact]
    public async Task RemoveIntake_CancelWhileQueued_DoesNotRemoveAnyFile()
    {
        ManagedFile file = _service.Catalog.RegisterFile(WriteFile("still-queued.txt", "waiting"));
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<int> blocker = _service.RunBackgroundAsync("移除测试的受控前置任务", async (_, token) =>
        {
            entered.TrySetResult();
            await release.Task.WaitAsync(token);
            return 1;
        });
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        using var cancellation = new CancellationTokenSource();
        try
        {
            Task removal = _service.RemoveIntakeAsync([file.Id], cancellation.Token);
            cancellation.Cancel();
            try { await removal; }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        }
        finally
        {
            release.TrySetResult();
            await blocker;
        }

        Assert.True(_service.Catalog.FindFile(file.Id)!.IsManaged);
        Assert.Equal("waiting", File.ReadAllText(file.Path));
        Assert.DoesNotContain(_service.Catalog.LoadOperations(kind: FileActionKind.Forget), record => record.Status == FileOperationStatus.Succeeded);
    }

    [Fact]
    public async Task RemoveIntake_PauseAfterFirstCommit_WaitsBeforeNextFileAndCanContinue()
    {
        ManagedFile first = _service.Catalog.RegisterFile(WriteFile("pause-1.txt", "one"));
        ManagedFile second = _service.Catalog.RegisterFile(WriteFile("pause-2.txt", "two"));
        var paused = new TaskCompletionSource<FileBackgroundTask>(TaskCreationOptions.RunContinuationsAsynchronously);
        void PauseAfterCommittedRemoval()
        {
            if (paused.Task.IsCompleted || _service.Catalog.FindFile(first.Id, includeContent: false)?.IsManaged != false) return;
            FileBackgroundTask task = _service.Tasks.Last(item => !item.IsFinished);
            task.Pause();
            paused.TrySetResult(task);
        }
        _service.Catalog.Changed += PauseAfterCommittedRemoval;
        Task removal = _service.RemoveIntakeAsync([first.Id, second.Id]);
        try
        {
            FileBackgroundTask task = await paused.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await Task.Delay(180);
            Assert.False(removal.IsCompleted);
            Assert.False(_service.Catalog.FindFile(first.Id)!.IsManaged);
            Assert.True(_service.Catalog.FindFile(second.Id)!.IsManaged);
            Assert.True(task.IsPaused);
        }
        finally
        {
            _service.Catalog.Changed -= PauseAfterCommittedRemoval;
            if (paused.Task.IsCompletedSuccessfully) (await paused.Task).Resume();
            await removal;
        }

        Assert.False(_service.Catalog.FindFile(second.Id)!.IsManaged);
        Assert.Equal("one", File.ReadAllText(first.Path));
        Assert.Equal("two", File.ReadAllText(second.Path));
        Assert.Equal(2, _service.Catalog.LoadOperations(kind: FileActionKind.Forget, status: FileOperationStatus.Succeeded).Count);
    }

    private string WriteFile(string name, string content)
    {
        string path = Path.Combine(_filesDirectory, name);
        File.WriteAllText(path, content);
        return path;
    }

    public async Task DisposeAsync()
    {
        _service.Dispose();
        var stopwatch = Stopwatch.StartNew();
        while (_service.Tasks.Any(task => !task.IsFinished) && stopwatch.Elapsed < TimeSpan.FromSeconds(10)) await Task.Delay(25);
        Assert.All(_service.Tasks, task => Assert.True(task.IsFinished, "清理前后台任务必须停止。"));
        string fullPath = Path.GetFullPath(_testDirectory);
        Assert.True(FilePathPolicy.IsPathWithin(fullPath, Path.Combine(Path.GetTempPath(), "TuantuanFileRemovalTests")));
        if (Directory.Exists(fullPath)) Directory.Delete(fullPath, true);
    }
}
