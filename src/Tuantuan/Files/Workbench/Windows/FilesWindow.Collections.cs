using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using System.Text.Json;
using Tuantuan.Files.Views;

namespace Tuantuan.Files;

internal sealed partial class FilesWindow
{
    private const string CollectionTreeCollapsedSetting = "files.collection-tree.collapsed.v1";
    private const string CollectionTreeKnownNodesSetting = "files.collection-tree.known-nodes.v1";
    private const int CollectionFileBatchSize = 50;
    private readonly HashSet<string> _collapsedCollectionNodeKeySet = new(StringComparer.Ordinal);
    private readonly HashSet<string> _knownCollectionNodeKeySet = new(StringComparer.Ordinal);
    private IReadOnlyList<FileCollectionTreeNode> _collectionTreeRoots = [];
    private FileCollectionTreeNode? _selectedCollectionNode;
    private string? _collectionNodeKey;
    private bool _revealCollectionSelection;
    private string? _revealedFileCollectionNodeKey;
    private string _collectionTreeSignature = "";
    private readonly Dictionary<string, CollectionBranchState> _collectionNodeViewDictionary = new(StringComparer.Ordinal);

    private void RestoreCollectionExpansionState() => Run(() =>
    {
        string[] collapsedKeys = _service.Store.GetSetting<string[]>(CollectionTreeCollapsedSetting, []);
        _collapsedCollectionNodeKeySet.UnionWith(collapsedKeys.Where(key => !string.IsNullOrWhiteSpace(key)));
        string[] knownKeys = _service.Store.GetSetting<string[]>(CollectionTreeKnownNodesSetting, []);
        _knownCollectionNodeKeySet.UnionWith(knownKeys.Where(key => !string.IsNullOrWhiteSpace(key)));
    });

    private void SaveCollectionExpansionState() => Run(() =>
    {
        _service.Store.SetSetting(CollectionTreeCollapsedSetting, _collapsedCollectionNodeKeySet.Order(StringComparer.Ordinal).ToArray());
        _service.Store.SetSetting(CollectionTreeKnownNodesSetting, _knownCollectionNodeKeySet.Order(StringComparer.Ordinal).ToArray());
    });

    private void RefreshCollectionTree()
    {
        _collectionTreeRoots = _service.LoadCollectionTree();
        foreach (FileCollectionTreeNode node in FlattenCollectionNodes(_collectionTreeRoots))
        {
            // 原有父级的展开习惯保持不变；首次出现的叶级只展示集合，用户展开后才读取文件。
            if (_knownCollectionNodeKeySet.Add(node.Key) && node.Children.Count == 0)
                _collapsedCollectionNodeKeySet.Add(node.Key);
        }
        _selectedCollectionNode = null;
        if (_view != "collection" || _collectionNodeKey is null) return;
        var pendingNodeStack = new Stack<FileCollectionTreeNode>(_collectionTreeRoots);
        while (pendingNodeStack.TryPop(out FileCollectionTreeNode? node))
        {
            if (node.Key == _collectionNodeKey) { _selectedCollectionNode = node; break; }
            foreach (FileCollectionTreeNode child in node.Children) pendingNodeStack.Push(child);
        }
        if (_selectedCollectionNode is null)
        {
            // 当前分支已经不存在，清除旧选择后回到全部，避免空范围被当成无限制的批量操作。
            _view = "all"; _collectionId = null; _collectionNodeKey = null; _currentId = null; _page = 0;
            SetFileSelectionMode(false);
        }
        else if (_revealCollectionSelection)
        {
            int collapsedCount = _collapsedCollectionNodeKeySet.Count;
            foreach (FileCollectionTreeNode root in _collectionTreeRoots) RevealCollectionBranch(root, _collectionNodeKey);
            if (_collapsedCollectionNodeKeySet.Count != collapsedCount) SaveCollectionExpansionState();
        }
        _revealCollectionSelection = false;
    }

    private bool RevealCollectionBranch(FileCollectionTreeNode node, string selectedKey)
    {
        bool containsSelection = node.Key == selectedKey;
        foreach (FileCollectionTreeNode child in node.Children) containsSelection |= RevealCollectionBranch(child, selectedKey);
        if (containsSelection) _collapsedCollectionNodeKeySet.Remove(node.Key);
        return containsSelection;
    }

