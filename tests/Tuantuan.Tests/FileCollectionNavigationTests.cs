using System.Collections;
using System.Diagnostics;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Tuantuan.Data;
using Tuantuan.Files;
using Tuantuan.Files.Views;
using Xunit;

namespace Tuantuan.Tests;

/// <summary>真实目录收纳后的层级导航行为；窗口只在隔离 STA 上离屏创建。</summary>
[Collection("Hidden WPF draft lifecycle")]
public sealed class FileCollectionNavigationTests(HiddenWpfHost host)
{
    [Fact]
    public void VirtualFolderSelection_DeduplicatesDescendants_AndKeepsSearchAndSelectAllWithinBranch()
    {
        using var context = new FolderTreeContext();
        FileCollectionTreeNode protocol = context.Node("设备协议");
        FileCollectionTreeNode indonesia = context.Node("印尼");
        ManagedFile cameraFile = context.File("相机参数.txt");
        context.Service.Catalog.SetCollection(cameraFile.Id, indonesia.Collection!.Id, true);
        host.Run(() =>
        {
            var window = new FilesWindow(context.Service);
            try
            {
                window.NavigateTo("collection:" + context.Node("印尼").Collection!.Id);
                ClickNavigation(window, "CollectionTreeSelect:" + protocol.Key);

                Assert.Null(protocol.Collection);
                Assert.Equal(protocol.Key, Field<string>(window, "_collectionNodeKey"));
                Assert.Equal(4, RowIds(window).Length);
                Assert.Equal(4, RowIds(window).Distinct().Count());
                Assert.Equal(4, Field<int>(window, "_resultCount"));
                Assert.DoesNotContain(context.File("工作目录说明.md").Id, RowIds(window));
                Assert.DoesNotContain(context.Unrelated.Id, RowIds(window));

                Field<TextBox>(window, "_search").Text = "相机";
                Invoke(window, "RefreshWorkspace");
                FileQuery query = Assert.IsType<FileQuery>(Invoke(window, "CreateQuery"));
                Assert.Equal(protocol.CollectionIds.Order(), query.CollectionIds.Order());
                Assert.Equal(2, context.Service.Catalog.CountFiles(query));
                Task selection = Assert.IsAssignableFrom<Task>(Invoke(window, "SelectAllResultsAsync"));
                PumpUntil(() => selection.IsCompleted);
                selection.GetAwaiter().GetResult();
                Assert.Equal(RowIds(window).Order(), Field<HashSet<string>>(window, "_checkedIdSet").Order());
                Assert.Equal(2, Field<HashSet<string>>(window, "_checkedIdSet").Count);

                window.NavigateTo("all");
                Field<TextBox>(window, "_search").Text = "";
                Invoke(window, "RefreshWorkspace");
                FileQuery allQuery = Assert.IsType<FileQuery>(Invoke(window, "CreateQuery"));
                Assert.Null(allQuery.CollectionId);
                Assert.Empty(allQuery.CollectionIds);
                Assert.Equal(6, RowIds(window).Length);
                Assert.Empty(Field<HashSet<string>>(window, "_checkedIdSet"));
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void CollapseAndRefresh_PreserveCurrentFileCheckedFilesAndNote_AndRealIdNavigationExpandsAncestors()
    {
        using var context = new FolderTreeContext();
        FileCollectionTreeNode root = context.Node("工作文档");
        FileCollectionTreeNode protocol = context.Node("设备协议");
        FileCollectionTreeNode indonesia = context.Node("印尼");
        host.Run(() =>
        {
            var window = new FilesWindow(context.Service);
            try
            {
                window.NavigateTo("collection:" + indonesia.Collection!.Id);
                string currentId = Field<string>(window, "_currentId");
                object row = Field<IEnumerable>(window, "_rowList").Cast<object>().First();
                row.GetType().GetProperty("IsChecked")!.SetValue(row, true);
                string[] checkedIds = Field<HashSet<string>>(window, "_checkedIdSet").ToArray();
                Field<TextBox>(window, "_noteEditor").Text = "折叠目录时保留正在编辑的备注";

                ClickNavigation(window, "CollectionTreeToggle:" + protocol.Key);
                Assert.Contains(protocol.Key, Field<HashSet<string>>(window, "_collapsedCollectionNodeKeySet"));
                Assert.DoesNotContain(NavigationButtons(window), button => Equals(button.Tag, "CollectionTreeSelect:" + indonesia.Key));
                Assert.Equal(currentId, Field<string>(window, "_currentId"));
                Assert.Equal(checkedIds.Order(), Field<HashSet<string>>(window, "_checkedIdSet").Order());
                Assert.Equal("折叠目录时保留正在编辑的备注", Field<TextBox>(window, "_noteEditor").Text);

                Invoke(window, "RefreshWorkspace");
                Assert.Contains(protocol.Key, Field<HashSet<string>>(window, "_collapsedCollectionNodeKeySet"));
                Assert.DoesNotContain(NavigationButtons(window), button => Equals(button.Tag, "CollectionTreeSelect:" + indonesia.Key));
                Assert.Equal(currentId, Field<string>(window, "_currentId"));
                Assert.Equal(checkedIds.Order(), Field<HashSet<string>>(window, "_checkedIdSet").Order());
                Assert.Equal("折叠目录时保留正在编辑的备注", context.Service.Catalog.FindFile(currentId)!.Note);

                ClickNavigation(window, "CollectionTreeToggle:" + root.Key);
                Assert.Contains(root.Key, Field<HashSet<string>>(window, "_collapsedCollectionNodeKeySet"));
                window.NavigateTo("collection:" + indonesia.Collection.Id);
                Assert.DoesNotContain(root.Key, Field<HashSet<string>>(window, "_collapsedCollectionNodeKeySet"));
                Assert.DoesNotContain(protocol.Key, Field<HashSet<string>>(window, "_collapsedCollectionNodeKeySet"));
                Assert.Contains(NavigationButtons(window), button => Equals(button.Tag, "CollectionTreeSelect:" + indonesia.Key));
                Assert.Equal(indonesia.Key, Field<string>(window, "_collectionNodeKey"));
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void ReopenAndRestart_RestoreCollapsedRootAndVirtualFolder()
    {
        using var context = new FolderTreeContext();
        FileCollectionTreeNode root = context.Node("工作文档");
        FileCollectionTreeNode protocol = context.Node("设备协议");
        FileCollectionTreeNode indonesia = context.Node("印尼");
        Assert.Null(protocol.Collection);
        host.Run(() =>
        {
            var window = new FilesWindow(context.Service);
            try
            {
                ClickNavigation(window, "CollectionTreeToggle:" + protocol.Key);
                ClickNavigation(window, "CollectionTreeToggle:" + root.Key);
            }
            finally { window.Close(); }

            var reopenedWindow = new FilesWindow(context.Service);
            try
            {
                AssertBranchVisible(reopenedWindow, root);
                AssertBranchHidden(reopenedWindow, protocol);
                AssertBranchHidden(reopenedWindow, indonesia);
            }
            finally { reopenedWindow.Close(); }
        });

        context.RestartService();
        host.Run(() =>
        {
            var window = new FilesWindow(context.Service);
            try
            {
                AssertBranchVisible(window, root);
                AssertBranchHidden(window, protocol);
                ClickNavigation(window, "CollectionTreeToggle:" + root.Key);
                AssertBranchVisible(window, protocol);
                AssertBranchHidden(window, indonesia);
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void ExpandAndRestart_PersistsExpandedParentWithoutResettingCollapsedChild()
    {
        using var context = new FolderTreeContext();
        FileCollectionTreeNode root = context.Node("工作文档");
        FileCollectionTreeNode protocol = context.Node("设备协议");
        FileCollectionTreeNode indonesia = context.Node("印尼");
        host.Run(() =>
        {
            var window = new FilesWindow(context.Service);
            try
            {
                ClickNavigation(window, "CollectionTreeToggle:" + protocol.Key);
                ClickNavigation(window, "CollectionTreeToggle:" + root.Key);
                ClickNavigation(window, "CollectionTreeToggle:" + root.Key);
                AssertBranchVisible(window, protocol);
                AssertBranchHidden(window, indonesia);
            }
            finally { window.Close(); }
        });

        context.RestartService();
        host.Run(() =>
        {
            var window = new FilesWindow(context.Service);
            try
            {
                AssertBranchVisible(window, protocol);
                AssertBranchHidden(window, indonesia);
                ClickNavigation(window, "CollectionTreeToggle:" + protocol.Key);
                AssertBranchVisible(window, indonesia);
            }
            finally { window.Close(); }
        });

        context.RestartService();
        host.Run(() =>
        {
            var window = new FilesWindow(context.Service);
            try
            {
                AssertBranchVisible(window, protocol);
                AssertBranchVisible(window, indonesia);
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void NavigateToCollection_PersistsRevealedAncestorsAndKeepsOtherBranchCollapsed()
    {
        using var context = new FolderTreeContext();
        FileCollectionTreeNode root = context.Node("工作文档");
        FileCollectionTreeNode protocol = context.Node("设备协议");
        FileCollectionTreeNode indonesia = context.Node("印尼");
        FileCollectionTreeNode hikvision = context.Node("海康");
        FileCollectionTreeNode camera = context.Node("相机");
        host.Run(() =>
        {
            var window = new FilesWindow(context.Service);
            try
            {
                ClickNavigation(window, "CollectionTreeToggle:" + hikvision.Key);
                ClickNavigation(window, "CollectionTreeToggle:" + protocol.Key);
                ClickNavigation(window, "CollectionTreeToggle:" + root.Key);
                window.NavigateTo("collection:" + indonesia.Collection!.Id);
                AssertBranchVisible(window, indonesia);
                AssertBranchVisible(window, hikvision);
                AssertBranchHidden(window, camera);
            }
            finally { window.Close(); }
        });

        context.RestartService();
        host.Run(() =>
        {
            var window = new FilesWindow(context.Service);
            try
            {
                AssertBranchVisible(window, protocol);
                AssertBranchVisible(window, indonesia);
                AssertBranchVisible(window, hikvision);
                AssertBranchHidden(window, camera);
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void OpenWithoutSavedState_ExpandsAllBranchesAndRefreshDoesNotCreatePreference()
    {
        using var context = new FolderTreeContext();
        const string settingKey = "files.collection-tree.collapsed.v1";
        Assert.Null(context.Service.Store.GetSetting<string[]?>(settingKey, null));
        host.Run(() =>
        {
            var window = new FilesWindow(context.Service);
            try
            {
                foreach (FileCollectionTreeNode node in Flatten(context.Service.LoadCollectionTree()))
                    AssertBranchVisible(window, node);
                Invoke(window, "RefreshWorkspace");
                foreach (FileCollectionTreeNode node in Flatten(context.Service.LoadCollectionTree()))
                    AssertBranchVisible(window, node);
                Assert.Null(context.Service.Store.GetSetting<string[]?>(settingKey, null));
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void LeafCollection_ExpandCollapseAndRestart_RestoresVisibleFiles()
    {
        using var context = new FolderTreeContext();
        FileCollectionTreeNode indonesia = context.Node("印尼");
        string[] fileIds = context.Service.Catalog.LoadFiles(new FileQuery { CollectionId = indonesia.Collection!.Id }).Select(file => file.Id).ToArray();
        host.Run(() =>
        {
            var window = new FilesWindow(context.Service);
            try
            {
                Assert.Empty(indonesia.Children);
                Assert.Single(NavigationButtons(window), button => Equals(button.Tag, "CollectionTreeToggle:" + indonesia.Key));
                Assert.Empty(CollectionFileButtons(window, indonesia));
                ClickNavigation(window, "CollectionTreeToggle:" + indonesia.Key);
                Assert.Equal(fileIds.Order(), CollectionFileIds(window, indonesia).Order());
            }
            finally { window.Close(); }
        });

        context.RestartService();
        host.Run(() =>
        {
            var window = new FilesWindow(context.Service);
            try
            {
                Assert.Equal(fileIds.Order(), CollectionFileIds(window, indonesia).Order());
                ClickNavigation(window, "CollectionTreeToggle:" + indonesia.Key);
                Assert.Empty(CollectionFileButtons(window, indonesia));
            }
            finally { window.Close(); }
        });

        context.RestartService();
        host.Run(() =>
        {
            var window = new FilesWindow(context.Service);
            try
            {
                Assert.Empty(CollectionFileButtons(window, indonesia));
                window.NavigateTo(indonesia.Key);
                Assert.Equal(fileIds.Order(), CollectionFileIds(window, indonesia).Order());
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void ExpandedParent_ShowsDirectMembersWithoutRepeatingDescendantFiles()
    {
        using var context = new FolderTreeContext();
        FileCollectionTreeNode root = context.Node("工作文档");
        FileCollectionTreeNode protocol = context.Node("设备协议");
        FileCollectionTreeNode hikvision = context.Node("海康");
        ManagedFile rootFile = context.File("工作目录说明.md");
        host.Run(() =>
        {
            var window = new FilesWindow(context.Service);
            try
            {
                Assert.Equal(rootFile.Id, Assert.Single(CollectionFileIds(window, root)));
                Assert.Null(protocol.Collection);
                Assert.Null(hikvision.Collection);
                Assert.Empty(CollectionFileButtons(window, protocol));
                Assert.Empty(CollectionFileButtons(window, hikvision));
                foreach (FileCollectionTreeNode leaf in Flatten(context.Service.LoadCollectionTree()).Where(node => node.Children.Count == 0))
                    ClickNavigation(window, "CollectionTreeToggle:" + leaf.Key);

                string[] visibleFileIds = Flatten(context.Service.LoadCollectionTree()).SelectMany(node => CollectionFileIds(window, node)).ToArray();
                Assert.Equal(5, visibleFileIds.Length);
                Assert.Equal(5, visibleFileIds.Distinct().Count());
                Assert.DoesNotContain(context.Unrelated.Id, visibleFileIds);
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void ExpandedCollection_RefreshAndCollapse_PreserveButtonsAndRemoveForgottenFiles()
    {
        using var context = new FolderTreeContext();
        FileCollectionTreeNode indonesia = context.Node("印尼");
        FileCollectionTreeNode root = context.Node("工作文档");
        FileCollection empty = context.Service.Catalog.CreateCollection("空集合");
        FileCollectionTreeNode emptyNode = context.Node(empty.Name);
        ManagedFile[] leafFiles = context.Service.Catalog.LoadFiles(new FileQuery { CollectionId = indonesia.Collection!.Id }).ToArray();
        host.Run(() =>
        {
            var window = new FilesWindow(context.Service);
            try
            {
                ClickNavigation(window, "CollectionTreeToggle:" + indonesia.Key);
                Button rootButton = Assert.Single(NavigationButtons(window), button => Equals(button.Tag, "CollectionTreeSelect:" + root.Key));
                Button leafButton = Assert.Single(NavigationButtons(window), button => Equals(button.Tag, "CollectionTreeSelect:" + indonesia.Key));
                Button fileButton = Assert.Single(CollectionFileButtons(window, indonesia), button => Equals(button.Tag, FileButtonTag(indonesia, leafFiles[0].Id)));
                Assert.DoesNotContain(NavigationButtons(window), button => Equals(button.Tag, "CollectionTreeToggle:" + emptyNode.Key));

                context.Service.Catalog.SetStarred(leafFiles[0].Id, true);
                Invoke(window, "RefreshWorkspace");
                Assert.Same(fileButton, Assert.Single(CollectionFileButtons(window, indonesia), button => Equals(button.Tag, fileButton.Tag)));
                string renamedPath = Path.Combine(Path.GetDirectoryName(leafFiles[0].Path)!, "已改名-接口资料.txt");
                File.Move(leafFiles[0].Path, renamedPath);
                context.Service.Catalog.UpdateFileLocation(leafFiles[0].Id, renamedPath);
                Invoke(window, "RefreshWorkspace");
                Assert.Same(fileButton, Assert.Single(CollectionFileButtons(window, indonesia), button => Equals(button.Tag, fileButton.Tag)));
                Assert.Contains(LogicalDescendants(fileButton).OfType<TextBlock>(), label => label.Text == "已改名-接口资料.txt");
                Assert.Equal(renamedPath, fileButton.ToolTip);
                ClickNavigation(window, "CollectionTreeToggle:" + indonesia.Key);
                Assert.Empty(CollectionFileButtons(window, indonesia));
                ClickNavigation(window, "CollectionTreeToggle:" + indonesia.Key);
                Assert.Same(fileButton, Assert.Single(CollectionFileButtons(window, indonesia), button => Equals(button.Tag, fileButton.Tag)));

                foreach (ManagedFile file in leafFiles) context.Service.Catalog.ForgetFile(file.Id);
                Invoke(window, "RefreshWorkspace");
                Assert.Empty(CollectionFileButtons(window, indonesia));
                Assert.DoesNotContain(NavigationButtons(window), button => Equals(button.Tag, "CollectionTreeToggle:" + indonesia.Key));
                Assert.Same(rootButton, Assert.Single(NavigationButtons(window), button => Equals(button.Tag, rootButton.Tag)));
                Assert.Same(leafButton, Assert.Single(NavigationButtons(window), button => Equals(button.Tag, leafButton.Tag)));
                Assert.All(leafFiles, file => Assert.True(File.Exists(context.Service.Catalog.FindFile(file.Id)!.Path)));
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void CollectionFileMenu_ReusesSharedActions_AndTargetsTheClickedFileWithoutChangingSelection()
    {
        using var context = new FolderTreeContext();
        FileCollectionTreeNode indonesia = context.Node("印尼");
        ManagedFile targetFile = context.File("雷达接口协议.txt");
        host.Run(() =>
        {
            var window = new FilesWindow(context.Service);
            try
            {
                window.NavigateTo("all");
                Assert.True(Assert.IsType<bool>(Invoke(window, "SelectCurrent", context.Unrelated.Id)));
                Invoke(window, "SetFileSelectionMode", true);
                object checkedRow = Field<IEnumerable>(window, "_rowList").Cast<object>()
                    .Single(row => (string)row.GetType().GetProperty("Id")!.GetValue(row)! == context.Unrelated.Id);
                checkedRow.GetType().GetProperty("IsChecked")!.SetValue(checkedRow, true);
                ClickNavigation(window, "CollectionTreeToggle:" + indonesia.Key);

                Button fileButton = Assert.Single(CollectionFileButtons(window, indonesia), button => Equals(button.Tag, FileButtonTag(indonesia, targetFile.Id)));
                var fileView = Assert.IsType<CollectionFileView>(LogicalTreeHelper.GetParent(fileButton));
                Assert.IsType<ContextMenu>(fileButton.ContextMenu);
                Assert.True(Assert.IsType<bool>(Invoke(window, "PrepareCollectionFileMenu", fileView, targetFile.Id)));
                var menu = Assert.IsType<FileContextMenu>(fileButton.ContextMenu);
                menu.PlacementTarget = fileButton;
                LayoutMenu(menu);
                Assert.Same(fileView.DataContext, menu.DataContext);
                Assert.False(menu.ShowSelectionActions);
                string[] actionArray = ["open", "reveal", "copy-path", "star", "move", "rename", "forget"];
                Assert.Equal(actionArray, menu.Items.OfType<MenuItem>().Where(item => item.Visibility == Visibility.Visible).Select(item => item.Tag));

                var workbenchMenu = Assert.IsType<FileContextMenu>(Field<DataGrid>(window, "_fileGrid").ContextMenu);
                workbenchMenu.DataContext = menu.DataContext;
                LayoutMenu(workbenchMenu);
                foreach (string action in actionArray)
                {
                    MenuItem menuItem = menu.Items.OfType<MenuItem>().Single(item => Equals(item.Tag, action));
                    MenuItem referenceItem = workbenchMenu.Items.OfType<MenuItem>().Single(item => Equals(item.Tag, action));
                    Assert.NotNull(menuItem.Command);
                    Assert.Same(referenceItem.Command, menuItem.Command);
                    Assert.Equal(referenceItem.Header, menuItem.Header);
                }
                Assert.Same(menu.FindResource("Files.FileMenu"), menu.Style);
                Assert.Same(menu.FindResource("Files.FileMenuItem"), menu.ItemContainerStyle);

                MenuItem starItem = menu.Items.OfType<MenuItem>().Single(item => Equals(item.Tag, "star"));
                Assert.Equal("加入星标收藏", starItem.Header);
                context.Service.Catalog.SetStarred(targetFile.Id, true);
                ManagedFile cachedFile = Assert.IsType<ManagedFile>(fileView.DataContext.GetType().GetProperty("File")!.GetValue(fileView.DataContext));
                Assert.False(cachedFile.Starred);
                starItem.Command!.Execute(null);
                Assert.False(context.Service.Catalog.FindFile(targetFile.Id)!.Starred);

                context.Service.Catalog.SetStarred(targetFile.Id, true);
                Assert.True(Assert.IsType<bool>(Invoke(window, "PrepareCollectionFileMenu", fileView, targetFile.Id)));
                LayoutMenu(menu);
                Assert.Equal("取消星标收藏", starItem.Header);
                starItem.Command!.Execute(null);
                Assert.False(context.Service.Catalog.FindFile(targetFile.Id)!.Starred);
                Assert.False(context.Service.Catalog.FindFile(context.Unrelated.Id)!.Starred);
                Assert.Equal(context.Unrelated.Id, Field<string>(window, "_currentId"));
                Assert.True(Field<bool>(window, "_isSelectingFiles"));
                Assert.Equal(context.Unrelated.Id, Assert.Single(Field<HashSet<string>>(window, "_checkedIdSet")));
                Assert.Null(context.Service.Catalog.FindFile(targetFile.Id)!.LastOpenedUtc);
                Assert.False(menu.IsOpen);
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window).Handle);
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void CollectionFileMenu_RemovedIdentityRejectsOpeningAndCachedCommandsWithoutOpeningDialogs()
    {
        using var context = new FolderTreeContext();
        FileCollectionTreeNode indonesia = context.Node("印尼");
        ManagedFile targetFile = context.File("雷达接口协议.txt");
        host.Run(() =>
        {
            var window = new FilesWindow(context.Service);
            try
            {
                ClickNavigation(window, "CollectionTreeToggle:" + indonesia.Key);
                Button fileButton = Assert.Single(CollectionFileButtons(window, indonesia), button => Equals(button.Tag, FileButtonTag(indonesia, targetFile.Id)));
                var fileView = Assert.IsType<CollectionFileView>(LogicalTreeHelper.GetParent(fileButton));
                Assert.True(Assert.IsType<bool>(Invoke(window, "PrepareCollectionFileMenu", fileView, targetFile.Id)));
                var menu = Assert.IsType<FileContextMenu>(fileButton.ContextMenu);
                menu.PlacementTarget = fileButton;
                LayoutMenu(menu);
                ICommand[] cachedCommandArray = menu.Items.OfType<MenuItem>()
                    .Where(item => item.Tag is "star" or "move" or "rename" or "forget")
                    .Select(item => Assert.IsAssignableFrom<ICommand>(item.Command)).ToArray();
                Assert.Equal(4, cachedCommandArray.Length);
                context.Service.Catalog.ForgetFile(targetFile.Id);
                bool originalStarred = context.Service.Catalog.FindFile(targetFile.Id)!.Starred;
                int originalTaskCount = context.Service.Tasks.Count;
                var receiptList = new List<FileReceipt>();
                context.Service.Receipt += receiptList.Add;
                try
                {
                    Assert.False(Assert.IsType<bool>(Invoke(window, "PrepareCollectionFileMenu", fileView, targetFile.Id)));
                    foreach (ICommand command in cachedCommandArray) command.Execute(null);
                    Assert.Equal(5, receiptList.Count);
                    Assert.All(receiptList, receipt =>
                    {
                        Assert.True(receipt.IsError);
                        Assert.Contains("已移除收纳", receipt.Message);
                    });
                }
                finally { context.Service.Receipt -= receiptList.Add; }
                ManagedFile removedFile = context.Service.Catalog.FindFile(targetFile.Id)!;
                Assert.False(removedFile.IsManaged);
                Assert.Equal(originalStarred, removedFile.Starred);
                Assert.Equal(targetFile.Path, removedFile.Path);
                Assert.True(File.Exists(targetFile.Path));
                Assert.Equal(originalTaskCount, context.Service.Tasks.Count);
                Assert.False(menu.IsOpen);
                Assert.Empty(window.OwnedWindows.Cast<Window>());
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window).Handle);
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void CollectionFileMenu_FirstValidRequestCreatesMenuOnce_RemovedFileKeepsOnlyPlaceholder()
    {
        using var context = new FolderTreeContext();
        FileCollectionTreeNode indonesia = context.Node("印尼");
        ManagedFile targetFile = context.File("雷达接口协议.txt");
        ManagedFile removedFile = context.File("跟踪模块协议.pdf");
        host.Run(() =>
        {
            var window = new FilesWindow(context.Service);
            try
            {
                ClickNavigation(window, "CollectionTreeToggle:" + indonesia.Key);
                Button fileButton = Assert.Single(CollectionFileButtons(window, indonesia), button => Equals(button.Tag, FileButtonTag(indonesia, targetFile.Id)));
                Button removedButton = Assert.Single(CollectionFileButtons(window, indonesia), button => Equals(button.Tag, FileButtonTag(indonesia, removedFile.Id)));
                var fileView = Assert.IsType<CollectionFileView>(LogicalTreeHelper.GetParent(fileButton));
                var removedView = Assert.IsType<CollectionFileView>(LogicalTreeHelper.GetParent(removedButton));
                ContextMenu placeholder = Assert.IsType<ContextMenu>(fileButton.ContextMenu);
                ContextMenu removedPlaceholder = Assert.IsType<ContextMenu>(removedButton.ContextMenu);
                Assert.Single(placeholder.Items);
                Assert.Single(removedPlaceholder.Items);
                string? previousSelection = Field<string?>(window, "_currentId");

                Assert.True(Assert.IsType<bool>(Invoke(window, "PrepareCollectionFileMenu", fileView, targetFile.Id)));
                var menu = Assert.IsType<FileContextMenu>(fileButton.ContextMenu);
                Assert.NotSame(placeholder, menu);
                Assert.Same(menu, fileView.EnsureFileMenu());
                Assert.True(Assert.IsType<bool>(Invoke(window, "PrepareCollectionFileMenu", fileView, targetFile.Id)));
                Assert.Same(menu, fileButton.ContextMenu);

                context.Service.Catalog.ForgetFile(removedFile.Id);
                Assert.False(Assert.IsType<bool>(Invoke(window, "PrepareCollectionFileMenu", removedView, removedFile.Id)));
                Assert.Same(removedPlaceholder, removedButton.ContextMenu);
                Assert.Equal(previousSelection, Field<string?>(window, "_currentId"));
                Assert.True(File.Exists(targetFile.Path));
                Assert.True(File.Exists(removedFile.Path));
                Assert.Null(context.Service.Catalog.FindFile(targetFile.Id)!.LastOpenedUtc);
                Assert.False(menu.IsOpen);
                Assert.False(removedPlaceholder.IsOpen);
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window).Handle);
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void CollectionFileView_LeftDoubleClickRequestsOpenOnce_AndConsumesTheSecondMouseDown()
    {
        host.Run(() =>
        {
            var view = new CollectionFileView();
            int openCount = 0;
            int locateCount = 0;
            view.OpenRequested += (_, _) => openCount++;
            view.SelectButton.Click += (_, _) => locateCount++;

            view.SelectButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(1, locateCount);
            Assert.Equal(0, openCount);

            var leftDoubleClick = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
                { RoutedEvent = Mouse.PreviewMouseDownEvent };
            typeof(MouseButtonEventArgs).GetProperty(nameof(MouseButtonEventArgs.ClickCount))!.SetValue(leftDoubleClick, 2);
            view.SelectButton.RaiseEvent(leftDoubleClick);
            Assert.True(leftDoubleClick.Handled);
            Assert.Equal(1, openCount);
            Assert.Equal(1, locateCount);

            var rightDoubleClick = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Right)
                { RoutedEvent = Mouse.PreviewMouseDownEvent };
            typeof(MouseButtonEventArgs).GetProperty(nameof(MouseButtonEventArgs.ClickCount))!.SetValue(rightDoubleClick, 2);
            view.SelectButton.RaiseEvent(rightDoubleClick);
            Assert.False(rightDoubleClick.Handled);
            Assert.Equal(1, openCount);
            Assert.Equal(1, locateCount);
        });
    }

    [Theory]
    [InlineData("classic")]
    [InlineData("light")]
    [InlineData("dark")]
    public void CollectionFileSelection_SwitchesHighlightAndKeepsThemeColors(string mode)
    {
        using var context = new FolderTreeContext();
        FileCollectionTreeNode indonesia = context.Node("印尼");
        ManagedFile firstFile = context.File("雷达接口协议.txt");
        ManagedFile secondFile = context.File("跟踪模块协议.pdf");
        host.Run(() =>
        {
            FileTheme.SetMode(context.Service.Store, mode);
            var window = new FilesWindow(context.Service);
            try
            {
                ClickNavigation(window, "CollectionTreeToggle:" + indonesia.Key);
                ClickNavigation(window, FileButtonTag(indonesia, firstFile.Id));
                Button firstButton = Assert.Single(CollectionFileButtons(window, indonesia), button => Equals(button.Tag, FileButtonTag(indonesia, firstFile.Id)));
                Button secondButton = Assert.Single(CollectionFileButtons(window, indonesia), button => Equals(button.Tag, FileButtonTag(indonesia, secondFile.Id)));
                AssertCollectionFileSelected(firstButton, true);
                AssertCollectionFileSelected(secondButton, false);

                ClickNavigation(window, FileButtonTag(indonesia, secondFile.Id));
                Assert.Equal(secondFile.Id, Field<string>(window, "_currentId"));
                AssertCollectionFileSelected(firstButton, false);
                AssertCollectionFileSelected(secondButton, true);
                Assert.Null(context.Service.Catalog.FindFile(firstFile.Id)!.LastOpenedUtc);
                Assert.Null(context.Service.Catalog.FindFile(secondFile.Id)!.LastOpenedUtc);
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window).Handle);
            }
            finally
            {
                window.Close();
                FileTheme.SetMode(context.Service.Store, "classic");
            }
        });
    }

    [Fact]
    public void FileListSelection_RevealsAncestorsAndPreservesScopeAndChecks_WhileRefreshKeepsManualCollapse()
    {
        using var context = new FolderTreeContext();
        FileCollectionTreeNode root = context.Node("工作文档");
        FileCollectionTreeNode protocol = context.Node("设备协议");
        FileCollectionTreeNode hikvision = context.Node("海康");
        FileCollectionTreeNode camera = context.Node("相机");
        ManagedFile checkedFile = context.File("雷达接口协议.txt");
        ManagedFile targetFile = context.File("相机参数.txt");
        host.Run(() =>
        {
            var window = new FilesWindow(context.Service);
            try
            {
                window.NavigateTo(protocol.Key);
                DataGrid grid = Field<DataGrid>(window, "_fileGrid");
                object checkedRow = FindFileRow(window, checkedFile.Id);
                object targetRow = FindFileRow(window, targetFile.Id);
                grid.SelectedItem = checkedRow;
                Invoke(window, "SetFileSelectionMode", true);
                checkedRow.GetType().GetProperty("IsChecked")!.SetValue(checkedRow, true);
                string[] originalRowIds = RowIds(window);
                ClickNavigation(window, "CollectionTreeToggle:" + root.Key);
                Assert.Empty(CollectionFileButtons(window, camera));

                grid.SelectedItem = targetRow;
                Assert.Equal(targetFile.Id, Field<string>(window, "_currentId"));
                Assert.Equal(protocol.Key, Field<string>(window, "_collectionNodeKey"));
                Assert.Equal("collection", Field<string>(window, "_view"));
                Assert.Equal(originalRowIds, RowIds(window));
                Assert.Equal(checkedFile.Id, Assert.Single(Field<HashSet<string>>(window, "_checkedIdSet")));
                Assert.True(Field<bool>(window, "_isSelectingFiles"));
                foreach (FileCollectionTreeNode node in new[] { root, protocol, hikvision, camera })
                    Assert.DoesNotContain(node.Key, Field<HashSet<string>>(window, "_collapsedCollectionNodeKeySet"));
                Button fileButton = Assert.Single(CollectionFileButtons(window, camera), button => Equals(button.Tag, FileButtonTag(camera, targetFile.Id)));
                AssertCollectionFileSelected(fileButton, true);

                ClickNavigation(window, "CollectionTreeToggle:" + protocol.Key);
                Invoke(window, "RefreshWorkspace");
                Assert.Contains(protocol.Key, Field<HashSet<string>>(window, "_collapsedCollectionNodeKeySet"));
                Assert.Empty(CollectionFileButtons(window, camera));
                Assert.Equal(targetFile.Id, Field<string>(window, "_currentId"));

                grid.Measure(new Size(900, 500));
                grid.Arrange(new Rect(0, 0, 900, 500));
                grid.UpdateLayout();
                var targetContainer = Assert.IsType<DataGridRow>(grid.ItemContainerGenerator.ContainerFromItem(targetRow));
                targetContainer.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
                    { RoutedEvent = Mouse.PreviewMouseDownEvent });
                Assert.DoesNotContain(protocol.Key, Field<HashSet<string>>(window, "_collapsedCollectionNodeKeySet"));
                Assert.Same(fileButton, Assert.Single(CollectionFileButtons(window, camera), button => Equals(button.Tag, FileButtonTag(camera, targetFile.Id))));
                AssertCollectionFileSelected(fileButton, true);
                Assert.Equal(checkedFile.Id, Assert.Single(Field<HashSet<string>>(window, "_checkedIdSet")));
                Assert.Null(context.Service.Catalog.FindFile(targetFile.Id)!.LastOpenedUtc);
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window).Handle);
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void QuickSearchLocate_UsesOneTemporarySidebarRow_AndPreservesPaginationAndPathFilter()
    {
        using var context = new FolderTreeContext();
        FileCollection collection = context.AddCollectionFiles("快搜定位资料", 260);
        FileCollectionTreeNode node = context.Node(collection.Name);
        IReadOnlyList<ManagedFile> orderedFiles = context.Service.Catalog.LoadFiles(new FileQuery
            { CollectionId = collection.Id, SortBy = "name", Descending = false, Limit = 260 });
        ManagedFile targetFile = orderedFiles[230];
        ManagedFile otherTargetFile = orderedFiles[220];
        host.Run(() =>
        {
            var window = new FilesWindow(context.Service);
            try
            {
                Assert.Empty(CollectionFileButtons(window, node));
                window.NavigateTo("all", targetFile.Id);

                Assert.Equal("all", Field<string>(window, "_view"));
                Assert.Null(Field<string?>(window, "_collectionNodeKey"));
                Assert.Equal(targetFile.Id, Assert.Single(RowIds(window)));
                Assert.Equal(targetFile.Path, Field<TextBox>(window, "_search").Text);
                Assert.Equal(targetFile.Id, Field<string>(window, "_currentId"));
                Assert.Equal(orderedFiles.Take(50).Select(file => file.Id).Append(targetFile.Id), CollectionFileIds(window, node));
                Assert.Equal(51, CollectionFileButtons(window, node).Count());
                Assert.DoesNotContain(node.Key, Field<HashSet<string>>(window, "_collapsedCollectionNodeKeySet"));
                Button fileButton = Assert.Single(CollectionFileButtons(window, node), button => Equals(button.Tag, FileButtonTag(node, targetFile.Id)));
                AssertCollectionFileSelected(fileButton, true);
                Assert.Single(NavigationButtons(window), button => Equals(button.Tag, "CollectionTreeMore:" + node.Key));

                window.NavigateTo("all", otherTargetFile.Id);
                Assert.Equal(orderedFiles.Take(50).Select(file => file.Id).Append(otherTargetFile.Id), CollectionFileIds(window, node));
                Assert.DoesNotContain(targetFile.Id, CollectionFileIds(window, node));
                AssertCollectionFileSelected(Assert.Single(CollectionFileButtons(window, node), button => Equals(button.Tag, FileButtonTag(node, otherTargetFile.Id))), true);

                window.NavigateTo("all", context.Unrelated.Id);
                Assert.Equal(orderedFiles.Take(50).Select(file => file.Id), CollectionFileIds(window, node));
                Assert.DoesNotContain(otherTargetFile.Id, CollectionFileIds(window, node));
                Assert.Equal(context.Unrelated.Id, Assert.Single(RowIds(window)));

                window.NavigateTo("all", targetFile.Id);
                Button locatedButton = Assert.Single(CollectionFileButtons(window, node), button => Equals(button.Tag, FileButtonTag(node, targetFile.Id)));
                foreach (int loadedCount in new[] { 100, 150, 200, 250, 260 })
                {
                    ClickNavigation(window, "CollectionTreeMore:" + node.Key);
                    string[] expectedIdArray = orderedFiles.Take(loadedCount).Select(file => file.Id).Append(targetFile.Id).Distinct().ToArray();
                    string[] actualIdArray = CollectionFileIds(window, node);
                    Assert.Equal(expectedIdArray, actualIdArray);
                    Assert.Equal(actualIdArray.Length, actualIdArray.Distinct().Count());
                    Assert.Same(locatedButton, Assert.Single(CollectionFileButtons(window, node), button => Equals(button.Tag, FileButtonTag(node, targetFile.Id))));
                    AssertCollectionFileSelected(locatedButton, true);
                }
                Assert.DoesNotContain(NavigationButtons(window), button => Equals(button.Tag, "CollectionTreeMore:" + node.Key));
                Assert.Equal(targetFile.Id, Assert.Single(RowIds(window)));
                Assert.Equal(targetFile.Path, Field<TextBox>(window, "_search").Text);
                Assert.Null(context.Service.Catalog.FindFile(targetFile.Id)!.LastOpenedUtc);
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window).Handle);
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void TemporarySidebarFile_RefreshRemovesLostCollectionMembershipAndForgottenIdentity()
    {
        using var context = new FolderTreeContext();
        FileCollection collection = context.AddCollectionFiles("定位状态变更资料", 80);
        FileCollectionTreeNode node = context.Node(collection.Name);
        IReadOnlyList<ManagedFile> orderedFiles = context.Service.Catalog.LoadFiles(new FileQuery
            { CollectionId = collection.Id, SortBy = "name", Descending = false, Limit = 80 });
        ManagedFile targetFile = orderedFiles[70];
        string[] prefixIdArray = orderedFiles.Take(50).Select(file => file.Id).ToArray();
        host.Run(() =>
        {
            var window = new FilesWindow(context.Service);
            try
            {
                window.NavigateTo("all", targetFile.Id);
                Assert.Equal(prefixIdArray.Append(targetFile.Id), CollectionFileIds(window, node));

                context.Service.Catalog.SetCollection(targetFile.Id, collection.Id, false);
                Invoke(window, "RefreshWorkspace");
                Assert.Equal(targetFile.Id, Field<string>(window, "_currentId"));
                Assert.Equal(prefixIdArray, CollectionFileIds(window, node));
                Assert.DoesNotContain(targetFile.Id, CollectionFileIds(window, node));

                context.Service.Catalog.SetCollection(targetFile.Id, collection.Id, true);
                window.NavigateTo("all", targetFile.Id);
                Assert.Equal(prefixIdArray.Append(targetFile.Id), CollectionFileIds(window, node));
                context.Service.Catalog.ForgetFile(targetFile.Id);
                Invoke(window, "RefreshWorkspace");
                Assert.Equal(prefixIdArray, CollectionFileIds(window, node));
                Assert.DoesNotContain(targetFile.Id, CollectionFileIds(window, node));
                Assert.Null(Field<string?>(window, "_currentId"));
                Assert.Empty(RowIds(window));
                Assert.True(File.Exists(targetFile.Path));
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window).Handle);
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void FileSelection_MultipleMembershipsPreferCurrentBranch_AndSkipDuplicateAncestorMembership()
    {
        using var context = new FolderTreeContext();
        FileCollectionTreeNode root = context.Node("工作文档");
        FileCollectionTreeNode indonesia = context.Node("印尼");
        FileCollectionTreeNode hikvision = context.Node("海康");
        FileCollectionTreeNode camera = context.Node("相机");
        ManagedFile targetFile = context.File("相机参数.txt");
        context.Service.Catalog.SetCollection(targetFile.Id, indonesia.Collection!.Id, true);
        host.Run(() =>
        {
            var window = new FilesWindow(context.Service);
            try
            {
                window.NavigateTo(indonesia.Key);
                Field<DataGrid>(window, "_fileGrid").SelectedItem = FindFileRow(window, context.File("雷达接口协议.txt").Id);
                Field<DataGrid>(window, "_fileGrid").SelectedItem = FindFileRow(window, targetFile.Id);
                Assert.Equal(indonesia.Key, Field<string>(window, "_revealedFileCollectionNodeKey"));
                Assert.Contains(camera.Key, Field<HashSet<string>>(window, "_collapsedCollectionNodeKeySet"));
                Assert.DoesNotContain(targetFile.Id, CollectionFileIds(window, root));
                AssertCollectionFileSelected(Assert.Single(CollectionFileButtons(window, indonesia), button => Equals(button.Tag, FileButtonTag(indonesia, targetFile.Id))), true);

                window.NavigateTo(hikvision.Key);
                Field<DataGrid>(window, "_fileGrid").SelectedItem = FindFileRow(window, context.File("相机接口.pdf").Id);
                Field<DataGrid>(window, "_fileGrid").SelectedItem = FindFileRow(window, targetFile.Id);
                Assert.Equal(camera.Key, Field<string>(window, "_revealedFileCollectionNodeKey"));
                Assert.Equal(hikvision.Key, Field<string>(window, "_collectionNodeKey"));
                Assert.DoesNotContain(targetFile.Id, CollectionFileIds(window, root));
                AssertCollectionFileSelected(Assert.Single(CollectionFileButtons(window, camera), button => Equals(button.Tag, FileButtonTag(camera, targetFile.Id))), true);

                window.NavigateTo(indonesia.Key);
                ClickNavigation(window, "CollectionTreeToggle:" + indonesia.Key);
                window.NavigateTo("all", targetFile.Id);
                Assert.Equal(indonesia.Key, Field<string>(window, "_revealedFileCollectionNodeKey"));
                AssertCollectionFileSelected(Assert.Single(CollectionFileButtons(window, indonesia), button => Equals(button.Tag, FileButtonTag(indonesia, targetFile.Id))), true);
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window).Handle);
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void LargeCollection_LoadsFiftyAtATime_AndFileClickLocatesItsWorkbenchPage()
    {
        using var context = new FolderTreeContext();
        FileCollection collection = context.AddCollectionFiles("批量资料", 260);
        FileCollectionTreeNode node = context.Node(collection.Name);
        ManagedFile targetFile = Assert.Single(context.Service.Catalog.LoadFiles(new FileQuery { CollectionId = collection.Id, Offset = 230, Limit = 1 }));
        host.Run(() =>
        {
            var window = new FilesWindow(context.Service);
            try
            {
                Assert.Empty(CollectionFileButtons(window, node));
                ClickNavigation(window, "CollectionTreeToggle:" + node.Key);
                Assert.Equal(50, CollectionFileButtons(window, node).Count());
                ClickNavigation(window, "CollectionTreeMore:" + node.Key);
                Assert.Equal(100, CollectionFileButtons(window, node).Count());
                for (int batch = 0; batch < 4; batch++) ClickNavigation(window, "CollectionTreeMore:" + node.Key);
                Assert.Equal(260, CollectionFileButtons(window, node).Count());
                Assert.DoesNotContain(NavigationButtons(window), button => Equals(button.Tag, "CollectionTreeMore:" + node.Key));

                Field<TextBox>(window, "_search").Text = "没有匹配的文件";
                Invoke(window, "RefreshWorkspace");
                Assert.Empty(RowIds(window));
                ClickNavigation(window, FileButtonTag(node, targetFile.Id));

                Assert.Equal(node.Key, Field<string>(window, "_collectionNodeKey"));
                Assert.Equal(targetFile.Id, Field<string>(window, "_currentId"));
                Assert.Equal(1, Field<int>(window, "_page"));
                Assert.Equal(260, Field<int>(window, "_resultCount"));
                Assert.Equal(60, RowIds(window).Length);
                Assert.Contains(targetFile.Id, RowIds(window));
                Assert.Equal("", Field<TextBox>(window, "_search").Text);
                Assert.Null(context.Service.Catalog.FindFile(targetFile.Id)!.LastOpenedUtc);
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window).Handle);
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void DeletedLastDescendant_LeavesNoStaleBranchScopeOrCheckedFiles()
    {
        using var context = new FolderTreeContext();
        FileCollectionTreeNode hikvision = context.Node("海康");
        FileCollectionTreeNode camera = context.Node("相机");
        host.Run(() =>
        {
            var window = new FilesWindow(context.Service);
            try
            {
                window.NavigateTo(hikvision.Key);
                Assert.Equal(2, RowIds(window).Length);
                Invoke(window, "SelectCurrentPage");
                Assert.Equal(2, Field<HashSet<string>>(window, "_checkedIdSet").Count);

                context.Service.Catalog.DeleteCollection(camera.Collection!.Id);
                Invoke(window, "RefreshWorkspace");

                Assert.Equal("all", Field<string>(window, "_view"));
                Assert.Null(Field<string?>(window, "_collectionNodeKey"));
                Assert.Null(Field<FileCollectionTreeNode?>(window, "_selectedCollectionNode"));
                Assert.Empty(Field<HashSet<string>>(window, "_checkedIdSet"));
                FileQuery query = Assert.IsType<FileQuery>(Invoke(window, "CreateQuery"));
                Assert.Null(query.CollectionId);
                Assert.Empty(query.CollectionIds);
                Assert.Equal(6, RowIds(window).Length);
                Assert.All(context.Service.Catalog.LoadFiles(), file => Assert.True(File.Exists(file.Path)));
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void NativeSidebar_ShowsOnlyEachFolderName_AndRendersExpandedHierarchy()
    {
        using var context = new FolderTreeContext();
        host.Run(() =>
        {
            var window = new FilesWindow(context.Service);
            try
            {
                FileCollectionTreeNode camera = context.Node("相机");
                window.NavigateTo("collection:" + camera.Collection!.Id);
                foreach (FileCollectionTreeNode node in Flatten(context.Service.LoadCollectionTree()))
                {
                    if (Field<HashSet<string>>(window, "_collapsedCollectionNodeKeySet").Contains(node.Key))
                        ClickNavigation(window, "CollectionTreeToggle:" + node.Key);
                }
                foreach (FileCollectionTreeNode node in Flatten(context.Service.LoadCollectionTree()))
                {
                    Button button = Assert.Single(NavigationButtons(window), button => Equals(button.Tag, "CollectionTreeSelect:" + node.Key));
                    string[] visibleLabels = LogicalDescendants(button).OfType<TextBlock>().Select(label => label.Text).ToArray();
                    Assert.Contains(node.Name, visibleLabels);
                    Assert.DoesNotContain(node.FullName, visibleLabels);
                    if (node.Collection?.Name.Contains(" / ", StringComparison.Ordinal) == true)
                        Assert.DoesNotContain(node.Collection.Name, visibleLabels);
                }
                PumpUntil(() => context.Service.Tasks.All(task => task.IsFinished));
                Invoke(window, "RefreshWorkspace");
                PumpUntil(() => context.Service.Tasks.All(task => task.IsFinished));
                string path = Path.Combine(RepositoryRoot(), "artifacts", "file-assistant-wpf", "visuals", "collection-tree.png");
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                RenderOffscreen(window, path);
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window).Handle);
            }
            finally { window.Close(); }
        });
    }

    private static IEnumerable<FileCollectionTreeNode> Flatten(IEnumerable<FileCollectionTreeNode> nodes)
    {
        foreach (FileCollectionTreeNode node in nodes)
        {
            yield return node;
            foreach (FileCollectionTreeNode descendant in Flatten(node.Children)) yield return descendant;
        }
    }

    private static IEnumerable<Button> NavigationButtons(FilesWindow window) => LogicalDescendants(Field<StackPanel>(window, "_navigation"))
        .OfType<Button>().Where(IsInExpandedBranch);

    private static IEnumerable<Button> CollectionFileButtons(FilesWindow window, FileCollectionTreeNode node) => NavigationButtons(window)
        .Where(button => button.Tag is string tag && tag.StartsWith("CollectionTreeFile:" + node.Key + ":", StringComparison.Ordinal));

    private static string[] CollectionFileIds(FilesWindow window, FileCollectionTreeNode node) => CollectionFileButtons(window, node)
        .Select(button => ((string)button.Tag)[("CollectionTreeFile:" + node.Key + ":").Length..]).ToArray();

    private static string FileButtonTag(FileCollectionTreeNode node, string fileId) => "CollectionTreeFile:" + node.Key + ":" + fileId;

    private static bool IsInExpandedBranch(Button button)
    {
        // 未 Show 的离屏窗口 IsVisible 总是 false；只检查导航祖先是否被实际折叠。
        for (DependencyObject? current = button; current is not null; current = LogicalTreeHelper.GetParent(current))
        {
            if (current is Window) break;
            if (current is UIElement element && element.Visibility != Visibility.Visible) return false;
        }
        return true;
    }

    private static void ClickNavigation(FilesWindow window, string tag)
    {
        Button button = Assert.Single(NavigationButtons(window), button => Equals(button.Tag, tag));
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    private static void AssertBranchVisible(FilesWindow window, FileCollectionTreeNode node) =>
        Assert.Single(NavigationButtons(window), button => Equals(button.Tag, "CollectionTreeSelect:" + node.Key));

    private static void AssertBranchHidden(FilesWindow window, FileCollectionTreeNode node) =>
        Assert.DoesNotContain(NavigationButtons(window), button => Equals(button.Tag, "CollectionTreeSelect:" + node.Key));

    private static string[] RowIds(FilesWindow window) => Field<IEnumerable>(window, "_rowList").Cast<object>()
        .Select(row => (string)row.GetType().GetProperty("Id")!.GetValue(row)!).ToArray();

    private static object FindFileRow(FilesWindow window, string fileId) => Field<IEnumerable>(window, "_rowList").Cast<object>()
        .Single(row => (string)row.GetType().GetProperty("Id")!.GetValue(row)! == fileId);

    private static void AssertCollectionFileSelected(Button button, bool selected)
    {
        button.Measure(new Size(212, 28));
        button.Arrange(new Rect(0, 0, 212, 28));
        button.UpdateLayout();
        Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.DataBind, new Action(() => { }));
        Assert.Equal(selected, button.DataContext.GetType().GetProperty("IsCurrent")!.GetValue(button.DataContext));
        Assert.Equal(selected ? FontWeights.SemiBold : FontWeights.Normal, button.FontWeight);
        if (selected)
        {
            Assert.Equal(FileTheme.GetColor("#FFF7F0"), Assert.IsType<SolidColorBrush>(button.Background).Color);
            Assert.Equal(FileTheme.GetColor("#F4C49F"), Assert.IsType<SolidColorBrush>(button.BorderBrush).Color);
            Assert.Equal(FileTheme.GetColor("#BF5B1D"), Assert.IsType<SolidColorBrush>(button.Foreground).Color);
            var view = Assert.IsType<CollectionFileView>(LogicalTreeHelper.GetParent(button));
            Assert.Equal(Assert.IsType<SolidColorBrush>(button.Foreground).Color, Assert.IsType<SolidColorBrush>(view.NameText.Foreground).Color);
        }
        else
        {
            Assert.Equal((byte)0, Assert.IsType<SolidColorBrush>(button.Background).Color.A);
            Assert.Equal((byte)0, Assert.IsType<SolidColorBrush>(button.BorderBrush).Color.A);
        }
    }

    private static T Field<T>(object target, string name) => (T)target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(target)!;

    private static object? Invoke(object target, string name, params object[] arguments) => target.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(target, arguments);

    private static IEnumerable<DependencyObject> LogicalDescendants(DependencyObject parent)
    {
        foreach (DependencyObject child in LogicalTreeHelper.GetChildren(parent).OfType<DependencyObject>())
        {
            yield return child;
            foreach (DependencyObject descendant in LogicalDescendants(child)) yield return descendant;
        }
    }

    private static void LayoutMenu(ContextMenu menu)
    {
        menu.Measure(new Size(260, 600));
        menu.Arrange(new Rect(new Point(), menu.DesiredSize));
        menu.UpdateLayout();
        Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.DataBind, new Action(() => { }));
    }

    private static void PumpUntil(Func<bool> finished)
    {
        Stopwatch stopwatch = Stopwatch.StartNew();
        do
        {
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () => frame.Continue = false);
            Dispatcher.PushFrame(frame);
            if (finished()) return;
            Thread.Sleep(5);
        } while (stopwatch.Elapsed < TimeSpan.FromSeconds(10));
        Assert.Fail("层级导航的后台查询未及时结束。");
    }

    private static void RenderOffscreen(Window window, string path)
    {
        FrameworkElement root = Assert.IsAssignableFrom<FrameworkElement>(window.Content);
        window.Content = null;
        var canvas = new Border { Width = 1392, Height = 780, Background = window.Background, Child = root };
        canvas.Resources.MergedDictionaries.Add(window.Resources);
        System.Windows.Documents.TextElement.SetFontFamily(canvas, window.FontFamily);
        try
        {
            canvas.Measure(new Size(1392, 780));
            canvas.Arrange(new Rect(0, 0, 1392, 780));
            canvas.UpdateLayout();
            PumpUntil(() => true);
            canvas.UpdateLayout();
            var bitmap = new RenderTargetBitmap(1392, 780, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(canvas);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using FileStream output = File.Create(path);
            encoder.Save(output);
        }
        finally { canvas.Child = null; window.Content = root; }
    }

    private static string RepositoryRoot()
    {
        for (DirectoryInfo? directory = new(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "Tuantuan.slnx"))) return directory.FullName;
        throw new DirectoryNotFoundException("无法找到层级导航截图目录。");
    }

    private sealed class FolderTreeContext : IDisposable
    {
        private readonly string _directory = Path.Combine(Path.GetTempPath(), "TuantuanCollectionNavigationTests", Guid.NewGuid().ToString("N"));
        internal FileAssistantService Service { get; private set; }
        internal ManagedFile Unrelated { get; }

        internal FolderTreeContext()
        {
            Directory.CreateDirectory(_directory);
            var store = new DataStore(Path.Combine(_directory, "state"));
            store.Initialize();
            Service = new FileAssistantService(store);
            string documents = Path.Combine(_directory, "工作文档");
            foreach (string relative in new[] { "工作目录说明.md", "设备协议/印尼/雷达接口协议.txt", "设备协议/印尼/跟踪模块协议.pdf", "设备协议/海康/相机/相机接口.pdf", "设备协议/海康/相机/相机参数.txt" })
            {
                string path = Path.Combine(documents, relative.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                System.IO.File.WriteAllText(path, "隔离测试生成的设备文档；不访问用户文件。");
            }
            // 仅测试准备阶段同步等待；此时没有创建 WPF 窗口，也不在 Dispatcher 上。
            Service.IntakeAsync([documents]).GetAwaiter().GetResult();
            string unrelatedPath = Path.Combine(_directory, "单独收纳的会议记录.md");
            System.IO.File.WriteAllText(unrelatedPath, "用于检查层级范围不会泄漏到无关文件。");
            Unrelated = Service.Catalog.RegisterFile(unrelatedPath);
        }

        internal FileCollectionTreeNode Node(string name) => Assert.Single(Flatten(Service.LoadCollectionTree()), node => node.Name == name);

        internal ManagedFile File(string name) => Assert.Single(Service.Catalog.LoadFiles(), file => file.Name == name);

        internal FileCollection AddCollectionFiles(string name, int count)
        {
            FileCollection collection = Service.Catalog.CreateCollection(name);
            string directory = Path.Combine(_directory, name);
            Directory.CreateDirectory(directory);
            for (int index = 0; index < count; index++)
            {
                string path = Path.Combine(directory, $"文件-{index:000}.txt");
                System.IO.File.WriteAllText(path, "侧栏分页测试文件");
                ManagedFile file = Service.Catalog.RegisterFile(path);
                Service.Catalog.SetCollection(file.Id, collection.Id, true);
            }
            return collection;
        }

        internal void RestartService()
        {
            StopService();
            var store = new DataStore(Path.Combine(_directory, "state"));
            store.Initialize();
            Service = new FileAssistantService(store);
        }

        public void Dispose()
        {
            StopService();
            Directory.Delete(_directory, true);
        }

        private void StopService()
        {
            Service.Dispose();
            Assert.True(SpinWait.SpinUntil(() => Service.Tasks.All(task => task.IsFinished), TimeSpan.FromSeconds(5)), "后台目录查询未及时结束。");
        }
    }
}
