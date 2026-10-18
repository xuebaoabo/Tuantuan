using System.Diagnostics;
using Tuantuan.Data;
using Tuantuan.Files;
using Xunit;

namespace Tuantuan.Tests;

/// <summary>使用实际目录监控与自有临时文件验证授权边界；退出后等后台任务结束再清理。</summary>
public sealed class FileMonitoringTests : IAsyncLifetime
{
    private readonly string _testDirectory = Path.Combine(Path.GetTempPath(), "TuantuanFileMonitoringTests", Guid.NewGuid().ToString("N"));
    private readonly string _sourceDirectory;
    private readonly string _targetDirectory;
    private readonly FileAssistantService _service;
    private readonly List<string> _directoryLinkList = [];
    private readonly object _receiptLock = new();
    private readonly List<string> _receiptList = [];

    public FileMonitoringTests()
    {
        _sourceDirectory = Path.Combine(_testDirectory, "source");
        _targetDirectory = Path.Combine(_testDirectory, "target");
        Directory.CreateDirectory(_sourceDirectory);
        Directory.CreateDirectory(_targetDirectory);
        var store = new DataStore(Path.Combine(_testDirectory, "state"));
        store.Initialize();
        _service = new FileAssistantService(store);
        _service.Receipt += receipt => { lock (_receiptLock) _receiptList.Add(receipt.Message); };
    }

    public Task InitializeAsync() => Task.CompletedTask;

    [Fact]
    public async Task Monitoring_FirstScanWithAllAutomaticPermissions_OnlyIndexesHistoricalFiles()
    {
        string historicalPath = WriteStableFile("historical.txt", "历史文件不应自动处理");
        FileLocation location = SaveLocation(canAutoOrganize: true);
        FileRule rule = SaveAutomaticCopyRule();

        _service.RefreshMonitoring();
        await WaitForScanAsync(location.Id, DateTimeOffset.MinValue);

        ManagedFile historical = _service.Catalog.FindByPath(historicalPath)!;
        Assert.NotNull(historical);
        Assert.False(historical.Inbox);
        Assert.True(File.Exists(historicalPath));
        Assert.Empty(Directory.GetFiles(_targetDirectory));
        Assert.DoesNotContain(_service.Catalog.LoadOperations(), operation => operation.RuleId == rule.Id);
    }

    [Fact]
    public async Task Monitoring_IndexAndRulePermissionWithoutDirectoryAutomaticPermission_DoesNotCopyNewFile()
    {
        FileLocation location = SaveLocation(canAutoOrganize: false);
        FileRule rule = SaveAutomaticCopyRule();
        await _service.ScanLocationAsync(location.Id);
        DateTimeOffset baseline = CurrentLocation(location.Id).LastScannedUtc!.Value;
        _service.RefreshMonitoring();
        await WaitForScanAsync(location.Id, baseline);
        baseline = CurrentLocation(location.Id).LastScannedUtc!.Value;

        string path = WriteStableFile("no-auto-permission.txt", "只允许索引，不允许自动整理");
        await WaitForScanAsync(location.Id, baseline, () => _service.Catalog.FindByPath(path) is not null);

        Assert.True(_service.Catalog.FindByPath(path)!.Inbox);
        Assert.True(File.Exists(path));
        Assert.Empty(Directory.GetFiles(_targetDirectory));
        Assert.DoesNotContain(_service.Catalog.LoadOperations(), operation => operation.RuleId == rule.Id);
    }

