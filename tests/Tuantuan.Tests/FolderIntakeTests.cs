using System.Diagnostics;
using System.Text;
using Microsoft.Data.Sqlite;
using Tuantuan.Data;
using Tuantuan.Files;
using Xunit;

namespace Tuantuan.Tests;

/// <summary>目录收纳的范围、权限及磁盘行为；所有来源、目标和链接均由本测试在独立临时目录创建。</summary>
public sealed class FolderIntakeTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "TuantuanFolderIntakeTests", Guid.NewGuid().ToString("N"));
    private readonly List<string> _junctionPathList = [];
    private readonly FileAssistantService _service;

    public FolderIntakeTests()
    {
        Directory.CreateDirectory(_directory);
        var store = new DataStore(Path.Combine(_directory, "state"));
        store.Initialize();
        _service = new FileAssistantService(store);
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 3)]
    public async Task IntakeAsync_Directory_RespectsRecursiveChoiceWithoutExpandingPermissions(bool includeSubdirectories, int expectedCount)
    {
        string root = Path.Combine(_directory, "selected");
        WriteFile("selected/root.txt", "root secret");
        WriteFile("selected/child/nested.txt", "nested secret");
        WriteFile("selected/child/deep/leaf.txt", "deep secret");
        string outside = WriteFile("outside.txt", "unselected secret");

        await _service.IntakeAsync([root], includeSubdirectories: includeSubdirectories, classifyByFolder: false);

        IReadOnlyList<ManagedFile> files = _service.Catalog.LoadFiles();
        Assert.Equal(expectedCount, files.Count);
        Assert.Null(_service.Catalog.FindByPath(root));
        Assert.Null(_service.Catalog.FindByPath(outside));
        Assert.Empty(_service.Catalog.LoadLocations());
        Assert.All(files, file =>
        {
            Assert.True(file.Inbox);
            Assert.Equal(FileIntakeKind.Reference, file.IntakeKind);
            Assert.Null(file.LocationId);
            Assert.False(file.ContentReadGranted);
            Assert.False(_service.CanReadContent(file));
            Assert.Equal(FileContentState.NotExtracted, file.ContentState);
            Assert.Empty(file.ContentText);
            Assert.True(File.Exists(file.Path));
        });
    }

    [Fact]
    public async Task IntakeAsync_MixedRepeatedAndOverlappingPaths_RegistersEachFileOnce()
    {
        string root = Path.Combine(_directory, "selected");
        string child = Path.Combine(root, "child");
        string first = WriteFile("selected/one.txt", "one");
        string second = WriteFile("selected/child/two.txt", "two");
        string loose = WriteFile("loose.txt", "loose");

        await _service.IntakeAsync([second, child, root, root.ToUpperInvariant(), Path.Combine(root, "."), first, loose, loose]);

        Assert.Equal(3, _service.Catalog.CountFiles());
        IReadOnlyList<FileOperationRecord> records = _service.Catalog.LoadOperations();
        FileOperationRecord[] fileRecords = records.Where(record => record.FileId.Length > 0).ToArray();
        Assert.Equal(3, fileRecords.Length);
        Assert.All(fileRecords, record => Assert.Equal(FileOperationStatus.Succeeded, record.Status));
        Assert.Equal(3, fileRecords.Select(record => record.SourcePath).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Contains(records, record => record.FileId.Length == 0 && record.SourcePath == root && record.Message.Contains("目录内发现 2 份文件", StringComparison.Ordinal));
    }

    [Fact]
    public async Task IntakeAsync_EmptyAndMissingDirectories_ReportOutcomesAndContinueValidRoot()
    {
        string empty = Directory.CreateDirectory(Path.Combine(_directory, "empty")).FullName;
        string missing = Path.Combine(_directory, "missing");
        string source = WriteFile("selected/valid.txt", "valid");

        await _service.IntakeAsync([empty, missing, Path.GetDirectoryName(source)!]);

        Assert.Equal(source, Assert.Single(_service.Catalog.LoadFiles()).Path);
        IReadOnlyList<FileOperationRecord> records = _service.Catalog.LoadOperations();
        Assert.Contains(records, record => record.SourcePath == empty && record.Status is FileOperationStatus.Skipped or FileOperationStatus.Failed);
        Assert.Contains(records, record => record.SourcePath == missing && record.Status is FileOperationStatus.Skipped or FileOperationStatus.Failed);
        Assert.Contains(records, record => record.SourcePath == source && record.Status == FileOperationStatus.Succeeded);
        Assert.All(records.Where(record => record.Status != FileOperationStatus.Succeeded), record => Assert.False(string.IsNullOrWhiteSpace(record.Message)));
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 2)]
    public async Task PreviewIntakeAsync_Directory_RespectsRecursiveChoiceAndDoesNotCreateTarget(bool includeSubdirectories, int expectedCount)
    {
        string root = Path.Combine(_directory, "selected");
        WriteFile("selected/root.txt", "root");
        WriteFile("selected/child/nested.txt", "nested");
        string target = Path.Combine(_directory, "copies");

        FileOperationPlan plan = await _service.PreviewIntakeAsync([root], FileIntakeKind.Copy, target, includeSubdirectories: includeSubdirectories);

        Assert.Equal(expectedCount, plan.Steps.Count);
        Assert.All(plan.Steps, step =>
        {
            Assert.Equal(FileOperationStatus.Ready, step.Status);
            Assert.Equal(Path.Combine(target, "selected", Path.GetRelativePath(root, step.SourcePath)), step.TargetPath);
        });
        Assert.False(Directory.Exists(target));
        Assert.Empty(_service.Catalog.LoadFiles());
        Assert.Empty(_service.Catalog.LoadLocations());
        Assert.Empty(_service.Catalog.LoadOperations());
    }

    [Fact]
    public async Task PreviewIntakeAsync_OverlappingRootsAndExplicitFiles_PreservesOutermostSelectedHierarchy()
    {
        string root = Path.Combine(_directory, "selected");
        string child = Path.Combine(root, "child");
        string first = WriteFile("selected/root.txt", "root");
        string nested = WriteFile("selected/child/nested.txt", "nested");
        string loose = WriteFile("loose.txt", "loose");
        string target = Path.Combine(_directory, "copies");

        FileOperationPlan plan = await _service.PreviewIntakeAsync(
            [nested, child, root, Path.Combine(root, "."), root.ToUpperInvariant(), first, loose], FileIntakeKind.Copy, target);

        Assert.Equal(3, plan.Steps.Count);
        Assert.Equal(Path.Combine(target, "selected", "child", "nested.txt"), Assert.Single(plan.Steps, step => step.SourcePath == nested).TargetPath);
        Assert.Equal(Path.Combine(target, "selected", "root.txt"), Assert.Single(plan.Steps, step => step.SourcePath == first).TargetPath);
        Assert.Equal(Path.Combine(target, "loose.txt"), Assert.Single(plan.Steps, step => step.SourcePath == loose).TargetPath);
        Assert.All(plan.Steps, step => Assert.Equal(FileOperationStatus.Ready, step.Status));
    }

    [Fact]
    public async Task ExecuteIntakeAsync_CopyDirectory_PreservesHierarchyAndIndependentFileIdentity()
    {
        string root = Path.Combine(_directory, "selected");
        string originalPath = WriteFile("selected/child/report.txt", "retained original");
        string secondPath = WriteFile("selected/other/report.txt", "different content");
        ManagedFile original = _service.Catalog.RegisterFile(originalPath);
        FileCollection collection = _service.Catalog.CreateCollection("source only");
        _service.Catalog.SetCollection(original.Id, collection.Id, true);
        _service.CreateLinkedItem(original.Id, FileLinkKind.Todo, "original task");
        _service.Catalog.SetContentReadGranted(original.Id, true);
        string target = Path.Combine(_directory, "copies");
        FileOperationPlan plan = await _service.PreviewIntakeAsync([root], FileIntakeKind.Copy, target, classifyByFolder: false);

        IReadOnlyList<FileOperationRecord> records = await _service.ExecuteIntakeAsync(plan);

        Assert.Equal(2, records.Count);
        Assert.All(records, record =>
        {
            Assert.Equal(FileOperationStatus.Succeeded, record.Status);
            Assert.True(File.Exists(record.SourcePath));
            Assert.Equal(File.ReadAllText(record.SourcePath), File.ReadAllText(record.TargetPath));
            ManagedFile copy = Assert.IsType<ManagedFile>(_service.Catalog.FindFile(record.ResultFileId));
            Assert.NotEqual(record.FileId, copy.Id);
            Assert.Equal(FileIntakeKind.Copy, copy.IntakeKind);
            Assert.Empty(copy.Collections);
            Assert.Empty(copy.Links);
            Assert.False(copy.ContentReadGranted);
        });
        Assert.Equal(originalPath, _service.Catalog.FindFile(original.Id)!.Path);
        Assert.Single(_service.Catalog.FindFile(original.Id)!.Links);
        Assert.False(_service.Catalog.FindByPath(secondPath)!.IsManaged);
        Assert.True(File.Exists(Path.Combine(target, "selected", "child", "report.txt")));
        Assert.True(File.Exists(Path.Combine(target, "selected", "other", "report.txt")));
        Assert.Equal(3, _service.Catalog.CountFiles());
        Assert.Empty(_service.Catalog.LoadLocations());
    }

    [Fact]
    public async Task ExecuteIntakeAsync_MoveDirectory_PreservesHierarchyAndExistingIdentity()
    {
        string path = WriteFile("selected/child/report.txt", "move me");
        ManagedFile original = _service.Catalog.RegisterFile(path);
        _service.CreateLinkedItem(original.Id, FileLinkKind.Todo, "preserved task");
        string target = Path.Combine(_directory, "moved");
        FileOperationPlan plan = await _service.PreviewIntakeAsync([Path.Combine(_directory, "selected")], FileIntakeKind.Move, target);

        FileOperationRecord record = Assert.Single(await _service.ExecuteIntakeAsync(plan));

        Assert.Equal(FileOperationStatus.Succeeded, record.Status);
        Assert.False(File.Exists(path));
        Assert.Equal(Path.Combine(target, "selected", "child", "report.txt"), record.TargetPath);
        Assert.Equal("move me", File.ReadAllText(record.TargetPath));
        Assert.Equal(original.Id, record.ResultFileId);
        Assert.Single(_service.Catalog.FindFile(original.Id)!.Links);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PreviewIntakeAsync_TargetInsideSelectedRoot_SkipsRootWithoutExpandingIt(bool useNestedTarget)
    {
        string root = Path.Combine(_directory, "selected");
        string source = WriteFile("selected/child/report.txt", "untouched");
        string target = useNestedTarget ? Path.Combine(root, "copies") : root;

        FileOperationPlan plan = await _service.PreviewIntakeAsync([root], FileIntakeKind.Copy, target);

        FileOperationStep skipped = Assert.Single(plan.Steps);
        Assert.Equal(root, skipped.SourcePath);
        Assert.Equal(FileOperationStatus.Skipped, skipped.Status);
        Assert.False(string.IsNullOrWhiteSpace(skipped.Message));
        Assert.Equal("untouched", File.ReadAllText(source));
        Assert.Empty(_service.Catalog.LoadFiles());
        Assert.False(Directory.Exists(Path.Combine(root, "copies")));
    }

    [Fact]
    public async Task ExecuteIntakeAsync_MissingFolderMemberAfterPreview_ReportsFailureAndCopiesOtherMembers()
    {
        string first = WriteFile("selected/child/first.txt", "first");
        string second = WriteFile("selected/child/second.txt", "second");
        string empty = Directory.CreateDirectory(Path.Combine(_directory, "empty")).FullName;
        string missing = Path.Combine(_directory, "missing");
        string target = Path.Combine(_directory, "copies");
        FileOperationPlan plan = await _service.PreviewIntakeAsync([Path.Combine(_directory, "selected"), empty, missing], FileIntakeKind.Copy, target);
        File.Delete(first);

        IReadOnlyList<FileOperationRecord> records = await _service.ExecuteIntakeAsync(plan);

        Assert.Contains(records, record => record.SourcePath == first && record.Status == FileOperationStatus.Failed);
        Assert.Contains(records, record => record.SourcePath == second && record.Status == FileOperationStatus.Succeeded);
        Assert.Contains(records, record => record.SourcePath == empty && record.Status == FileOperationStatus.Skipped);
        Assert.Contains(records, record => record.SourcePath == missing && record.Status == FileOperationStatus.Skipped);
        Assert.Equal("second", File.ReadAllText(Path.Combine(target, "selected", "child", "second.txt")));
        Assert.False(File.Exists(Path.Combine(target, "selected", "child", "first.txt")));
    }

    [Fact]
    public async Task IntakeAsync_DirectoryJunctionAndExplicitDescendant_RejectsLinkBoundary()
    {
        string root = Path.Combine(_directory, "selected");
        string ordinary = WriteFile("selected/ordinary.txt", "ordinary");
        string outside = WriteFile("outside/secret.txt", "outside selected root");
        string junction = await CreateJunctionAsync("selected/linked", Path.GetDirectoryName(outside)!);
        string linkedFile = Path.Combine(junction, "secret.txt");

        await _service.IntakeAsync([root]);
        await _service.IntakeAsync([linkedFile]);

        Assert.Equal(ordinary, Assert.Single(_service.Catalog.LoadFiles()).Path);
        Assert.Null(_service.Catalog.FindByPath(outside));
        Assert.Null(_service.Catalog.FindByPath(linkedFile));
        Assert.Contains(_service.Catalog.LoadOperations(), record => record.SourcePath == junction && record.Status is FileOperationStatus.Skipped or FileOperationStatus.Failed);
        Assert.Contains(_service.Catalog.LoadOperations(), record => record.SourcePath == linkedFile && record.Status is FileOperationStatus.Skipped or FileOperationStatus.Failed);
        Assert.Equal("outside selected root", File.ReadAllText(outside));
    }

    [Fact]
    public async Task PreviewIntakeAsync_DirectoryJunctionAndExplicitDescendant_ContainsNoActionBeyondLinkBoundary()
    {
        string root = Path.Combine(_directory, "selected");
        string ordinary = WriteFile("selected/ordinary.txt", "ordinary");
        string outside = WriteFile("outside/secret.txt", "outside selected root");
        string junction = await CreateJunctionAsync("selected/linked", Path.GetDirectoryName(outside)!);
        string linkedFile = Path.Combine(junction, "secret.txt");
        string target = Path.Combine(_directory, "copies");

        FileOperationPlan plan = await _service.PreviewIntakeAsync([root], FileIntakeKind.Copy, target);
        FileOperationPlan explicitLinkPlan = await _service.PreviewIntakeAsync([linkedFile], FileIntakeKind.Copy, target);

        Assert.Equal(ordinary, Assert.Single(plan.Steps, step => step.Status == FileOperationStatus.Ready).SourcePath);
        Assert.Contains(plan.Steps, step => step.SourcePath == junction && step.Status == FileOperationStatus.Skipped);
        Assert.Equal(FileOperationStatus.Skipped, Assert.Single(explicitLinkPlan.Steps).Status);
        Assert.Equal(linkedFile, explicitLinkPlan.Steps[0].SourcePath);
        Assert.DoesNotContain(plan.Steps, step => step.SourcePath == outside);
        Assert.False(Directory.Exists(target));
        Assert.Empty(_service.Catalog.LoadFiles());
    }

    [Fact]
    public async Task IntakeAsync_PausedQueuedFolder_DoesNotRegisterFilesUntilResumed()
    {
        string source = WriteFile("selected/child/report.txt", "paused");
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<int> blocker = _service.RunBackgroundAsync("block", async (_, token) =>
        {
            entered.SetResult();
            await release.Task.WaitAsync(token);
            return 1;
        });
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Task intake = _service.IntakeAsync([Path.Combine(_directory, "selected")]);
        FileBackgroundTask background = _service.Tasks.Last();
        background.Pause();
        release.SetResult();
        await blocker;
        try
        {
            Task pauseObservation = Task.Delay(250);
            Assert.Same(pauseObservation, await Task.WhenAny(intake, pauseObservation));
            Assert.Empty(_service.Catalog.LoadFiles());
            Assert.True(background.IsPaused);
        }
        finally
        {
            background.Resume();
            await intake.WaitAsync(TimeSpan.FromSeconds(10));
        }
        Assert.Equal(source, Assert.Single(_service.Catalog.LoadFiles()).Path);
        Assert.True(background.IsFinished);
    }

    [Fact]
    public async Task IntakeAsync_CancelAfterFirstFolderFile_KeepsCompletedReferenceAndReportsCancellation()
    {
        WriteFile("selected/one.txt", "one");
        WriteFile("selected/child/two.txt", "two");
        WriteFile("selected/child/three.txt", "three");
        bool hasCancelled = false;
        void CancelAfterFirstSuccess()
        {
            if (hasCancelled || !_service.Catalog.LoadOperations().Any(record => record.Status == FileOperationStatus.Succeeded)) return;
            hasCancelled = true;
            _service.Tasks.Last().Cancel();
        }
        _service.Changed += CancelAfterFirstSuccess;
        try
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _service.IntakeAsync([Path.Combine(_directory, "selected")]));
        }
        finally { _service.Changed -= CancelAfterFirstSuccess; }

        Assert.True(hasCancelled);
        Assert.Single(_service.Catalog.LoadFiles());
        Assert.Single(_service.Catalog.LoadOperations(), record => record.Status == FileOperationStatus.Succeeded);
        Assert.Contains(_service.Catalog.LoadOperations(), record => record.Status == FileOperationStatus.Cancelled);
        Assert.Contains("已取消", _service.Tasks.Last().Status);
        Assert.Equal(3, Directory.GetFiles(Path.Combine(_directory, "selected"), "*", SearchOption.AllDirectories).Length);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PreviewAsync_PausedBetweenFolderFiles_ResumesOrCancelsWithoutWriting(bool cancelWhilePaused)
    {
        ManagedFile first = _service.Catalog.RegisterFile(WriteFile("selected/one.txt", "one"));
        ManagedFile second = _service.Catalog.RegisterFile(WriteFile("selected/two.txt", "two"));
        string target = Path.Combine(_directory, "preview-target");
        var paused = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cancellation = new CancellationTokenSource();
        int checkpoint = 0;
        Task<FileOperationPlan> preview = _service.Operations.PreviewAsync([first, second], FileActionKind.Copy, target,
            cancellationToken: cancellation.Token, beforeStep: async token =>
            {
                if (++checkpoint != 2) return;
                paused.SetResult();
                await resume.Task.WaitAsync(token);
            });
        await paused.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.False(preview.IsCompleted);
        Assert.False(Directory.Exists(target));
        if (cancelWhilePaused)
        {
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => preview);
        }
        else
        {
            resume.SetResult();
            FileOperationPlan plan = await preview.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(2, plan.Steps.Count);
            Assert.All(plan.Steps, step => Assert.Equal(FileOperationStatus.Ready, step.Status));
        }
        Assert.False(Directory.Exists(target));
        Assert.Empty(_service.Catalog.LoadOperations());
        Assert.Equal("one", File.ReadAllText(first.Path));
        Assert.Equal("two", File.ReadAllText(second.Path));
    }

    private string WriteFile(string relativePath, string contents)
    {
        string path = Path.Combine(_directory, relativePath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, contents);
        return path;
    }

    private async Task<string> CreateJunctionAsync(string relativePath, string target)
    {
        string junction = Path.Combine(_directory, relativePath.Replace('/', Path.DirectorySeparatorChar));
        Assert.True(FilePathPolicy.IsPathWithin(junction, _directory));
        Assert.True(FilePathPolicy.IsPathWithin(target, _directory));
        Directory.CreateDirectory(Path.GetDirectoryName(junction)!);
        _junctionPathList.Add(junction);
        const string script = "New-Item -ItemType Junction -Path $env:TUANTUAN_TEST_JUNCTION -Target $env:TUANTUAN_TEST_JUNCTION_TARGET -ErrorAction Stop | Out-Null";
        var start = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        start.ArgumentList.Add("-NoProfile");
        start.ArgumentList.Add("-NonInteractive");
        start.ArgumentList.Add("-EncodedCommand");
        start.ArgumentList.Add(Convert.ToBase64String(Encoding.Unicode.GetBytes(script)));
        start.Environment["TUANTUAN_TEST_JUNCTION"] = junction;
        start.Environment["TUANTUAN_TEST_JUNCTION_TARGET"] = target;
        using Process process = Assert.IsType<Process>(Process.Start(start));
        Task<string> error = process.StandardError.ReadToEndAsync();
        Task<string> output = process.StandardOutput.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        try { await process.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            throw;
        }
        string diagnostic = await error;
        await output;
        Assert.True(process.ExitCode == 0, "无法创建隔离测试 junction：" + diagnostic);
        Assert.True((File.GetAttributes(junction) & FileAttributes.ReparsePoint) != 0);
        return junction;
    }

    public void Dispose()
    {
        _service.Dispose();
        SqliteConnection.ClearAllPools();
        // 先移除测试自建链接，再递归清理独立根目录，避免清理流程跟随链接。
        foreach (string junction in _junctionPathList)
        {
            Assert.True(FilePathPolicy.IsPathWithin(junction, _directory));
            if (Directory.Exists(junction)) Directory.Delete(junction);
        }
        string allowedRoot = Path.Combine(Path.GetTempPath(), "TuantuanFolderIntakeTests");
        Assert.True(FilePathPolicy.IsPathWithin(_directory, allowedRoot));
        Assert.NotEqual(Path.GetFullPath(allowedRoot), Path.GetFullPath(_directory));
        if (Directory.Exists(_directory)) Directory.Delete(_directory, true);
    }
}
