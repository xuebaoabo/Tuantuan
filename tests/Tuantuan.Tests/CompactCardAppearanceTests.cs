using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Tuantuan.Data;
using Tuantuan.Desktop;
using Tuantuan.Features;
using Xunit;

namespace Tuantuan.Tests;

/// <summary>在隔离数据和隐藏窗口中验证卡片外观；透明度只影响背景，不打开桌面窗口。</summary>
[Collection("Hidden WPF draft lifecycle")]
public sealed class CompactCardAppearanceTests(HiddenWpfHost host)
{
    #region 外观设置与持久化

    [Theory]
    [InlineData("#aBc123", 0.6, "#ABC123", 0.6)]
    [InlineData("red", -1, null, 0.15)]
    [InlineData("#00112233", 2, null, 1)]
    [InlineData(null, double.NaN, null, 1)]
    [InlineData(null, double.PositiveInfinity, null, 1)]
    public void Normalize_InvalidColorOrOpacity_ProducesSafeBackground(string? color, double opacity, string? expectedColor, double expectedOpacity)
    {
        CompactCardAppearance normalized = new CompactCardAppearance { BackgroundHex = color, BackgroundOpacity = opacity }.Normalize();

        Assert.Equal(expectedColor, normalized.BackgroundHex);
        Assert.Equal(expectedOpacity, normalized.BackgroundOpacity);
    }

