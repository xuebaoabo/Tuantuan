using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Tuantuan.Files;
using Xunit;

namespace Tuantuan.Tests;

/// <summary>验证全局文字样式不会遮盖文件按钮的前景色；控件仅离屏渲染。</summary>
[Collection("Hidden WPF draft lifecycle")]
public sealed class FileButtonStyleTests(HiddenWpfHost host)
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PrimaryButton_WithApplicationTextStyle_KeepsReadableTextAcrossEnabledStates(bool hasTextBlockContent)
    {
        host.Run(() =>
        {
            var applicationStyles = new ResourceDictionary
            {
                Source = new Uri("/Tuantuan;component/Resources/Styles.xaml", UriKind.Relative)
            };
            Application.Current.Resources.MergedDictionaries.Add(applicationStyles);
            try
            {
                var surface = new StackPanel { Background = Brushes.White };
                surface.Resources.MergedDictionaries.Add(new ResourceDictionary
                {
                    Source = new Uri("/Tuantuan;component/Files/Shared/Styles/FileVisuals.xaml", UriKind.Relative)
                });
                Button button = FileUi.Button("收纳新文件", () => { }, primary: true);
                if (hasTextBlockContent)
                    button.Content = new StackPanel { Children = { new TextBlock { Text = "收纳新文件" } } };
                surface.Children.Add(button);
                RenderSurface(surface);

                TextBlock label = Assert.Single(VisualDescendants(button).OfType<TextBlock>(), text => text.Text == "收纳新文件");
                Color foreground = Assert.IsType<SolidColorBrush>(label.Foreground).Color;
                Border buttonSurface = Assert.IsType<Border>(button.Template.FindName("Surface", button));
                Color background = Assert.IsType<SolidColorBrush>(buttonSurface.Background).Color;
                Assert.Equal(Colors.White, foreground);
                Assert.True(background.R > 150 && background.R > background.G && background.G > background.B,
                    "主按钮应呈暖橙色，不能恢复为近黑色。");
                Assert.True(CalculateContrast(foreground, background) >= 4.5, "主按钮文字应保持足够对比度。");

                button.IsEnabled = false;
                RenderSurface(surface);
                Color disabledForeground = Assert.IsType<SolidColorBrush>(label.Foreground).Color;
                Color disabledBackground = Assert.IsType<SolidColorBrush>(buttonSurface.Background).Color;
                Assert.NotEqual(foreground, disabledForeground);
                Assert.True(disabledBackground.R > background.R, "禁用按钮使用浅色底区分状态。");
                Assert.Equal(1d, buttonSurface.Opacity);
                Assert.True(CalculateContrast(disabledForeground, disabledBackground) >= 3,
                    "禁用状态不能仅把整个按钮淡出到难以阅读。");
            }
            finally { Application.Current.Resources.MergedDictionaries.Remove(applicationStyles); }
        });
    }

    private static void RenderSurface(FrameworkElement surface)
    {
        surface.Measure(new Size(240, 80));
        surface.Arrange(new Rect(0, 0, 240, 80));
        surface.UpdateLayout();
        Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.DataBind, new Action(() => { }));
        var bitmap = new RenderTargetBitmap(240, 80, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(surface);
    }

    private static IEnumerable<DependencyObject> VisualDescendants(DependencyObject parent)
    {
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(parent, index);
            yield return child;
            foreach (DependencyObject descendant in VisualDescendants(child)) yield return descendant;
        }
    }

    private static double CalculateContrast(Color foreground, Color background)
    {
        double foregroundLuminance = CalculateLuminance(foreground);
        double backgroundLuminance = CalculateLuminance(background);
        return (Math.Max(foregroundLuminance, backgroundLuminance) + 0.05)
            / (Math.Min(foregroundLuminance, backgroundLuminance) + 0.05);
    }

    private static double CalculateLuminance(Color color)
    {
        static double Linearize(byte channel)
        {
            double value = channel / 255d;
            return value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Linearize(color.R) + 0.7152 * Linearize(color.G) + 0.0722 * Linearize(color.B);
    }
}