    private void RenderCollectionNodes()
    {
        _collectionTreeSignature = JsonSerializer.Serialize(_collectionTreeRoots);
        var activeKeySet = new HashSet<string>(StringComparer.Ordinal);
        SynchronizeCollectionBranches(_shell.CollectionNodes, _collectionTreeRoots, 0, activeKeySet);
        foreach (string key in _collectionNodeViewDictionary.Keys.Where(key => !activeKeySet.Contains(key)).ToArray())
            _collectionNodeViewDictionary.Remove(key);
        UpdateCollectionBranches(_collectionTreeRoots, true);
    }

    private void SynchronizeCollectionBranches(StackPanel panel, IReadOnlyList<FileCollectionTreeNode> nodes, int depth, HashSet<string> activeKeySet)
    {
        var desiredViewList = new List<UIElement>();
        foreach (FileCollectionTreeNode node in nodes)
        {
            activeKeySet.Add(node.Key);
            if (!_collectionNodeViewDictionary.TryGetValue(node.Key, out CollectionBranchState? state))
            {
                state = CreateCollectionTreeBranch(node);
                _collectionNodeViewDictionary.Add(node.Key, state);
            }
            state.Node = node; state.Depth = depth;
            UpdateCollectionNodeContent(state);
            SynchronizeCollectionBranches(state.View.CollectionsPanel, node.Children, depth + 1, activeKeySet);
            desiredViewList.Add(state.View);
        }
        SynchronizeCollectionPanel(panel, desiredViewList);
    }

    private CollectionBranchState CreateCollectionTreeBranch(FileCollectionTreeNode node)
    {
        var view = new CollectionNodeView();
        var state = new CollectionBranchState(node, view);
        _restoredCollectionFileCounts.Remove(node.Key, out int restoredFileCount);
        state.RestoreFileCount = Math.Clamp(restoredFileCount, 0, node.Collection?.FileCount ?? 0);
        view.SelectButton.Tag = "CollectionTreeSelect:" + node.Key;
        view.SelectButton.Click += (_, e) => { e.Handled = true; NavigateTo(node.Key); };
        FileUi.SetThemeBrush(view.Dot, System.Windows.Controls.Control.BackgroundProperty, node.Collection is null ? FileUi.Brush("#C9B5A3") : GetCollectionColor(node.Collection.Id));
        var menu = new ContextMenu
        {
            Style = (Style)view.FindResource("Files.IntakeMenu"),
            ItemContainerStyle = (Style)view.FindResource("Files.IntakeMenuItem")
        };
        var moveItem = new MenuItem { Header = "移入其他集合…", Tag = "move-collection", ToolTip = "仅调整团团内分类，原文件和文件夹位置不变" };
        var desktopItem = new MenuItem { Header = "加入桌面", Tag = "add-to-desktop", ToolTip = "以桌面文件夹显示这个集合，原文件位置不变" };
        var removeDesktopItem = new MenuItem
        {
            Header = "从桌面移除", Tag = "remove-from-desktop", Visibility = Visibility.Collapsed,
            ToolTip = "仅取消桌面显示，保留收纳记录和原文件"
        };
        desktopItem.Click += (_, _) => Run(() =>
        {
            AddCollectionToDesktop(state.Node.Key);
            UpdateCollectionDesktopMenu(desktopItem, removeDesktopItem, state.Node.Key);
        });
        removeDesktopItem.Click += (_, _) => Run(() =>
        {
            RemoveCollectionFromDesktop(state.Node.Key);
            UpdateCollectionDesktopMenu(desktopItem, removeDesktopItem, state.Node.Key);
        });
        menu.Opened += (_, _) => Run(() => UpdateCollectionDesktopMenu(desktopItem, removeDesktopItem, state.Node.Key));
        moveItem.Click += (_, _) => ShowMoveCollectionDialog(state.Node);
        var promoteItem = new MenuItem { Header = "设为顶层集合", Tag = "promote-root" };
        promoteItem.Click += (_, _) => PromoteCollectionToRoot(state.Node);
        var addChildItem = new MenuItem { Header = "新建子集合…", Tag = "new-subcollection" };
        addChildItem.Click += (_, _) => CreateChildCollectionForNode(state.Node);
        var rename = new MenuItem { Header = "重命名集合", Tag = "rename-collection" };
        rename.Click += (_, _) => { if (state.Node.Collection is FileCollection current) EditCollection(current, state.Node.Name); };
        var delete = new MenuItem { Header = "删除集合（保留文件）", Tag = "delete-collection" };
        delete.Click += (_, _) => { if (state.Node.Collection is FileCollection current) DeleteCollection(current); };
        menu.Items.Add(desktopItem);
        menu.Items.Add(removeDesktopItem);
        menu.Items.Add(moveItem);
        menu.Items.Add(promoteItem);
        menu.Items.Add(addChildItem);
        menu.Items.Add(rename);
        menu.Items.Add(delete);
        view.SelectButton.ContextMenuOpening += (_, _) =>
        {
            promoteItem.Visibility = state.Depth > 0 ? Visibility.Visible : Visibility.Collapsed;
            bool hasRealCollection = state.Node.Collection is not null;
            rename.Visibility = hasRealCollection ? Visibility.Visible : Visibility.Collapsed;
            delete.Visibility = hasRealCollection ? Visibility.Visible : Visibility.Collapsed;
        };
        view.SelectButton.ContextMenu = menu;
        view.ToggleButton.Tag = "CollectionTreeToggle:" + node.Key;
        view.ToggleButton.Click += (_, e) =>
        {
            e.Handled = true;
            if (!_collapsedCollectionNodeKeySet.Add(node.Key)) _collapsedCollectionNodeKeySet.Remove(node.Key);
            Run(() => UpdateCollectionBranches(_collectionTreeRoots, true));
            SaveCollectionExpansionState();
        };
        view.MoreFilesButton.Tag = "CollectionTreeMore:" + node.Key;
        view.MoreFilesButton.Click += (_, e) => { e.Handled = true; Run(() => RefreshCollectionFiles(state, append: true)); };
        return state;
    }

