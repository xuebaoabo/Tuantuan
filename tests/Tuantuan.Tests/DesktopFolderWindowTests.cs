using System.Collections;
using System.Reflection;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Tuantuan.Data;
using Tuantuan.Files;
using Tuantuan.Files.Views;
using Xunit;

namespace Tuantuan.Tests;

/// <summary>桌面文件夹只在隔离数据库和无窗口句柄的 WPF 布局上验证，不显示或操作用户桌面。</summary>
[Collection("Hidden WPF draft lifecycle")]
public sealed class DesktopFolderWindowTests(HiddenWpfHost host)
{
    [Fact]
    public void ParameterlessConstructors_LoadDesignerLayoutWithoutServiceOrNativeWindow()
    {
        host.Run(() =>
        {
            var window = new DesktopFolderWindow();
            try
            {
                var selector = new DesktopFoldersPage();
                Assert.Null(Field(window, "_service"));
                Assert.Null(Field(window, "_settings"));
                Assert.Null(Field(selector, "_service"));
                Assert.False(window.IsVisible);
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window).Handle);
                Assert.NotNull(window.FolderButton.Template);
                Assert.Equal("工作文档", window.FolderStack.FolderName);
                Assert.Equal(380, window.Width);
                Assert.Equal(430, window.Height);
                Assert.Equal(360, window.FolderStack.Width);
                Assert.Equal(410, window.FolderStack.Height);
                Assert.Null(window.FindName("StatusSurface"));
                Assert.Null(window.FindName("StatusText"));
                Assert.Null(window.FindName("PaginationPanel"));
                Assert.Null(window.FindName("PreviousButton"));
                Assert.Null(window.FindName("NextButton"));
                Assert.Null(window.FindName("PageText"));
                Assert.Same(window.FolderStack, Assert.Single(window.RootPanel.Children.Cast<UIElement>()));
                Assert.Empty(selector.ChoiceTree.Items);
                Assert.Empty(selector.GetSelectedNodeKeys());
                Assert.NotNull(selector.ApplyButton.Style);
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void RefreshFolder_CollectionRenamed_UpdatesDockNameAndFullTooltipWithinCompactLabel()
    {
        using var context = new DesktopFolderContext();
        FileCollectionTreeNode node = context.Node("背包");
        host.Run(() =>
        {
            DesktopFolderWindow window = context.CreateWindow(node);
            try
            {
                window.RootPanel.Visibility = Visibility.Collapsed;
                window.DockHandle.Visibility = Visibility.Visible;
                LayoutDockLabel(window);
                Assert.Equal("背包", window.DockHandleName.Text);
                Assert.Equal("背包", window.DockHandleName.ToolTip);

                const string renamed = "背包项目设备接口协议、联调说明、问题反馈与归档资料的完整文件夹名称";
                context.Service.Catalog.RenameCollection(node.Collection!.Id, renamed);
                window.RefreshFolder();
                LayoutDockLabel(window);

                Assert.Equal(renamed, window.FolderStack.FolderName);
                Assert.Equal(renamed, window.DockHandleName.Text);
                Assert.Equal(renamed, window.DockHandleName.ToolTip);
                Assert.Equal(TextTrimming.CharacterEllipsis, window.DockHandleName.TextTrimming);
                Assert.Equal(TextWrapping.NoWrap, window.DockHandleName.TextWrapping);
                Assert.Equal(32, window.DockHandle.ActualWidth);
                Assert.Equal(36, window.DockHandle.ActualHeight);
                Assert.Equal(Visibility.Collapsed, window.DockHandleGlyph.Visibility);
                Assert.Equal(Visibility.Collapsed, window.DockHandleName.Visibility);
                Assert.Equal(0, window.DockHandleName.ActualWidth);
                RenderWindow(window, "dock-vertical-name.png");
                Assert.Equal(node.Key, window.NodeKey);
                Assert.False(window.IsVisible);
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window).Handle);
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void DisplayModeMenu_PersistsEachChoiceAndReservesPinForFloatingWithoutChangingVisuals()
    {
        using var context = new DesktopFolderContext();
        FileCollectionTreeNode node = context.Node("背包");
        host.Run(() =>
        {
            var window = context.CreateWindow(node);
            try
            {
                object originalStack = window.FolderStack;
                Assert.Equal(FileDesktopFolderDisplayMode.Desktop, window.DisplayMode);
                Assert.True(window.DesktopModeButton.IsChecked);
                Assert.False(window.PinButton.IsEnabled);
                Assert.Equal("固定在最前", window.PinButton.Header);
                LayoutFolderMenu(window);
                AssertMenuCheck(window.DesktopModeButton, true);
                AssertMenuCheck(window.FloatingModeButton, false);
                AssertMenuCheck(window.PinButton, false);
                Assert.False(window.Topmost);
                Assert.False(window.IsDesktopAttached);
                Assert.True(window.RefreshDesktopAttachment());

                Click(window.FloatingModeButton);
                Assert.Equal(FileDesktopFolderDisplayMode.Floating, window.DisplayMode);
                Assert.Equal(FileDesktopFolderDisplayMode.Floating, Assert.Single(context.Settings.Load()).DisplayMode);
                Assert.True(window.FloatingModeButton.IsChecked);
                Assert.True(window.PinButton.IsEnabled);
                Assert.Equal("固定在最前", window.PinButton.Header);
                AssertMenuCheck(window.DesktopModeButton, false);
                AssertMenuCheck(window.FloatingModeButton, true);
                Click(window.PinButton);
                Assert.True(window.Topmost);
                Assert.True(Assert.Single(context.Settings.Load()).IsTopmost);
                Assert.Equal("固定在最前", window.PinButton.Header);
                AssertMenuCheck(window.PinButton, true);

                // 文件操作会临时降低实际 Topmost，菜单应继续表达已保存的置顶选择。
                SetField(window, "_isExecuting", true);
                window.Topmost = false;
                LayoutFolderMenu(window);
                Assert.False(window.PinButton.IsEnabled);
                Assert.Equal("固定在最前", window.PinButton.Header);
                AssertMenuCheck(window.PinButton, true);
                SetField(window, "_isExecuting", false);
                window.Topmost = true;
                LayoutFolderMenu(window);
                Assert.True(window.PinButton.IsEnabled);
                Click(window.PinButton);
                Assert.False(window.Topmost);
                Assert.False(Assert.Single(context.Settings.Load()).IsTopmost);
                Assert.Equal("固定在最前", window.PinButton.Header);
                AssertMenuCheck(window.PinButton, false);
                Click(window.PinButton);

                Click(window.DesktopModeButton);
                Assert.Equal(FileDesktopFolderDisplayMode.Desktop, window.DisplayMode);
                Assert.False(window.Topmost);
                Assert.False(window.PinButton.IsEnabled);
                Assert.Equal("固定在最前", window.PinButton.Header);
                AssertMenuCheck(window.PinButton, false);
                Assert.True(Assert.Single(context.Settings.Load()).IsTopmost);
                Click(window.FloatingModeButton);
                Assert.True(window.Topmost);
                Assert.Same(originalStack, window.FolderStack);
                Assert.Equal(380, window.Width);
                Assert.Equal(430, window.Height);
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window).Handle);
            }
            finally { window.Close(); }
            var reopened = new DesktopFolderWindow(context.Service, context.Settings, Assert.Single(context.Settings.Load()), (_, _) => { });
            try
            {
                Assert.Equal(FileDesktopFolderDisplayMode.Floating, reopened.DisplayMode);
                Assert.True(reopened.Topmost);
                Assert.True(reopened.PinButton.IsEnabled);
                LayoutFolderMenu(reopened);
                Assert.Equal("固定在最前", reopened.PinButton.Header);
                AssertMenuCheck(reopened.PinButton, true);
                Assert.False(reopened.IsVisible);
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(reopened).Handle);
            }
            finally { reopened.Close(); }
        });
    }

    [Fact]
    public void CloseStaleWindow_PreservesModeChangedBySelectionPageAndPhysicalScreenPosition()
    {
        using var context = new DesktopFolderContext();
        FileCollectionTreeNode node = context.Node("背包");
        host.Run(() =>
        {
            context.Settings.SetVisibleNodes([node.Key]);
            context.Settings.SavePlacement(Assert.Single(context.Settings.Load()) with { ScreenLeft = -900, ScreenTop = 140 });
            var window = new DesktopFolderWindow(context.Service, context.Settings, Assert.Single(context.Settings.Load()), (_, _) => { });
            context.Settings.SetDisplayMode(node.Key, FileDesktopFolderDisplayMode.Floating);
            window.Close();
            FileDesktopFolderPlacement saved = Assert.Single(context.Settings.Load());
            Assert.Equal(FileDesktopFolderDisplayMode.Floating, saved.DisplayMode);
            Assert.Equal(-900, saved.ScreenLeft);
            Assert.Equal(140, saved.ScreenTop);
            Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window).Handle);
        });
    }

    [Fact]
    public void CollectionScope_PaginatesTheSameFourCardsInsideTheFolder()
    {
        using var context = new DesktopFolderContext();
        FileCollectionTreeNode backpack = context.Node("背包");
        string[] expectedNames = context.Files(backpack).Select(file => file.Name).ToArray();
        host.Run(() =>
        {
            DesktopFolderWindow window = context.CreateWindow(backpack);
            try
            {
                Assert.Equal("背包", window.FolderStack.FolderName);
                Assert.Contains("6 份文件", window.FolderStack.Summary);
                Assert.Equal(expectedNames.Take(4), Rows(window).Select(row => row.Name));
                Assert.Equal(Rows(window), window.FolderStack.Cards!.Cast<DesktopFolderWindow.DesktopFileRow>());
                Assert.Contains("1/2 页", window.FolderStack.Summary);

                Assert.True(RaiseWheel(window, -120).Handled);

                Assert.Equal(expectedNames.Skip(4), Rows(window).Select(row => row.Name));
                Assert.Equal(Rows(window), window.FolderStack.Cards!.Cast<DesktopFolderWindow.DesktopFileRow>());
                Assert.Contains("2/2 页", window.FolderStack.Summary);
                Assert.DoesNotContain(Rows(window), row => row.Path == context.Unrelated.Path);
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window).Handle);
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void PreviewPaging_WheelAndKeyboardRespectBoundariesWithoutFooterControls()
    {
        using var context = new DesktopFolderContext();
        FileCollectionTreeNode node = context.Node("背包");
        string[] expectedNames = context.Files(node).Select(file => file.Name).ToArray();
        host.Run(() =>
        {
            DesktopFolderWindow window = context.CreateWindow(node);
            try
            {
                Hover(window.FolderStack, true);
                Assert.Null(window.FindName("StatusSurface"));
                Assert.Null(window.FindName("PaginationPanel"));
                Assert.Contains("1/2 页", window.FolderStack.Summary);
                Assert.True(RaiseWheel(window, -60).Handled);
                Assert.Equal(expectedNames.Take(4), Rows(window).Select(row => row.Name));
                RaiseWheel(window, -60);
                Assert.Equal(expectedNames.Skip(4), Rows(window).Select(row => row.Name));
                Assert.Contains("2/2 页", window.FolderStack.Summary);
                RaiseWheel(window, -120);
                Assert.Equal(expectedNames.Skip(4), Rows(window).Select(row => row.Name));
                RaiseWheel(window, 120);
                Assert.Equal(expectedNames.Take(4), Rows(window).Select(row => row.Name));
                RaiseWheel(window, 120);
                Assert.Contains("1/2 页", window.FolderStack.Summary);

                RaiseWheel(window, -60);
                RaiseWheel(window, 60);
                RaiseWheel(window, -60);
                Assert.Contains("1/2 页", window.FolderStack.Summary);
                Hover(window.FolderStack, false);
                RaiseWheel(window, -60);
                Assert.Contains("1/2 页", window.FolderStack.Summary);
                RaiseWheel(window, -60);
                Assert.Contains("2/2 页", window.FolderStack.Summary);

                Assert.True(RaisePageKey(window, Key.PageUp).Handled);
                Assert.Contains("1/2 页", window.FolderStack.Summary);
                Assert.True(RaisePageKey(window, Key.PageDown).Handled);
                Assert.Contains("2/2 页", window.FolderStack.Summary);
                foreach (string fieldName in new[] { "_isExecuting", "_isDragging" })
                {
                    SetField(window, fieldName, true);
                    Assert.False(RaiseWheel(window, 120).Handled);
                    Assert.False(RaisePageKey(window, Key.PageUp).Handled);
                    Assert.Contains("2/2 页", window.FolderStack.Summary);
                    SetField(window, fieldName, false);
                }
                Assert.Null(window.FindName("StatusSurface"));
                Assert.Null(window.FindName("PaginationPanel"));
                Assert.DoesNotContain(Rows(window), row => row.Path == context.Unrelated.Path);
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window).Handle);
            }
            finally
            {
                SetField(window, "_isExecuting", false);
                SetField(window, "_isDragging", false);
                window.Close();
            }
        });
    }

    [Fact]
    public void VirtualParentScope_MergesOnlyDescendantsAndDeduplicatesMemberships()
    {
        using var context = new DesktopFolderContext();
        FileCollectionTreeNode protocol = context.Node("设备协议");
        FileCollectionTreeNode camera = context.Node("海康光电");
        ManagedFile sharedFile = context.Files(context.Node("背包"))[0];
        context.Service.Catalog.SetCollection(sharedFile.Id, camera.Collection!.Id, true);
        Assert.Null(protocol.Collection);
        host.Run(() =>
        {
            DesktopFolderWindow window = context.CreateWindow(protocol);
            try
            {
                var visiblePathList = Rows(window).Select(row => row.Path).ToList();
                RaiseWheel(window, -120);
                visiblePathList.AddRange(Rows(window).Select(row => row.Path));

                Assert.Equal(7, visiblePathList.Count);
                Assert.Equal(7, visiblePathList.Distinct(StringComparer.OrdinalIgnoreCase).Count());
                Assert.DoesNotContain(context.Unrelated.Path, visiblePathList);
                Assert.DoesNotContain(context.RootFile.Path, visiblePathList);
                Assert.Contains("7 份文件", window.FolderStack.Summary);
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void FolderHover_IsTransientAndClosingKeepsComponentEnabled()
    {
        using var context = new DesktopFolderContext();
        FileCollectionTreeNode backpack = context.Node("背包");
        host.Run(() =>
        {
            DesktopFolderWindow window = context.CreateWindow(backpack);
            Assert.False(window.FolderStack.IsExpanded);
            FileDesktopFolderPlacement before = Assert.Single(context.Settings.Load());
            Hover(window.FolderStack, true);
            Assert.True(window.FolderStack.IsExpanded);
            Assert.Equal(before, Assert.Single(context.Settings.Load()));
            Assert.Null(Assert.Single(context.Settings.Load()).Left);
            Hover(window.FolderStack, false);
            PumpUntil(() => !window.FolderStack.IsExpanded);
            Hover(window.FolderStack, true);
            window.Close();

            Assert.True(window.IsClosed);
            Assert.Equal(backpack.Key, Assert.Single(context.Settings.Load()).NodeKey);
            var reopened = new DesktopFolderWindow(context.Service, context.Settings, Assert.Single(context.Settings.Load()), (_, _) => { });
            try
            {
                Assert.False(reopened.FolderStack.IsExpanded);
                Assert.Contains("双击打开", reopened.FolderStack.Summary);
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(reopened).Handle);
            }
            finally { reopened.Close(); }
        });
    }

    [Fact]
    public void FolderDoubleClick_OpensOnlyItsCardPageAndLeavingFolderEndsExpansion()
    {
        using var context = new DesktopFolderContext();
        FileCollectionTreeNode node = context.Node("背包");
        context.Settings.SetVisibleNodes([node.Key]);
        host.Run(() =>
        {
            var openedKeys = new List<string>();
            var window = new DesktopFolderWindow(context.Service, context.Settings, Assert.Single(context.Settings.Load()),
                (_, _) => Assert.Fail("双击不应改为打开工作台列表。"), openedKeys.Add);
            try
            {
                Hover(window.FolderStack, true);
                Click(window.FolderButton);
                Assert.Empty(openedKeys);
                Assert.True(window.FolderStack.IsExpanded);
                var doubleClick = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
                    { RoutedEvent = Mouse.PreviewMouseDownEvent };
                typeof(MouseButtonEventArgs).GetProperty(nameof(MouseButtonEventArgs.ClickCount))!.SetValue(doubleClick, 2);
                window.FolderButton.RaiseEvent(doubleClick);
                Assert.True(doubleClick.Handled);
                Assert.Equal(node.Key, Assert.Single(openedKeys));
                var rightDoubleClick = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Right)
                    { RoutedEvent = Mouse.PreviewMouseDownEvent };
                typeof(MouseButtonEventArgs).GetProperty(nameof(MouseButtonEventArgs.ClickCount))!.SetValue(rightDoubleClick, 2);
                window.FolderButton.RaiseEvent(rightDoubleClick);
                Assert.Single(openedKeys);

                Hover(window.FolderStack, false);
                PumpUntil(() => !window.FolderStack.IsExpanded);
                Assert.False(window.FolderStack.KeepExpanded);
                Assert.All(context.Files(node), file => Assert.Null(context.Service.Catalog.FindFile(file.Id)!.LastOpenedUtc));
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window).Handle);
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public async Task StarAction_RevalidatesLatestStateAndChangesOnlyTargetFile()
    {
        using var context = new DesktopFolderContext();
        FileCollectionTreeNode backpack = context.Node("背包");
        ManagedFile target = context.Files(backpack)[0];
        ManagedFile other = context.Files(backpack)[1];
        var receiptList = new List<FileReceipt>();
        context.Service.Receipt += receiptList.Add;
        DesktopFolderWindow? window = null;
        host.Run(() => window = context.CreateWindow(backpack));
        try
        {
            context.Service.Catalog.SetStarred(target.Id, true);
            await ExecuteActionAsync(window!, target.Id, "star");
            host.Run(() =>
            {
                Assert.False(context.Service.Catalog.FindFile(target.Id)!.Starred);
                Assert.False(context.Service.Catalog.FindFile(other.Id)!.Starred);
                Assert.False(context.Service.Catalog.FindFile(context.Unrelated.Id)!.Starred);
                Assert.Contains(receiptList, receipt => receipt.Message == "操作已完成" && !receipt.IsError);
                Assert.Equal("加入星标收藏", Rows(window!).Single(row => row.Path == target.Path).StarMenuText);
                Assert.True(File.Exists(target.Path));
            });
        }
        finally { host.Run(() => window!.Close()); }
    }

    [Fact]
    public async Task FileAction_RemovedOrOutsideFolder_IsRejectedBeforeOpeningOrMutating()
    {
        using var context = new DesktopFolderContext();
        FileCollectionTreeNode backpack = context.Node("背包");
        ManagedFile target = context.Files(backpack)[0];
        var receiptList = new List<FileReceipt>();
        context.Service.Receipt += receiptList.Add;
        DesktopFolderWindow? window = null;
        host.Run(() => window = context.CreateWindow(backpack));
        try
        {
            context.Service.Catalog.ForgetFile(target.Id);
            await ExecuteActionAsync(window!, target.Id, "open");
            host.Run(() =>
            {
                FileReceipt receipt = Assert.Single(receiptList);
                Assert.Equal("这份文件已不在当前文件夹中。", receipt.Message);
                Assert.True(receipt.IsError);
                Assert.False(context.Service.Catalog.FindFile(target.Id)!.IsManaged);
                Assert.True(File.Exists(target.Path));
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window!).Handle);
            });

            await ExecuteActionAsync(window!, context.Unrelated.Id, "star");
            host.Run(() =>
            {
                Assert.False(context.Service.Catalog.FindFile(context.Unrelated.Id)!.Starred);
                Assert.Equal(2, receiptList.Count);
                Assert.All(receiptList, receipt =>
                {
                    Assert.Equal("这份文件已不在当前文件夹中。", receipt.Message);
                    Assert.True(receipt.IsError);
                });
            });
        }
        finally { host.Run(() => window!.Close()); }
    }

    [Fact]
    public void HideFolder_RemovesOnlyDesktopPlacementAndRetainsCollectionAndOriginalFiles()
    {
        using var context = new DesktopFolderContext();
        FileCollectionTreeNode backpack = context.Node("背包");
        FileCollectionTreeNode camera = context.Node("海康光电");
        IReadOnlyList<ManagedFile> originals = context.Files(backpack);
        context.Settings.SetVisibleNodes([backpack.Key, camera.Key]);
        host.Run(() =>
        {
            var window = new DesktopFolderWindow(context.Service, context.Settings,
                context.Settings.Load().Single(placement => placement.NodeKey == backpack.Key), (_, _) => { });
            try
            {
                Click(window.HideFolderButton);
                Assert.True(window.IsClosed);
                Assert.Equal(camera.Key, Assert.Single(context.Settings.Load()).NodeKey);
                Assert.Equal(backpack.Key, context.Node("背包").Key);
                foreach (ManagedFile file in originals)
                {
                    Assert.True(File.Exists(file.Path));
                    Assert.True(context.Service.Catalog.FindFile(file.Id)!.IsManaged);
                }
            }
            finally { if (!window.IsClosed) window.Close(); }
        });
    }

    [Fact]
    public void Selector_ParentAndChildSelectionsAreIndependentAndPreviewUsesSelectedFolder()
    {
        using var context = new DesktopFolderContext();
        FileCollectionTreeNode root = context.Node("工作文档");
        FileCollectionTreeNode backpack = context.Node("背包");
        FileCollectionTreeNode protocol = context.Node("设备协议");
        host.Run(() =>
        {
            FileTheme.SetMode(context.Store, FileTheme.ClassicMode);
            var selector = new DesktopFoldersPage(context.Service);
            selector.ReloadChoices([root.Key]);
            Assert.Equal([root.Key], selector.GetSelectedNodeKeys());
            object backpackChoice = Choices(selector).Single(choice => Property<string>(choice, "Key") == backpack.Key);
            object rootChoice = Choices(selector).Single(choice => Property<string>(choice, "Key") == root.Key);
            object protocolChoice = Choices(selector).Single(choice => Property<string>(choice, "Key") == protocol.Key);

            SetProperty(backpackChoice, "IsSelected", true);
            Assert.Equal(new[] { root.Key, backpack.Key }.Order(), selector.GetSelectedNodeKeys().Order());
            SetProperty(rootChoice, "IsSelected", false);

            Assert.Equal([backpack.Key], selector.GetSelectedNodeKeys());
            Assert.False(Property<bool>(protocolChoice, "IsSelected"));
            Assert.Equal("背包", selector.StackPreview.FolderName);
            Assert.Equal("6 个文件", selector.StackPreview.Summary);
            Assert.Equal(context.Files(backpack).Take(4).Select(file => file.Name),
                selector.StackPreview.Cards!.Cast<DesktopFolderWindow.DesktopFileRow>().Select(file => file.Name));
            Assert.False(selector.StackPreview.IsExpanded);
            Hover(selector.StackPreview, true);
            Assert.True(selector.StackPreview.IsExpanded);
            Assert.Equal(Visibility.Collapsed, selector.StackPreview.MenuButton.Visibility);
            SetProperty(protocolChoice, "IsExpanded", false);
            selector.ReloadChoices(selector.GetSelectedNodeKeys());
            Assert.False(Property<bool>(Choices(selector).Single(choice => Property<string>(choice, "Key") == protocol.Key), "IsExpanded"));
            Assert.Equal([backpack.Key], selector.GetSelectedNodeKeys());
            Assert.Empty(context.Settings.Load());

            SetProperty(Choices(selector).Single(choice => Property<string>(choice, "Key") == protocol.Key), "IsExpanded", true);
            RenderSurface(selector, 980, 720, "selector.png");
        });
    }

    [Fact]
    public void RealFolder_RendersCollapsedExpandedAndDarkCardsOffscreenWithSharedMenus()
    {
        using var context = new DesktopFolderContext();
        host.Run(() =>
        {
            FileTheme.SetMode(context.Store, FileTheme.ClassicMode);
            DesktopFolderWindow window = context.CreateWindow(context.Node("背包"));
            try
            {
                double collapsedHeight = RenderWindow(window, "folder-collapsed.png");
                Hover(window.FolderStack, true);
                double expandedHeight = RenderWindow(window, "folder-expanded.png");
                Assert.Equal(430, collapsedHeight);
                Assert.Equal(collapsedHeight, expandedHeight);
                Assert.Equal(4, Rows(window).Length);
                Button[] fileButtons = VisualDescendants(window.FileCards).OfType<Button>()
                    .Where(button => button.DataContext is DesktopFolderWindow.DesktopFileRow).ToArray();
                Assert.Equal(4, fileButtons.Length);
                var menuList = new List<FileContextMenu>();
                foreach (Button button in fileButtons)
                {
                    FileContextMenu menu = Assert.IsType<FileContextMenu>(button.ContextMenu);
                    menuList.Add(menu);
                    menu.PlacementTarget = button;
                    Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.DataBind, new Action(() => { }));
                    menu.Measure(new Size(280, 500));
                    menu.Arrange(new Rect(0, 0, 280, 500));
                    menu.UpdateLayout();
                    Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.DataBind, new Action(() => { }));
                    Assert.False(menu.ShowSelectionActions);
                    Assert.Equal(new[] { "open", "reveal", "copy-path", "star", "move", "rename", "forget" },
                        menu.Items.OfType<MenuItem>().Where(item => item.Visibility == Visibility.Visible).Select(item => item.Tag));
                    var row = Assert.IsType<DesktopFolderWindow.DesktopFileRow>(button.DataContext);
                    Assert.Same(row, menu.DataContext);
                    Assert.Same(row.OpenCommand, button.Command);
                    Assert.Same(row.StarCommand, menu.Items.OfType<MenuItem>().Single(item => Equals(item.Tag, "star")).Command);
                }
                Assert.Equal(4, menuList.Distinct().Count());

                FileTheme.SetMode(context.Store, FileTheme.DarkMode);
                RenderWindow(window, "dark-expanded.png");
                Assert.True(window.FolderStack.IsDark);
                Assert.True(window.FolderStack.IsExpanded);
                FileTheme.SetMode(context.Store, FileTheme.LightMode);
                Assert.False(window.FolderStack.IsDark);
                Assert.False(window.IsVisible);
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window).Handle);
            }
            finally
            {
                window.Close();
                FileTheme.SetMode(context.Store, FileTheme.ClassicMode);
            }
        });
    }

    [Fact]
    public async Task RefreshThumbnails_AuthorizedImage_UpdatesOnlyItsCurrentCard()
    {
        using var context = new DesktopFolderContext();
        FileCollectionTreeNode backpack = context.Node("背包");
        ManagedFile image = CreateThumbnailFile(context, backpack);
        DesktopFolderWindow? window = null;
        Task? refresh = null;
        host.Run(() =>
        {
            window = context.CreateWindow(backpack);
            refresh = window.RefreshThumbnailsAsync();
        });
        try
        {
            await refresh!.WaitAsync(TimeSpan.FromSeconds(10));
            host.Run(() =>
            {
                DesktopFolderWindow.DesktopFileRow card = Rows(window!).Single(row => row.File.Id == image.Id);
                Assert.True(card.HasThumbnail);
                Assert.True(Assert.IsAssignableFrom<BitmapSource>(card.Thumbnail).IsFrozen);
                Assert.All(Rows(window!).Where(row => row != card), row => Assert.Null(row.Thumbnail));
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window!).Handle);
            });
        }
        finally { host.Run(() => window!.Close()); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RefreshThumbnails_PageChangedOrWindowClosed_DoesNotUpdateObsoleteCards(bool closeWindow)
    {
        using var context = new DesktopFolderContext();
        FileCollectionTreeNode backpack = context.Node("背包");
        ManagedFile image = CreateThumbnailFile(context, backpack);
        DesktopFolderWindow? window = null;
        Task? refresh = null;
        int obsoleteNotifications = 0;
        host.Run(() =>
        {
            window = context.CreateWindow(backpack);
            DesktopFolderWindow.DesktopFileRow[] originalCards = Rows(window);
            Assert.Contains(originalCards, card => card.File.Id == image.Id);
            refresh = window.RefreshThumbnailsAsync();
            if (closeWindow) window.Close();
            else RaiseWheel(window, -120);
            // 在离开原页面后才观察旧卡片；此前已经成功的缩略图不算迟到结果。
            foreach (DesktopFolderWindow.DesktopFileRow card in originalCards)
                card.PropertyChanged += (_, _) => obsoleteNotifications++;
        });
        try
        {
            await refresh!.WaitAsync(TimeSpan.FromSeconds(10));
            host.Run(() =>
            {
                Assert.Equal(0, obsoleteNotifications);
                if (closeWindow) Assert.True(window!.IsClosed);
                else
                {
                    Assert.DoesNotContain(Rows(window!), row => row.File.Id == image.Id);
                    Assert.All(Rows(window!), row => Assert.Null(row.Thumbnail));
                    Assert.Contains("2/2 页", window!.FolderStack.Summary);
                }
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window!).Handle);
            });
        }
        finally { host.Run(() => { if (!window!.IsClosed) window.Close(); }); }
    }

    [Fact]
    public void WorkbenchDesktopFoldersPage_AppliesAndRestoresOnlyDesktopSelection()
    {
        using var context = new DesktopFolderContext();
        host.Run(() =>
        {
            var window = new FilesWindow(context.Service);
            try
            {
                window.NavigateTo("desktop-folders");
                var page = Assert.IsType<DesktopFoldersPage>(Field(window, "_desktopFoldersPage"));
                string key = context.Node("背包").Key;
                int fileCount = context.Service.Catalog.CountFiles();
                page.ReloadChoices([key]);
                Click(page.ApplyButton);
                Assert.Equal(key, Assert.Single(context.Settings.Load()).NodeKey);
                Assert.Equal(fileCount, context.Service.Catalog.CountFiles());
                Assert.Equal("desktop-folders", Field(window, "_view"));
                page.ReloadChoices([]);
                Click(page.ApplyButton);
                Assert.Empty(context.Settings.Load());
                Assert.Equal(fileCount, context.Service.Catalog.CountFiles());
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window).Handle);
            }
            finally { window.Close(); }
            var reopened = new FilesWindow(context.Service);
            try
            {
                Assert.Equal("desktop-folders", Field(reopened, "_view"));
                Assert.IsType<DesktopFoldersPage>(Field(reopened, "_desktopFoldersPage"));
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(reopened).Handle);
            }
            finally { reopened.Close(); }
        });
    }

    private async Task ExecuteActionAsync(DesktopFolderWindow window, string fileId, string action)
    {
        Task? operation = null;
        host.Run(() => operation = window.ExecuteFileActionAsync(fileId, action));
        await operation!.WaitAsync(TimeSpan.FromSeconds(10));
    }

    private ManagedFile CreateThumbnailFile(DesktopFolderContext context, FileCollectionTreeNode node)
    {
        string path = Path.Combine(Path.GetDirectoryName(context.RootFile.Path)!, "00-本地图片.png");
        host.Run(() =>
        {
            const int width = 1200, height = 1800, stride = width * 4;
            byte[] pixelArray = new byte[stride * height];
            for (int index = 0; index < pixelArray.Length; index += 4)
            {
                pixelArray[index] = 80;
                pixelArray[index + 1] = 160;
                pixelArray[index + 2] = 210;
                pixelArray[index + 3] = 255;
            }
            BitmapSource bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixelArray, stride);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using FileStream stream = File.Create(path);
            encoder.Save(stream);
        });
        ManagedFile file = context.Service.Catalog.RegisterFile(path);
        context.Service.Catalog.SetContentReadGranted(file.Id, true);
        context.Service.Catalog.SetCollection(file.Id, node.Collection!.Id, true);
        return context.Service.Catalog.FindFile(file.Id, includeContent: false)!;
    }

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private static void Hover(UIElement element, bool entered) => element.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount)
        { RoutedEvent = entered ? Mouse.MouseEnterEvent : Mouse.MouseLeaveEvent });

    private static void PumpUntil(Func<bool> finished)
    {
        Stopwatch timeout = Stopwatch.StartNew();
        while (!finished() && timeout.Elapsed < TimeSpan.FromSeconds(3))
        {
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () => frame.Continue = false);
            Dispatcher.PushFrame(frame);
            Thread.Sleep(5);
        }
        Assert.True(finished(), "悬停结束后组件未及时收起。");
    }
    private static void Click(MenuItem item) => item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
    private static void LayoutDockLabel(DesktopFolderWindow window)
    {
        Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.DataBind, new Action(() => { }));
        window.DockSurface.Measure(new Size(window.Width, window.Height));
        window.DockSurface.Arrange(new Rect(0, 0, window.Width, window.Height));
        window.DockSurface.UpdateLayout();
    }

    private static void LayoutFolderMenu(DesktopFolderWindow window)
    {
        ContextMenu menu = window.FolderMenu;
        menu.PlacementTarget = window.FolderButton;
        menu.RaiseEvent(new RoutedEventArgs(ContextMenu.OpenedEvent));
        Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.DataBind, new Action(() => { }));
        menu.Measure(new Size(340, 620));
        menu.Arrange(new Rect(0, 0, 340, menu.DesiredSize.Height));
        menu.UpdateLayout();
    }

    private static void AssertMenuCheck(MenuItem item, bool isChecked)
    {
        Assert.Equal(isChecked, item.IsChecked);
        Assert.Equal(Visibility.Visible, Assert.IsType<Border>(item.Template.FindName("CheckIndicator", item)).Visibility);
        var checkMark = Assert.IsType<System.Windows.Shapes.Path>(item.Template.FindName("CheckMark", item));
        Assert.Equal(isChecked ? Visibility.Visible : Visibility.Collapsed, checkMark.Visibility);
    }

    private static MouseWheelEventArgs RaiseWheel(DesktopFolderWindow window, int delta)
    {
        var args = new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, delta) { RoutedEvent = Mouse.PreviewMouseWheelEvent };
        window.FolderStack.RaiseEvent(args);
        return args;
    }

    private static KeyEventArgs RaisePageKey(DesktopFolderWindow window, Key key)
    {
        var args = new KeyEventArgs(Keyboard.PrimaryDevice, new FolderPresentationSource(), Environment.TickCount, key)
            { RoutedEvent = Keyboard.PreviewKeyDownEvent };
        window.FolderStack.RaiseEvent(args);
        return args;
    }

    private static void SetField(object target, string name, object value) => target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(target, value);
    private static DesktopFolderWindow.DesktopFileRow[] Rows(DesktopFolderWindow window) => window.FileCards.Items.Cast<DesktopFolderWindow.DesktopFileRow>().ToArray();
    private static object? Field(object target, string name) => target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(target);
    private static T Property<T>(object target, string name) => (T)target.GetType().GetProperty(name)!.GetValue(target)!;
    private static void SetProperty(object target, string name, object value) => target.GetType().GetProperty(name)!.SetValue(target, value);

    private static IEnumerable<object> Choices(DesktopFoldersPage selector) => FlattenChoices(selector.ChoiceTree.Items.Cast<object>());

    private static IEnumerable<object> FlattenChoices(IEnumerable<object> choices)
    {
        foreach (object choice in choices)
        {
            yield return choice;
            foreach (object child in FlattenChoices(Property<IEnumerable>(choice, "Children").Cast<object>())) yield return child;
        }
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

    private static double RenderWindow(DesktopFolderWindow window, string filename)
    {
        FrameworkElement surface = Assert.IsAssignableFrom<FrameworkElement>(window.Content);
        window.Content = null;
        var canvas = new Border { Width = window.Width, Height = window.Height, Background = new SolidColorBrush(Color.FromRgb(24, 28, 36)), Child = surface };
        canvas.Resources.MergedDictionaries.Add(window.Resources);
        System.Windows.Documents.TextElement.SetFontFamily(canvas, window.FontFamily);
        try
        {
            canvas.Measure(new Size(window.Width, window.Height));
            double height = Math.Ceiling(canvas.DesiredSize.Height);
            RenderSurface(canvas, window.Width, height, filename);
            return height;
        }
        finally { canvas.Child = null; window.Content = surface; }
    }

    private static void RenderSurface(FrameworkElement surface, double width, double height, string filename)
    {
        surface.Measure(new Size(width, height));
        surface.Arrange(new Rect(0, 0, width, height));
        surface.UpdateLayout();
        Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.DataBind, new Action(() => { }));
        surface.UpdateLayout();
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(width), (int)Math.Ceiling(height), 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(surface);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        DirectoryInfo? workspace = new(AppContext.BaseDirectory);
        while (workspace is not null && !File.Exists(Path.Combine(workspace.FullName, "Tuantuan.slnx"))) workspace = workspace.Parent;
        Assert.NotNull(workspace);
        string directory = Path.Combine(workspace.FullName, "artifacts", "desktop-folders-preview");
        Directory.CreateDirectory(directory);
        string output = Path.Combine(directory, filename);
        string pending = output + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (FileStream stream = File.Create(pending)) encoder.Save(stream);
            File.Move(pending, output, overwrite: true);
        }
        finally { if (File.Exists(pending)) File.Delete(pending); }
    }

    private sealed class FolderPresentationSource : PresentationSource
    {
        public override Visual RootVisual { get; set; } = new DrawingVisual();
        public override bool IsDisposed => false;
        protected override CompositionTarget GetCompositionTargetCore() => null!;
    }

    private sealed class DesktopFolderContext : IDisposable
    {
        private readonly string _directory = Path.Combine(Path.GetTempPath(), "TuantuanDesktopFolderWindowTests", Guid.NewGuid().ToString("N"));
        internal DataStore Store { get; }
        internal FileAssistantService Service { get; }
        internal FileDesktopFolderSettings Settings { get; }
        internal ManagedFile Unrelated { get; }
        internal ManagedFile RootFile { get; }

        internal DesktopFolderContext()
        {
            Store = new DataStore(Path.Combine(_directory, "state"));
            Store.Initialize();
            Service = new FileAssistantService(Store);
            Settings = new FileDesktopFolderSettings(Store);
            string documents = Path.Combine(_directory, "工作文档");
            foreach (string relative in new[]
            {
                "工作目录说明.md", "设备协议/背包/01-设备接口协议.pdf", "设备协议/背包/02-使用说明.docx",
                "设备协议/背包/03-频段规划.xlsx", "设备协议/背包/04-修改意见.txt", "设备协议/背包/05-参考资料.md",
                "设备协议/背包/06-项目清单.csv", "设备协议/海康光电/相机接口协议.pdf"
            })
            {
                string path = Path.Combine(documents, relative.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, "隔离桌面组件测试数据，不访问用户文件。");
            }
            // 在创建任何 WPF 对象前完成隔离样本收纳，避免阻塞 Dispatcher。
            Service.IntakeAsync([documents]).GetAwaiter().GetResult();
            RootFile = Service.Catalog.LoadFiles().Single(file => file.Name == "工作目录说明.md");
            string unrelatedPath = Path.Combine(_directory, "未属于此文件夹.txt");
            File.WriteAllText(unrelatedPath, "无关收纳记录，用于检查集合边界。");
            Unrelated = Service.Catalog.RegisterFile(unrelatedPath);
        }

        internal FileCollectionTreeNode Node(string name) => Assert.Single(FlattenNodes(Service.LoadCollectionTree()), node => node.Name == name);
        internal IReadOnlyList<ManagedFile> Files(FileCollectionTreeNode node) => Service.Catalog.LoadFiles(new FileQuery
        {
            CollectionIds = node.CollectionIds, SortBy = "name", Descending = false, Limit = 100
        });

        internal DesktopFolderWindow CreateWindow(FileCollectionTreeNode node)
        {
            Settings.SetVisibleNodes([node.Key]);
            return new DesktopFolderWindow(Service, Settings, Assert.Single(Settings.Load()), (_, _) => { });
        }

        private static IEnumerable<FileCollectionTreeNode> FlattenNodes(IEnumerable<FileCollectionTreeNode> nodes)
        {
            foreach (FileCollectionTreeNode node in nodes)
            {
                yield return node;
                foreach (FileCollectionTreeNode child in FlattenNodes(node.Children)) yield return child;
            }
        }

        public void Dispose()
        {
            Service.Dispose();
            Assert.True(SpinWait.SpinUntil(() => Service.Tasks.All(task => task.IsFinished), TimeSpan.FromSeconds(5)));
            Directory.Delete(_directory, recursive: true);
        }
    }
}
