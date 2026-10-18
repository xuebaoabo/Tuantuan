using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using System.Text.Json;
using Tuantuan.Files.Views;

namespace Tuantuan.Files;

/// <summary>引用收纳、文件与事项同屏处理的原生文件工作台。</summary>
internal sealed partial class FilesWindow : Window
{
    #region 工作台状态
    private readonly FileAssistantService _service;
    private readonly FilesWorkbenchView _shell = new();
    private readonly FilesListPage _fileListPage;
    private readonly StackPanel _navigation;
    private readonly Grid _workspace;
    private readonly StackPanel _inspector;
    private readonly ColumnDefinition _inspectorColumn;
    private readonly TextBlock _receiptText;
    private readonly TextBlock _status;
    private readonly TextBlock _speech;
    private readonly List<string> _receiptList = [];
    private readonly HashSet<string> _checkedIdSet = [];
    private readonly ObservableCollection<FileRow> _rowList = [];
    private Dictionary<string, int> _collectionColorIndexDictionary = new(StringComparer.Ordinal);
    private readonly DispatcherTimer _searchTimer = new() { Interval = TimeSpan.FromMilliseconds(260) };
    private readonly DispatcherTimer _refreshTimer = new() { Interval = TimeSpan.FromMilliseconds(450) };
    private readonly TextBox _search;
    private readonly ComboBox _searchScope;
    private readonly ComboBox _typeFilter = FileUi.Choice(["全部类型", ".pdf", ".docx", ".xlsx", ".txt", ".md", ".csv", ".json", ".png", ".jpg", ".jpeg", ".gif", ".svg", ".zip", ".mp3", ".mp4"]);
    private readonly WrapPanel _batchBar;
    private readonly TextBlock _resultSummary;
    private readonly TextBlock _receiptCount;
    private readonly TextBlock _locationSummary;
    private Button? _receiptAnchor;
    private Popup? _receiptPopup;
    private bool _inspectorRequested = true;
    private double _contentWidth = 1392;
    private string _category = "all";
    private string _view = "inbox";
    private string? _currentId;
    private string? _collectionId;
    private FileQuery _filters = new();
    private bool _isGrid;
    private bool _isClosed;
    private bool _isRefreshing;
    private bool _isRestoringSelection;
    private bool _isSelectingFiles;
    private bool _isApplyingFileTheme;
    private long _selectionVersion;
    private long _catalogRevision;
    private int _page;
    private int _resultCount;
    private DataGrid? _fileGrid;
    private string? _noteDraftId;
    private TextBox? _noteEditor;
    private FrameworkElement? _intakeAnchor;
    #endregion

    internal FilesWindow(FileAssistantService service)
    {
        _service = service;
        _fileListPage = _shell.StartPage;
        _navigation = _shell.NavigationPanel; _workspace = _shell.Workspace; _inspector = _shell.InspectorPanel;
        _inspectorColumn = _shell.InspectorColumn; _receiptText = _shell.ReceiptText; _receiptCount = _shell.ReceiptCount;
        _status = _shell.StatusText; _speech = _shell.SpeechText; _locationSummary = _shell.LocationSummary;
        _search = _fileListPage.SearchBox; _searchScope = _fileListPage.SearchScope;
        _batchBar = _fileListPage.BatchBar; _resultSummary = _fileListPage.ResultSummary;
        Title = "团团 · 文件"; Width = 1392; Height = 780; MinWidth = 1000; MinHeight = 620;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = FileUi.Cream; Foreground = FileUi.Ink;
        FileUi.ApplyWindowChrome(this);
        FileTheme.Attach(this, _service.Store);
        AllowDrop = true;
        BuildWindow();
        RestorePlacement();
        _contentWidth = Width; UpdateInspectorWidth();
        _search.ToolTip = "搜索文件名、路径、集合、标签与备注；Ctrl+K 聚焦";
        _typeFilter.IsEditable = true;
        _typeFilter.IsTextSearchEnabled = false;
        _typeFilter.ToolTip = "选择类型，或输入扩展名（例如 .pptx）后按回车";
        _typeFilter.KeyDown += (_, e) => { if (e.Key == Key.Enter) { _page = 0; RefreshWorkspace(); e.Handled = true; } };
        _search.TextChanged += (_, _) => { if (!_isRefreshing) { _searchTimer.Stop(); _searchTimer.Start(); } };
        _searchTimer.Tick += (_, _) => { _searchTimer.Stop(); _page = 0; RefreshWorkspace(); };
        _refreshTimer.Tick += (_, _) =>
        {
            if (Keyboard.FocusedElement is TextBox editor && editor != _search) return;
            _refreshTimer.Stop(); RefreshWorkspace();
        };
        _searchScope.SelectionChanged += (_, _) => { if (!_isRefreshing) { _page = 0; RefreshWorkspace(); } };
        _typeFilter.SelectionChanged += (_, _) => { if (!_isRefreshing) { _page = 0; RefreshWorkspace(); } };
        _service.Changed += OnServiceChanged;
        _service.Catalog.Changed += OnCatalogChanged;
        _service.Receipt += OnReceipt;
        PreviewKeyDown += OnPreviewKeyDown;
        DragOver += OnDragOver;
        Drop += OnDrop;
        Closing += (_, e) =>
        {
            if (!SaveNoteDraft()) { e.Cancel = true; return; }
            SaveWorkspaceSession(); _isClosingWorkspace = true;
        };
        Closed += (_, _) =>
        {
            FileTheme.Changed -= OnFileThemeChanged;
            SavePlacement(); _isClosed = true; _searchTimer.Stop(); _refreshTimer.Stop();
            CancelWorkspaceViewportRestore();
            if (_receiptPopup is not null) _receiptPopup.IsOpen = false;
            StopImagePreviews();
            _service.Changed -= OnServiceChanged; _service.Receipt -= OnReceipt;
            _service.Catalog.Changed -= OnCatalogChanged;
            _evaluationCancellation?.Cancel(); _evaluationCancellation?.Dispose();
            _countsCancellation?.Cancel(); _countsCancellation?.Dispose();
        };
        RestoreCollectionExpansionState();
        RestoreWorkspaceSession();
        RefreshWorkspace();
        RestoreWorkspaceSidebarFile();
        WireWorkspaceSessionEvents();
        if (_service.Catalog.LoadOperations(kind: FileActionKind.ClassifyFolder, status: FileOperationStatus.NeedsReview, limit: 1).Count > 0)
            OnReceipt(new FileReceipt("有上次中断的文件夹归类。请在操作记录中核对磁盘结果，再补齐归类。", true, DateTimeOffset.Now));
        if (_service.Catalog.LoadOperations(kind: FileActionKind.SmartClassify, status: FileOperationStatus.NeedsReview, limit: 1).Count > 0)
            OnReceipt(new FileReceipt("有上次中断的智能分类，请在操作记录中核对并补齐。", true, DateTimeOffset.Now));
    }

