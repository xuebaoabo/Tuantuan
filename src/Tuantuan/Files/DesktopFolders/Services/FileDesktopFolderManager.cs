using System.Windows;
using System.Windows.Threading;

namespace Tuantuan.Files;

/// <summary>拥有桌面文件夹组件与独立文件页的应用生命周期；按稳定集合节点复用窗口。</summary>
internal sealed partial class FileDesktopFolderManager : IDisposable
{
    private const int RefreshDelayMilliseconds = 200;
    private const int DesktopRecoveryIntervalSeconds = 2;
    private readonly FileAssistantService _service;
    private readonly FileDesktopFolderSettings _settings;
    private readonly Dispatcher _dispatcher;
    private readonly Action<string, string?> _openWorkbench;
    private readonly Action<Exception> _reportError;
    private readonly Action<DesktopFolderWindow> _showWindow;
    private readonly Action<DesktopFolderFilesWindow> _showFolderPage;
    private readonly Func<DesktopFolderWindow, bool> _refreshDesktopAttachment;
    private readonly DispatcherTimer _refreshTimer;
    private readonly DispatcherTimer _desktopRecoveryTimer;
    private readonly Dictionary<string, DesktopFolderWindow> _windowDictionary = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DesktopFolderFilesWindow> _folderPageDictionary = new(StringComparer.Ordinal);
    private bool _isStarted;
    private bool _isDisposed;

    internal FileDesktopFolderManager(FileAssistantService service, Dispatcher dispatcher,
        Action<string, string?> openWorkbench, Action<Exception> reportError, Action<DesktopFolderWindow>? showWindow = null,
        Action<DesktopFolderFilesWindow>? showFolderPage = null,
        Func<DesktopFolderWindow, bool>? refreshDesktopAttachment = null)
    {
        _service = service;
        _settings = new FileDesktopFolderSettings(service.Store);
        _dispatcher = dispatcher;
        _openWorkbench = openWorkbench;
        _reportError = reportError;
        _showWindow = showWindow ?? (window => window.Show());
        _showFolderPage = showFolderPage ?? (window => window.Show());
        _refreshDesktopAttachment = refreshDesktopAttachment ?? (window => window.RefreshDesktopAttachment());
        _refreshTimer = new DispatcherTimer(DispatcherPriority.Background, dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(RefreshDelayMilliseconds)
        };
        _refreshTimer.Tick += OnRefreshTimerTick;
        _desktopRecoveryTimer = new DispatcherTimer(DispatcherPriority.Background, dispatcher)
        {
            Interval = TimeSpan.FromSeconds(DesktopRecoveryIntervalSeconds)
        };
        _desktopRecoveryTimer.Tick += OnDesktopRecoveryTimerTick;
    }

    /// <summary>恢复已启用组件并开始观察文件变化；必须由所属 UI 线程调用。</summary>
    internal void Start()
    {
        _dispatcher.VerifyAccess();
        ObjectDisposedException.ThrowIf(_isDisposed, this);
        if (_isStarted) return;
        _isStarted = true;
        _service.Catalog.Changed += OnCatalogChanged;
        Refresh();
        _desktopRecoveryTimer.Start();
    }

    /// <summary>只更新仍存在且已启用的集合窗口，不修改选择或窗口位置设置。</summary>
    internal void Refresh()
    {
        _dispatcher.VerifyAccess();
        if (_isDisposed) return;
        IReadOnlyList<FileDesktopFolderPlacement> placements = _settings.Load();
        if (placements.Count == 0 && _folderPageDictionary.Count == 0)
        {
            foreach (DesktopFolderWindow window in _windowDictionary.Values.ToArray()) window.Close();
            return;
        }
        HashSet<string> availableNodeKeySet = LoadAvailableNodeKeys();
        foreach ((string nodeKey, DesktopFolderFilesWindow page) in _folderPageDictionary.ToArray())
        {
            if (!availableNodeKeySet.Contains(nodeKey)) page.Close();
            else if (page.IsClosed) _folderPageDictionary.Remove(nodeKey);
        }
        FileDesktopFolderPlacement[] visiblePlacementArray = placements
            .Where(placement => availableNodeKeySet.Contains(placement.NodeKey)).ToArray();
        var visibleNodeKeySet = visiblePlacementArray.Select(placement => placement.NodeKey).ToHashSet(StringComparer.Ordinal);
        foreach ((string nodeKey, DesktopFolderWindow window) in _windowDictionary.ToArray())
        {
            if (!visibleNodeKeySet.Contains(nodeKey)) window.Close();
            else if (window.IsClosed) _windowDictionary.Remove(nodeKey);
        }
        foreach (FileDesktopFolderPlacement placement in visiblePlacementArray)
        {
            if (_windowDictionary.TryGetValue(placement.NodeKey, out DesktopFolderWindow? existing))
            {
                existing.ApplyPlacement(placement);
                existing.RefreshFolder();
                continue;
            }
            var window = new DesktopFolderWindow(_service, _settings, placement, _openWorkbench, OpenFolderPage);
            _windowDictionary.Add(placement.NodeKey, window);
            window.DockLayoutChanged += ScheduleDockLayout;
            window.DockRevealed += OnDockRevealed;
            window.Closed += (_, _) =>
            {
                window.DockLayoutChanged -= ScheduleDockLayout;
                window.DockRevealed -= OnDockRevealed;
                if (_windowDictionary.GetValueOrDefault(placement.NodeKey) == window)
                    _windowDictionary.Remove(placement.NodeKey);
                ScheduleDockLayout();
            };
            try { _showWindow(window); }
            catch
            {
                _windowDictionary.Remove(placement.NodeKey);
                window.Close();
                throw;
            }
        }
        RefreshDockLabels();
    }

