using System.Collections;
using System.ComponentModel;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Tuantuan.Data;
using Tuantuan.Files;
using Tuantuan.Files.Views;
using Xunit;

namespace Tuantuan.Tests;

/// <summary>使用隔离数据库与离屏真实控件验证浏览位置跨窗口、跨服务恢复，不显示窗口或打开文件。</summary>
[Collection("Hidden WPF draft lifecycle")]
public sealed class FileWorkspaceSessionTests(HiddenWpfHost host)
{
    private const string SessionSetting = "files.workbench.session.v1";

    [Fact]
    public void CloseAndRestartService_LargeCollection_RestoresPageSelectionAndNativeScrollOffsets()
    {
        using var context = new SessionContext(260);
        ManagedFile target = context.Files[230];
        FileWorkspaceViewport? savedViewport = null;
        string[] savedRowOrder = [];
        host.Run(() =>
        {
            using var workspace = new OffscreenWorkspace(context.Service);
            SetField(workspace.Window, "_filters", new FileQuery { SortBy = "name", Descending = false });
            Invoke(workspace.Window, "SelectCollectionFile", context.CollectionKey, target.Id);
            ClickNavigation(workspace.Window, "CollectionTreeMore:" + context.CollectionKey);
            workspace.Grid.Items.SortDescriptions.Add(new SortDescription("Name", ListSortDirection.Descending));
            Assert.Single(workspace.Grid.Columns, column => column.SortMemberPath == "Name").SortDirection = ListSortDirection.Descending;
            Invoke(workspace.Window, "SelectCurrentPage");
            workspace.Layout();
            Assert.Equal(1, Field<int>(workspace.Window, "_page"));
            Assert.Equal(60, Field<HashSet<string>>(workspace.Window, "_checkedIdSet").Count);
            workspace.ListScroll.ScrollToVerticalOffset(18);
            workspace.SidebarScroll.ScrollToVerticalOffset(780);
            workspace.Layout();
            Assert.True(workspace.ListScroll.VerticalOffset > 0);
            Assert.True(workspace.SidebarScroll.VerticalOffset > 0);
            savedViewport = new FileWorkspaceViewport
            {
                ListVertical = workspace.ListScroll.VerticalOffset,
                SidebarVertical = workspace.SidebarScroll.VerticalOffset
            };
            savedRowOrder = workspace.Grid.Items.Cast<object>().Select(RowId).ToArray();
        });

        FileWorkspaceSession saved = context.Session();
        Assert.Equal(target.Id, saved.CurrentFileId);
        Assert.Equal(context.CollectionKey, saved.CollectionNodeKey);
        Assert.Equal(100, saved.SidebarFileCounts![context.CollectionKey]);
        context.RestartService();
        host.Run(() =>
        {
            using var workspace = new OffscreenWorkspace(context.Service);
            workspace.Layout();
            Assert.Equal("collection", Field<string>(workspace.Window, "_view"));
            Assert.Equal(context.CollectionKey, Field<string>(workspace.Window, "_collectionNodeKey"));
            Assert.Equal(target.Id, Field<string>(workspace.Window, "_currentId"));
            Assert.Equal(1, Field<int>(workspace.Window, "_page"));
            Assert.Equal(60, Rows(workspace.Window).Length);
            Assert.Equal(target.Id, RowId(workspace.Grid.SelectedItem));
            Assert.Equal(savedRowOrder, workspace.Grid.Items.Cast<object>().Select(RowId).ToArray());
            Assert.Equal(new SortDescription("Name", ListSortDirection.Descending), Assert.Single(workspace.Grid.Items.SortDescriptions));
            Assert.Equal(ListSortDirection.Descending, Assert.Single(workspace.Grid.Columns, column => column.SortMemberPath == "Name").SortDirection);
            AssertSidebarHighlight(workspace.Window, context.CollectionKey, target.Id);
            AssertClose(savedViewport!.ListVertical, workspace.ListScroll.VerticalOffset);
            AssertClose(savedViewport.SidebarVertical, workspace.SidebarScroll.VerticalOffset);
            Assert.Null(Field<FileWorkspaceViewport?>(workspace.Window, "_pendingWorkspaceViewport"));
            Assert.Empty(Field<HashSet<string>>(workspace.Window, "_checkedIdSet"));
            Assert.False(Field<bool>(workspace.Window, "_isSelectingFiles"));
            Assert.Equal(Visibility.Collapsed, workspace.Page.SelectionColumn.Visibility);
            Assert.Null(context.Service.Catalog.FindFile(target.Id)!.LastOpenedUtc);
        });
    }