    private void UpdateCollectionNodeContent(CollectionBranchState state)
    {
        FileCollectionTreeNode node = state.Node;
        CollectionNodeView view = state.View;
        double indent = Math.Min(state.Depth, 7) * 12;
        long revision = Volatile.Read(ref _catalogRevision);
        string scopeSignature = string.Join('\n', node.CollectionIds);
        if (state.CountRevision != revision || state.CountScopeSignature != scopeSignature)
        {
            int count = node.CollectionIds.Count == 1 && node.Collection is not null ? node.Collection.FileCount
                : _service.Catalog.CountFiles(new FileQuery { CollectionIds = node.CollectionIds });
            state.Count = count; state.CountRevision = revision; state.CountScopeSignature = scopeSignature;
        }
        view.NameText.Text = node.Name; view.CountText.Text = state.Count.ToString();
        view.SelectButton.ToolTip = node.FullName;
        view.SelectButton.Padding = new Thickness(29 + indent, 4, 10, 4);
        view.ToggleButton.Margin = new Thickness(6 + indent, 0, 0, 0);
        view.ToggleButton.Visibility = node.Children.Count > 0 || node.Collection?.FileCount > 0 ? Visibility.Visible : Visibility.Collapsed;
        view.MoreFilesButton.Margin = new Thickness(41 + indent, 0, 4, 4);
        AutomationProperties.SetName(view.SelectButton, $"{node.Name}，{state.Count} 个文件");
    }

    private void UpdateCollectionBranches(IReadOnlyList<FileCollectionTreeNode> nodes, bool ancestorsExpanded)
    {
        foreach (FileCollectionTreeNode node in nodes)
        {
            CollectionBranchState state = _collectionNodeViewDictionary[node.Key];
            UpdateCollectionNodeAppearance(node, state.View);
            bool expanded = ancestorsExpanded && !_collapsedCollectionNodeKeySet.Contains(node.Key);
            if (expanded) RefreshCollectionFiles(state, append: false);
            UpdateCollectionBranches(node.Children, expanded);
        }
    }

    private void UpdateCollectionNodeAppearance(FileCollectionTreeNode node, CollectionNodeView view)
    {
        bool selected = _view == "collection" && _collectionNodeKey == node.Key;
        FileUi.SetThemeBrush(view.SelectButton, System.Windows.Controls.Control.BackgroundProperty, selected ? FileUi.Brush("#FFFFFF") : Brushes.Transparent);
        FileUi.SetThemeBrush(view.SelectButton, System.Windows.Controls.Control.BorderBrushProperty, selected ? FileUi.Line : Brushes.Transparent);
        FileUi.SetThemeBrush(view.NameText, System.Windows.Controls.Control.ForegroundProperty, selected ? FileUi.Ink : FileUi.Muted);
        view.NameText.FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal;
        bool expanded = !_collapsedCollectionNodeKeySet.Contains(node.Key);
        view.ChildrenPanel.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
        view.ToggleIcon.Kind = expanded ? "chevron" : "chevron-right";
        view.ToggleButton.ToolTip = (expanded ? "折叠“" : "展开“") + node.Name + "”";
        AutomationProperties.SetName(view.ToggleButton, view.ToggleButton.ToolTip.ToString());
    }

