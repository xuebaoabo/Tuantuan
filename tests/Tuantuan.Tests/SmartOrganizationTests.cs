using System.Text.Json;
using Microsoft.Data.Sqlite;
using Tuantuan.Data;
using Tuantuan.Files;
using Xunit;

namespace Tuantuan.Tests;

/// <summary>智能整理的只读建议、软件内分类、显式移动与中断恢复；仅操作测试自建临时文件。</summary>
public sealed class SmartOrganizationTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "TuantuanSmartOrganizationTests", Guid.NewGuid().ToString("N"));
    private readonly DataStore _store;
    private readonly FileAssistantService _service;

    public SmartOrganizationTests()
    {
        Directory.CreateDirectory(_directory);
        _store = new DataStore(Path.Combine(_directory, "state"));
        _store.Initialize();
        _service = new FileAssistantService(_store);
    }

    [Fact]
    public async Task Analyze_ContentOptedIn_ClassifiesWithoutSavingContentPermissionsOrMetadata()
    {
        ManagedFile file = Register("in/a.txt", "采购合同。甲方、乙方确认合同条款及违约责任。");
        string before = JsonSerializer.Serialize(_service.Catalog.FindFile(file.Id));

        FileSmartOrganizationItem item = Assert.Single((await _service.AnalyzeSmartOrganizationAsync([file.Id], true)).Items);

        Assert.Equal("合同协议", item.CollectionName);
        Assert.Equal("商务资料", item.ParentCategoryPath);
        Assert.True(item.Suggestion.UsedContent);
        Assert.True(item.IsSelected);
        Assert.True(item.CanApply);
        Assert.Contains("临时读取", item.ContentStatus);
        Assert.Equal(before, JsonSerializer.Serialize(_service.Catalog.FindFile(file.Id)));
        Assert.Empty(_service.Catalog.LoadCollections());
        Assert.Empty(_service.Catalog.LoadRules());
        Assert.Empty(_service.Catalog.LoadOperations());
        Assert.Empty(_service.Catalog.LoadLocations());
        Assert.Equal("采购合同。甲方、乙方确认合同条款及违约责任。", File.ReadAllText(file.Path));
    }

    [Fact]
    public async Task Analyze_ContentOptedOut_DoesNotOpenBytesOrUseCachedContent()
    {
        ManagedFile file = Register("in/a.txt", "这是未授权读取的采购合同。");
        _service.Catalog.SetContentReadGranted(file.Id, true);
        _service.Catalog.SaveContent(file.Id, FileContentState.Ready, "采购合同。甲方乙方。违约责任。", sourceSize: file.Size, sourceModifiedUtc: file.ModifiedUtc);
        using var locked = new FileStream(file.Path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        FileSmartOrganizationAnalysis analysis = await _service.AnalyzeSmartOrganizationAsync([file.Id, file.Id], false);

        FileSmartOrganizationItem item = Assert.Single(analysis.Items);
        Assert.True(item.CanApply);
        Assert.False(item.Suggestion.UsedContent);
        Assert.Equal(FileSmartConfidence.Low, item.Suggestion.Confidence);
        Assert.False(item.IsSelected);
        Assert.Contains("未读取正文", item.ContentStatus);
        Assert.Empty(_service.Catalog.LoadCollections());
    }

    [Fact]
    public async Task Analyze_UnsupportedContent_FallsBackWithHonestReason()
    {
        ManagedFile file = Register("in/采购合同.jpg", "image placeholder");

        FileSmartOrganizationItem item = Assert.Single((await _service.AnalyzeSmartOrganizationAsync([file.Id], true)).Items);

        Assert.Equal("合同协议", item.CollectionName);
        Assert.False(item.Suggestion.UsedContent);
        Assert.Contains("不支持正文", item.ContentStatus);
        Assert.Contains("文件名", item.ContentStatus);
        Assert.True(item.CanApply);
    }

    [Fact]
    public async Task Analyze_MissingUnmanagedAndStaleSources_AreNotActionable()
    {
        ManagedFile missing = Register("in/采购合同.txt", "one");
        ManagedFile forgotten = Register("in/通信协议.txt", "two");
        ManagedFile changed = Register("in/发票.txt", "three");
        File.Delete(missing.Path);
        _service.Catalog.ForgetFile(forgotten.Id);
        File.AppendAllText(changed.Path, " changed since catalog snapshot");

        FileSmartOrganizationAnalysis analysis = await _service.AnalyzeSmartOrganizationAsync([missing.Id, forgotten.Id, changed.Id, "no-such-id"], true);

        Assert.Equal(4, analysis.Items.Count);
        Assert.All(analysis.Items, item => { Assert.False(item.CanApply); Assert.False(item.IsSelected); Assert.NotEmpty(item.Message); });
        Assert.Empty(_service.Catalog.LoadCollections());
    }

    [Fact]
    public async Task ApplyCollections_ReusesEditedNameAndPreservesDiskExistingMetadataAndItems()
    {
        ManagedFile file = Register("in/采购合同.txt", "原始文件字节");
        byte[] bytes = File.ReadAllBytes(file.Path);
        DateTime modified = File.GetLastWriteTimeUtc(file.Path);
        FileCollection old = _service.Catalog.CreateCollection("已有集合");
        FileCollection target = _service.Catalog.CreateCollection("商务");
        FileTag tag = _service.Catalog.CreateTag("仍保留");
        _service.Catalog.SetCollection(file.Id, old.Id, true);
        _service.Catalog.SetTag(file.Id, tag.Id, true);
        _service.Catalog.SetNote(file.Id, "原有备注");
        var todo = new TodoItem { Title = "原待办" };
        _store.SaveTodo(todo);
        _service.Catalog.LinkItem(file.Id, FileLinkKind.Todo, todo.Id);
        FileSmartOrganizationAnalysis analysis = await _service.AnalyzeSmartOrganizationAsync([file.Id], false);
        FileSmartOrganizationItem edited = Assert.Single(analysis.Items);
        edited.ParentCategoryPath = "";
        edited.CollectionName = " 商务 ";

        FileOperationRecord result = Assert.Single(await _service.ApplySmartCollectionsAsync(analysis));

        Assert.Equal(FileOperationStatus.Succeeded, result.Status);
        Assert.Equal(FileActionKind.SmartClassify, result.Kind);
        ManagedFile updated = _service.Catalog.FindFile(file.Id)!;
        Assert.Equal(new[] { old.Id, target.Id }.Order(), updated.Collections.Select(collection => collection.Id).Order());
        Assert.False(updated.Inbox);
        Assert.Equal("原有备注", updated.Note);
        Assert.Equal(tag.Id, Assert.Single(updated.Tags).Id);
        Assert.False(Assert.Single(_store.LoadTodos()).IsCompleted);
        Assert.Equal(todo.Id, Assert.Single(updated.Links).TargetId);
        Assert.Equal(file.Path, updated.Path);
        Assert.Equal(bytes, File.ReadAllBytes(file.Path));
        Assert.Equal(modified, File.GetLastWriteTimeUtc(file.Path));
        Assert.False(updated.ContentReadGranted);
        Assert.Empty(updated.ContentText);
        Assert.Equal(2, _service.Catalog.LoadCollections().Count);
    }

    [Fact]
    public async Task ApplyCollections_DeselectedAndChangedSources_DoNotCreateCollections()
    {
        ManagedFile excluded = Register("in/采购合同.txt", "one");
        ManagedFile stale = Register("in/通信协议.txt", "two");
        FileSmartOrganizationAnalysis analysis = await _service.AnalyzeSmartOrganizationAsync([excluded.Id, stale.Id], false);
        analysis.Items[0].IsSelected = false;
        File.AppendAllText(stale.Path, " changed after preview");

        FileOperationRecord record = Assert.Single(await _service.ApplySmartCollectionsAsync(analysis));

        Assert.Equal(stale.Id, record.FileId);
        Assert.Equal(FileOperationStatus.Failed, record.Status);
        Assert.Empty(_service.Catalog.LoadCollections());
        Assert.All(_service.Catalog.LoadFiles(), file => Assert.True(file.Inbox));
        Assert.Empty(_service.Catalog.LoadOperations(kind: FileActionKind.Move));
    }

    [Fact]
    public async Task ApplyCollections_ReplayAndResume_AreIdempotentAfterLaterUserEdits()
    {
        ManagedFile file = Register("in/采购合同.txt", "one");
        FileSmartOrganizationAnalysis analysis = await _service.AnalyzeSmartOrganizationAsync([file.Id], false);
        FileOperationRecord first = Assert.Single(await _service.ApplySmartCollectionsAsync(analysis));
        FileCollection collection = Assert.Single(_service.Catalog.FindFile(file.Id)!.Collections);
        _service.Catalog.SetCollection(file.Id, collection.Id, false);
        _service.Catalog.SetInbox(file.Id, true);

        FileOperationRecord replay = Assert.Single(await _service.ApplySmartCollectionsAsync(analysis));
        FileOperationRecord resumed = await _service.ResumeSmartClassificationAsync(first.Id);

        Assert.Equal(first.Id, replay.Id);
        Assert.Equal(first.Id, resumed.Id);
        Assert.Empty(_service.Catalog.FindFile(file.Id)!.Collections);
        Assert.True(_service.Catalog.FindFile(file.Id)!.Inbox);
        Assert.Single(_service.Catalog.LoadOperations(kind: FileActionKind.SmartClassify));
    }

    [Fact]
    public async Task ApplyCollections_CancelAfterFirstCommit_PreservesCompletedAndStopsFollowing()
    {
        ManagedFile first = Register("in/采购合同.txt", "one");
        ManagedFile second = Register("in/通信协议.txt", "two");
        FileSmartOrganizationAnalysis analysis = await _service.AnalyzeSmartOrganizationAsync([first.Id, second.Id], false);
        using var cancellation = new CancellationTokenSource();
        void CancelAfterCommit()
        {
            if (_service.Catalog.FindOperation(analysis.Items[0].Id + ":smart")?.Status == FileOperationStatus.Succeeded) cancellation.Cancel();
        }
        _store.Changed += CancelAfterCommit;
        try { await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _service.ApplySmartCollectionsAsync(analysis, cancellation.Token)); }
        finally { _store.Changed -= CancelAfterCommit; }

        Assert.False(_service.Catalog.FindFile(first.Id)!.Inbox);
        Assert.True(_service.Catalog.FindFile(second.Id)!.Inbox);
        Assert.Empty(_service.Catalog.FindFile(second.Id)!.Collections);
        Assert.Single(_service.Catalog.LoadOperations(kind: FileActionKind.SmartClassify));
        Assert.True(File.Exists(first.Path));
        Assert.True(File.Exists(second.Path));
        Assert.Equal("商务资料", Assert.Single(_service.LoadCollectionTree()).Name);
    }

    [Fact]
    public async Task ApplyCollections_PausedAfterFirstCommit_WaitsBeforeFollowingFile()
    {
        ManagedFile first = Register("in/采购合同.txt", "one");
        ManagedFile second = Register("in/通信协议.txt", "two");
        FileSmartOrganizationAnalysis analysis = await _service.AnalyzeSmartOrganizationAsync([first.Id, second.Id], false);
        var paused = new TaskCompletionSource<FileBackgroundTask>(TaskCreationOptions.RunContinuationsAsynchronously);
        void PauseAfterCommit()
        {
            if (paused.Task.IsCompleted || _service.Catalog.FindOperation(analysis.Items[0].Id + ":smart")?.Status != FileOperationStatus.Succeeded) return;
            FileBackgroundTask task = _service.Tasks.Last(task => !task.IsFinished);
            task.Pause();
            paused.TrySetResult(task);
        }
        _store.Changed += PauseAfterCommit;
        Task<IReadOnlyList<FileOperationRecord>> applying = _service.ApplySmartCollectionsAsync(analysis);
        try
        {
            FileBackgroundTask task = await paused.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await Task.Delay(180);
            Assert.False(applying.IsCompleted);
            Assert.True(task.IsPaused);
            Assert.False(_service.Catalog.FindFile(first.Id)!.Inbox);
            Assert.True(_service.Catalog.FindFile(second.Id)!.Inbox);
        }
        finally
        {
            _store.Changed -= PauseAfterCommit;
            if (paused.Task.IsCompletedSuccessfully) (await paused.Task).Resume();
            else _service.Tasks.Last(task => !task.IsFinished).Cancel();
            await applying;
        }
        Assert.False(_service.Catalog.FindFile(second.Id)!.Inbox);
        Assert.True(File.Exists(first.Path));
        Assert.True(File.Exists(second.Path));
    }

    [Fact]
    public async Task PreviewMoves_IsReadOnlyAndExecuteMovesOnlyConfirmedSelection()
    {
        ManagedFile first = Register("in/采购合同.txt", "one");
        ManagedFile second = Register("in/通信协议.txt", "two");
        FileSmartOrganizationAnalysis analysis = await _service.AnalyzeSmartOrganizationAsync([first.Id, second.Id], false);
        string root = Path.Combine(_directory, "target");

        FileOperationPlan plan = await _service.PreviewSmartMovesAsync(analysis, root);

        Assert.Equal(2, plan.Steps.Count);
        Assert.All(plan.Steps, step => Assert.Equal(FileOperationStatus.Ready, step.Status));
        Assert.False(Directory.Exists(root));
        Assert.Empty(_service.Catalog.LoadCollections());
        Assert.Empty(_service.Catalog.LoadOperations());
        Assert.True(File.Exists(first.Path));
        plan.Steps[1].IsExcluded = true;
        IReadOnlyList<FileOperationRecord> results = await _service.ExecuteSmartMovesAsync(analysis, plan);

        Assert.Equal(2, results.Count);
        Assert.Equal(FileOperationStatus.Succeeded, results[0].Status);
        Assert.Equal(FileOperationStatus.Skipped, results[1].Status);
        string expected = Path.Combine(root, "商务资料", "合同协议", "采购合同.txt");
        Assert.False(File.Exists(first.Path));
        Assert.Equal("one", File.ReadAllText(expected));
        ManagedFile updated = _service.Catalog.FindFile(first.Id)!;
        Assert.Equal(expected, updated.Path);
        Assert.Equal(Assert.Single(updated.Collections).Id, Assert.Single(Assert.Single(_service.LoadCollectionTree()).Children).Collection!.Id);
        Assert.False(updated.Inbox);
        Assert.Equal(second.Path, _service.Catalog.FindFile(second.Id)!.Path);
        Assert.True(File.Exists(second.Path));
        Assert.Empty(_service.Catalog.FindFile(second.Id)!.Collections);
        Assert.Single(_service.Catalog.LoadOperations(kind: FileActionKind.SmartClassify));
    }

    [Fact]
    public async Task ExecuteMoves_CancelAfterFirstMove_ClassifiesCompletedButDoesNotMoveFollowing()
    {
        ManagedFile first = Register("in/采购合同.txt", "one");
        ManagedFile second = Register("in/通信协议.txt", "two");
        FileSmartOrganizationAnalysis analysis = await _service.AnalyzeSmartOrganizationAsync([first.Id, second.Id], false);
        FileOperationPlan plan = await _service.PreviewSmartMovesAsync(analysis, Path.Combine(_directory, "target"));
        using var cancellation = new CancellationTokenSource();
        void CancelAfterMove()
        {
            if (_service.Catalog.FindOperation(plan.Steps[0].Id)?.Status == FileOperationStatus.Succeeded) cancellation.Cancel();
        }
        _store.Changed += CancelAfterMove;
        IReadOnlyList<FileOperationRecord> results;
        try { results = await _service.ExecuteSmartMovesAsync(analysis, plan, cancellation.Token); }
        finally { _store.Changed -= CancelAfterMove; }

        Assert.Equal(FileOperationStatus.Succeeded, results[0].Status);
        Assert.Equal(FileOperationStatus.Cancelled, results[1].Status);
        Assert.False(File.Exists(first.Path));
        Assert.Equal("one", File.ReadAllText(plan.Steps[0].TargetPath));
        Assert.False(_service.Catalog.FindFile(first.Id)!.Inbox);
        Assert.Single(_service.Catalog.FindFile(first.Id)!.Collections);
        Assert.Equal("two", File.ReadAllText(second.Path));
        Assert.True(_service.Catalog.FindFile(second.Id)!.Inbox);
        Assert.Empty(_service.Catalog.FindFile(second.Id)!.Collections);
        Assert.Equal(FileOperationStatus.Succeeded, _service.Catalog.FindOperation(plan.Steps[0].Id + ":smart")!.Status);
        Assert.Equal(FileOperationStatus.Cancelled, _service.Catalog.FindOperation(plan.Steps[1].Id + ":smart")!.Status);
        Assert.Equal("商务资料", Assert.Single(_service.LoadCollectionTree()).Name);
    }

    [Fact]
    public async Task ExecuteMoves_ReplayAfterLaterCollectionEdits_DoesNotMoveOrClassifyAgain()
    {
        ManagedFile file = Register("in/采购合同.txt", "one");
        FileSmartOrganizationAnalysis analysis = await _service.AnalyzeSmartOrganizationAsync([file.Id], false);
        FileOperationPlan plan = await _service.PreviewSmartMovesAsync(analysis, Path.Combine(_directory, "target"));
        FileOperationRecord first = Assert.Single(await _service.ExecuteSmartMovesAsync(analysis, plan));
        FileCollection collection = Assert.Single(_service.Catalog.FindFile(file.Id)!.Collections);
        _service.Catalog.SetCollection(file.Id, collection.Id, false);
        _service.Catalog.SetInbox(file.Id, true);

        FileOperationRecord replayed = Assert.Single(await _service.ExecuteSmartMovesAsync(analysis, plan));

        Assert.Equal(first.Id, replayed.Id);
        Assert.Equal(FileOperationStatus.Succeeded, replayed.Status);
        Assert.Empty(_service.Catalog.FindFile(file.Id)!.Collections);
        Assert.True(_service.Catalog.FindFile(file.Id)!.Inbox);
        Assert.Single(_service.Catalog.LoadOperations(kind: FileActionKind.Move));
        Assert.Single(_service.Catalog.LoadOperations(kind: FileActionKind.SmartClassify));
        Assert.Equal("one", File.ReadAllText(first.TargetPath));
        Assert.Single(Directory.GetFiles(Path.Combine(_directory, "target"), "*", SearchOption.AllDirectories));
    }

    [Theory]
    [InlineData("../escape")]
    [InlineData("C:\\outside")]
    [InlineData("foo\\..\\outside")]
    [InlineData("CON")]
    [InlineData("foo//bar")]
    [InlineData("foo/bar")]
    [InlineData("name.")]
    public async Task PreviewMoves_InvalidDirectoryCategory_DoesNotEscapeRoot(string name)
    {
        ManagedFile file = Register("in/采购合同.txt", "one");
        FileSmartOrganizationAnalysis analysis = await _service.AnalyzeSmartOrganizationAsync([file.Id], false);
        Assert.Single(analysis.Items).CollectionName = name;
        string root = Path.Combine(_directory, "target");

        FileOperationPlan preview = await _service.PreviewSmartMovesAsync(analysis, root);
        Assert.Equal(FileOperationStatus.Skipped, Assert.Single(preview.Steps).Status);
        FileOperationRecord record = Assert.Single(await _service.ExecuteSmartMovesAsync(analysis, preview));

        Assert.Equal(FileOperationStatus.Skipped, record.Status);
        Assert.True(File.Exists(file.Path));
        Assert.False(Directory.Exists(root));
        Assert.Empty(_service.Catalog.LoadCollections());
    }

    [Theory]
    [InlineData("Skip")]
    [InlineData("AppendNumber")]
    public async Task PreviewMoves_SameNamesAcrossSources_NeverOverwrite(string conflictName)
    {
        FileConflictPolicy conflict = Enum.Parse<FileConflictPolicy>(conflictName);
        ManagedFile first = Register("a/采购合同.txt", "first");
        ManagedFile second = Register("b/采购合同.txt", "second");
        FileSmartOrganizationAnalysis analysis = await _service.AnalyzeSmartOrganizationAsync([first.Id, second.Id], false);
        string root = Path.Combine(_directory, "target");

        FileOperationPlan plan = await _service.PreviewSmartMovesAsync(analysis, root, conflict);
        IReadOnlyList<FileOperationRecord> results = await _service.ExecuteSmartMovesAsync(analysis, plan);

        Assert.Equal(FileOperationStatus.Succeeded, results[0].Status);
        Assert.Equal("first", File.ReadAllText(results[0].TargetPath));
        if (conflict == FileConflictPolicy.Skip)
        {
            Assert.Equal(FileOperationStatus.Skipped, results[1].Status);
            Assert.Equal("second", File.ReadAllText(second.Path));
            Assert.Empty(_service.Catalog.FindFile(second.Id)!.Collections);
        }
        else
        {
            Assert.Equal(FileOperationStatus.Succeeded, results[1].Status);
            Assert.NotEqual(results[0].TargetPath, results[1].TargetPath);
            Assert.Equal("second", File.ReadAllText(results[1].TargetPath));
        }
    }

    [Fact]
    public async Task ExecuteMoves_ChangedPlanOrSource_IsRejectedWithoutClassifying()
    {
        ManagedFile file = Register("in/采购合同.txt", "one");
        FileSmartOrganizationAnalysis analysis = await _service.AnalyzeSmartOrganizationAsync([file.Id], false);
        FileOperationPlan plan = await _service.PreviewSmartMovesAsync(analysis, Path.Combine(_directory, "target"));
        FileOperationStep original = Assert.Single(plan.Steps);
        plan.Steps[0] = original with { TargetPath = Path.Combine(_directory, "unexpected.txt") };
        await Assert.ThrowsAsync<InvalidOperationException>(() => _service.ExecuteSmartMovesAsync(analysis, plan));
        plan.Steps[0] = original;
        File.AppendAllText(file.Path, " changed after final preview");

        IReadOnlyList<FileOperationRecord> results = await _service.ExecuteSmartMovesAsync(analysis, plan);

        Assert.Equal(FileOperationStatus.Failed, Assert.Single(results).Status);
        Assert.Empty(_service.Catalog.LoadCollections());
        Assert.True(File.Exists(file.Path));
        Assert.False(File.Exists(original.TargetPath));
        Assert.Equal(FileOperationStatus.Skipped, Assert.Single(_service.Catalog.LoadOperations(kind: FileActionKind.SmartClassify)).Status);
    }

    [Fact]
    public async Task ResumeClassification_InterruptedAfterSuccessfulMove_OnlyRepairsMetadata()
    {
        ManagedFile file = Register("in/采购合同.txt", "one");
        FileSmartOrganizationAnalysis analysis = await _service.AnalyzeSmartOrganizationAsync([file.Id], false);
        FileOperationPlan plan = await _service.PreviewSmartMovesAsync(analysis, Path.Combine(_directory, "target"));
        FileOperationStep step = Assert.Single(plan.Steps);
        var intent = new FileOperationRecord { Id = step.Id + ":smart", BatchId = plan.Id,
            FileId = file.Id, SourcePath = file.Path, TargetPath = step.TargetPath, SourceVersion = step.SourceVersion,
            Kind = FileActionKind.SmartClassify, Status = FileOperationStatus.Running,
            TargetValue = JsonSerializer.Serialize(new FileSmartClassificationIntent { DiskOperationId = step.Id,
                ParentCategoryPath = analysis.Items[0].ParentCategoryPath, CollectionName = analysis.Items[0].CollectionName }) };
        _service.Catalog.AppendOperation(intent);
        FileOperationRecord disk = Assert.Single(await _service.Operations.ExecuteAsync(plan));
        Assert.Equal(FileOperationStatus.Succeeded, disk.Status);
        Assert.Empty(_service.Catalog.LoadCollections());
        Assert.Equal(1, _service.Operations.RecoverInterruptedOperations());
        Assert.Equal(FileOperationStatus.NeedsReview, _service.Catalog.FindOperation(intent.Id)!.Status);
        Assert.Empty(await _service.Operations.RetryAsync([intent.Id]));
        await Assert.ThrowsAsync<InvalidOperationException>(() => _service.Operations.ReconcileOperationAsync(intent.Id));

        FileOperationRecord resumed = await _service.ResumeSmartClassificationAsync(intent.Id);

        Assert.Equal(FileOperationStatus.Succeeded, resumed.Status);
        Assert.Equal("合同协议", Assert.Single(Assert.Single(_service.LoadCollectionTree()).Children).Name);
        Assert.False(_service.Catalog.FindFile(file.Id)!.Inbox);
        Assert.Single(_service.Catalog.LoadOperations(kind: FileActionKind.Move));
        Assert.Equal("one", File.ReadAllText(step.TargetPath));
        Assert.False(File.Exists(file.Path));
        Assert.Single(Directory.GetFiles(Path.Combine(_directory, "target"), "*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task ResumeClassification_DiskNotSuccessfulOrForgotten_LeavesCollectionsUntouched()
    {
        ManagedFile file = Register("in/采购合同.txt", "one");
        FileSmartOrganizationAnalysis analysis = await _service.AnalyzeSmartOrganizationAsync([file.Id], false);
        FileOperationPlan plan = await _service.PreviewSmartMovesAsync(analysis, Path.Combine(_directory, "target"));
        FileOperationStep step = Assert.Single(plan.Steps);
        var intent = new FileOperationRecord { Id = step.Id + ":smart", BatchId = plan.Id,
            FileId = file.Id, SourcePath = file.Path, TargetPath = step.TargetPath, SourceVersion = step.SourceVersion,
            Kind = FileActionKind.SmartClassify, Status = FileOperationStatus.NeedsReview,
            TargetValue = JsonSerializer.Serialize(new FileSmartClassificationIntent { DiskOperationId = step.Id,
                ParentCategoryPath = analysis.Items[0].ParentCategoryPath, CollectionName = analysis.Items[0].CollectionName }) };
        _service.Catalog.AppendOperation(intent);

        await Assert.ThrowsAsync<InvalidOperationException>(() => _service.ResumeSmartClassificationAsync(intent.Id));
        Assert.True(File.Exists(file.Path));
        Assert.Empty(_service.Catalog.LoadCollections());
        await _service.Operations.ExecuteAsync(plan);
        _service.Catalog.ForgetFile(file.Id);
        await Assert.ThrowsAsync<IOException>(() => _service.ResumeSmartClassificationAsync(intent.Id));
        Assert.Empty(_service.Catalog.LoadCollections());
        Assert.False(_service.Catalog.FindFile(file.Id)!.IsManaged);
    }

    private ManagedFile Register(string relative, string text)
    {
        string path = Path.Combine(_directory, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return _service.Catalog.RegisterFile(path);
    }

    public void Dispose()
    {
        _service.Dispose();
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_directory)) Directory.Delete(_directory, true);
    }
}