    [Fact]
    public void CloseAndReopen_CardView_RestoresModeCurrentFileAndCardScroll()
    {
        using var context = new SessionContext(36);
        ManagedFile target = context.Files[25];
        double cardOffset = 0;
        double sidebarOffset = 0;
        host.Run(() =>
        {
            using var workspace = new OffscreenWorkspace(context.Service);
            Invoke(workspace.Window, "SelectCollectionFile", context.CollectionKey, target.Id);
            workspace.Page.GridButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            workspace.Layout();
            workspace.Page.CardScroll.ScrollToVerticalOffset(460);
            workspace.SidebarScroll.ScrollToVerticalOffset(190);
            workspace.Layout();
            cardOffset = workspace.Page.CardScroll.VerticalOffset;
            sidebarOffset = workspace.SidebarScroll.VerticalOffset;
            Assert.True(cardOffset > 0);
            Assert.True(sidebarOffset > 0);
        });
        host.Run(() =>
        {
            using var workspace = new OffscreenWorkspace(context.Service);
            workspace.Layout();
            Assert.True(Field<bool>(workspace.Window, "_isGrid"));
            Assert.Equal(Visibility.Visible, workspace.Page.CardScroll.Visibility);
            Assert.Equal(Visibility.Collapsed, workspace.Page.TableSurface.Visibility);
            Assert.Equal(target.Id, Field<string>(workspace.Window, "_currentId"));
            AssertSidebarHighlight(workspace.Window, context.CollectionKey, target.Id);
            AssertClose(cardOffset, workspace.Page.CardScroll.VerticalOffset);
            AssertClose(sidebarOffset, workspace.SidebarScroll.VerticalOffset);
        });
    }

    [Fact]
    public void SwitchCollectionsAndRestartService_RestoresEachFileAndListOffsetIndependently()
    {
        using var context = new SessionContext(48);
        (FileCollection other, ManagedFile[] otherFiles) = context.AddCollection("私人资料 / 日常文档", 48);
        string otherKey = "collection:" + other.Id;
        ManagedFile firstTarget = context.Files[25];
        ManagedFile otherTarget = otherFiles[34];
        double firstOffset = 0;
        double otherOffset = 0;
        host.Run(() =>
        {
            using var workspace = new OffscreenWorkspace(context.Service);
            Invoke(workspace.Window, "SelectCollectionFile", context.CollectionKey, firstTarget.Id);
            workspace.Layout();
            workspace.ListScroll.ScrollToVerticalOffset(12);
            workspace.Layout();
            firstOffset = workspace.ListScroll.VerticalOffset;
            Invoke(workspace.Window, "SelectCollectionFile", otherKey, otherTarget.Id);
            workspace.Layout();
            workspace.ListScroll.ScrollToVerticalOffset(25);
            workspace.Layout();
            otherOffset = workspace.ListScroll.VerticalOffset;
            Assert.True(firstOffset > 0 && otherOffset > firstOffset);

            for (int pass = 0; pass < 2; pass++)
            {
                ClickNavigation(workspace.Window, "CollectionTreeSelect:" + context.CollectionKey);
                workspace.Layout();
                Assert.Equal(firstTarget.Id, RowId(workspace.Grid.SelectedItem));
                AssertClose(firstOffset, workspace.ListScroll.VerticalOffset);
                AssertSidebarHighlight(workspace.Window, context.CollectionKey, firstTarget.Id);
                ClickNavigation(workspace.Window, "CollectionTreeSelect:" + otherKey);
                workspace.Layout();
                Assert.Equal(otherTarget.Id, RowId(workspace.Grid.SelectedItem));
                AssertClose(otherOffset, workspace.ListScroll.VerticalOffset);
                AssertSidebarHighlight(workspace.Window, otherKey, otherTarget.Id);
            }
        });

        FileWorkspaceSession saved = context.Session();
        Assert.Equal(firstTarget.Id, saved.CollectionSessions![context.CollectionKey].CurrentFileId);
        Assert.Equal(otherTarget.Id, saved.CollectionSessions[otherKey].CurrentFileId);
        AssertClose(firstOffset, saved.CollectionSessions[context.CollectionKey].Viewport!.ListVertical);
        AssertClose(otherOffset, saved.CollectionSessions[otherKey].Viewport!.ListVertical);
        context.RestartService();
        host.Run(() =>
        {
            using var workspace = new OffscreenWorkspace(context.Service);
            workspace.Layout();
            Assert.Equal(otherKey, Field<string>(workspace.Window, "_collectionNodeKey"));
            Assert.Equal(otherTarget.Id, RowId(workspace.Grid.SelectedItem));
            AssertClose(otherOffset, workspace.ListScroll.VerticalOffset);
            workspace.Window.NavigateTo(context.CollectionKey);
            workspace.Layout();
            Assert.Equal(firstTarget.Id, RowId(workspace.Grid.SelectedItem));
            AssertClose(firstOffset, workspace.ListScroll.VerticalOffset);
            AssertSidebarHighlight(workspace.Window, context.CollectionKey, firstTarget.Id);
        });
    }

