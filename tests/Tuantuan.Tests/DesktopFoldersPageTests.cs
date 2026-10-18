using System.Collections;
using System.Diagnostics;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Tuantuan.Data;
using Tuantuan.Files;
using Tuantuan.Files.Views;
using Xunit;

namespace Tuantuan.Tests;

/// <summary>只在离屏控件和临时数据库验证显示方式选择，不创建桌面组件或系统窗口。</summary>
[Collection("Hidden WPF draft lifecycle")]
public sealed class DesktopFoldersPageTests(HiddenWpfHost host)
{
    [Fact]
    public void SynchronizePlacements_MergesExternalSettingsWithoutReplacingDraftsOrUnchangedViews()
    {
        using var context = new SelectorContext();
        context.Settings.SetVisibleNodes([context.FirstKey, context.SecondKey]);
        host.Run(() =>
        {
            var page = new DesktopFoldersPage(context.Service);
            page.ReloadPlacements(context.Settings.Load());
            object first = Choice(page, context.FirstKey);
            object second = Choice(page, context.SecondKey);
            object items = page.ChoiceTree.ItemsSource;
            SetChoice(first, "DisplayModeIndex", 1);
            SetChoice(second, "IsSelected", false);

            context.Settings.SetDisplayMode(context.SecondKey, FileDesktopFolderDisplayMode.Floating);
            context.Settings.SetVisibleNodes([context.FirstKey, context.SecondKey, context.ThirdKey]);
            page.SynchronizePlacements(context.Settings.Load());

            Assert.Same(items, page.ChoiceTree.ItemsSource);
            Assert.Same(first, Choice(page, context.FirstKey));
            Assert.Equal(FileDesktopFolderDisplayMode.Floating, page.GetSelectedDisplayModes()[context.FirstKey]);
            Assert.DoesNotContain(context.SecondKey, page.GetSelectedNodeKeys());
            Assert.Equal(FileDesktopFolderDisplayMode.Desktop, page.GetSelectedDisplayModes()[context.ThirdKey]);
            object? currentPreview = page.StackPreview.Cards;
            page.SynchronizePlacements(context.Settings.Load());
            Assert.Same(currentPreview, page.StackPreview.Cards);
            Assert.Equal(3, context.Settings.Load().Count);

            page.ReloadPlacements(context.Settings.Load());
            Assert.Equal(FileDesktopFolderDisplayMode.Desktop, page.GetSelectedDisplayModes()[context.FirstKey]);
            Assert.Equal(FileDesktopFolderDisplayMode.Floating, page.GetSelectedDisplayModes()[context.SecondKey]);
            Assert.Null(PresentationSource.FromVisual(page));
        });
    }

    [Fact]
    public void SynchronizePlacements_UpdatesAddedRenamedDeletedNodesAndPreservesSurvivingDraft()
    {
        using var context = new SelectorContext();
        host.Run(() =>
        {
            var page = new DesktopFoldersPage(context.Service);
            page.ReloadPlacements([]);
            SetChoice(Choice(page, context.FirstKey), "IsSelected", true);
            SetChoice(Choice(page, context.FirstKey), "IsExpanded", false);
            SetChoice(Choice(page, context.FirstKey), "DisplayModeIndex", 1);
            SetChoice(Choice(page, context.SecondKey), "IsSelected", true);
            context.Service.Catalog.RenameCollection(context.FirstKey[11..], "新的项目名");
            context.Service.Catalog.DeleteCollection(context.SecondKey[11..]);
            string addedKey = "collection:" + context.Service.Catalog.CreateCollection("刚刚收纳").Id;

            page.SynchronizePlacements([]);

            Assert.Equal("新的项目名", ChoiceProperty<string>(Choice(page, context.FirstKey), "Name"));
            Assert.False(ChoiceProperty<bool>(Choice(page, context.FirstKey), "IsExpanded"));
            Assert.Equal(FileDesktopFolderDisplayMode.Floating, page.GetSelectedDisplayModes()[context.FirstKey]);
            Assert.DoesNotContain(AllChoices(page), choice => ChoiceProperty<string>(choice, "Key") == context.SecondKey);
            Assert.False(ChoiceProperty<bool>(Choice(page, addedKey), "IsSelected"));
            Assert.Empty(context.Settings.Load());
        });
    }