    internal event Action? CompactRequested;

    /// <summary>在轻面板、桌宠和事项窗口之间保留视图与当前文件上下文。</summary>
    internal void NavigateTo(string view, string? fileId = null, Action? prepare = null)
    {
        bool previewRequested = view == "preview";
        if (previewRequested) view = _service.Catalog.CountFiles(new FileQuery { Inbox = true }) > 0 ? "inbox" : "all";
        if (!SaveNoteDraft()) return;
        CaptureCurrentCollectionSession();
        CaptureWorkspaceViewport();
        double sidebarOffset = (_pendingWorkspaceViewport ?? _workspaceViewport).SidebarVertical;
        CancelWorkspaceViewportRestore();
        string? preferredCollectionNodeKey = _collectionNodeKey;
        bool restoredCollection = false;
        _selectionVersion++;
        bool wasRefreshing = _isRefreshing;
        _isRefreshing = true;
        try
        {
            // 先缓存离开的集合，再应用本次入口明确要求的筛选重置。
            prepare?.Invoke();
            if (previewRequested)
            {
                _filters = new FileQuery(); _category = "all"; _search.Text = ""; _typeFilter.SelectedIndex = 0; _typeFilter.Text = "全部类型"; _searchScope.SelectedIndex = 0;
            }
            _view = view; _collectionId = null; _collectionNodeKey = null; _page = 0;
            if (view.StartsWith("collection:", StringComparison.Ordinal))
            {
                _collectionId = view[11..]; _collectionNodeKey = view; _view = "collection";
            }
            else if (view.StartsWith("folder-group:", StringComparison.Ordinal)) { _collectionNodeKey = view; _view = "collection"; }
            if (_view == "collection")
            {
                _filters = _filters with { CollectionId = null, CollectionIds = [] };
                _revealCollectionSelection = true;
            }
            _currentId = fileId;
            if (view is not ("duplicates" or "rules" or "locations" or "history" or "recycle" or "desktop-folders")) SetFileSelectionMode(false);
            if (fileId is not null) { _view = "all"; _collectionId = null; _collectionNodeKey = null; _category = "all"; _search.Text = _service.Catalog.FindFile(fileId)?.Path ?? ""; _filters = new FileQuery(); _typeFilter.SelectedIndex = 0; _searchScope.SelectedIndex = 0; }
            else if (_view == "collection" && _collectionNodeKey is not null)
                restoredCollection = RestoreCollectionSession(_collectionNodeKey, sidebarOffset, useHistory: prepare is null);
        }
        finally { _isRefreshing = wasRefreshing; }
        _searchTimer.Stop(); _refreshTimer.Stop();
        RefreshWorkspace();
        if (restoredCollection) RestoreWorkspaceSidebarFile();
        if (fileId is not null && _currentId == fileId) Run(() => RevealCurrentCollectionFile(preferredCollectionNodeKey));
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        if (previewRequested) Dispatcher.BeginInvoke(() => RunAsync(StartSmartOrganizationAsync));
    }

    #region 外观与导航
    private void BuildWindow()
    {
        Content = _shell;
        _shell.RootLayout.SizeChanged += (_, e) => { _contentWidth = e.NewSize.Width; UpdateInspectorWidth(); };
        _shell.Titlebar.MouseLeftButtonDown += (_, e) =>
        {
            if (!IsTitlebarDragSource(e.OriginalSource as DependencyObject)) return;
            if (e.ClickCount == 2) WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
            else if (IsVisible && e.LeftButton == MouseButtonState.Pressed) DragMove();
        };
        _shell.MascotButton.Click += (_, _) => _speech.Text = "把零散文件交给我吧，整理之前先给你看清楚～";
        _shell.PrivacyButton.Click += (_, _) => FileUi.ShowText(this, "文件权限与隐私", "文件助手仅管理主动收纳的文件及授权目录。默认收纳只记录引用，不移动原文件。正文提取、搜索和查重在本机进行。真实移动、复制、改名与回收均先展示预览。" );
        _receiptAnchor = _shell.ReceiptsButton; _shell.ReceiptsButton.Click += (_, _) => ShowReceipts();
        _shell.RefreshButton.Click += (_, _) =>
        {
            if (_view == "desktop-folders") _desktopFoldersPage?.ReloadButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            else RunAsync(() => _view == "rules" ? PreviewRulesAsync(null) : StartSmartOrganizationAsync());
        };
        _shell.MinimizeButton.Click += (_, _) => WindowState = WindowState.Minimized;
        _shell.MaximizeButton.Click += (_, _) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        _shell.CloseButton.Click += (_, _) => Close();
        foreach (Button button in new[] { _shell.InboxButton, _shell.AllButton, _shell.StarredButton, _shell.RecentButton, _shell.RulesButton, _shell.DuplicatesButton, _shell.LocationsButton, _shell.DesktopFoldersButton })
            button.Click += (_, _) => NavigateTo((string)button.Tag);
        _shell.AddCollectionButton.Click += (_, _) => EditCollection(null);
        _shell.MoreButton.Click += (_, _) => ShowMoreMenu();
        WireFilePageEvents();
        _shell.AppearanceChoice.SelectionChanged += (_, _) =>
        {
            if (!_isApplyingFileTheme && _shell.AppearanceChoice.SelectedValue is string mode)
            {
                try { FileTheme.SetMode(_service.Store, mode); }
                catch (Exception exception) { OnFileThemeChanged(); NotifyFailure("切换界面样式", exception); }
            }
        };
        FileTheme.Changed += OnFileThemeChanged;
        OnFileThemeChanged();
    }

