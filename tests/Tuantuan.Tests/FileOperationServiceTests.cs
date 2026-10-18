using Microsoft.Data.Sqlite;
using Tuantuan.Data;
using Tuantuan.Files;
using Xunit;

namespace Tuantuan.Tests;

/// <summary>所有磁盘操作只触及本测试创建的独立临时目录；真实回收用例仅回收自己创建的极小测试文件。</summary>
public sealed class FileOperationServiceTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "TuantuanFileOperationTests", Guid.NewGuid().ToString("N"));
    private readonly FileCatalog _catalog;
    private readonly FileOperationService _operations;

    public FileOperationServiceTests()
    {
        DataStore store = new(Path.Combine(_directory, "database"));
        store.Initialize();
        _catalog = new FileCatalog(store);
        _operations = new FileOperationService(_catalog);
    }

    [Fact]
    public async Task ExecuteAsync_MoveAndUndo_PreservesIdentityAndRelationships()
    {
        ManagedFile original = AddFile("source/report.txt", "真实中文正文");
        FileCollection collection = _catalog.CreateCollection("文件集合");
        _catalog.SetCollection(original.Id, collection.Id, true);
        FileOperationPlan plan = await _operations.PreviewAsync([original], FileActionKind.Move, Path.Combine(_directory, "target"));
        FileOperationRecord move = Assert.Single(await _operations.ExecuteAsync(plan));
        Assert.True(move.Status == FileOperationStatus.Succeeded, move.Message + " Files: " + string.Join(" | ", Directory.GetFiles(_directory, "*", SearchOption.AllDirectories)));
        Assert.False(File.Exists(original.Path));
        Assert.Equal("真实中文正文", File.ReadAllText(move.TargetPath));
        ManagedFile moved = Assert.IsType<ManagedFile>(_catalog.FindFile(original.Id));
        Assert.Equal(move.TargetPath, moved.Path);
        Assert.Single(moved.Collections);
        FileOperationRecord undo = await _operations.UndoAsync(move.Id);
        Assert.Equal(FileOperationStatus.Succeeded, undo.Status);
        Assert.True(File.Exists(original.Path));
        Assert.Equal(original.Path, _catalog.FindFile(original.Id)!.Path);
    }

    [Fact]
    public async Task ExecuteAsync_Copy_CreatesSeparateIdentityAndNeverCopiesLinks()
    {
        ManagedFile original = AddFile("source/report.bin", new string('文', 2000));
        FileOperationPlan plan = await _operations.PreviewAsync([original], FileActionKind.Copy, Path.Combine(_directory, "copy"));
        FileOperationRecord copy = Assert.Single(await _operations.ExecuteAsync(plan));
        Assert.Equal(FileOperationStatus.Succeeded, copy.Status);
        Assert.True(File.Exists(original.Path));
        Assert.NotEqual(original.Id, copy.ResultFileId);
        Assert.Equal(File.ReadAllBytes(original.Path), File.ReadAllBytes(copy.TargetPath));
        Assert.Empty(_catalog.FindFile(copy.ResultFileId)!.Links);
        Assert.Equal(copy.Id, Assert.Single(await _operations.ExecuteAsync(plan)).Id);
        Assert.Equal(2, _catalog.LoadFiles().Count);
    }

    [Fact]
    public async Task ExecuteAsync_SourceChangedAfterPreview_LeavesBothPathsUntouched()
    {
        ManagedFile original = AddFile("source/report.txt", "first");
        FileOperationPlan plan = await _operations.PreviewAsync([original], FileActionKind.Move, Path.Combine(_directory, "target"));
        File.WriteAllText(original.Path, "other");
        File.SetLastWriteTimeUtc(original.Path, original.ModifiedUtc.UtcDateTime);
        FileOperationRecord result = Assert.Single(await _operations.ExecuteAsync(plan));
        Assert.Equal(FileOperationStatus.Failed, result.Status);
        Assert.Equal("other", File.ReadAllText(original.Path));
        Assert.False(File.Exists(plan.Steps[0].TargetPath));
    }

    [Fact]
    public async Task ExecuteAsync_TargetCreatedAfterPreview_NeverOverwrites()
    {
        ManagedFile original = AddFile("source/report.txt", "original");
        string destination = Path.Combine(_directory, "target");
        FileOperationPlan plan = await _operations.PreviewAsync([original], FileActionKind.Move, destination);
        Directory.CreateDirectory(destination);
        File.WriteAllText(plan.Steps[0].TargetPath, "later file");
        FileOperationRecord result = Assert.Single(await _operations.ExecuteAsync(plan));
        Assert.Equal(FileOperationStatus.Failed, result.Status);
        Assert.Equal("later file", File.ReadAllText(plan.Steps[0].TargetPath));
        Assert.True(File.Exists(original.Path));
    }

    [Fact]
    public async Task PreviewAsync_NumberedConflict_ReservesEachExtensionAndBatchName()
    {
        ManagedFile one = AddFile("one/report.md", "one");
        ManagedFile two = AddFile("two/report.md", "two");
        ManagedFile three = AddFile("three/report.pdf", "three");
        AddFile("target/report.md", "existing");
        AddFile("target/report (1).md", "existing numbered");
        FileOperationPlan plan = await _operations.PreviewAsync([one, two, three], FileActionKind.Copy, Path.Combine(_directory, "target"), FileConflictPolicy.AppendNumber);
        Assert.Equal(["report (2).md", "report (3).md", "report.pdf"], plan.Steps.Select(step => Path.GetFileName(step.TargetPath)));
        Assert.All(plan.Steps, step => Assert.Equal(FileOperationStatus.Ready, step.Status));
    }

    [Fact]
    public async Task PreviewAsync_RenameSortNumberDate_PreservesExtensions()
    {
        ManagedFile z = AddFile("source/z.md", "z");
        ManagedFile a = AddFile("source/a.txt", "a");
        FileOperationPlan plan = await _operations.PreviewAsync([z, a], FileActionKind.Rename, rename: new FileRenameOptions { Prefix = "prefix-", BaseName = "报告", IncludeNumber = true, NumberStart = 7, NumberWidth = 2, Suffix = "-done" });
        Assert.Equal(["prefix-报告07-done.txt", "prefix-报告08-done.md"], plan.Steps.Select(step => Path.GetFileName(step.TargetPath)));
        Assert.All(await _operations.ExecuteAsync(plan), record => Assert.Equal(FileOperationStatus.Succeeded, record.Status));
    }

    [Fact]
    public async Task UndoAsync_TargetModified_RejectsWithoutOverwriting()
    {
        ManagedFile file = AddFile("source/report.txt", "initial");
        FileOperationRecord move = Assert.Single(await _operations.ExecuteAsync(await _operations.PreviewAsync([file], FileActionKind.Move, Path.Combine(_directory, "target"))));
        Assert.Equal(FileOperationStatus.Succeeded, move.Status);
        File.WriteAllText(move.TargetPath, "edited");
        await Assert.ThrowsAsync<IOException>(() => _operations.UndoAsync(move.Id));
        Assert.Equal("edited", File.ReadAllText(move.TargetPath));
        Assert.False(File.Exists(file.Path));
    }

    [Fact]
    public async Task ExecuteAsync_CancelAfterFirstStep_DoesNotUndoOrRepeatCompletedCopy()
    {
        ManagedFile one = AddFile("source/one.txt", "one");
        ManagedFile two = AddFile("source/two.txt", "two");
        FileOperationPlan plan = await _operations.PreviewAsync([one, two], FileActionKind.Copy, Path.Combine(_directory, "target"));
        using CancellationTokenSource cancellation = new();
        int steps = 0;
        IReadOnlyList<FileOperationRecord> records = await _operations.ExecuteAsync(plan, cancellationToken: cancellation.Token, beforeStep: token => { if (++steps == 2) cancellation.Cancel(); return Task.CompletedTask; });
        Assert.Equal(FileOperationStatus.Succeeded, records[0].Status);
        Assert.Equal(FileOperationStatus.Cancelled, records[1].Status);
        Assert.True(File.Exists(records[0].TargetPath));
        Assert.False(File.Exists(records[1].TargetPath));
        IReadOnlyList<FileOperationRecord> retry = await _operations.RetryAsync(records.Select(record => record.Id));
        Assert.Single(retry);
        Assert.Equal(FileOperationStatus.Succeeded, retry[0].Status);
        Assert.Equal(4, _catalog.LoadFiles().Count);
    }

    [Fact]
    public async Task ReconcileOperationAsync_InterruptedCopy_RegistersExistingCopyWithoutReplay()
    {
        ManagedFile source = AddFile("source/report.txt", "retained");
        string target = Path.Combine(_directory, "target.txt");
        File.Copy(source.Path, target);
        FileOperationRecord interrupted = new() { Kind = FileActionKind.Copy, FileId = source.Id, SourcePath = source.Path, TargetPath = target, SourceVersion = await FileOperationService.CaptureVersionAsync(source.Path), Status = FileOperationStatus.Running };
        _catalog.AppendOperation(interrupted);
        Assert.Equal(1, _operations.RecoverInterruptedOperations());
        FileOperationRecord reconciled = await _operations.ReconcileOperationAsync(interrupted.Id);
        Assert.Equal(FileOperationStatus.Succeeded, reconciled.Status);
        Assert.Equal(target, _catalog.FindFile(reconciled.ResultFileId)!.Path);
        Assert.Single(await _operations.ExecuteAsync(new FileOperationPlan { Steps = [new FileOperationStep { Id = reconciled.Id }] }));
    }

    [Fact]
    public async Task ExecuteAsync_LocationPermissionRevokedAfterPreview_BlocksMove()
    {
        ManagedFile initial = AddFile("source/report.txt", "retained");
        FileLocation location = new() { Path = Path.GetDirectoryName(initial.Path)!, CanOrganizeManually = true };
        _catalog.SaveLocation(location);
        ManagedFile source = _catalog.RegisterFile(initial.Path, locationId: location.Id);
        FileOperationPlan plan = await _operations.PreviewAsync([source], FileActionKind.Move, Path.Combine(_directory, "target"));
        Assert.Equal(FileOperationStatus.Ready, plan.Steps[0].Status);
        _catalog.SaveLocation(location with { CanOrganizeManually = false });
        Assert.Equal(FileOperationStatus.Failed, Assert.Single(await _operations.ExecuteAsync(plan)).Status);
        Assert.True(File.Exists(source.Path));
    }

    [Fact]
    public async Task UndoAsync_MovedOutsideManagedLocation_RebindsLocationAndRestoresIdentity()
    {
        ManagedFile initial = AddFile("managed/report.txt", "content");
        FileLocation location = new() { Path = Path.GetDirectoryName(initial.Path)!, CanOrganizeManually = true };
        _catalog.SaveLocation(location);
        ManagedFile source = _catalog.RegisterFile(initial.Path, locationId: location.Id);
        FileOperationRecord move = Assert.Single(await _operations.ExecuteAsync(await _operations.PreviewAsync([source], FileActionKind.Move, Path.Combine(_directory, "target"))));
        Assert.True(move.Status == FileOperationStatus.Succeeded, move.Message);
        Assert.Null(_catalog.FindFile(source.Id)!.LocationId);
        FileOperationRecord undo = await _operations.UndoAsync(move.Id);
        Assert.True(undo.Status == FileOperationStatus.Succeeded, undo.Message);
        Assert.Equal(location.Id, _catalog.FindFile(source.Id)!.LocationId);
    }

    [Fact]
    [Trait("Category", "WindowsRecycleIntegration")]
    public async Task ExecuteAsync_RecycleTemporaryFile_UsesSystemRecycleWithoutPermanentDeleteFallback()
    {
        ManagedFile source = AddFile("recycle/Tuantuan-isolated-recycle-test.txt", "团团临时回收集成测试，不含用户内容。");
        FileOperationPlan plan = await _operations.PreviewAsync([source], FileActionKind.Recycle);
        FileOperationRecord record = Assert.Single(await _operations.ExecuteAsync(plan));
        Assert.True(record.Status == FileOperationStatus.Succeeded, record.Message);
        Assert.False(File.Exists(source.Path));
        Assert.True(_catalog.FindFile(source.Id)!.Missing);
        Assert.False(record.CanUndo);
    }

    private ManagedFile AddFile(string relativePath, string contents)
    {
        string path = Path.Combine(_directory, relativePath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, contents);
        return _catalog.RegisterFile(path);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_directory)) Directory.Delete(_directory, true);
    }
}
