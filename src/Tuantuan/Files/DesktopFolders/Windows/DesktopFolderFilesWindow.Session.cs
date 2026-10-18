using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Tuantuan.Desktop;

namespace Tuantuan.Files;

public partial class DesktopFolderFilesWindow
{
    private readonly Dictionary<string, DesktopFolderViewSession> _folderViewSessionDictionary = new(StringComparer.Ordinal);
    private FileDesktopFolderBrowserSettings? _browserSettings;
    private DispatcherTimer? _browserSaveTimer;
    private DesktopFolderBrowserSession? _browserSession;
    private DesktopFolderViewSession? _pendingFolderViewSession;
    private bool _browserSessionInitialized;
    private bool _canSaveBrowserSession;
    private bool _isApplyingBrowserSession;
    private bool _browserRestoreQueued;
    private bool _wasBrowserMaximized;
    private bool _browserSavedOnClosing;
    private int _browserRestoreVersion;

    private void InitializeBrowserSession()
    {
        if (_service is null || _browserSessionInitialized) return;
        _browserSettings = new FileDesktopFolderBrowserSettings(_service.Store);
        _browserSessionInitialized = true;
        _canSaveBrowserSession = true;
        try
        {
            _browserSession = _browserSettings.Load(NodeKey);
            if (_browserSession is not null)
            {
                foreach (var entry in _browserSession.Views) _folderViewSessionDictionary[entry.Key] = entry.Value;
                _currentNodeKey = _browserSession.CurrentNodeKey;
                _navigationAncestorKeys = _browserSession.AncestorKeys;
                _isApplyingBrowserSession = true;
                try
                {
                    if (_browserSession.Width is double width) Width = Math.Max(MinWidth, width);
                    if (_browserSession.Height is double height) Height = Math.Max(MinHeight, height);
                    if (_browserSession.Left is double left && _browserSession.Top is double top)
                    {
                        WindowStartupLocation = WindowStartupLocation.Manual;
                        Left = left; Top = top;
                    }
                    if (_browserSession.IsMaximized) WindowState = WindowState.Maximized;
                    _wasBrowserMaximized = _browserSession.IsMaximized;
                }
                finally { _isApplyingBrowserSession = false; }
            }
        }
        catch (Exception exception)
        {
            // 保留损坏的原始设置供恢复；本次仍允许浏览，但不自动写回默认值。
            _canSaveBrowserSession = false;
            ReportError(exception);
        }
        if (string.IsNullOrWhiteSpace(_currentNodeKey)) _currentNodeKey = NodeKey;
        ApplyFolderViewSession(_currentNodeKey);
        _browserSaveTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(450)
        };
        _browserSaveTimer.Tick += OnBrowserSaveTimer;
        FileCards.SelectionChanged += OnBrowserFileSelectionChanged;
        ContentScroll.ScrollChanged += OnBrowserScrollChanged;
        ContentScroll.PreviewMouseWheel += OnBrowserPointerScroll;
        ContentScroll.PreviewMouseDown += OnBrowserPointerDown;
        ContentScroll.PreviewKeyDown += OnBrowserKeyDown;
        SizeChanged += OnBrowserGeometryChanged;
        LocationChanged += OnBrowserLocationChanged;
        StateChanged += OnBrowserLocationChanged;
        Loaded += OnBrowserLoaded;
        Closing += OnBrowserClosing;
    }

    private void CloseBrowserSession()
    {
        if (!_browserSessionInitialized) return;
        _browserSaveTimer?.Stop();
        if (!_browserSavedOnClosing) SaveBrowserSession();
        _browserSessionInitialized = false;
        CancelFolderViewRestore();
        if (_browserSaveTimer is not null) _browserSaveTimer.Tick -= OnBrowserSaveTimer;
        FileCards.SelectionChanged -= OnBrowserFileSelectionChanged;
        ContentScroll.ScrollChanged -= OnBrowserScrollChanged;
        ContentScroll.PreviewMouseWheel -= OnBrowserPointerScroll;
        ContentScroll.PreviewMouseDown -= OnBrowserPointerDown;
        ContentScroll.PreviewKeyDown -= OnBrowserKeyDown;
        SizeChanged -= OnBrowserGeometryChanged;
        LocationChanged -= OnBrowserLocationChanged;
        StateChanged -= OnBrowserLocationChanged;
        Loaded -= OnBrowserLoaded;
        Closing -= OnBrowserClosing;
    }

    private void CaptureFolderViewSession()
    {
        if (!_browserSessionInitialized || string.IsNullOrWhiteSpace(_currentNodeKey)) return;
        DesktopFolderViewSession previous = _pendingFolderViewSession
            ?? _folderViewSessionDictionary.GetValueOrDefault(_currentNodeKey) ?? new DesktopFolderViewSession();
        bool preservePreviousSelection = _pendingFolderViewSession is not null
            || FolderCards.SelectedItem is FolderRow && FileCards.SelectedItem is null;
        _folderViewSessionDictionary[_currentNodeKey] = previous with
        {
            Search = SearchBox.Text,
            Page = Math.Max(0, _page),
            SelectedFileId = preservePreviousSelection ? previous.SelectedFileId : (FileCards.SelectedItem as FileCardRow)?.File.Id,
            ScrollOffset = _pendingFolderViewSession is null && ContentScroll.ViewportHeight > 0 && !_isApplyingBrowserSession
                ? Math.Max(0, ContentScroll.VerticalOffset) : previous.ScrollOffset
        };
    }

    private void ApplyFolderViewSession(string nodeKey)
    {
        DesktopFolderViewSession view = _folderViewSessionDictionary.GetValueOrDefault(nodeKey) ?? new DesktopFolderViewSession();
        bool wasRefreshing = _isRefreshing;
        _isRefreshing = true; _isApplyingBrowserSession = true;
        try
        {
            SearchBox.Text = view.Search;
            SearchPlaceholder.Visibility = view.Search.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            _page = view.Page;
            FileCards.SelectedItem = null;
        }
        finally { _isRefreshing = wasRefreshing; _isApplyingBrowserSession = false; }
        QueueFolderViewRestore(view);
    }

    private void CompleteFolderViewRestore(FileQuery query)
    {
        if (_service is null || _pendingFolderViewSession is not { } pending) return;
        string? selectedId = pending.SelectedFileId;
        if (selectedId is not null)
        {
            int offset = _service.Catalog.FindFileOffset(query, selectedId);
            if (offset >= 0) _page = offset / PageSize;
            else selectedId = null;
        }
        _page = Math.Clamp(_page, 0, Math.Max(0, (_total - 1) / PageSize));
        _pendingFolderViewSession = pending with { SelectedFileId = selectedId, Page = _page };
    }

    private void RestoreFolderViewAfterRefresh()
    {
        if (!_browserSessionInitialized || IsClosed) return;
        if (_pendingFolderViewSession is { } pending)
        {
            _isApplyingBrowserSession = true;
            try { FileCards.SelectedItem = _cardArray.FirstOrDefault(row => row.File.Id == pending.SelectedFileId); }
            finally { _isApplyingBrowserSession = false; }
            ScheduleFolderViewRestore();
        }
        QueueBrowserSessionSave();
    }

    private void ResetFolderViewSelection()
    {
        if (_isApplyingBrowserSession) return;
        _isApplyingBrowserSession = true;
        try { FileCards.SelectedItem = null; }
        finally { _isApplyingBrowserSession = false; }
        QueueFolderViewRestore(new DesktopFolderViewSession { Search = SearchBox.Text, Page = Math.Max(0, _page) });
        QueueBrowserSessionSave();
    }

    private void QueueFolderViewRestore(DesktopFolderViewSession view)
    {
        _pendingFolderViewSession = view;
        _browserRestoreVersion++;
        ContentScroll.LayoutUpdated -= OnBrowserRestoreLayoutUpdated;
        ContentScroll.LayoutUpdated += OnBrowserRestoreLayoutUpdated;
        ScheduleFolderViewRestore();
    }

    private void ScheduleFolderViewRestore()
    {
        if (_pendingFolderViewSession is null || _browserRestoreQueued || IsClosed || !_browserSessionInitialized) return;
        _browserRestoreQueued = true;
        int version = _browserRestoreVersion;
        Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, () =>
        {
            _browserRestoreQueued = false;
            if (IsClosed || !_browserSessionInitialized) return;
            if (version != _browserRestoreVersion) { ScheduleFolderViewRestore(); return; }
            if (_isRefreshing || _pendingFolderViewSession is not { } view || ContentScroll.ViewportHeight <= 0
                || !ContentScroll.IsMeasureValid || !ContentScroll.IsArrangeValid) return;
            _isApplyingBrowserSession = true;
            try
            {
                ContentScroll.ScrollToVerticalOffset(view.ScrollOffset);
                ContentScroll.UpdateLayout();
                _pendingFolderViewSession = null;
                ContentScroll.LayoutUpdated -= OnBrowserRestoreLayoutUpdated;
            }
            finally { _isApplyingBrowserSession = false; }
            CaptureFolderViewSession();
            QueueBrowserSessionSave();
        });
    }

    private void CancelFolderViewRestore()
    {
        _browserRestoreVersion++;
        _pendingFolderViewSession = null;
        ContentScroll.LayoutUpdated -= OnBrowserRestoreLayoutUpdated;
    }

    private void QueueBrowserSessionSave()
    {
        if (!_browserSessionInitialized || !_canSaveBrowserSession || _isApplyingBrowserSession || IsClosed || _browserSaveTimer is null) return;
        _browserSavedOnClosing = false;
        _browserSaveTimer.Stop(); _browserSaveTimer.Start();
    }

    private void SaveBrowserSession()
    {
        if (!_browserSessionInitialized || !_canSaveBrowserSession || _browserSettings is null) return;
        CaptureFolderViewSession();
        try
        {
            Rect normalBounds = RestoreBounds;
            bool useRestoreBounds = WindowState != WindowState.Normal && !normalBounds.IsEmpty
                && double.IsFinite(normalBounds.Width) && normalBounds.Width > 0
                && double.IsFinite(normalBounds.Height) && normalBounds.Height > 0;
            double width = useRestoreBounds ? normalBounds.Width : Width;
            double height = useRestoreBounds ? normalBounds.Height : Height;
            double left = useRestoreBounds ? normalBounds.Left : Left;
            double top = useRestoreBounds ? normalBounds.Top : Top;
            var session = new DesktopFolderBrowserSession
            {
                CurrentNodeKey = _currentNodeKey,
                AncestorKeys = _navigationAncestorKeys.ToArray(),
                Left = double.IsFinite(left) ? left : _browserSession?.Left,
                Top = double.IsFinite(top) ? top : _browserSession?.Top,
                Width = double.IsFinite(width) && width > 0 ? width : _browserSession?.Width,
                Height = double.IsFinite(height) && height > 0 ? height : _browserSession?.Height,
                IsMaximized = WindowState == WindowState.Maximized || WindowState == WindowState.Minimized && _wasBrowserMaximized,
                Views = new Dictionary<string, DesktopFolderViewSession>(_folderViewSessionDictionary, StringComparer.Ordinal)
            };
            _browserSettings.Save(NodeKey, session);
            _browserSession = session;
        }
        catch (Exception exception)
        {
            _canSaveBrowserSession = false;
            ReportError(exception);
        }
    }

    private void OnBrowserSaveTimer(object? sender, EventArgs e) { _browserSaveTimer?.Stop(); SaveBrowserSession(); }
    private void OnBrowserClosing(object? sender, CancelEventArgs e)
    {
        _browserSaveTimer?.Stop();
        SaveBrowserSession();
        _browserSavedOnClosing = true;
    }
    private void OnBrowserRestoreLayoutUpdated(object? sender, EventArgs e) => ScheduleFolderViewRestore();
    private void OnBrowserGeometryChanged(object sender, SizeChangedEventArgs e) => QueueBrowserSessionSave();
    private void OnBrowserLocationChanged(object? sender, EventArgs e)
    {
        if (WindowState != WindowState.Minimized) _wasBrowserMaximized = WindowState == WindowState.Maximized;
        QueueBrowserSessionSave();
    }

    private void OnBrowserLoaded(object sender, RoutedEventArgs e)
    {
        if (IsVisible && WindowState == WindowState.Normal) DesktopInterop.ConstrainWindow(this);
        ScheduleFolderViewRestore();
    }

    private void OnBrowserFileSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isRefreshing || _isApplyingBrowserSession || IsClosed) return;
        if (_pendingFolderViewSession is not null && FolderCards.SelectedItem is FolderRow && FileCards.SelectedItem is null)
        {
            // 子目录选择只清除文件的视觉高亮；保留原文件身份和待恢复位置供返回时使用。
            CaptureFolderViewSession(); QueueBrowserSessionSave();
            return;
        }
        CancelFolderViewRestore(); CaptureFolderViewSession(); QueueBrowserSessionSave();
    }

    private void OnBrowserScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (_isRefreshing || _isApplyingBrowserSession || IsClosed || _pendingFolderViewSession is not null) return;
        if (!ReferenceEquals(e.OriginalSource, ContentScroll)) return;
        CaptureFolderViewSession(); QueueBrowserSessionSave();
    }

    private void OnBrowserPointerScroll(object sender, MouseWheelEventArgs e) => CancelFolderViewRestore();
    private void OnBrowserKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Up or Key.Down or Key.PageUp or Key.PageDown or Key.Home or Key.End or Key.Space) CancelFolderViewRestore();
    }

    private void OnBrowserPointerDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is not DependencyObject source) return;
        for (DependencyObject? current = source; current is not null && current != ContentScroll; current = GetParent(current))
        {
            // 子文件夹导航必须先捕获尚未落地的旧位置，再应用目标会话。
            if (current == FolderCards) return;
        }
        CancelFolderViewRestore();
    }
}
