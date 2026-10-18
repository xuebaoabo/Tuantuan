using System.Windows;
using System.Windows.Interop;
using Tuantuan.Data;
using Tuantuan.Files;
using Xunit;

namespace Tuantuan.Tests;

/// <summary>共用操作入口只使用临时收纳记录与未显示窗口；不执行剪贴板、外部程序或真实确认框。</summary>
[Collection("Hidden WPF draft lifecycle")]
public sealed class FileActionDispatcherTests(HiddenWpfHost host)
{
    [Fact]
    public async Task ExecuteAsync_Star_UsesFreshStateAndOnlyChangesRequestedFile()
    {
        using var context = new DispatcherTestContext();
        ManagedFile cachedTarget = context.Target;
        Assert.False(cachedTarget.Starred);
        context.Service.Catalog.SetStarred(cachedTarget.Id, true);

        Assert.True(await DispatchAsync(context.Service, "star", cachedTarget.Id));

        Assert.False(context.Service.Catalog.FindFile(cachedTarget.Id)!.Starred);
        Assert.False(context.Service.Catalog.FindFile(context.Other.Id)!.Starred);

        Assert.True(await DispatchAsync(context.Service, "star", cachedTarget.Id));

        Assert.True(context.Service.Catalog.FindFile(cachedTarget.Id)!.Starred);
        Assert.False(context.Service.Catalog.FindFile(context.Other.Id)!.Starred);
    }

    [Theory]
    [InlineData("open")]
    [InlineData("reveal")]
    [InlineData("copy-path")]
    [InlineData("star")]
    [InlineData("move")]
    [InlineData("rename")]
    [InlineData("forget")]
    public async Task ExecuteAsync_RemovedFile_RejectsBeforeSystemOrDialogAction(string action)
    {
        using var context = new DispatcherTestContext();
        context.Service.Catalog.ForgetFile(context.Target.Id);
        var receiptList = new List<FileReceipt>();
        context.Service.Receipt += receiptList.Add;

        Assert.False(await DispatchAsync(context.Service, action, context.Target.Id));

        FileReceipt receipt = Assert.Single(receiptList);
        Assert.True(receipt.IsError);
        Assert.Contains("已移除收纳", receipt.Message);
        Assert.False(context.Service.Catalog.FindFile(context.Target.Id)!.IsManaged);
        Assert.True(File.Exists(context.Target.Path));
        Assert.Empty(context.Service.Catalog.LoadOperations());
    }

    [Theory]
    [InlineData("open")]
    [InlineData("reveal")]
    [InlineData("copy-path")]
    [InlineData("star")]
    [InlineData("move")]
    [InlineData("rename")]
    [InlineData("forget")]
    public async Task ExecuteAsync_ClosedOrStaleOwner_RejectsBeforeFileAction(string action)
    {
        using var context = new DispatcherTestContext();
        int changes = 0;
        context.Service.Store.Changed += () => changes++;
        var receiptList = new List<FileReceipt>();
        context.Service.Receipt += receiptList.Add;

        Assert.False(await DispatchAsync(context.Service, action, context.Target.Id, canContinue: () => false));

        Assert.Equal(0, changes);
        Assert.Empty(receiptList);
        ManagedFile current = context.Service.Catalog.FindFile(context.Target.Id)!;
        Assert.True(current.IsManaged);
        Assert.False(current.Starred);
        Assert.Equal(context.Target.Path, current.Path);
        Assert.True(File.Exists(context.Target.Path));
    }

    [Fact]
    public async Task ExecuteAsync_MissingFile_ReportsInvalidIdentity()
    {
        using var context = new DispatcherTestContext();
        var receiptList = new List<FileReceipt>();
        context.Service.Receipt += receiptList.Add;

        Assert.False(await DispatchAsync(context.Service, "star", "missing-file-id"));

        Assert.True(Assert.Single(receiptList).IsError);
        Assert.False(context.Service.Catalog.FindFile(context.Target.Id)!.Starred);
    }

    [Fact]
    public async Task ExecuteAsync_UnknownAction_ThrowsWithoutChangingFile()
    {
        using var context = new DispatcherTestContext();

        ArgumentOutOfRangeException exception = await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => DispatchAsync(context.Service, "unsupported", context.Target.Id));

        Assert.Equal("action", exception.ParamName);
        Assert.True(context.Service.Catalog.FindFile(context.Target.Id)!.IsManaged);
        Assert.Empty(context.Service.Catalog.LoadOperations());
        Assert.True(File.Exists(context.Target.Path));
    }

    [Fact]
    public async Task ConfirmAndExecuteAsync_ClosedOwner_ReturnsBeforeCreatingOrShowingPreview()
    {
        using var context = new DispatcherTestContext();
        Window? owner = null;
        Task<IReadOnlyList<FileOperationRecord>?>? execution = null;
        bool executePlanCalled = false;
        try
        {
            host.Run(() =>
            {
                owner = new Window();
                int previousWindowCount = Application.Current.Windows.Count;
                execution = FileOperationDialogs.ConfirmAndExecuteAsync(owner, context.Service, new FileOperationPlan(),
                    executePlan: _ =>
                    {
                        executePlanCalled = true;
                        return Task.FromResult<IReadOnlyList<FileOperationRecord>>([]);
                    }, canContinue: () => false);
                Assert.Equal(previousWindowCount, Application.Current.Windows.Count);
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(owner).Handle);
            });

            Assert.Null(await execution!.WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.False(executePlanCalled);
            Assert.Empty(context.Service.Catalog.LoadOperations());
        }
        finally { host.Run(() => owner?.Close()); }
    }

    private async Task<bool> DispatchAsync(FileAssistantService service, string action, string fileId, Func<bool>? canContinue = null)
    {
        Window? owner = null;
        Task<bool>? execution = null;
        try
        {
            host.Run(() =>
            {
                owner = new Window();
                execution = FileActionDispatcher.ExecuteAsync(owner, service, action, fileId, canContinue);
                Assert.False(owner.IsVisible);
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(owner).Handle);
            });
            return await execution!.WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally { host.Run(() => owner?.Close()); }
    }

    private sealed class DispatcherTestContext : IDisposable
    {
        private readonly string _directory = Path.Combine(Path.GetTempPath(), "TuantuanFileActionDispatcherTests", Guid.NewGuid().ToString("N"));
        internal FileAssistantService Service { get; }
        internal ManagedFile Target { get; }
        internal ManagedFile Other { get; }

        internal DispatcherTestContext()
        {
            var store = new DataStore(Path.Combine(_directory, "state"));
            store.Initialize();
            Service = new FileAssistantService(store);
            string targetPath = Path.Combine(_directory, "目标文件.txt");
            string otherPath = Path.Combine(_directory, "其他文件.txt");
            File.WriteAllText(targetPath, "临时测试文件");
            File.WriteAllText(otherPath, "应保持不变");
            Target = Service.Catalog.RegisterFile(targetPath);
            Other = Service.Catalog.RegisterFile(otherPath);
        }

        public void Dispose()
        {
            Service.Dispose();
            if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
        }
    }
}
