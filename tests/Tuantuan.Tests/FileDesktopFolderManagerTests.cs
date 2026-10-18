using System.Reflection;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using Tuantuan.Data;
using Tuantuan.Files;
using Xunit;

namespace Tuantuan.Tests;

/// <summary>组件管理器使用隔离数据库和不显示窗口的接缝，验证恢复、同步与销毁。</summary>
[Collection("Hidden WPF draft lifecycle")]
public sealed class FileDesktopFolderManagerTests(HiddenWpfHost host)
{
    [Fact]
    public void Start_EnabledCollections_CreateIndependentWindowsWithoutHandles()
    {
        using var context = new DesktopFolderContext();
        context.Settings.SetVisibleNodes([context.FirstKey, context.SecondKey]);
        host.Run(() =>
        {
            var createdWindowList = new List<DesktopFolderWindow>();
            var errorList = new List<Exception>();
            using var manager = CreateManager(context, createdWindowList, errorList);

            manager.Start();
            manager.Start();

            Assert.Equal(2, Windows(manager).Count);
            Assert.Equal(2, createdWindowList.Count);
            Assert.True(Field<DispatcherTimer>(manager, "_desktopRecoveryTimer").IsEnabled);
            Assert.Equal(TimeSpan.FromSeconds(2), Field<DispatcherTimer>(manager, "_desktopRecoveryTimer").Interval);
            Assert.NotSame(createdWindowList[0], createdWindowList[1]);
            Assert.Equal(new[] { context.FirstKey, context.SecondKey }, createdWindowList.Select(window => window.NodeKey));
            Assert.All(createdWindowList, window =>
            {
                Assert.Null(window.Owner);
                Assert.False(window.Topmost);
                Assert.False(window.ShowActivated);
                Assert.False(window.ShowInTaskbar);
                Assert.False(window.IsVisible);
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window).Handle);
            });
            Assert.Empty(errorList);
        });
    }

    [Fact]
    public void Refresh_RenamedCollection_ReusesWindowAndRefreshesItsName()
    {
        using var context = new DesktopFolderContext();
        context.Settings.SetVisibleNodes([context.FirstKey, context.SecondKey]);
        host.Run(() =>
        {
            var createdWindowList = new List<DesktopFolderWindow>();
            var errorList = new List<Exception>();
            using var manager = CreateManager(context, createdWindowList, errorList);
            manager.Start();
            DesktopFolderWindow original = Windows(manager)[context.FirstKey];
            DesktopFolderWindow other = Windows(manager)[context.SecondKey];

            context.Service.Catalog.RenameCollection(context.First.Id, "更新后的项目资料");
            manager.Refresh();

            Assert.Same(original, Windows(manager)[context.FirstKey]);
            Assert.Same(other, Windows(manager)[context.SecondKey]);
            Assert.Equal("更新后的项目资料", original.FolderStack.FolderName);
            Assert.Equal("团团 · 更新后的项目资料", original.Title);
            Assert.Equal(2, createdWindowList.Count);
            Assert.False(original.IsClosed);
            Assert.Empty(errorList);
        });
    }

    [Fact]
    public void Refresh_UncheckedCollection_ClosesWindowWithoutRevivingItsSavedSelection()
    {
        using var context = new DesktopFolderContext();
        context.Settings.SetVisibleNodes([context.FirstKey, context.SecondKey]);
        host.Run(() =>
        {
            var createdWindowList = new List<DesktopFolderWindow>();
            var errorList = new List<Exception>();
            using var manager = CreateManager(context, createdWindowList, errorList);
            manager.Start();
            DesktopFolderWindow removed = Windows(manager)[context.FirstKey];
            DesktopFolderWindow retained = Windows(manager)[context.SecondKey];

            context.Settings.SetVisibleNodes([context.SecondKey]);
            manager.Refresh();
            manager.Refresh();

            Assert.True(removed.IsClosed);
            Assert.Equal(context.SecondKey, Assert.Single(context.Settings.Load()).NodeKey);
            Assert.Same(retained, Assert.Single(Windows(manager)).Value);
            Assert.False(retained.IsClosed);
            Assert.Equal(2, createdWindowList.Count);
            Assert.Empty(errorList);
        });
    }

    [Fact]
    public void Refresh_DeletedCollection_ClosesOnlyUnavailableWindowWithoutRewritingSettings()
    {
        using var context = new DesktopFolderContext();
        context.Settings.SetVisibleNodes([context.FirstKey, context.SecondKey]);
        FileDesktopFolderPlacement[] saved = context.Settings.Load().ToArray();
        host.Run(() =>
        {
            var createdWindowList = new List<DesktopFolderWindow>();
            var errorList = new List<Exception>();
            using var manager = CreateManager(context, createdWindowList, errorList);
            manager.Start();
            DesktopFolderWindow removed = Windows(manager)[context.FirstKey];
            DesktopFolderWindow retained = Windows(manager)[context.SecondKey];

            context.Service.Catalog.DeleteCollection(context.First.Id);
            manager.Refresh();

            Assert.True(removed.IsClosed);
            Assert.Same(retained, Assert.Single(Windows(manager)).Value);
            Assert.Equal(saved, context.Settings.Load());
            Assert.Equal(2, createdWindowList.Count);
            Assert.Empty(errorList);
        });
    }

    [Fact]
    public void Refresh_ChangedDisplayMode_ReusesWindowAndKeepsItsCurrentCoordinates()
    {
        using var context = new DesktopFolderContext();
        context.Settings.SetVisibleNodes([context.FirstKey]);
        context.Settings.SavePlacement(new FileDesktopFolderPlacement
        {
            NodeKey = context.FirstKey, Left = 120, Top = 240
        });
        host.Run(() =>
        {
            var createdWindowList = new List<DesktopFolderWindow>();
            var errorList = new List<Exception>();
            using var manager = CreateManager(context, createdWindowList, errorList);
            manager.Start();
            DesktopFolderWindow original = Assert.Single(Windows(manager)).Value;
            FileDesktopFolderPlacement floatingPlacement = Assert.Single(context.Settings.Load()) with
            {
                DisplayMode = FileDesktopFolderDisplayMode.Floating, IsTopmost = true, Left = 360, Top = 480
            };
            context.Settings.SavePlacement(floatingPlacement);
            context.Settings.SetDisplayMode(context.FirstKey, FileDesktopFolderDisplayMode.Floating);

            manager.Refresh();

            Assert.Same(original, Assert.Single(Windows(manager)).Value);
            Assert.Single(createdWindowList);
            Assert.True(original.Topmost);
            Assert.Equal(floatingPlacement, Field<FileDesktopFolderPlacement>(original, "_placement"));
            Assert.Equal(120, original.Left);
            Assert.Equal(240, original.Top);
            Assert.Equal(floatingPlacement, Assert.Single(context.Settings.Load()));

            FileDesktopFolderPlacement desktopPlacement = floatingPlacement with { DisplayMode = FileDesktopFolderDisplayMode.Desktop };
            context.Settings.SetDisplayMode(context.FirstKey, FileDesktopFolderDisplayMode.Desktop);
            manager.Refresh();

            Assert.Same(original, Assert.Single(Windows(manager)).Value);
            Assert.False(original.Topmost);
            Assert.Equal(desktopPlacement, Field<FileDesktopFolderPlacement>(original, "_placement"));
            Assert.Equal(desktopPlacement, Assert.Single(context.Settings.Load()));
            Assert.Empty(errorList);
            Assert.Equal(IntPtr.Zero, new WindowInteropHelper(original).Handle);
        });
    }

    [Fact]
    public void DesktopRecovery_InvalidDesktopWindow_RecreatesOnlyComponentAndKeepsIndependentPage()
    {
        using var context = new DesktopFolderContext();
        context.Settings.SetVisibleNodes([context.FirstKey, context.SecondKey]);
        context.Settings.SavePlacement(new FileDesktopFolderPlacement
        {
            NodeKey = context.FirstKey, Left = 120, Top = 240
        });
        context.Settings.SetDisplayMode(context.SecondKey, FileDesktopFolderDisplayMode.Floating);
        host.Run(() =>
        {
            var createdWindowList = new List<DesktopFolderWindow>();
            var createdPageList = new List<DesktopFolderFilesWindow>();
            var checkedWindowList = new List<DesktopFolderWindow>();
            var errorList = new List<Exception>();
            using var manager = CreateManager(context, createdWindowList, errorList, createdPageList, window =>
            {
                checkedWindowList.Add(window);
                return false;
            });
            manager.Start();
            manager.OpenFolderPage(context.FirstKey);
            DesktopFolderWindow original = Windows(manager)[context.FirstKey];
            DesktopFolderWindow floating = Windows(manager)[context.SecondKey];
            DesktopFolderFilesWindow page = Assert.Single(FolderPages(manager)).Value;

            TickDesktopRecovery(manager);

            Assert.Same(original, Assert.Single(checkedWindowList));
            Assert.True(original.IsClosed);
            Assert.NotSame(original, Windows(manager)[context.FirstKey]);
            Assert.Equal(120, Windows(manager)[context.FirstKey].Left);
            Assert.Equal(240, Windows(manager)[context.FirstKey].Top);
            Assert.Same(floating, Windows(manager)[context.SecondKey]);
            Assert.Same(page, Assert.Single(FolderPages(manager)).Value);
            Assert.False(page.IsClosed);
            Assert.Equal(3, createdWindowList.Count);
            Assert.Single(createdPageList);
            Assert.All(createdWindowList, window => Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window).Handle));
            Assert.Empty(errorList);
        });
    }

    [Fact]
    public void DesktopRecovery_AlreadyClosedWindow_RecreatesOnlyWhileStillEnabled()
    {
        using var context = new DesktopFolderContext();
        context.Settings.SetVisibleNodes([context.FirstKey]);
        host.Run(() =>
        {
            var createdWindowList = new List<DesktopFolderWindow>();
            var errorList = new List<Exception>();
            using var manager = CreateManager(context, createdWindowList, errorList, refreshDesktopAttachment: _ => true);
            manager.Start();
            Assert.Single(Windows(manager)).Value.Close();
            Assert.Empty(Windows(manager));

            TickDesktopRecovery(manager);

            Assert.Equal(2, createdWindowList.Count);
            Assert.False(Assert.Single(Windows(manager)).Value.IsClosed);
            context.Settings.Hide(context.FirstKey);
            Assert.Single(Windows(manager)).Value.Close();
            TickDesktopRecovery(manager);

            Assert.Empty(Windows(manager));
            Assert.Empty(context.Settings.Load());
            Assert.Equal(2, createdWindowList.Count);
            Assert.Empty(errorList);
        });
    }

    [Fact]
    public void DesktopRecovery_FloatingOnly_DoesNotProbeOrRecreateClosedFloatingWindow()
    {
        using var context = new DesktopFolderContext();
        context.Settings.SetVisibleNodes([context.FirstKey]);
        context.Settings.SetDisplayMode(context.FirstKey, FileDesktopFolderDisplayMode.Floating);
        host.Run(() =>
        {
            var createdWindowList = new List<DesktopFolderWindow>();
            var errorList = new List<Exception>();
            int probeCount = 0;
            using var manager = CreateManager(context, createdWindowList, errorList, refreshDesktopAttachment: _ =>
            {
                probeCount++;
                return false;
            });
            manager.Start();

            TickDesktopRecovery(manager);
            Assert.Single(Windows(manager)).Value.Close();
            TickDesktopRecovery(manager);

            Assert.Equal(0, probeCount);
            Assert.Single(createdWindowList);
            Assert.Empty(Windows(manager));
            Assert.Single(context.Settings.Load());
            Assert.Empty(errorList);
        });
    }

    [Fact]
    public void OpenFolderPage_ReusesEachCollectionPage_AndReopensAfterCloseWithoutHandles()
    {
        using var context = new DesktopFolderContext();
        host.Run(() =>
        {
            var createdWindowList = new List<DesktopFolderWindow>();
            var createdPageList = new List<DesktopFolderFilesWindow>();
            var errorList = new List<Exception>();
            using var manager = CreateManager(context, createdWindowList, errorList, createdPageList);
            manager.Start();

            manager.OpenFolderPage(context.FirstKey);
            DesktopFolderFilesWindow first = Assert.Single(FolderPages(manager)).Value;
            manager.OpenFolderPage(context.FirstKey);
            manager.OpenFolderPage(context.SecondKey);

            Assert.Same(first, FolderPages(manager)[context.FirstKey]);
            Assert.Equal(2, createdPageList.Count);
            Assert.NotSame(first, FolderPages(manager)[context.SecondKey]);
            Assert.All(createdPageList, page =>
            {
                Assert.Null(page.Owner);
                Assert.True(page.ShowActivated);
                Assert.False(page.IsVisible);
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(page).Handle);
            });

            first.Close();
            manager.OpenFolderPage(context.FirstKey);

            Assert.True(first.IsClosed);
            Assert.NotSame(first, FolderPages(manager)[context.FirstKey]);
            Assert.Equal(3, createdPageList.Count);
            Assert.Empty(createdWindowList);
            Assert.Empty(context.Settings.Load());
            Assert.Empty(errorList);
        });
    }

    [Fact]
    public void Refresh_UncheckedAllComponents_KeepsIndependentPagesUntilCollectionIsDeleted()
    {
        using var context = new DesktopFolderContext();
        context.Settings.SetVisibleNodes([context.FirstKey, context.SecondKey]);
        host.Run(() =>
        {
            var createdWindowList = new List<DesktopFolderWindow>();
            var createdPageList = new List<DesktopFolderFilesWindow>();
            var errorList = new List<Exception>();
            using var manager = CreateManager(context, createdWindowList, errorList, createdPageList);
            manager.Start();
            manager.OpenFolderPage(context.FirstKey);
            manager.OpenFolderPage(context.SecondKey);
            DesktopFolderFilesWindow first = FolderPages(manager)[context.FirstKey];
            DesktopFolderFilesWindow second = FolderPages(manager)[context.SecondKey];

            context.Settings.SetVisibleNodes([]);
            manager.Refresh();

            Assert.Empty(Windows(manager));
            Assert.All(createdWindowList, window => Assert.True(window.IsClosed));
            Assert.False(first.IsClosed);
            Assert.False(second.IsClosed);
            Assert.Equal(2, FolderPages(manager).Count);

            context.Service.Catalog.DeleteCollection(context.First.Id);
            manager.Refresh();
            manager.OpenFolderPage(context.FirstKey);
            manager.OpenFolderPage("");
            manager.OpenFolderPage("collection:missing");

            Assert.True(first.IsClosed);
            Assert.Same(second, Assert.Single(FolderPages(manager)).Value);
            Assert.False(second.IsClosed);
            Assert.Equal(2, createdPageList.Count);
            Assert.Empty(context.Settings.Load());
            Assert.Empty(errorList);
        });
    }

    [Fact]
    public void OpenFolderPage_ShowFailure_ClosesUnshownPageAndAllowsRetry()
    {
        using var context = new DesktopFolderContext();
        host.Run(() =>
        {
            var createdPageList = new List<DesktopFolderFilesWindow>();
            var errorList = new List<Exception>();
            using var manager = new FileDesktopFolderManager(context.Service, Dispatcher.CurrentDispatcher,
                (_, _) => { }, errorList.Add, _ => { }, page =>
                {
                    createdPageList.Add(page);
                    if (createdPageList.Count == 1) throw new InvalidOperationException("test show failure");
                });
            manager.Start();

            manager.OpenFolderPage(context.FirstKey);

            Assert.True(Assert.Single(createdPageList).IsClosed);
            Assert.Empty(FolderPages(manager));
            Assert.IsType<InvalidOperationException>(Assert.Single(errorList));

            manager.OpenFolderPage(context.FirstKey);

            Assert.Equal(2, createdPageList.Count);
            Assert.Same(createdPageList[1], Assert.Single(FolderPages(manager)).Value);
            Assert.False(createdPageList[1].IsClosed);
            Assert.All(createdPageList, page => Assert.Equal(IntPtr.Zero, new WindowInteropHelper(page).Handle));
        });
    }

    [Fact]
    public void Dispose_PendingCatalogNotification_DetachesAndPreservesSavedComponents()
    {
        using var context = new DesktopFolderContext();
        context.Settings.SetVisibleNodes([context.FirstKey, context.SecondKey]);
        context.Settings.SavePlacement(new FileDesktopFolderPlacement
        {
            NodeKey = context.FirstKey, Left = -120, Top = 240, IsExpanded = true
        });
        FileDesktopFolderPlacement[] saved = context.Settings.Load().ToArray();
        host.Run(() =>
        {
            var createdWindowList = new List<DesktopFolderWindow>();
            var createdPageList = new List<DesktopFolderFilesWindow>();
            var errorList = new List<Exception>();
            using var manager = CreateManager(context, createdWindowList, errorList, createdPageList);
            manager.Start();
            manager.OpenFolderPage(context.FirstKey);
            manager.OpenFolderPage(context.SecondKey);
            Assert.Contains(StoreSubscriptions(context.Store), handler => ReferenceEquals(handler.Target, manager));
            Assert.All(createdWindowList, window => Assert.False(window.FolderStack.IsExpanded));
            context.Service.Catalog.RenameCollection(context.First.Id, "关闭前的新名称");

            manager.Dispose();
            context.Service.Catalog.RenameCollection(context.Second.Id, "关闭后的新名称");
            DrainDispatcher();
            manager.Refresh();
            manager.OpenFolderPage(context.FirstKey);
            TickDesktopRecovery(manager);

            Assert.Empty(Windows(manager));
            Assert.Empty(FolderPages(manager));
            Assert.All(createdWindowList, window => Assert.True(window.IsClosed));
            Assert.All(createdPageList, page => Assert.True(page.IsClosed));
            Assert.Equal(2, createdWindowList.Count);
            Assert.Equal(2, createdPageList.Count);
            Assert.DoesNotContain(StoreSubscriptions(context.Store), handler => ReferenceEquals(handler.Target, manager));
            Assert.False(Field<DispatcherTimer>(manager, "_refreshTimer").IsEnabled);
            Assert.False(Field<DispatcherTimer>(manager, "_desktopRecoveryTimer").IsEnabled);
            Assert.Equal(saved.Select(placement => placement with { IsExpanded = false }), context.Settings.Load());
            Assert.Empty(errorList);
        });
    }

    private static FileDesktopFolderManager CreateManager(DesktopFolderContext context,
        List<DesktopFolderWindow> createdWindowList, List<Exception> errorList,
        List<DesktopFolderFilesWindow>? createdPageList = null,
        Func<DesktopFolderWindow, bool>? refreshDesktopAttachment = null) => new(
            context.Service, Dispatcher.CurrentDispatcher, (_, _) => { }, errorList.Add,
            window => createdWindowList.Add(window), page => createdPageList?.Add(page), refreshDesktopAttachment);

    private static void TickDesktopRecovery(FileDesktopFolderManager manager) =>
        typeof(FileDesktopFolderManager).GetMethod("OnDesktopRecoveryTimerTick", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(manager, [null, EventArgs.Empty]);

    private static Dictionary<string, DesktopFolderWindow> Windows(FileDesktopFolderManager manager) =>
        Field<Dictionary<string, DesktopFolderWindow>>(manager, "_windowDictionary");

    private static Dictionary<string, DesktopFolderFilesWindow> FolderPages(FileDesktopFolderManager manager) =>
        Field<Dictionary<string, DesktopFolderFilesWindow>>(manager, "_folderPageDictionary");

    private static T Field<T>(object target, string name) =>
        Assert.IsType<T>(target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(target));

    private static Delegate[] StoreSubscriptions(DataStore store) =>
        (typeof(DataStore).GetField("Changed", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(store) as Action)?.GetInvocationList() ?? [];

    private static void DrainDispatcher()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ContextIdle, () => frame.Continue = false);
        Dispatcher.PushFrame(frame);
    }

    private sealed class DesktopFolderContext : IDisposable
    {
        private readonly string _testDirectory = Path.Combine(Path.GetTempPath(), "TuantuanDesktopFolderManagerTests", Guid.NewGuid().ToString("N"));

        internal DesktopFolderContext()
        {
            Store = new DataStore(_testDirectory);
            Store.Initialize();
            Service = new FileAssistantService(Store);
            Settings = new FileDesktopFolderSettings(Store);
            First = Service.Catalog.CreateCollection("项目资料");
            Second = Service.Catalog.CreateCollection("家庭文件");
        }

        internal DataStore Store { get; }
        internal FileAssistantService Service { get; }
        internal FileDesktopFolderSettings Settings { get; }
        internal FileCollection First { get; }
        internal FileCollection Second { get; }
        internal string FirstKey => "collection:" + First.Id;
        internal string SecondKey => "collection:" + Second.Id;

        public void Dispose()
        {
            Service.Dispose();
            if (Directory.Exists(_testDirectory)) Directory.Delete(_testDirectory, recursive: true);
        }
    }
}
