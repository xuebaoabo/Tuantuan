using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;
using Path = System.Windows.Shapes.Path;

namespace Tuantuan.Desktop;

/// <summary>为无边框卡片提供八方向原生缩放命中区；保留 Windows 的 DPI、最小尺寸和拖动行为。</summary>
internal sealed class CardResizeBehavior
{
    internal const double EdgeSize = 8;
    internal const double CornerSize = 20;
    private const int SizingMessage = 0x0214;
    private static readonly DependencyProperty BehaviorProperty = DependencyProperty.RegisterAttached(
        "ResizeBehavior", typeof(CardResizeBehavior), typeof(CardResizeBehavior));
    private readonly Window _window;
    private readonly Action? _resizeStarted;
    private HwndSource? _source;
    private bool _hasUserResized;

    private CardResizeBehavior(Window window, Action? resizeStarted, double cornerRadius)
    {
        _window = window;
        _resizeStarted = resizeStarted;
        if (window.Content is not FrameworkElement content) throw new InvalidOperationException("卡片需要先设置内容，再启用缩放。");
        window.ResizeMode = ResizeMode.CanResize;
        WindowChrome.SetWindowChrome(window, new WindowChrome
        {
            CaptionHeight = 0, ResizeBorderThickness = new Thickness(EdgeSize),
            CornerRadius = new CornerRadius(cornerRadius), GlassFrameThickness = new Thickness(0), UseAeroCaptionButtons = false
        });

        window.Content = null;
        var root = new Grid { Name = "ResizableCardRoot" };
        root.Children.Add(content);
        var handles = new Grid { Name = "CardResizeHandles" };
        foreach (ResizeGripDirection direction in new[]
        {
            ResizeGripDirection.Left, ResizeGripDirection.Top, ResizeGripDirection.Right, ResizeGripDirection.Bottom,
            ResizeGripDirection.TopLeft, ResizeGripDirection.TopRight, ResizeGripDirection.BottomLeft, ResizeGripDirection.BottomRight
        })
            handles.Children.Add(CreateHandle(direction));
        Panel.SetZIndex(handles, 100);
        root.Children.Add(handles);
        window.Content = root;
        window.SourceInitialized += OnSourceInitialized;
        window.Closed += OnClosed;
        AttachNativeHook();
    }

    /// <summary>保留当前内容并启用边缘、角落缩放；resizeStarted 仅在首次用户拉伸时调用。</summary>
    internal static CardResizeBehavior Attach(Window window, Action? resizeStarted = null, double cornerRadius = 16)
    {
        window.Dispatcher.VerifyAccess();
        if (window.GetValue(BehaviorProperty) is CardResizeBehavior existing) return existing;
        var behavior = new CardResizeBehavior(window, resizeStarted, cornerRadius);
        window.SetValue(BehaviorProperty, behavior);
        return behavior;
    }

    /// <summary>将按内容定高的卡片交给用户控制；后续内容变化不能把用户尺寸改回去。</summary>
    internal void BeginResize()
    {
        if (_hasUserResized || _window.WindowState != WindowState.Normal) return;
        _hasUserResized = true;
        double width = _window.ActualWidth;
        double height = _window.ActualHeight;
        if (_window.SizeToContent != SizeToContent.Manual)
        {
            _window.SizeToContent = SizeToContent.Manual;
            if (double.IsFinite(width) && width > 0) _window.Width = width;
            if (double.IsFinite(height) && height > 0) _window.Height = height;
        }
        _resizeStarted?.Invoke();
    }

    private static Border CreateHandle(ResizeGripDirection direction)
    {
        bool isLeft = direction is ResizeGripDirection.Left or ResizeGripDirection.TopLeft or ResizeGripDirection.BottomLeft;
        bool isRight = direction is ResizeGripDirection.Right or ResizeGripDirection.TopRight or ResizeGripDirection.BottomRight;
        bool isTop = direction is ResizeGripDirection.Top or ResizeGripDirection.TopLeft or ResizeGripDirection.TopRight;
        bool isBottom = direction is ResizeGripDirection.Bottom or ResizeGripDirection.BottomLeft or ResizeGripDirection.BottomRight;
        bool isCorner = (isLeft || isRight) && (isTop || isBottom);
        var handle = new Border
        {
            Name = "Resize" + direction,
            // 分层窗口的完全透明像素会透传鼠标；仅边带使用极低 alpha，确保可见圆角内侧可抓取。
            Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)),
            Focusable = false,
            Cursor = direction switch
            {
                ResizeGripDirection.Left or ResizeGripDirection.Right => Cursors.SizeWE,
                ResizeGripDirection.Top or ResizeGripDirection.Bottom => Cursors.SizeNS,
                ResizeGripDirection.TopLeft or ResizeGripDirection.BottomRight => Cursors.SizeNWSE,
                _ => Cursors.SizeNESW
            },
            ToolTip = "拖动调整卡片大小"
        };
        handle.HorizontalAlignment = isLeft ? HorizontalAlignment.Left : HorizontalAlignment.Stretch;
        if (isRight) handle.HorizontalAlignment = HorizontalAlignment.Right;
        handle.VerticalAlignment = isTop ? VerticalAlignment.Top : VerticalAlignment.Stretch;
        if (isBottom) handle.VerticalAlignment = VerticalAlignment.Bottom;
        if (isCorner) handle.Width = handle.Height = CornerSize;
        else if (isLeft || isRight)
        {
            handle.Width = EdgeSize;
            handle.Margin = new Thickness(0, CornerSize, 0, CornerSize);
        }
        else
        {
            handle.Height = EdgeSize;
            handle.Margin = new Thickness(CornerSize, 0, CornerSize, 0);
        }
        WindowChrome.SetResizeGripDirection(handle, direction);
        AutomationProperties.SetName(handle, "调整卡片大小 · " + direction);
        if (direction == ResizeGripDirection.BottomRight)
        {
            var glyph = new Path
            {
                Name = "CardResizeGrip", Data = Geometry.Parse("M1,11 L11,1 M6,11 L11,6"),
                Width = 12, Height = 12, StrokeThickness = 1.3, Opacity = 0.7,
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, 3, 3), IsHitTestVisible = false
            };
            glyph.SetResourceReference(Path.StrokeProperty, "MutedBrush");
            handle.Child = glyph;
        }
        return handle;
    }

    private void OnSourceInitialized(object? sender, EventArgs e) => AttachNativeHook();

    private void AttachNativeHook()
    {
        if (_source is not null) return;
        nint handle = new WindowInteropHelper(_window).Handle;
        if (handle == 0) return;
        _source = HwndSource.FromHwnd(handle);
        _source?.AddHook(WindowProcedure);
    }

    private nint WindowProcedure(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == SizingMessage) BeginResize();
        return 0;
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _window.SourceInitialized -= OnSourceInitialized;
        _window.Closed -= OnClosed;
        if (_source is { IsDisposed: false }) _source.RemoveHook(WindowProcedure);
        _source = null;
    }
}