    [Fact]
    public async Task Monitoring_AuthorizedRuleAndAutomaticDirectoryPermission_CopiesNewAndChangedFilesWithoutManualPermission()
    {
        FileLocation location = SaveLocation(canAutoOrganize: true);
        Assert.False(location.CanOrganizeManually);
        FileRule rule = SaveAutomaticCopyRule();
        await _service.ScanLocationAsync(location.Id);
        DateTimeOffset baseline = CurrentLocation(location.Id).LastScannedUtc!.Value;
        _service.RefreshMonitoring();
        await WaitForScanAsync(location.Id, baseline);
        baseline = CurrentLocation(location.Id).LastScannedUtc!.Value;

        string sourcePath = WriteStableFile("automatic.txt", "第一份实际内容");
        string initialCopyPath = Path.Combine(_targetDirectory, "automatic.txt");
        await WaitForScanAsync(location.Id, baseline, () => File.Exists(initialCopyPath));
        Assert.Equal("第一份实际内容", File.ReadAllText(initialCopyPath));
        ManagedFile original = _service.Catalog.FindByPath(sourcePath)!;
        ManagedFile copy = _service.Catalog.FindByPath(initialCopyPath)!;
        Assert.NotEqual(original.Id, copy.Id);
        baseline = CurrentLocation(location.Id).LastScannedUtc!.Value;

        WriteStableFile("automatic.txt", "第二份不同长度的实际内容");
        string changedCopyPath = Path.Combine(_targetDirectory, "automatic (1).txt");
        await WaitForScanAsync(location.Id, baseline, () => File.Exists(changedCopyPath));

        Assert.Equal("第一份实际内容", File.ReadAllText(initialCopyPath));
        Assert.Equal("第二份不同长度的实际内容", File.ReadAllText(changedCopyPath));
        Assert.Equal(original.Id, _service.Catalog.FindByPath(sourcePath)!.Id);
        FileOperationRecord[] successful = _service.Catalog.LoadOperations(kind: FileActionKind.Copy, status: FileOperationStatus.Succeeded)
            .Where(operation => operation.RuleId == rule.Id).ToArray();
        Assert.Equal(2, successful.Length);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Monitoring_PauseOrDeleteDuringStabilityWait_StopsQueuedAndLaterAutomaticWork(bool deleteLocation)
    {
        FileLocation location = SaveLocation(canAutoOrganize: true);
        FileRule rule = SaveAutomaticCopyRule();
        await _service.ScanLocationAsync(location.Id);
        DateTimeOffset baseline = CurrentLocation(location.Id).LastScannedUtc!.Value;
        _service.RefreshMonitoring();
        await WaitForScanAsync(location.Id, baseline);

        string sourcePath = WriteStableFile("queued.txt", "撤销前已观察到但尚未执行");
        await WaitUntilAsync(() => _service.Catalog.FindByPath(sourcePath) is not null, "监控未登记排队文件");
        // RegisterFile 在规则稳定等待前已提交，此时撤回授权应阻止下一执行检查点。
        if (deleteLocation) _service.Catalog.DeleteLocation(location.Id);
        else _service.Catalog.SaveLocation(CurrentLocation(location.Id) with { IsMonitoring = false });
        _service.RefreshMonitoring();
        await WaitUntilAsync(() => _service.Tasks.All(task => task.IsFinished), "撤销后后台任务未停止");

        string laterPath = WriteStableFile("later.txt", "关闭监控后新增");
        await Task.Delay(TimeSpan.FromSeconds(3.4));

        Assert.True(File.Exists(sourcePath));
        Assert.True(File.Exists(laterPath));
        Assert.Empty(Directory.GetFiles(_targetDirectory));
        Assert.Null(_service.Catalog.FindByPath(laterPath));
        Assert.DoesNotContain(_service.Catalog.LoadOperations(), operation => operation.RuleId == rule.Id && operation.Status == FileOperationStatus.Succeeded);
    }

    [Fact]
    public async Task Scan_DirectoryJunctionOutsideAuthorizedSource_IsNotTraversed()
    {
        string externalDirectory = Path.Combine(_testDirectory, "unapproved");
        Directory.CreateDirectory(externalDirectory);
        string externalPath = Path.Combine(externalDirectory, "private.txt");
        File.WriteAllText(externalPath, "不得沿目录链接读取");
        string linkPath = Path.Combine(_sourceDirectory, "linked-directory");
        await CreateDirectoryLinkAsync(linkPath, externalDirectory);
        _directoryLinkList.Add(linkPath);
        Assert.True((File.GetAttributes(linkPath) & FileAttributes.ReparsePoint) != 0);
        string allowedPath = WriteStableFile("allowed.txt", "允许扫描的文件");
        FileLocation location = SaveLocation(canAutoOrganize: false);

        await _service.ScanLocationAsync(location.Id);

        ManagedFile allowed = Assert.Single(_service.Catalog.LoadFiles());
        Assert.Equal(allowedPath, allowed.Path);
        Assert.Null(_service.Catalog.FindByPath(Path.Combine(linkPath, "private.txt")));
        Assert.Null(_service.Catalog.FindByPath(externalPath));
        Assert.Equal("不得沿目录链接读取", File.ReadAllText(externalPath));
    }

    private FileLocation SaveLocation(bool canAutoOrganize)
    {
        var location = new FileLocation
        {
            Path = _sourceDirectory,
            CanIndexMetadata = true,
            CanReadContent = false,
            CanOrganizeManually = false,
            CanAutoOrganize = canAutoOrganize,
            IsMonitoring = true,
            InboxForNewFiles = true
        };
        _service.Catalog.SaveLocation(location);
        return location;
    }

    private FileRule SaveAutomaticCopyRule()
    {
        FileRule rule = FileRuleEngine.AuthorizeAutomaticRule(new FileRule
        {
            Name = "监控测试的明确复制授权",
            SourceDirectory = _sourceDirectory,
            Conditions = [new FileRuleCondition { Field = FileRuleConditionField.Extension, Value = ".txt" }],
            Actions = [new FileRuleAction { Kind = FileActionKind.Copy, TargetDirectory = _targetDirectory, ConflictPolicy = FileConflictPolicy.AppendNumber }]
        });
        _service.Catalog.SaveRule(rule);
        return rule;
    }

    private string WriteStableFile(string name, string content)
    {
        string path = Path.Combine(_sourceDirectory, name);
        File.WriteAllText(path, content);
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(-1));
        return path;
    }