    /// <summary>打开集合的独立卡片页；重复打开复用同一窗口，取消桌面显示不影响已打开的文件页。</summary>
    internal void OpenFolderPage(string nodeKey)
    {
        _dispatcher.VerifyAccess();
        if (_isDisposed || string.IsNullOrWhiteSpace(nodeKey)) return;
        DesktopFolderFilesWindow? newPage = null;
        try
        {
            if (!LoadAvailableNodeKeys().Contains(nodeKey)) return;
            if (_folderPageDictionary.TryGetValue(nodeKey, out DesktopFolderFilesWindow? existing) && !existing.IsClosed)
            {
                existing.RefreshFolder();
                if (existing.IsVisible)
                {
                    if (existing.WindowState == WindowState.Minimized) existing.WindowState = WindowState.Normal;
                    existing.Activate();
                }
                return;
            }

            newPage = new DesktopFolderFilesWindow(_service, nodeKey, _openWorkbench);
            DesktopFolderFilesWindow page = newPage;
            _folderPageDictionary[nodeKey] = page;
            page.Closed += (_, _) =>
            {
                if (_folderPageDictionary.GetValueOrDefault(nodeKey) == page)
                    _folderPageDictionary.Remove(nodeKey);
            };
            _showFolderPage(page);
        }
        catch (Exception exception)
        {
            if (newPage is not null)
            {
                if (_folderPageDictionary.GetValueOrDefault(nodeKey) == newPage)
                    _folderPageDictionary.Remove(nodeKey);
                newPage.Close();
            }
            _reportError(exception);
        }
    }

    /// <summary>先停止通知和刷新，再关闭所有组件与独立文件页；须在文件服务释放或备份恢复之前调用。</summary>
    public void Dispose()
    {
        _dispatcher.VerifyAccess();
        if (_isDisposed) return;
        _isDisposed = true;
        _service.Catalog.Changed -= OnCatalogChanged;
        _refreshTimer.Stop();
        _refreshTimer.Tick -= OnRefreshTimerTick;
        _desktopRecoveryTimer.Stop();
        _desktopRecoveryTimer.Tick -= OnDesktopRecoveryTimerTick;
        foreach (DesktopFolderWindow window in _windowDictionary.Values.ToArray()) window.Close();
        _windowDictionary.Clear();
        foreach (DesktopFolderFilesWindow page in _folderPageDictionary.Values.ToArray()) page.Close();
        _folderPageDictionary.Clear();
    }

    private HashSet<string> LoadAvailableNodeKeys()
    {
        var nodeKeySet = new HashSet<string>(StringComparer.Ordinal);
        var pendingNodeStack = new Stack<FileCollectionTreeNode>(_service.LoadCollectionTree());
        while (pendingNodeStack.TryPop(out FileCollectionTreeNode? node))
        {
            nodeKeySet.Add(node.Key);
            foreach (FileCollectionTreeNode child in node.Children) pendingNodeStack.Push(child);
        }
        return nodeKeySet;
    }

    private void OnCatalogChanged()
    {
        if (_dispatcher.HasShutdownStarted || _dispatcher.HasShutdownFinished) return;
        _dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            if (_isDisposed) return;
            _refreshTimer.Stop();
            _refreshTimer.Start();
        });
    }

    private void OnRefreshTimerTick(object? sender, EventArgs e)
    {
        _refreshTimer.Stop();
        if (_isDisposed) return;
        try { Refresh(); }
        catch (Exception exception) { _reportError(exception); }
    }

    private void OnDesktopRecoveryTimerTick(object? sender, EventArgs e)
    {
        if (_isDisposed || !_isStarted) return;
        try
        {
            // Explorer 重启可能已触发 Closed；只按仍启用的桌面项恢复，不让悬浮窗口或取消显示的组件复活。
            IReadOnlyList<FileDesktopFolderPlacement> placements = _settings.Load();
            foreach (FileDesktopFolderPlacement placement in placements.Where(placement => placement.DisplayMode == FileDesktopFolderDisplayMode.Floating))
                if (_windowDictionary.TryGetValue(placement.NodeKey, out DesktopFolderWindow? floating)) floating.ApplyPlacement(placement);
            FileDesktopFolderPlacement[] desktopPlacementArray = placements
                .Where(placement => placement.DisplayMode == FileDesktopFolderDisplayMode.Desktop).ToArray();
            if (desktopPlacementArray.Length == 0) { RefreshDockLabels(); return; }
            HashSet<string> availableNodeKeys = LoadAvailableNodeKeys();
            bool needsRefresh = false;
            foreach (FileDesktopFolderPlacement placement in desktopPlacementArray)
            {
                if (!availableNodeKeys.Contains(placement.NodeKey)) continue;
                if (!_windowDictionary.TryGetValue(placement.NodeKey, out DesktopFolderWindow? window))
                {
                    needsRefresh = true;
                    continue;
                }
                window.ApplyPlacement(placement);
                if (window.IsClosed || !_refreshDesktopAttachment(window))
                {
                    if (window.IsClosed) _windowDictionary.Remove(placement.NodeKey);
                    else window.Close();
                    needsRefresh = true;
                }
            }
            if (needsRefresh) Refresh();
            else RefreshDockLabels();
        }
        catch (Exception exception) { _reportError(exception); }
    }
}