    [Fact]
    public void WorkbenchDesktopPage_CatalogNotificationRefreshesChoicesAndApplyPreservesExternalSelections()
    {
        using var context = new SelectorContext();
        host.Run(() =>
        {
            var window = new FilesWindow(context.Service);
            try
            {
                window.NavigateTo("desktop-folders");
                var page = Assert.IsType<DesktopFoldersPage>(Field(window, "_desktopFoldersPage"));
                SetChoice(Choice(page, context.FirstKey), "IsSelected", true);
                string addedKey = "collection:" + context.Service.Catalog.CreateCollection("自动出现的集合").Id;
                PumpUntil(() => AllChoices(page).Any(choice => ChoiceProperty<string>(choice, "Key") == addedKey));
                Assert.Contains(context.FirstKey, page.GetSelectedNodeKeys());
                context.Settings.SetVisibleNodes([context.SecondKey]);

                // 外部设置通知还未调度执行，应用按钮仍必须保留这份最新选择。
                page.ApplyButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

                Assert.Equal(new[] { context.FirstKey, context.SecondKey }.Order(), context.Settings.Load().Select(placement => placement.NodeKey).Order());
                Assert.Same(page, Field(window, "_desktopFoldersPage"));
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window).Handle);
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void CollectionDesktopMenu_AddsAndSwitchesWithoutChangingOtherPlacementOrFileData()
    {
        using var context = new SelectorContext();
        context.Settings.SetVisibleNodes([context.FirstKey]);
        var saved = context.Settings.Load().Single() with { ScreenLeft = -250, ScreenTop = 125, IsTopmost = true };
        context.Settings.SavePlacement(saved);
        context.Settings.SetDisplayMode(context.FirstKey, FileDesktopFolderDisplayMode.Floating);
        host.Run(() =>
        {
            var window = new FilesWindow(context.Service);
            try
            {
                MenuItem first = DesktopMenu(window, context.FirstKey);
                ContextMenu menu = (ContextMenu)first.Parent;
                menu.RaiseEvent(new RoutedEventArgs(ContextMenu.OpenedEvent));
                Assert.Equal("切换为桌面显示", first.Header);
                first.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                Assert.Equal(saved, context.Settings.Load().Single());
                Assert.Equal("已加入桌面", first.Header);
                Assert.False(first.IsEnabled);
                CollectionNodeView nodeView = DesktopNode(window, context.FirstKey);
                Assert.Same(nodeView.FindResource("Files.IntakeMenu"), menu.Style);
                Assert.Same(nodeView.FindResource("Files.IntakeMenuItem"), menu.ItemContainerStyle);
                MenuItem second = DesktopMenu(window, context.SecondKey);
                second.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                Assert.Equal(2, context.Settings.Load().Count);
                Assert.Equal(saved, context.Settings.Load().Single(placement => placement.NodeKey == context.FirstKey));
                Assert.Equal(FileDesktopFolderDisplayMode.Desktop, context.Settings.Load().Single(placement => placement.NodeKey == context.SecondKey).DisplayMode);
                Assert.Equal(0, context.Service.Catalog.CountFiles());
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window).Handle);
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void CollectionDesktopMenu_SupportsVirtualParentAndRejectsDeletedCachedTarget()
    {
        using var context = new SelectorContext();
        string rootPath = Path.Combine(context.Store.DataDirectory, "imports", "root");
        context.Store.SetSetting("files.folder-collections.v1", new Dictionary<string, string>
        {
            [rootPath] = context.FirstKey[11..],
            [Path.Combine(rootPath, "group", "leaf")] = context.SecondKey[11..]
        });
        string virtualKey = "folder-group:" + Path.Combine(rootPath, "group").ToUpperInvariant();
        host.Run(() =>
        {
            var window = new FilesWindow(context.Service);
            try
            {
                DesktopMenu(window, virtualKey).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                Assert.Equal(virtualKey, Assert.Single(context.Settings.Load()).NodeKey);
                MenuItem stale = DesktopMenu(window, context.ThirdKey);
                context.Service.Catalog.DeleteCollection(context.ThirdKey[11..]);
                stale.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                Assert.Equal(virtualKey, Assert.Single(context.Settings.Load()).NodeKey);
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window).Handle);
            }
            finally { window.Close(); }
        });
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void CollectionDesktopMenu_RemovesOnlyDisplayAndTargetDraft_WithoutDeletingIntake(int displayMode)
    {
        var mode = (FileDesktopFolderDisplayMode)displayMode;
        using var context = new SelectorContext();
        context.Settings.ApplySelection(new Dictionary<string, FileDesktopFolderDisplayMode>
        {
            [context.FirstKey] = mode,
            [context.SecondKey] = FileDesktopFolderDisplayMode.Floating
        });
        FileDesktopFolderPlacement retained = context.Settings.Load().Single(item => item.NodeKey == context.SecondKey)
            with { ScreenLeft = -200, ScreenTop = 170, IsTopmost = true };
        context.Settings.SavePlacement(retained);
        string originalPath = Path.Combine(context.Store.DataDirectory, "original-keep.txt");
        File.WriteAllText(originalPath, "保留原文件内容");
        ManagedFile original = context.Service.Catalog.RegisterFile(originalPath);
        context.Service.Catalog.SetCollection(original.Id, context.FirstKey[11..], true);
        int collectionCount = context.Service.Catalog.LoadCollections().Count;
        host.Run(() =>
        {
            var window = new FilesWindow(context.Service);
            try
            {
                window.NavigateTo("desktop-folders");
                var page = Assert.IsType<DesktopFoldersPage>(Field(window, "_desktopFoldersPage"));
                SetChoice(Choice(page, context.FirstKey), "DisplayModeIndex", 1 - (int)mode);
                SetChoice(Choice(page, context.ThirdKey), "IsSelected", true);
                ContextMenu menu = DesktopNode(window, context.FirstKey).SelectButton.ContextMenu!;
                MenuItem remove = Assert.Single(menu.Items.OfType<MenuItem>(), item => Equals(item.Tag, "remove-from-desktop"));
                menu.RaiseEvent(new RoutedEventArgs(ContextMenu.OpenedEvent));
                Assert.Equal(Visibility.Visible, remove.Visibility);
                Assert.True(remove.IsEnabled);
                Assert.Contains("保留收纳记录和原文件", remove.ToolTip.ToString());

                remove.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

                Assert.Equal(retained, Assert.Single(context.Settings.Load()));
                Assert.DoesNotContain(context.FirstKey, page.GetSelectedNodeKeys());
                Assert.Contains(context.ThirdKey, page.GetSelectedNodeKeys());
                Assert.Equal(Visibility.Collapsed, remove.Visibility);
                Assert.Equal("加入桌面", DesktopMenu(window, context.FirstKey).Header);
                Assert.True(DesktopMenu(window, context.FirstKey).IsEnabled);
                page.ApplyButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.DoesNotContain(context.Settings.Load(), item => item.NodeKey == context.FirstKey);
                Assert.Equal(retained, context.Settings.Load().Single(item => item.NodeKey == context.SecondKey));
                Assert.Contains(context.Settings.Load(), item => item.NodeKey == context.ThirdKey);
                Assert.Equal(collectionCount, context.Service.Catalog.LoadCollections().Count);
                ManagedFile file = context.Service.Catalog.FindFile(original.Id)!;
                Assert.True(file.IsManaged);
                Assert.Equal(originalPath, file.Path);
                Assert.Equal(context.FirstKey[11..], Assert.Single(file.Collections).Id);
                Assert.Equal("保留原文件内容", File.ReadAllText(originalPath));
                Assert.Empty(context.Service.Catalog.LoadOperations());
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window).Handle);
            }
            finally { window.Close(); }
        });
        var reopenedStore = new DataStore(context.Store.DataDirectory);
        reopenedStore.Initialize();
        Assert.DoesNotContain(new FileDesktopFolderSettings(reopenedStore).Load(), item => item.NodeKey == context.FirstKey);
    }

    [Fact]
    public void ModePickers_EditIndependentSelectionsAndReloadSavedModes()
    {
        using var context = new SelectorContext();
        context.Settings.ApplySelection(new Dictionary<string, FileDesktopFolderDisplayMode>
        {
            [context.FirstKey] = FileDesktopFolderDisplayMode.Desktop,
            [context.SecondKey] = FileDesktopFolderDisplayMode.Floating
        });
        FileDesktopFolderPlacement firstPlacement = context.Settings.Load().Single(placement => placement.NodeKey == context.FirstKey)
            with { ScreenLeft = -210, ScreenTop = 66, IsTopmost = true };
        context.Settings.SavePlacement(firstPlacement);

        host.Run(() =>
        {
            var page = new DesktopFoldersPage(context.Service);
            page.ReloadPlacements(context.Settings.Load());
            Layout(page);
            ComboBox firstPicker = Picker(page, context.FirstKey);
            ComboBox secondPicker = Picker(page, context.SecondKey);
            ComboBox thirdPicker = Picker(page, context.ThirdKey);
            Assert.Equal(0, firstPicker.SelectedIndex);
            Assert.Equal(1, secondPicker.SelectedIndex);
            Assert.False(thirdPicker.IsEnabled);
            Assert.Equal(2, page.GetSelectedDisplayModes().Count);
            Assert.Equal("已选择 2 个文件夹 · 桌面 1 · 悬浮 1", page.SelectionCountText.Text);

            firstPicker.SelectedIndex = 1;
            secondPicker.SelectedIndex = 0;
            DrainBindings();

            Assert.Equal(FileDesktopFolderDisplayMode.Floating, page.GetSelectedDisplayModes()[context.FirstKey]);
            Assert.Equal(FileDesktopFolderDisplayMode.Desktop, page.GetSelectedDisplayModes()[context.SecondKey]);
            Assert.Equal(firstPlacement, context.Settings.Load().Single(placement => placement.NodeKey == context.FirstKey));
            context.Settings.ApplySelection(page.GetSelectedDisplayModes());
            Assert.Equal(firstPlacement with { DisplayMode = FileDesktopFolderDisplayMode.Floating }, context.Settings.Load().Single(placement => placement.NodeKey == context.FirstKey));

            page.ReloadChoices(page.GetSelectedNodeKeys());
            Assert.Equal(FileDesktopFolderDisplayMode.Floating, page.GetSelectedDisplayModes()[context.FirstKey]);
            var reopenedPage = new DesktopFoldersPage(context.Service);
            reopenedPage.ReloadPlacements(new FileDesktopFolderSettings(context.Store).Load());
            Layout(reopenedPage);
            Assert.Equal(1, Picker(reopenedPage, context.FirstKey).SelectedIndex);
            Assert.Equal(0, Picker(reopenedPage, context.SecondKey).SelectedIndex);
            Assert.Null(PresentationSource.FromVisual(page));
            Assert.Null(PresentationSource.FromVisual(reopenedPage));
        });
    }

    [Fact]
    public void ModePickers_ChangingModeDoesNotSelectFolderAndNewSelectionsDefaultToDesktop()
    {
        using var context = new SelectorContext();
        host.Run(() =>
        {
            var page = new DesktopFoldersPage(context.Service);
            page.ReloadChoices([context.FirstKey]);
            Layout(page);
            ComboBox picker = Picker(page, context.FirstKey);
            picker.SelectedIndex = 1;
            DrainBindings();
            Assert.Equal([context.FirstKey], page.GetSelectedNodeKeys());

            page.ReloadChoices([context.FirstKey, context.ThirdKey]);

            Assert.Equal(FileDesktopFolderDisplayMode.Floating, page.GetSelectedDisplayModes()[context.FirstKey]);
            Assert.Equal(FileDesktopFolderDisplayMode.Desktop, page.GetSelectedDisplayModes()[context.ThirdKey]);
            Assert.Empty(context.Settings.Load());
        });
    }

    private static ComboBox Picker(DesktopFoldersPage page, string nodeKey) => Assert.Single(VisualDescendants(page).OfType<ComboBox>(),
        picker => picker.DataContext?.GetType().GetProperty("Key", BindingFlags.Instance | BindingFlags.Public)?.GetValue(picker.DataContext) as string == nodeKey);

    private static MenuItem DesktopMenu(FilesWindow window, string nodeKey) => Assert.Single(
        DesktopNode(window, nodeKey).SelectButton.ContextMenu!.Items.OfType<MenuItem>(), item => Equals(item.Tag, "add-to-desktop"));

    private static CollectionNodeView DesktopNode(FilesWindow window, string nodeKey)
    {
        var states = (IDictionary)Field(window, "_collectionNodeViewDictionary")!;
        object state = states[nodeKey]!;
        return (CollectionNodeView)state.GetType().GetProperty("View", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(state)!;
    }

    private static object? Field(object target, string name) => target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(target);
    private static object Choice(DesktopFoldersPage page, string key) => Assert.Single(AllChoices(page), choice => ChoiceProperty<string>(choice, "Key") == key);
    private static T ChoiceProperty<T>(object choice, string name) => (T)choice.GetType().GetProperty(name)!.GetValue(choice)!;
    private static void SetChoice(object choice, string name, object value) => choice.GetType().GetProperty(name)!.SetValue(choice, value);
    private static IEnumerable<object> AllChoices(DesktopFoldersPage page) => FlattenChoices(page.ChoiceTree.Items.Cast<object>());
    private static IEnumerable<object> FlattenChoices(IEnumerable<object> choices)
    {
        foreach (object choice in choices)
        {
            yield return choice;
            foreach (object child in FlattenChoices(ChoiceProperty<IEnumerable>(choice, "Children").Cast<object>())) yield return child;
        }
    }

    private static void PumpUntil(Func<bool> condition)
    {
        Stopwatch timeout = Stopwatch.StartNew();
        while (!condition() && timeout.Elapsed < TimeSpan.FromSeconds(5))
        {
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () => frame.Continue = false);
            Dispatcher.PushFrame(frame);
            Thread.Sleep(5);
        }
        Assert.True(condition(), "目录通知后，桌面文件夹选择页未自动更新。");
    }

    private static IEnumerable<DependencyObject> VisualDescendants(DependencyObject parent)
    {
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(parent, index);
            yield return child;
            foreach (DependencyObject descendant in VisualDescendants(child)) yield return descendant;
        }
    }

