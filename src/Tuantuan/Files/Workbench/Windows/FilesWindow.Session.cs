using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Tuantuan.Files;

internal sealed partial class FilesWindow
{
    private const string WorkspaceSessionSetting = "files.workbench.session.v1";
    private FileWorkspaceViewport _workspaceViewport = new();
    private FileWorkspaceViewport? _pendingWorkspaceViewport;
    private FileWorkspaceViewport? _hiddenWorkspaceViewport;
    private Dictionary<string, int> _restoredCollectionFileCounts = new();
    private bool _isClosingWorkspace;
    private bool _isApplyingWorkspaceViewport;
    private bool _workspaceViewportQueued;
    private int _workspaceViewportVersion;
    private readonly Dictionary<string, FileCollectionSession> _collectionSessionDictionary = new(StringComparer.Ordinal);

    private void RestoreWorkspaceSession()
    {
        FileWorkspaceSession? session;
        try { session = _service.Store.GetSetting<FileWorkspaceSession?>(WorkspaceSessionSetting, null); }
        catch (Exception exception) { NotifyFailure("恢复文件浏览位置", exception); return; }
        if (session is null) return;

        _isRefreshing = true;
        try
        {
            bool missingCollection = ApplyWorkspaceLocation(session);
            var nodeKeySet = FlattenCollectionNodes(_collectionTreeRoots).Select(node => node.Key).ToHashSet(StringComparer.Ordinal);
            foreach (var entry in session.CollectionSessions ?? new Dictionary<string, FileCollectionSession>())
                if (entry.Value is not null && nodeKeySet.Contains(entry.Key)) _collectionSessionDictionary[entry.Key] = entry.Value;
            _restoredCollectionFileCounts = session.SidebarFileCounts ?? new Dictionary<string, int>();
            _workspaceViewport = missingCollection ? new FileWorkspaceViewport() : NormalizeWorkspaceViewport(session.Viewport ?? new());
            QueueWorkspaceViewportRestore(_workspaceViewport);
        }
        finally { _isRefreshing = false; }
    }

    private bool ApplyWorkspaceLocation(FileWorkspaceSession session)
    {
        _collectionTreeRoots = _service.LoadCollectionTree();
        _view = session.View is "inbox" or "all" or "starred" or "recent" or "collection"
            or "rules" or "duplicates" or "locations" or "history" or "recycle" or "desktop-folders" ? session.View : "all";
        _selectedCollectionNode = FlattenCollectionNodes(_collectionTreeRoots).FirstOrDefault(node => node.Key == session.CollectionNodeKey);
        bool missingCollection = _view == "collection" && _selectedCollectionNode is null;
        if (missingCollection) _view = "all";
        _collectionNodeKey = _view == "collection" ? _selectedCollectionNode?.Key : null;
        _collectionId = _view == "collection" ? _selectedCollectionNode?.Collection?.Id : null;
        _revealedFileCollectionNodeKey = session.RevealedFileCollectionNodeKey;
        _filters = missingCollection ? new FileQuery() : (session.Filters ?? new FileQuery()) with
        {
            IncludeUnmanaged = false, IncludeContent = false, CollectionIds = [], ExcludeCollectionIds = [],
            Extensions = [], ExcludeExtensions = []
        };
        _category = !missingCollection && session.Category is "doc" or "sheet" or "image" or "archive" or "other" ? session.Category : "all";
        _search.Text = missingCollection ? "" : session.Search ?? "";
        _searchScope.SelectedIndex = !missingCollection && session.SearchContent ? 1 : 0;
        _typeFilter.SelectedIndex = 0;
        _typeFilter.Text = missingCollection || string.IsNullOrWhiteSpace(session.Extension) ? "全部类型" : session.Extension;
        // 可编辑下拉的 SelectedItem 不能覆盖自定义扩展名。
        if (_typeFilter.Text != "全部类型") { _typeFilter.SelectedIndex = -1; _typeFilter.Text = session.Extension; }
        _isGrid = session.IsGrid;
        bool wasRestoringSelection = _isRestoringSelection;
        _isRestoringSelection = true;
        try
        {
            CollectionViewSource.GetDefaultView(_rowList).SortDescriptions.Clear();
            foreach (DataGridColumn column in _fileGrid!.Columns) column.SortDirection = null;
            foreach (FileWorkspaceSort sort in (session.TableSorts ?? []).Where(sort => sort is not null).DistinctBy(sort => sort.Member))
            {
                DataGridColumn? column = _fileGrid.Columns.FirstOrDefault(column => column.SortMemberPath.Length > 0 && column.SortMemberPath == sort.Member);
                if (column is null || sort.Direction is not (ListSortDirection.Ascending or ListSortDirection.Descending)) continue;
                CollectionViewSource.GetDefaultView(_rowList).SortDescriptions.Add(new SortDescription(sort.Member, sort.Direction));
                column.SortDirection = sort.Direction;
            }
        }
        finally { _isRestoringSelection = wasRestoringSelection; }

        ManagedFile? current = session.CurrentFileId is null ? null : _service.Catalog.FindFile(session.CurrentFileId, includeContent: false);
        _currentId = current is { IsManaged: true } ? current.Id : null;
        if (_currentId is not null && session.CurrentFilePath == _search.Text) _search.Text = current!.Path;
        FileQuery query = CreateQuery();
        int count = _service.Catalog.CountFiles(query);
        _page = Math.Clamp(session.Page, 0, Math.Max(0, (count - 1) / 200));
        if (_currentId is not null)
        {
            int offset = _service.Catalog.FindFileOffset(query, _currentId);
            if (offset >= 0) _page = offset / 200;
            else _currentId = null;
        }
        return missingCollection;
    }

