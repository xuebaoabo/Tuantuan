using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Win32.SafeHandles;

namespace Tuantuan.Files;

/// <summary>仅将自己的组件 HWND 挂入 Explorer 桌面图标层；所有坐标均为屏幕物理像素。</summary>
/// <remarks>由窗口的 Dispatcher 调用。构造不创建 HWND，也不枚举或改变桌面。</remarks>
internal sealed class DesktopFolderDesktopHost
{
    #region 原生样式与状态

    internal const int StyleIndex = -16;
    internal const int ExtendedStyleIndex = -20;
    internal const int ChildStyle = 0x40000000;
    internal const int PopupStyle = unchecked((int)0x80000000);
    internal const int NoActivateStyle = 0x08000000;
    internal const int ToolWindowStyle = 0x00000080;
    internal const int AppWindowStyle = 0x00040000;
    internal const int TopmostStyle = 0x00000008;
    private const uint PositionFlags = 0x0010 | 0x0020; // SWP_NOACTIVATE | SWP_FRAMECHANGED

    private readonly Func<IntPtr> _getHandle;
    private readonly IDesktopFolderNative _native;
    private SavedWindow? _savedWindow;
    private IntPtr _desktopView;

    internal DesktopFolderDesktopHost(Window window)
        : this(() => new WindowInteropHelper(window).Handle, new DesktopFolderNative()) { }

    internal DesktopFolderDesktopHost(Func<IntPtr> getHandle, IDesktopFolderNative native)
    {
        _getHandle = getHandle;
        _native = native;
    }

    internal bool IsAttached => _savedWindow is not null;
    internal bool HasUsableHandle
    {
        get
        {
            IntPtr handle = _getHandle();
            return handle != IntPtr.Zero && _native.IsOwnedWindow(handle);
        }
    }
    internal bool IsHealthy => _savedWindow is { } saved && _getHandle() == saved.Handle &&
        _native.IsOwnedWindow(saved.Handle) && _native.IsDesktopView(_desktopView) &&
        _native.GetParent(saved.Handle) == _desktopView && _native.HaveMatchingDpiContexts(saved.Handle, _desktopView) &&
        _native.TryGetStyles(saved.Handle, out int style, out int extendedStyle) &&
        (style & ChildStyle) != 0 && (style & PopupStyle) == 0 && (extendedStyle & NoActivateStyle) != 0;

    #endregion

    #region 挂接与还原

    /// <summary>现有 HWND 挂到桌面图标容器；失败保留原显示模式，并返回可展示的原因。</summary>
    internal bool TryAttach(out string? error)
    {
        error = null;
        if (IsHealthy)
        {
            // Explorer 刷新图标可能重排兄弟窗口；只把自己的子窗口保持在图标列表上方。
            return _native.TryPosition(_getHandle(), IntPtr.Zero, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010, out error);
        }
        if (_savedWindow is not null && !TryDetach(out error)) return false;

        IntPtr handle = _getHandle();
        if (handle == IntPtr.Zero || !_native.IsOwnedWindow(handle))
        {
            error = "文件夹窗口尚未就绪，等待重新创建后再连接桌面。";
            return false;
        }
        IntPtr desktopView = _native.FindDesktopView();
        if (desktopView == IntPtr.Zero || !_native.IsDesktopView(desktopView))
        {
            error = "未找到 Windows 桌面图标层，桌面模式暂不可用。";
            return false;
        }
        // 跨进程 SetParent 在 DPI awareness 不一致时会重置子进程的 DPI，必须在任何写操作前拒绝。
        if (!_native.HaveMatchingDpiContexts(handle, desktopView))
        {
            error = "团团与 Windows 桌面的 DPI 模式不一致，无法安全连接桌面；可切换为悬浮模式。";
            return false;
        }
        if (!_native.TryGetStyles(handle, out int style, out int extendedStyle) ||
            !_native.TryGetScreenBounds(handle, out DesktopFolderNativeBounds bounds))
        {
            error = "无法读取文件夹窗口状态，未切换显示模式。";
            return false;
        }
        IntPtr originalParent = _native.GetParent(handle);
        // 本适配器只接管独立组件，不能挪动其他宿主已经接管的子窗口。
        // ShowInTaskbar=false 的 WPF Window 可能由 WPF 自己的隐藏窗口拥有；需保留该 owner。
        if ((style & ChildStyle) != 0 || (originalParent != IntPtr.Zero && !_native.IsOwnedWindow(originalParent)))
        {
            error = "文件夹窗口已属于其他窗口，无法连接桌面。";
            return false;
        }
        var saved = new SavedWindow(handle, originalParent, style, extendedStyle, bounds);
        int left = bounds.Left;
        int top = bounds.Top;
        if (!_native.TryMapScreenPoint(desktopView, ref left, ref top, out error)) return false;

        _savedWindow = saved;
        _desktopView = desktopView;
        int childStyle = (style & ~PopupStyle) | ChildStyle;
        int childExtendedStyle = (extendedStyle | NoActivateStyle | ToolWindowStyle) & ~(AppWindowStyle | TopmostStyle);
        if (!_native.TrySetStyle(handle, StyleIndex, childStyle, out error) ||
            !_native.TrySetStyle(handle, ExtendedStyleIndex, childExtendedStyle, out error) ||
            !_native.TrySetParent(handle, desktopView, out error) ||
            !_native.TryPosition(handle, IntPtr.Zero, left, top, bounds.Width, bounds.Height, PositionFlags, out error) ||
            !IsHealthy)
        {
            string attachError = error ?? "桌面在连接过程中发生变化。";
            // 部分操作成功也必须回滚，且失败不得被伪装成成功的桌面模式。
            bool restored = RestoreWindow(saved, bounds, out string? restoreError);
            if (restored) ClearAttachment();
            error = restored ? attachError : $"{attachError} 还原窗口失败：{restoreError}";
            return false;
        }
        return true;
    }

