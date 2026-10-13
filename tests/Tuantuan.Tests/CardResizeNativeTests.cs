using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using Tuantuan.Desktop;
using Xunit;

namespace Tuantuan.Tests;

/// <summary>仅显示屏幕外的自有测试窗，验证真实原生命中链路；不激活窗口或发送鼠标输入。</summary>
[Collection("Hidden WPF draft lifecycle")]
public sealed class CardResizeNativeTests(HiddenWpfHost host)
{
    private const int HitTestMessage = 0x0084;
    private const int VirtualScreenLeftMetric = 76;
    private const int VirtualScreenTopMetric = 77;
    private const int OffscreenMarginPixels = 64;
    private const uint KeepSizeZOrderAndActivation = 0x0001 | 0x0004 | 0x0010;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WindowChrome_NativeHitTesting_MapsEightResizeDirectionsAndInterior(bool allowsTransparency)
    {
        host.Run(() =>
        {
            var window = new Window
            {
                Title = "Tuantuan offscreen resize test", ShowActivated = false, ShowInTaskbar = false,
                WindowStyle = WindowStyle.None, WindowStartupLocation = WindowStartupLocation.Manual,
                Width = 400, Height = 360,
                AllowsTransparency = allowsTransparency, Background = Brushes.Transparent,
                Content = new Border { Background = Brushes.White, CornerRadius = new CornerRadius(16) }
            };
            try
            {
                CardResizeBehavior.Attach(window);
                window.SourceInitialized += (_, _) => PositionOffscreen(new WindowInteropHelper(window).Handle);
                nint handle = new WindowInteropHelper(window).EnsureHandle();
                Assert.NotEqual(nint.Zero, handle);
                // EnsureHandle 只创建隐藏 HWND；以移动后的实际 DPI 尺寸再定位一次，Show 前验证物理边界。
                PositionOffscreen(handle);
                VerifyOffscreenBounds(handle);
                Assert.False(window.IsVisible);
                window.Show();
                window.UpdateLayout();
                VerifyOffscreenBounds(handle);
                Assert.False(window.IsActive);
                Assert.False(window.ShowInTaskbar);
                double width = window.ActualWidth;
                double height = window.ActualHeight;
                (Point Position, int Expected, string Name)[] sampleArray =
                [
                    (new(4, height / 2), 10, "Left"),
                    (new(width / 2, 4), 12, "Top"),
                    (new(width - 4, height / 2), 11, "Right"),
                    (new(width / 2, height - 4), 15, "Bottom"),
                    (new(12, 12), 13, "TopLeft"),
                    (new(width - 12, 12), 14, "TopRight"),
                    (new(12, height - 12), 16, "BottomLeft"),
                    (new(width - 12, height - 12), 17, "BottomRight"),
                    (new(width / 2, height / 2), 1, "Client")
                ];
                foreach ((Point position, int expected, string name) in sampleArray)
                {
                    Point screenPosition = window.PointToScreen(position);
                    nint hit = SendMessage(handle, HitTestMessage, nint.Zero, PackScreenPosition(screenPosition));
                    Assert.True(hit == expected,
                        $"透明={allowsTransparency}，{name} 的逻辑点 {position} / 屏幕点 {screenPosition} 期望 {expected}，实际 {hit}。");
                }
                Assert.False(window.IsActive);
            }
            finally { window.Close(); }
            Assert.False(window.IsVisible);
        });
    }

    private static void PositionOffscreen(nint handle)
    {
        Assert.True(GetWindowRect(handle, out NativeRect bounds), "无法取得隐藏测试窗口的物理尺寸。");
        int left = checked(GetSystemMetrics(VirtualScreenLeftMetric) - (bounds.Right - bounds.Left) - OffscreenMarginPixels);
        int top = checked(GetSystemMetrics(VirtualScreenTopMetric) - (bounds.Bottom - bounds.Top) - OffscreenMarginPixels);
        Assert.InRange(left, short.MinValue, short.MaxValue);
        Assert.InRange(top, short.MinValue, short.MaxValue);
        Assert.True(SetWindowPos(handle, nint.Zero, left, top, 0, 0, KeepSizeZOrderAndActivation),
            "无法将隐藏测试窗口安全放置到虚拟桌面外。");
    }

    private static void VerifyOffscreenBounds(nint handle)
    {
        Assert.True(GetWindowRect(handle, out NativeRect bounds), "无法验证测试窗口的物理位置。");
        Assert.True(bounds.Right < GetSystemMetrics(VirtualScreenLeftMetric)
            && bounds.Bottom < GetSystemMetrics(VirtualScreenTopMetric), "测试窗口必须完全位于可见虚拟桌面之外。");
        Assert.InRange(bounds.Left, short.MinValue, short.MaxValue);
        Assert.InRange(bounds.Top, short.MinValue, short.MaxValue);
        Assert.InRange(bounds.Right, short.MinValue, short.MaxValue);
        Assert.InRange(bounds.Bottom, short.MinValue, short.MaxValue);
    }

    private static nint PackScreenPosition(Point position)
    {
        int x = checked((int)Math.Round(position.X));
        int y = checked((int)Math.Round(position.Y));
        Assert.InRange(x, short.MinValue, short.MaxValue);
        Assert.InRange(y, short.MinValue, short.MaxValue);
        // WM_NCHITTEST 使用有符号 16 位屏幕坐标，保留负坐标而不是按无符号坐标解释。
        return unchecked((int)((uint)(ushort)(short)x | ((uint)(ushort)(short)y << 16)));
    }

    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern nint SendMessage(nint window, int message, nint wParam, nint lParam);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(nint window, out NativeRect bounds);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(nint window, nint insertAfter, int x, int y, int width, int height, uint flags);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        internal int Left;
        internal int Top;
        internal int Right;
        internal int Bottom;
    }
}
