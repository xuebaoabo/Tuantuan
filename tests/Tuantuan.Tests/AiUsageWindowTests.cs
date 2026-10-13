using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Tuantuan.Desktop;
using Tuantuan.Pet;
using Xunit;

namespace Tuantuan.Tests;

/// <summary>用量卡片的屏幕边缘避让和主题离屏布局，不建立窗口句柄或请求真实账户。</summary>
[Collection("Hidden WPF draft lifecycle")]
public sealed class AiUsageWindowTests(HiddenWpfHost host)
{
    [Theory]
    [InlineData(400, 300, 800, 600, 550, 312)]
    [InlineData(660, 300, 800, 600, 462, 312)]
    [InlineData(80, 300, 300, 600, 56, 162)]
    [InlineData(80, 0, 300, 600, 56, 150)]
    [InlineData(0, 0, 800, 600, 150, 12)]
    public void CalculatePlacement_ScreenEdges_UsesAvailableSideWithoutCoveringPet(
        int petX, int petY, int workWidth, int workHeight, int expectedX, int expectedY)
    {
        var pet = new DesktopInterop.PixelRect(petX, petY, petX + 140, petY + 140);
        var work = new DesktopInterop.PixelRect(0, 0, workWidth, workHeight);
        (int X, int Y)? position = AiUsageWindow.CalculatePlacement(pet, new Size(188, 128), work, 10, 10);
        Assert.Equal((expectedX, expectedY), position);
        var cardBounds = new Rect(position!.Value.X, position.Value.Y, 188, 128);
        Assert.True(new Rect(0, 0, workWidth, workHeight).Contains(cardBounds));
        Assert.False(new Rect(petX, petY, 140, 140).IntersectsWith(cardBounds));
    }

    [Fact]
    public void CalculatePlacement_NegativeMonitorAtHigherDpi_KeepsPixelCoordinates()
    {
        var pet = new DesktopInterop.PixelRect(-260, 800, -50, 1010);
        var work = new DesktopInterop.PixelRect(-1920, 0, 0, 1080);
        Assert.Equal((-557, 818), AiUsageWindow.CalculatePlacement(pet, new Size(282, 192), work, 15, 15));
    }

    [Fact]
    public void CalculatePlacement_NoSpace_ReturnsNullInsteadOfCoveringPet()
    {
        var pet = new DesktopInterop.PixelRect(80, 60, 220, 200);
        Assert.Null(AiUsageWindow.CalculatePlacement(pet, new Size(188, 128), new DesktopInterop.PixelRect(0, 0, 300, 260), 10, 10));
        Assert.Null(AiUsageWindow.CalculatePlacement(pet, new Size(188, 128), new DesktopInterop.PixelRect(0, 0, 120, 600), 10, 10));
    }

