using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace Tuantuan.Desktop;

/// <summary>在物理像素坐标中约束窗口，避免混合 DPI 或负坐标显示器导致桌宠丢失。</summary>
internal static class DesktopInterop
{
    private const int ExtendedStyleIndex = -20;
    private const int NoActivateStyle = 0x08000000;
    private const int ToolWindowStyle = 0x00000080;
    private const uint NoSize = 0x0001;
    private const uint NoZOrder = 0x0004;
    private const uint NoActivate = 0x0010;

    public static void PreventActivation(Window window)
    {
        nint handle = new WindowInteropHelper(window).Handle;
        SetWindowLongPtr(handle, ExtendedStyleIndex,
            GetWindowLongPtr(handle, ExtendedStyleIndex) | NoActivateStyle | ToolWindowStyle);
        HwndSource.FromHwnd(handle)?.AddHook(PreventMouseActivation);
    }

    public static PixelRect GetWindowBounds(Window window)
    {
        GetWindowRect(new WindowInteropHelper(window).Handle, out PixelRect bounds);
        return bounds;
    }

    public static (int X, int Y) GetPointerPosition()
    {
        GetCursorPos(out PixelPoint point);
        return (point.X, point.Y);
    }

    public static void MoveWindow(Window window, int x, int y, bool constrain = true)
    {
        nint handle = new WindowInteropHelper(window).Handle;
        GetWindowRect(handle, out PixelRect bounds);
        var desired = new PixelRect(x, y, x + bounds.Width, y + bounds.Height);
        if (constrain)
        {
            PixelRect work = GetWorkingArea(desired);
            x = Math.Clamp(x, work.Left, Math.Max(work.Left, work.Right - bounds.Width));
            y = Math.Clamp(y, work.Top, Math.Max(work.Top, work.Bottom - bounds.Height));
        }
        SetWindowPos(handle, 0, x, y, 0, 0, NoSize | NoZOrder | NoActivate);
    }

    public static void ConstrainWindow(Window window)
    {
        if (!window.IsLoaded) return;
        PixelRect bounds = GetWindowBounds(window);
        MoveWindow(window, bounds.Left, bounds.Top);
    }

    public static void PlaceBeside(Window window, Window anchor)
    {
        PixelRect pet = GetWindowBounds(anchor);
        PixelRect card = GetWindowBounds(window);
        PixelRect work = GetWorkingArea(pet);
        int x = pet.Right + 12;
        if (x + card.Width > work.Right) x = pet.Left - card.Width - 12;
        MoveWindow(window, x, pet.Bottom - card.Height);
    }

    public static void PlaceInCorner(Window window)
    {
        PixelRect work = GetWorkingArea(new PixelRect(0, 0, 1, 1));
        PixelRect bounds = GetWindowBounds(window);
        MoveWindow(window, work.Right - bounds.Width - 28, work.Bottom - bounds.Height - 28);
    }

    public static PixelRect GetWorkingArea(PixelRect bounds)
    {
        var monitor = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(MonitorFromRect(ref bounds, 2), ref monitor))
            throw new InvalidOperationException("无法读取显示器工作区域。");
        return monitor.Work;
    }

    private static nint PreventMouseActivation(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == 0x0021)
        {
            handled = true;
            return 3; // MA_NOACTIVATE：点击桌宠和到期提示不能抢走编辑器焦点。
        }
        return 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct PixelRect(int left, int top, int right, int bottom)
    {
        public int Left = left;
        public int Top = top;
        public int Right = right;
        public int Bottom = bottom;
        public readonly int Width => Right - Left;
        public readonly int Height => Bottom - Top;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PixelPoint { public int X; public int Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo { public int Size; public PixelRect Monitor; public PixelRect Work; public uint Flags; }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern nint GetWindowLongPtr(nint hwnd, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern nint SetWindowLongPtr(nint hwnd, int index, nint value);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint hwnd, nint insertAfter, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint hwnd, out PixelRect rect);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out PixelPoint point);
    [DllImport("user32.dll")] private static extern nint MonitorFromRect(ref PixelRect rect, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);
}
