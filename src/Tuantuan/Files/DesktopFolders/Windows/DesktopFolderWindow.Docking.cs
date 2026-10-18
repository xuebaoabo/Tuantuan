using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Tuantuan.Desktop;

namespace Tuantuan.Files;

public partial class DesktopFolderWindow
{
    #region 停靠生命周期与菜单

    private const int DockCollapseDelayMilliseconds = 300;
    private DispatcherTimer? _edgeDockTimer;
    private long? _dockPointerOutsideSince;
    private FileDesktopFolderDockEdge _visibleDockEdge;
    private bool _isDockCollapsed;
    private bool _edgeDockingInitialized;
    private bool _isDockPositionConfirmed;
    private DesktopFolderDockPosition? _dockPosition;

    private bool HasActiveEdgeDock => _placement is { IsEdgeDockingEnabled: true, DockEdge: not FileDesktopFolderDockEdge.None };
    private bool HasConfirmedEdgeDock => HasActiveEdgeDock && _isDockPositionConfirmed;

    private void InitializeEdgeDocking()
    {
        if (_edgeDockingInitialized) return;
        _edgeDockingInitialized = true;
        _dockPosition = new DesktopFolderDockPosition(
            () => _desktopHost?.TryGetScreenBounds(out DesktopFolderNativeBounds bounds) == true ? bounds : null,
            ReadDockingWorkingArea, MoveNativeWindowWithinScreen);
        _edgeDockTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(100)
        };
        _edgeDockTimer.Tick += OnEdgeDockTimerTick;
        EdgeDockingButton.Click += OnEdgeDockingClick;
        DockHandle.MouseEnter += OnDockHandleMouseEnter;
        DockHandle.MouseLeftButtonDown += OnDockHandleClick;
        DockHandle.KeyDown += OnDockHandleKeyDown;
        FolderMenu.Opened += OnDockingMenuOpened;
        FolderMenu.Closed += OnDockingMenuClosed;
        IsVisibleChanged += OnDockingVisibilityChanged;
        UpdateDockingMenu();
    }

    private void UpdateDockingMenu()
    {
        EdgeDockingButton.IsChecked = _placement?.IsEdgeDockingEnabled == true;
        EdgeDockingButton.IsEnabled = _placement is not null && !_isExecuting && !_isDragging && !IsClosed;
        EdgeDockingButton.ToolTip = EdgeDockingButton.IsChecked
            ? "已启用：拖到屏幕边缘停靠，悬停边缘标签展开；取消勾选恢复自由摆放"
            : "启用后拖到屏幕边缘收起，鼠标移到边缘标签展开";
    }

    private void OnEdgeDockingClick(object sender, RoutedEventArgs e)
    {
        if (_placement is null || _settings is null || IsClosed || _isExecuting || _isDragging)
        {
            UpdateDockingMenu();
            return;
        }
        bool enabled = !_placement.IsEdgeDockingEnabled;
        _placement = _placement with { IsEdgeDockingEnabled = enabled, DockEdge = FileDesktopFolderDockEdge.None };
        _isDockPositionConfirmed = false;
        UpdateDockingVisuals(collapsed: false);
        if (enabled) OnDockDragCompleted();
        SavePlacement();
        UpdateDockingMenu();
    }

    private void DisposeEdgeDocking()
    {
        if (_edgeDockTimer is not null)
        {
            _edgeDockTimer.Stop();
            _edgeDockTimer.Tick -= OnEdgeDockTimerTick;
            _edgeDockTimer = null;
        }
        EdgeDockingButton.Click -= OnEdgeDockingClick;
        DockHandle.MouseEnter -= OnDockHandleMouseEnter;
        DockHandle.MouseLeftButtonDown -= OnDockHandleClick;
        DockHandle.KeyDown -= OnDockHandleKeyDown;
        FolderMenu.Opened -= OnDockingMenuOpened;
        FolderMenu.Closed -= OnDockingMenuClosed;
        IsVisibleChanged -= OnDockingVisibilityChanged;
        _dockPointerOutsideSince = null;
    }

    #endregion

    #region 位置恢复与吸附

    private void OnDockDragCompleted()
    {
        if (IsClosed || _closingPlacement || _placement is null || _isDragging) return;
        if (!_placement.IsEdgeDockingEnabled)
        {
            _placement = _placement with { DockEdge = FileDesktopFolderDockEdge.None };
            _isDockPositionConfirmed = false;
            UpdateDockingVisuals(collapsed: false);
            return;
        }
        if (!TryReadDockingBounds(out DesktopFolderNativeBounds bounds, out DesktopInterop.PixelRect work))
        {
            _isDockPositionConfirmed = false;
            UpdateDockingVisuals(collapsed: false);
            return;
        }
        DpiScale dpi = VisualTreeHelper.GetDpi(this);
        FileDesktopFolderDockEdge edge = DesktopFolderDockGeometry.FindEdge(bounds, work, dpi.DpiScaleX, dpi.DpiScaleY);
        if (edge != FileDesktopFolderDockEdge.None)
        {
            DesktopFolderNativePoint point = DesktopFolderDockGeometry.Align(bounds, work, edge);
            MoveNativeWindowWithinScreen(point.X, point.Y);
            if (_desktopHost?.TryGetScreenBounds(out DesktopFolderNativeBounds snapped) != true
                || snapped.Left != point.X || snapped.Top != point.Y) edge = FileDesktopFolderDockEdge.None;
        }
        _placement = _placement with { DockEdge = edge };
        _isDockPositionConfirmed = edge != FileDesktopFolderDockEdge.None;
        UpdateDockingVisuals(collapsed: false);
        SavePlacement();
    }

    private void RestoreEdgeDocking()
    {
        if (IsClosed) return;
        if (!HasActiveEdgeDock)
        {
            _isDockPositionConfirmed = false;
            UpdateDockingVisuals(collapsed: false);
            return;
        }
        if (_visibleDockEdge != _placement!.DockEdge) _isDockPositionConfirmed = false;
        if (_isExecuting || _isDragging || FolderMenu.IsOpen || FolderStack.HasOpenContextMenu)
        {
            UpdateDockingVisuals(collapsed: false);
            return;
        }
        if (_dockPosition?.TryRestore(_placement!.DockEdge, out FileDesktopFolderDockEdge edge) != true)
        {
            // 失败只影响当前展示，不覆盖用户停靠偏好；下一次 Apply 会继续尝试。
            _isDockPositionConfirmed = false;
            UpdateDockingVisuals(collapsed: false);
            return;
        }
        _placement = _placement with { DockEdge = edge };
        _isDockPositionConfirmed = true;
        UpdateDockingVisuals(collapsed: true);
        SavePlacement();
    }

    private void ApplyEdgeDockingPlacement()
    {
        UpdateDockingMenu();
        FileDesktopFolderDockEdge next = HasActiveEdgeDock ? _placement!.DockEdge : FileDesktopFolderDockEdge.None;
        if (next == _visibleDockEdge && (next == FileDesktopFolderDockEdge.None || _isDockPositionConfirmed)) return;
        if (next == FileDesktopFolderDockEdge.None)
        {
            _isDockPositionConfirmed = false;
            UpdateDockingVisuals(collapsed: false);
        }
        else RestoreEdgeDocking();
    }

    private bool TryReadDockingBounds(out DesktopFolderNativeBounds bounds, out DesktopInterop.PixelRect work)
    {
        bounds = default;
        work = default;
        if (_desktopHost?.TryGetScreenBounds(out bounds) != true) return false;
        if (ReadDockingWorkingArea(bounds) is not { } area) return false;
        work = area;
        return true;
    }

    private static DesktopInterop.PixelRect? ReadDockingWorkingArea(DesktopFolderNativeBounds bounds)
    {
        try
        {
            DesktopInterop.PixelRect work = DesktopInterop.GetWorkingArea(new DesktopInterop.PixelRect(bounds.Left, bounds.Top,
                bounds.Left + bounds.Width, bounds.Top + bounds.Height));
            return work.Width > 0 && work.Height > 0 ? work : null;
        }
        catch (InvalidOperationException exception)
        {
            System.Diagnostics.Trace.TraceWarning("桌面文件夹停靠暂不可用：{0}", exception.Message);
            return null;
        }
    }

    #endregion

    #region 标签展示与延迟收起

    private void UpdateDockingVisuals(bool collapsed)
    {
        FileDesktopFolderDockEdge previousEdge = _visibleDockEdge;
        _visibleDockEdge = HasConfirmedEdgeDock ? _placement!.DockEdge : FileDesktopFolderDockEdge.None;
        if (previousEdge != _visibleDockEdge)
        {
            _dockLayoutPlacement = null;
            _dockPeerExclusionArray = [];
            RootPanel.Clip = null;
        }
        _isDockCollapsed = collapsed && HasConfirmedEdgeDock;
        _dockPointerOutsideSince = null;
        // 保留 HWND 大小和位置；只显示有颜色的标签，其余透明像素继续穿透到桌面。
        RootPanel.Visibility = _isDockCollapsed ? Visibility.Collapsed : Visibility.Visible;
        DockHandle.Visibility = HasConfirmedEdgeDock ? Visibility.Visible : Visibility.Collapsed;
        DockHandle.Width = 32;
        DockHandle.Height = 36;
        DockHandle.Margin = new Thickness(0);
        DockHandle.HorizontalAlignment = _visibleDockEdge switch
        {
            FileDesktopFolderDockEdge.Left => HorizontalAlignment.Left,
            FileDesktopFolderDockEdge.Right => HorizontalAlignment.Right,
            _ => HorizontalAlignment.Center
        };
        DockHandle.VerticalAlignment = _visibleDockEdge switch
        {
            FileDesktopFolderDockEdge.Top => VerticalAlignment.Top,
            FileDesktopFolderDockEdge.Bottom => VerticalAlignment.Bottom,
            _ => VerticalAlignment.Center
        };
        (DockHandle.CornerRadius, DockHandleGlyph.Text) = _visibleDockEdge switch
        {
            FileDesktopFolderDockEdge.Left => (new CornerRadius(0, 8, 8, 0), "›"),
            FileDesktopFolderDockEdge.Right => (new CornerRadius(8, 0, 0, 8), "‹"),
            FileDesktopFolderDockEdge.Top => (new CornerRadius(0, 0, 8, 8), "⌄"),
            FileDesktopFolderDockEdge.Bottom => (new CornerRadius(8, 8, 0, 0), "⌃"),
            _ => (new CornerRadius(8), "›")
        };
        DockHandle.ToolTip = FolderStack.FolderName + " · 拖动标签调整位置，双击打开，右键取消靠边自动收起";
        ApplyDockHandleLayout();
        UpdateDockingMenu();
        RestartDockingObservation();
        if (previousEdge != _visibleDockEdge) DockLayoutChanged?.Invoke();
    }

    private void RevealDockedFolder()
    {
        if (IsClosed || !HasConfirmedEdgeDock) return;
        DockRevealed?.Invoke(this);
        UpdateDockingVisuals(collapsed: false);
    }

    private void OnDockHandleMouseEnter(object sender, MouseEventArgs e) => RevealDockedFolder();

    private void OnDockHandleClick(object sender, MouseButtonEventArgs e)
    {
        if (IsClosed || _isExecuting || _isDragging) return;
        RevealDockedFolder();
        if (e.ClickCount == 2) OpenFolderPage();
        e.Handled = true;
    }

    private void OnDockHandleKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Enter or Key.Space)) return;
        RevealDockedFolder();
        e.Handled = true;
    }

    private void OnDockingMenuOpened(object sender, RoutedEventArgs e) => RevealDockedFolder();
    private void OnDockingMenuClosed(object sender, RoutedEventArgs e) => RestartDockingObservation();
    private void OnDockingVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e) => RestartDockingObservation();

    private void RestartDockingObservation()
    {
        _dockPointerOutsideSince = null;
        if (!IsClosed && IsVisible && HasConfirmedEdgeDock && !_isDockCollapsed) _edgeDockTimer?.Start();
        else _edgeDockTimer?.Stop();
    }

    private void OnEdgeDockTimerTick(object? sender, EventArgs e)
    {
        if (IsClosed || !IsVisible || !HasConfirmedEdgeDock || _isDockCollapsed)
        {
            _edgeDockTimer?.Stop();
            return;
        }
        if (_desktopHost?.TryGetScreenBounds(out DesktopFolderNativeBounds bounds) != true
            || !_desktopHost.TryGetCursorPosition(out DesktopFolderNativePoint pointer))
        {
            _dockPointerOutsideSince = null;
            return;
        }
        ObserveDockingPointer(bounds, pointer, Environment.TickCount64);
    }

    private void ObserveDockingPointer(DesktopFolderNativeBounds bounds, DesktopFolderNativePoint pointer, long timestamp)
    {
        if (IsClosed || !HasConfirmedEdgeDock || _isDockCollapsed) return;
        bool keepOpen = _isExecuting || _isDragging || FolderMenu.IsOpen || FolderStack.HasOpenContextMenu;
        if (keepOpen || DesktopFolderDockGeometry.Contains(bounds, pointer))
        {
            _dockPointerOutsideSince = null;
            return;
        }
        _dockPointerOutsideSince ??= timestamp;
        if (timestamp - _dockPointerOutsideSince.Value >= DockCollapseDelayMilliseconds)
            UpdateDockingVisuals(collapsed: true);
    }

    #endregion
}
