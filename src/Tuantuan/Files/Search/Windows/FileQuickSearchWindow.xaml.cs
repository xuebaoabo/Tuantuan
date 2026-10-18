using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Tuantuan.Files.Views;

namespace Tuantuan.Files;

/// <summary>独立的本地文件快搜窗口；无参构造只加载 XAML，设计器不会启动服务或读取文件。</summary>
public partial class FileQuickSearchWindow : Window
{
    #region 查询状态与初始化

    private const int ResultLimit = 30;
    private readonly DispatcherTimer _searchTimer;
    private readonly Func<FileQuery, CancellationToken, Task<SearchSnapshot>>? _queryFilesAsync;
    private readonly Action<string>? _openFile;
    private readonly Action<string>? _showFileInWorkbench;
    private readonly FileAssistantService? _service;
    private readonly Func<string, ManagedFile?>? _findFile;
    private readonly Func<string, ManagedFile, Task<bool>>? _executeFileActionAsync;
    private CancellationTokenSource? _searchCancellation;
    private long _searchRevision;
    private bool _hasCurrentResults;
    private bool _isClosed;
    private bool _isExecutingAction;

    /// <summary>加载可独立预览的真实界面，不打开窗口，不接入运行时服务。</summary>
    public FileQuickSearchWindow()
    {
        InitializeComponent();
        _searchTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(180)
        };
        _searchTimer.Tick += OnSearchTimer;
        SearchBox.TextChanged += OnSearchTextChanged;
        SearchResults.MouseDoubleClick += OnResultDoubleClick;
        CloseButton.Click += OnCloseClick;
        TitleBar.MouseLeftButtonDown += OnTitleBarMouseDown;
        PreviewKeyDown += OnSearchKeyDown;
        Closed += OnSearchClosed;
    }

    internal FileQuickSearchWindow(FileAssistantService service, Action<string> showFileInWorkbench)
        : this((query, token) => Task.Run(() =>
        {
            // 既有 SQLite 接口为同步实现，数据库自身按连接操作串行；取消只能阻止排队和丢弃过期结果。
            token.ThrowIfCancellationRequested();
            IReadOnlyList<ManagedFile> files = service.Catalog.LoadFiles(query);
            token.ThrowIfCancellationRequested();
            return new SearchSnapshot(files, service.LoadCollectionTree());
        }, token), service.OpenFile, showFileInWorkbench)
    {
        _service = service;
        _findFile = id => service.Catalog.FindFile(id, includeContent: false);
        _executeFileActionAsync = ExecuteRuntimeActionAsync;
        FileTheme.Attach(this, service.Store);
    }

    internal FileQuickSearchWindow(
        Func<FileQuery, CancellationToken, Task<IReadOnlyList<ManagedFile>>> queryFilesAsync,
        Action<string> openFile,
        Action<string> showFileInWorkbench)
        : this(async (query, token) => new SearchSnapshot(await queryFilesAsync(query, token), []), openFile, showFileInWorkbench)
    {
    }

    /// <summary>隔离测试使用可观测的操作边界，避免打开系统应用、剪贴板或模态对话框。</summary>
    internal FileQuickSearchWindow(
        Func<FileQuery, CancellationToken, Task<IReadOnlyList<ManagedFile>>> queryFilesAsync,
        Action<string> openFile,
        Action<string> showFileInWorkbench,
        Func<string, ManagedFile?> findFile,
        Func<string, ManagedFile, Task<bool>> executeFileActionAsync)
        : this(queryFilesAsync, openFile, showFileInWorkbench)
    {
        _findFile = findFile;
        _executeFileActionAsync = executeFileActionAsync;
    }

    private FileQuickSearchWindow(
        Func<FileQuery, CancellationToken, Task<SearchSnapshot>> queryFilesAsync,
        Action<string> openFile,
        Action<string> showFileInWorkbench) : this()
    {
        _queryFilesAsync = queryFilesAsync;
        _openFile = openFile;
        _showFileInWorkbench = showFileInWorkbench;
    }

    /// <summary>显示或激活现有快搜窗口，重新查询当前关键词并将焦点放回输入框。</summary>
    internal void ShowSearch()
    {
        if (_isClosed || _isExecutingAction) return;
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        SearchBox.Focus();
        SearchBox.SelectAll();
        ScheduleSearch();
    }

    #endregion

    #region 防抖搜索与过期保护

    private void OnSearchTextChanged(object sender, TextChangedEventArgs e) => ScheduleSearch();

    private void ScheduleSearch()
    {
        SearchPlaceholder.Visibility = SearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_isClosed || _queryFilesAsync is null) return;
        _searchRevision++;
        _searchCancellation?.Cancel();
        _hasCurrentResults = false;
        SearchResults.IsEnabled = false;
        SearchResults.SelectedIndex = -1;
        EmptyMessage.Visibility = Visibility.Collapsed;
        FileUi.SetThemeBrush(StatusText, TextBlock.ForegroundProperty, FileUi.Muted);
        StatusText.Text = "正在搜索…";
        _searchTimer.Stop();
        _searchTimer.Start();
    }

    private async void OnSearchTimer(object? sender, EventArgs e) => await RefreshResultsAsync();

    internal async Task RefreshResultsAsync(string? preferredFileId = null)
    {
        _searchTimer.Stop();
        if (_isClosed || _queryFilesAsync is null) return;
        _searchCancellation?.Cancel();
        using var cancellation = new CancellationTokenSource();
        _searchCancellation = cancellation;
        long revision = ++_searchRevision;
        string search = SearchBox.Text.Trim();
        preferredFileId ??= (SearchResults.SelectedItem as SearchResultRow)?.File.Id;
        _hasCurrentResults = false;
        SearchResults.IsEnabled = false;
        try
        {
            SearchSnapshot snapshot = await _queryFilesAsync(new FileQuery
            {
                Search = search,
                Limit = ResultLimit + 1,
                SortBy = search.Length == 0 ? "added" : "name",
                Descending = search.Length == 0
            }, cancellation.Token);
            if (_isClosed || cancellation.IsCancellationRequested || revision != _searchRevision) return;
            SearchResultRow[] resultArray = snapshot.Files.Take(ResultLimit)
                .Select(file => new SearchResultRow(file, snapshot.CollectionTree, this, revision)).ToArray();
            SearchResults.ItemsSource = resultArray;
            SearchResults.IsEnabled = !_isExecutingAction;
            int selectedIndex = Array.FindIndex(resultArray, row => row.File.Id == preferredFileId);
            if (selectedIndex < 0 && resultArray.Length > 0) selectedIndex = 0;
            SearchResults.SelectedIndex = selectedIndex;
            _hasCurrentResults = true;
            EmptyMessage.Text = search.Length == 0 ? "还没有收纳文件，可先到文件工作台添加" : "没有匹配的文件，试试其他关键词";
            EmptyMessage.Visibility = resultArray.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            FileUi.SetThemeBrush(StatusText, TextBlock.ForegroundProperty, FileUi.Muted);
            if (snapshot.Files.Count > ResultLimit) StatusText.Text = "仅显示前 30 个结果，请补充关键词缩小范围";
            else if (search.Length == 0) StatusText.Text = $"最近收纳 · {resultArray.Length} 个文件";
            else StatusText.Text = $"找到 {resultArray.Length} 个文件";
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            // 输入变化和关闭窗口会使上一轮结果失效，不显示为搜索失败。
        }
        catch (Exception exception)
        {
            if (!_isClosed && revision == _searchRevision && !cancellation.IsCancellationRequested)
            {
                SearchResults.ItemsSource = Array.Empty<SearchResultRow>();
                ShowError("搜索未完成：" + exception.Message);
            }
        }
        finally
        {
            if (ReferenceEquals(_searchCancellation, cancellation)) _searchCancellation = null;
        }
    }

    #endregion

    #region 键盘与打开操作

    private void OnSearchKeyDown(object sender, KeyEventArgs e)
    {
        if (_isExecutingAction || IsContextMenuInput(e.OriginalSource as DependencyObject)
            || IsContextMenuInput(Keyboard.FocusedElement as DependencyObject)) return;
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close();
        }
        else if (e.Key is Key.Up or Key.Down)
        {
            e.Handled = true;
            if (!_hasCurrentResults || SearchResults.Items.Count == 0) return;
            int direction = e.Key == Key.Up ? -1 : 1;
            SearchResults.SelectedIndex = Math.Clamp(SearchResults.SelectedIndex + direction, 0, SearchResults.Items.Count - 1);
            SearchResults.ScrollIntoView(SearchResults.SelectedItem);
        }
        else if (e.Key == Key.Enter)
        {
            e.Handled = true;
            TryOpenSelection(Keyboard.Modifiers.HasFlag(ModifierKeys.Control));
        }
    }

    private void OnResultDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || e.OriginalSource is not DependencyObject source
            || ItemsControl.ContainerFromElement(SearchResults, source) is not ListBoxItem) return;
        e.Handled = true;
        TryOpenSelection(false);
    }

    internal bool TryOpenSelection(bool inWorkbench)
    {
        if (SearchResults.SelectedItem is not SearchResultRow row || !CanExecuteRowAction(row)) return false;
        try
        {
            ManagedFile? file = FindCurrentFile(row);
            if (file is null) return false;
            if (inWorkbench) _showFileInWorkbench?.Invoke(file.Id);
            else _openFile?.Invoke(file.Id);
            Close();
            return true;
        }
        catch (Exception exception)
        {
            ShowError((inWorkbench ? "无法打开工作台：" : "无法打开文件：") + exception.Message);
            return false;
        }
    }

    private static bool IsContextMenuInput(DependencyObject? source)
    {
        for (DependencyObject? current = source; current is not null;
            current = current is Visual ? VisualTreeHelper.GetParent(current) : LogicalTreeHelper.GetParent(current))
            if (current is System.Windows.Controls.ContextMenu or MenuItem) return true;
        return false;
    }

    private bool CanExecuteRowAction(SearchResultRow row) => !_isClosed && !_isExecutingAction && _hasCurrentResults
        && row.Revision == _searchRevision && SearchResults.Items.Contains(row);

    private ManagedFile? FindCurrentFile(SearchResultRow row)
    {
        ManagedFile? file = _findFile is null ? row.File : _findFile(row.File.Id);
        if (file?.IsManaged == true) return file;
        ShowError("这份文件已移除收纳，请重新搜索。");
        return null;
    }

    /// <summary>只执行当前查询中被点击的结果，重新读取文件身份后才进入系统操作。</summary>
    internal async Task ExecuteRowActionAsync(SearchResultRow row, string action)
    {
        if (!CanExecuteRowAction(row)) return;
        bool wasTopmost = Topmost;
        long revision = _searchRevision;
        try
        {
            ManagedFile? file = FindCurrentFile(row);
            if (file is null)
            {
                await RefreshResultsAsync();
                if (!_isClosed) ShowError("这份文件已移除收纳，结果已更新。");
                return;
            }
            _isExecutingAction = true;
            Topmost = false;
            SearchBox.IsEnabled = false;
            SearchResults.IsEnabled = false;
            CloseButton.IsEnabled = false;
            CommandManager.InvalidateRequerySuggested();
            bool completed;
            if (_executeFileActionAsync is not null) completed = await _executeFileActionAsync(action, file);
            else if (action == "open") { _openFile?.Invoke(file.Id); completed = true; }
            else throw new InvalidOperationException("当前快搜未连接文件操作服务。");
            if (_isClosed || !completed) return;
            if (action is "open" or "reveal") Close();
            else if (revision == _searchRevision) await RefreshResultsAsync(file.Id);
        }
        catch (OperationCanceledException)
        {
            if (!_isClosed && revision == _searchRevision)
            {
                await RefreshResultsAsync(row.File.Id);
                if (!_isClosed) ShowError("操作已取消，已完成的变更仍会保留。");
            }
        }
        catch (Exception exception)
        {
            if (!_isClosed && revision == _searchRevision)
            {
                await RefreshResultsAsync(row.File.Id);
                if (!_isClosed) ShowError("文件操作未完成：" + exception.Message);
            }
        }
        finally
        {
            _isExecutingAction = false;
            if (!_isClosed)
            {
                Topmost = wasTopmost;
                SearchBox.IsEnabled = true;
                SearchResults.IsEnabled = _hasCurrentResults;
                CloseButton.IsEnabled = true;
            }
            CommandManager.InvalidateRequerySuggested();
        }
    }

    private Task<bool> ExecuteRuntimeActionAsync(string action, ManagedFile file)
    {
        FileAssistantService service = _service ?? throw new InvalidOperationException("文件服务尚未连接。");
        long revision = _searchRevision;
        return FileActionDispatcher.ExecuteAsync(this, service, action, file.Id,
            canContinue: () => !_isClosed && revision == _searchRevision);
    }

    private void ShowError(string message)
    {
        StatusText.Text = message;
        FileUi.SetThemeBrush(StatusText, TextBlock.ForegroundProperty, FileUi.Danger);
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    private void OnTitleBarMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (IsVisible && e.LeftButton == MouseButtonState.Pressed
            && !CloseButton.IsMouseOver) DragMove();
    }

    private void OnSearchClosed(object? sender, EventArgs e)
    {
        _isClosed = true;
        _searchRevision++;
        _hasCurrentResults = false;
        _searchTimer.Stop();
        _searchTimer.Tick -= OnSearchTimer;
        _searchCancellation?.Cancel();
        SearchBox.TextChanged -= OnSearchTextChanged;
        SearchResults.MouseDoubleClick -= OnResultDoubleClick;
        CloseButton.Click -= OnCloseClick;
        TitleBar.MouseLeftButtonDown -= OnTitleBarMouseDown;
        PreviewKeyDown -= OnSearchKeyDown;
        Closed -= OnSearchClosed;
    }

    #endregion

    private sealed record SearchSnapshot(IReadOnlyList<ManagedFile> Files, IReadOnlyList<FileCollectionTreeNode> CollectionTree);

    /// <summary>搜索结果只简写展示分类，原始文件身份和完整分类路径保留。</summary>
    internal sealed class SearchResultRow
    {
        internal SearchResultRow(ManagedFile file, IReadOnlyList<FileCollectionTreeNode> collectionTree, FileQuickSearchWindow? owner = null, long revision = 0)
        {
            File = file;
            Revision = revision;
            if (owner is not null)
            {
                OpenCommand = new SearchResultCommand(owner, this, "open");
                RevealCommand = new SearchResultCommand(owner, this, "reveal");
                CopyPathCommand = new SearchResultCommand(owner, this, "copy-path");
                StarCommand = new SearchResultCommand(owner, this, "star");
                MoveCommand = new SearchResultCommand(owner, this, "move");
                RenameCommand = new SearchResultCommand(owner, this, "rename");
                ForgetCommand = new SearchResultCommand(owner, this, "forget");
            }
            IReadOnlyList<FileMembershipLabel> labels = FileMembershipLabels.CreateLabels(file, collectionTree);
            MembershipSummary = string.Join(" · ", labels.Select(label => label.Name));
            MembershipTooltip = string.Join(Environment.NewLine, labels.Select(label => label.Tooltip)
                .Concat(file.Tags.Skip(2).Select(tag => "#" + tag.Name)));
        }

        public ManagedFile File { get; }
        internal long Revision { get; }
        public ICommand? OpenCommand { get; }
        public ICommand? RevealCommand { get; }
        public ICommand? CopyPathCommand { get; }
        public ICommand? StarCommand { get; }
        public ICommand? MoveCommand { get; }
        public ICommand? RenameCommand { get; }
        public ICommand? ForgetCommand { get; }
        public string StarMenuText => File.Starred ? "取消星标收藏" : "加入星标收藏";
        public string Name => File.Name;
        public string Path => File.Path;
        public string Extension => File.Extension;
        public bool Missing => File.Missing;
        public string MembershipSummary { get; }
        public string MembershipTooltip { get; }
    }

    private sealed class SearchResultCommand(FileQuickSearchWindow owner, SearchResultRow row, string action) : ICommand
    {
        public event EventHandler? CanExecuteChanged
        {
            add => CommandManager.RequerySuggested += value;
            remove => CommandManager.RequerySuggested -= value;
        }
        public bool CanExecute(object? parameter) => owner.CanExecuteRowAction(row);
        public void Execute(object? parameter) => _ = owner.ExecuteRowActionAsync(row, action);
    }
}