    private static FileQuery CreateCollectionFileQuery(FileCollectionTreeNode node) => new()
    {
        CollectionId = node.Collection!.Id,
        ExcludeCollectionIds = node.CollectionIds.Where(id => id != node.Collection.Id).ToArray(),
        SortBy = "name", Descending = false, Limit = CollectionFileBatchSize + 1
    };

    private void RefreshCollectionFiles(CollectionBranchState state, bool append, ManagedFile? revealFile = null)
    {
        FileCollectionTreeNode node = state.Node;
        long revision = Volatile.Read(ref _catalogRevision);
        string scopeSignature = state.Depth + "|" + string.Join('\n', node.CollectionIds);
        bool stale = state.FilesRevision != revision || state.FilesScopeSignature != scopeSignature;
        bool locationChanged = revealFile is not null || state.LocatedFile is not null && state.LocatedFile.Id != _currentId;
        if (revealFile is not null) state.LocatedFile = revealFile;
        if (state.LocatedFile?.Id != _currentId) state.LocatedFile = null;
        if (!append && !stale && !locationChanged) return;

        int previousCount = state.LoadedFileList.Count;
        int requestedCount = Math.Max(CollectionFileBatchSize, Math.Max(previousCount, state.RestoreFileCount));
        if (append) requestedCount += CollectionFileBatchSize;
        if (stale) state.LoadedFileList.Clear();
        if (node.Collection is null || node.Collection.FileCount == 0)
        {
            state.LoadedFileList.Clear(); state.HasMoreFiles = false;
        }
        else
        {
            FileQuery query = CreateCollectionFileQuery(node);
            while (state.LoadedFileList.Count < requestedCount)
            {
                IReadOnlyList<ManagedFile> batch = _service.Catalog.LoadFiles(query with { Offset = state.LoadedFileList.Count });
                state.HasMoreFiles = batch.Count > CollectionFileBatchSize;
                state.LoadedFileList.AddRange(batch.Take(CollectionFileBatchSize));
                if (!state.HasMoreFiles) break;
            }
        }
        state.FilesRevision = revision; state.FilesScopeSignature = scopeSignature;
        state.RestoreFileCount = 0;

        if (state.LocatedFile is ManagedFile locatedFile)
        {
            ManagedFile? current = stale ? _service.Catalog.FindFile(locatedFile.Id, includeContent: false) : locatedFile;
            state.LocatedFile = current is { IsManaged: true }
                && IsDirectCollectionMember(node, current.Collections.Select(collection => collection.Id).ToHashSet(StringComparer.Ordinal))
                && !state.LoadedFileList.Any(file => file.Id == current.Id) ? current : null;
        }
        IEnumerable<ManagedFile> displayedFiles = state.LoadedFileList;
        if (state.LocatedFile is not null) displayedFiles = displayedFiles.Append(state.LocatedFile);
        var visibleIdSet = new HashSet<string>(StringComparer.Ordinal);
        var desiredViewList = new List<UIElement>();
        foreach (ManagedFile file in displayedFiles)
        {
            visibleIdSet.Add(file.Id);
            if (!state.FileViewDictionary.TryGetValue(file.Id, out CollectionFileView? fileView))
            {
                fileView = new CollectionFileView();
                fileView.SelectButton.Tag = "CollectionTreeFile:" + node.Key + ":" + file.Id;
                string fileId = file.Id;
                fileView.SelectButton.Click += (_, e) => { e.Handled = true; Run(() => SelectCollectionFile(node.Key, fileId)); };
                fileView.OpenRequested += (_, _) => { if (!_isClosed) Run(() => _service.OpenFile(fileId)); };
                CollectionFileView targetView = fileView;
                fileView.SelectButton.ContextMenuOpening += (_, e) =>
                {
                    e.Handled = true;
                    Run(() => e.Handled = !PrepareCollectionFileMenu(targetView, fileId));
                };
                state.FileViewDictionary.Add(file.Id, fileView);
            }
            if (fileView.DataContext is FileRow row) row.Update(file, null, []);
            else fileView.DataContext = new FileRow(this, file, null, []);
            fileView.NameText.Text = file.Name;
            fileView.SelectButton.ToolTip = file.Path;
            fileView.SelectButton.Padding = new Thickness(41 + Math.Min(state.Depth, 7) * 12, 3, 8, 3);
            AutomationProperties.SetName(fileView.SelectButton, $"{file.Name}，单击定位，双击打开文件");
            desiredViewList.Add(fileView);
        }
        foreach (string id in state.FileViewDictionary.Keys.Where(id => !visibleIdSet.Contains(id)).ToArray()) state.FileViewDictionary.Remove(id);
        SynchronizeCollectionPanel(state.View.FilesPanel, desiredViewList);
        state.View.MoreFilesButton.Visibility = state.HasMoreFiles ? Visibility.Visible : Visibility.Collapsed;
    }

