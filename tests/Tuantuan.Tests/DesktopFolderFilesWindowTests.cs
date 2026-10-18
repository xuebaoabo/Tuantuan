using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Tuantuan.Data;
using Tuantuan.Files;
using Tuantuan.Files.Views;
using Xunit;

namespace Tuantuan.Tests;

/// <summary>独立文件夹页面仅使用临时数据库与离屏布局，绝不打开原文件或操作桌面。</summary>
[Collection("Hidden WPF draft lifecycle")]
public sealed class DesktopFolderFilesWindowTests(HiddenWpfHost host)
{
    [Fact]
    public void ParameterlessConstructor_LoadsDesignerLayoutWithoutRuntimeOrNativeWindow()
    {
        host.Run(() =>
        {
            var window = new DesktopFolderFilesWindow();
            try
            {
                Assert.Null(Field(window, "_service"));
                Assert.Null(Field(window, "_refreshTimer"));
                Assert.Null(window.Owner);
                Assert.Empty(window.FileCards.Items);
                Assert.NotNull(window.WorkbenchButton.Style);
                Assert.Equal("工作文档", window.FolderNameText.Text);
                Assert.True(window.ShowActivated);
                Assert.False(window.IsVisible);
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window).Handle);
            }
            finally { window.Close(); Assert.True(window.IsClosed); }
        });
    }

    [Fact]
    public void MembershipSummary_PreservesLiteralSlashAndSuppressesRealAncestorMembership()
    {
        using var context = new FolderPageContext();
        FileCollection manual = context.Service.Catalog.CreateCollection("手工 / 参考资料");
        context.Service.Catalog.SetCollection(context.Target.Id, manual.Id, true);
        host.Run(() =>
        {
            var window = context.CreateWindow(context.Backpack);
            try
            {
                DesktopFolderFilesWindow.FileCardRow row = Rows(window).Single(row => row.File.Id == context.Target.Id);
                Assert.Contains("手工 / 参考资料", row.MembershipSummary);
                Assert.Contains("背包", row.MembershipSummary);
                Assert.DoesNotContain("工作文档", row.MembershipSummary);
                context.Service.Catalog.RenameCollection(manual.Id, "手工 / 已确认");
                window.RefreshFolder();
                Assert.Contains("手工 / 已确认", Rows(window).Single(row => row.File.Id == context.Target.Id).MembershipSummary);
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void CardRefresh_RevokedLocationPermissionClearsThumbnailEvenWhenFileMetadataIsUnchanged()
    {
        using var context = new FolderPageContext();
        var location = new FileLocation { Path = Path.GetDirectoryName(context.Target.Path)!, CanReadContent = true };
        context.Service.Catalog.SaveLocation(location);
        host.Run(() =>
        {
            var window = context.CreateWindow(context.Backpack);
            try
            {
                DesktopFolderFilesWindow.FileCardRow row = Rows(window).Single(row => row.File.Id == context.Target.Id);
                BitmapSource thumbnail = BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgra32, null, new byte[] { 0, 120, 180, 255 }, 4);
                thumbnail.Freeze();
                row.Visual.SetThumbnail(thumbnail);
                row.Update(row.File);
                Assert.Same(thumbnail, row.Visual.Thumbnail);
                context.Service.Catalog.SaveLocation(location with { CanReadContent = false });
                row.Update(row.File);
                Assert.Null(row.Visual.Thumbnail);
                row.Visual.SetThumbnail(thumbnail);
                window.RefreshFolder();
                Assert.Null(Rows(window).Single(row => row.File.Id == context.Target.Id).Visual.Thumbnail);
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void CollectionScope_PaginatesTwentyFourCardsAndSearchesAcrossAllPages()
    {
        using var context = new FolderPageContext();
        host.Run(() =>
        {
            var window = context.CreateWindow(context.Backpack);
            try
            {
                Assert.Equal(24, Rows(window).Length);
                Assert.Equal("1 / 2", window.PageText.Text);
                Assert.Equal("30 份文件", window.FileCountText.Text);
                string[] firstPageIds = Rows(window).Select(row => row.File.Id).ToArray();
                Click(window.NextButton);
                Assert.Equal(6, Rows(window).Length);
                Assert.DoesNotContain(Rows(window), row => firstPageIds.Contains(row.File.Id));
                Assert.Equal("2 / 2", window.PageText.Text);
                window.SearchBox.Text = "29-";
                window.RefreshFolder();
                Assert.Equal("29-设备接口.pdf", Assert.Single(Rows(window)).File.Name);
                Assert.Equal("1 / 1", window.PageText.Text);
                Assert.False(window.PreviousButton.IsEnabled);
                Assert.False(window.NextButton.IsEnabled);
                window.SearchBox.Text = "隔离标签";
                window.RefreshFolder();
                Assert.Equal(context.Target.Id, Assert.Single(Rows(window)).File.Id);
                Assert.DoesNotContain(Rows(window), row => row.File.Id == context.OtherBackpackFile.Id);
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void VirtualParent_ShowsChildFoldersAndSearchIncludesDescendantsOnce()
    {
        using var context = new FolderPageContext();
        host.Run(() =>
        {
            var parent = context.CreateWindow(context.Protocol);
            var other = context.CreateWindow(context.OtherBackpack);
            try
            {
                Assert.Null(context.Protocol.Collection);
                Assert.Empty(Rows(parent));
                Assert.Equal(2, parent.FolderCards.Items.Count);
                parent.SearchBox.Text = "设备协议";
                parent.RefreshFolder();
                var ids = Rows(parent).Select(row => row.File.Id).ToList();
                Click(parent.NextButton);
                ids.AddRange(Rows(parent).Select(row => row.File.Id));
                Assert.Equal(31, ids.Count);
                Assert.Equal(31, ids.Distinct().Count());
                Assert.DoesNotContain(context.RootFile.Id, ids);
                Assert.DoesNotContain(context.OtherBackpackFile.Id, ids);
                Assert.Equal(context.Backpack.Name, context.OtherBackpack.Name);
                Assert.Equal(context.OtherBackpackFile.Id, Assert.Single(Rows(other)).File.Id);
            }
            finally { parent.Close(); other.Close(); }
        });
    }

    [Fact]
    public void FolderNavigation_ShowsOnlyDirectFiles_AndReturnsAlongBreadcrumbsWithinRoot()
    {
        using var context = new FolderPageContext();
        host.Run(() =>
        {
            using var page = new OffscreenFolderPage(context.CreateWindow(context.Root));
            DesktopFolderFilesWindow window = page.Window;
            Assert.Equal(context.RootFile.Id, Assert.Single(Rows(window)).File.Id);
            Assert.Equal(2, window.FolderCards.Items.Count);
            Assert.False(window.UpButton.IsEnabled);
            window.FileCards.SelectedItem = Assert.Single(Rows(window));
            // 双击的第一击会先选中子文件夹，不能因此抹掉父层最后选中的文件。
            window.FolderCards.SelectedItem = window.FolderCards.Items.Cast<DesktopFolderFilesWindow.FolderRow>().Single(row => row.Key == context.Protocol.Key);
            window.NavigateToFolder(context.Protocol.Key);
            page.Layout();
            Assert.Equal(context.Protocol.Key, window.CurrentNodeKey);
            Assert.Empty(Rows(window));
            Assert.Equal(2, window.FolderCards.Items.Count);
            window.NavigateToFolder(context.Backpack.Key);
            page.Layout();
            Assert.Equal(24, Rows(window).Length);
            Assert.Empty(window.FolderCards.Items);
            Assert.Equal(3, window.BreadcrumbItems.Items.Count);
            Click(window.UpButton);
            Assert.Equal(context.Protocol.Key, window.CurrentNodeKey);
            Click(window.UpButton);
            Assert.Equal(context.Root.Key, window.CurrentNodeKey);
            Assert.Equal(context.RootFile.Id, Assert.IsType<DesktopFolderFilesWindow.FileCardRow>(window.FileCards.SelectedItem).File.Id);
            Click(window.UpButton);
            Assert.Equal(context.Root.Key, window.CurrentNodeKey);
            window.NavigateToFolder("collection:missing");
            Assert.Equal(context.Root.Key, window.CurrentNodeKey);
        });
        host.Run(() =>
        {
            using var page = new OffscreenFolderPage(context.CreateWindow(context.Protocol));
            page.Window.NavigateToFolder(context.OtherBackpack.Key);
            Assert.Equal(context.Protocol.Key, page.Window.CurrentNodeKey);
        });
    }

    [Fact]
    public void CloseAndRestartService_RestoresIndependentWindowBoundsSelectionsAndScroll()
    {
        using var context = new FolderPageContext();
        string? targetId = null;
        double firstOffset = 0;
        host.Run(() =>
        {
            using (var page = new OffscreenFolderPage(context.CreateWindow(context.Backpack)))
            {
                page.Window.Width = 900; page.Window.Height = 620;
                page.Window.Left = 130; page.Window.Top = 190;
                page.Layout();
                DesktopFolderFilesWindow.FileCardRow target = Rows(page.Window)[17];
                targetId = target.File.Id;
                page.Window.FileCards.SelectedItem = target;
                page.Window.ContentScroll.ScrollToVerticalOffset(430);
                page.Layout();
                firstOffset = page.Window.ContentScroll.VerticalOffset;
                Assert.True(firstOffset > 0);
            }
            using (var page = new OffscreenFolderPage(context.CreateWindow(context.OtherBackpack)))
            {
                page.Window.Width = 1120; page.Window.Height = 780;
                page.Window.Left = 380; page.Window.Top = 210;
                page.Layout();
                page.Window.FileCards.SelectedItem = Assert.Single(Rows(page.Window));
            }
        });
        context.RestartService();
        host.Run(() =>
        {
            using var first = new OffscreenFolderPage(context.CreateWindow(context.Backpack));
            using var other = new OffscreenFolderPage(context.CreateWindow(context.OtherBackpack));
            Assert.Equal(900, first.Window.Width); Assert.Equal(620, first.Window.Height);
            Assert.Equal(130, first.Window.Left); Assert.Equal(190, first.Window.Top);
            Assert.Equal(targetId, Assert.IsType<DesktopFolderFilesWindow.FileCardRow>(first.Window.FileCards.SelectedItem).File.Id);
            Assert.InRange(Math.Abs(first.Window.ContentScroll.VerticalOffset - firstOffset), 0, 1);
            Assert.Equal(1120, other.Window.Width); Assert.Equal(780, other.Window.Height);
            Assert.Equal(380, other.Window.Left); Assert.Equal(210, other.Window.Top);
            Assert.Equal(context.OtherBackpackFile.Id, Assert.IsType<DesktopFolderFilesWindow.FileCardRow>(other.Window.FileCards.SelectedItem).File.Id);
            Assert.Equal(0, other.Window.ContentScroll.VerticalOffset);
            Assert.Null(context.Service.Catalog.FindFile(targetId!)!.LastOpenedUtc);
        });
    }

    [Fact]
    public void ChildFolderRoundTripAndRestart_RestorePerLevelSearchPageSelectionAndScroll()
    {
        using var context = new FolderPageContext();
        string? selectedId = null;
        double offset = 0;
        host.Run(() =>
        {
            using var page = new OffscreenFolderPage(context.CreateWindow(context.Root));
            DesktopFolderFilesWindow window = page.Window;
            window.FileCards.SelectedItem = Assert.Single(Rows(window));
            window.NavigateToFolder(context.Backpack.Key);
            window.SearchBox.Text = "设备接口";
            window.RefreshFolder();
            Click(window.NextButton);
            page.Layout();
            selectedId = Rows(window)[4].File.Id;
            window.FileCards.SelectedItem = Rows(window)[4];
            window.ContentScroll.ScrollToVerticalOffset(150);
            page.Layout();
            offset = window.ContentScroll.VerticalOffset;
            window.NavigateToFolder(context.Root.Key);
            page.Layout();
            Assert.Equal("", window.SearchBox.Text);
            Assert.Equal(context.RootFile.Id, Assert.IsType<DesktopFolderFilesWindow.FileCardRow>(window.FileCards.SelectedItem).File.Id);
            window.NavigateToFolder(context.Backpack.Key);
            page.Layout();
            Assert.Equal("设备接口", window.SearchBox.Text);
            Assert.Equal("2 / 2", window.PageText.Text);
            Assert.Equal(selectedId, Assert.IsType<DesktopFolderFilesWindow.FileCardRow>(window.FileCards.SelectedItem).File.Id);
            Assert.InRange(Math.Abs(window.ContentScroll.VerticalOffset - offset), 0, 1);
        });
        context.RestartService();
        host.Run(() =>
        {
            using var page = new OffscreenFolderPage(context.CreateWindow(context.Root));
            Assert.Equal(context.Backpack.Key, page.Window.CurrentNodeKey);
            Assert.Equal("设备接口", page.Window.SearchBox.Text);
            Assert.Equal("2 / 2", page.Window.PageText.Text);
            Assert.Equal(selectedId, Assert.IsType<DesktopFolderFilesWindow.FileCardRow>(page.Window.FileCards.SelectedItem).File.Id);
            page.Window.NavigateToFolder(context.Root.Key);
            page.Layout();
            Assert.Equal(context.RootFile.Id, Assert.IsType<DesktopFolderFilesWindow.FileCardRow>(page.Window.FileCards.SelectedItem).File.Id);
        });
    }

    [Fact]
    public void ReopenAndCloseBeforeLayout_PreservesPendingSelectionAndScroll()
    {
        using var context = new FolderPageContext();
        string? selectedId = null;
        double offset = 0;
        host.Run(() =>
        {
            using (var page = new OffscreenFolderPage(context.CreateWindow(context.Backpack)))
            {
                selectedId = Rows(page.Window)[19].File.Id;
                page.Window.FileCards.SelectedItem = Rows(page.Window)[19];
                page.Window.ContentScroll.ScrollToVerticalOffset(360);
                page.Layout();
                offset = page.Window.ContentScroll.VerticalOffset;
                Assert.True(offset > 0);
            }
            context.CreateWindow(context.Backpack).Close();
            using var reopened = new OffscreenFolderPage(context.CreateWindow(context.Backpack));
            Assert.Equal(selectedId, Assert.IsType<DesktopFolderFilesWindow.FileCardRow>(reopened.Window.FileCards.SelectedItem).File.Id);
            Assert.InRange(Math.Abs(reopened.Window.ContentScroll.VerticalOffset - offset), 0, 1);
        });
    }

    [Fact]
    public void CatalogRefresh_KeepsSelectedCardInstanceAndScroll_AndUserSelectionOverridesPendingRestore()
    {
        using var context = new FolderPageContext();
        host.Run(() =>
        {
            using (var page = new OffscreenFolderPage(context.CreateWindow(context.Backpack)))
            {
                DesktopFolderFilesWindow.FileCardRow selected = Rows(page.Window)[17];
                page.Window.FileCards.SelectedItem = selected;
                page.Window.ContentScroll.ScrollToVerticalOffset(330);
                page.Layout();
                double offset = page.Window.ContentScroll.VerticalOffset;
                context.Service.Catalog.SetStarred(selected.File.Id, true);
                page.Window.RefreshFolder();
                page.Layout();
                Assert.Same(selected, page.Window.FileCards.SelectedItem);
                Assert.InRange(Math.Abs(page.Window.ContentScroll.VerticalOffset - offset), 0, 1);
            }
            DesktopFolderFilesWindow window = context.CreateWindow(context.Backpack);
            DesktopFolderFilesWindow.FileCardRow userChoice = Rows(window)[0];
            window.FileCards.SelectedItem = userChoice;
            using var reopened = new OffscreenFolderPage(window);
            Assert.Same(userChoice, window.FileCards.SelectedItem);
            Assert.Equal(0, window.ContentScroll.VerticalOffset);
        });
    }

    [Fact]
    public void RemovedSelectedFileAndChildFolder_RefreshSafelyWithinRoot()
    {
        using var context = new FolderPageContext();
        host.Run(() =>
        {
            using var page = new OffscreenFolderPage(context.CreateWindow(context.Root));
            page.Window.NavigateToFolder(context.Backpack.Key);
            page.Layout();
            page.Window.FileCards.SelectedItem = Rows(page.Window).Single(row => row.File.Id == context.Target.Id);
            context.Service.Catalog.ForgetFile(context.Target.Id);
            page.Window.RefreshFolder();
            page.Layout();
            Assert.Null(page.Window.FileCards.SelectedItem);
            Assert.DoesNotContain(Rows(page.Window), row => row.File.Id == context.Target.Id);
            context.Service.Catalog.DeleteCollection(context.Backpack.Collection!.Id);
            page.Window.RefreshFolder();
            page.Layout();
            Assert.Equal(context.Protocol.Key, page.Window.CurrentNodeKey);
            Assert.Empty(Rows(page.Window));
            Assert.Single(page.Window.FolderCards.Items);
            Assert.True(File.Exists(context.Target.Path));
        });
    }

    [Fact]
    public void MissingNode_DoesNotFallBackToAllFilesAndDeletedNodeClearsCards()
    {
        using var context = new FolderPageContext();
        host.Run(() =>
        {
            var invalid = new DesktopFolderFilesWindow(context.Service, "collection:missing", (_, _) => { });
            var valid = context.CreateWindow(context.Backpack);
            try
            {
                Assert.Empty(Rows(invalid));
                Assert.Equal("0 份文件", invalid.FileCountText.Text);
                Assert.False(invalid.WorkbenchButton.IsEnabled);
                context.Service.Catalog.DeleteCollection(context.Backpack.Collection!.Id);
                valid.RefreshFolder();
                Assert.Empty(Rows(valid));
                Assert.Equal("文件夹已不可用", valid.FolderNameText.Text);
                Assert.False(valid.WorkbenchButton.IsEnabled);
                Assert.True(context.Service.Catalog.CountFiles() > 0);
            }
            finally { invalid.Close(); valid.Close(); }
        });
    }

    [Fact]
    public async Task SharedActions_UseFreshStarStateAndRejectOutsideOrRemovedMembers()
    {
        using var context = new FolderPageContext();
        DesktopFolderFilesWindow? window = null;
        host.Run(() => window = context.CreateWindow(context.Backpack));
        try
        {
            context.Service.Catalog.SetStarred(context.Target.Id, true);
            await ExecuteAsync(window!, context.Target.Id, "star");
            Assert.False(context.Service.Catalog.FindFile(context.Target.Id)!.Starred);
            await ExecuteAsync(window!, context.OtherBackpackFile.Id, "star");
            Assert.False(context.Service.Catalog.FindFile(context.OtherBackpackFile.Id)!.Starred);
            context.Service.Catalog.SetCollection(context.Target.Id, context.Backpack.Collection!.Id, false);
            foreach (string action in new[] { "open", "reveal", "copy-path", "star", "move", "rename", "forget" })
                await ExecuteAsync(window!, context.Target.Id, action);
            Assert.True(context.Service.Catalog.FindFile(context.Target.Id)!.IsManaged);
            Assert.False(context.Service.Catalog.FindFile(context.Target.Id)!.Starred);
            host.Run(() => Assert.Equal("这份文件已不在当前文件夹中。", window!.StatusText.Text));
            Assert.True(File.Exists(context.Target.Path));
        }
        finally { host.Run(() => window!.Close()); }
    }

    [Fact]
    public void SelectedCard_LocatesItsStableIdentityInWorkbenchAndRendersSharedMenu()
    {
        using var context = new FolderPageContext();
        host.Run(() =>
        {
            FileTheme.SetMode(context.Store, FileTheme.ClassicMode);
            string? requestedNode = null, requestedFile = null;
            var window = new DesktopFolderFilesWindow(context.Service, context.Backpack.Key, (node, file) => { requestedNode = node; requestedFile = file; });
            try
            {
                window.FileCards.SelectedItem = Rows(window)[1];
                Click(window.WorkbenchButton);
                Assert.Equal(context.Backpack.Key, requestedNode);
                Assert.Equal(Rows(window)[1].File.Id, requestedFile);
                RenderWindow(window);
                ListBoxItem card = Assert.IsType<ListBoxItem>(window.FileCards.ItemContainerGenerator.ContainerFromIndex(1));
                FileContextMenu menu = Assert.IsType<FileContextMenu>(card.ContextMenu);
                menu.PlacementTarget = card;
                FlushBindings();
                menu.Measure(new Size(280, 500)); menu.Arrange(new Rect(0, 0, 280, 500)); menu.UpdateLayout(); FlushBindings();
                Assert.False(menu.ShowSelectionActions);
                Assert.Equal(new[] { "open", "reveal", "copy-path", "star", "move", "rename", "forget" },
                    menu.Items.OfType<MenuItem>().Where(item => item.Visibility == Visibility.Visible).Select(item => item.Tag));
                Assert.Same(Rows(window)[1], menu.DataContext);
                Assert.Same(Rows(window)[1].StarCommand, menu.Items.OfType<MenuItem>().Single(item => Equals(item.Tag, "star")).Command);
                Assert.True(card.IsSelected);
                Assert.False(window.IsVisible);
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window).Handle);
                FileTheme.SetMode(context.Store, FileTheme.DarkMode);
                Assert.NotEqual(Color.FromRgb(253, 251, 247), Assert.IsType<SolidColorBrush>(((Border)window.Content).Background).Color);
            }
            finally { window.Close(); FileTheme.SetMode(context.Store, FileTheme.ClassicMode); }
        });
    }

    [Fact]
    public void FolderLayout_ShowsFoldersBeforeFiles_AndFitsMinimumWindowInBothThemes()
    {
        using var context = new FolderPageContext();
        foreach (string name in new[] { "设计参考.png", "项目计划.xlsx", "设备接口协议.pdf", "项目说明.docx", "资料归档.zip" })
        {
            string path = Path.Combine(Path.GetDirectoryName(context.RootFile.Path)!, name);
            File.WriteAllText(path, "离屏排版测试");
            ManagedFile file = context.Service.Catalog.RegisterFile(path);
            context.Service.Catalog.SetCollection(file.Id, context.Root.Collection!.Id, true);
        }
        host.Run(() =>
        {
            FileTheme.SetMode(context.Store, FileTheme.ClassicMode);
            DesktopFolderFilesWindow window = context.CreateWindow(context.Root);
            try
            {
                Assert.Equal(2, window.FolderCards.Items.Count);
                Assert.Equal(6, window.FileCards.Items.Count);
                RenderWindow(window, "folder-browser-hierarchy.png");
                FileTheme.SetMode(context.Store, FileTheme.DarkMode);
                RenderWindow(window, "folder-browser-hierarchy-dark.png");
                ListBoxItem darkFolder = Assert.IsType<ListBoxItem>(window.FolderCards.ItemContainerGenerator.ContainerFromIndex(0));
                Assert.Equal(Assert.IsType<SolidColorBrush>(window.Foreground).Color, Assert.IsType<SolidColorBrush>(darkFolder.Foreground).Color);
                window.Width = window.MinWidth; window.Height = window.MinHeight;
                RenderWindow(window, "folder-browser-minimum.png");
                Assert.True(window.ContentScroll.ViewportHeight > 100);
                Assert.Equal(0, window.ContentScroll.HorizontalOffset);
                Assert.False(window.IsVisible);
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window).Handle);
            }
            finally { window.Close(); FileTheme.SetMode(context.Store, FileTheme.ClassicMode); }
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ThumbnailWork_PageChangeOrClose_DoesNotWriteToAbandonedCards(bool closeWindow)
    {
        using var context = new FolderPageContext();
        ManagedFile image = CreateImage(context);
        DesktopFolderFilesWindow? window = null;
        Task? refresh = null;
        int lateNotifications = 0;
        host.Run(() =>
        {
            window = context.CreateWindow(context.Backpack);
            DesktopFolderFilesWindow.FileCardRow[] oldRows = Rows(window);
            Assert.Contains(oldRows, row => row.File.Id == image.Id);
            refresh = window.RefreshThumbnailsAsync();
            if (closeWindow) window.Close(); else Click(window.NextButton);
            foreach (DesktopFolderFilesWindow.FileCardRow row in oldRows)
                row.Visual.PropertyChanged += (_, _) => lateNotifications++;
        });
        try
        {
            await refresh!.WaitAsync(TimeSpan.FromSeconds(10));
            host.Run(() =>
            {
                Assert.Equal(0, lateNotifications);
                if (closeWindow)
                {
                    Assert.True(window!.IsClosed);
                    Assert.False(Rows(window)[0].StarCommand.CanExecute(null));
                    var timer = Assert.IsType<DispatcherTimer>(Field(window, "_refreshTimer"));
                    Assert.False(timer.IsEnabled);
                    context.Service.Catalog.SetStarred(context.Target.Id, true);
                    FlushBindings();
                    Assert.False(timer.IsEnabled);
                }
                else Assert.DoesNotContain(Rows(window!), row => row.File.Id == image.Id);
            });
        }
        finally { host.Run(() => { if (!window!.IsClosed) window.Close(); }); }
    }

    private async Task ExecuteAsync(DesktopFolderFilesWindow window, string fileId, string action)
    {
        Task? operation = null;
        host.Run(() => operation = window.ExecuteFileActionAsync(fileId, action));
        await operation!.WaitAsync(TimeSpan.FromSeconds(10));
    }

    private ManagedFile CreateImage(FolderPageContext context)
    {
        string path = Path.Combine(Path.GetDirectoryName(context.Target.Path)!, "00-授权图片.png");
        host.Run(() =>
        {
            const int width = 1600, height = 1800, stride = width * 4;
            byte[] pixels = new byte[stride * height];
            for (int index = 0; index < pixels.Length; index += 4) { pixels[index] = 60; pixels[index + 1] = 170; pixels[index + 2] = 210; pixels[index + 3] = 255; }
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, stride)));
            using FileStream stream = File.Create(path);
            encoder.Save(stream);
        });
        ManagedFile image = context.Service.Catalog.RegisterFile(path);
        context.Service.Catalog.SetCollection(image.Id, context.Backpack.Collection!.Id, true);
        context.Service.Catalog.SetContentReadGranted(image.Id, true);
        return image;
    }

    private static DesktopFolderFilesWindow.FileCardRow[] Rows(DesktopFolderFilesWindow window) => window.FileCards.Items.Cast<DesktopFolderFilesWindow.FileCardRow>().ToArray();
    private static object? Field(object target, string name) => target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(target);
    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private static void FlushBindings() => Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.DataBind, new Action(() => { }));

    private static void RenderWindow(DesktopFolderFilesWindow window, string filename = "folder-files-page.png")
    {
        FrameworkElement surface = Assert.IsAssignableFrom<FrameworkElement>(window.Content);
        window.Content = null;
        var canvas = new Border { Width = window.Width, Height = window.Height, Background = Brushes.Transparent, Child = surface };
        canvas.Resources.MergedDictionaries.Add(window.Resources);
        System.Windows.Documents.TextElement.SetFontFamily(canvas, window.FontFamily);
        try
        {
            canvas.Measure(new Size(window.Width, window.Height)); canvas.Arrange(new Rect(0, 0, window.Width, window.Height)); canvas.UpdateLayout(); FlushBindings(); canvas.UpdateLayout();
            var bitmap = new RenderTargetBitmap((int)window.Width, (int)window.Height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(canvas);
            var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
            DirectoryInfo? workspace = new(AppContext.BaseDirectory);
            while (workspace is not null && !File.Exists(Path.Combine(workspace.FullName, "Tuantuan.slnx"))) workspace = workspace.Parent;
            Assert.NotNull(workspace);
            string directory = Path.Combine(workspace.FullName, "artifacts", "desktop-folders-preview");
            Directory.CreateDirectory(directory);
            string output = Path.Combine(directory, filename);
            string pending = output + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try { using (FileStream stream = File.Create(pending)) encoder.Save(stream); File.Move(pending, output, overwrite: true); }
            finally { if (File.Exists(pending)) File.Delete(pending); }
        }
        finally { canvas.Child = null; window.Content = surface; }
    }

    private sealed class OffscreenFolderPage : IDisposable
    {
        private readonly FrameworkElement _surface;
        private readonly Border _canvas;
        internal DesktopFolderFilesWindow Window { get; }

        internal OffscreenFolderPage(DesktopFolderFilesWindow window)
        {
            Window = window;
            _surface = Assert.IsAssignableFrom<FrameworkElement>(window.Content);
            window.Content = null;
            _canvas = new Border { Child = _surface };
            _canvas.Resources.MergedDictionaries.Add(window.Resources);
            System.Windows.Documents.TextElement.SetFontFamily(_canvas, window.FontFamily);
            Layout();
        }

        internal void Layout()
        {
            for (int pass = 0; pass < 3; pass++)
            {
                _canvas.Measure(new Size(Window.Width, Window.Height));
                _canvas.Arrange(new Rect(0, 0, Window.Width, Window.Height));
                _canvas.UpdateLayout();
                var frame = new DispatcherFrame();
                Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () => frame.Continue = false);
                Dispatcher.PushFrame(frame);
            }
            Assert.False(Window.IsVisible);
            Assert.Equal(IntPtr.Zero, new WindowInteropHelper(Window).Handle);
        }

        public void Dispose()
        {
            Window.Close();
            _canvas.Child = null;
            Window.Content = _surface;
        }
    }

    private sealed class FolderPageContext : IDisposable
    {
        private readonly string _directory = Path.Combine(Path.GetTempPath(), "TuantuanFolderPageTests", Guid.NewGuid().ToString("N"));
        internal DataStore Store { get; private set; }
        internal FileAssistantService Service { get; private set; }
        internal FileCollectionTreeNode Root { get; }
        internal FileCollectionTreeNode Backpack { get; }
        internal FileCollectionTreeNode OtherBackpack { get; }
        internal FileCollectionTreeNode Protocol { get; }
        internal ManagedFile RootFile { get; }
        internal ManagedFile Target { get; }
        internal ManagedFile OtherBackpackFile { get; }

        internal FolderPageContext()
        {
            Store = new DataStore(Path.Combine(_directory, "state")); Store.Initialize();
            Service = new FileAssistantService(Store);
            string root = Path.Combine(_directory, "工作文档");
            string[] relativePaths = Enumerable.Range(1, 30).Select(index => $"设备协议/背包/{index:00}-设备接口.pdf")
                .Concat(["说明.txt", "设备协议/海康光电/相机协议.docx", "其他分组/背包/其他.txt"]).ToArray();
            foreach (string relative in relativePaths)
            {
                string path = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllText(path, "临时测试文件");
            }
            Service.IntakeAsync([root]).GetAwaiter().GetResult();
            FileCollectionTreeNode[] nodes = Flatten(Service.LoadCollectionTree()).ToArray();
            // 导入目录的 FullName 使用大写规范路径；选中节点后始终以其稳定 Key 打开页面。
            Root = nodes.Single(node => node.FullName == CanonicalFolderPath(root));
            Backpack = nodes.Single(node => node.FullName == CanonicalFolderPath(Path.Combine(root, "设备协议", "背包")));
            OtherBackpack = nodes.Single(node => node.FullName == CanonicalFolderPath(Path.Combine(root, "其他分组", "背包")));
            Protocol = nodes.Single(node => node.FullName == CanonicalFolderPath(Path.Combine(root, "设备协议")));
            IReadOnlyList<ManagedFile> files = Service.Catalog.LoadFiles(new FileQuery { Limit = 100 });
            RootFile = files.Single(file => file.Name == "说明.txt");
            Target = files.Single(file => file.Name == "01-设备接口.pdf");
            OtherBackpackFile = files.Single(file => file.Name == "其他.txt");
            Service.Catalog.SetNote(Target.Id, "隔离标签");
        }

        internal DesktopFolderFilesWindow CreateWindow(FileCollectionTreeNode node) => new(Service, node.Key, (_, _) => { });
        internal void RestartService()
        {
            Service.Dispose();
            Store = new DataStore(Path.Combine(_directory, "state"));
            Store.Initialize();
            Service = new FileAssistantService(Store);
        }
        private static string CanonicalFolderPath(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)).ToUpperInvariant();
        private static IEnumerable<FileCollectionTreeNode> Flatten(IEnumerable<FileCollectionTreeNode> nodes)
        {
            foreach (FileCollectionTreeNode node in nodes)
            {
                yield return node;
                foreach (FileCollectionTreeNode child in Flatten(node.Children)) yield return child;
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
