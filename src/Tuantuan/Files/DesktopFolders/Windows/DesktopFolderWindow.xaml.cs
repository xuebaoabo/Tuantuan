using System.Text.Json;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Tuantuan.Desktop;
using Tuantuan.Files.Views;

namespace Tuantuan.Files;

/// <summary>桌面文件夹组件；真实界面由 XAML 提供，无参构造仅供设计器加载。</summary>
public partial class DesktopFolderWindow : Window
{
    private const int PageSize = 4;
    private readonly FileAssistantService? _service;
    private readonly FileDesktopFolderSettings? _settings;
    private readonly Action<string, string?>? _openWorkbench;
    private readonly Action<string>? _openFolderPage;
    private FileDesktopFolderPlacement? _placement;
    private FileCollectionTreeNode? _node;
    private string _renderSignature = "";
    private int _page;
    private int _total;
    private bool _isExecuting;
    private bool _isDragging;
    private bool _hasRuntimePlacement;
    private Point? _dragStart;
    private UIElement? _dragSource;
    private DesktopFileRow[] _cards = [];
    private CancellationTokenSource _thumbnailCancellation = new();
    private long _thumbnailRevision;

    /// <summary>加载文件夹造型和卡片布局；不显示窗口、不读取数据库或原文件。</summary>
    public DesktopFolderWindow()
    {
        InitializeComponent();
        FolderStack.OpenRequested += (_, _) => OpenFolderPage();
        FolderStack.ExpansionChanged += (_, _) => UpdateExpansionChrome();
        FolderStack.ObserveContextMenu(FolderMenu);
        FolderMenu.Opened += (_, _) => UpdatePin();
        InitializePreviewPaging();
        FolderStack.MenuButton.Click += (_, _) => { FolderMenu.PlacementTarget = FolderStack.MenuButton; FolderMenu.IsOpen = true; };
        PinButton.Click += (_, _) => ToggleFloatingPin();
        DesktopModeButton.Click += (_, _) => ChangeDisplayMode(FileDesktopFolderDisplayMode.Desktop);
        FloatingModeButton.Click += (_, _) => ChangeDisplayMode(FileDesktopFolderDisplayMode.Floating);
        HideFolderButton.Click += (_, _) => HideFromDesktop();
        WorkbenchButton.Click += (_, _) => _openWorkbench?.Invoke(NodeKey, null);
        OpenFolderButton.Click += (_, _) => OpenFolderPage();
        RefreshButton.Click += (_, _) => RefreshFolder();
        InitializeFolderDrag(FolderStack.FrontButton);
        InitializeFolderDrag(DockHandle);
        PreviewKeyDown += (_, e) =>
        {
            if (e.SystemKey == Key.F4 && Keyboard.Modifiers.HasFlag(ModifierKeys.Alt)) { e.Handled = true; HideFromDesktop(); }
        };
        FolderStack.FileCards.AddHandler(Control.PreviewMouseDoubleClickEvent, new MouseButtonEventHandler((_, e) =>
        {
            if (e.ChangedButton == MouseButton.Left) e.Handled = true;
        }));
        Loaded += (_, _) => { if (_service is not null) { ApplyInitialNativePlacement(); _ = RefreshThumbnailsAsync(); } };
        Closed += (_, _) =>
        {
            IsClosed = true; _thumbnailRevision++; _thumbnailCancellation.Cancel(); _thumbnailCancellation.Dispose();
            ClearFolderDragGesture();
            FileTheme.Changed -= UpdateFolderTheme; DisposeEdgeDocking(); SavePlacement(); DisposeDesktopPlacement();
        };
    }

    internal DesktopFolderWindow(FileAssistantService service, FileDesktopFolderSettings settings,
        FileDesktopFolderPlacement placement, Action<string, string?> openWorkbench, Action<string>? openFolderPage = null) : this()
    {
        _service = service; _settings = settings; _placement = placement; _openWorkbench = openWorkbench; _openFolderPage = openFolderPage;
        Topmost = placement.DisplayMode == FileDesktopFolderDisplayMode.Floating && placement.IsTopmost;
        WindowStartupLocation = WindowStartupLocation.Manual;
        int index = Math.Max(0, settings.Load().ToList().FindIndex(item => item.NodeKey == placement.NodeKey));
        int columns = Math.Max(1, (int)((SystemParameters.WorkArea.Width - 60) / 380));
        Left = placement.Left ?? SystemParameters.WorkArea.Left + 40 + index % columns * 380;
        Top = placement.Top ?? SystemParameters.WorkArea.Top + 20 + index / columns * 430;
        InitializeDesktopPlacement();
        InitializeEdgeDocking();
        FileTheme.Attach(this, service.Store);
        FileTheme.Changed += UpdateFolderTheme;
        UpdateFolderTheme(); UpdatePin(); RefreshFolder();
    }

