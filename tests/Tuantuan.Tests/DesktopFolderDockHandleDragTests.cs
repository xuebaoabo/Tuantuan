using System.Reflection;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using Tuantuan.Files;
using Xunit;

namespace Tuantuan.Tests;

/// <summary>只合成离屏手势并检查拖动状态，不捕获系统鼠标、不调用 DragMove 或显示窗口。</summary>
[Collection("Hidden WPF draft lifecycle")]
public sealed class DesktopFolderDockHandleDragTests(HiddenWpfHost host)
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DragPointerDown_LabelAndCoverRequireOwnLeftGestureAndSystemThreshold(bool useHandle)
    {
        host.Run(() =>
        {
            var window = new DesktopFolderWindow();
            try
            {
                UIElement source = useHandle ? window.DockHandle : window.FolderButton;
                UIElement other = useHandle ? window.FolderButton : window.DockHandle;
                RaiseButton(source, UIElement.PreviewMouseLeftButtonDownEvent);
                Assert.Same(source, ReadField<UIElement>(window, "_dragSource"));
                Point start = ReadField<Point>(window, "_dragStart");
                var belowThreshold = new Point(start.X + SystemParameters.MinimumHorizontalDragDistance / 2,
                    start.Y + SystemParameters.MinimumVerticalDragDistance / 2);
                var pastThreshold = new Point(start.X + SystemParameters.MinimumHorizontalDragDistance + 1, start.Y);
                Assert.False(TakeDrag(window, source, belowThreshold));
                Assert.False(TakeDrag(window, other, pastThreshold));
                Assert.False(TakeDrag(window, window.FileCards, pastThreshold));
                Assert.True(TakeDrag(window, source, pastThreshold));
                Assert.Null(ReadField<object?>(window, "_dragSource"));
                Assert.Null(ReadField<object?>(window, "_dragStart"));
                Assert.False(TakeDrag(window, source, pastThreshold));
                Assert.False(window.Topmost);
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window).Handle);
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void DragGesture_ReleaseDoubleClickBusyAndClosePreventLateDrag()
    {
        host.Run(() =>
        {
            var window = new DesktopFolderWindow();
            try
            {
                RaiseButton(window.DockHandle, UIElement.PreviewMouseLeftButtonDownEvent);
                RaiseButton(window.DockHandle, UIElement.PreviewMouseLeftButtonUpEvent);
                Assert.Null(ReadField<object?>(window, "_dragStart"));
                Assert.False(TakeDrag(window, window.DockHandle, new Point(100, 100)));

                RaiseButton(window.DockHandle, UIElement.PreviewMouseLeftButtonDownEvent, clickCount: 2);
                Assert.Null(ReadField<object?>(window, "_dragSource"));
                RaiseButton(window.DockHandle, UIElement.PreviewMouseRightButtonDownEvent, button: MouseButton.Right);
                Assert.Null(ReadField<object?>(window, "_dragSource"));

                foreach (string fieldName in new[] { "_isExecuting", "_isDragging" })
                {
                    SetField(window, fieldName, true);
                    RaiseButton(window.DockHandle, UIElement.PreviewMouseLeftButtonDownEvent);
                    Assert.Null(ReadField<object?>(window, "_dragSource"));
                    SetField(window, fieldName, false);
                }

                RaiseButton(window.DockHandle, UIElement.PreviewMouseLeftButtonDownEvent);
                Assert.False(TakeDrag(window, window.DockHandle, new Point(100, 100), MouseButtonState.Released));
                Assert.Null(ReadField<object?>(window, "_dragStart"));
                RaiseButton(window.DockHandle, UIElement.PreviewMouseLeftButtonDownEvent);
                window.Close();
                Assert.Null(ReadField<object?>(window, "_dragSource"));
                Assert.False(TakeDrag(window, window.DockHandle, new Point(100, 100)));
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window).Handle);
            }
            finally { window.Close(); }
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DesktopDrag_LostCaptureFinishesOnlyForActualSourceAndClearsState(bool useHandle)
    {
        host.Run(() =>
        {
            var window = new DesktopFolderWindow();
            try
            {
                UIElement source = useHandle ? window.DockHandle : window.FolderButton;
                UIElement other = useHandle ? window.FolderButton : window.DockHandle;
                RaiseButton(source, UIElement.PreviewMouseLeftButtonDownEvent);
                SetField(window, "_desktopDragActive", true);
                SetField(window, "_isDragging", true);
                SetField(window, "_desktopDragCaptureTarget", source);
                window.FolderStack.KeepExpanded = true;

                RaiseLostCapture(other);
                Assert.True(ReadField<bool>(window, "_desktopDragActive"));
                Assert.Same(source, ReadField<UIElement>(window, "_desktopDragCaptureTarget"));
                RaiseLostCapture(source);

                Assert.False(ReadField<bool>(window, "_desktopDragActive"));
                Assert.False(ReadField<bool>(window, "_isDragging"));
                Assert.Null(ReadField<object?>(window, "_desktopDragCaptureTarget"));
                Assert.Null(ReadField<object?>(window, "_dragStart"));
                Assert.False(window.FolderStack.KeepExpanded);
                RaiseLostCapture(source);
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window).Handle);
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void HandleClick_SingleRevealsDoubleOpensAndDraggingDoesNotOpen()
    {
        host.Run(() =>
        {
            var window = new DesktopFolderWindow();
            var openedNodeKeyList = new List<string>();
            try
            {
                SetField(window, "_placement", new FileDesktopFolderPlacement
                {
                    NodeKey = "collection:drag-test", IsEdgeDockingEnabled = true, DockEdge = FileDesktopFolderDockEdge.Left
                });
                SetField(window, "_node", new FileCollectionTreeNode { Key = "collection:drag-test", Name = "资料" });
                SetField(window, "_openFolderPage", (Action<string>)openedNodeKeyList.Add);
                SetField(window, "_isDockPositionConfirmed", true);
                Invoke(window, "InitializeEdgeDocking");
                Invoke(window, "UpdateDockingVisuals", true);
                Assert.Equal(Visibility.Collapsed, window.RootPanel.Visibility);

                RaiseButton(window.DockHandle, UIElement.MouseLeftButtonDownEvent);
                Assert.Equal(Visibility.Visible, window.RootPanel.Visibility);
                Assert.Empty(openedNodeKeyList);
                RaiseButton(window.DockHandle, UIElement.MouseLeftButtonDownEvent, clickCount: 2);
                Assert.Equal("collection:drag-test", Assert.Single(openedNodeKeyList));
                SetField(window, "_isDragging", true);
                RaiseButton(window.DockHandle, UIElement.MouseLeftButtonDownEvent, clickCount: 2);
                Assert.Single(openedNodeKeyList);
                SetField(window, "_isDragging", false);
                Assert.False(window.Topmost);
                Assert.False(window.IsVisible);
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window).Handle);
            }
            finally { window.Close(); }
        });
    }

    private static void RaiseButton(UIElement source, RoutedEvent routedEvent, int clickCount = 1, MouseButton button = MouseButton.Left)
    {
        var args = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, button) { RoutedEvent = routedEvent };
        typeof(MouseButtonEventArgs).GetProperty(nameof(MouseButtonEventArgs.ClickCount))!.SetValue(args, clickCount);
        source.RaiseEvent(args);
    }

    private static void RaiseLostCapture(UIElement source) => source.RaiseEvent(
        new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount) { RoutedEvent = Mouse.LostMouseCaptureEvent });

    private static bool TakeDrag(DesktopFolderWindow window, UIElement source, Point point,
        MouseButtonState leftButton = MouseButtonState.Pressed) => (bool)Invoke(window, "TryTakeFolderDrag", source, point, leftButton)!;

    private static object? Invoke(object target, string name, params object[] arguments) => target.GetType()
        .GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(target, arguments);

    private static void SetField(object target, string name, object value) => target.GetType()
        .GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(target, value);

    private static T ReadField<T>(object target, string name) => (T)target.GetType()
        .GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(target)!;
}
