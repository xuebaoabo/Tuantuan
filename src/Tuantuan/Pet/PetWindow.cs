using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Tuantuan.Desktop;

namespace Tuantuan.Pet;

/// <summary>不激活的小型透明桌宠窗口，拖动阈值与位置落盘独立处理。</summary>
internal sealed class PetWindow : Window
{
    private const double ContextMenuGap = 10;
    private const string ShortcutHint = "单击随机表情 · 双击打开或收起工具 · 拖动移动 · 右键更多";
    private const string SilverDragonShortcutHint = "单击随机动作与表情 · 双击打开或收起工具 · 拖动移动 · 右键更多";
    private static readonly string[] ClickExpressionStates = ["blink", "happy", "confused", "surprised", "angry", "sad", "thinking", "drowsy"];
    private static readonly string[] SilverDragonClickExpressionStates =
    [
        "blink", "happy", "confused", "surprised", "angry", "sad", "thinking", "drowsy", "shy", "talking",
        "sit", "lying", "stretch", "wave", "turn", "walk", "jump"
    ];
    private readonly Action _toggleMenu;
    private readonly Action<int, int> _savePosition;
    private readonly Image _character = new() { Stretch = Stretch.Uniform, Margin = new Thickness(3, 8, 3, 3) };
    private readonly Image _emotionSymbol = new()
    {
        Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
        Margin = new Thickness(0, 1, 1, 0), IsHitTestVisible = false, Focusable = false
    };
    private readonly PetAppearanceCatalog? _appearanceCatalog;
    private PetAnimator _animator;
    private readonly DispatcherTimer _singleClickTimer;
    private readonly PetClickGesture _clickGesture = new();
    private bool _isPointerDown;
    private bool _hasDragged;
    private (int X, int Y) _startPointer;
    private DesktopInterop.PixelRect _startBounds;
    private AppSettings _settings;
    private string? _lastClickExpression;
    private string? _requestedAppearanceId;
    private string _appearanceId = PetAppearanceCatalog.DefaultId;
    private bool _isSuspended;

    public PetWindow(AppSettings settings, Action toggleMenu, Action<int, int> savePosition, ContextMenu menu, PetAppearanceCatalog? appearanceCatalog = null)
    {
        _settings = settings;
        _appearanceCatalog = appearanceCatalog;
        _requestedAppearanceId = settings.PetAppearanceId;
        _toggleMenu = toggleMenu;
        _savePosition = savePosition;
        Title = "团团 · 桌宠";
        Width = Height = Math.Clamp(settings.PetSize, 80, 200);
        AllowsTransparency = true;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = settings.IsTopmost;
        Cursor = Cursors.Hand;
        var composition = new Grid();
        composition.Children.Add(_character);
        composition.Children.Add(_emotionSymbol);
        _emotionSymbol.Width = _emotionSymbol.Height = Math.Clamp(Width * 0.22, 20, 40);
        Content = composition;
        ContextMenu = menu;
        menu.PlacementTarget = this;
        menu.Placement = PlacementMode.Custom;
        menu.CustomPopupPlacementCallback = PlaceContextMenuBesidePet;
        ContextMenuService.SetPlacementTarget(this, this);
        ContextMenuService.SetPlacement(this, PlacementMode.Custom);
        PetAppearance? appearance = _appearanceCatalog?.Resolve(settings.PetAppearanceId);
        _animator = new PetAnimator(_character, appearance?.AssetDirectory, _emotionSymbol);
        _appearanceId = appearance?.Id ?? PetAppearanceCatalog.DefaultId;
        if (_character.Source is null && _appearanceId != PetAppearanceCatalog.DefaultId)
        {
            _animator.Dispose();
            _animator = new PetAnimator(_character, symbolImage: _emotionSymbol);
            _appearanceId = PetAppearanceCatalog.DefaultId;
        }
        ToolTip = _appearanceId == PetAppearanceCatalog.SilverDragonId ? SilverDragonShortcutHint : ShortcutHint;
        _animator.SetActivity(IsVisible, settings.HasAnimation);
        // 等待系统双击期限；低于输入的调度优先级让已排队的第二次按下先取消单击。
        _singleClickTimer = new DispatcherTimer(DispatcherPriority.Background);
        _singleClickTimer.Tick += CompleteSingleClick;
        SourceInitialized += (_, _) => DesktopInterop.PreventActivation(this);
        Loaded += (_, _) =>
        {
            if (settings.PetX is int x && settings.PetY is int y) DesktopInterop.MoveWindow(this, x, y);
            else DesktopInterop.PlaceInCorner(this);
        };
        MouseLeftButtonDown += StartDragging;
        MouseMove += ContinueDragging;
        MouseLeftButtonUp += FinishDragging;
        MouseRightButtonDown += (_, _) => CancelPendingClick();
        LostMouseCapture += (_, _) =>
        {
            if (!_isPointerDown) return;
            _isPointerDown = false;
            CancelPendingClick();
        };
        IsVisibleChanged += (_, _) =>
        {
            if (!IsVisible) { CloseContextMenu(); CancelPendingClick(); }
            _animator.SetActivity(IsVisible && !_isSuspended, _settings.HasAnimation);
        };
        SizeChanged += (_, _) => CloseContextMenu();
        Closed += (_, _) =>
        {
            CancelPendingClick();
            _singleClickTimer.Tick -= CompleteSingleClick;
            CloseContextMenu();
            _animator.Dispose();
        };
    }