    /// <summary>恢复浮动窗口，保留用户拖动后的屏幕位置；关闭前也可调用。</summary>
    internal bool TryDetach(out string? error)
    {
        error = null;
        if (_savedWindow is not { } saved) return true;
        if (!_native.IsOwnedWindow(saved.Handle) || _getHandle() != saved.Handle)
        {
            ClearAttachment();
            return true;
        }
        DesktopFolderNativeBounds bounds = _native.TryGetScreenBounds(saved.Handle, out DesktopFolderNativeBounds currentBounds)
            ? currentBounds : saved.Bounds;
        if (!RestoreWindow(saved, bounds, out error)) return false;
        ClearAttachment();
        return true;
    }

    internal void Detach()
    {
        if (!TryDetach(out string? error)) Trace.TraceWarning("桌面文件夹还原失败：{0}", error);
    }

    private bool RestoreWindow(SavedWindow saved, DesktopFolderNativeBounds bounds, out string? error)
    {
        // SourceInitialized 时可能尚未 Show；不能用旧的 WS_VISIBLE/WS_DISABLED 覆盖此后的 WPF 状态。
        const int runtimeStateMask = 0x10000000 | 0x08000000 | 0x20000000 | 0x01000000;
        int restoredStyle = saved.Style;
        if (_native.TryGetStyles(saved.Handle, out int currentStyle, out _))
            restoredStyle = (saved.Style & ~runtimeStateMask) | (currentStyle & runtimeStateMask);
        // SetParent(NULL) 之后才去掉 WS_CHILD，顺序遵循 Win32 文档；从不修改 Explorer 的样式。
        if (!_native.TrySetParent(saved.Handle, saved.Parent, out error)) return false;
        if (!_native.TrySetStyle(saved.Handle, StyleIndex, restoredStyle, out error)) return false;
        if (!_native.TrySetStyle(saved.Handle, ExtendedStyleIndex, saved.ExtendedStyle, out error)) return false;
        IntPtr insertAfter = (saved.ExtendedStyle & TopmostStyle) != 0 ? new IntPtr(-1) : new IntPtr(-2);
        return _native.TryPosition(saved.Handle, insertAfter, bounds.Left, bounds.Top,
            bounds.Width, bounds.Height, PositionFlags, out error);
    }

    private void ClearAttachment()
    {
        _savedWindow = null;
        _desktopView = IntPtr.Zero;
    }

    #endregion

    #region 物理坐标

    internal bool TryGetScreenBounds(out DesktopFolderNativeBounds bounds)
    {
        bounds = default;
        IntPtr handle = _getHandle();
        return handle != IntPtr.Zero && _native.IsOwnedWindow(handle) && _native.TryGetScreenBounds(handle, out bounds);
    }