    internal string NodeKey => _placement?.NodeKey ?? "";
    internal bool IsClosed { get; private set; }
    internal Button FolderButton => FolderStack.FrontButton;
    internal ItemsControl FileCards => FolderStack.FileCards;

    internal void RefreshFolder()
    {
        if (_service is null || IsClosed) return;
        _node = FlattenNodes(_service.LoadCollectionTree()).FirstOrDefault(node => node.Key == NodeKey);
        if (_node is null)
        {
            _thumbnailRevision++; _thumbnailCancellation.Cancel();
            _cards = []; FolderStack.Cards = _cards;
            FolderStack.FolderName = "文件夹已不可用"; FolderStack.Summary = "请在文件管理中重新选择";
            return;
        }
        var query = new FileQuery { CollectionIds = _node.CollectionIds, SortBy = "name", Descending = false, Limit = PageSize };
        _total = _service.Catalog.CountFiles(query);
        _page = Math.Clamp(_page, 0, Math.Max(0, (_total - 1) / PageSize));
        IReadOnlyList<ManagedFile> files = _service.Catalog.LoadFiles(query with { Offset = _page * PageSize });
        string signature = _node.Name + "|" + _total + "|" + _page + "|" + JsonSerializer.Serialize(files);
        if (_renderSignature != signature)
        {
            _thumbnailRevision++; _thumbnailCancellation.Cancel(); _thumbnailCancellation.Dispose(); _thumbnailCancellation = new CancellationTokenSource();
            _cards = files.Select(file => new DesktopFileRow(this, file)).ToArray();
            FolderStack.Cards = _cards;
            _renderSignature = signature;
            if (IsVisible) _ = RefreshThumbnailsAsync();
        }
        Title = "团团 · " + _node.Name;
        FolderStack.FolderName = _node.Name;
        DockHandle.ToolTip = _node.Name + " · 拖动标签调整位置，双击打开文件夹";
        System.Windows.Automation.AutomationProperties.SetName(DockHandle, "打开停靠文件夹：" + _node.Name);
        UpdateFolderToolTip();
        UpdateExpansionChrome();
    }

    internal async Task RefreshThumbnailsAsync()
    {
        if (_service is null || IsClosed) return;
        long revision = _thumbnailRevision;
        CancellationToken token = _thumbnailCancellation.Token;
        try
        {
            foreach (DesktopFileRow card in _cards)
            {
                if (card.Thumbnail is not null) continue;
                BitmapSource? bitmap = await DesktopFolderThumbnailLoader.LoadAsync(_service, card.File, token);
                if (IsClosed || token.IsCancellationRequested || revision != _thumbnailRevision) return;
                card.SetThumbnail(bitmap);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception exception) { System.Diagnostics.Trace.TraceWarning("Folder thumbnail: {0}", exception); }
    }

    private void UpdateFolderTheme()
    {
        if (IsClosed) return;
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(UpdateFolderTheme); return; }
        FolderStack.IsDark = FileTheme.EffectiveMode == FileTheme.DarkMode;
    }

    private void OpenFolderPage()
    {
        if (_isExecuting || IsClosed || _node is null) return;
        if (_openFolderPage is not null) _openFolderPage(NodeKey);
        else _openWorkbench?.Invoke(NodeKey, null);
    }

    private void UpdateExpansionChrome()
    {
        int pages = Math.Max(1, (_total + PageSize - 1) / PageSize);
        FolderStack.Summary = pages > 1 ? $"{_total} 份文件 · {_page + 1}/{pages} 页 · 双击打开" : $"{_total} 份文件 · 双击打开";
    }

    private void UpdateHoverRetention() => FolderStack.KeepExpanded = _isExecuting || _isDragging;

    private void UpdateFolderToolTip()
    {
        string folderPath = _node?.FullName ?? FolderStack.FolderName;
        string help = "滚轮或 PageUp / PageDown 翻页，双击查看全部文件";
        if (_desktopAttachmentError is not null) help += "\n" + _desktopAttachmentError;
        FolderStack.FrontButton.ToolTip = folderPath + "\n" + help;
    }

