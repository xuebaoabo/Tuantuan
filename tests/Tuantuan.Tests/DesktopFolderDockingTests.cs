using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using Tuantuan.Desktop;
using Tuantuan.Files;
using Xunit;

namespace Tuantuan.Tests;

/// <summary>停靠仅验证纯坐标计算和无 HWND 的视觉状态，不访问 Explorer、不移动真实窗口。</summary>
public sealed class DesktopFolderDockGeometryTests
{
    [Theory]
    [InlineData(20, 200, 1)]
    [InlineData(1525, 200, 2)]
    [InlineData(400, 20, 3)]
    [InlineData(400, 571, 4)]
    [InlineData(400, 200, 0)]
    [InlineData(25, 200, 0)]
    public void FindEdge_WithinTwentyFourDips_SelectsNearestWorkAreaEdge(int left, int top, int expected)
    {
        var bounds = new DesktopFolderNativeBounds(left, top, 380, 454);
        var work = new DesktopInterop.PixelRect(0, 0, 1920, 1040);

        FileDesktopFolderDockEdge edge = DesktopFolderDockGeometry.FindEdge(bounds, work, 1, 1);

        Assert.Equal((FileDesktopFolderDockEdge)expected, edge);
    }

    [Fact]
    public void FindEdge_NegativeMonitorAndDifferentDpi_UsesPhysicalPixelsPerAxis()
    {
        var work = new DesktopInterop.PixelRect(-2560, -100, 0, 1300);
        Assert.Equal(FileDesktopFolderDockEdge.Left,
            DesktopFolderDockGeometry.FindEdge(new(-2515, 200, 760, 908), work, 2, 2));
        Assert.Equal(FileDesktopFolderDockEdge.None,
            DesktopFolderDockGeometry.FindEdge(new(-2511, 200, 760, 908), work, 2, 2));
        Assert.Equal(FileDesktopFolderDockEdge.Top,
            DesktopFolderDockGeometry.FindEdge(new(-1200, -65, 760, 908), work, 2, 1.5));
        Assert.Equal(FileDesktopFolderDockEdge.None,
            DesktopFolderDockGeometry.FindEdge(new(-1200, -63, 760, 908), work, 2, 1.5));
    }

    [Theory]
    [InlineData(1, -1920, 120)]
    [InlineData(2, -380, 120)]
    [InlineData(3, -800, 40)]
    [InlineData(4, -800, 586)]
    public void Align_WorkAreaWithTaskbar_KeepsBoundsInsideSelectedMonitor(int edge, int left, int top)
    {
        DesktopFolderNativePoint snapped = DesktopFolderDockGeometry.Align(new(-800, 120, 380, 454),
            new(-1920, 40, 0, 1040), (FileDesktopFolderDockEdge)edge);

        Assert.Equal(new DesktopFolderNativePoint(left, top), snapped);
    }

    [Fact]
    public void FindEdge_OversizedWindow_DoesNotChooseAnInvisibleRightOrBottomHandle()
    {
        var work = new DesktopInterop.PixelRect(0, 0, 320, 300);
        Assert.Equal(FileDesktopFolderDockEdge.None,
            DesktopFolderDockGeometry.FindEdge(new(-60, -154, 380, 454), work, 1, 1));
        Assert.Equal(FileDesktopFolderDockEdge.Left,
            DesktopFolderDockGeometry.FindEdge(new(0, 30, 380, 454), work, 1, 1));
        Assert.Equal(new DesktopFolderNativePoint(0, 0),
            DesktopFolderDockGeometry.Align(new(40, 80, 380, 454), work, FileDesktopFolderDockEdge.Left));
    }

    [Fact]
    public void Contains_TransparentGapsWithinFullBounds_CountAsInsideUntilPointerLeavesWindow()
    {
        var bounds = new DesktopFolderNativeBounds(-200, 40, 380, 454);
        Assert.True(DesktopFolderDockGeometry.Contains(bounds, new(-200, 40)));
        Assert.True(DesktopFolderDockGeometry.Contains(bounds, new(179, 493)));
        Assert.False(DesktopFolderDockGeometry.Contains(bounds, new(180, 493)));
        Assert.False(DesktopFolderDockGeometry.Contains(bounds, new(179, 494)));
        Assert.False(DesktopFolderDockGeometry.Contains(bounds, new(-201, 100)));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(double.NaN)]
    public void FindEdge_InvalidDpi_LeavesWindowUndocked(double scale)
    {
        Assert.Equal(FileDesktopFolderDockEdge.None,
            DesktopFolderDockGeometry.FindEdge(new(0, 100, 380, 454), new(0, 0, 1920, 1040), scale, 1));
    }
}