    /// <summary>桌面子窗口使用父级客户区坐标移动，调用方始终传屏幕物理坐标。</summary>
    internal bool TryMoveToScreenPosition(int left, int top, out string? error)
    {
        error = null;
        IntPtr handle = _getHandle();
        if (!HasUsableHandle || (_savedWindow is not null && !IsHealthy) ||
            !_native.TryGetScreenBounds(handle, out DesktopFolderNativeBounds bounds))
        {
            error = "桌面连接已失效，等待恢复后再拖动。";
            return false;
        }
        if (IsAttached && !_native.TryMapScreenPoint(_desktopView, ref left, ref top, out error)) return false;
        uint flags = IsAttached ? PositionFlags : PositionFlags | 0x0004; // 悬浮模式保留既有 z-order。
        return _native.TryPosition(handle, IntPtr.Zero, left, top, bounds.Width, bounds.Height, flags, out error);
    }

    internal bool TryGetCursorPosition(out DesktopFolderNativePoint point) => _native.TryGetCursorPosition(out point);

    #endregion

    private sealed record SavedWindow(IntPtr Handle, IntPtr Parent, int Style, int ExtendedStyle, DesktopFolderNativeBounds Bounds);
}

internal readonly record struct DesktopFolderNativeBounds(int Left, int Top, int Width, int Height);
internal readonly record struct DesktopFolderNativePoint(int X, int Y);

/// <summary>所有桌面访问均经过此边界；隔离测试不加载真实桌面 HWND。</summary>
internal interface IDesktopFolderNative
{
    IntPtr FindDesktopView();
    bool IsOwnedWindow(IntPtr handle);
    bool IsDesktopView(IntPtr handle);
    IntPtr GetParent(IntPtr handle);
    bool HaveMatchingDpiContexts(IntPtr first, IntPtr second);
    bool TryGetStyles(IntPtr handle, out int style, out int extendedStyle);
    bool TryGetScreenBounds(IntPtr handle, out DesktopFolderNativeBounds bounds);
    bool TryGetCursorPosition(out DesktopFolderNativePoint point);
    bool TryMapScreenPoint(IntPtr parent, ref int left, ref int top, out string? error);
    bool TrySetStyle(IntPtr handle, int index, int value, out string? error);
    bool TrySetParent(IntPtr handle, IntPtr parent, out string? error);
    bool TryPosition(IntPtr handle, IntPtr insertAfter, int left, int top, int width, int height, uint flags, out string? error);
}

/// <summary>只读发现 Explorer 图标层；写调用额外核实目标 HWND 属于当前团团进程。</summary>
internal sealed class DesktopFolderNative : IDesktopFolderNative
{
    #region 桌面发现与窗口状态

    public IntPtr FindDesktopView()
    {
        IntPtr desktopView = IntPtr.Zero;
        NativeMethods.EnumWindows((topLevel, _) =>
        {
            string className = ReadClassName(topLevel);
            if (className is not ("Progman" or "WorkerW")) return true;
            IntPtr child = NativeMethods.FindWindowEx(topLevel, IntPtr.Zero, "SHELLDLL_DefView", null);
            if (!IsDesktopView(child)) return true;
            desktopView = child;
            return false;
        }, IntPtr.Zero);
        return desktopView;
    }

    public bool IsOwnedWindow(IntPtr handle) => NativeMethods.IsWindow(handle) &&
        NativeMethods.GetWindowThreadProcessId(handle, out uint processId) != 0 && processId == Environment.ProcessId;

    public bool IsDesktopView(IntPtr handle)
    {
        if (!NativeMethods.IsWindow(handle) || ReadClassName(handle) != "SHELLDLL_DefView") return false;
        IntPtr topLevel = NativeMethods.GetParent(handle);
        if (!NativeMethods.IsWindow(topLevel) || ReadClassName(topLevel) is not ("Progman" or "WorkerW")) return false;
        IntPtr shell = NativeMethods.GetShellWindow();
        if (shell == IntPtr.Zero || NativeMethods.GetWindowThreadProcessId(shell, out uint shellProcessId) == 0) return false;
        NativeMethods.GetWindowThreadProcessId(handle, out uint viewProcessId);
        NativeMethods.GetWindowThreadProcessId(topLevel, out uint topLevelProcessId);
        if (viewProcessId != shellProcessId || topLevelProcessId != shellProcessId || !IsExplorerProcess(shellProcessId)) return false;
        IntPtr iconList = NativeMethods.FindWindowEx(handle, IntPtr.Zero, "SysListView32", null);
        return NativeMethods.IsWindow(iconList) &&
            NativeMethods.GetWindowThreadProcessId(iconList, out uint listProcessId) != 0 && listProcessId == shellProcessId;
    }