    private void UpdatePin()
    {
        bool isFloating = _placement?.DisplayMode == FileDesktopFolderDisplayMode.Floating;
        bool isPinned = isFloating && (_isExecuting ? _placement?.IsTopmost == true : Topmost);
        PinButton.IsChecked = isPinned;
        PinButton.IsEnabled = isFloating && !_isExecuting;
        PinButton.Header = "固定在最前";
        PinButton.ToolTip = (isFloating, isPinned) switch
        {
            (false, _) => "先切换为悬浮显示，再开启置顶",
            (_, true) => "当前已置顶，点击取消",
            _ => "当前未置顶，点击开启"
        };
        DesktopModeButton.IsChecked = _placement?.DisplayMode != FileDesktopFolderDisplayMode.Floating;
        FloatingModeButton.IsChecked = _placement?.DisplayMode == FileDesktopFolderDisplayMode.Floating;
        DesktopModeButton.IsEnabled = !_isExecuting;
        FloatingModeButton.IsEnabled = !_isExecuting;
        UpdateDesktopAttachmentChrome();
        UpdateDockingMenu();
    }

    private void InitializeFolderDrag(UIElement source)
    {
        source.PreviewMouseLeftButtonDown += OnFolderDragPointerDown;
        source.PreviewMouseLeftButtonUp += OnFolderDragPointerUp;
        source.LostMouseCapture += OnFolderDragLostCapture;
        source.PreviewMouseMove += OnFolderDragMove;
    }

    private void OnFolderDragPointerDown(object sender, MouseButtonEventArgs e)
    {
        ClearFolderDragGesture();
        if (sender is not UIElement source || e.ChangedButton != MouseButton.Left || e.ClickCount != 1
            || IsClosed || _isExecuting || _isDragging || FolderMenu.IsOpen || FolderStack.HasOpenContextMenu) return;
        _dragStart = e.GetPosition(this);
        _dragSource = source;
    }

    private void OnFolderDragPointerUp(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        if (_desktopDragActive) e.Handled = true;
        ClearFolderDragGesture();
        FinishDesktopDrag();
    }

    private void OnFolderDragLostCapture(object sender, MouseEventArgs e)
    {
        if (_desktopDragActive && ReferenceEquals(sender, _desktopDragCaptureTarget)) FinishDesktopDrag();
        else if (!_isDragging) ClearFolderDragGesture();
    }

    private void ClearFolderDragGesture()
    {
        _dragStart = null;
        _dragSource = null;
    }

    private bool TryTakeFolderDrag(UIElement source, Point point, MouseButtonState leftButton)
    {
        if (IsClosed || _isExecuting || _isDragging || leftButton != MouseButtonState.Pressed
            || FolderMenu.IsOpen || FolderStack.HasOpenContextMenu)
        {
            ClearFolderDragGesture();
            return false;
        }
        if (!ReferenceEquals(source, _dragSource) || _dragStart is not Point start) return false;
        if (Math.Abs(point.X - start.X) < SystemParameters.MinimumHorizontalDragDistance
            && Math.Abs(point.Y - start.Y) < SystemParameters.MinimumVerticalDragDistance) return false;
        ClearFolderDragGesture();
        return true;
    }

    private void OnFolderDragMove(object sender, MouseEventArgs e)
    {
        if (_desktopDragActive) { ContinueDesktopDrag(); e.Handled = true; return; }
        if (!IsVisible || sender is not UIElement source || !TryTakeFolderDrag(source, e.GetPosition(this), e.LeftButton)) return;
        e.Handled = true;
        if (IsDesktopAttached) { BeginDesktopDrag(source); return; }
        Mouse.Capture(null);
        _isDragging = true; UpdateHoverRetention(); UpdatePin();
        try { DragMove(); DesktopInterop.ConstrainWindow(this); CacheScreenPlacement(); }
        finally { _isDragging = false; OnDockDragCompleted(); SavePlacement(); UpdateHoverRetention(); UpdatePin(); }
    }

    private void SavePlacement()
    {
        if (_settings is null || _placement is null) return;
        try
        {
            CacheScreenPlacement();
            _placement = _placement with
            {
                Left = _hasRuntimePlacement && !IsDesktopAttached ? Left : _placement.Left,
                Top = _hasRuntimePlacement && !IsDesktopAttached ? Top : _placement.Top,
                ScreenLeft = _lastScreenPosition?.X ?? _placement.ScreenLeft,
                ScreenTop = _lastScreenPosition?.Y ?? _placement.ScreenTop,
                IsExpanded = false,
                IsTopmost = _isExecuting || _placement.DisplayMode == FileDesktopFolderDisplayMode.Desktop ? _placement.IsTopmost : Topmost
            };
            _settings.SavePlacement(_placement);
        }
        catch (Exception exception) { ReportError(exception); }
    }

