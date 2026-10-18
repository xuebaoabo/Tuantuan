using System.ComponentModel;
using System.Collections.ObjectModel;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Tuantuan.Files.Views;

namespace Tuantuan.Files;

/// <summary>桌面文件夹的独立卡片浏览窗口；集合范围由稳定节点身份决定，不移动原文件。</summary>
public partial class DesktopFolderFilesWindow : Window
{
    #region 状态与生命周期

    private const int PageSize = 24;
    private readonly FileAssistantService? _service;
    private readonly Action<string, string?>? _openWorkbench;
    private readonly DispatcherTimer? _refreshTimer;
    private CancellationTokenSource _thumbnailCancellation = new();
    private long _thumbnailRevision;
    private readonly ObservableCollection<FileCardRow> _fileRowList = [];
    private FileCardRow[] _cardArray = [];
    private IReadOnlyList<FileCollectionTreeNode> _collectionTree = [];
    private FileCollectionTreeNode? _node;
    private FileQuery? _displayQuery;
    private string _renderSignature = "";
    private int _page;
    private int _total;
    private bool _isExecuting;
    private bool _isRefreshing;

    /// <summary>只加载真实 XAML，供设计器独立编辑，不连接服务或打开窗口。</summary>
    public DesktopFolderFilesWindow()
    {
        InitializeComponent();
        Closed += OnWindowClosed;
    }

