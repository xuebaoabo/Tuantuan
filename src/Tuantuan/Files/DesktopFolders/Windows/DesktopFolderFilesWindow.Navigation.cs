using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Tuantuan.Files;

public partial class DesktopFolderFilesWindow
{
    #region 目录范围与路径导航

    private string _currentNodeKey = "";
    private IReadOnlyList<string> _navigationAncestorKeys = [];
    private IReadOnlyList<FileCollectionTreeNode> _navigationPath = [];
    private readonly ObservableCollection<FolderRow> _folderRowList = [];
    private string _breadcrumbSignature = "";

    internal string CurrentNodeKey => _currentNodeKey;

    /// <summary>仅在当前桌面文件夹的子树内导航；其他根、已移除节点和繁忙状态返回 false。</summary>
    internal bool NavigateToFolder(string nodeKey)
    {
        if (_service is null || IsClosed || _isExecuting || string.IsNullOrWhiteSpace(nodeKey)) return false;
        try
        {
            FileCollectionTreeNode? root = LoadRootNode();
            FileCollectionTreeNode? target = root is null ? null : FlattenNodes([root]).FirstOrDefault(node => node.Key == nodeKey);
            if (target is null) return false;
            if (target.Key == _currentNodeKey) return true;
            CaptureFolderViewSession();
            _currentNodeKey = target.Key;
            _renderSignature = "";
            _isRefreshing = true;
            try
            {
                FileCards.SelectedItem = null;
                FolderCards.SelectedItem = null;
                ApplyFolderViewSession(_currentNodeKey);
            }
            finally { _isRefreshing = false; }
            RefreshFolder();
            return true;
        }
        catch (Exception exception) { ReportError(exception); return false; }
    }

    private FileCollectionTreeNode? LoadRootNode()
    {
        _collectionTree = _service?.LoadCollectionTree() ?? [];
        return FlattenNodes(_collectionTree).FirstOrDefault(node => node.Key == NodeKey);
    }

    private FileCollectionTreeNode? ResolveCurrentNode()
    {
        FileCollectionTreeNode? root = LoadRootNode();
        if (root is null) return null;
        Dictionary<string, FileCollectionTreeNode> nodeDictionary = FlattenNodes([root]).ToDictionary(node => node.Key, StringComparer.Ordinal);
        if (!nodeDictionary.TryGetValue(_currentNodeKey, out FileCollectionTreeNode? current))
        {
            // 保存的节点可能已被删除或移出根范围，只向仍存在于根子树中的祖先回退。
            current = _navigationAncestorKeys.Reverse().Where(nodeDictionary.ContainsKey).Select(key => nodeDictionary[key]).FirstOrDefault() ?? root;
            if (_node is not null) CaptureFolderViewSession();
            _currentNodeKey = current.Key;
            _renderSignature = "";
            ApplyFolderViewSession(current.Key);
        }
        var pathList = new List<FileCollectionTreeNode>();
        _ = FindNodePath(root, current.Key, pathList);
        _navigationPath = pathList;
        _navigationAncestorKeys = pathList.Select(node => node.Key).ToArray();
        return current;
    }

    private static bool FindNodePath(FileCollectionTreeNode node, string key, List<FileCollectionTreeNode> pathList)
    {
        pathList.Add(node);
        if (node.Key == key) return true;
        foreach (FileCollectionTreeNode child in node.Children)
            if (FindNodePath(child, key, pathList)) return true;
        pathList.RemoveAt(pathList.Count - 1);
        return false;
    }

    private static FileQuery CreateFolderQuery(FileCollectionTreeNode node, string search)
    {
        if (search.Length > 0)
            return new FileQuery { CollectionIds = node.CollectionIds, Search = search, SortBy = "name", Descending = false, Limit = PageSize };

        // 导入时祖先集合也可能引用同一文件；按侧栏语义排除后代成员，避免在父目录重复列出。
        return new FileQuery
        {
            CollectionId = node.Collection?.Id,
            CollectionIds = node.Collection is null ? node.CollectionIds : [],
            ExcludeCollectionIds = node.Children.SelectMany(child => child.CollectionIds).Distinct(StringComparer.Ordinal).ToArray(),
            SortBy = "name", Descending = false, Limit = PageSize
        };
    }