    [Theory]
    [InlineData("notes")]
    [InlineData("todos")]
    [InlineData("reminders")]
    public void SaveAppearance_CloseAndReopen_RestoresOnlySelectedFeature(string feature)
    {
        RunWithStore(store =>
        {
            var appearance = new CompactCardAppearance { BackgroundHex = "#D9EEE5", BackgroundOpacity = 0.65 };
            var window = new CompactFeatureWindow(store, feature, () => { });
            try
            {
                ContextMenu menu = Assert.IsType<ContextMenu>(FindControl<Button>(window, "更多操作").ContextMenu);
                Assert.Contains(menu.Items.OfType<MenuItem>(), item => Equals(item.Header, "卡片外观…"));
                SaveAppearance(window, appearance);
                Assert.Equal(appearance, store.GetSetting("card.appearance." + feature, new CompactCardAppearance()));
                AssertBackground(window, appearance);
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window).Handle);
            }
            finally { window.Close(); }

            var reopenedStore = new DataStore(Path.GetDirectoryName(store.DatabasePath)!);
            reopenedStore.Initialize();
            var reopened = new CompactFeatureWindow(reopenedStore, feature, () => { });
            string otherFeature = feature == "notes" ? "todos" : "notes";
            var other = new CompactFeatureWindow(reopenedStore, otherFeature, () => { });
            try
            {
                AssertBackground(reopened, appearance);
                Assert.Equal(1, ReadBackground(other).Opacity);
                Assert.Equal(new CompactCardAppearance(), reopenedStore.GetSetting("card.appearance." + otherFeature, new CompactCardAppearance()));
            }
            finally { reopened.Close(); other.Close(); }
        });
    }

    [Fact]
    public void SaveAppearance_RestoreDefaults_ResumesThemeBackgroundAndPersistsReset()
    {
        RunWithStore(store =>
        {
            var window = new CompactFeatureWindow(store, "todos", () => { });
            try
            {
                SaveAppearance(window, new CompactCardAppearance { BackgroundHex = "#D9EEE5", BackgroundOpacity = 0.45 });
                SaveAppearance(window, new CompactCardAppearance());

                Assert.Equal(new CompactCardAppearance(), store.GetSetting("card.appearance.todos", new CompactCardAppearance()));
                Assert.Equal(1, ReadBackground(window).Opacity);
                Assert.Equal(ReadColors(Assert.IsAssignableFrom<Brush>(window.FindResource("WindowBackgroundBrush"))), ReadColors(ReadBackground(window)));
                SystemSkin.Apply(Application.Current, "dark");
                Assert.Equal(ReadColors(Assert.IsAssignableFrom<Brush>(window.FindResource("WindowBackgroundBrush"))), ReadColors(ReadBackground(window)));
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void SaveAppearance_DatabaseReadOnly_RestoresPreviousAppearanceAndSavedValue()
    {
        RunWithStore(store =>
        {
            var initial = new CompactCardAppearance { BackgroundHex = "#D9EEE5", BackgroundOpacity = 0.65 };
            var changed = new CompactCardAppearance { BackgroundHex = "#292F36", BackgroundOpacity = 0.4 };
            var window = new CompactFeatureWindow(store, "todos", () => { });
            try
            {
                SaveAppearance(window, initial);
                typeof(CardWindow).GetMethod("ApplyCompactAppearance", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, [changed]);
                AssertBackground(window, changed);
                File.SetAttributes(store.DatabasePath, FileAttributes.ReadOnly);

                TargetInvocationException failure = Assert.Throws<TargetInvocationException>(() => SaveAppearance(window, changed));

                Assert.NotNull(failure.InnerException);
                AssertBackground(window, initial);
                Assert.Equal(initial, store.GetSetting("card.appearance.todos", new CompactCardAppearance()));
            }
            finally
            {
                File.SetAttributes(store.DatabasePath, FileAttributes.Normal);
                window.Close();
            }
        });
    }

    #endregion

    #region 透明承载与主题

    [Fact]
    public void ApplyAppearance_TransparentBackground_KeepsTextOpaqueAndNormalEditorUnchanged()
    {
        RunWithStore(store =>
        {
            store.SaveTodo(new TodoItem { Title = "清晰显示的待办", DueDate = new DateOnly(2036, 10, 14) });
            var compact = new CompactFeatureWindow(store, "todos", () => { });
            var full = new TodosWindow(store);
            try
            {
                Brush sharedBackground = Assert.IsAssignableFrom<Brush>(compact.FindResource("WindowBackgroundBrush"));
                SaveAppearance(compact, new CompactCardAppearance { BackgroundOpacity = 0.45 });

                Assert.True(compact.AllowsTransparency);
                Assert.Equal(0, Assert.IsType<SolidColorBrush>(compact.Background).Color.A);
                Assert.Equal(1, compact.Opacity);
                Assert.Equal(0.45, ReadBackground(compact).Opacity);
                Assert.NotSame(sharedBackground, ReadBackground(compact));
                Assert.Equal(1, sharedBackground.Opacity);
                Assert.All(Descendants(compact).OfType<TextBlock>(), text => Assert.Equal(1, text.Opacity));
                Assert.False(full.AllowsTransparency);
                Assert.Equal(1, full.Opacity);
                Assert.Equal(1, full.Background.Opacity);
                Assert.All(ReadColors(full.Background), color => Assert.Equal(255, color.A));
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(compact).Handle);
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(full).Handle);
            }
            finally { compact.Close(); full.Close(); }
        });
    }

    [Fact]
    public void ApplySystemSkin_ThemeBackgroundChanges_PreservesTransparencyAndOtherCards()
    {
        RunWithStore(store =>
        {
            var compact = new CompactFeatureWindow(store, "todos", () => { });
            var other = new CompactFeatureWindow(store, "notes", () => { });
            try
            {
                SaveAppearance(compact, new CompactCardAppearance { BackgroundOpacity = 0.55 });
                Color[] lightColors = ReadColors(ReadBackground(compact));
                SystemSkin.Apply(Application.Current, "dark");

                Assert.NotEqual(lightColors, ReadColors(ReadBackground(compact)));
                Assert.Equal(0.55, ReadBackground(compact).Opacity);
                Assert.Equal(1, ReadBackground(other).Opacity);
                Assert.Equal(1, Assert.IsAssignableFrom<Brush>(compact.FindResource("WindowBackgroundBrush")).Opacity);

                SystemSkin.Apply(Application.Current, "light");
                Assert.Equal(lightColors, ReadColors(ReadBackground(compact)));
                Assert.Equal(0.55, ReadBackground(compact).Opacity);
            }
            finally { compact.Close(); other.Close(); }
        });
    }

    [Fact]
    public void ApplySystemSkin_CustomLightBackgroundInDarkTheme_KeepsReadableLocalInk()
    {
        RunWithStore(store =>
        {
            SystemSkin.Apply(Application.Current, "dark");
            var compact = new CompactFeatureWindow(store, "todos", () => { });
            var other = new CompactFeatureWindow(store, "notes", () => { });
            try
            {
                var appearance = new CompactCardAppearance { BackgroundHex = "#F8F4EB", BackgroundOpacity = 0.8 };
                SaveAppearance(compact, appearance);
                Color customInk = Assert.IsType<SolidColorBrush>(compact.FindResource("InkBrush")).Color;
                Color otherInk = Assert.IsType<SolidColorBrush>(other.FindResource("InkBrush")).Color;
                Assert.True(customInk.R < 128 && customInk.G < 128 && customInk.B < 128);
                Assert.True(otherInk.R > 128 && otherInk.G > 128 && otherInk.B > 128);

                SystemSkin.Apply(Application.Current, "light");
                SystemSkin.Apply(Application.Current, "dark");

                AssertBackground(compact, appearance);
                Assert.Equal(customInk, Assert.IsType<SolidColorBrush>(compact.FindResource("InkBrush")).Color);
                Assert.Equal(otherInk, Assert.IsType<SolidColorBrush>(other.FindResource("InkBrush")).Color);
            }
            finally { compact.Close(); other.Close(); }
        });
    }

    #endregion

    #region 编辑预览与取消

    [Fact]
    public void AppearanceEditor_ChangeColorAndOpacityThenClose_RestoresInitialPreviewWithoutSaving()
    {
        RunWithStore(store =>
        {
            var initial = new CompactCardAppearance { BackgroundHex = "#D9EEE5", BackgroundOpacity = 0.65 };
            var owner = new CompactFeatureWindow(store, "todos", () => { });
            var previewList = new List<CompactCardAppearance>();
            var editor = new CardAppearanceWindow(owner, initial, previewList.Add);
            try
            {
                FindControl<Slider>(editor, "卡片背景透明度").Value = 50;
                FindControl<TextBox>(editor, "自定义背景颜色").Text = "#aBc123";
                ClickNamedButton(editor, "应用自定义颜色");
                Assert.Equal(new CompactCardAppearance { BackgroundHex = "#ABC123", BackgroundOpacity = 0.5 }, previewList.Last());
                Assert.Equal(previewList.Last(), editor.SelectedAppearance);

                ClickNamedButton(editor, "恢复卡片默认外观");
                Assert.Equal(new CompactCardAppearance(), previewList.Last());
                Assert.Equal(new CompactCardAppearance(), editor.SelectedAppearance);
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(editor).Handle);
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(owner).Handle);
            }
            finally { editor.Close(); owner.Close(); }

            Assert.Equal(initial, previewList.Last());
            Assert.Equal(new CompactCardAppearance(), store.GetSetting("card.appearance.todos", new CompactCardAppearance()));
        });
    }

    [Fact]
    public void AppearanceEditor_InvalidCustomColor_PreservesValidPreview()
    {
        RunWithStore(store =>
        {
            var initial = new CompactCardAppearance { BackgroundHex = "#D9EEE5", BackgroundOpacity = 0.65 };
            var owner = new CompactFeatureWindow(store, "todos", () => { });
            var previewList = new List<CompactCardAppearance>();
            var editor = new CardAppearanceWindow(owner, initial, previewList.Add);
            try
            {
                FindControl<TextBox>(editor, "自定义背景颜色").Text = "not-a-color";
                ClickNamedButton(editor, "应用自定义颜色");

                Assert.Equal(initial, editor.SelectedAppearance);
                Assert.All(previewList, preview => Assert.Equal(initial, preview));
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(editor).Handle);
            }
            finally { editor.Close(); owner.Close(); }
        });
    }

    [Fact]
    public void AppearanceEditor_PaletteKeyboardSelection_SynchronizesPreviewAndHexWithoutChangingOpacity()
    {
        RunWithStore(store =>
        {
            var initial = new CompactCardAppearance { BackgroundHex = "#00FF00", BackgroundOpacity = 0.65 };
            var owner = new CompactFeatureWindow(store, "todos", () => { });
            var previewList = new List<CompactCardAppearance>();
            var editor = new CardAppearanceWindow(owner, initial, previewList.Add);
            try
            {
                ColorPalette palette = Assert.Single(Descendants(editor).OfType<ColorPalette>());
                Assert.Equal(Visibility.Collapsed, palette.Visibility);
                ClickNamedButton(editor, "展开调色盘");
                Assert.Equal(Visibility.Visible, palette.Visibility);
                Assert.Empty(previewList);

                RaisePaletteKey(FindControl<FrameworkElement>(palette, "色相"), Key.Home);

                Assert.Equal(new CompactCardAppearance { BackgroundHex = "#FF0000", BackgroundOpacity = 0.65 }, editor.SelectedAppearance);
                Assert.Equal("#FF0000", FindControl<TextBox>(editor, "自定义背景颜色").Text);
                Assert.Equal(editor.SelectedAppearance, Assert.Single(previewList));

                RaisePaletteKey(FindControl<FrameworkElement>(palette, "饱和度和明度"), Key.Left);

                Assert.Equal(new CompactCardAppearance { BackgroundHex = "#FF0303", BackgroundOpacity = 0.65 }, editor.SelectedAppearance);
                Assert.Equal("#FF0303", FindControl<TextBox>(editor, "自定义背景颜色").Text);
                Assert.Equal(2, previewList.Count);
                Assert.Equal(editor.SelectedAppearance, previewList.Last());

                ClickNamedButton(editor, "收起调色盘");
                Assert.Equal(Visibility.Collapsed, palette.Visibility);
                Assert.Equal(2, previewList.Count);
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(editor).Handle);
                ClickNamedButton(editor, "取消卡片外观");
                Assert.Equal(initial, editor.SelectedAppearance);
                Assert.Equal(initial, previewList.Last());
                Assert.Equal(new CompactCardAppearance(), store.GetSetting("card.appearance.todos", new CompactCardAppearance()));
            }
            finally { editor.Close(); owner.Close(); }
        });
    }

    [Fact]
    public void AppearanceEditor_PresetAndHexInput_SynchronizePaletteWithoutRecursivePreviews()
    {
        RunWithStore(store =>
        {
            var initial = new CompactCardAppearance { BackgroundHex = "#252D34", BackgroundOpacity = 0.6 };
            var owner = new CompactFeatureWindow(store, "todos", () => { });
            var previewList = new List<CompactCardAppearance>();
            var editor = new CardAppearanceWindow(owner, initial, previewList.Add);
            try
            {
                ColorPalette palette = Assert.Single(Descendants(editor).OfType<ColorPalette>());
                Assert.Equal((Color)ColorConverter.ConvertFromString(initial.BackgroundHex), palette.SelectedColor);

                ClickNamedButton(editor, "背景颜色：薄荷");

                Assert.Equal((Color)ColorConverter.ConvertFromString("#E4F2EB"), palette.SelectedColor);
                Assert.Equal(0.6, editor.SelectedAppearance.BackgroundOpacity);
                Assert.Single(previewList);

                FindControl<TextBox>(editor, "自定义背景颜色").Text = "#aBc123";
                ClickNamedButton(editor, "应用自定义颜色");

                Assert.Equal((Color)ColorConverter.ConvertFromString("#ABC123"), palette.SelectedColor);
                Assert.Equal("#ABC123", FindControl<TextBox>(editor, "自定义背景颜色").Text);
                Assert.Equal(0.6, editor.SelectedAppearance.BackgroundOpacity);
                Assert.Equal(2, previewList.Count);
                Assert.Equal(editor.SelectedAppearance, previewList.Last());
            }
            finally { editor.Close(); owner.Close(); }
        });
    }

    #endregion

    #region 离屏预览与辅助方法

    [Theory]
    [InlineData("light", false)]
    [InlineData("dark", false)]
    [InlineData("light", true)]
    [InlineData("dark", true)]
    public void AppearanceEditor_ThemeLayouts_KeepControlsVisibleAndTextReadable(string theme, bool isPaletteExpanded)
    {
        RunWithStore(store =>
        {
            SystemSkin.Apply(Application.Current, theme);
            var owner = new CompactFeatureWindow(store, "todos", () => { });
            var appearance = new CompactCardAppearance { BackgroundHex = "#E4F2EB", BackgroundOpacity = 0.65 };
            var editor = new CardAppearanceWindow(owner, appearance, _ => { });
            try
            {
                if (isPaletteExpanded) ClickNamedButton(editor, "展开调色盘");
                RenderEditorPreview(editor, isPaletteExpanded ? $"editor-palette-{theme}.png" : $"editor-{theme}.png");
                Assert.False(editor.IsVisible);
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(editor).Handle);
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(owner).Handle);
            }
            finally { editor.Close(); owner.Close(); }
        });
    }

    [Theory]
    [InlineData("todos", "light", "#D9EEE5", 0.65)]
    [InlineData("notes", "light", "#E9E1F3", 0.55)]
    [InlineData("reminders", "dark", "#292F36", 0.8)]
    public void RenderPreview_CustomBackground_ShowsTransparencyOverCheckerboard(string feature, string theme, string color, double opacity)
    {
        RunWithStore(store =>
        {
            SystemSkin.Apply(Application.Current, theme);
            store.SaveTodo(new TodoItem { Title = "出重构方案", DueDate = new DateOnly(2036, 10, 14) });
            store.SaveTodo(new TodoItem { Title = "接入04b雷达", DueDate = new DateOnly(2036, 10, 8), IsCompleted = true });
            store.SaveNote(new Note { Title = "留一点时间，整理今天的灵感", Body = "记录正文" });
            store.SaveNote(new Note { Title = "把小事做好", Body = "记录正文" });
            store.SaveReminder(new Reminder { Title = "喝杯水，休息一下", DueUtc = new DateTimeOffset(2036, 10, 14, 2, 30, 0, TimeSpan.Zero) });
            store.SaveReminder(new Reminder { Title = "开始专注时间", DueUtc = new DateTimeOffset(2036, 10, 14, 3, 0, 0, TimeSpan.Zero) });
            var window = new CompactFeatureWindow(store, feature, () => { });
            try
            {
                var appearance = new CompactCardAppearance { BackgroundHex = color, BackgroundOpacity = opacity };
                SaveAppearance(window, appearance);
                AssertBackground(window, appearance);
                RenderPreview(window, $"{feature}-{theme}-{opacity * 100:0}.png");
                Assert.False(window.IsVisible);
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window).Handle);
            }
            finally { window.Close(); }
        });
    }

    private static void SaveAppearance(CompactFeatureWindow window, CompactCardAppearance appearance) =>
        typeof(CompactFeatureWindow).GetMethod("SaveAppearance", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, [appearance]);

    private static Brush ReadBackground(DependencyObject parent) =>
        Assert.Single(Descendants(parent).OfType<Border>(), border => border.Name == "CompactCardBackground").Background;

    private static void AssertBackground(DependencyObject parent, CompactCardAppearance appearance)
    {
        Brush background = ReadBackground(parent);
        Assert.Equal(appearance.BackgroundOpacity, background.Opacity);
        Assert.Equal((Color)ColorConverter.ConvertFromString(appearance.BackgroundHex!), Assert.IsType<SolidColorBrush>(background).Color);
    }

    private static Color[] ReadColors(Brush brush) => brush switch
    {
        SolidColorBrush solid => [solid.Color],
        GradientBrush gradient => gradient.GradientStops.Select(stop => stop.Color).ToArray(),
        _ => throw new InvalidOperationException("卡片背景应为纯色或渐变。")
    };

    private static TControl FindControl<TControl>(DependencyObject parent, string name) where TControl : DependencyObject =>
        Assert.Single(Descendants(parent).OfType<TControl>(), control => AutomationProperties.GetName(control) == name);

    private static void ClickNamedButton(DependencyObject parent, string name) =>
        FindControl<Button>(parent, name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static void RaisePaletteKey(FrameworkElement surface, Key key)
    {
        var args = new KeyEventArgs(Keyboard.PrimaryDevice, new OffscreenPresentationSource(), 0, key)
        {
            RoutedEvent = Keyboard.KeyDownEvent
        };
        surface.RaiseEvent(args);
        Assert.True(args.Handled);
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

    private void RunWithStore(Action<DataStore> action)
    {
        string directory = Directory.CreateTempSubdirectory("Tuantuan.CardAppearance.Tests-").FullName;
        try
        {
            host.Run(() =>
            {
                var store = new DataStore(directory);
                store.Initialize();
                SystemSkin.Apply(Application.Current, "light");
                try { action(store); }
                finally { SystemSkin.Apply(Application.Current, "light"); }
            });
        }
        finally
        {
            string absoluteDirectory = Path.GetFullPath(directory);
            string tempRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath())) + Path.DirectorySeparatorChar;
            if (!absoluteDirectory.StartsWith(tempRoot, StringComparison.OrdinalIgnoreCase)
                || !Path.GetFileName(absoluteDirectory).StartsWith("Tuantuan.CardAppearance.Tests-", StringComparison.Ordinal))
                throw new InvalidOperationException("隔离测试目录不在临时目录内，未执行清理。");
            Directory.Delete(absoluteDirectory, true);
        }
    }

    private static void RenderPreview(CompactFeatureWindow window, string filename)
    {
        var checkerDrawing = new DrawingGroup();
        checkerDrawing.Children.Add(new GeometryDrawing(new SolidColorBrush(Color.FromRgb(231, 234, 237)), null, new RectangleGeometry(new Rect(0, 0, 24, 24))));
        checkerDrawing.Children.Add(new GeometryDrawing(new SolidColorBrush(Color.FromRgb(208, 214, 220)), null, new RectangleGeometry(new Rect(0, 0, 12, 12))));
        checkerDrawing.Children.Add(new GeometryDrawing(new SolidColorBrush(Color.FromRgb(208, 214, 220)), null, new RectangleGeometry(new Rect(12, 12, 12, 12))));
        var checkerBrush = new DrawingBrush(checkerDrawing)
        {
            TileMode = TileMode.Tile, ViewportUnits = BrushMappingMode.Absolute, Viewport = new Rect(0, 0, 24, 24)
        };
        FrameworkElement content = Assert.IsAssignableFrom<FrameworkElement>(window.Content);
        window.Content = null;
        var frame = new Border { Width = window.Width, Height = window.Height, Child = content, Resources = window.Resources };
        frame.SetValue(TextElement.FontFamilyProperty, window.FontFamily);
        frame.SetValue(TextElement.FontSizeProperty, window.FontSize);
        var output = new StackPanel { Width = window.Width + 32, Background = Brushes.White };
        output.Children.Add(new Border { Padding = new Thickness(16), Background = checkerBrush, Child = frame });
        output.Children.Add(new TextBlock
        {
            Text = "离屏预览 · 棋盘格用于展示背景透明度", FontSize = 10, Padding = new Thickness(8, 5, 8, 5),
            FontFamily = window.FontFamily, Foreground = Brushes.DarkSlateGray
        });
        try
        {
            output.Measure(new Size(window.Width + 32, double.PositiveInfinity));
            output.Arrange(new Rect(output.DesiredSize));
            output.UpdateLayout();
            Assert.All(Descendants(content).OfType<TextBlock>(), text => Assert.Equal(1, text.Opacity));
            string directory = Path.Combine(FindWorkspaceRoot(), "artifacts", "compact-appearance-previews");
            Directory.CreateDirectory(directory);
            var bitmap = new RenderTargetBitmap((int)Math.Ceiling(output.ActualWidth), (int)Math.Ceiling(output.ActualHeight), 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(output);
            // 底部留白内相邻棋盘格仍应透出，避免只检测设置值而漏掉不透明的遮挡层。
            int sampleX = 16 + (int)window.Width / 2;
            int sampleY = 16 + (int)window.Height - 5;
            var firstPixel = new byte[4];
            var secondPixel = new byte[4];
            bitmap.CopyPixels(new Int32Rect(sampleX, sampleY, 1, 1), firstPixel, 4, 0);
            bitmap.CopyPixels(new Int32Rect(sampleX + 12, sampleY, 1, 1), secondPixel, 4, 0);
            Assert.NotEqual(firstPixel.Take(3).ToArray(), secondPixel.Take(3).ToArray());
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using FileStream stream = File.Create(Path.Combine(directory, filename));
            encoder.Save(stream);
        }
        finally
        {
            frame.Child = null;
            window.Content = content;
        }
    }

    private static void RenderEditorPreview(CardAppearanceWindow editor, string filename)
    {
        FrameworkElement content = Assert.IsAssignableFrom<FrameworkElement>(editor.Content);
        editor.Content = null;
        var frame = new Border
        {
            Width = editor.Width, Child = content, Resources = editor.Resources,
            Background = editor.Background, UseLayoutRounding = true, SnapsToDevicePixels = true
        };
        frame.SetValue(TextElement.FontFamilyProperty, editor.FontFamily);
        frame.SetValue(TextElement.FontSizeProperty, editor.FontSize);
        TextOptions.SetTextFormattingMode(frame, TextFormattingMode.Display);
        try
        {
            frame.Measure(new Size(editor.Width, double.PositiveInfinity));
            frame.Arrange(new Rect(frame.DesiredSize));
            frame.UpdateLayout();
            var frameBounds = new Rect(frame.RenderSize);
            FrameworkElement[] controlArray = Descendants(content).OfType<FrameworkElement>()
                .Where(control => control is Button or TextBox or Slider
                    || AutomationProperties.GetName(control) is "饱和度和明度" or "色相")
                .Where(control => HasVisibleAncestors(control, content)).ToArray();
            Assert.NotEmpty(controlArray);
            foreach (FrameworkElement control in controlArray)
            {
                Assert.Equal(Visibility.Visible, control.Visibility);
                Assert.True(control.ActualWidth > 0 && control.ActualHeight > 0);
                Rect bounds = control.TransformToAncestor(frame).TransformBounds(new Rect(control.RenderSize));
                Assert.True(frameBounds.Contains(bounds), $"{AutomationProperties.GetName(control)} 超出了外观编辑器边界。");
            }
            TextBlock heading = Assert.Single(Descendants(content).OfType<TextBlock>(), text => text.Text == "卡片外观");
            Color textColor = Assert.IsType<SolidColorBrush>(heading.Foreground).Color;
            Color surfaceColor = Assert.IsType<SolidColorBrush>(frame.FindResource("DialogSurfaceBrush")).Color;
            double textBrightness = (textColor.R + textColor.G + textColor.B) / 3d;
            double surfaceBrightness = (surfaceColor.R + surfaceColor.G + surfaceColor.B) / 3d;
            Assert.True(Math.Abs(textBrightness - surfaceBrightness) > 90);
            Assert.All(Descendants(content).OfType<TextBlock>(), text => Assert.Equal(1, text.Opacity));

            string directory = Path.Combine(FindWorkspaceRoot(), "artifacts", "compact-appearance-previews");
            Directory.CreateDirectory(directory);
            var bitmap = new RenderTargetBitmap((int)Math.Ceiling(frame.ActualWidth), (int)Math.Ceiling(frame.ActualHeight), 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(frame);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using FileStream stream = File.Create(Path.Combine(directory, filename));
            encoder.Save(stream);
        }
        finally
        {
            frame.Child = null;
            editor.Content = content;
        }
    }

    private static string FindWorkspaceRoot()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Tuantuan.slnx"))) return directory.FullName;
            directory = directory.Parent;
        }
        throw new DirectoryNotFoundException("未找到项目工作目录，未写入离屏预览。");
    }

    private static bool HasVisibleAncestors(DependencyObject element, DependencyObject root)
    {
        for (DependencyObject? current = element; current is not null; current = LogicalTreeHelper.GetParent(current))
        {
            if (current is UIElement { Visibility: not Visibility.Visible }) return false;
            if (ReferenceEquals(current, root)) return true;
        }
        return true;
    }

    private sealed class OffscreenPresentationSource : PresentationSource
    {
        public override Visual RootVisual { get; set; } = new DrawingVisual();
        public override bool IsDisposed => false;
        protected override CompositionTarget GetCompositionTargetCore() => null!;
    }

    #endregion
}