    private FileLocation CurrentLocation(string id) => _service.Catalog.LoadLocations().Single(location => location.Id == id);

    private Task WaitForScanAsync(string locationId, DateTimeOffset previousScan, Func<bool>? additionalCondition = null) =>
        WaitUntilAsync(() => CurrentLocation(locationId).LastScannedUtc > previousScan
            && _service.Tasks.All(task => task.IsFinished) && (additionalCondition?.Invoke() ?? true), "监控未在截止时间前完成预期扫描");

    private async Task WaitUntilAsync(Func<bool> condition, string failure)
    {
        var stopwatch = Stopwatch.StartNew();
        while (stopwatch.Elapsed < TimeSpan.FromSeconds(20))
        {
            if (condition()) return;
            await Task.Delay(50);
        }
        string receipts;
        lock (_receiptLock) receipts = string.Join(Environment.NewLine, _receiptList.TakeLast(8));
        Assert.Fail(failure + Environment.NewLine + receipts + Environment.NewLine
            + string.Join(Environment.NewLine, _service.Catalog.LoadOperations().Select(operation => $"{operation.Status}: {operation.Message}")));
    }

    private static async Task CreateDirectoryLinkAsync(string linkPath, string targetPath)
    {
        // 沿用现有 UpdateSiteTests 的目录联接策略：Windows 联接无需管理员符号链接权限。
        if (!OperatingSystem.IsWindows()) { Directory.CreateSymbolicLink(linkPath, targetPath); return; }
        var start = new ProcessStartInfo("cmd.exe") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string argument in new[] { "/c", "mklink", "/J", linkPath, targetPath }) start.ArgumentList.Add(argument);
        using Process process = Process.Start(start) ?? throw new InvalidOperationException("测试环境无法创建目录联接，链接边界尚未验证。");
        Task<string> output = process.StandardOutput.ReadToEndAsync();
        Task<string> error = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await process.WaitForExitAsync(timeout.Token);
        Assert.True(process.ExitCode == 0, "目录联接创建失败，未把未执行验证记为通过：" + await output + await error);
    }

    public async Task DisposeAsync()
    {
        _service.Dispose();
        await WaitUntilAsync(() => _service.Tasks.All(task => task.IsFinished), "测试清理前后台任务仍未退出");
        foreach (string linkPath in _directoryLinkList)
        {
            Assert.True(FilePathPolicy.IsPathWithin(linkPath, _testDirectory));
            if (Directory.Exists(linkPath)) Directory.Delete(linkPath);
        }
        string fullTestPath = Path.GetFullPath(_testDirectory);
        Assert.True(FilePathPolicy.IsPathWithin(fullTestPath, Path.Combine(Path.GetTempPath(), "TuantuanFileMonitoringTests")));
        if (Directory.Exists(fullTestPath)) Directory.Delete(fullTestPath, true);
    }
}
