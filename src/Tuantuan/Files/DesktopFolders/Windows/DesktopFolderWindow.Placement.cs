using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using Tuantuan.Desktop;

namespace Tuantuan.Files;

public partial class DesktopFolderWindow
{
    private DesktopFolderDesktopHost? _desktopHost;
    private HwndSource? _desktopWindowSource;
    private DesktopFolderNativePoint? _initialScreenPosition;
    private DesktopFolderNativePoint? _lastScreenPosition;
    private DesktopFolderNativePoint _desktopDragPointer;
    private DesktopFolderNativeBounds _desktopDragBounds;
    private UIElement? _desktopDragCaptureTarget;
    private bool _desktopDragActive;
    private bool _nativeWindowInitialized;
    private bool _initialPlacementApplied;
    private bool _closingPlacement;
    private string? _desktopAttachmentError;

    internal bool IsDesktopAttached => _desktopHost?.IsAttached == true;
    internal FileDesktopFolderDisplayMode DisplayMode => _placement?.DisplayMode ?? FileDesktopFolderDisplayMode.Desktop;

    private void InitializeDesktopPlacement()
    {
        _desktopHost = new DesktopFolderDesktopHost(this);
        if (_placement is { ScreenLeft: int left, ScreenTop: int top })
            _initialScreenPosition = _lastScreenPosition = new DesktopFolderNativePoint(left, top);
        SourceInitialized += OnDesktopSourceInitialized;
        Closing += OnDesktopPlacementClosing;
    }