    [Fact]
    public void ApplySettings_HiddenPetAndClosedCard_NeverShowsWindowAndPreservesPetBounds()
    {
        host.Run(() =>
        {
            var settings = new AppSettings { HasAnimation = false, IsTopmost = true };
            var pet = new PetWindow(settings, () => { }, (_, _) => { }, new ContextMenu());
            var card = new AiUsageWindow(pet, () => { }, () => { });
            try
            {
                card.ApplySettings(settings);
                card.SetSuppressed(true);
                card.SetSuppressed(false);
                Assert.False(card.ShowActivated);
                Assert.False(card.Focusable);
                Assert.False(card.ShowInTaskbar);
                Assert.True(card.Topmost);
                pet.Topmost = false;
                Assert.False(card.Topmost);
                Assert.Equal(140, pet.Width);
                Assert.Equal(140, pet.Height);
                Assert.All(new Window[] { pet, card }, window =>
                {
                    Assert.False(window.IsVisible);
                    Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window).Handle);
                });
                card.Close();
                pet.Topmost = true;
                pet.Width = 180;
                card.SetSuppressed(false);
                card.ApplySettings(settings);
                card.UpdateUsage("迟到结果", "1", "迟到结果", "关闭后不会重新打开");
                Assert.False(card.IsVisible);
            }
            finally { card.Close(); pet.Close(); }
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void HeaderActions_WithOrWithoutPersistenceCallbacks_SwitchWholeShellAndRoundTrip(bool persist)
    {
        host.Run(() =>
        {
            var settings = new AppSettings { HasAnimation = false };
            var pet = new PetWindow(settings, () => { }, (_, _) => { }, new ContextMenu());
            int collapseCount = 0;
            int refreshCount = 0;
            int settingsCount = 0;
            var selectedModeList = new List<AiUsageDisplayMode>();
            var card = new AiUsageWindow(pet, () => refreshCount++, () => settingsCount++,
                persist ? () => collapseCount++ : null, persist ? selectedModeList.Add : null);
            try
            {
                card.UpdateUsage("¥0.1234", "12,345", "¥9.8766", "本次启动的账户扣减与余额。");
                Border details = Assert.IsType<Border>(card.Content);
                Assert.Equal("AiUsageDetails", details.Name);
                Assert.Equal(new Size(188, 128), new Size(card.Width, card.Height));
                FindButton(card, "切换为流量悬浮窗").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if (persist)
                {
                    Assert.Same(details, card.Content);
                    Assert.Equal(new Size(188, 128), new Size(card.Width, card.Height));
                    card.ApplySettings(settings with { AiUsageDisplayMode = Assert.Single(selectedModeList) });
                }
                Border traffic = Assert.IsType<Border>(card.Content);
                Assert.Equal("AiUsageTraffic", traffic.Name);
                Assert.NotSame(details, traffic);
                Assert.Equal(new Size(234, 66), new Size(card.Width, card.Height));
                Assert.Contains(Descendants(traffic).OfType<TextBlock>(), text => text.Text == "¥0.1234");
                ContextMenu menu = Assert.IsType<ContextMenu>(traffic.ContextMenu);
                Assert.Equal(new[] { "普通卡片", "流量悬浮窗", "刷新账户余额", "AI 设置", "收起 AI 消耗" },
                    menu.Items.OfType<MenuItem>().Select(entry => entry.Header));
                Assert.Single(menu.Items.OfType<MenuItem>(), entry => Equals(entry.Header, "刷新账户余额"))
                    .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                Assert.Single(menu.Items.OfType<MenuItem>(), entry => Equals(entry.Header, "AI 设置"))
                    .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                Assert.Equal(1, refreshCount);
                Assert.Equal(1, settingsCount);
                FindButton(card, "切换为普通卡片").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if (persist)
                {
                    Assert.Same(traffic, card.Content);
                    card.ApplySettings(settings with { AiUsageDisplayMode = selectedModeList.Last() });
                }
                Assert.Same(details, card.Content);
                Assert.Equal(new Size(188, 128), new Size(card.Width, card.Height));
                Assert.Contains(Descendants(details).OfType<TextBlock>(), text => text.Text == "¥0.1234");
                FindButton(card, "收起 AI 消耗").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                card.SetSuppressed(true);
                card.SetSuppressed(false);
                if (persist)
                {
                    Assert.Equal(1, collapseCount);
                    Assert.Equal(new[] { AiUsageDisplayMode.Flow, AiUsageDisplayMode.Details }, selectedModeList);
                }
                card.ApplySettings(settings with { IsAiUsageVisible = true, AiUsageDisplayMode = AiUsageDisplayMode.Flow });
                Assert.Same(traffic, card.Content);
                card.ApplySettings(settings with { IsAiUsageVisible = false, AiUsageDisplayMode = (AiUsageDisplayMode)99 });
                Assert.Same(details, card.Content);
                Assert.False(card.IsVisible);
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(card).Handle);
            }
            finally { card.Close(); pet.Close(); }
        });
    }