    private void UpdateFolderNavigation()
    {
        if (_node is null || _service is null) return;
        if (FolderCards.ItemsSource is null) FolderCards.ItemsSource = _folderRowList;
        string? selectedFolderKey = (FolderCards.SelectedItem as FolderRow)?.Key;
        Dictionary<string, FolderRow> existingRows = _folderRowList.ToDictionary(row => row.Key, StringComparer.Ordinal);
        var desiredRows = new List<FolderRow>(_node.Children.Count);
        foreach (FileCollectionTreeNode child in _node.Children)
        {
            int count = child.CollectionIds.Count == 0 ? 0 : _service.Catalog.CountFiles(new FileQuery { CollectionIds = child.CollectionIds });
            string summary = child.Children.Count == 0 ? $"{count} 份文件" : $"{child.Children.Count} 个文件夹 · {count} 份文件";
            string badgeText = child.Children.Count > 0 && count == 0 ? $"{child.Children.Count} 目录" : $"{count} 项";
            if (existingRows.TryGetValue(child.Key, out FolderRow? row)) row.Update(child, summary, badgeText);
            else row = new FolderRow(child, summary, badgeText);
            desiredRows.Add(row);
        }
        for (int index = 0; index < desiredRows.Count; index++)
        {
            FolderRow row = desiredRows[index];
            int existingIndex = _folderRowList.IndexOf(row);
            if (existingIndex < 0) _folderRowList.Insert(index, row);
            else if (existingIndex != index) _folderRowList.Move(existingIndex, index);
        }
        while (_folderRowList.Count > desiredRows.Count) _folderRowList.RemoveAt(_folderRowList.Count - 1);
        FolderCards.SelectedItem = _folderRowList.FirstOrDefault(row => row.Key == selectedFolderKey);
        FolderSection.Visibility = _folderRowList.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        FolderCountText.Text = $"{_folderRowList.Count} 个文件夹";
        UpButton.IsEnabled = _navigationPath.Count > 1;
        string breadcrumbSignature = string.Join("|", _navigationPath.Select(node => node.Key + ":" + node.Name));
        if (breadcrumbSignature != _breadcrumbSignature)
        {
            BreadcrumbItems.ItemsSource = _navigationPath.Select(node => new BreadcrumbRow(this, node, node.Key == _currentNodeKey)).ToArray();
            _breadcrumbSignature = breadcrumbSignature;
        }
        InvalidateFileCardsLayout();
    }

    private void ClearFolderNavigation()
    {
        _folderRowList.Clear(); _navigationPath = []; _breadcrumbSignature = "";
        FolderSection.Visibility = Visibility.Collapsed;
        FolderCountText.Text = "0 个文件夹";
        BreadcrumbItems.ItemsSource = null;
        UpButton.IsEnabled = false;
        FilesSectionTitle.Text = "文件";
        InvalidateFileCardsLayout();
    }

    private void InvalidateFileCardsLayout()
    {
        for (int index = 0; index < System.Windows.Media.VisualTreeHelper.GetChildrenCount(FileCards); index++)
            if (System.Windows.Media.VisualTreeHelper.GetChild(FileCards, index) is UIElement child)
                child.InvalidateMeasure();
    }

    private void NavigateToParentFolder()
    {
        if (_navigationPath.Count > 1) NavigateToFolder(_navigationPath[^2].Key);
    }

    private void OnFolderDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || e.OriginalSource is not DependencyObject source) return;
        if (ItemsControl.ContainerFromElement(FolderCards, source) is not ListBoxItem { DataContext: FolderRow row }) return;
        e.Handled = true;
        NavigateToFolder(row.Key);
    }

    private void OnFileSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isRefreshing) return;
        if (FileCards.SelectedItem is FileCardRow) FolderCards.SelectedItem = null;
        UpdateSelectionSummary();
    }

    private void OnFolderSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isRefreshing) return;
        if (FolderCards.SelectedItem is FolderRow)
        {
            CaptureFolderViewSession();
            _isRefreshing = true;
            try { FileCards.SelectedItem = null; }
            finally { _isRefreshing = false; }
        }
        UpdateSelectionSummary();
    }

    private void UpdateSelectionSummary()
    {
        SelectionSummary.Text = FileCards.SelectedItem switch
        {
            FileCardRow row => "已选择：" + row.File.Name,
            _ when FolderCards.SelectedItem is FolderRow folder => "已选择文件夹：" + folder.Name,
            _ => $"{_folderRowList.Count} 个文件夹 · {_total} 份文件"
        };
    }

    private void ToggleMaximized() => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    #endregion

    internal sealed class FolderRow : INotifyPropertyChanged
    {
        internal FolderRow(FileCollectionTreeNode node, string summary, string badgeText = "") { Key = node.Key; Update(node, summary, badgeText); }
        public string Key { get; }
        public string Name { get; private set; } = "";
        public string Summary { get; private set; } = "";
        public string BadgeText { get; private set; } = "";
        public string FullName { get; private set; } = "";
        public event PropertyChangedEventHandler? PropertyChanged;
        internal void Update(FileCollectionTreeNode node, string summary, string badgeText = "")
        {
            if (Name == node.Name && Summary == summary && BadgeText == badgeText && FullName == node.FullName) return;
            Name = node.Name; Summary = summary; BadgeText = badgeText; FullName = node.FullName;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
        }
    }

    private sealed class BreadcrumbRow
    {
        internal BreadcrumbRow(DesktopFolderFilesWindow owner, FileCollectionTreeNode node, bool isCurrent)
        {
            Key = node.Key; Name = node.Name; IsCurrent = isCurrent;
            OpenCommand = new FolderNavigationCommand(owner, node.Key, isCurrent);
        }
        public string Key { get; }
        public string Name { get; }
        public bool IsCurrent { get; }
        public ICommand OpenCommand { get; }
    }

    private sealed class FolderNavigationCommand(DesktopFolderFilesWindow owner, string nodeKey, bool isCurrent) : ICommand
    {
        public bool CanExecute(object? parameter) => !isCurrent && !owner.IsClosed && !owner._isExecuting;
        public void Execute(object? parameter) => owner.NavigateToFolder(nodeKey);
        public event EventHandler? CanExecuteChanged { add => CommandManager.RequerySuggested += value; remove => CommandManager.RequerySuggested -= value; }
    }
}