    private void OnDesktopSourceInitialized(object? sender, EventArgs e)
    {
        _nativeWindowInitialized = true;
        _desktopWindowSource = HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);
        _desktopWindowSource?.AddHook(DesktopWindowMessage);
        CacheScreenPlacement();
        _initialScreenPosition ??= _lastScreenPosition;
        // 在首次显示前确定桌面层；Loaded 后再纠正 WPF 首轮布局产生的位置变化。
        RefreshDesktopAttachment();
    }

    private void ApplyInitialNativePlacement()
    {
        if (_desktopHost is null || _initialPlacementApplied || IsClosed) return;
        RefreshDesktopAttachment();
        if (_initialScreenPosition is { } point && _desktopHost.HasUsableHandle)
            MoveNativeWindowWithinScreen(point.X, point.Y);
        _initialPlacementApplied = true;
        _hasRuntimePlacement = true;
        CacheScreenPlacement();
        RestoreEdgeDocking();
        SavePlacement();
        DockLayoutChanged?.Invoke();
    }

    /// <summary>同步最新模式和置顶偏好；保留正在拖动的实际位置，不回写旧设置。</summary>
    internal void ApplyPlacement(FileDesktopFolderPlacement placement)
    {
        if (IsClosed || placement.NodeKey != NodeKey) return;
        bool modeChanged = DisplayMode != placement.DisplayMode;
        bool pinChanged = _placement?.IsTopmost != placement.IsTopmost;
        _placement = placement;
        if (!_isExecuting && !_isDragging) ApplyEdgeDockingPlacement();
        if (!_nativeWindowInitialized && !_isExecuting)
            Topmost = placement.DisplayMode == FileDesktopFolderDisplayMode.Floating && placement.IsTopmost;
        if (!_isExecuting && !_isDragging && (modeChanged || pinChanged)) RefreshDesktopAttachment();
        UpdatePin();
    }

    /// <summary>保持桌面挂载；仅原生组件窗口已销毁时返回 false，交由管理器重建。</summary>
    internal bool RefreshDesktopAttachment()
    {
        if (IsClosed) return false;
        if (_desktopHost is null || !_nativeWindowInitialized || _closingPlacement) return true;
        if (!_desktopHost.HasUsableHandle) return false;
        if (_isExecuting || _isDragging) return true;
        CacheScreenPlacement();
        bool completed;
        string? error;
        if (DisplayMode == FileDesktopFolderDisplayMode.Desktop)
        {
            if (Topmost) Topmost = false;
            completed = _desktopHost.TryAttach(out error);
        }
        else
        {
            completed = _desktopHost.TryDetach(out error);
            if (completed) Topmost = _placement?.IsTopmost == true;
        }
        if (!completed)
        {
            error ??= "桌面显示模式切换未完成，将自动重试。";
            if (_desktopAttachmentError != error)
            {
                _desktopAttachmentError = error;
                Trace.TraceWarning("桌面文件夹显示模式切换失败：{0}", error);
                _service?.Notify("桌面文件夹：" + error, true);
            }
        }
        else if (_desktopAttachmentError is not null)
        {
            _desktopAttachmentError = null;
        }
        CacheScreenPlacement();
        ApplyEdgeDockingPlacement();
        UpdatePin();
        return true;
    }

    private void UpdateDesktopAttachmentChrome()
    {
        bool desktopFailed = _desktopAttachmentError is not null && DisplayMode == FileDesktopFolderDisplayMode.Desktop;
        bool floatingFailed = _desktopAttachmentError is not null && DisplayMode == FileDesktopFolderDisplayMode.Floating;
        DesktopModeButton.Header = desktopFailed ? "放在桌面（当前临时悬浮）" : "放在桌面";
        FloatingModeButton.Header = floatingFailed ? "悬浮显示（切换未完成）" : "悬浮显示";
        DesktopModeButton.ToolTip = desktopFailed ? _desktopAttachmentError : "跟随桌面显示，保留文件夹和叠卡效果";
        FloatingModeButton.ToolTip = floatingFailed ? _desktopAttachmentError : "作为独立悬浮组件，可固定在最前";
        UpdateFolderToolTip();
    }

    private void ChangeDisplayMode(FileDesktopFolderDisplayMode mode)
    {
        if (_settings is null || _placement is null || IsClosed || _isExecuting || _isDragging) { UpdatePin(); return; }
        try
        {
            SavePlacement();
            _settings.SetDisplayMode(NodeKey, mode);
            FileDesktopFolderPlacement? current = _settings.Load().FirstOrDefault(item => item.NodeKey == NodeKey);
            if (current is not null) ApplyPlacement(current);
        }
        catch (Exception exception) { ReportError(exception); UpdatePin(); }
    }

    private void ToggleFloatingPin()
    {
        if (DisplayMode != FileDesktopFolderDisplayMode.Floating || _isExecuting) { UpdatePin(); return; }
        Topmost = !Topmost;
        UpdatePin(); SavePlacement();
    }

    private void CacheScreenPlacement()
    {
        if (_desktopHost?.TryGetScreenBounds(out DesktopFolderNativeBounds bounds) == true)
            _lastScreenPosition = new DesktopFolderNativePoint(bounds.Left, bounds.Top);
    }

    private void MoveNativeWindowWithinScreen(int left, int top)
    {
        if (_desktopHost?.TryGetScreenBounds(out DesktopFolderNativeBounds bounds) != true) return;
        DesktopInterop.PixelRect work = DesktopInterop.GetWorkingArea(new DesktopInterop.PixelRect(left, top, left + bounds.Width, top + bounds.Height));
        left = Math.Clamp(left, work.Left, Math.Max(work.Left, work.Right - bounds.Width));
        top = Math.Clamp(top, work.Top, Math.Max(work.Top, work.Bottom - bounds.Height));
        if (!_desktopHost.TryMoveToScreenPosition(left, top, out string? error))
            Trace.TraceWarning("桌面文件夹定位失败：{0}", error);
    }

    private void BeginDesktopDrag(UIElement captureTarget)
    {
        if (_desktopHost is null || !_desktopHost.TryGetScreenBounds(out _desktopDragBounds)
            || !_desktopHost.TryGetCursorPosition(out _desktopDragPointer)) return;
        _desktopDragActive = _isDragging = true;
        _desktopDragCaptureTarget = captureTarget;
        UpdateHoverRetention(); UpdatePin();
        if (!captureTarget.CaptureMouse()) FinishDesktopDrag();
    }

    private void ContinueDesktopDrag()
    {
        if (!_desktopDragActive || _desktopHost is null) return;
        if (Mouse.LeftButton != MouseButtonState.Pressed) { FinishDesktopDrag(); return; }
        if (!_desktopHost.TryGetCursorPosition(out DesktopFolderNativePoint pointer)) return;
        MoveNativeWindowWithinScreen(_desktopDragBounds.Left + pointer.X - _desktopDragPointer.X,
            _desktopDragBounds.Top + pointer.Y - _desktopDragPointer.Y);
        CacheScreenPlacement();
    }

    private void FinishDesktopDrag()
    {
        ClearFolderDragGesture();
        if (!_desktopDragActive) return;
        _desktopDragActive = _isDragging = false;
        UIElement? captureTarget = _desktopDragCaptureTarget;
        _desktopDragCaptureTarget = null;
        if (captureTarget?.IsMouseCaptured == true) captureTarget.ReleaseMouseCapture();
        CacheScreenPlacement(); OnDockDragCompleted(); SavePlacement(); UpdateHoverRetention(); UpdatePin();
    }

    private IntPtr DesktopWindowMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message == 0x0021 && IsDesktopAttached) // WM_MOUSEACTIVATE：保持桌面层身份，不激活独立浮窗。
        {
            handled = true;
            return new IntPtr(3); // MA_NOACTIVATE，继续传递点击事件。
        }
        return IntPtr.Zero;
    }

    private void OnDesktopPlacementClosing(object? sender, CancelEventArgs e)
    {
        _closingPlacement = true;
        FinishDesktopDrag();
        CacheScreenPlacement(); SavePlacement();
        // 主动关闭时先解除跨进程父子关系；只恢复团团自身 HWND，不改变桌面窗口。
        _desktopHost?.Detach();
    }

    private void DisposeDesktopPlacement()
    {
        SourceInitialized -= OnDesktopSourceInitialized;
        Closing -= OnDesktopPlacementClosing;
        if (_desktopWindowSource is { IsDisposed: false }) _desktopWindowSource.RemoveHook(DesktopWindowMessage);
        _desktopWindowSource = null;
        _desktopHost?.Detach();
    }
}