[Collection("Hidden WPF draft lifecycle")]
public sealed class DesktopFolderDockingTests(HiddenWpfHost host)
{
    [Theory]
    [InlineData("bounds")]
    [InlineData("work-area")]
    [InlineData("move")]
    public void RestoreEdgeDocking_NativePositionUnavailable_KeepsFullFolderAndRetriesUntilConfirmed(string failure)
    {
        host.Run(() =>
        {
            var native = new FakeDockPosition
            {
                CanReadBounds = failure != "bounds",
                CanReadWorkArea = failure != "work-area",
                CanMove = failure != "move"
            };
            DesktopFolderWindow window = CreateDockedWindow(FileDesktopFolderDockEdge.Left, native);
            try
            {
                Assert.Equal(Visibility.Visible, window.RootPanel.Visibility);
                Assert.Equal(Visibility.Collapsed, window.DockHandle.Visibility);
                Assert.Equal(FileDesktopFolderDockEdge.None, ReadField<FileDesktopFolderDockEdge>(window, "_visibleDockEdge"));
                Assert.False(ReadField<bool>(window, "_isDockPositionConfirmed"));
                Assert.Equal(FileDesktopFolderDockEdge.Left, ReadField<FileDesktopFolderPlacement>(window, "_placement").DockEdge);
                int reads = native.BoundsReads;
                Invoke(window, "ApplyEdgeDockingPlacement");
                Assert.True(native.BoundsReads > reads);
                Assert.Equal(Visibility.Visible, window.RootPanel.Visibility);
                Assert.Equal(Visibility.Collapsed, window.DockHandle.Visibility);

                native.CanReadBounds = native.CanReadWorkArea = native.CanMove = true;
                Invoke(window, "ApplyEdgeDockingPlacement");

                Assert.Equal(0, native.Bounds.Left);
                Assert.Equal(Visibility.Collapsed, window.RootPanel.Visibility);
                Assert.Equal(Visibility.Visible, window.DockHandle.Visibility);
                Assert.True(ReadField<bool>(window, "_isDockPositionConfirmed"));
                int confirmedReads = native.BoundsReads;
                int confirmedMoves = native.MoveAttempts;
                for (int index = 0; index < 5; index++) Invoke(window, "ApplyEdgeDockingPlacement");
                Assert.Equal(confirmedReads, native.BoundsReads);
                Assert.Equal(confirmedMoves, native.MoveAttempts);
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window).Handle);
            }
            finally { Close(window); }
        });
    }

    [Fact]
    public void RestoreEdgeDocking_MoveChangesWindowSize_RemainsVisibleUntilStableBoundsAreVerified()
    {
        host.Run(() =>
        {
            var native = new FakeDockPosition { ChangesSizeDuringMove = true };
            DesktopFolderWindow window = CreateDockedWindow(FileDesktopFolderDockEdge.Right, native);
            try
            {
                Assert.Equal(Visibility.Visible, window.RootPanel.Visibility);
                Assert.Equal(Visibility.Collapsed, window.DockHandle.Visibility);
                native.ChangesSizeDuringMove = false;
                Invoke(window, "ApplyEdgeDockingPlacement");
                Assert.Equal(1920 - native.Bounds.Width, native.Bounds.Left);
                Assert.Equal(Visibility.Collapsed, window.RootPanel.Visibility);
                Assert.Equal(Visibility.Visible, window.DockHandle.Visibility);
            }
            finally { Close(window); }
        });
    }

    [Theory]
    [InlineData(1, 32, 36, HorizontalAlignment.Left, VerticalAlignment.Center)]
    [InlineData(2, 32, 36, HorizontalAlignment.Right, VerticalAlignment.Center)]
    [InlineData(3, 32, 36, HorizontalAlignment.Center, VerticalAlignment.Top)]
    [InlineData(4, 32, 36, HorizontalAlignment.Center, VerticalAlignment.Bottom)]
    public void RestoreEdgeDocking_UsesOnlyEdgeHandleAndPreservesWindowDimensions(int edge, double width, double height,
        HorizontalAlignment horizontal, VerticalAlignment vertical)
    {
        host.Run(() =>
        {
            DesktopFolderWindow window = CreateDockedWindow((FileDesktopFolderDockEdge)edge);
            try
            {
                Assert.Equal(Visibility.Collapsed, window.RootPanel.Visibility);
                Assert.Equal(Visibility.Visible, window.DockHandle.Visibility);
                Assert.Equal(width, window.DockHandle.Width);
                Assert.Equal(height, window.DockHandle.Height);
                Assert.Equal(horizontal, window.DockHandle.HorizontalAlignment);
                Assert.Equal(vertical, window.DockHandle.VerticalAlignment);
                Assert.Equal(380, window.Width);
                Assert.Equal(430, window.Height);
                Assert.Null(window.DockSurface.Background);
                Assert.True(window.EdgeDockingButton.IsChecked);
                Assert.False(window.IsVisible);
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window).Handle);
            }
            finally { Close(window); }
        });
    }

    [Fact]
    public void HoverHandle_OpensFolder_AndOutsideDelayClosesOnlyAfterThreeHundredMilliseconds()
    {
        host.Run(() =>
        {
            DesktopFolderWindow window = CreateDockedWindow(FileDesktopFolderDockEdge.Left);
            try
            {
                HoverHandle(window);
                Assert.Equal(Visibility.Visible, window.RootPanel.Visibility);
                Observe(window, new(500, 500), 1000);
                Observe(window, new(500, 500), 1299);
                Assert.Equal(Visibility.Visible, window.RootPanel.Visibility);
                Observe(window, new(500, 500), 1300);
                Assert.Equal(Visibility.Collapsed, window.RootPanel.Visibility);
                Assert.Equal(Visibility.Visible, window.DockHandle.Visibility);
                HoverHandle(window);
                Assert.Equal(Visibility.Visible, window.RootPanel.Visibility);
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window).Handle);
            }
            finally { Close(window); }
        });
    }

    [Fact]
    public void PointerReentersTransparentBounds_ResetsOutsideDelayWithoutFlickering()
    {
        host.Run(() =>
        {
            DesktopFolderWindow window = CreateDockedWindow(FileDesktopFolderDockEdge.Top);
            try
            {
                HoverHandle(window);
                Observe(window, new(500, 500), 1000);
                Observe(window, new(100, 20), 1200);
                Observe(window, new(500, 500), 1300);
                Observe(window, new(500, 500), 1599);
                Assert.Equal(Visibility.Visible, window.RootPanel.Visibility);
                Observe(window, new(500, 500), 1600);
                Assert.Equal(Visibility.Collapsed, window.RootPanel.Visibility);
            }
            finally { Close(window); }
        });
    }

    [Theory]
    [InlineData("_isExecuting")]
    [InlineData("_isDragging")]
    public void ActiveOperation_ResetsCollapseDelayUntilOperationFinishes(string field)
    {
        host.Run(() =>
        {
            DesktopFolderWindow window = CreateDockedWindow(FileDesktopFolderDockEdge.Right);
            try
            {
                HoverHandle(window);
                SetField(window, field, true);
                Observe(window, new(500, 500), 1000);
                Observe(window, new(500, 500), 2000);
                Assert.Equal(Visibility.Visible, window.RootPanel.Visibility);
                SetField(window, field, false);
                Observe(window, new(500, 500), 2100);
                Observe(window, new(500, 500), 2399);
                Assert.Equal(Visibility.Visible, window.RootPanel.Visibility);
                Observe(window, new(500, 500), 2400);
                Assert.Equal(Visibility.Collapsed, window.RootPanel.Visibility);
            }
            finally { SetField(window, field, false); Close(window); }
        });
    }

    [Fact]
    public void FileContextMenu_OpenOutsideWindow_KeepsDockedFolderVisible()
    {
        host.Run(() =>
        {
            DesktopFolderWindow window = CreateDockedWindow(FileDesktopFolderDockEdge.Bottom);
            var menu = new ContextMenu();
            try
            {
                HoverHandle(window);
                window.FolderStack.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
                Invoke(window.FolderStack, "OnContextMenuOpened", menu, new RoutedEventArgs());
                Observe(window, new(500, 500), 1000);
                Observe(window, new(500, 500), 2000);
                Assert.True(window.FolderStack.HasOpenContextMenu);
                Assert.Equal(Visibility.Visible, window.RootPanel.Visibility);
                Invoke(window.FolderStack, "OnContextMenuClosed", menu, new RoutedEventArgs());
                Observe(window, new(500, 500), 2100);
                Observe(window, new(500, 500), 2400);
                Assert.Equal(Visibility.Collapsed, window.RootPanel.Visibility);
            }
            finally { Close(window); }
        });
    }

    [Fact]
    public void ApplyPlacement_DisablesDocking_RestoresOriginalContentAndClearsHandle()
    {
        host.Run(() =>
        {
            DesktopFolderWindow window = CreateDockedWindow(FileDesktopFolderDockEdge.Left);
            try
            {
                SetField(window, "_placement", new FileDesktopFolderPlacement
                {
                    NodeKey = "collection:test", IsEdgeDockingEnabled = false, DockEdge = FileDesktopFolderDockEdge.Left
                });
                Invoke(window, "ApplyEdgeDockingPlacement");
                Assert.Equal(Visibility.Visible, window.RootPanel.Visibility);
                Assert.Equal(Visibility.Collapsed, window.DockHandle.Visibility);
                Assert.False(window.EdgeDockingButton.IsChecked);
                Observe(window, new(500, 500), 1000);
                Observe(window, new(500, 500), 2000);
                Assert.Equal(Visibility.Visible, window.RootPanel.Visibility);
            }
            finally { Close(window); }
        });
    }

    private static DesktopFolderWindow CreateDockedWindow(FileDesktopFolderDockEdge edge, FakeDockPosition? native = null)
    {
        var window = new DesktopFolderWindow();
        SetField(window, "_placement", new FileDesktopFolderPlacement
        {
            NodeKey = "collection:test", IsEdgeDockingEnabled = true, DockEdge = edge
        });
        Invoke(window, "InitializeEdgeDocking");
        SetField(window, "_dockPosition", (native ?? new FakeDockPosition()).CreatePosition());
        Invoke(window, "RestoreEdgeDocking");
        return window;
    }

    private static void HoverHandle(DesktopFolderWindow window) => window.DockHandle.RaiseEvent(
        new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = Mouse.MouseEnterEvent });

    private static void Observe(DesktopFolderWindow window, DesktopFolderNativePoint point, long time) =>
        Invoke(window, "ObserveDockingPointer", new DesktopFolderNativeBounds(0, 0, 380, 454), point, time);

    private static void SetField(object owner, string name, object value) => owner.GetType()
        .GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(owner, value);

    private static T ReadField<T>(object owner, string name) => (T)owner.GetType()
        .GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(owner)!;

    private static void Invoke(object owner, string name, params object[] arguments) => owner.GetType()
        .GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(owner, arguments);

    private static void Close(DesktopFolderWindow window)
    {
        Invoke(window, "DisposeEdgeDocking");
        window.Close();
    }

    private sealed class FakeDockPosition
    {
        internal DesktopFolderNativeBounds Bounds { get; private set; } = new(400, 200, 380, 454);
        internal bool CanReadBounds { get; set; } = true;
        internal bool CanReadWorkArea { get; set; } = true;
        internal bool CanMove { get; set; } = true;
        internal bool ChangesSizeDuringMove { get; set; }
        internal int BoundsReads { get; private set; }
        internal int MoveAttempts { get; private set; }

        internal DesktopFolderDockPosition CreatePosition() => new(
            () =>
            {
                BoundsReads++;
                return CanReadBounds ? Bounds : null;
            },
            _ => CanReadWorkArea ? new DesktopInterop.PixelRect(0, 0, 1920, 1040) : null,
            (left, top) =>
            {
                MoveAttempts++;
                if (CanMove) Bounds = Bounds with
                {
                    Left = left, Top = top, Width = Bounds.Width + (ChangesSizeDuringMove ? 1 : 0)
                };
            });
    }
}