    private FileWorkspaceSort[] CaptureWorkspaceSorts() => CollectionViewSource.GetDefaultView(_rowList).SortDescriptions
        .Where(sort => _fileGrid!.Columns.Any(column => column.SortMemberPath.Length > 0 && column.SortMemberPath == sort.PropertyName))
        .Select(sort => new FileWorkspaceSort { Member = sort.PropertyName, Direction = sort.Direction }).ToArray();

    private void CaptureCurrentCollectionSession()
    {
        if (_view != "collection" || _collectionNodeKey is null) return;
        CaptureWorkspaceViewport();
        _collectionSessionDictionary[_collectionNodeKey] = new FileCollectionSession
        {
            CurrentFileId = _currentId, CurrentFilePath = _rowList.FirstOrDefault(row => row.Id == _currentId)?.Source,
            RevealedFileCollectionNodeKey = _revealedFileCollectionNodeKey,
            Filters = _filters, Search = _search.Text, SearchContent = _searchScope.SelectedIndex == 1,
            Category = _category, Extension = ReadExtensionFilter(), Page = _page, IsGrid = _isGrid,
            TableSorts = CaptureWorkspaceSorts(),
            Viewport = (_pendingWorkspaceViewport ?? _workspaceViewport) with { SidebarVertical = 0 }
        };
    }

    private bool RestoreCollectionSession(string nodeKey, double sidebarOffset, bool useHistory)
    {
        FileWorkspaceViewport viewport = new() { SidebarVertical = sidebarOffset };
        FileCollectionSession? session = null;
        bool restored = useHistory && _collectionSessionDictionary.TryGetValue(nodeKey, out session);
        if (restored && session is not null)
        {
            bool missing = ApplyWorkspaceLocation(new FileWorkspaceSession
            {
                View = "collection", CollectionNodeKey = nodeKey,
                CurrentFileId = session.CurrentFileId, CurrentFilePath = session.CurrentFilePath,
                RevealedFileCollectionNodeKey = session.RevealedFileCollectionNodeKey,
                Filters = session.Filters, Search = session.Search, SearchContent = session.SearchContent,
                Category = session.Category, Extension = session.Extension, Page = session.Page, IsGrid = session.IsGrid,
                TableSorts = session.TableSorts
            });
            if (!missing) viewport = NormalizeWorkspaceViewport(session.Viewport ?? new()) with { SidebarVertical = sidebarOffset };
            else _collectionSessionDictionary.Remove(nodeKey);
        }
        // 集合只恢复自己的列表/卡片位置，不让列表刷新把侧栏倒滚到另一个集合的旧位置。
        _workspaceViewport = viewport;
        QueueWorkspaceViewportRestore(viewport);
        return restored;
    }