    [Fact]
    public void SwitchCollections_RestoresEachQueryTableSortAndViewModeAfterRestart()
    {
        using var context = new SessionContext(36);
        (FileCollection other, ManagedFile[] otherFiles) = context.AddCollection("私人资料 / 无筛选列表", 36);
        string otherKey = "collection:" + other.Id;
        ManagedFile firstTarget = context.Files[25];
        foreach (ManagedFile file in context.Files)
        {
            context.Service.Catalog.SetContentReadGranted(file.Id, true);
            Assert.True(context.Service.Catalog.SaveContent(file.Id, FileContentState.Ready, file.Name + " 正文搜索测试",
                sourceSize: file.Size, sourceModifiedUtc: file.ModifiedUtc));
        }
        double cardOffset = 0;
        host.Run(() =>
        {
            using var workspace = new OffscreenWorkspace(context.Service);
            Invoke(workspace.Window, "SelectCollectionFile", context.CollectionKey, firstTarget.Id);
            SetField(workspace.Window, "_isRefreshing", true);
            try
            {
                SetField(workspace.Window, "_filters", new FileQuery { SortBy = "name", Descending = false, MinimumSize = 1 });
                SetField(workspace.Window, "_category", "doc");
                Field<TextBox>(workspace.Window, "_search").Text = "文件-0";
                Field<ComboBox>(workspace.Window, "_searchScope").SelectedIndex = 1;
                ComboBox typeFilter = Field<ComboBox>(workspace.Window, "_typeFilter");
                typeFilter.SelectedIndex = -1;
                typeFilter.Text = ".txt";
            }
            finally { SetField(workspace.Window, "_isRefreshing", false); }
            Invoke(workspace.Window, "RefreshWorkspace");
            Assert.Equal(36, Rows(workspace.Window).Length);
            workspace.Grid.Items.SortDescriptions.Add(new SortDescription("Name", ListSortDirection.Descending));
            Assert.Single(workspace.Grid.Columns, column => column.SortMemberPath == "Name").SortDirection = ListSortDirection.Descending;
            workspace.Page.GridButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            workspace.Layout();
            workspace.Page.CardScroll.ScrollToVerticalOffset(420);
            workspace.Layout();
            cardOffset = workspace.Page.CardScroll.VerticalOffset;
            Assert.True(cardOffset > 0);

            workspace.Page.ShowAllButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            workspace.Layout();
            Assert.Equal("all", Field<string>(workspace.Window, "_view"));
            Assert.Null(Field<FileQuery>(workspace.Window, "_filters").MinimumSize);
            workspace.Window.NavigateTo(context.CollectionKey);
            workspace.Layout();
            Assert.Equal(1L, Field<FileQuery>(workspace.Window, "_filters").MinimumSize);
            Assert.Equal("doc", Field<string>(workspace.Window, "_category"));
            Assert.Equal(firstTarget.Id, Field<string>(workspace.Window, "_currentId"));
            AssertClose(cardOffset, workspace.Page.CardScroll.VerticalOffset);

            Invoke(workspace.Window, "SelectCollectionFile", otherKey, otherFiles[10].Id);
            workspace.Page.ListButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            workspace.Grid.Items.SortDescriptions.Clear();
            foreach (DataGridColumn column in workspace.Grid.Columns) column.SortDirection = null;
            workspace.Layout();
            Assert.Equal(36, Rows(workspace.Window).Length);
            Assert.Equal("", Field<TextBox>(workspace.Window, "_search").Text);
        });
        context.RestartService();
        host.Run(() =>
        {
            using var workspace = new OffscreenWorkspace(context.Service);
            workspace.Layout();
            Assert.False(Field<bool>(workspace.Window, "_isGrid"));
            Assert.Empty(workspace.Grid.Items.SortDescriptions);
            workspace.Window.NavigateTo(context.CollectionKey);
            workspace.Layout();
            Assert.True(Field<bool>(workspace.Window, "_isGrid"));
            Assert.Equal(Visibility.Visible, workspace.Page.CardScroll.Visibility);
            Assert.Equal(firstTarget.Id, Field<string>(workspace.Window, "_currentId"));
            Assert.Equal("文件-0", Field<TextBox>(workspace.Window, "_search").Text);
            Assert.Equal("doc", Field<string>(workspace.Window, "_category"));
            Assert.Equal(1, Field<ComboBox>(workspace.Window, "_searchScope").SelectedIndex);
            Assert.Equal(".txt", Field<ComboBox>(workspace.Window, "_typeFilter").Text);
            FileQuery filters = Field<FileQuery>(workspace.Window, "_filters");
            Assert.Equal("name", filters.SortBy);
            Assert.False(filters.Descending);
            Assert.Equal(1L, filters.MinimumSize);
            Assert.Equal(new SortDescription("Name", ListSortDirection.Descending), Assert.Single(workspace.Grid.Items.SortDescriptions));
            AssertClose(cardOffset, workspace.Page.CardScroll.VerticalOffset);
            workspace.Window.NavigateTo(otherKey);
            workspace.Layout();
            Assert.False(Field<bool>(workspace.Window, "_isGrid"));
            Assert.Equal("all", Field<string>(workspace.Window, "_category"));
            Assert.Equal("", Field<TextBox>(workspace.Window, "_search").Text);
            Assert.Equal(0, Field<ComboBox>(workspace.Window, "_searchScope").SelectedIndex);
            Assert.Empty(workspace.Grid.Items.SortDescriptions);
            Assert.Equal(otherFiles[10].Id, Field<string>(workspace.Window, "_currentId"));
        });
    }