    public IReadOnlyList<string> AnimationStates => _animator.States;

    /// <summary>独立符号资源名，可在设置中预览；不表示聊天或翻译已接入。</summary>
    public IReadOnlyList<string> EmotionSymbols => _animator.EmotionSymbols;

    internal bool HasCharacterAsset => _character.Source is not null;

    internal string AppearanceId => _appearanceId;

    /// <summary>临时展示独立符号，不能覆盖有效的提醒或拖动动作。</summary>
    public void PreviewSymbol(string symbol) => _animator.PreviewSymbol(symbol);

    public void ApplySettings(AppSettings settings)
    {
        CloseContextMenu();
        CancelPendingClick();
        _settings = settings;
        if (_requestedAppearanceId != settings.PetAppearanceId)
        {
            _requestedAppearanceId = settings.PetAppearanceId;
            ApplyAppearance(settings.PetAppearanceId);
        }
        Width = Height = Math.Clamp(settings.PetSize, 80, 200);
        _emotionSymbol.Width = _emotionSymbol.Height = Math.Clamp(Width * 0.22, 20, 40);
        Topmost = settings.IsTopmost;
        _animator.SetActivity(IsVisible && !_isSuspended, settings.HasAnimation);
        Dispatcher.BeginInvoke(() => DesktopInterop.ConstrainWindow(this));
    }

    public void PlayState(string state, int priority = PetAnimator.PreviewPriority, double seconds = 2) => _animator.PlayState(state, priority, seconds);

    public void SetSuspended(bool suspended)
    {
        _isSuspended = suspended;
        if (suspended) CancelPendingClick();
        _animator.SetActivity(IsVisible && !suspended, _settings.HasAnimation);
    }

    private void ApplyAppearance(string? id)
    {
        PetAppearance? appearance = _appearanceCatalog?.Resolve(id);
        string resolvedId = appearance?.Id ?? PetAppearanceCatalog.DefaultId;
        if (_appearanceId == resolvedId) return;
        ImageSource? previousCharacter = _character.Source;
        ImageSource? previousSymbol = _emotionSymbol.Source;
        var animator = new PetAnimator(_character, appearance?.AssetDirectory, _emotionSymbol);
        if (_character.Source is null)
        {
            animator.Dispose();
            _character.Source = previousCharacter;
            _emotionSymbol.Source = previousSymbol;
            return;
        }
        // 新形象首帧可用后才交接计时器；切换失败继续保留原形象。
        _animator.Dispose();
        _animator = animator;
        _appearanceId = resolvedId;
        ToolTip = _appearanceId == PetAppearanceCatalog.SilverDragonId ? SilverDragonShortcutHint : ShortcutHint;
        _lastClickExpression = null;
    }

