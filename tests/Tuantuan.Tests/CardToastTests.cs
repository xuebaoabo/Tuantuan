using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Tuantuan.Features;
using Xunit;

namespace Tuantuan.Tests;

/// <summary>在隐藏 WPF 卡片中验证成功提示的布局、替换、计时和关闭行为。</summary>
[Collection("Hidden WPF draft lifecycle")]
public sealed class CardToastTests(HiddenWpfHost host)
{
    [Fact]
    public void ShowSuccess_PreviousStatus_UsesTopOverlayWithoutReservingBodySpace()
    {
        host.Run(() =>
        {
            var card = new CardWindow("测试", "", "#FFFFFF");
            try
            {
                var body = Property<Grid>(card, "Body");
                var status = Property<TextBlock>(card, "StatusText");
                var toast = Field<Border>(card, "_successToast");
                Thickness idleMargin = body.Margin;
                LayoutCard(card);
                Size idleBodySize = body.RenderSize;
                Assert.Equal(Visibility.Collapsed, toast.Visibility);

                SetStatus(card, "正在测试连接……");
                Assert.True(body.Margin.Bottom > idleMargin.Bottom);
                ShowSuccess(card, "连接成功");
                LayoutCard(card);

                Assert.Equal("连接成功", Field<TextBlock>(card, "_successText").Text);
                Assert.Equal(Visibility.Visible, toast.Visibility);
                Assert.Equal(Visibility.Collapsed, status.Visibility);
                Assert.True(string.IsNullOrEmpty(status.Text));
                Assert.Equal(idleMargin, body.Margin);
                Assert.Equal(idleBodySize, body.RenderSize);
                Assert.False(toast.IsHitTestVisible);
                Assert.False(toast.Focusable);
                var overlay = Assert.IsAssignableFrom<FrameworkElement>(VisualTreeHelper.GetParent(toast));
                Assert.Equal(2, Grid.GetRow(overlay));
                var resizeRoot = Assert.IsType<Grid>(card.Content);
                Assert.Equal("ResizableCardRoot", resizeRoot.Name);
                var contentShell = Assert.IsType<Grid>(resizeRoot.Children[0]);
                Assert.Same(contentShell, VisualTreeHelper.GetParent(overlay));
                Assert.Same(resizeRoot, VisualTreeHelper.GetParent(contentShell));
                Assert.False(body.IsAncestorOf(toast));
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(card).Handle);
                Assert.False(card.IsVisible);
            }
            finally { card.Close(); }
        });
    }

    [Fact]
    public void ShowSuccess_RepeatedOperations_ReusesOneToastAndReplacesText()
    {
        host.Run(() =>
        {
            var card = new CardWindow("测试", "", "#FFFFFF");
            try
            {
                var toast = Field<Border>(card, "_successToast");
                var overlay = Assert.IsAssignableFrom<Panel>(VisualTreeHelper.GetParent(toast));
                int originalChildren = overlay.Children.Count;
                ShowSuccess(card, "设置已保存");
                LayoutCard(card);
                double shortWidth = toast.ActualWidth;
                double shortHeight = toast.ActualHeight;
                Assert.InRange(shortWidth, 1, overlay.ActualWidth / 2);

                ShowSuccess(card, "连接成功，已收到模型回复，点击保存以应用当前配置，之后即可开始聊天。");
                LayoutCard(card);
                Assert.True(toast.ActualWidth > shortWidth, $"短提示宽度 {shortWidth}，长提示宽度 {toast.ActualWidth}，上限 {toast.MaxWidth}。");
                Assert.True(toast.ActualHeight > shortHeight);
                foreach (double width in new[] { 520d, 320d, 340d })
                {
                    card.Width = width;
                    LayoutCard(card);
                    double left = Canvas.GetLeft(toast);
                    double right = left + toast.ActualWidth;
                    Assert.InRange(left, 0, overlay.ActualWidth);
                    Assert.InRange(right, 0, overlay.ActualWidth);
                    Assert.InRange(Math.Abs(left - (overlay.ActualWidth - right)), 0, 1);
                }

                ShowSuccess(card, "设置已保存");
                LayoutCard(card);
                Assert.Equal(shortWidth, toast.ActualWidth, 1);
                Assert.Equal(shortHeight, toast.ActualHeight, 1);
                Assert.InRange(Math.Abs(Canvas.GetLeft(toast) - (overlay.ActualWidth - toast.ActualWidth) / 2), 0, 1);

                Assert.Same(toast, Field<Border>(card, "_successToast"));
                Assert.Equal(originalChildren, overlay.Children.Count);
                Assert.Single(overlay.Children.OfType<Border>(), child => ReferenceEquals(child, toast));
                Assert.Equal("设置已保存", Field<TextBlock>(card, "_successText").Text);
                Assert.Equal(Visibility.Visible, toast.Visibility);
                Assert.True(Field<DispatcherTimer>(card, "_successTimer").IsEnabled);
            }
            finally { card.Close(); }
        });
    }

    [Theory]
    [InlineData("连接失败，请检查设置。", true)]
    [InlineData("配置已修改，尚未保存。", false)]
    [InlineData("正在测试连接……", false)]
    public void SetStatus_ImportantStateAfterSuccess_CancelsToastAndKeepsState(string message, bool isError)
    {
        host.Run(() =>
        {
            var card = new CardWindow("测试", "", "#FFFFFF");
            try
            {
                Thickness idleMargin = Property<Grid>(card, "Body").Margin;
                ShowSuccess(card, "设置已保存");
                SetStatus(card, message, isError);

                var status = Property<TextBlock>(card, "StatusText");
                Assert.Equal(message, status.Text);
                Assert.Equal(Visibility.Visible, status.Visibility);
                Assert.Equal(Visibility.Collapsed, Field<Border>(card, "_successToast").Visibility);
                Assert.False(Field<DispatcherTimer>(card, "_successTimer").IsEnabled);
                Assert.True(Property<Grid>(card, "Body").Margin.Bottom > idleMargin.Bottom);
            }
            finally { card.Close(); }
        });
    }

    [Theory]
    [InlineData("配置已修改，尚未保存。", false)]
    [InlineData("保存失败，请重试。", true)]
    public void ShowSuccess_CopyPreservesStatus_KeepsImportantStateAndBodyLayout(string message, bool isError)
    {
        host.Run(() =>
        {
            var card = new CardWindow("测试", "", "#FFFFFF");
            try
            {
                SetStatus(card, message, isError);
                var body = Property<Grid>(card, "Body");
                var status = Property<TextBlock>(card, "StatusText");
                Thickness statusMargin = body.Margin;
                Brush statusBrush = status.Foreground;
                LayoutCard(card);
                Size statusBodySize = body.RenderSize;

                ShowSuccess(card, "已复制", clearStatus: false);
                LayoutCard(card);

                Assert.Equal(message, status.Text);
                Assert.Equal(Visibility.Visible, status.Visibility);
                Assert.Same(statusBrush, status.Foreground);
                Assert.Equal(statusMargin, body.Margin);
                Assert.Equal(statusBodySize, body.RenderSize);
                Assert.Equal("已复制", Field<TextBlock>(card, "_successText").Text);
                Assert.Equal(Visibility.Visible, Field<Border>(card, "_successToast").Visibility);

                SetStatus(card, "正在保存……");
                Assert.Equal("正在保存……", status.Text);
                Assert.Equal(Visibility.Collapsed, Field<Border>(card, "_successToast").Visibility);
                Assert.False(Field<DispatcherTimer>(card, "_successTimer").IsEnabled);
            }
            finally { card.Close(); }
        });
    }

    [Fact]
    public void ShowSuccess_EditorHasLogicalFocus_PreservesFocus()
    {
        host.Run(() =>
        {
            var card = new CardWindow("测试", "", "#FFFFFF");
            try
            {
                var editor = new TextBox { Text = "正在编辑" };
                Property<Grid>(card, "Body").Children.Add(editor);
                FocusManager.SetFocusedElement(card, editor);
                IInputElement? keyboardFocus = Keyboard.FocusedElement;
                Assert.Same(editor, FocusManager.GetFocusedElement(card));

                ShowSuccess(card, "设置已保存");

                Assert.Same(editor, FocusManager.GetFocusedElement(card));
                Assert.Same(keyboardFocus, Keyboard.FocusedElement);
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(card).Handle);
            }
            finally { card.Close(); }
        });
    }

    [Fact]
    public async Task ShowSuccess_ReplacedThenElapsed_RestartsExpiryAndClosedCardStaysInactive()
    {
        CardWindow? activeCard = null;
        CardWindow? closedCard = null;
        Thickness idleMargin = default;
        string? closedText = null;
        try
        {
            host.Run(() =>
            {
                activeCard = new CardWindow("测试", "", "#FFFFFF");
                closedCard = new CardWindow("测试", "", "#FFFFFF");
                idleMargin = Property<Grid>(activeCard, "Body").Margin;
                ShowSuccess(activeCard, "第一次保存成功");
                Assert.Equal(TimeSpan.FromMilliseconds(2500), Field<DispatcherTimer>(activeCard, "_successTimer").Interval);

                ShowSuccess(closedCard, "关闭前保存成功");
                closedCard.Close();
                closedText = Field<TextBlock>(closedCard, "_successText").Text;
                AssertClosedToast(closedCard);
            });

            // 只在此用真实计时验证：越过旧期限仍显示新消息，随后自动消失。
            await Task.Delay(1000);
            host.Run(() => ShowSuccess(activeCard!, "第二次保存成功"));
            await Task.Delay(1750);
            host.Run(() =>
            {
                Assert.Equal(Visibility.Visible, Field<Border>(activeCard!, "_successToast").Visibility);
                Assert.Equal("第二次保存成功", Field<TextBlock>(activeCard!, "_successText").Text);
            });
            await Task.Delay(1000);
            host.Run(() =>
            {
                Assert.Equal(Visibility.Collapsed, Field<Border>(activeCard!, "_successToast").Visibility);
                Assert.False(Field<DispatcherTimer>(activeCard!, "_successTimer").IsEnabled);
                Assert.Equal(idleMargin, Property<Grid>(activeCard!, "Body").Margin);
                AssertClosedToast(closedCard!);
                Assert.Equal(closedText, Field<TextBlock>(closedCard!, "_successText").Text);
            });
        }
        finally
        {
            host.Run(() =>
            {
                activeCard?.Close();
                closedCard?.Close();
            });
        }
    }

    private static void AssertClosedToast(CardWindow card)
    {
        Assert.Equal(Visibility.Collapsed, Field<Border>(card, "_successToast").Visibility);
        Assert.False(Field<DispatcherTimer>(card, "_successTimer").IsEnabled);
        Assert.False(Field<Border>(card, "_successToast").HasAnimatedProperties);
        Assert.False(Field<TranslateTransform>(card, "_successOffset").HasAnimatedProperties);
        Assert.Equal(IntPtr.Zero, new WindowInteropHelper(card).Handle);
    }

    private static void LayoutCard(CardWindow card)
    {
        var shell = (FrameworkElement)card.Content;
        // 与离屏截图相同，脱离未显示的 Window 测量，避免隐藏父窗口跳过后续内容重排。
        card.Content = null;
        var frame = new Border
        {
            Width = card.Width, Height = card.Height, Child = shell, Resources = card.Resources,
            UseLayoutRounding = card.UseLayoutRounding, SnapsToDevicePixels = card.SnapsToDevicePixels
        };
        frame.SetValue(System.Windows.Documents.TextElement.FontFamilyProperty, card.FontFamily);
        frame.SetValue(System.Windows.Documents.TextElement.FontSizeProperty, card.FontSize);
        try
        {
            var size = new Size(card.Width, card.Height);
            frame.Measure(size);
            frame.Arrange(new Rect(size));
            frame.UpdateLayout();
        }
        finally
        {
            frame.Child = null;
            card.Content = shell;
        }
    }

    private static void ShowSuccess(CardWindow card, string text, bool clearStatus = true) =>
        typeof(CardWindow).GetMethod("ShowSuccess", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(card, [text, clearStatus]);

    private static void SetStatus(CardWindow card, string text, bool isError = false) =>
        typeof(CardWindow).GetMethod("SetStatus", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(card, [text, isError]);

    private static T Field<T>(CardWindow card, string name) =>
        (T)typeof(CardWindow).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(card)!;

    private static T Property<T>(CardWindow card, string name) =>
        (T)typeof(CardWindow).GetProperty(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(card)!;
}