    [Fact]
    public void SwitchBeforeLayout_WithNavigationMouseDown_PreservesBothPendingViewports()
    {
        using var context = new SessionContext(3);
        (FileCollection other, ManagedFile[] otherFiles) = context.AddCollection("私人资料 / 快速切换", 3);
        string otherKey = "collection:" + other.Id;
        var firstViewport = new FileWorkspaceViewport { ListVertical = 17, ListHorizontal = 13, SidebarVertical = 780 };
        var otherViewport = new FileWorkspaceViewport { ListVertical = 29, CardVertical = 460 };
        context.Store.SetSetting(SessionSetting, context.InitialSession() with
        {
            Viewport = firstViewport,
            CollectionSessions = new Dictionary<string, FileCollectionSession>
            {
                [otherKey] = new() { CurrentFileId = otherFiles[1].Id, Viewport = otherViewport }
            }
        });
        host.Run(() =>
        {
            var window = new FilesWindow(context.Service);
            try
            {
                for (int pass = 0; pass < 2; pass++)
                {
                    ClickNavigationWithMouseDown(window, "CollectionTreeSelect:" + otherKey);
                    Assert.Equal(otherFiles[1].Id, Field<string>(window, "_currentId"));
                    Assert.Equal(otherViewport with { SidebarVertical = firstViewport.SidebarVertical }, Field<FileWorkspaceViewport>(window, "_pendingWorkspaceViewport"));
                    ClickNavigationWithMouseDown(window, "CollectionTreeSelect:" + context.CollectionKey);
                    Assert.Equal(context.Files[0].Id, Field<string>(window, "_currentId"));
                    Assert.Equal(firstViewport, Field<FileWorkspaceViewport>(window, "_pendingWorkspaceViewport"));
                }
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window).Handle);
            }
            finally { window.Close(); }
        });
        FileWorkspaceSession saved = context.Session();
        Assert.Equal(firstViewport with { SidebarVertical = 0 }, saved.CollectionSessions![context.CollectionKey].Viewport);
        Assert.Equal(otherViewport, saved.CollectionSessions[otherKey].Viewport);
    }

    [Fact]
    public void ExplicitSidebarFileClick_ReplacesRememberedSelectionAndPendingScroll()
    {
        using var context = new SessionContext(20);
        var (other, _) = context.AddCollection("私人资料 / 定位优先", 2);
        string otherKey = "collection:" + other.Id;
        ManagedFile target = context.Files[15];
        context.Store.SetSetting(SessionSetting, context.InitialSession() with
        {
            Viewport = new FileWorkspaceViewport { ListVertical = 17, SidebarVertical = 780 }
        });
        host.Run(() =>
        {
            using var workspace = new OffscreenWorkspace(context.Service);
            Invoke(workspace.Window, "SelectCollectionFile", context.CollectionKey, target.Id);
            Assert.Null(Field<FileWorkspaceViewport?>(workspace.Window, "_pendingWorkspaceViewport"));
            workspace.Layout();
            Assert.Equal(target.Id, RowId(workspace.Grid.SelectedItem));
            AssertSidebarHighlight(workspace.Window, context.CollectionKey, target.Id);
            double selectedOffset = workspace.ListScroll.VerticalOffset;
            workspace.Window.NavigateTo(otherKey);
            workspace.Layout();
            workspace.Window.NavigateTo(context.CollectionKey);
            workspace.Layout();
            Assert.Equal(target.Id, RowId(workspace.Grid.SelectedItem));
            AssertClose(selectedOffset, workspace.ListScroll.VerticalOffset);
            Assert.Null(context.Service.Catalog.FindFile(target.Id)!.LastOpenedUtc);
        });
        Assert.Equal(target.Id, context.Session().CollectionSessions![context.CollectionKey].CurrentFileId);
    }

    [Fact]
    public void CollectionsWithSameLeafNameAndRename_KeepSeparateHistoryByIdentity()
    {
        using var context = new SessionContext(5);
        (FileCollection other, ManagedFile[] otherFiles) = context.AddCollection("私人资料 / 恢复位置测试", 5);
        string otherKey = "collection:" + other.Id;
        host.Run(() =>
        {
            using var workspace = new OffscreenWorkspace(context.Service);
            Invoke(workspace.Window, "SelectCollectionFile", context.CollectionKey, context.Files[3].Id);
            workspace.Layout();
            Invoke(workspace.Window, "SelectCollectionFile", otherKey, otherFiles[2].Id);
            workspace.Layout();
        });
        context.Service.Catalog.RenameCollection(context.Collection.Id, "改名后的工作资料 / 恢复位置测试");
        context.RestartService();
        host.Run(() =>
        {
            using var workspace = new OffscreenWorkspace(context.Service);
            workspace.Layout();
            Assert.Equal(otherFiles[2].Id, Field<string>(workspace.Window, "_currentId"));
            workspace.Window.NavigateTo(context.CollectionKey);
            workspace.Layout();
            Assert.Equal(context.CollectionKey, Field<string>(workspace.Window, "_collectionNodeKey"));
            Assert.Equal(context.Files[3].Id, Field<string>(workspace.Window, "_currentId"));
            AssertSidebarHighlight(workspace.Window, context.CollectionKey, context.Files[3].Id);
            workspace.Window.NavigateTo(otherKey);
            workspace.Layout();
            Assert.Equal(otherFiles[2].Id, Field<string>(workspace.Window, "_currentId"));
            AssertSidebarHighlight(workspace.Window, otherKey, otherFiles[2].Id);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RememberedFileRemovedFromInactiveCollection_RestoresAvailableFileWithoutTouchingOriginal(bool forget)
    {
        using var context = new SessionContext(3);
        (FileCollection other, ManagedFile[] otherFiles) = context.AddCollection("私人资料 / 安全回退", 3);
        string otherKey = "collection:" + other.Id;
        ManagedFile removed = context.Files[2];
        host.Run(() =>
        {
            using var workspace = new OffscreenWorkspace(context.Service);
            Invoke(workspace.Window, "SelectCollectionFile", context.CollectionKey, removed.Id);
            workspace.Layout();
            Invoke(workspace.Window, "SelectCollectionFile", otherKey, otherFiles[1].Id);
            workspace.Layout();
        });
        if (forget) context.Service.Catalog.ForgetFile(removed.Id);
        else context.Service.Catalog.SetCollection(removed.Id, context.Collection.Id, false);
        context.RestartService();
        host.Run(() =>
        {
            using var workspace = new OffscreenWorkspace(context.Service);
            workspace.Layout();
            workspace.Window.NavigateTo(context.CollectionKey);
            workspace.Layout();
            Assert.Equal(context.CollectionKey, Field<string>(workspace.Window, "_collectionNodeKey"));
            Assert.Equal(2, Rows(workspace.Window).Length);
            string currentId = Field<string>(workspace.Window, "_currentId");
            Assert.Contains(currentId, context.Files.Take(2).Select(file => file.Id));
            Assert.Equal(currentId, RowId(workspace.Grid.SelectedItem));
            Assert.DoesNotContain(Rows(workspace.Window), row => RowId(row) == removed.Id);
            Assert.True(File.Exists(removed.Path));
        });
        Assert.NotEqual(removed.Id, context.Session().CollectionSessions![context.CollectionKey].CurrentFileId);
    }

    [Fact]
    public void CloseBeforeFirstLayout_DoesNotOverwriteSavedOffsetsWithZero()
    {
        using var context = new SessionContext(4);
        var viewport = new FileWorkspaceViewport { ListVertical = 17, ListHorizontal = 13, CardVertical = 460, SidebarVertical = 780 };
        context.Store.SetSetting(SessionSetting, context.InitialSession() with { Viewport = viewport });
        host.Run(() =>
        {
            var window = new FilesWindow(context.Service);
            try
            {
                Assert.Equal(viewport, Field<FileWorkspaceViewport>(window, "_pendingWorkspaceViewport"));
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window).Handle);
            }
            finally { window.Close(); }
        });
        Assert.Equal(viewport, context.Session().Viewport);
    }

    [Fact]
    public void ExplicitQuickSearchNavigation_BeforeRestoreLayout_ReplacesSavedTargetAndPendingScroll()
    {
        using var context = new SessionContext(12);
        ManagedFile target = context.Files[8];
        context.Store.SetSetting(SessionSetting, context.InitialSession() with
        {
            Viewport = new FileWorkspaceViewport { ListVertical = 17, SidebarVertical = 780 }
        });
        host.Run(() =>
        {
            using var workspace = new OffscreenWorkspace(context.Service);
            workspace.Window.NavigateTo("all", target.Id);
            Assert.Null(Field<FileWorkspaceViewport?>(workspace.Window, "_pendingWorkspaceViewport"));
            workspace.Layout();
            Assert.Equal("all", Field<string>(workspace.Window, "_view"));
            Assert.Equal(target.Id, Field<string>(workspace.Window, "_currentId"));
            Assert.Equal(target.Path, Field<TextBox>(workspace.Window, "_search").Text);
            Assert.Equal(target.Id, RowId(Assert.Single(Rows(workspace.Window))));
            AssertSidebarHighlight(workspace.Window, context.CollectionKey, target.Id);
            AssertClose(0, workspace.ListScroll.VerticalOffset);
            Assert.True(workspace.SidebarScroll.VerticalOffset < 780);
        });
        Assert.Equal(target.Id, context.Session().CurrentFileId);
    }

    [Fact]
    public void RestoreForgottenFile_KeepsCollectionAndSelectsAnAvailableFile()
    {
        using var context = new SessionContext(3);
        ManagedFile forgotten = context.Files[0];
        context.Store.SetSetting(SessionSetting, context.InitialSession());
        context.Service.Catalog.ForgetFile(forgotten.Id);
        host.Run(() =>
        {
            using var workspace = new OffscreenWorkspace(context.Service);
            workspace.Layout();
            Assert.Equal(context.CollectionKey, Field<string>(workspace.Window, "_collectionNodeKey"));
            Assert.Equal(2, Rows(workspace.Window).Length);
            Assert.NotEqual(forgotten.Id, Field<string?>(workspace.Window, "_currentId"));
            Assert.DoesNotContain(Rows(workspace.Window), row => RowId(row) == forgotten.Id);
            Assert.DoesNotContain(NavigationButtons(workspace.Window), button => Equals(button.Tag, FileButtonTag(context.CollectionKey, forgotten.Id)));
            Assert.True(File.Exists(forgotten.Path));
        });
    }

    [Fact]
    public void RestoreDeletedCollection_ReturnsToAllFilesWithoutKeepingItsFilter()
    {
        using var context = new SessionContext(3);
        context.Store.SetSetting(SessionSetting, context.InitialSession() with
        {
            Search = "已失效集合中的旧搜索", Page = 100,
            Viewport = new FileWorkspaceViewport { ListVertical = 90, SidebarVertical = 780 }
        });
        context.Service.Catalog.DeleteCollection(context.Collection.Id);
        host.Run(() =>
        {
            using var workspace = new OffscreenWorkspace(context.Service);
            workspace.Layout();
            Assert.Equal("all", Field<string>(workspace.Window, "_view"));
            Assert.Null(Field<string?>(workspace.Window, "_collectionNodeKey"));
            Assert.Equal("", Field<TextBox>(workspace.Window, "_search").Text);
            Assert.Equal(3, Rows(workspace.Window).Length);
            Assert.Equal(context.Files[0].Id, Field<string>(workspace.Window, "_currentId"));
            Assert.Equal(0, Field<int>(workspace.Window, "_page"));
            AssertClose(0, workspace.ListScroll.VerticalOffset);
            AssertClose(0, workspace.SidebarScroll.VerticalOffset);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RestoreRenamedCollectionAndFile_PreservesIdentityAndUpdatesExactPathSearch(bool quickSearch)
    {
        using var context = new SessionContext(3);
        ManagedFile target = context.Files[1];
        host.Run(() =>
        {
            var window = new FilesWindow(context.Service);
            try
            {
                if (quickSearch) window.NavigateTo("all", target.Id);
                else Invoke(window, "SelectCollectionFile", context.CollectionKey, target.Id);
            }
            finally { window.Close(); }
        });
        context.Service.Catalog.RenameCollection(context.Collection.Id, "重新命名的资料集合");
        string renamedPath = Path.Combine(Path.GetDirectoryName(target.Path)!, "重命名后的文档.txt");
        File.Move(target.Path, renamedPath);
        context.Service.Catalog.UpdateFileLocation(target.Id, renamedPath);
        host.Run(() =>
        {
            using var workspace = new OffscreenWorkspace(context.Service);
            workspace.Layout();
            Assert.Equal(target.Id, Field<string>(workspace.Window, "_currentId"));
            Assert.Equal(quickSearch ? "all" : "collection", Field<string>(workspace.Window, "_view"));
            Assert.Equal(quickSearch ? renamedPath : "", Field<TextBox>(workspace.Window, "_search").Text);
            Assert.Equal("重命名后的文档.txt", workspace.Grid.SelectedItem.GetType().GetProperty("Name")!.GetValue(workspace.Grid.SelectedItem));
            if (!quickSearch)
            {
                Assert.Equal(context.CollectionKey, Field<string>(workspace.Window, "_collectionNodeKey"));
                Assert.Contains("重新命名的资料集合", workspace.Page.PageTitle.Text);
            }
            AssertSidebarHighlight(workspace.Window, context.CollectionKey, target.Id);
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RestoreMalformedOrOutOfRangeSetting_OpensSafelyAndSavesValidSession(bool malformed)
    {
        using var context = new SessionContext(2);
        if (malformed) context.Store.SetSetting(SessionSetting, "this is not a workspace session object");
        else context.Store.SetSetting(SessionSetting, new FileWorkspaceSession
        {
            View = "invalid-view", CurrentFileId = "missing-file", Page = int.MaxValue,
            Viewport = new FileWorkspaceViewport { ListVertical = -12, ListHorizontal = -1, CardVertical = -90, SidebarVertical = -50 }
        });
        host.Run(() =>
        {
            using var workspace = new OffscreenWorkspace(context.Service);
            workspace.Layout();
            Assert.Equal(0, Field<int>(workspace.Window, "_page"));
            Assert.NotEqual("missing-file", Field<string?>(workspace.Window, "_currentId"));
            AssertClose(0, Field<FileWorkspaceViewport>(workspace.Window, "_workspaceViewport").ListVertical);
            AssertClose(0, workspace.SidebarScroll.VerticalOffset);
        });
        FileWorkspaceSession saved = context.Session();
        Assert.Contains(saved.View, new[] { "inbox", "all" });
        Assert.Equal(0, saved.Page);
        Assert.NotNull(saved.Viewport);
        Assert.True(saved.Viewport.ListVertical >= 0 && saved.Viewport.SidebarVertical >= 0);
    }

    private static object[] Rows(FilesWindow window) => Field<IEnumerable>(window, "_rowList").Cast<object>().ToArray();

    private static string RowId(object row) => (string)row.GetType().GetProperty("Id")!.GetValue(row)!;

    private static string FileButtonTag(string collectionKey, string fileId) => "CollectionTreeFile:" + collectionKey + ":" + fileId;

    private static IEnumerable<Button> NavigationButtons(FilesWindow window) => LogicalDescendants(Field<StackPanel>(window, "_navigation")).OfType<Button>();

    private static void ClickNavigation(FilesWindow window, string tag) => Assert.Single(NavigationButtons(window), button => Equals(button.Tag, tag))
        .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static void ClickNavigationWithMouseDown(FilesWindow window, string tag)
    {
        Button button = Assert.Single(NavigationButtons(window), candidate => Equals(candidate.Tag, tag));
        FileWorkspaceViewport? pending = Field<FileWorkspaceViewport?>(window, "_pendingWorkspaceViewport");
        button.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = Mouse.PreviewMouseDownEvent });
        Assert.Equal(pending, Field<FileWorkspaceViewport?>(window, "_pendingWorkspaceViewport"));
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    private static void AssertSidebarHighlight(FilesWindow window, string collectionKey, string fileId)
    {
        Button button = Assert.Single(NavigationButtons(window), candidate => Equals(candidate.Tag, FileButtonTag(collectionKey, fileId)));
        Assert.Equal(true, button.DataContext.GetType().GetProperty("IsCurrent")!.GetValue(button.DataContext));
        Assert.Equal(FontWeights.SemiBold, button.FontWeight);
        for (DependencyObject? current = button; current is not null; current = LogicalTreeHelper.GetParent(current))
            if (current is UIElement element) Assert.Equal(Visibility.Visible, element.Visibility);
    }

    private static IEnumerable<DependencyObject> LogicalDescendants(DependencyObject parent)
    {
        foreach (DependencyObject child in LogicalTreeHelper.GetChildren(parent).OfType<DependencyObject>())
        {
            yield return child;
            foreach (DependencyObject descendant in LogicalDescendants(child)) yield return descendant;
        }
    }

    private static ScrollViewer FindScrollViewer(DependencyObject parent)
    {
        if (parent is ScrollViewer scroll) return scroll;
        return VisualDescendants(parent).OfType<ScrollViewer>().First();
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

    private static void AssertClose(double expected, double actual) => Assert.InRange(Math.Abs(expected - actual), 0, .1);

    private static T Field<T>(object target, string name) => (T)target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(target)!;

    private static void SetField(object target, string name, object value) => target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(target, value);

    private static object? Invoke(object target, string name, params object[] arguments) => target.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(target, arguments);

    private sealed class OffscreenWorkspace : IDisposable
    {
        private readonly FrameworkElement _shell;
        private readonly Border _canvas;
        internal FilesWindow Window { get; }
        internal DataGrid Grid => Field<DataGrid>(Window, "_fileGrid");
        internal FilesListPage Page => Field<FilesListPage>(Window, "_fileListPage");
        internal ScrollViewer ListScroll => FindScrollViewer(Grid);
        internal ScrollViewer SidebarScroll => Field<FilesWorkbenchView>(Window, "_shell").NavigationScroll;

        internal OffscreenWorkspace(FileAssistantService service)
        {
            Window = new FilesWindow(service);
            _shell = Assert.IsAssignableFrom<FrameworkElement>(Window.Content);
            Window.Content = null;
            _canvas = new Border { Width = 1392, Height = 780, Background = Window.Background, Child = _shell };
            _canvas.Resources.MergedDictionaries.Add(Window.Resources);
            TextElement.SetFontFamily(_canvas, Window.FontFamily);
        }

        internal void Layout()
        {
            // 两轮真实布局，让 ScrollViewer 接受滚动命令，再处理恢复队列与绑定；不创建 HWND。
            for (int pass = 0; pass < 2; pass++)
            {
                _canvas.Measure(new Size(1392, 780));
                _canvas.Arrange(new Rect(0, 0, 1392, 780));
                _canvas.UpdateLayout();
                var frame = new DispatcherFrame();
                _canvas.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () => frame.Continue = false);
                Dispatcher.PushFrame(frame);
                _canvas.UpdateLayout();
            }
        }

        public void Dispose()
        {
            Assert.Equal(IntPtr.Zero, new WindowInteropHelper(Window).Handle);
            _canvas.Child = null;
            Window.Content = _shell;
            Window.Close();
        }
    }

    private sealed class SessionContext : IDisposable
    {
        private readonly string _directory = Path.Combine(Path.GetTempPath(), "TuantuanWorkspaceSessionTests", Guid.NewGuid().ToString("N"));
        internal DataStore Store { get; private set; }
        internal FileAssistantService Service { get; private set; }
        internal FileCollection Collection { get; }
        internal string CollectionKey => "collection:" + Collection.Id;
        internal ManagedFile[] Files { get; }

        internal SessionContext(int count)
        {
            Directory.CreateDirectory(_directory);
            Store = new DataStore(Path.Combine(_directory, "state"));
            Store.Initialize();
            Service = new FileAssistantService(Store);
            Collection = Service.Catalog.CreateCollection("工作资料 / 恢复位置测试");
            Files = new ManagedFile[count];
            for (int index = 0; index < count; index++)
            {
                string path = Path.Combine(_directory, $"文件-{index:000}.txt");
                File.WriteAllText(path, "仅用于离屏会话恢复验证的临时文件。");
                Files[index] = Service.Catalog.RegisterFile(path);
                Service.Catalog.ConfirmCollection(Files[index].Id, Collection.Id);
            }
        }

        internal FileWorkspaceSession InitialSession() => new()
        {
            View = "collection", CollectionNodeKey = CollectionKey, CurrentFileId = Files[0].Id,
            CurrentFilePath = Files[0].Path, RevealedFileCollectionNodeKey = CollectionKey,
            Filters = new FileQuery { SortBy = "name", Descending = false }
        };

        internal (FileCollection Collection, ManagedFile[] Files) AddCollection(string name, int count)
        {
            FileCollection collection = Service.Catalog.CreateCollection(name);
            string directory = Path.Combine(_directory, collection.Id);
            Directory.CreateDirectory(directory);
            var fileArray = new ManagedFile[count];
            for (int index = 0; index < count; index++)
            {
                string path = Path.Combine(directory, $"另组文件-{index:000}.txt");
                File.WriteAllText(path, "另一集合中仅用于离屏会话恢复验证的临时文件。");
                fileArray[index] = Service.Catalog.RegisterFile(path);
                Service.Catalog.ConfirmCollection(fileArray[index].Id, collection.Id);
            }
            return (collection, fileArray);
        }

        internal FileWorkspaceSession Session() => Assert.IsType<FileWorkspaceSession>(Store.GetSetting<FileWorkspaceSession?>(SessionSetting, null));

        internal void RestartService()
        {
            StopService();
            Store = new DataStore(Path.Combine(_directory, "state"));
            Store.Initialize();
            Service = new FileAssistantService(Store);
        }

        public void Dispose()
        {
            StopService();
            Directory.Delete(_directory, recursive: true);
        }

        private void StopService()
        {
            Service.Dispose();
            Assert.True(SpinWait.SpinUntil(() => Service.Tasks.All(task => task.IsFinished), TimeSpan.FromSeconds(5)), "隔离会话的后台任务未及时结束。");
        }
    }
}