    private void RestoreWorkspaceSidebarFile()
    {
        if (_currentId is null || _revealedFileCollectionNodeKey is null
            || !_collectionNodeViewDictionary.TryGetValue(_revealedFileCollectionNodeKey, out CollectionBranchState? state)) return;
        ManagedFile? file = _service.Catalog.FindFile(_currentId, includeContent: false);
        if (file is not { IsManaged: true }
            || !IsDirectCollectionMember(state.Node, file.Collections.Select(collection => collection.Id).ToHashSet(StringComparer.Ordinal))) return;
        // 恢复临时定位行，不重新展开手动折叠的节点，也不调用 BringIntoView 覆盖原滚动位置。
        state.LocatedFile = file;
        UpdateCollectionBranches(_collectionTreeRoots, true);
        if (state.View.ChildrenPanel.IsVisible || !_collapsedCollectionNodeKeySet.Contains(state.Node.Key))
            RefreshCollectionFiles(state, append: false, revealFile: file);
        UpdateCollectionFileSelection();
    }

    private void SaveWorkspaceSession()
    {
        CaptureCurrentCollectionSession();
        CaptureWorkspaceViewport();
        var nodeKeySet = FlattenCollectionNodes(_collectionTreeRoots).Select(node => node.Key).ToHashSet(StringComparer.Ordinal);
        foreach (string key in _collectionSessionDictionary.Keys.Where(key => !nodeKeySet.Contains(key)).ToArray())
            _collectionSessionDictionary.Remove(key);
        var session = new FileWorkspaceSession
        {
            View = _view, CollectionNodeKey = _collectionNodeKey, CurrentFileId = _currentId,
            CurrentFilePath = _rowList.FirstOrDefault(row => row.Id == _currentId)?.Source,
            RevealedFileCollectionNodeKey = _revealedFileCollectionNodeKey,
            Filters = _filters, Category = _category, Search = _search.Text,
            SearchContent = _searchScope.SelectedIndex == 1, Extension = ReadExtensionFilter(),
            Page = _page, IsGrid = _isGrid, Viewport = _pendingWorkspaceViewport ?? _workspaceViewport,
            TableSorts = CaptureWorkspaceSorts(),
            CollectionSessions = new Dictionary<string, FileCollectionSession>(_collectionSessionDictionary, StringComparer.Ordinal),
            SidebarFileCounts = _collectionNodeViewDictionary.Values
                .Where(state => state.LoadedFileList.Count > CollectionFileBatchSize || state.RestoreFileCount > CollectionFileBatchSize)
                .ToDictionary(state => state.Node.Key, state => Math.Max(state.LoadedFileList.Count, state.RestoreFileCount), StringComparer.Ordinal)
        };
        Run(() => _service.Store.SetSetting(WorkspaceSessionSetting, session));
    }