    private void OnFileThemeChanged()
    {
        if (_isClosed) return;
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(OnFileThemeChanged); return; }
        _isApplyingFileTheme = true;
        try
        {
            _shell.AppearanceChoice.SelectedValue = FileTheme.CurrentMode;
            foreach (FileRow row in _rowList) row.NotifyThemeChanged();
        }
        finally { _isApplyingFileTheme = false; }
    }

    internal static bool IsTitlebarDragSource(DependencyObject? source) => source is not null
        && FindAncestor<ButtonBase>(source) is null
        && FindAncestor<TextBoxBase>(source) is null
        && FindAncestor<Selector>(source) is null
        && FindAncestor<MenuBase>(source) is null;

    private void UpdateInspectorWidth()
    {
        bool isFileView = _view is not ("rules" or "duplicates" or "locations" or "history" or "recycle" or "desktop-folders");
        double width = _contentWidth < 1180 ? 320 : 340;
        if (!isFileView || !_inspectorRequested) width = 0;
        _inspectorColumn.Width = new GridLength(width);
    }

    private void RenderNavigation()
    {
        RefreshCollectionTree();
        // 同一次导航刷新共用集合顺序，避免每创建一个侧栏节点都查询整个集合表。
        _collectionColorIndexDictionary = _service.Catalog.LoadCollections()
            .Select((collection, index) => (collection.Id, Index: index))
            .ToDictionary(entry => entry.Id, entry => entry.Index, StringComparer.Ordinal);
        _shell.InboxCount.Text = _service.Catalog.CountFiles(new FileQuery { Inbox = true }).ToString();
        _shell.AllCount.Text = _service.Catalog.CountFiles().ToString();
        _shell.StarredCount.Text = _service.Catalog.CountFiles(new FileQuery { Starred = true }).ToString();
        _shell.RulesCount.Text = _service.Catalog.LoadRules().Count + " 规则";
        _shell.DuplicatesCount.Text = _service.Duplicates.CurrentGroups.Count + " 组";
        _shell.LocationsCount.Text = _service.Catalog.LoadLocations().Count.ToString();
        foreach (Button button in new[] { _shell.InboxButton, _shell.AllButton, _shell.StarredButton, _shell.RecentButton, _shell.RulesButton, _shell.DuplicatesButton, _shell.LocationsButton, _shell.DesktopFoldersButton })
        {
            bool selected = _view == (string)button.Tag;
            FileUi.SetThemeBrush(button, System.Windows.Controls.Control.BackgroundProperty, selected ? FileUi.Brush("#FFFFFF") : Brushes.Transparent);
            FileUi.SetThemeBrush(button, System.Windows.Controls.Control.BorderBrushProperty, selected ? FileUi.Line : Brushes.Transparent);
            button.FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal;
        }
        RenderCollectionNodes();
    }

    private Brush GetCollectionColor(string id)
    {
        int index = _collectionColorIndexDictionary.GetValueOrDefault(id);
        string[] colors = ["#5B8DEF", "#E08A3C", "#9B6EF3", "#478767", "#D6574E"];
        return FileUi.Brush(colors[index % colors.Length]);
    }

    private void RefreshWorkspace()
    {
        if (_isClosed || _isRefreshing) return;
        bool restoreSearchFocus = Keyboard.FocusedElement == _search;
        int searchCaret = _search.CaretIndex;
        _isRefreshing = true;
        try
        {
            if (!SaveNoteDraft()) return;
            RenderNavigation(); UpdateInspectorWidth();
            UpdateTaskStatus();
            switch (_view)
            {
                case "rules": RenderRules(); break;
                case "duplicates": RenderDuplicates(); break;
                case "locations": RenderLocations(); break;
                case "desktop-folders": RenderDesktopFolders(); break;
                case "history": case "recycle": RenderHistory(); break;
                default: RenderFiles(); break;
            }
            RenderInspector();
            UpdateCollectionFileSelection();
        }
        catch (Exception exception) { NotifyFailure("刷新文件工作台", exception); }
        finally
        {
            _isRefreshing = false;
            if (restoreSearchFocus) { _search.Focus(); _search.CaretIndex = Math.Min(searchCaret, _search.Text.Length); }
        }
    }
    #endregion

    #region 文件列表与筛选
    private FileQuery CreateQuery() => _filters with
    {
        Search = _search.Text, SearchContent = _searchScope.SelectedIndex == 1,
        Inbox = _view == "inbox" ? true : null, Starred = _view == "starred" ? true : null,
        RecentlyOpened = _view == "recent", CollectionId = _filters.CollectionId,
        CollectionIds = _view == "collection" && _selectedCollectionNode is not null ? _selectedCollectionNode.CollectionIds.ToArray() : [],
        Extension = ReadExtensionFilter(), Extensions = GetCategoryExtensions(),
        ExcludeExtensions = _category == "other" ? [".pdf", ".docx", ".txt", ".md", ".xlsx", ".csv", ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".tif", ".tiff", ".svg", ".zip", ".7z", ".rar"] : [],
        SortBy = _view == "recent" ? "opened" : _filters.SortBy,
        Offset = _page * 200, Limit = 200
    };

    private IReadOnlyList<string> GetCategoryExtensions() => _category switch
    {
        "doc" => [".pdf", ".docx", ".txt", ".md"], "sheet" => [".xlsx", ".csv"],
        "image" => [".png", ".jpg", ".jpeg", ".bmp", ".gif", ".tif", ".tiff", ".svg"],
        "archive" => [".zip", ".7z", ".rar"], _ => []
    };

    private string? ReadExtensionFilter()
    {
        string extension = (_typeFilter.SelectedItem as string ?? _typeFilter.Text).Trim();
        if (extension.Length == 0 || extension == "全部类型") return null;
        return extension.StartsWith('.') ? extension : "." + extension;
    }

    private void RenderFiles()
    {
        FileQuery query = CreateQuery();
        IReadOnlyList<ManagedFile> files = _service.Catalog.LoadFiles(query);
        _resultCount = _service.Catalog.CountFiles(query);
        IReadOnlyList<FileCollection> collections = _service.Catalog.LoadCollections();
        IReadOnlyDictionary<string, FileRuleEvaluation> evaluations = GetOrQueueEvaluations(files);
        _isRestoringSelection = true;
        try
        {
            SynchronizeFileRows(files, evaluations, collections);
            if (_currentId is not null && !_rowList.Any(row => row.Id == _currentId)) _currentId = null;
            _currentId ??= _rowList.FirstOrDefault()?.Id;
            _fileGrid!.SelectedItem = _rowList.FirstOrDefault(row => row.Id == _currentId);
            foreach (FileRow row in _rowList) row.NotifySelectionChanged();
        }
        finally { _isRestoringSelection = false; }
        UpdateFilePageChrome();
        AttachWorkspacePage(_fileListPage);
    }

    private static TextBlock CompactText(string text, double size, Brush? brush = null, bool bold = false)
    {
        TextBlock label = FileUi.Text(text, size, brush, bold); label.TextWrapping = TextWrapping.NoWrap;
        label.TextTrimming = TextTrimming.CharacterEllipsis; label.LineHeight = size == 12 ? 16 : size * 1.5; label.Margin = new Thickness(0, 1, 0, 1); return label;
    }

    private bool SelectCurrent(string id)
    {
        if (!SaveNoteDraft()) return false;
        CancelWorkspaceViewportRestore();
        _currentId = id;
        foreach (FileRow row in _rowList) row.NotifySelectionChanged();
        if (_inspectorColumn.Width.Value == 0) { _inspectorRequested = true; UpdateInspectorWidth(); }
        RenderInspector();
        Run(() => RevealCurrentCollectionFile());
        return true;
    }

    private void RenderBatchBar()
    {
        if (_checkedIdSet.Count > 0 && !_isSelectingFiles)
        {
            _isSelectingFiles = true;
            foreach (FileRow row in _rowList) row.NotifySelectionChanged();
        }
        _batchBar.Visibility = _isSelectingFiles ? Visibility.Visible : Visibility.Collapsed;
        _fileListPage.SelectionColumn.Visibility = _batchBar.Visibility;
        _fileListPage.SelectionModeButton.Content = _isSelectingFiles ? "退出选择" : "批量选择";
        _fileListPage.SelectionModeButton.ToolTip = _isSelectingFiles ? "退出批量选择并清空勾选" : "显示勾选框，批量操作文件";
        _fileListPage.BatchCount.Text = $"已勾选 {_checkedIdSet.Count} 份";
        _fileListPage.BatchSelectAll.Visibility = _resultCount > 200 ? Visibility.Visible : Visibility.Collapsed;
        foreach (Button button in _batchBar.Children.OfType<Button>().Where(button => button.Tag is string))
            button.IsEnabled = _checkedIdSet.Count > 0;
    }

    private void SetFileSelectionMode(bool enabled)
    {
        _selectionVersion++;
        _isSelectingFiles = enabled;
        if (!enabled) _checkedIdSet.Clear();
        foreach (FileRow row in _rowList) row.NotifySelectionChanged();
        RenderBatchBar();
    }

    private void SelectCurrentPage()
    {
        SetFileSelectionMode(true);
        foreach (FileRow row in _rowList) row.IsChecked = true;
        RenderBatchBar();
    }

    private void ClearCheckedFiles()
    {
        _selectionVersion++;
        _checkedIdSet.Clear();
        foreach (FileRow row in _rowList) row.NotifySelectionChanged();
        RenderBatchBar();
    }

    private IReadOnlyList<ManagedFile> SelectedFiles() => _checkedIdSet.Select(id => _service.Catalog.FindFile(id, includeContent: false)).OfType<ManagedFile>().Where(file => file.IsManaged).ToList();

    private IReadOnlyList<ManagedFile> CurrentScopeFiles() => _checkedIdSet.Count > 0 ? SelectedFiles() : _rowList.Select(row => row.File).ToList();

    private async Task SelectAllResultsAsync()
    {
        SetFileSelectionMode(true);
        long version = _selectionVersion;
        FileQuery scope = CreateQuery();
        string[] fileIds = await _service.RunBackgroundAsync("选择当前筛选范围的全部结果", async (task, token) =>
        {
            var idList = new List<string>();
            int total = _service.Catalog.CountFiles(scope);
            for (int offset = 0; ; offset += 2000)
            {
                await task.WaitIfPausedAsync(token);
                IReadOnlyList<ManagedFile> batch = _service.Catalog.LoadFiles(scope with { Offset = offset, Limit = 2000 });
                idList.AddRange(batch.Select(file => file.Id)); task.Report(idList.Count, total);
                if (batch.Count < 2000) break;
            }
            return idList.ToArray();
        });
        // 清空、退出、再次全选或导航后的迟到结果不能恢复旧的勾选。
        if (_isClosed || !_isSelectingFiles || version != _selectionVersion) return;
        _selectionVersion++;
        _checkedIdSet.Clear(); foreach (string id in fileIds) _checkedIdSet.Add(id);
        _service.Notify($"已选择当时筛选范围中的 {fileIds.Length} 份文件。批量操作仅作用于这些身份。"); RefreshWorkspace();
    }
    #endregion

    #region 事件与窗口持久化
    private void OnServiceChanged()
    {
        if (_isClosed) return;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => { if (!_isClosed) UpdateTaskStatus(); }));
    }

    private void UpdateTaskStatus()
    {
        _status.Text = $"已收纳 {_service.Catalog.CountFiles()} 份文件 · {_service.Tasks.Count(task => !task.IsFinished)} 个进行中任务";
        _locationSummary.Text = $"{_service.Catalog.LoadLocations().Count} 个守护目录";
    }

    private void QueueWorkspaceRefresh()
    {
        if (_isClosed) return;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => { if (!_isClosed && !_refreshTimer.IsEnabled) _refreshTimer.Start(); }));
    }

    private void OnCatalogChanged()
    {
        Interlocked.Increment(ref _catalogRevision); QueueWorkspaceRefresh();
    }

    private void OnReceipt(FileReceipt receipt)
    {
        if (_isClosed) return;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            _receiptList.Insert(0, $"{(receipt.Time ?? DateTimeOffset.Now).ToLocalTime():HH:mm:ss}  {receipt.Message}");
            if (_receiptList.Count > 100) _receiptList.RemoveAt(_receiptList.Count - 1);
            _receiptText.Text = receipt.Message; _receiptCount.Text = _receiptList.Count.ToString();
            FileUi.SetThemeBrush(_receiptText, System.Windows.Controls.Control.ForegroundProperty, receipt.IsError ? FileUi.Danger : FileUi.Ink);
            _receiptText.ToolTip = receipt.Message; _speech.Text = "团团说：" + receipt.Message;
        }));
    }

    private void Run(Action action)
    {
        try { action(); }
        catch (Exception exception) { NotifyFailure("文件操作", exception); }
    }

    private void RunAsync(Func<Task> action) => _ = RunObservedAsync(action);

    private async Task RunObservedAsync(Func<Task> action)
    {
        try { await action(); }
        catch (OperationCanceledException) { _service.Notify("已停止后续项目，已完成的变更仍然保留。"); }
        catch (Exception exception) { NotifyFailure("文件操作", exception); }
    }

    private void NotifyFailure(string action, Exception exception)
    {
        System.Diagnostics.Trace.TraceError("{0}: {1}", action, exception);
        _service.Notify(action + "未完成：" + exception.Message, true);
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && _isSelectingFiles && Keyboard.FocusedElement is not TextBoxBase
            && _view is not ("rules" or "duplicates" or "locations" or "history" or "recycle" or "desktop-folders"))
        { SetFileSelectionMode(false); e.Handled = true; return; }
        if (e.Key == Key.A && Keyboard.Modifiers == ModifierKeys.Control && Keyboard.FocusedElement is not TextBox && Keyboard.FocusedElement is not PasswordBox && _view is not ("rules" or "duplicates" or "locations" or "history" or "recycle" or "desktop-folders"))
        { SelectCurrentPage(); e.Handled = true; return; }
        if (e.Key == Key.K && Keyboard.Modifiers == ModifierKeys.Control && Keyboard.FocusedElement is not TextBox)
        { _search.Focus(); e.Handled = true; }
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Link : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] paths) RunAsync(() => _service.IntakeAsync(paths));
        e.Handled = true;
    }

    private void PickFiles()
    {
        FileUi.ShowIntakeSourceMenu(this, _intakeAnchor ?? this, ConfigureIntake);
    }

    private void ConfigureIntake(string[] paths, bool containsFolders)
    {
        var form = new FileForm(this, containsFolders ? $"收纳 {paths.Length} 个文件夹中的文件" : $"收纳 {paths.Length} 份真实文件");
        var options = new FileIntakeOptionsView();
        options.FolderOptions.Visibility = containsFolders ? Visibility.Visible : Visibility.Collapsed;
        options.SelectedPaths.Text = string.Join("\n", paths);
        ComboBox mode = options.IntakeMode;
        TextBox target = options.TargetDirectory;
        ComboBox conflict = options.ConflictPolicy;
        options.PickTargetButton.Click += (_, _) =>
        {
            string? path = FileUi.PickFolder(form, "选择收纳目标");
            if (path is not null) target.Text = path;
        };
        options.Explanation.Text = containsFolders
            ? "本次只收纳所选范围内的文件，不开启目录监控。复制或移动保留文件夹层级，空文件夹不参与；移动完成后空的源文件夹仍保留。所有路径变更先预览再确认。"
            : "复制与移动会先显示逐项路径对照；确认预览后才执行。仅收纳这些文件，不扫描整个父目录。";
        form.Fields.Children.Add(options);
        form.Validate = () => mode.SelectedIndex > 0 && !Directory.Exists(target.Text) ? "请选择可访问的目标目录。" : null;
        if (form.ShowDialog() != true) return;
        bool includeSubdirectories = options.IncludeSubdirectories.IsChecked != false;
        bool classifyByFolder = options.ClassifyByFolder.IsChecked != false;
        if (mode.SelectedIndex == 0) RunAsync(async () =>
        {
            await _service.IntakeAsync(paths, includeSubdirectories: includeSubdirectories, classifyByFolder: classifyByFolder);
            if (containsFolders && classifyByFolder) NavigateToFolderCollections(paths);
        });
        else RunAsync(async () =>
        {
            FileOperationPlan plan = await _service.PreviewIntakeAsync(paths, mode.SelectedIndex == 1 ? FileIntakeKind.Copy : FileIntakeKind.Move, target.Text, (FileConflictPolicy)conflict.SelectedIndex, includeSubdirectories: includeSubdirectories, classifyByFolder: classifyByFolder);
            await ConfirmAndExecutePlanAsync(plan, true);
        });
    }

    private void ShowReceipts()
    {
        if (_receiptAnchor is null) return;
        if (_receiptPopup?.IsOpen == true) { _receiptPopup.IsOpen = false; return; }
        var content = new StackPanel();
        var heading = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 0, 0, 8) };
        Button clear = FileUi.TextButton("清空提示", () =>
        {
            _receiptList.Clear(); _receiptText.Text = "提示已清空"; _receiptCount.Text = "0";
            if (_receiptPopup is not null) _receiptPopup.IsOpen = false;
        }, FileUi.Caramel);
        clear.FontSize = 10; DockPanel.SetDock(clear, Dock.Right); heading.Children.Add(clear);
        heading.Children.Add(FileUi.Text("🐾 团团操作回执记录", 12, FileUi.Ink, true));
        content.Children.Add(new Border { BorderBrush = FileUi.Line, BorderThickness = new Thickness(0, 0, 0, 1), Child = heading });
        var entries = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
        if (_receiptList.Count == 0) entries.Children.Add(FileUi.Text("暂无消息。完整操作记录独立保存。", 11, FileUi.Muted));
        for (int index = 0; index < _receiptList.Count; index++)
        {
            string receipt = _receiptList[index];
            var row = new DockPanel { LastChildFill = true };
            string time = receipt.Length >= 8 ? receipt[..8] : "";
            string message = receipt.Length > 10 ? receipt[10..] : receipt;
            TextBlock timestamp = FileUi.Text(time, 9, FileUi.Brush("#BCA99F")); timestamp.Margin = new Thickness(8, 0, 0, 0); DockPanel.SetDock(timestamp, Dock.Right); row.Children.Add(timestamp);
            row.Children.Add(FileUi.Text(message, 11, index == 0 ? FileUi.Ink : FileUi.Muted));
            entries.Children.Add(new Border { Background = index == 0 ? FileUi.Brush("#FFF7F0") : FileUi.Cream,
                CornerRadius = new CornerRadius(12), Padding = new Thickness(8), Margin = new Thickness(0, 0, 0, 5), Child = row });
        }
        ScrollViewer scroll = FileUi.Scroll(entries); scroll.MaxHeight = 224; content.Children.Add(scroll);
        Button fullHistory = FileUi.TextButton("打开完整操作记录 →", () => { if (_receiptPopup is not null) _receiptPopup.IsOpen = false; NavigateTo("history"); }, FileUi.Caramel);
        fullHistory.HorizontalAlignment = HorizontalAlignment.Right; fullHistory.FontSize = 10; content.Children.Add(fullHistory);
        Border card = FileUi.Card(content); card.Width = 320; card.Padding = new Thickness(12); card.Margin = new Thickness(8);
        card.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/Tuantuan;component/Files/Shared/Styles/FileVisuals.xaml", UriKind.Relative) });
        _receiptPopup = new Popup { PlacementTarget = _receiptAnchor, Placement = PlacementMode.Bottom,
            AllowsTransparency = true, StaysOpen = false, HorizontalOffset = _receiptAnchor.ActualWidth - 328,
            VerticalOffset = 2, Child = card, PopupAnimation = PopupAnimation.Fade, IsOpen = true };
    }

    private void ShowTasks()
    {
        var dialog = new FileForm(this, "后台任务");
        void RenderTasks()
        {
            dialog.Fields.Children.Clear();
            foreach (FileBackgroundTask task in _service.Tasks)
            {
                var card = new StackPanel(); card.Children.Add(FileUi.Text(task.Name, 14, bold: true));
                card.Children.Add(FileUi.Text($"{task.Status} · 已处理 {task.Completed}" + (task.Total.HasValue ? $" / {task.Total}" : "") + "\n" + task.Error, 12, FileUi.Muted));
                if (!task.IsFinished)
                {
                    var actions = new WrapPanel(); actions.Children.Add(FileUi.Button(task.IsPaused ? "继续" : "暂停", () => { if (task.IsPaused) task.Resume(); else task.Pause(); }));
                    actions.Children.Add(FileUi.Button("取消后续项目", task.Cancel)); card.Children.Add(actions);
                }
                dialog.Fields.Children.Add(FileUi.Card(card));
            }
            if (_service.Tasks.Count == 0) dialog.Fields.Children.Add(FileUi.Text("当前没有后台任务。"));
        }
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
        timer.Tick += (_, _) => RenderTasks(); dialog.Closed += (_, _) => timer.Stop(); RenderTasks(); timer.Start();
        dialog.ShowDialog();
    }

    private void RestorePlacement()
    {
        FileWindowPlacement placement = _service.Store.GetSetting("files.workbench.window", new FileWindowPlacement());
        if (placement.Width < MinWidth || placement.Height < MinHeight) return;
        Width = Math.Min(placement.Width, SystemParameters.WorkArea.Width); Height = Math.Min(placement.Height, SystemParameters.WorkArea.Height);
        Left = Math.Clamp(placement.Left, SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - Math.Min(Width, SystemParameters.VirtualScreenWidth));
        Top = Math.Clamp(placement.Top, SystemParameters.VirtualScreenTop, SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - Math.Min(Height, SystemParameters.VirtualScreenHeight));
        WindowStartupLocation = WindowStartupLocation.Manual;
    }

    private void SavePlacement() => Run(() => _service.Store.SetSetting("files.workbench.window", new FileWindowPlacement { Left = RestoreBounds.Left, Top = RestoreBounds.Top, Width = RestoreBounds.Width, Height = RestoreBounds.Height }));

    private static void Detach(UIElement element)
    {
        if (VisualTreeHelper.GetParent(element) is Panel parent) parent.Children.Remove(element);
    }

    private static T? FindAncestor<T>(DependencyObject? source) where T : DependencyObject
    {
        while (source is not null)
        {
            if (source is T result) return result;
            source = source is Visual ? VisualTreeHelper.GetParent(source) : LogicalTreeHelper.GetParent(source);
        }
        return null;
    }
    #endregion

    private sealed class FileRow : INotifyPropertyChanged
    {
        private readonly FilesWindow _owner;
        private string _suggestedCollectionName = "集合";
        private string _renderSignature = "";
        private UIElement? _cardPreview;
        internal FileRow(FilesWindow owner, ManagedFile file, FileRuleEvaluation? evaluation, IReadOnlyList<FileCollection> collections)
        {
            _owner = owner; File = file;
            Update(file, evaluation, collections);
            StarCommand = new FileCommand(() => owner.Run(() =>
            {
                ManagedFile? current = FindManagedFileForAction();
                if (current is not null) owner._service.Catalog.SetStarred(current.Id, !current.Starred);
            }));
            OpenCommand = new FileCommand(() => { if (!owner._isClosed) owner.Run(() => owner._service.OpenFile(Id)); });
            RevealCommand = new FileCommand(() => { if (!owner._isClosed) owner.Run(() => owner._service.RevealFile(Id)); });
            CopyPathCommand = new FileCommand(() => owner.Run(() =>
            {
                ManagedFile? current = FindManagedFileForAction();
                if (current is null) return;
                Clipboard.SetText(current.Path); owner._service.Notify("已复制完整路径。");
            }));
            MoveCommand = new FileCommand(() => owner.RunAsync(() => StartFileOperationAsync(FileActionKind.Move)));
            RenameCommand = new FileCommand(() => owner.RunAsync(() => StartFileOperationAsync(FileActionKind.Rename)));
            ForgetCommand = new FileCommand(() => owner.RunAsync(async () =>
            {
                ManagedFile? current = FindManagedFileForAction();
                if (current is not null) await owner.RemoveFileIntakeAsync([current]);
            }));
            SelectPageCommand = new FileCommand(owner.SelectCurrentPage);
            ClearSelectionCommand = new FileCommand(owner.ClearCheckedFiles);
            SelectAllResultsCommand = new FileCommand(() => owner.RunAsync(owner.SelectAllResultsAsync));
            ShowAllFilesCommand = new FileCommand(() => owner.NavigateTo("all", prepare: () => { owner._filters = new FileQuery(); owner._category = "all"; }));
            InspectCommand = new FileCommand(() => owner.SelectCurrent(Id));
            ClassifyCommand = new FileCommand(() => owner.ConfirmFileCollection(File, SuggestedCollectionId));
            AdjustCollectionCommand = new FileCommand(() => owner.ConfirmFileCollection(File, null));
        }

        private ManagedFile? FindManagedFileForAction()
        {
            if (_owner._isClosed) return null;
            ManagedFile? current = _owner._service.Catalog.FindFile(Id, includeContent: false);
            if (current is { IsManaged: true }) return current;
            _owner._service.Notify("这份文件已移除收纳。", true);
            return null;
        }

        private Task StartFileOperationAsync(FileActionKind kind)
        {
            ManagedFile? current = FindManagedFileForAction();
            return current is null ? Task.CompletedTask : _owner.StartFileOperationAsync(kind, [current]);
        }

        public ManagedFile File { get; private set; }
        internal void Update(ManagedFile file, FileRuleEvaluation? evaluation, IReadOnlyList<FileCollection> collections)
        {
            string? suggestedId = evaluation?.State == FileRuleMatchState.Match ? evaluation.Rule?.Actions.FirstOrDefault(action => action.Kind == FileActionKind.AddCollection)?.TargetId : null;
            string suggestedName = collections.FirstOrDefault(collection => collection.Id == suggestedId)?.Name ?? "集合";
            string reason = evaluation is not null && evaluation.State != FileRuleMatchState.NoMatch ? evaluation.Reason : "";
            string signature = JsonSerializer.Serialize(file) + "|" + suggestedId + "|" + suggestedName + "|" + reason + "|" + _owner._collectionTreeSignature;
            if (signature == _renderSignature) return;
            if (File.Path != file.Path || File.Size != file.Size || File.ModifiedUtc != file.ModifiedUtc || File.ContentState != file.ContentState || File.ContentReadGranted != file.ContentReadGranted || File.ContentText != file.ContentText)
                _cardPreview = null;
            File = file; SuggestedCollectionId = suggestedId; _suggestedCollectionName = suggestedName; SuggestionReason = reason;
            _renderSignature = signature;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
        }
        internal void NotifySelectionChanged()
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsCurrent)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsChecked)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelectionMode)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasMoreResults)));
        }
        internal void NotifyThemeChanged() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
        public string SourceFolderPath => Path.GetDirectoryName(Source) ?? "";
        public string SourceDirectory => Path.GetFileName(SourceFolderPath);
        public bool HasContentMatch => ContentMatch.Length > 0;
        public bool HasPendingItems => File.PendingItemCount > 0;
        public bool IsOrganized => !File.Inbox;
        public bool IsCurrent => _owner._currentId == Id;
        public bool IsSelectionMode => _owner._isSelectingFiles;
        public bool HasMoreResults => _owner._resultCount > 200;
        public string PendingLabel => File.PendingItemCount + " 项待办";
        public string StatusLabel => File.Missing ? "文件失联" : "✓ 已整理";
        public Brush StatusBrush => File.Missing ? FileUi.Danger : FileUi.Brush("#478767");
        public string StarGlyph => File.Starred ? "★" : "☆";
        public string StarMenuText => File.Starred ? "取消星标收藏" : "加入星标收藏";
        public Brush StarBrush => File.Starred ? FileUi.Brush("#FBBF24") : FileUi.Brush("#BCA99F");
        public string ModifiedShort => File.ModifiedUtc.ToLocalTime().ToString("MM-dd HH:mm");
        public IReadOnlyList<FileMembershipLabel> MembershipLabels => FileMembershipLabels.CreateLabels(File, _owner._collectionTreeRoots);
        public UIElement CardPreview => _cardPreview ??= _owner.CreateImagePreview(File, 100)
            ?? CreateTextPreview();
        private TextBlock CreateTextPreview()
        {
            TextBlock text = FileUi.Text(File.ContentState == FileContentState.Ready ? _owner.ContentSnippet(File) : ContentStateText(File.ContentState), 11, FileUi.Muted);
            text.Height = 34; text.TextTrimming = TextTrimming.CharacterEllipsis;
            return text;
        }
        public string Id => File.Id;
        public string Name => File.Name;
        public string Extension => File.Extension;
        public bool Inbox => File.Inbox;
        public long SizeBytes => File.Size;
        public string Source => File.Path;
        public string ContentMatch => _owner._searchScope.SelectedIndex == 1 && _owner._search.Text.Length > 0 && File.ContentState == FileContentState.Ready
            ? "正文命中「" + _owner._search.Text + "」：" + _owner.ContentSnippet(File) : "";
        public string Collections => File.Collections.Count == 0 ? "未归入集合" : string.Join(" · ", File.Collections.Select(item => item.Name));
        public string Tags => (File.Tags.Count == 0 ? "暂无标签" : string.Join("  ", File.Tags.Select(item => "#" + item.Name))) + (SuggestionReason.Length == 0 ? "" : " · " + SuggestionReason);
        public string ItemSummary => (File.PendingItemCount, File.Links.Count) switch { (> 0, _) => $"{File.PendingItemCount} 项待跟进", (_, > 0) => $"{File.Links.Count} 个关联事项", _ => "暂无关联事项" };
        public string Status => (File.Missing, File.Inbox) switch { (true, _) => "文件失联 · 请重新定位", (_, true) => "待整理 · " + ContentStateText(File.ContentState), _ => "已处理 · " + ContentStateText(File.ContentState) };
        public string Size => FileUi.Size(File.Size);
        public string Modified => File.ModifiedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
        public string StarText => File.Starred ? "★ 已收藏" : "☆ 收藏";
        public string? SuggestedCollectionId { get; private set; }
        public string SuggestionReason { get; private set; } = "";
        public string ClassifyText
        {
            get
            {
                if (SuggestedCollectionId is not null) return "确认归入「" + _suggestedCollectionName + "」";
                return File.Inbox ? "选择集合 / 确认归类" : "调整集合";
            }
        }
        public ICommand StarCommand { get; }
        public ICommand OpenCommand { get; }
        public ICommand RevealCommand { get; }
        public ICommand CopyPathCommand { get; }
        public ICommand MoveCommand { get; }
        public ICommand RenameCommand { get; }
        public ICommand ForgetCommand { get; }
        public ICommand SelectPageCommand { get; }
        public ICommand ClearSelectionCommand { get; }
        public ICommand SelectAllResultsCommand { get; }
        public ICommand ShowAllFilesCommand { get; }
        public ICommand InspectCommand { get; }
        public ICommand ClassifyCommand { get; }
        public ICommand AdjustCollectionCommand { get; }
        public bool IsChecked
        {
            get => _owner._checkedIdSet.Contains(Id);
            set
            {
                if (value == IsChecked) return;
                _owner._selectionVersion++;
                if (value) _owner._checkedIdSet.Add(Id); else _owner._checkedIdSet.Remove(Id);
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsChecked))); _owner.RenderBatchBar();
            }
        }
        public event PropertyChangedEventHandler? PropertyChanged;
    }

    private sealed class FileCommand(Action action) : ICommand
    {
        public bool CanExecute(object? parameter) => true;
        public void Execute(object? parameter) => action();
        public event EventHandler? CanExecuteChanged { add { } remove { } }
    }
}

internal sealed record FileWindowPlacement
{
    public double Left { get; init; }
    public double Top { get; init; }
    public double Width { get; init; }
    public double Height { get; init; }
    public bool IsTopmost { get; init; } = true;
    public bool IsCollapsed { get; init; }
}