    private void StartDragging(object sender, MouseButtonEventArgs e)
    {
        CloseContextMenu();
        _singleClickTimer.Stop();
        _clickGesture.BeginPress(e.ClickCount);
        _isPointerDown = true;
        _hasDragged = false;
        _startPointer = DesktopInterop.GetPointerPosition();
        _startBounds = DesktopInterop.GetWindowBounds(this);
        if (!CaptureMouse()) { _isPointerDown = false; CancelPendingClick(); }
        e.Handled = true;
    }

    private void ContinueDragging(object sender, MouseEventArgs e)
    {
        if (!_isPointerDown || e.LeftButton != MouseButtonState.Pressed) return;
        (int x, int y) = DesktopInterop.GetPointerPosition();
        int dx = x - _startPointer.X;
        int dy = y - _startPointer.Y;
        DpiScale dpi = VisualTreeHelper.GetDpi(this);
        if (!_hasDragged && Math.Abs(dx) < SystemParameters.MinimumHorizontalDragDistance * dpi.DpiScaleX
            && Math.Abs(dy) < SystemParameters.MinimumVerticalDragDistance * dpi.DpiScaleY) return;
        _hasDragged = true;
        _animator.PlayState("surprised", PetAnimator.DragPriority, 0.5);
        DesktopInterop.MoveWindow(this, _startBounds.Left + dx, _startBounds.Top + dy, false);
    }

    private void FinishDragging(object sender, MouseButtonEventArgs e)
    {
        if (!_isPointerDown) return;
        _isPointerDown = false;
        ReleaseMouseCapture();
        if (_hasDragged)
        {
            DesktopInterop.ConstrainWindow(this);
            DesktopInterop.PixelRect bounds = DesktopInterop.GetWindowBounds(this);
            _savePosition(bounds.Left, bounds.Top);
        }
        PetClickAction clickAction = _clickGesture.CompletePress(_hasDragged);
        if (clickAction == PetClickAction.ToggleMenu) _toggleMenu();
        else if (clickAction == PetClickAction.WaitForSingleClick)
        {
            _singleClickTimer.Interval = TimeSpan.FromMilliseconds(System.Windows.Forms.SystemInformation.DoubleClickTime);
            _singleClickTimer.Start();
        }
        e.Handled = true;
    }

    private void CompleteSingleClick(object? sender, EventArgs e)
    {
        _singleClickTimer.Stop();
        if (_clickGesture.CompleteSingleClick() != PetClickAction.PlayExpression || !IsVisible) return;
        PlayClickExpression();
    }

    /// <summary>播放当前形象的一次点击反馈；随机源仅用于隔离验证，正常点击使用共享随机源。</summary>
    internal void PlayClickExpression(Random? random = null)
    {
        string? expression = SelectClickExpression(_animator.States, _lastClickExpression, random ?? Random.Shared, _appearanceId);
        if (expression is null) return;
        _lastClickExpression = expression;
        _animator.PlayState(expression, PetAnimator.PreviewPriority);
    }

    private void CancelPendingClick()
    {
        _singleClickTimer.Stop();
        _clickGesture.Cancel();
    }

    /// <summary>只选择已加载的点击状态；银龙额外包含短动作，存在其他选项时避开上次，不触发提醒或工具道具状态。</summary>
    internal static string? SelectClickExpression(IReadOnlyList<string> availableStates, string? previousState,
        Random random, string? appearanceId = null)
    {
        string[] allowedStateArray = appearanceId == PetAppearanceCatalog.SilverDragonId ? SilverDragonClickExpressionStates : ClickExpressionStates;
        string[] expressionArray = allowedStateArray.Where(availableStates.Contains).ToArray();
        if (expressionArray.Length == 0) return null;
        string[] candidateArray = expressionArray.Where(state => state != previousState).ToArray();
        if (candidateArray.Length == 0) return expressionArray[0];
        return candidateArray[random.Next(candidateArray.Length)];
    }