    private void WireWorkspaceSessionEvents()
    {
        foreach (FrameworkElement surface in new FrameworkElement[] { _shell.NavigationScroll, _fileListPage })
        {
            // 导航按钮在 NavigateTo/SelectCollectionFile 内先保存 pending，再取消；快速切换不能把尚未应用的位置写成零。
            surface.PreviewMouseDown += (_, e) => { if (e.ChangedButton != MouseButton.Left || !IsCollectionNavigationSource(e.OriginalSource as DependencyObject)) CancelWorkspaceViewportRestore(); };
            surface.PreviewMouseWheel += (_, _) => CancelWorkspaceViewportRestore();
            surface.PreviewKeyDown += (_, e) => { if (!IsCollectionNavigationSource(e.OriginalSource as DependencyObject)) CancelWorkspaceViewportRestore(); };
        }
        // 滚动只更新内存快照；关闭/隐藏时一次写入，避免设置通知造成循环刷新。
        _shell.NavigationScroll.ScrollChanged += (_, _) => CaptureWorkspaceViewport();
        _fileListPage.CardScroll.ScrollChanged += (_, _) => CaptureWorkspaceViewport();
        _fileGrid!.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, _) => CaptureWorkspaceViewport()));
        IsVisibleChanged += (_, e) =>
        {
            if (_isClosed || _isClosingWorkspace) return;
            if (e.NewValue is false && e.OldValue is true)
            {
                SaveWorkspaceSession();
                _hiddenWorkspaceViewport = _pendingWorkspaceViewport ?? _workspaceViewport;
            }
            else if (e.NewValue is true && _hiddenWorkspaceViewport is { } viewport)
            {
                _hiddenWorkspaceViewport = null;
                QueueWorkspaceViewportRestore(viewport);
            }
        };
    }

    private void CaptureWorkspaceViewport()
    {
        if (_pendingWorkspaceViewport is not null || _isApplyingWorkspaceViewport || _isRefreshing || _isClosed) return;
        FileWorkspaceViewport viewport = _workspaceViewport;
        if (_shell.NavigationScroll.ViewportHeight > 0)
            viewport = viewport with { SidebarVertical = _shell.NavigationScroll.VerticalOffset };
        ScrollViewer? listScroll = FindWorkspaceScrollViewer(_fileGrid);
        if (!_isGrid && listScroll is { ViewportHeight: > 0 })
            viewport = viewport with { ListVertical = listScroll.VerticalOffset, ListHorizontal = listScroll.HorizontalOffset };
        if (_isGrid && _fileListPage.CardScroll.ViewportHeight > 0)
            viewport = viewport with { CardVertical = _fileListPage.CardScroll.VerticalOffset };
        _workspaceViewport = viewport;
    }

    private void QueueWorkspaceViewportRestore(FileWorkspaceViewport viewport)
    {
        _pendingWorkspaceViewport = NormalizeWorkspaceViewport(viewport);
        _workspaceViewportVersion++;
        _shell.LayoutUpdated -= OnWorkspaceRestoreLayoutUpdated;
        _shell.LayoutUpdated += OnWorkspaceRestoreLayoutUpdated;
        ScheduleWorkspaceViewportRestore();
    }

    private void OnWorkspaceRestoreLayoutUpdated(object? sender, EventArgs e) => ScheduleWorkspaceViewportRestore();

    private void ScheduleWorkspaceViewportRestore()
    {
        if (_pendingWorkspaceViewport is null || _workspaceViewportQueued || _isApplyingWorkspaceViewport || _isClosed) return;
        _workspaceViewportQueued = true;
        int version = _workspaceViewportVersion;
        Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() =>
        {
            _workspaceViewportQueued = false;
            if (_isClosed || version != _workspaceViewportVersion) { ScheduleWorkspaceViewportRestore(); return; }
            ApplyWorkspaceViewportRestore();
        }));
    }

    private void ApplyWorkspaceViewportRestore()
    {
        if (_pendingWorkspaceViewport is not { } viewport || _shell.NavigationScroll.ViewportHeight <= 0) return;
        ScrollViewer? listScroll = FindWorkspaceScrollViewer(_fileGrid);
        bool filePage = _workspace.Children.Contains(_fileListPage) && _rowList.Count > 0;
        if (filePage && (_isGrid ? _fileListPage.CardScroll.ViewportHeight <= 0 : listScroll is not { ViewportHeight: > 0 })) return;
        _isApplyingWorkspaceViewport = true;
        try
        {
            _shell.NavigationScroll.ScrollToVerticalOffset(viewport.SidebarVertical);
            if (filePage && _isGrid) _fileListPage.CardScroll.ScrollToVerticalOffset(viewport.CardVertical);
            else if (filePage && listScroll is not null)
            {
                listScroll.ScrollToVerticalOffset(viewport.ListVertical);
                listScroll.ScrollToHorizontalOffset(viewport.ListHorizontal);
            }
            _shell.UpdateLayout();
            _workspaceViewport = viewport;
            _pendingWorkspaceViewport = null;
            _shell.LayoutUpdated -= OnWorkspaceRestoreLayoutUpdated;
        }
        finally { _isApplyingWorkspaceViewport = false; }
        CaptureWorkspaceViewport();
    }

    private void CancelWorkspaceViewportRestore()
    {
        _workspaceViewportVersion++;
        _pendingWorkspaceViewport = null;
        _hiddenWorkspaceViewport = null;
        _shell.LayoutUpdated -= OnWorkspaceRestoreLayoutUpdated;
    }

    private static bool IsCollectionNavigationSource(DependencyObject? source)
    {
        if (FindAncestor<Button>(source)?.Tag is not string tag) return false;
        return tag.StartsWith("CollectionTreeSelect:", StringComparison.Ordinal) || tag.StartsWith("CollectionTreeFile:", StringComparison.Ordinal)
            || tag is "inbox" or "all" or "starred" or "recent" or "rules" or "duplicates" or "locations" or "desktop-folders";
    }

    private static ScrollViewer? FindWorkspaceScrollViewer(DependencyObject? parent)
    {
        if (parent is null) return null;
        if (parent is ScrollViewer scroll) return scroll;
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
            if (FindWorkspaceScrollViewer(VisualTreeHelper.GetChild(parent, index)) is { } child) return child;
        return null;
    }

    private static FileWorkspaceViewport NormalizeWorkspaceViewport(FileWorkspaceViewport viewport) => new()
    {
        ListVertical = NormalizeScrollOffset(viewport.ListVertical), ListHorizontal = NormalizeScrollOffset(viewport.ListHorizontal),
        CardVertical = NormalizeScrollOffset(viewport.CardVertical), SidebarVertical = NormalizeScrollOffset(viewport.SidebarVertical)
    };

    private static double NormalizeScrollOffset(double value) => double.IsFinite(value) && value >= 0 ? value : 0;
}