    public IntPtr GetParent(IntPtr handle) => NativeMethods.GetParent(handle);

    public bool HaveMatchingDpiContexts(IntPtr first, IntPtr second)
    {
        try
        {
            IntPtr firstContext = NativeMethods.GetWindowDpiAwarenessContext(first);
            IntPtr secondContext = NativeMethods.GetWindowDpiAwarenessContext(second);
            return firstContext != IntPtr.Zero && secondContext != IntPtr.Zero &&
                NativeMethods.AreDpiAwarenessContextsEqual(firstContext, secondContext);
        }
        catch (EntryPointNotFoundException) { return false; }
    }

    public bool TryGetStyles(IntPtr handle, out int style, out int extendedStyle)
    {
        style = 0;
        extendedStyle = 0;
        return IsOwnedWindow(handle) &&
            TryReadStyle(handle, DesktopFolderDesktopHost.StyleIndex, out style) &&
            TryReadStyle(handle, DesktopFolderDesktopHost.ExtendedStyleIndex, out extendedStyle);
    }

    public bool TryGetScreenBounds(IntPtr handle, out DesktopFolderNativeBounds bounds)
    {
        bounds = default;
        if (!IsOwnedWindow(handle) || !NativeMethods.GetWindowRect(handle, out NativeRectangle rectangle)) return false;
        bounds = new DesktopFolderNativeBounds(rectangle.Left, rectangle.Top, rectangle.Right - rectangle.Left, rectangle.Bottom - rectangle.Top);
        return bounds.Width > 0 && bounds.Height > 0;
    }

    public bool TryGetCursorPosition(out DesktopFolderNativePoint point)
    {
        bool read = NativeMethods.GetPhysicalCursorPos(out NativePoint cursor);
        point = new DesktopFolderNativePoint(cursor.X, cursor.Y);
        return read;
    }

    public bool TryMapScreenPoint(IntPtr parent, ref int left, ref int top, out string? error)
    {
        error = null;
        if (!IsDesktopView(parent)) { error = "Windows 桌面图标层已失效。"; return false; }
        var point = new NativePoint { X = left, Y = top };
        NativeMethods.SetLastError(0);
        int translated = NativeMethods.MapWindowPoints(IntPtr.Zero, parent, ref point, 1);
        if (translated == 0 && Marshal.GetLastWin32Error() != 0) return SetFailure("转换桌面坐标", out error);
        left = point.X;
        top = point.Y;
        return true;
    }