    [Theory]
    [InlineData("light")]
    [InlineData("dark")]
    public void UpdateUsage_BothShells_PreserveExactValuesAndFit(string skinId)
    {
        host.Run(() =>
        {
            SystemSkin.Apply(Application.Current, skinId);
            var settings = new AppSettings { HasAnimation = false };
            var pet = new PetWindow(settings, () => { }, (_, _) => { }, new ContextMenu());
            var card = new AiUsageWindow(pet,
                () => throw new InvalidOperationException("离屏检查不得请求账户。"),
                () => throw new InvalidOperationException("离屏检查不得打开设置。"));
            try
            {
                foreach (AiUsageDisplayMode mode in new[] { AiUsageDisplayMode.Details, AiUsageDisplayMode.Flow })
                {
                    card.ApplySettings(settings with { AiUsageDisplayMode = mode });
                    Border surface = Assert.IsType<Border>(card.Content);
                    if (mode == AiUsageDisplayMode.Details)
                    {
                        Assert.Same(card.FindResource("PanelSurfaceBrush"), surface.Background);
                        Assert.Same(card.FindResource("PanelBorderBrush"), surface.BorderBrush);
                    }
                    else
                    {
                        Assert.Equal(Colors.Transparent, Assert.IsType<SolidColorBrush>(surface.Background).Color);
                        Assert.Equal(new Thickness(0), surface.BorderThickness);
                        Button orb = FindButton(card, "AI 消耗圆球菜单");
                        Assert.Equal(52, orb.Width);
                        Assert.Equal(orb.Width, orb.Height);
                    }
                    foreach ((string consumption, string tokens, string balance, string filename) in new[]
                    {
                        ("¥0.0321", "12,345", "¥98.7654", "amounts"),
                        ("¥0.0000000001", "1", "¥0.9999999999", "tiny"),
                        ("¥1.00 / $4.00", "12,345", "¥3.00 / $1.00", "currencies"),
                        ("¥123,456.7890 / $100.0000", "123,456,789,012", "不支持查询 / 更新失败", "long-status"),
                        ("—", "0", "未配置", "unconfigured")
                    })
                    {
                        const string explanation = "本次启动的账户余额下降之和；可能包含其他应用消耗，充值期间可能少计。";
                        card.UpdateUsage(new AiUsageSummary(consumption, tokens, balance, explanation));
                        TextBlock[] textArray = Descendants(surface).OfType<TextBlock>().ToArray();
                        foreach (string expected in new[] { consumption, tokens, balance })
                        {
                            TextBlock value = Assert.Single(textArray, text => text.Text == expected);
                            Assert.Equal(expected, value.ToolTip);
                            Assert.Equal(TextTrimming.CharacterEllipsis, value.TextTrimming);
                        }
                        Assert.Equal(explanation, card.ToolTip);
                        Assert.Empty(Descendants(surface).OfType<ProgressBar>());
                        if (mode == AiUsageDisplayMode.Flow)
                        {
                            Assert.Equal(6, textArray.Length);
                            Assert.Equal("—", Assert.Single(Descendants(surface).OfType<AiUsageOrbVisual>()).DisplayText);
                            Assert.DoesNotContain(textArray, text => text.Text == "AI 消耗" || text.Text.StartsWith("本次启动", StringComparison.Ordinal));
                            Assert.Contains(textArray, text => text.Text == "消耗");
                            Assert.Contains(textArray, text => text.Text == "余额");
                            Assert.Contains(textArray, text => text.Text == "Token");
                        }
                        RenderOffscreenCard(card, $"{skinId}-{mode.ToString().ToLowerInvariant()}-{filename}.png");
                        AssertContentFits(surface);
                        Assert.False(card.IsVisible);
                        Assert.Equal(IntPtr.Zero, new WindowInteropHelper(card).Handle);
                    }
                }
                card.UpdateUsage(new AiUsageSummary("¥32.00", "12,345", "¥68.00", "本次启动的账户扣减与当前余额。")
                {
                    ConsumedPercent = 32,
                    ConsumptionPercentDetail = "本次记录扣减 ¥32.00 / 当前余额 ¥68.00；消耗占比 32%。不是账户历史总额度。"
                });
                card.ApplySettings(settings with { AiUsageDisplayMode = AiUsageDisplayMode.Details });
                BitmapSource detailsImage = RenderOffscreenCard(card, $"{skinId}-card.png");
                card.ApplySettings(settings with { AiUsageDisplayMode = AiUsageDisplayMode.Flow });
                BitmapSource trafficImage = RenderOffscreenCard(card, $"{skinId}-traffic.png");
                RenderOffscreenCard(card, $"{skinId}-orb-water.png");
                RenderComparison(detailsImage, trafficImage, skinId);
                RenderOrbBesidePet(pet, card, skinId);
            }
            finally
            {
                card.Close();
                pet.Close();
                SystemSkin.Apply(Application.Current, "light");
            }
        });
    }

    [Fact]
    public void CalculatePlacement_ShellSizeChanges_ReanchorsBesidePetWithoutOverlap()
    {
        var pet = new DesktopInterop.PixelRect(660, 300, 800, 440);
        var work = new DesktopInterop.PixelRect(0, 0, 800, 600);
        Assert.Equal((462, 312), AiUsageWindow.CalculatePlacement(pet, new Size(188, 128), work, 10, 10));
        Assert.Equal((416, 337), AiUsageWindow.CalculatePlacement(pet, new Size(234, 66), work, 10, 10, AiUsageDisplayMode.Flow));
    }

