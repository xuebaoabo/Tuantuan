using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Tuantuan.Files.Views;

namespace Tuantuan.Files;

/// <summary>已启用桌面文件夹的快捷入口；只读取索引，选中后打开对应独立卡片页。</summary>
public partial class DesktopFolderLauncherWindow : Window
{
    #region 生命周期

    private const int RefreshDelayMilliseconds = 200;
    private readonly FileAssistantService? _service;
    private readonly FileDesktopFolderSettings? _settings;
    private readonly Action<string>? _openFolder;
    private readonly Action? _openSettings;
    private readonly DispatcherTimer? _refreshTimer;
    private FolderRow[] _folderArray = [];
    private bool _isOpening;

    /// <summary>只加载真实 XAML，不启动服务、计时器或窗口，供设计器独立编辑。</summary>
    public DesktopFolderLauncherWindow() => InitializeComponent();

    internal DesktopFolderLauncherWindow(FileAssistantService service, Action<string> openFolder, Action openSettings) : this()
    {
        _service = service;
        _settings = new FileDesktopFolderSettings(service.Store);
        _openFolder = openFolder;
        _openSettings = openSettings;
        _refreshTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(RefreshDelayMilliseconds)
        };
        _refreshTimer.Tick += OnRefreshTimer;
        SearchBox.TextChanged += OnSearchChanged;
        FolderList.PreviewMouseLeftButtonUp += OnFolderMouseUp;
        CloseButton.Click += (_, _) => Close();
        SettingsButton.Click += (_, _) => OpenSettings();
        EmptySettingsButton.Click += (_, _) => OpenSettings();
        TitleBar.MouseLeftButtonDown += OnTitleBarMouseDown;
        PreviewKeyDown += OnLauncherKeyDown;
        FileTheme.Attach(this, service.Store);
        _service.Catalog.Changed += OnCatalogChanged;
        RefreshFolders();
    }

    internal bool IsClosed { get; private set; }

    /// <summary>显示快捷列表并聚焦搜索；不会切换桌面或最小化其他应用。</summary>
    internal void ShowLauncher()
    {
        if (IsClosed) return;
        RefreshFolders();
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        SearchBox.Focus();
        SearchBox.SelectAll();
    }

    protected override void OnClosed(EventArgs e)
    {
        IsClosed = true;
        _refreshTimer?.Stop();
        if (_service is not null) _service.Catalog.Changed -= OnCatalogChanged;
        base.OnClosed(e);
    }

    #endregion

    #region 查询与同步

    /// <summary>刷新仍存在且已启用的文件夹，保留输入和当前选择；不枚举磁盘或读取正文。</summary>
    internal void RefreshFolders()
    {
        Dispatcher.VerifyAccess();
        if (IsClosed || _service is null || _settings is null) return;
        _refreshTimer?.Stop();
        try
        {
            IReadOnlyList<FileDesktopFolderPlacement> placements = _settings.Load();
            Dictionary<string, FileDesktopFolderDisplayMode> modeDictionary = placements.ToDictionary(placement => placement.NodeKey, placement => placement.DisplayMode, StringComparer.Ordinal);
            var rowList = new List<FolderRow>();
            foreach ((FileCollectionTreeNode node, string logicalPath) in FlattenTree(_service.LoadCollectionTree(), ""))
            {
                if (!modeDictionary.TryGetValue(node.Key, out FileDesktopFolderDisplayMode mode)) continue;
                int fileCount = node.CollectionIds.Count == 0 ? 0 : _service.Catalog.CountFiles(new FileQuery { CollectionIds = node.CollectionIds });
                rowList.Add(new FolderRow(node.Key, node.Name, logicalPath, fileCount, mode));
            }
            _folderArray = rowList.ToArray();
            ApplySearch();
        }
        catch (Exception exception) { ReportError(exception); }
    }

    private static IEnumerable<(FileCollectionTreeNode Node, string LogicalPath)> FlattenTree(IReadOnlyList<FileCollectionTreeNode> nodes, string parentPath)
    {
        foreach (FileCollectionTreeNode node in nodes)
        {
            string logicalPath = parentPath.Length == 0 ? node.Name : parentPath + " / " + node.Name;
            yield return (node, logicalPath);
            foreach ((FileCollectionTreeNode child, string childPath) in FlattenTree(node.Children, logicalPath))
                yield return (child, childPath);
        }
    }

    private void OnSearchChanged(object sender, TextChangedEventArgs e) => ApplySearch();

    private void ApplySearch()
    {
        if (IsClosed) return;
        string search = SearchBox.Text.Trim();
        string? selectedKey = (FolderList.SelectedItem as FolderRow)?.NodeKey;
        FolderRow[] visibleRows = search.Length == 0 ? _folderArray : _folderArray
            .Where(row => row.Name.Contains(search, StringComparison.CurrentCultureIgnoreCase)
                || row.LogicalPath.Contains(search, StringComparison.CurrentCultureIgnoreCase)).ToArray();
        FolderList.ItemsSource = visibleRows;
        FolderList.SelectedItem = visibleRows.FirstOrDefault(row => row.NodeKey == selectedKey) ?? visibleRows.FirstOrDefault();
        SearchPlaceholder.Visibility = SearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        StatusText.Text = search.Length == 0 ? $"{_folderArray.Length} 个桌面文件夹" : $"找到 {visibleRows.Length} 个文件夹 · 共 {_folderArray.Length} 个";
        EmptyText.Text = _folderArray.Length == 0 ? "还没有桌面文件夹\n在文件管理中选择想要显示的集合" : "没有匹配的文件夹，试试其他关键词";
        EmptyPanel.Visibility = visibleRows.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnCatalogChanged()
    {
        if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return;
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(OnCatalogChanged); return; }
        if (IsClosed) return;
        _refreshTimer?.Stop();
        _refreshTimer?.Start();
    }

    private void OnRefreshTimer(object? sender, EventArgs e) => RefreshFolders();

    #endregion

    #region 打开与键盘操作

    private void OnFolderMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || e.OriginalSource is not DependencyObject source) return;
        if (ItemsControl.ContainerFromElement(FolderList, source) is not ListBoxItem { DataContext: FolderRow row }) return;
        e.Handled = true;
        OpenFolder(row.NodeKey);
    }

    private void OnLauncherKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { e.Handled = true; Close(); }
        else if (e.Key is Key.Up or Key.Down)
        {
            e.Handled = true;
            if (FolderList.Items.Count == 0) return;
            FolderList.SelectedIndex = Math.Clamp(FolderList.SelectedIndex + (e.Key == Key.Up ? -1 : 1), 0, FolderList.Items.Count - 1);
            FolderList.ScrollIntoView(FolderList.SelectedItem);
        }
        else if (e.Key == Key.Enter && FolderList.SelectedItem is FolderRow row)
        {
            e.Handled = true;
            OpenFolder(row.NodeKey);
        }
    }

    private void OpenFolder(string nodeKey)
    {
        if (IsClosed || _isOpening || _service is null || _settings is null || _openFolder is null) return;
        _isOpening = true;
        try
        {
            bool isEnabled = _settings.Load().Any(placement => placement.NodeKey == nodeKey);
            bool exists = isEnabled && FlattenTree(_service.LoadCollectionTree(), "").Any(entry => entry.Node.Key == nodeKey);
            if (!exists)
            {
                RefreshFolders();
                StatusText.Text = "这个文件夹已从桌面移除或集合已不存在";
                return;
            }
            _openFolder(nodeKey);
            Close();
        }
        catch (Exception exception) { ReportError(exception); }
        finally { _isOpening = false; }
    }

    private void OpenSettings()
    {
        if (IsClosed || _isOpening || _openSettings is null) return;
        _isOpening = true;
        try { _openSettings(); Close(); }
        catch (Exception exception) { ReportError(exception); }
        finally { _isOpening = false; }
    }

    private void OnTitleBarMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || e.ButtonState != MouseButtonState.Pressed || !IsVisible) return;
        // Button 已处理的鼠标事件不会冒泡到这里；拖动只作用于标题区域。
        DragMove();
    }

    private void ReportError(Exception exception)
    {
        Trace.TraceError($"Desktop folder launcher: {exception}");
        StatusText.Text = "暂时无法更新或打开文件夹，请稍后重试";
    }

    internal sealed record FolderRow(string NodeKey, string Name, string LogicalPath, int FileCount, FileDesktopFolderDisplayMode DisplayMode)
    {
        public string Summary => $"{FileCount} 份文件 · {(DisplayMode == FileDesktopFolderDisplayMode.Desktop ? "桌面" : "悬浮")}";
    }

    #endregion
}