    private static bool IsExplorerProcess(uint processId)
    {
        using SafeProcessHandle process = NativeMethods.OpenProcess(0x1000, false, processId);
        if (process.IsInvalid) return false;
        var path = new StringBuilder(1024);
        int length = path.Capacity;
        return NativeMethods.QueryFullProcessImageName(process, 0, path, ref length) &&
            string.Equals(path.ToString(), Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), StringComparison.OrdinalIgnoreCase);
    }

    private static string ReadClassName(IntPtr handle)
    {
        var className = new StringBuilder(256);
        return NativeMethods.GetClassName(handle, className, className.Capacity) > 0 ? className.ToString() : string.Empty;
    }

    private static bool TryReadStyle(IntPtr handle, int index, out int style)
    {
        NativeMethods.SetLastError(0);
        IntPtr value = IntPtr.Size == 8 ? NativeMethods.GetWindowLongPtr(handle, index) : new IntPtr(NativeMethods.GetWindowLong(handle, index));
        style = unchecked((int)value.ToInt64());
        return value != IntPtr.Zero || Marshal.GetLastWin32Error() == 0;
    }

    #endregion

    #region 只写自己的窗口

    public bool TrySetStyle(IntPtr handle, int index, int value, out string? error)
    {
        error = null;
        if (!IsOwnedWindow(handle)) { error = "文件夹窗口已关闭。"; return false; }
        NativeMethods.SetLastError(0);
        IntPtr previous = IntPtr.Size == 8
            ? NativeMethods.SetWindowLongPtr(handle, index, new IntPtr(value))
            : new IntPtr(NativeMethods.SetWindowLong(handle, index, value));
        return previous != IntPtr.Zero || Marshal.GetLastWin32Error() == 0 || SetFailure("设置窗口样式", out error);
    }

    public bool TrySetParent(IntPtr handle, IntPtr parent, out string? error)
    {
        error = null;
        if (!IsOwnedWindow(handle)) { error = "文件夹窗口已关闭。"; return false; }
        // SetParent 前再次确认，缩小 Explorer 重建和 DPI 改变的竞态窗口。
        if (parent != IntPtr.Zero && ((!IsDesktopView(parent) && !IsOwnedWindow(parent)) || !HaveMatchingDpiContexts(handle, parent)))
        {
            error = "Windows 桌面图标层或 DPI 模式已变化。";
            return false;
        }
        NativeMethods.SetLastError(0);
        IntPtr previous = NativeMethods.SetParent(handle, parent);
        return previous != IntPtr.Zero || Marshal.GetLastWin32Error() == 0 || SetFailure("连接桌面窗口", out error);
    }

    public bool TryPosition(IntPtr handle, IntPtr insertAfter, int left, int top, int width, int height, uint flags, out string? error)
    {
        error = null;
        if (!IsOwnedWindow(handle)) { error = "文件夹窗口已关闭。"; return false; }
        return NativeMethods.SetWindowPos(handle, insertAfter, left, top, width, height, flags) || SetFailure("设置文件夹位置", out error);
    }

    private static bool SetFailure(string operation, out string? error)
    {
        int errorCode = Marshal.GetLastWin32Error();
        error = $"{operation}失败（{errorCode}）：{new Win32Exception(errorCode).Message}";
        return false;
    }

    #endregion

    #region Win32 声明

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint { internal int X; internal int Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRectangle { internal int Left; internal int Top; internal int Right; internal int Bottom; }

    private static class NativeMethods
    {
        internal delegate bool EnumWindowCallback(IntPtr handle, IntPtr parameter);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool EnumWindows(EnumWindowCallback callback, IntPtr parameter);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        internal static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string className, string? windowName);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool IsWindow(IntPtr handle);

        [DllImport("user32.dll")]
        internal static extern IntPtr GetParent(IntPtr handle);

        [DllImport("user32.dll")]
        internal static extern IntPtr GetShellWindow();

        [DllImport("user32.dll")]
        internal static extern uint GetWindowThreadProcessId(IntPtr handle, out uint processId);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        internal static extern int GetClassName(IntPtr handle, StringBuilder className, int capacity);

        [DllImport("user32.dll")]
        internal static extern IntPtr GetWindowDpiAwarenessContext(IntPtr handle);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool AreDpiAwarenessContextsEqual(IntPtr first, IntPtr second);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool GetWindowRect(IntPtr handle, out NativeRectangle rectangle);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool GetPhysicalCursorPos(out NativePoint point);

        [DllImport("user32.dll", SetLastError = true)]
        internal static extern int MapWindowPoints(IntPtr from, IntPtr to, ref NativePoint point, uint count);

        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
        internal static extern IntPtr GetWindowLongPtr(IntPtr handle, int index);

        [DllImport("user32.dll", EntryPoint = "GetWindowLongW", SetLastError = true)]
        internal static extern int GetWindowLong(IntPtr handle, int index);

        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
        internal static extern IntPtr SetWindowLongPtr(IntPtr handle, int index, IntPtr value);

        [DllImport("user32.dll", EntryPoint = "SetWindowLongW", SetLastError = true)]
        internal static extern int SetWindowLong(IntPtr handle, int index, int value);

        [DllImport("user32.dll", SetLastError = true)]
        internal static extern IntPtr SetParent(IntPtr handle, IntPtr parent);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool SetWindowPos(IntPtr handle, IntPtr insertAfter, int left, int top, int width, int height, uint flags);

        [DllImport("kernel32.dll")]
        internal static extern void SetLastError(uint errorCode);

        [DllImport("kernel32.dll", SetLastError = true)]
        internal static extern SafeProcessHandle OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inheritHandle, uint processId);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool QueryFullProcessImageName(SafeProcessHandle process, uint flags, StringBuilder imageName, ref int length);
    }

    #endregion
}