    internal DesktopFolderFilesWindow(FileAssistantService service, string nodeKey, Action<string, string?> openWorkbench) : this()
    {
        _service = service; NodeKey = nodeKey; _currentNodeKey = nodeKey; _openWorkbench = openWorkbench;
        FileCards.ItemsSource = _fileRowList;
        _refreshTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromMilliseconds(200) };
        _refreshTimer.Tick += OnRefreshTimer;
        SearchBox.TextChanged += OnSearchChanged;
        CloseButton.Click += (_, _) => Close();
        WorkbenchButton.Click += (_, _) => OpenWorkbench();
        PreviousButton.Click += (_, _) => { if (_page > 0) { _page--; ResetFolderViewSelection(); RefreshFolder(); } };
        NextButton.Click += (_, _) => { if ((_page + 1) * PageSize < _total) { _page++; ResetFolderViewSelection(); RefreshFolder(); } };
        FileCards.PreviewMouseDoubleClick += OnFileDoubleClick;
        FileCards.PreviewMouseRightButtonDown += OnFileRightClick;
        FileCards.ContextMenuOpening += OnFileMenuOpening;
        FileCards.SelectionChanged += OnFileSelectionChanged;
        FolderCards.SelectionChanged += OnFolderSelectionChanged;
        FolderCards.PreviewMouseDoubleClick += OnFolderDoubleClick;
        UpButton.Click += (_, _) => NavigateToParentFolder();
        MinimizeButton.Click += (_, _) => WindowState = WindowState.Minimized;
        MaximizeButton.Click += (_, _) => ToggleMaximized();
        TitleBar.MouseLeftButtonDown += OnTitleBarMouseDown;
        PreviewKeyDown += OnWindowKeyDown;
        Loaded += (_, _) => _ = RefreshThumbnailsAsync();
        _service.Catalog.Changed += OnCatalogChanged;
        FileTheme.Attach(this, service.Store);
        InitializeBrowserSession();
        RefreshFolder();
    }

    internal string NodeKey { get; } = "";
    internal bool IsClosed { get; private set; }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        CloseBrowserSession();
        IsClosed = true;
        _refreshTimer?.Stop();
        if (_service is not null) _service.Catalog.Changed -= OnCatalogChanged;
        _thumbnailRevision++;
        _thumbnailCancellation.Cancel();
        _thumbnailCancellation.Dispose();
    }

    #endregion

    #region 范围查询与缩略图

    internal void RefreshFolder()
    {
        if (_service is null || IsClosed) return;
        _refreshTimer?.Stop();
        _isRefreshing = true;
        try
        {
            _node = ResolveCurrentNode();
            if (_node is null || _node.CollectionIds.Count == 0)
            {
                ReplaceCards([]); _total = 0; _page = 0; _renderSignature = "";
                _displayQuery = null; ClearFolderNavigation();
                FolderNameText.Text = "文件夹已不可用"; FolderPathText.Text = "请在文件管理中重新选择";
                EmptyText.Text = "此集合已不存在，原文件不受影响";
                WorkbenchButton.IsEnabled = false;
                UpdatePagination();
                return;
            }
            WorkbenchButton.IsEnabled = true;
            string search = SearchBox.Text.Trim();
            FileQuery query = CreateFolderQuery(_node, search);
            _displayQuery = query;
            _total = _service.Catalog.CountFiles(query);
            CompleteFolderViewRestore(query);
            _page = Math.Clamp(_page, 0, Math.Max(0, (_total - 1) / PageSize));
            IReadOnlyList<ManagedFile> files = _service.Catalog.LoadFiles(query with { Offset = _page * PageSize });
            string signature = _node.Key + "|" + search + "|" + _page + "|" + JsonSerializer.Serialize(files)
                + "|" + JsonSerializer.Serialize(_collectionTree);
            if (_renderSignature != signature)
            {
                ReplaceCards(files); _renderSignature = signature;
            }
            // 目录级授权变化不一定改变文件元数据，已显示缩略图仍须重新核对读取权限。
            foreach (FileCardRow row in _cardArray)
                if (row.Visual.HasThumbnail && !_service.CanReadContent(row.File)) row.Visual.SetThumbnail(null);
            if (IsVisible) _ = RefreshThumbnailsAsync();
            Title = "团团 · " + _node.Name;
            FolderNameText.Text = _node.Name;
            FolderPathText.Text = _navigationPath.Count > 1
                ? string.Join(" / ", _navigationPath.Take(_navigationPath.Count - 1).Select(node => node.Name)) : "桌面文件夹";
            FolderPathText.ToolTip = _node.FullName;
            UpdateFolderNavigation();
            FilesSectionTitle.Text = search.Length == 0 ? "当前文件夹中的文件" : "搜索结果 · 包含子文件夹";
            if (search.Length > 0) EmptyText.Text = "当前文件夹及子文件夹中没有匹配的文件";
            else EmptyText.Text = _node.Children.Count > 0 ? "当前层没有文件，双击上方文件夹继续查看" : "此文件夹还没有收纳文件";
            UpdatePagination();
        }
        catch (Exception exception) { ReportError(exception); }
        finally
        {
            _isRefreshing = false;
            RestoreFolderViewAfterRefresh();
            UpdateSelectionSummary();
        }
    }

    private void ReplaceCards(IReadOnlyList<ManagedFile> files)
    {
        string? selectedId = (FileCards.SelectedItem as FileCardRow)?.File.Id;
        _thumbnailRevision++; _thumbnailCancellation.Cancel(); _thumbnailCancellation.Dispose();
        _thumbnailCancellation = new CancellationTokenSource();
        Dictionary<string, FileCardRow> existingRows = _fileRowList.ToDictionary(row => row.File.Id, StringComparer.Ordinal);
        var desiredRows = new List<FileCardRow>(files.Count);
        foreach (ManagedFile file in files)
        {
            if (existingRows.TryGetValue(file.Id, out FileCardRow? row)) row.Update(file);
            else row = new FileCardRow(this, file);
            desiredRows.Add(row);
        }
        for (int index = 0; index < desiredRows.Count; index++)
        {
            FileCardRow row = desiredRows[index];
            int existingIndex = _fileRowList.IndexOf(row);
            if (existingIndex < 0) _fileRowList.Insert(index, row);
            else if (existingIndex != index) _fileRowList.Move(existingIndex, index);
        }
        while (_fileRowList.Count > desiredRows.Count) _fileRowList.RemoveAt(_fileRowList.Count - 1);
        _cardArray = desiredRows.ToArray();
        FileCards.SelectedItem = _cardArray.FirstOrDefault(row => row.File.Id == selectedId);
    }

    private void UpdatePagination()
    {
        FileCountText.Text = $"{_total} 份文件";
        PageText.Text = $"{_page + 1} / {Math.Max(1, (_total + PageSize - 1) / PageSize)}";
        PreviousButton.IsEnabled = _page > 0;
        NextButton.IsEnabled = (_page + 1) * PageSize < _total;
        EmptyText.Visibility = _total == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnCatalogChanged()
    {
        if (Dispatcher.HasShutdownStarted) return;
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(OnCatalogChanged); return; }
        if (IsClosed || _refreshTimer is null) return;
        _refreshTimer.Stop(); _refreshTimer.Start();
    }

    private void OnSearchChanged(object sender, TextChangedEventArgs e)
    {
        SearchPlaceholder.Visibility = SearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_isRefreshing) return;
        _page = 0; ResetFolderViewSelection(); OnCatalogChanged();
        CommandManager.InvalidateRequerySuggested();
    }

    private void OnRefreshTimer(object? sender, EventArgs e) => RefreshFolder();

    internal async Task RefreshThumbnailsAsync()
    {
        if (_service is null || IsClosed) return;
        long revision = _thumbnailRevision;
        CancellationToken token = _thumbnailCancellation.Token;
        try
        {
            foreach (FileCardRow row in _cardArray)
            {
                if (row.Visual.HasThumbnail) continue;
                BitmapSource? image = await DesktopFolderThumbnailLoader.LoadAsync(_service, row.File, token);
                if (IsClosed || token.IsCancellationRequested || revision != _thumbnailRevision) return;
                row.Visual.SetThumbnail(image);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception exception) { System.Diagnostics.Trace.TraceWarning("Desktop folder page thumbnail: {0}", exception); }
    }

    private static IEnumerable<FileCollectionTreeNode> FlattenNodes(IEnumerable<FileCollectionTreeNode> nodes)
    {
        foreach (FileCollectionTreeNode node in nodes)
        {
            yield return node;
            foreach (FileCollectionTreeNode child in FlattenNodes(node.Children)) yield return child;
        }
    }

    #endregion

    #region 卡片交互与共享操作

    private void OnFileDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || e.OriginalSource is not DependencyObject source) return;
        if (ItemsControl.ContainerFromElement(FileCards, source) is not ListBoxItem { DataContext: FileCardRow row }) return;
        e.Handled = true;
        FileCards.SelectedItem = row;
        _ = ExecuteFileActionAsync(row.File.Id, "open");
    }

    private void OnFileRightClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source && ItemsControl.ContainerFromElement(FileCards, source) is ListBoxItem { DataContext: FileCardRow row })
            FileCards.SelectedItem = row;
    }

    private void OnFileMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (e.OriginalSource is not DependencyObject source || ItemsControl.ContainerFromElement(FileCards, source) is not ListBoxItem { DataContext: FileCardRow row }) return;
        if (IsClosed || _isExecuting) { e.Handled = true; return; }
        try
        {
            ManagedFile? current = FindCurrentMember(row.File.Id);
            if (current is null) { e.Handled = true; StatusText.Text = "这份文件已不在当前文件夹中。"; RefreshFolder(); return; }
            row.Update(current);
        }
        catch (Exception exception) { e.Handled = true; ReportError(exception); }
    }

    private ManagedFile? FindCurrentMember(string fileId)
    {
        if (_service is null || IsClosed || string.IsNullOrWhiteSpace(fileId) || !HasCurrentDisplayQuery) return null;
        FileCollectionTreeNode? root = LoadRootNode();
        FileCollectionTreeNode? currentNode = root is null ? null : FlattenNodes([root]).FirstOrDefault(node => node.Key == _currentNodeKey);
        if (currentNode is null || currentNode.CollectionIds.Count == 0) return null;
        ManagedFile? current = _service.Catalog.FindFile(fileId, includeContent: false);
        FileQuery query = CreateFolderQuery(currentNode, _displayQuery!.Search);
        return current is { IsManaged: true } && _service.Catalog.FindFileOffset(query, fileId) >= 0 ? current : null;
    }

    internal async Task ExecuteFileActionAsync(string fileId, string action)
    {
        if (_service is null || IsClosed || _isExecuting) return;
        _isExecuting = true;
        CommandManager.InvalidateRequerySuggested();
        try
        {
            if (FindCurrentMember(fileId) is null) { StatusText.Text = "这份文件已不在当前文件夹中。"; RefreshFolder(); return; }
            bool completed = await FileActionDispatcher.ExecuteAsync(this, _service, action, fileId,
                () => !IsClosed && FindCurrentMember(fileId) is not null);
            if (completed && !IsClosed)
            {
                StatusText.Text = action == "copy-path" ? "已复制完整路径" : "操作已完成";
                RefreshFolder();
            }
        }
        catch (OperationCanceledException) { if (!IsClosed) StatusText.Text = "已停止后续操作"; }
        catch (Exception exception) { ReportError(exception); }
        finally { _isExecuting = false; CommandManager.InvalidateRequerySuggested(); }
    }

    private void OpenWorkbench()
    {
        if (IsClosed || _isExecuting || _node is null) return;
        string? fileId = (FileCards.SelectedItem as FileCardRow)?.File.Id;
        try
        {
            if (fileId is not null && FindCurrentMember(fileId) is null) fileId = null;
            _openWorkbench?.Invoke(_currentNodeKey, fileId);
        }
        catch (Exception exception) { ReportError(exception); }
    }

    private void OnTitleBarMouseDown(object sender, MouseButtonEventArgs e)
    {
        for (DependencyObject? source = e.OriginalSource as DependencyObject; source is not null && source != TitleBar; source = GetParent(source))
            if (source is ButtonBase) return;
        if (e.ClickCount == 2) { ToggleMaximized(); e.Handled = true; }
        else if (IsVisible && e.LeftButton == MouseButtonState.Pressed) { e.Handled = true; DragMove(); }
    }

    private void OnWindowKeyDown(object sender, KeyEventArgs e)
    {
        for (DependencyObject? source = e.OriginalSource as DependencyObject; source is not null; source = GetParent(source))
            if (source is MenuItem or System.Windows.Controls.ContextMenu) return;
        if (e.Key == Key.Escape && !_isExecuting) { e.Handled = true; Close(); }
        else if (e.Key == Key.Enter && FolderCards.IsKeyboardFocusWithin && FolderCards.SelectedItem is FolderRow folder)
        { e.Handled = true; NavigateToFolder(folder.Key); }
        else if (e.Key == Key.Enter && FileCards.IsKeyboardFocusWithin && FileCards.SelectedItem is FileCardRow row)
        { e.Handled = true; _ = ExecuteFileActionAsync(row.File.Id, "open"); }
        else if ((e.SystemKey == Key.Left && Keyboard.Modifiers.HasFlag(ModifierKeys.Alt))
            || (e.Key == Key.Back && (FolderCards.IsKeyboardFocusWithin || FileCards.IsKeyboardFocusWithin)))
        { e.Handled = true; NavigateToParentFolder(); }
    }

    private void ReportError(Exception exception)
    {
        System.Diagnostics.Trace.TraceError("Desktop folder page: {0}", exception);
        if (!IsClosed) StatusText.Text = "未完成：" + exception.Message;
    }

    private static DependencyObject? GetParent(DependencyObject source) => source is Visual
        ? VisualTreeHelper.GetParent(source) : LogicalTreeHelper.GetParent(source);

    private bool HasCurrentDisplayQuery => _displayQuery is not null
        && string.Equals(_displayQuery.Search, SearchBox.Text.Trim(), StringComparison.Ordinal);

    #endregion

    internal sealed class FileCardRow : INotifyPropertyChanged
    {
        private readonly DesktopFolderFilesWindow _owner;
        private string _metadataSignature;

        internal FileCardRow(DesktopFolderFilesWindow owner, ManagedFile file)
        {
            _owner = owner;
            _metadataSignature = JsonSerializer.Serialize(file);
            Visual = new DesktopFolderWindow.DesktopFileRow(null, file);
            MembershipSummary = CreateMembershipSummary(file);
            OpenCommand = new FileCardCommand(owner, file.Id, "open"); RevealCommand = new FileCardCommand(owner, file.Id, "reveal");
            CopyPathCommand = new FileCardCommand(owner, file.Id, "copy-path"); StarCommand = new FileCardCommand(owner, file.Id, "star");
            MoveCommand = new FileCardCommand(owner, file.Id, "move"); RenameCommand = new FileCardCommand(owner, file.Id, "rename");
            ForgetCommand = new FileCardCommand(owner, file.Id, "forget");
        }
        internal ManagedFile File => Visual.File;
        public DesktopFolderWindow.DesktopFileRow Visual { get; private set; }
        public string StarMenuText => Visual.StarMenuText;
        public string MembershipSummary { get; private set; }
        public string ModifiedText => File.ModifiedUtc.ToLocalTime().ToString("MM-dd HH:mm");
        public ICommand OpenCommand { get; }
        public ICommand RevealCommand { get; }
        public ICommand CopyPathCommand { get; }
        public ICommand StarCommand { get; }
        public ICommand MoveCommand { get; }
        public ICommand RenameCommand { get; }
        public ICommand ForgetCommand { get; }
        public event PropertyChangedEventHandler? PropertyChanged;

        internal void Update(ManagedFile file)
        {
            string metadataSignature = JsonSerializer.Serialize(file);
            string membershipSummary = CreateMembershipSummary(file);
            ImageSource? thumbnail = Visual.Thumbnail;
            bool canKeepThumbnail = thumbnail is not null && file is { IsManaged: true, Missing: false }
                && File.Path == file.Path && File.Size == file.Size && File.ModifiedUtc == file.ModifiedUtc
                && File.ContentReadGranted == file.ContentReadGranted && File.ContentState == file.ContentState
                && _owner._service?.CanReadContent(file) == true;
            if (_metadataSignature == metadataSignature && MembershipSummary == membershipSummary && (thumbnail is null || canKeepThumbnail)) return;
            Visual = new DesktopFolderWindow.DesktopFileRow(null, file);
            _metadataSignature = metadataSignature;
            MembershipSummary = membershipSummary;
            if (canKeepThumbnail) Visual.SetThumbnail(thumbnail);
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
        }

        private string CreateMembershipSummary(ManagedFile file)
        {
            string summary = string.Join(" · ",
                FileMembershipLabels.CreateLabels(file, _owner._collectionTree).Select(label => label.Name).Take(3));
            return summary.Length > 0 ? summary : ModifiedText;
        }
    }

    private sealed class FileCardCommand(DesktopFolderFilesWindow owner, string fileId, string action) : ICommand
    {
        public bool CanExecute(object? parameter) => !owner.IsClosed && !owner._isExecuting && owner.HasCurrentDisplayQuery;
        public void Execute(object? parameter) => _ = owner.ExecuteFileActionAsync(fileId, action);
        public event EventHandler? CanExecuteChanged { add => CommandManager.RequerySuggested += value; remove => CommandManager.RequerySuggested -= value; }
    }
}