    private static void Layout(FrameworkElement page)
    {
        page.Measure(new Size(980, 720));
        page.Arrange(new Rect(0, 0, 980, 720));
        page.UpdateLayout();
        DrainBindings();
        page.UpdateLayout();
    }

    private static void DrainBindings() => Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.DataBind, new Action(() => { }));

    private sealed class SelectorContext : IDisposable
    {
        private readonly string _testDirectory = Path.Combine(Path.GetTempPath(), "TuantuanDesktopFolderSelectorTests", Guid.NewGuid().ToString("N"));

        internal SelectorContext()
        {
            Store = new DataStore(_testDirectory);
            Store.Initialize();
            Service = new FileAssistantService(Store);
            Settings = new FileDesktopFolderSettings(Store);
            FirstKey = "collection:" + Service.Catalog.CreateCollection("项目文档").Id;
            SecondKey = "collection:" + Service.Catalog.CreateCollection("照片").Id;
            ThirdKey = "collection:" + Service.Catalog.CreateCollection("尚未选择").Id;
        }

        internal DataStore Store { get; }
        internal FileAssistantService Service { get; }
        internal FileDesktopFolderSettings Settings { get; }
        internal string FirstKey { get; }
        internal string SecondKey { get; }
        internal string ThirdKey { get; }

        public void Dispose()
        {
            Service.Dispose();
            if (Directory.Exists(_testDirectory)) Directory.Delete(_testDirectory, recursive: true);
        }
    }
}