    private CustomPopupPlacement[] PlaceContextMenuBesidePet(Size popupSize, Size targetSize, Point offset)
    {
        DesktopInterop.PixelRect pet = DesktopInterop.GetWindowBounds(this);
        DesktopInterop.PixelRect work = DesktopInterop.GetWorkingArea(pet);
        DpiScale dpi = VisualTreeHelper.GetDpi(this);
        // WPF 的自定义弹层回调已经使用设备像素；只把设计留白从 DIP 换算一次。
        // 每次重新读取角色位置，避免轮盘关闭还原位置后仍沿用旧锚点。
        (int X, int Y)? position = CalculateContextMenuPlacement(pet, popupSize, work,
            (int)Math.Ceiling(ContextMenuGap * dpi.DpiScaleX), (int)Math.Ceiling(ContextMenuGap * dpi.DpiScaleY));
        if (!position.HasValue)
        {
            CloseContextMenu();
            ToolTip = "屏幕空余空间不足，请先缩小团团再打开右键菜单；也可以使用托盘菜单。";
            return [];
        }
        ToolTip = _appearanceId == PetAppearanceCatalog.SilverDragonId ? SilverDragonShortcutHint : ShortcutHint;
        return [new CustomPopupPlacement(new Point(position.Value.X - pet.Left, position.Value.Y - pet.Top), PopupPrimaryAxis.None)];
    }

    /// <summary>按设备像素把右键菜单固定在角色身边；四边均容纳不下时返回 null，不把菜单压回角色上。</summary>
    internal static (int X, int Y)? CalculateContextMenuPlacement(
        DesktopInterop.PixelRect pet, Size popupSize, DesktopInterop.PixelRect work, int horizontalGap, int verticalGap)
    {
        int menuWidth = (int)Math.Ceiling(popupSize.Width);
        int menuHeight = (int)Math.Ceiling(popupSize.Height);
        if (menuWidth > work.Width || menuHeight > work.Height) return null;
        int y = Math.Clamp(pet.Bottom - menuHeight, work.Top, work.Bottom - menuHeight);
        if (pet.Right + horizontalGap + menuWidth <= work.Right) return (pet.Right + horizontalGap, y);
        if (pet.Left - horizontalGap - menuWidth >= work.Left) return (pet.Left - horizontalGap - menuWidth, y);
        int x = Math.Clamp(pet.Left + (pet.Width - menuWidth) / 2, work.Left, work.Right - menuWidth);
        if (pet.Top - verticalGap - menuHeight >= work.Top) return (x, pet.Top - verticalGap - menuHeight);
        if (pet.Bottom + verticalGap + menuHeight <= work.Bottom) return (x, pet.Bottom + verticalGap);
        return null;
    }

    private void CloseContextMenu()
    {
        if (ContextMenu is { IsOpen: true } menu) menu.IsOpen = false;
    }
}

internal enum PetClickAction { None, WaitForSingleClick, PlayExpression, ToggleMenu }

/// <summary>将系统点击计数与拖动结果合并；计时由窗口负责，取消和过期均只能消费一次。</summary>
internal sealed class PetClickGesture
{
    private bool _isPressed;
    private bool _isDoubleClick;
    private bool _hasPendingSingleClick;

    internal void BeginPress(int clickCount)
    {
        _isDoubleClick = _hasPendingSingleClick && clickCount > 1 && clickCount % 2 == 0;
        _hasPendingSingleClick = false;
        _isPressed = true;
    }

    internal PetClickAction CompletePress(bool hasDragged)
    {
        if (!_isPressed) return PetClickAction.None;
        _isPressed = false;
        if (hasDragged) { Cancel(); return PetClickAction.None; }
        if (_isDoubleClick) { Cancel(); return PetClickAction.ToggleMenu; }
        _hasPendingSingleClick = true;
        return PetClickAction.WaitForSingleClick;
    }

    internal PetClickAction CompleteSingleClick()
    {
        if (!_hasPendingSingleClick || _isPressed) return PetClickAction.None;
        _hasPendingSingleClick = false;
        return PetClickAction.PlayExpression;
    }

    internal void Cancel()
    {
        _isPressed = false;
        _isDoubleClick = false;
        _hasPendingSingleClick = false;
    }
}