    private void HideFromDesktop()
    {
        if (_settings is null || _isExecuting) return;
        try { _settings.Hide(NodeKey); Close(); }
        catch (Exception exception) { ReportError(exception); }
    }

    internal async Task ExecuteFileActionAsync(string fileId, string action)
    {
        if (_service is null || IsClosed || _isExecuting || _node is null) return;
        _isExecuting = true;
        UpdateHoverRetention();
        UpdatePin();
        bool wasTopmost = Topmost;
        try
        {
            ManagedFile? current = _service.Catalog.FindFile(fileId, includeContent: false);
            if (current is not { IsManaged: true } || !current.Collections.Any(collection => _node.CollectionIds.Contains(collection.Id)))
            { _service.Notify("这份文件已不在当前文件夹中。", true); return; }
            if (!IsDesktopAttached) Topmost = false;
            bool completed = await FileActionDispatcher.ExecuteAsync(this, _service, action, fileId,
                () => !IsClosed && _settings?.Load().Any(placement => placement.NodeKey == NodeKey) != false);
            if (completed && !IsClosed) { _service.Notify(action == "copy-path" ? "已复制完整路径" : "操作已完成"); RefreshFolder(); }
        }
        catch (OperationCanceledException) { if (!IsClosed) _service.Notify("已停止后续操作"); }
        catch (Exception exception) { ReportError(exception); }
        finally
        {
            _isExecuting = false;
            if (!IsClosed)
            {
                if (_placement?.DisplayMode == FileDesktopFolderDisplayMode.Floating) Topmost = wasTopmost;
                RefreshDesktopAttachment(); UpdatePin(); UpdateHoverRetention();
            }
            CommandManager.InvalidateRequerySuggested();
        }
    }

    private void ReportError(Exception exception)
    {
        System.Diagnostics.Trace.TraceError("Desktop folder: {0}", exception);
        if (IsClosed) return;
        _service?.Notify("桌面文件夹：" + exception.Message, true);
    }

    private static IEnumerable<FileCollectionTreeNode> FlattenNodes(IEnumerable<FileCollectionTreeNode> nodes)
    {
        foreach (FileCollectionTreeNode node in nodes)
        {
            yield return node;
            foreach (FileCollectionTreeNode child in FlattenNodes(node.Children)) yield return child;
        }
    }

    internal sealed class DesktopFileRow : INotifyPropertyChanged
    {
        internal DesktopFileRow(DesktopFolderWindow? owner, ManagedFile file)
        {
            File = file;
            Name = file.Name; Path = file.Path; Extension = file.Extension;
            Detail = file.Missing ? "文件失联" : FileUi.Size(file.Size);
            KindLabel = file.Extension.TrimStart('.').ToUpperInvariant();
            if (KindLabel.Length == 0) KindLabel = "FILE";
            VisualKind = ClassifyVisualKind(file.Extension);
            CoverBrush = CreateCover(file.Extension);
            GlowBrush = CreateGlow(VisualKind);
            BadgeBackground = CreateBadgeBackground(VisualKind);
            AccentLineBrush = CreateAccentLine(VisualKind);
            CornerTag = file.Name.Contains("中文", StringComparison.OrdinalIgnoreCase) ? "中"
                : VisualKind == "Image" ? KindLabel : "";
            BodyLines = file.Missing ? "文件暂时不可用" : "";
            StarGlyph = file.Starred ? "★" : ""; StarMenuText = file.Starred ? "取消星标收藏" : "加入星标收藏";
            if (owner is null) return;
            OpenCommand = new DesktopFileCommand(owner, file.Id, "open"); RevealCommand = new DesktopFileCommand(owner, file.Id, "reveal");
            CopyPathCommand = new DesktopFileCommand(owner, file.Id, "copy-path"); StarCommand = new DesktopFileCommand(owner, file.Id, "star");
            MoveCommand = new DesktopFileCommand(owner, file.Id, "move"); RenameCommand = new DesktopFileCommand(owner, file.Id, "rename");
            ForgetCommand = new DesktopFileCommand(owner, file.Id, "forget");
        }
        internal ManagedFile File { get; }
        public string KindLabel { get; }
        public string VisualKind { get; }
        public Brush CoverBrush { get; }
        public Brush GlowBrush { get; }
        public Brush BadgeBackground { get; }
        public Brush AccentLineBrush { get; }
        public string CornerTag { get; }
        public bool HasCornerTag => CornerTag.Length > 0;
        public Brush HeaderBrush => Brushes.White;
        public ImageSource? Thumbnail { get; private set; }
        public bool HasThumbnail => Thumbnail is not null;
        public string BodyLines { get; }
        public string Name { get; }
        public string Path { get; }
        public string Extension { get; }
        public string Detail { get; }
        public string StarGlyph { get; }
        public string StarMenuText { get; }
        public ICommand? OpenCommand { get; }
        public ICommand? RevealCommand { get; }
        public ICommand? CopyPathCommand { get; }
        public ICommand? StarCommand { get; }
        public ICommand? MoveCommand { get; }
        public ICommand? RenameCommand { get; }
        public ICommand? ForgetCommand { get; }
        public event PropertyChangedEventHandler? PropertyChanged;