/// <summary>本机文件浏览会话；不保存批量勾选或待执行的文件操作。</summary>
internal sealed record FileWorkspaceSession
{
    public string View { get; init; } = "inbox";
    public string? CollectionNodeKey { get; init; }
    public string? CurrentFileId { get; init; }
    public string? CurrentFilePath { get; init; }
    public string? RevealedFileCollectionNodeKey { get; init; }
    public FileQuery? Filters { get; init; }
    public string Category { get; init; } = "all";
    public string Search { get; init; } = "";
    public bool SearchContent { get; init; }
    public string? Extension { get; init; }
    public int Page { get; init; }
    public bool IsGrid { get; init; }
    public FileWorkspaceViewport? Viewport { get; init; }
    public Dictionary<string, int>? SidebarFileCounts { get; init; }
    public FileWorkspaceSort[]? TableSorts { get; init; }
    public Dictionary<string, FileCollectionSession>? CollectionSessions { get; init; }
}

/// <summary>按集合身份独立保存的浏览位置；侧栏滚动属于全局会话。</summary>
internal sealed record FileCollectionSession
{
    public string? CurrentFileId { get; init; }
    public string? CurrentFilePath { get; init; }
    public string? RevealedFileCollectionNodeKey { get; init; }
    public FileQuery? Filters { get; init; }
    public string Search { get; init; } = "";
    public bool SearchContent { get; init; }
    public string Category { get; init; } = "all";
    public string? Extension { get; init; }
    public int Page { get; init; }
    public bool IsGrid { get; init; }
    public FileWorkspaceSort[]? TableSorts { get; init; }
    public FileWorkspaceViewport? Viewport { get; init; }
}

/// <summary>列表列头排序，顺序与当前 CollectionView 一致。</summary>
internal sealed record FileWorkspaceSort
{
    public string Member { get; init; } = "";
    public ListSortDirection Direction { get; init; }
}

/// <summary>各滚动容器的原生偏移；DataGrid 保持其逻辑滚动单位。</summary>
internal sealed record FileWorkspaceViewport
{
    public double ListVertical { get; init; }
    public double ListHorizontal { get; init; }
    public double CardVertical { get; init; }
    public double SidebarVertical { get; init; }
}