    private bool PrepareCollectionFileMenu(CollectionFileView view, string fileId)
    {
        if (_isClosed) return false;
        ManagedFile? file = _service.Catalog.FindFile(fileId, includeContent: false);
        if (file is not { IsManaged: true }) { _service.Notify("这份文件已移除收纳。", true); return false; }
        if (view.DataContext is FileRow row) row.Update(file, null, []);
        else view.DataContext = new FileRow(this, file, null, []);
        view.NameText.Text = file.Name;
        view.SelectButton.ToolTip = file.Path;
        view.EnsureFileMenu();
        return true;
    }

    private void UpdateCollectionFileSelection()
    {
        foreach (CollectionBranchState state in _collectionNodeViewDictionary.Values)
        {
            // 临时定位行不计入分页；切换当前文件后移除，正常加载到该身份时会自动合并。
            if (state.LocatedFile is ManagedFile locatedFile && locatedFile.Id != _currentId)
            {
                state.LocatedFile = null;
                if (state.FileViewDictionary.Remove(locatedFile.Id, out CollectionFileView? locatedView))
                    state.View.FilesPanel.Children.Remove(locatedView);
            }
            foreach (CollectionFileView view in state.FileViewDictionary.Values)
                if (view.DataContext is FileRow row) row.NotifySelectionChanged();
        }
    }

    private static bool IsDirectCollectionMember(FileCollectionTreeNode node, IReadOnlySet<string> membershipIds) =>
        node.Collection is not null && membershipIds.Contains(node.Collection.Id)
        && !node.CollectionIds.Any(id => id != node.Collection.Id && membershipIds.Contains(id));