        internal void SetThumbnail(ImageSource? image)
        {
            Thumbnail = image;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Thumbnail)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasThumbnail)));
        }

        internal static string ClassifyVisualKind(string extension) => extension.ToLowerInvariant() switch
        {
            ".pdf" => "Pdf",
            ".doc" or ".docx" or ".md" or ".txt" or ".rtf" => "Word",
            ".xls" or ".xlsx" or ".csv" => "Sheet",
            ".ppt" or ".pptx" => "Slide",
            ".png" or ".jpg" or ".jpeg" or ".gif" or ".bmp" or ".webp" or ".svg" => "Image",
            _ => "Archive"
        };

        internal static Brush CreateGlow(string visualKind)
        {
            (Color center, Color edge) = visualKind switch
            {
                "Pdf" => (Color.FromArgb(68, 244, 114, 94), Color.FromArgb(0, 244, 114, 94)),
                "Word" => (Color.FromArgb(64, 96, 165, 250), Color.FromArgb(0, 96, 165, 250)),
                "Sheet" => (Color.FromArgb(64, 52, 211, 153), Color.FromArgb(0, 52, 211, 153)),
                "Slide" => (Color.FromArgb(68, 251, 146, 60), Color.FromArgb(0, 251, 146, 60)),
                "Image" => (Color.FromArgb(62, 167, 139, 250), Color.FromArgb(0, 167, 139, 250)),
                _ => (Color.FromArgb(62, 251, 191, 36), Color.FromArgb(0, 251, 191, 36))
            };
            var brush = new RadialGradientBrush(center, edge)
            {
                Center = new Point(0.5, 0.48), GradientOrigin = new Point(0.5, 0.48), RadiusX = 0.52, RadiusY = 0.52
            };
            brush.Freeze(); return brush;
        }

        internal static Brush CreateBadgeBackground(string visualKind)
        {
            string hex = visualKind switch
            {
                "Pdf" => "#D6453A", "Word" => "#2563EB", "Sheet" => "#1E7E52",
                "Slide" => "#DF6324", "Image" => "#6D28D9", _ => "#B4690E"
            };
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            brush.Freeze(); return brush;
        }

        internal static Brush CreateAccentLine(string visualKind)
        {
            string hex = visualKind switch
            {
                "Pdf" => "#F5B7B1", "Word" => "#93C5FD", "Sheet" => "#6EE7B7",
                "Slide" => "#FDBA74", "Image" => "#C4B5FD", _ => "#FDE68A"
            };
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            brush.Freeze(); return brush;
        }

        private static Brush CreateCover(string extension)
        {
            (string startHex, string endHex) = extension.ToLowerInvariant() switch
            {
                ".pdf" => ("#E05246", "#B8382E"),
                ".doc" or ".docx" => ("#3B76DF", "#2656B0"),
                ".xls" or ".xlsx" or ".csv" => ("#288C60", "#1B6846"),
                ".ppt" or ".pptx" => ("#E57A32", "#BF5B1D"),
                ".png" or ".jpg" or ".jpeg" or ".gif" or ".bmp" or ".webp" => ("#7C52D6", "#5B37A8"),
                _ => ("#8C6B4F", "#664B34")
            };
            var brush = new LinearGradientBrush(
                (Color)ColorConverter.ConvertFromString(startHex),
                (Color)ColorConverter.ConvertFromString(endHex),
                new Point(0, 0), new Point(1, 1));
            brush.Freeze(); return brush;
        }
    }

    private sealed class DesktopFileCommand(DesktopFolderWindow owner, string fileId, string action) : ICommand
    {
        public bool CanExecute(object? parameter) => !owner.IsClosed && !owner._isExecuting;
        public void Execute(object? parameter) => _ = owner.ExecuteFileActionAsync(fileId, action);
        public event EventHandler? CanExecuteChanged { add => CommandManager.RequerySuggested += value; remove => CommandManager.RequerySuggested -= value; }
    }
}