    [Theory]
    [InlineData(null, "—")]
    [InlineData(0.0, "0%")]
    [InlineData(0.01, "<0.1%")]
    [InlineData(12.34, "12.3%")]
    [InlineData(25.0, "25%")]
    [InlineData(50.0, "50%")]
    [InlineData(100.0, "100%")]
    public void UpdateUsage_PercentageProvided_UpdatesBallLabelAndExplainsSource(double? percent, string expected)
    {
        host.Run(() =>
        {
            var settings = new AppSettings { HasAnimation = false, AiUsageDisplayMode = AiUsageDisplayMode.Flow };
            var pet = new PetWindow(settings, () => { }, (_, _) => { }, new ContextMenu());
            var card = new AiUsageWindow(pet, () => { }, () => { });
            try
            {
                card.ApplySettings(settings);
                const string explanation = "按本次账户扣减 / 当前余额计算，仅此币种。";
                card.UpdateUsage(new AiUsageSummary("¥32.00", "12,345", "¥68.00", "统计详情")
                {
                    ConsumedPercent = percent, ConsumptionPercentDetail = explanation
                });
                AiUsageOrbVisual visual = Assert.Single(Descendants(card).OfType<AiUsageOrbVisual>());
                Assert.Equal(percent, visual.ConsumedPercent);
                Assert.Equal(expected, visual.DisplayText);
                Button orb = FindButton(card, "AI 消耗圆球菜单");
                string tooltip = Assert.IsType<string>(orb.ToolTip);
                Assert.Contains(explanation, tooltip);
                Assert.Contains("点击圆球", tooltip);
                Assert.Empty(Descendants(card).OfType<ProgressBar>());
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(card).Handle);
            }
            finally { card.Close(); pet.Close(); }
        });
    }

    [Fact]
    public void UpdateUsage_MultipleCurrenciesWithoutComparablePercent_ShowsUnknownBallAndExactAmounts()
    {
        host.Run(() =>
        {
            var settings = new AppSettings { HasAnimation = false, AiUsageDisplayMode = AiUsageDisplayMode.Flow };
            var pet = new PetWindow(settings, () => { }, (_, _) => { }, new ContextMenu());
            var card = new AiUsageWindow(pet, () => { }, () => { });
            try
            {
                card.ApplySettings(settings);
                card.UpdateUsage(new AiUsageSummary("¥1.00 / $4.00", "12,345", "¥3.00 / $1.00", "统计详情")
                {
                    ConsumedPercent = null, ConsumptionPercentDetail = "多币种余额不合并计算百分比。"
                });
                AiUsageOrbVisual visual = Assert.Single(Descendants(card).OfType<AiUsageOrbVisual>());
                Assert.Null(visual.ConsumedPercent);
                Assert.Equal("—", visual.DisplayText);
                Assert.Contains("多币种", Assert.IsType<string>(FindButton(card, "AI 消耗圆球菜单").ToolTip));
                Assert.Contains(Descendants(card).OfType<TextBlock>(), text => text.Text == "¥1.00 / $4.00");
                Assert.Contains(Descendants(card).OfType<TextBlock>(), text => text.Text == "¥3.00 / $1.00");
            }
            finally { card.Close(); pet.Close(); }
        });
    }

    [Fact]
    public void OrbWater_EmptyQuarterHalfFullAndUnknown_ClipsCircleAndRaisesWaterline()
    {
        host.Run(() =>
        {
            BitmapSource RenderOrb(double? percent)
            {
                var orb = new AiUsageOrbVisual { Width = 42, Height = 42 };
                orb.UpdatePercent(percent, "离屏绘制样例");
                orb.Measure(new Size(42, 42));
                orb.Arrange(new Rect(0, 0, 42, 42));
                orb.UpdateLayout();
                var bitmap = new RenderTargetBitmap(42, 42, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(orb);
                return bitmap;
            }
            BitmapSource empty = RenderOrb(0);
            BitmapSource quarter = RenderOrb(25);
            BitmapSource half = RenderOrb(50);
            BitmapSource full = RenderOrb(100);
            BitmapSource unknown = RenderOrb(null);
            foreach (BitmapSource image in new[] { empty, quarter, half, full, unknown })
            {
                Assert.Equal(0, ReadPixel(image, 0, 0)[3]);
                Assert.Equal(0, ReadPixel(image, 41, 41)[3]);
                // WPF 的渐变光栅化在中心样点产生 254 或 255；圆外透明度仍严格为 0。
                Assert.InRange(ReadPixel(image, 21, 21)[3], (byte)254, byte.MaxValue);
            }
            Assert.Equal(ReadPixel(empty, 21, 6), ReadPixel(quarter, 21, 6));
            Assert.Equal(ReadPixel(empty, 8, 28), ReadPixel(quarter, 8, 28));
            Assert.NotEqual(ReadPixel(empty, 8, 28), ReadPixel(half, 8, 28));
            Assert.NotEqual(ReadPixel(empty, 21, 35), ReadPixel(quarter, 21, 35));
            Assert.NotEqual(ReadPixel(empty, 21, 6), ReadPixel(full, 21, 6));
            Assert.True(ReadPixel(empty, 21, 35)[2] > ReadPixel(full, 21, 35)[2]);
            Assert.True(ReadPixel(unknown, 21, 35)[2] > ReadPixel(full, 21, 35)[2]);
        });
    }

    private static byte[] ReadPixel(BitmapSource bitmap, int x, int y)
    {
        var pixel = new byte[4];
        bitmap.CopyPixels(new Int32Rect(x, y, 1, 1), pixel, 4, 0);
        return pixel;
    }
    private static Button FindButton(Window card, string name) => Assert.Single(Descendants(card).OfType<Button>(),
        button => System.Windows.Automation.AutomationProperties.GetName(button) == name);

    private static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
    {
        foreach (object child in LogicalTreeHelper.GetChildren(parent))
        {
            if (child is not DependencyObject dependency) continue;
            yield return dependency;
            foreach (DependencyObject descendant in Descendants(dependency)) yield return descendant;
        }
    }

    private static void AssertContentFits(Border surface)
    {
        foreach (FrameworkElement element in Descendants(surface).OfType<FrameworkElement>().Where(element => element is TextBlock or Button))
        {
            Rect bounds = element.TransformToAncestor(surface).TransformBounds(new Rect(element.RenderSize));
            Assert.True(new Rect(surface.RenderSize).Contains(bounds), $"控件超出当前外观边界：{element.GetType().Name}。");
            Assert.True(element.ActualWidth > 0 && element.ActualHeight > 0);
        }
        Rect[] textBounds = Descendants(surface).OfType<TextBlock>()
            .Select(text => text.TransformToAncestor(surface).TransformBounds(new Rect(text.RenderSize))).ToArray();
        for (int index = 0; index < textBounds.Length; index++)
            for (int previous = 0; previous < index; previous++)
                Assert.False(textBounds[index].IntersectsWith(textBounds[previous]), "统计文字互相重叠。");
    }

    private static BitmapSource RenderOffscreenCard(AiUsageWindow card, string filename)
    {
        FrameworkElement content = Assert.IsAssignableFrom<FrameworkElement>(card.Content);
        card.Content = null;
        var frame = new Border
        {
            Width = card.Width, Height = card.Height, Child = content, Resources = card.Resources,
            UseLayoutRounding = true, SnapsToDevicePixels = true
        };
        frame.SetValue(TextElement.FontFamilyProperty, card.FontFamily);
        frame.SetValue(TextElement.FontSizeProperty, card.FontSize);
        var output = new StackPanel { Width = card.Width, Background = Brushes.Transparent };
        output.Children.Add(frame);
        output.Children.Add(new TextBlock
        {
            Text = "离屏样例 · 非桌面交互证据", FontSize = 10, Padding = new Thickness(5),
            FontFamily = card.FontFamily, Foreground = Brushes.DarkSlateGray, Background = Brushes.WhiteSmoke
        });
        output.Measure(new Size(card.Width, double.PositiveInfinity));
        output.Arrange(new Rect(output.DesiredSize));
        output.UpdateLayout();
        Assert.Equal(card.Width, content.ActualWidth);
        Assert.Equal(card.Height, content.ActualHeight);
        BitmapSource bitmap = SaveRenderedElement(output, filename);
        frame.Child = null;
        card.Content = content;
        return bitmap;
    }

    private static void RenderComparison(BitmapSource details, BitmapSource traffic, string skinId)
    {
        var columns = new Grid();
        columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(188) });
        columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
        columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(traffic.Width) });
        foreach ((string caption, BitmapSource source, int column) in new[] { ("普通卡片", details, 0), ("流量悬浮窗", traffic, 2) })
        {
            var panel = new StackPanel();
            panel.Children.Add(new TextBlock
            {
                Text = caption, FontFamily = new FontFamily("Microsoft YaHei UI"), FontSize = 12,
                FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 9),
                Foreground = skinId == "dark" ? Brushes.WhiteSmoke : Brushes.DarkSlateGray
            });
            panel.Children.Add(new Image { Source = source, Width = source.Width, Height = source.Height });
            Grid.SetColumn(panel, column);
            columns.Children.Add(panel);
        }
        var output = new Border
        {
            Padding = new Thickness(12), Child = columns,
            Background = new SolidColorBrush(skinId == "dark" ? Color.FromRgb(24, 29, 36) : Color.FromRgb(242, 245, 247))
        };
        output.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        output.Arrange(new Rect(output.DesiredSize));
        output.UpdateLayout();
        SaveRenderedElement(output, $"{skinId}-comparison.png");
    }

    private static void RenderOrbBesidePet(PetWindow pet, AiUsageWindow card, string skinId)
    {
        FrameworkElement petContent = Assert.IsAssignableFrom<FrameworkElement>(pet.Content);
        FrameworkElement trafficContent = Assert.IsAssignableFrom<FrameworkElement>(card.Content);
        Assert.Contains(Descendants(petContent).OfType<Image>(), image => image.Source is not null);
        pet.Content = null;
        card.Content = null;
        var petFrame = new Border { Width = pet.Width, Height = pet.Height, Child = petContent, Resources = pet.Resources };
        var trafficFrame = new Border
        {
            Width = card.Width, Height = card.Height, Child = trafficContent, Resources = card.Resources,
            UseLayoutRounding = true, SnapsToDevicePixels = true
        };
        trafficFrame.SetValue(TextElement.FontFamilyProperty, card.FontFamily);
        trafficFrame.SetValue(TextElement.FontSizeProperty, card.FontSize);
        try
        {
            var work = new DesktopInterop.PixelRect(0, 0, 440, 214);
            var petBounds = new DesktopInterop.PixelRect(40, 58, 40 + (int)pet.Width, 58 + (int)pet.Height);
            (int x, int y) = AiUsageWindow.CalculatePlacement(petBounds,
                new Size(card.Width, card.Height), work, 10, 10, AiUsageDisplayMode.Flow)
                ?? throw new InvalidOperationException("离屏画布没有容纳圆球与文字的空间。");
            var stage = new Canvas
            {
                Width = 440, Height = 244,
                Background = new SolidColorBrush(skinId == "dark" ? Color.FromRgb(24, 29, 36) : Color.FromRgb(233, 240, 247))
            };
            var heading = new TextBlock
            {
                Text = "小圆球 + 文字", FontFamily = card.FontFamily, FontSize = 13, FontWeight = FontWeights.SemiBold,
                Foreground = skinId == "dark" ? Brushes.WhiteSmoke : Brushes.DarkSlateGray
            };
            Canvas.SetLeft(heading, 14);
            Canvas.SetTop(heading, 12);
            stage.Children.Add(heading);
            Canvas.SetLeft(petFrame, petBounds.Left);
            Canvas.SetTop(petFrame, petBounds.Top);
            stage.Children.Add(petFrame);
            Canvas.SetLeft(trafficFrame, x);
            Canvas.SetTop(trafficFrame, y);
            stage.Children.Add(trafficFrame);
            var note = new TextBlock
            {
                Text = "离屏组合示意 · 使用现有团团素材，非桌面截图", FontFamily = card.FontFamily, FontSize = 10,
                Foreground = skinId == "dark" ? Brushes.LightSlateGray : Brushes.SlateGray
            };
            Canvas.SetLeft(note, 14);
            Canvas.SetTop(note, 222);
            stage.Children.Add(note);
            stage.Measure(new Size(stage.Width, stage.Height));
            stage.Arrange(new Rect(stage.DesiredSize));
            stage.UpdateLayout();
            SaveRenderedElement(stage, $"{skinId}-orb-beside-pet.png");
        }
        finally
        {
            petFrame.Child = null;
            trafficFrame.Child = null;
            pet.Content = petContent;
            card.Content = trafficContent;
        }
    }
    private static BitmapSource SaveRenderedElement(FrameworkElement output, string filename)
    {
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(output.ActualWidth), (int)Math.Ceiling(output.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(output);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        string directory = Path.Combine(FindWorkspaceRoot(), "artifacts", "ai-usage-previews");
        Directory.CreateDirectory(directory);
        using (FileStream stream = File.Create(Path.Combine(directory, filename))) encoder.Save(stream);
        return bitmap;
    }

    private static string FindWorkspaceRoot()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Tuantuan.slnx"))) return directory.FullName;
            directory = directory.Parent;
        }
        throw new DirectoryNotFoundException("未找到项目工作目录，离屏截图未写入其他位置。");
    }
}
