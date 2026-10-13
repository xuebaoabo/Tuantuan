using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;
using System.Windows.Shapes;
using Tuantuan.AI;
using Tuantuan.Data;
using Tuantuan.Desktop;
using Tuantuan.Features;
using Xunit;
using Path = System.IO.Path;

namespace Tuantuan.Tests;

/// <summary>离屏验证卡片八方向缩放入口和内容窗口接入，不创建 HWND 或模拟桌面拖动。</summary>
[Collection("Hidden WPF draft lifecycle")]
public sealed class CardResizeBehaviorTests(HiddenWpfHost host)
{
    private static readonly ResizeGripDirection[] DirectionArray =
    [
        ResizeGripDirection.Top, ResizeGripDirection.Bottom, ResizeGripDirection.Left, ResizeGripDirection.Right,
        ResizeGripDirection.TopLeft, ResizeGripDirection.TopRight, ResizeGripDirection.BottomLeft, ResizeGripDirection.BottomRight
    ];

    #region 共享缩放入口

    /// <summary>八个命中区域覆盖边角且角优先，中央内容仍接收命中，右下角提供可见缩放提示。</summary>
    [Theory]
    [InlineData(320, 300)]
    [InlineData(780, 650)]
    public void Attach_OffscreenLayout_ProvidesEightResizeDirectionsWithoutCoveringInterior(double width, double height)
    {
        host.Run(() =>
        {
            var originalContent = new Border
            {
                Background = Brushes.White, Padding = new Thickness(24),
                Child = new TextBox { Text = "离屏样例 · 中央内容仍可编辑" }
            };
            var window = new Window
            {
                Width = width, Height = height, WindowStyle = WindowStyle.None,
                AllowsTransparency = true, Background = Brushes.Transparent,
                ResizeMode = ResizeMode.NoResize, Content = originalContent
            };
            window.Resources.MergedDictionaries.Add(new ResourceDictionary
            {
                Source = new Uri("/Tuantuan;component/Resources/Styles.xaml", UriKind.Relative)
            });
            try
            {
                CardResizeBehavior.Attach(window);
                Assert.Equal(ResizeMode.CanResize, window.ResizeMode);
                Assert.Equal(new Thickness(8), Assert.IsType<WindowChrome>(WindowChrome.GetWindowChrome(window)).ResizeBorderThickness);
                Grid root = Assert.IsType<Grid>(window.Content);
                Assert.Equal("ResizableCardRoot", root.Name);
                Assert.Contains(originalContent, root.Children.Cast<UIElement>());
                Border[] gripArray = ReadGrips(root);
                window.Content = null;
                root.Resources = window.Resources;
                try
                {
                    root.Measure(new Size(width, height));
                    root.Arrange(new Rect(0, 0, width, height));
                    root.UpdateLayout();
                    var interior = new Rect(20, 20, width - 40, height - 40);
                    foreach (Border grip in gripArray)
                    {
                        ResizeGripDirection direction = WindowChrome.GetResizeGripDirection(grip);
                        Assert.Equal("Resize" + direction, grip.Name);
                        Assert.True(grip.IsHitTestVisible);
                        Assert.Equal((byte)1, Assert.IsType<SolidColorBrush>(grip.Background).Color.A);
                        Rect bounds = grip.TransformToAncestor(root).TransformBounds(new Rect(grip.RenderSize));
                        Assert.True(bounds.Width > 0 && bounds.Height > 0);
                        Assert.True(bounds.Left >= 0 && bounds.Top >= 0 && bounds.Right <= width && bounds.Bottom <= height);
                        Rect overlap = Rect.Intersect(bounds, interior);
                        Assert.True(overlap.IsEmpty || overlap.Width <= 0.5 || overlap.Height <= 0.5, "缩放区域不能覆盖中央内容。");
                        if (direction is ResizeGripDirection.Left or ResizeGripDirection.Right) Assert.Equal(8, grip.ActualWidth);
                        else if (direction is ResizeGripDirection.Top or ResizeGripDirection.Bottom) Assert.Equal(8, grip.ActualHeight);
                        else
                        {
                            Assert.Equal(20, grip.ActualWidth);
                            Assert.Equal(20, grip.ActualHeight);
                        }
                    }
                    foreach ((ResizeGripDirection direction, Point point) in new[]
                    {
                        (ResizeGripDirection.TopLeft, new Point(3, 3)),
                        (ResizeGripDirection.TopRight, new Point(width - 3, 3)),
                        (ResizeGripDirection.BottomLeft, new Point(3, height - 3)),
                        (ResizeGripDirection.BottomRight, new Point(width - 3, height - 3)),
                        (ResizeGripDirection.Top, new Point(width / 2, 3)),
                        (ResizeGripDirection.Bottom, new Point(width / 2, height - 3)),
                        (ResizeGripDirection.Left, new Point(3, height / 2)),
                        (ResizeGripDirection.Right, new Point(width - 3, height / 2))
                    })
                    {
                        DependencyObject hit = Assert.IsAssignableFrom<DependencyObject>(VisualTreeHelper.HitTest(root, point)?.VisualHit);
                        Assert.Equal(direction, WindowChrome.GetResizeGripDirection(Assert.IsType<Border>(FindGripAncestor(hit))));
                    }
                    DependencyObject centralHit = Assert.IsAssignableFrom<DependencyObject>(VisualTreeHelper.HitTest(root, new Point(width / 2, height / 2))?.VisualHit);
                    Assert.Null(FindGripAncestor(centralHit));
                    Border bottomRight = Assert.Single(gripArray, grip => WindowChrome.GetResizeGripDirection(grip) == ResizeGripDirection.BottomRight);
                    Shape cue = Assert.Single(Descendants(bottomRight).OfType<Shape>());
                    Assert.Equal(Visibility.Visible, cue.Visibility);
                    Assert.True(cue.ActualWidth > 0 && cue.ActualHeight > 0 && cue.Opacity > 0);
                    Assert.NotNull(cue.Stroke);
                    Assert.True(cue.StrokeThickness > 0);
                }
                finally { window.Content = root; }
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window).Handle);
                Assert.False(window.IsVisible);
            }
            finally { window.Close(); }
        });
    }

    /// <summary>首次调整把自动高度切为手动并释放初始布局限制，后续调整保留用户尺寸且不重复回调。</summary>
    [Fact]
    public void BeginResize_SizeToContentHeight_SwitchesToManualOnlyOnceAndKeepsUserSize()
    {
        host.Run(() =>
        {
            var window = new Window
            {
                Width = 420, Height = 260, MinWidth = 320, MinHeight = 180,
                SizeToContent = SizeToContent.Height, Content = new TextBlock { Text = "离屏自动高度样例" }
            };
            int resizeStartedCount = 0;
            try
            {
                CardResizeBehavior behavior = CardResizeBehavior.Attach(window, () => resizeStartedCount++);
                Assert.Equal(SizeToContent.Height, window.SizeToContent);

                behavior.BeginResize();

                Assert.Equal(SizeToContent.Manual, window.SizeToContent);
                Assert.Equal(1, resizeStartedCount);
                Assert.Equal(420, window.Width);
                Assert.Equal(260, window.Height);
                window.Width = 610;
                window.Height = 380;
                behavior.BeginResize();
                Assert.Equal(1, resizeStartedCount);
                Assert.Equal(SizeToContent.Manual, window.SizeToContent);
                Assert.Equal(610, window.Width);
                Assert.Equal(380, window.Height);
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window).Handle);
                Assert.False(window.IsVisible);
            }
            finally { window.Close(); }
        });
    }

    #endregion

    #region 内容窗口接入

    /// <summary>九种内容卡片与提醒提示、确认窗口均启用八方向缩放，最大尺寸不再固定。</summary>
    [Fact]
    public void ContentWindows_Constructed_EnableResizeWithoutFixedMaximums()
    {
        string directory = Directory.CreateTempSubdirectory("Tuantuan.CardResize.Tests-").FullName;
        try
        {
            host.Run(() =>
            {
                var store = new DataStore(directory);
                store.Initialize();
                using var client = new AiClient();
                using var speech = new SpeechService(
                    (_, _, _) => throw new InvalidOperationException("缩放测试不得合成语音。"),
                    () => throw new InvalidOperationException("缩放测试不得播放语音。"));
                var windowList = new List<Window>();
                try
                {
                    windowList.Add(new NotesWindow(store));
                    windowList.Add(new TodosWindow(store, _ => { }));
                    windowList.Add(new RemindersWindow(store));
                    windowList.Add(new ChatWindow(store, client, () => { }, speech));
                    windowList.Add(new TranslationWindow(store, client, () => { }, speech));
                    windowList.Add(new SettingsWindow(store, () => new AppSettings(), _ => { },
                        _ => Task.FromResult(SoundService.PlaybackCompletedMessage), _ => { }, ["idle"], _ => { },
                        ["heart"], _ => { }, client, speech, () => []));
                    windowList.Add(new AiSettingsWindow(store, client));
                    windowList.Add(new SpeechSettingsWindow(store, () => []));
                    windowList.Add(new AiActionWindow(new AiActionProposal
                    {
                        Kind = AiActionKind.Note, Title = "离屏缩放候选", Body = "仅用于验证共享窗口接入。"
                    }, _ => throw new InvalidOperationException("缩放测试不得确认创建。"), _ => { }));
                    windowList.Add(new NotificationWindow());
                    windowList.Add(new CompanionDialog(null, "离屏确认", "调整卡片大小不会触发确认。", "确定", "取消"));
                    Assert.Equal(9, windowList.OfType<CardWindow>().Count());
                    Assert.Equal(11, windowList.Count);
                    foreach (Window window in windowList)
                    {
                        Assert.Equal(ResizeMode.CanResize, window.ResizeMode);
                        Assert.True(double.IsPositiveInfinity(window.MaxWidth));
                        Assert.True(double.IsPositiveInfinity(window.MaxHeight));
                        Assert.True(window.MinWidth >= 320 && window.MinHeight >= 180);
                        Grid root = Assert.IsType<Grid>(window.Content);
                        Assert.Equal("ResizableCardRoot", root.Name);
                        ReadGrips(root);
                        Assert.Equal(new Thickness(8), Assert.IsType<WindowChrome>(WindowChrome.GetWindowChrome(window)).ResizeBorderThickness);
                        Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window).Handle);
                        Assert.False(window.IsVisible);
                    }
                }
                finally { foreach (Window window in windowList) window.Close(); }
            });
        }
        finally
        {
            string tempRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath())) + Path.DirectorySeparatorChar;
            Assert.StartsWith(tempRoot, Path.GetFullPath(directory));
            Assert.StartsWith("Tuantuan.CardResize.Tests-", Path.GetFileName(directory));
            Directory.Delete(directory, true);
        }
    }

    #endregion

    /// <summary>列表紧凑时释放角色留白，放大后恢复装饰，再缩小时释放；进入编辑后放大也不显示装饰。</summary>
    [Fact]
    public void NotesCard_CompactExpandedAndEditing_UpdatesDecorationAndReleasesListSpace()
    {
        string directory = Directory.CreateTempSubdirectory("Tuantuan.CardDecoration.Tests-").FullName;
        try
        {
            host.Run(() =>
            {
                var store = new DataStore(directory);
                store.Initialize();
                for (int index = 0; index < 8; index++)
                    store.SaveNote(new Note { Title = $"离屏样例 · 备忘 {index + 1}", Body = "验证紧凑列表可以使用被释放的底部空间。" });
                var window = new NotesWindow(store);
                Grid root = Assert.IsType<Grid>(window.Content);
                Image decoration = Assert.Single(Descendants(root).OfType<Image>(), image => image.Name == "CardPetDecoration");
                Grid body = (Grid)typeof(CardWindow).GetProperty("Body", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(window)!;
                FrameworkElement contentPanel = Assert.IsAssignableFrom<FrameworkElement>(body.Parent);
                ScrollViewer listViewport = Assert.Single(Descendants(root).OfType<ScrollViewer>());
                window.Content = null;
                var frame = new Border { Child = root, Resources = window.Resources };
                try
                {
                    void Layout(double width, double height)
                    {
                        frame.Width = width;
                        frame.Height = height;
                        frame.Measure(new Size(width, height));
                        frame.Arrange(new Rect(0, 0, width, height));
                        frame.UpdateLayout();
                    }

                    Layout(window.MinWidth, 340);

                    Assert.Equal(Visibility.Collapsed, decoration.Visibility);
                    Assert.Equal(11, body.Margin.Bottom);
                    Assert.True(body.ActualHeight >= contentPanel.ActualHeight - 23,
                        "紧凑列表应释放角色预留空间，正文仅保留正常内边距。");
                    Assert.True(listViewport.ViewportHeight > 100, "紧凑列表不能继续被 91 DIP 角色留白挤压。");
                    double compactListHeight = listViewport.ViewportHeight;

                    Layout(720, 820);

                    Assert.Equal(Visibility.Visible, decoration.Visibility);
                    Assert.NotNull(decoration.Source);
                    Assert.Equal(91, body.Margin.Bottom);
                    Assert.True(listViewport.ViewportHeight > compactListHeight);
                    Rect bodyBounds = body.TransformToAncestor(contentPanel).TransformBounds(new Rect(body.RenderSize));
                    Rect decorationBounds = decoration.TransformToAncestor(contentPanel).TransformBounds(new Rect(decoration.RenderSize));
                    Assert.False(bodyBounds.IntersectsWith(decorationBounds));

                    Layout(window.MinWidth, 340);

                    Assert.Equal(Visibility.Collapsed, decoration.Visibility);
                    Assert.Equal(11, body.Margin.Bottom);
                    Assert.True(body.ActualHeight >= contentPanel.ActualHeight - 23);
                    Assert.InRange(listViewport.ViewportHeight - compactListHeight, -0.5, 0.5);
                    Button createNote = Assert.Single(Descendants(root).OfType<Button>(), button => Equals(button.Content, "＋ 新建"));
                    createNote.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

                    Layout(720, 820);

                    Assert.Equal(Visibility.Collapsed, decoration.Visibility);
                    Assert.Equal(11, body.Margin.Bottom);
                    Assert.True(body.ActualHeight >= contentPanel.ActualHeight - 23);
                    Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window).Handle);
                    Assert.False(window.IsVisible);
                }
                finally
                {
                    frame.Child = null;
                    window.Content = root;
                    window.Close();
                }
            });
        }
        finally
        {
            string tempRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath())) + Path.DirectorySeparatorChar;
            Assert.StartsWith(tempRoot, Path.GetFullPath(directory));
            Assert.StartsWith("Tuantuan.CardDecoration.Tests-", Path.GetFileName(directory));
            Directory.Delete(directory, true);
        }
    }

    private static Border[] ReadGrips(DependencyObject root)
    {
        Border[] gripArray = Descendants(root).OfType<Border>()
            .Where(border => WindowChrome.GetResizeGripDirection(border) != ResizeGripDirection.None).ToArray();
        Assert.Equal(DirectionArray.OrderBy(direction => direction), gripArray.Select(WindowChrome.GetResizeGripDirection).OrderBy(direction => direction));
        return gripArray;
    }

    private static Border? FindGripAncestor(DependencyObject element)
    {
        for (DependencyObject? current = element; current is not null; current = VisualTreeHelper.GetParent(current))
            if (current is Border border && WindowChrome.GetResizeGripDirection(border) != ResizeGripDirection.None) return border;
        return null;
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
