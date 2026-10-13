using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Tuantuan.Data;
using Tuantuan.Desktop;
using Xunit;

namespace Tuantuan.Tests;

/// <summary>离屏验证确认和通知卡片拉伸后的正文空间、按钮位置与确认边界，不创建 HWND。</summary>
[Collection("Hidden WPF draft lifecycle")]
public sealed class SpecialCardResizeTests(HiddenWpfHost host)
{
    [Fact]
    public void Confirmation_ResizeLongMessage_ExpandsScrollAreaAndKeepsActionsVisibleWithoutConfirming()
    {
        host.Run(() =>
        {
            var dialog = new CompanionDialog(null, "确认操作", CreateLongMessage(), "确认", "取消");
            try
            {
                VerifyResizeLayout(dialog, "confirmation", () => Assert.False(dialog.HasConfirmed));
            }
            finally { dialog.Close(); }
            Assert.False(dialog.HasConfirmed);
            Assert.Equal(IntPtr.Zero, new WindowInteropHelper(dialog).Handle);
        });
    }

    [Fact]
    public void Notification_ResizeLongMessage_ExpandsScrollAreaWithoutAcknowledgingOrTakingFocus()
    {
        host.Run(() =>
        {
            int acknowledgedCount = 0;
            int snoozedCount = 0;
            int openedCount = 0;
            var notification = new NotificationWindow();
            notification.ShowOccurrences([new ReminderOccurrence { Id = "resize-test", Title = CreateLongMessage() }],
                _ => acknowledgedCount++, _ => snoozedCount++, () => openedCount++);
            try
            {
                VerifyResizeLayout(notification, "notification", () =>
                {
                    Assert.Equal(0, acknowledgedCount);
                    Assert.Equal(0, snoozedCount);
                    Assert.Equal(0, openedCount);
                    Assert.False(notification.ShowActivated);
                    Assert.False(notification.ShowInTaskbar);
                });
            }
            finally { notification.Close(); }
            Assert.Equal(0, acknowledgedCount);
            Assert.Equal(0, snoozedCount);
            Assert.Equal(0, openedCount);
            Assert.Equal(IntPtr.Zero, new WindowInteropHelper(notification).Handle);
        });
    }

    private static void VerifyResizeLayout(Window window, string previewName, Action verifyNoAction)
    {
        Assert.Equal(ResizeMode.CanResize, window.ResizeMode);
        Assert.Equal(SizeToContent.Height, window.SizeToContent);
        Assert.Equal(320, window.MinWidth);
        Assert.Equal(180, window.MinHeight);
        FrameworkElement root = Assert.IsAssignableFrom<FrameworkElement>(window.Content);
        window.Content = null;
        var frame = new Border { Child = root, Resources = window.Resources, Background = Brushes.Transparent };
        try
        {
            frame.Measure(new Size(window.Width, double.PositiveInfinity));
            frame.Arrange(new Rect(0, 0, window.Width, Math.Max(window.MinHeight, frame.DesiredSize.Height)));
            frame.UpdateLayout();
            ScrollViewer messageScroll = Assert.Single(Descendants(root).OfType<ScrollViewer>());
            Assert.True(double.IsFinite(messageScroll.MaxHeight));
            Assert.InRange(messageScroll.ActualHeight, 1, messageScroll.MaxHeight);
            Assert.True(messageScroll.ScrollableHeight > 0);
            double initialScrollHeight = messageScroll.ActualHeight;
            verifyNoAction();

            CardResizeBehavior.Attach(window).BeginResize();
            Assert.Equal(SizeToContent.Manual, window.SizeToContent);
            Assert.True(double.IsPositiveInfinity(messageScroll.MaxHeight));
            ArrangeFrame(frame, window.MinWidth, window.MinHeight);
            Assert.InRange(messageScroll.ActualHeight, 1, window.MinHeight);
            double minimumScrollHeight = messageScroll.ActualHeight;
            VerifyButtonsInside(root, window.MinWidth, window.MinHeight);
            SavePreview(frame, previewName + "-minimum.png");
            verifyNoAction();

            ArrangeFrame(frame, 600, 600);
            Assert.True(messageScroll.ActualHeight > minimumScrollHeight + 100);
            Assert.True(messageScroll.ActualHeight > initialScrollHeight + 100);
            VerifyButtonsInside(root, 600, 600);
            SavePreview(frame, previewName + "-expanded.png");
            verifyNoAction();
            Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window).Handle);
        }
        finally
        {
            frame.Child = null;
            window.Content = root;
        }
    }

    private static void ArrangeFrame(FrameworkElement frame, double width, double height)
    {
        frame.Width = width;
        frame.Height = height;
        frame.Measure(new Size(width, height));
        frame.Arrange(new Rect(0, 0, width, height));
        frame.UpdateLayout();
    }

    private static void VerifyButtonsInside(FrameworkElement root, double width, double height)
    {
        Button[] buttonArray = Descendants(root).OfType<Button>().ToArray();
        Assert.NotEmpty(buttonArray);
        foreach (Button button in buttonArray)
        {
            Assert.Equal(Visibility.Visible, button.Visibility);
            Assert.True(button.ActualWidth > 0 && button.ActualHeight > 0);
            Rect bounds = button.TransformToAncestor(root).TransformBounds(new Rect(button.RenderSize));
            Assert.True(bounds.Left >= 0 && bounds.Top >= 0 && bounds.Right <= width + 0.5 && bounds.Bottom <= height + 0.5,
                $"按钮 {button.Content} 超出卡片范围：{bounds}");
        }
    }

    private static string CreateLongMessage() => string.Join("\n", Enumerable.Repeat("这是一条用于验证卡片缩放的长正文，放大后应显示更多内容，操作按钮始终保留。", 24));

    private static void SavePreview(FrameworkElement frame, string fileName)
    {
        DirectoryInfo? workspace = new(AppContext.BaseDirectory);
        while (workspace is not null && !File.Exists(Path.Combine(workspace.FullName, "Tuantuan.slnx"))) workspace = workspace.Parent;
        if (workspace is null) throw new DirectoryNotFoundException("无法定位 Tuantuan.slnx。");
        string outputDirectory = Path.Combine(workspace.FullName, "artifacts", "card-resize-previews");
        Directory.CreateDirectory(outputDirectory);
        var bitmap = new RenderTargetBitmap((int)frame.ActualWidth, (int)frame.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(frame);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using FileStream stream = File.Create(Path.Combine(outputDirectory, fileName));
        encoder.Save(stream);
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
    {
        foreach (object child in LogicalTreeHelper.GetChildren(parent))
        {
            if (child is not DependencyObject dependency) continue;
            yield return dependency;
            foreach (DependencyObject descendant in Descendants(dependency)) yield return descendant;
        }
    }
}