    private void RevealCurrentCollectionFile(string? preferredNodeKey = null)
    {
        CancelWorkspaceViewportRestore();
        // 仅主动选择/定位时展开；后台刷新只更新高亮，保留用户手动折叠的状态。
        UpdateCollectionFileSelection();
        if (_isClosed || _currentId is null) return;
        ManagedFile? file = _service.Catalog.FindFile(_currentId, includeContent: false);
        if (file is not { IsManaged: true }) return;
        var membershipIdSet = new HashSet<string>(file.Collections.Select(collection => collection.Id), StringComparer.Ordinal);
        FileCollectionTreeNode[] candidateArray = FlattenCollectionNodes(_collectionTreeRoots)
            .Where(node => IsDirectCollectionMember(node, membershipIdSet)).ToArray();
        preferredNodeKey ??= _collectionNodeKey;
        FileCollectionTreeNode? preferredNode = FlattenCollectionNodes(_collectionTreeRoots).FirstOrDefault(node => node.Key == preferredNodeKey);
        FileCollectionTreeNode? targetNode = candidateArray.FirstOrDefault(node => node.Key == preferredNodeKey)
            ?? candidateArray.FirstOrDefault(node => node.Key == _revealedFileCollectionNodeKey
                && (preferredNode is null || preferredNode.CollectionIds.Contains(node.Collection!.Id)))
            ?? candidateArray.FirstOrDefault(node => preferredNode?.CollectionIds.Contains(node.Collection!.Id) == true)
            ?? candidateArray.FirstOrDefault();
        _revealedFileCollectionNodeKey = targetNode?.Key;
        if (targetNode is null || !_collectionNodeViewDictionary.TryGetValue(targetNode.Key, out CollectionBranchState? state)) return;

        int collapsedCount = _collapsedCollectionNodeKeySet.Count;
        foreach (FileCollectionTreeNode root in _collectionTreeRoots) RevealCollectionBranch(root, targetNode.Key);
        RefreshCollectionFiles(state, append: false, revealFile: file);
        UpdateCollectionBranches(_collectionTreeRoots, true);
        UpdateCollectionFileSelection();
        if (_collapsedCollectionNodeKeySet.Count != collapsedCount) SaveCollectionExpansionState();

        if (state.FileViewDictionary.TryGetValue(file.Id, out CollectionFileView? fileView))
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
            {
                // 快搜可能先定位再显示窗口；等布局完成滚入视野，不抢焦点或恢复已取消的选择。
                if (!_isClosed && _currentId == file.Id && _revealedFileCollectionNodeKey == targetNode.Key && fileView.IsVisible)
                    fileView.SelectButton.BringIntoView();
            }));
    }

    private void SelectCollectionFile(string nodeKey, string fileId)
    {
        if (!_collectionNodeViewDictionary.TryGetValue(nodeKey, out CollectionBranchState? state) || !SaveNoteDraft()) return;
        CaptureCurrentCollectionSession();
        CancelWorkspaceViewportRestore();
        var query = new FileQuery { CollectionIds = state.Node.CollectionIds, SortBy = _filters.SortBy, Descending = _filters.Descending };
        int offset = _service.Catalog.FindFileOffset(query, fileId);
        if (offset < 0) { RefreshWorkspace(); _service.Notify("这份文件已不在当前集合中。"); return; }
        _selectionVersion++;
        bool wasRefreshing = _isRefreshing;
        _isRefreshing = true;
        try
        {
            _view = "collection"; _collectionId = state.Node.Collection?.Id; _collectionNodeKey = nodeKey;
            _selectedCollectionNode = state.Node; _currentId = fileId; _page = offset / 200;
            _filters = new FileQuery { SortBy = query.SortBy, Descending = query.Descending };
            _category = "all"; _search.Text = ""; _typeFilter.SelectedIndex = 0; _typeFilter.Text = "全部类型"; _searchScope.SelectedIndex = 0;
            _revealCollectionSelection = true;
            SetFileSelectionMode(false);
        }
        finally { _isRefreshing = wasRefreshing; }
        _searchTimer.Stop(); _refreshTimer.Stop();
        RefreshWorkspace();
        RevealCurrentCollectionFile(nodeKey);
        FileRow? row = _rowList.FirstOrDefault(row => row.Id == fileId);
        if (row is not null) _fileGrid?.ScrollIntoView(row);
    }

    private static IEnumerable<FileCollectionTreeNode> FlattenCollectionNodes(IEnumerable<FileCollectionTreeNode> nodes)
    {
        foreach (FileCollectionTreeNode node in nodes)
        {
            yield return node;
            foreach (FileCollectionTreeNode child in FlattenCollectionNodes(node.Children)) yield return child;
        }
    }

    private static void SynchronizeCollectionPanel(StackPanel panel, IReadOnlyList<UIElement> desiredViews)
    {
        for (int index = 0; index < desiredViews.Count; index++)
        {
            UIElement view = desiredViews[index];
            if (index < panel.Children.Count && ReferenceEquals(panel.Children[index], view)) continue;
            if (LogicalTreeHelper.GetParent(view) is Panel oldParent) oldParent.Children.Remove(view);
            panel.Children.Insert(index, view);
        }
        while (panel.Children.Count > desiredViews.Count) panel.Children.RemoveAt(panel.Children.Count - 1);
    }

    private sealed class CollectionBranchState(FileCollectionTreeNode node, CollectionNodeView view)
    {
        internal FileCollectionTreeNode Node { get; set; } = node;
        internal CollectionNodeView View { get; } = view;
        internal int Depth { get; set; }
        internal int Count { get; set; }
        internal long CountRevision { get; set; } = -1;
        internal string CountScopeSignature { get; set; } = "";
        internal long FilesRevision { get; set; } = -1;
        internal string FilesScopeSignature { get; set; } = "";
        internal bool HasMoreFiles { get; set; }
        internal int RestoreFileCount { get; set; }
        internal List<ManagedFile> LoadedFileList { get; } = [];
        internal ManagedFile? LocatedFile { get; set; }
        internal Dictionary<string, CollectionFileView> FileViewDictionary { get; } = new(StringComparer.Ordinal);
    }
}
