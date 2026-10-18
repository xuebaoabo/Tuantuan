using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shell;

namespace Tuantuan.Files;

/// <summary>文件工作台共用的离线配色、控件和紧凑编辑表单。</summary>
internal static class FileUi
{
    internal static Brush Cream => Brush("#FDFBF7");
    internal static Brush Sidebar => Brush("#FAF6EE");
    internal static Brush Line => Brush("#E6DDD0");
    internal static Brush Ink => Brush("#2C221E");
    internal static Brush Muted => Brush("#7A655B");
    internal static Brush Caramel => Brush("#BF5B1D");
    internal static Brush PaleCaramel => Brush("#FDEBD9");
    internal static Brush Sage => Brush("#DEF0E6");
    internal static Brush Danger => Brush("#B84038");
    internal static Brush Accent => Brush("#D97230");
    internal static readonly FontFamily DesignFont = new(new Uri("pack://application:,,,/Tuantuan;component/"),
        "./Resources/Files/Fonts/#Plus Jakarta Sans, ./Resources/Files/Fonts/#Noto Sans SC");

    /// <summary>为文件窗口加载独立模板和嵌入字体，不覆盖团团其他功能的主题。</summary>
    internal static void ApplyWindowChrome(Window window)
    {
        // XAML 表单已加载同一主题时不再追加，避免带 Source 的字典重复资源层保留旧颜色。
        if (!window.Resources.Contains("Files.Button") || !window.Resources.Contains("Files.Color.FFFDFBF7"))
            window.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/Tuantuan;component/Files/Shared/Styles/FileVisuals.xaml", UriKind.Relative) });
        window.FontFamily = DesignFont;
        window.FontSize = 14;
        SetThemeBrush(window, Control.ForegroundProperty, Ink);
        SetThemeBrush(window, Control.BackgroundProperty, Cream);
        window.WindowStyle = WindowStyle.None;
        window.ResizeMode = ResizeMode.CanResize;
        window.UseLayoutRounding = true;
        window.SnapsToDevicePixels = true;
        TextOptions.SetTextFormattingMode(window, TextFormattingMode.Ideal);
        WindowChrome.SetWindowChrome(window, new WindowChrome
        {
            CaptionHeight = 0, ResizeBorderThickness = new Thickness(5), GlassFrameThickness = new Thickness(0),
            CornerRadius = new CornerRadius(24), UseAeroCaptionButtons = false
        });
    }

    internal static SolidColorBrush Brush(string value) => FileTheme.GetBrush(value);

    /// <summary>代码创建的控件同样使用动态主题键；透明和明确的白色文字保留其原义。</summary>
    internal static void SetThemeBrush(FrameworkElement element, DependencyProperty property, Brush brush)
    {
        if (ReferenceEquals(brush, Brushes.White) && property == Control.ForegroundProperty)
        {
            element.SetValue(property, brush);
            return;
        }
        string? key = FileTheme.GetResourceKey(brush);
        if (key is null) element.SetValue(property, brush);
        else element.SetResourceReference(property, key);
    }

    internal static TextBlock Text(string text, double size = 13, Brush? foreground = null, bool bold = false)
    {
        var label = new TextBlock
        {
            Text = text, ToolTip = text, FontFamily = DesignFont, FontSize = size,
            FontWeight = bold ? FontWeights.Bold : FontWeights.Normal,
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 2),
            LineHeight = size * 1.5, LineStackingStrategy = LineStackingStrategy.BlockLineHeight
        };
        SetThemeBrush(label, TextBlock.ForegroundProperty, foreground ?? Ink);
        return label;
    }

    internal static TextBox Input(string value = "", bool multiline = false)
    {
        var input = new TextBox
        {
            Text = value, MinHeight = 34, Padding = new Thickness(11, 8, 11, 8), FontFamily = DesignFont,
            BorderThickness = new Thickness(1), FontSize = 13,
            AcceptsReturn = multiline, TextWrapping = multiline ? TextWrapping.Wrap : TextWrapping.NoWrap,
            VerticalScrollBarVisibility = multiline ? ScrollBarVisibility.Auto : ScrollBarVisibility.Hidden,
            Margin = new Thickness(0, 3, 0, 7)
        };
        SetThemeBrush(input, Control.BackgroundProperty, Brush("#FFFFFF"));
        SetThemeBrush(input, Control.ForegroundProperty, Ink);
        SetThemeBrush(input, Control.BorderBrushProperty, Line);
        return input;
    }

    internal static Button Button(string text, Action action, bool primary = false)
    {
        var button = new Button
        {
            Content = text, Padding = new Thickness(13, 7, 13, 7), Margin = new Thickness(0, 3, 7, 3),
            FontFamily = DesignFont, Cursor = Cursors.Hand, FontSize = 12, MinHeight = 34,
            FontWeight = FontWeights.Medium
        };
        button.SetResourceReference(FrameworkElement.StyleProperty, primary ? "Files.Button.Primary" : "Files.Button");
        button.Click += (_, e) => { e.Handled = true; action(); };
        return button;
    }

    internal static Button TextButton(string text, Action action, Brush? foreground = null)
    {
        Button button = Button(text, action);
        button.SetResourceReference(FrameworkElement.StyleProperty, "Files.Button.Quiet");
        SetThemeBrush(button, Control.ForegroundProperty, foreground ?? Muted);
        button.Margin = new Thickness(0);
        button.Padding = new Thickness(5, 3, 5, 3);
        button.MinHeight = 24;
        return button;
    }

    internal static Button IconButton(string icon, Action action, string tooltip, bool selected = false)
    {
        Button button = Button("", action);
        button.Content = Icon(icon, 16, selected ? Ink : Muted);
        button.ToolTip = tooltip;
        button.Width = 34; button.Height = 32; button.MinHeight = 32;
        button.Padding = new Thickness(7); button.Margin = new Thickness(3, 0, 0, 0);
        SetThemeBrush(button, Control.BackgroundProperty, selected ? Brush("#FFFFFF") : Brushes.Transparent);
        SetThemeBrush(button, Control.BorderBrushProperty, selected ? Brush("#EEE8DF") : Brushes.Transparent);
        return button;
    }

    internal static Border Pill(string text, Brush? background = null, Brush? foreground = null)
    {
        TextBlock label = Text(text, 11, foreground ?? Muted);
        label.Margin = new Thickness(0); label.FontWeight = FontWeights.Medium;
        label.TextWrapping = TextWrapping.NoWrap;
        var pill = new Border { CornerRadius = new CornerRadius(6),
            Padding = new Thickness(7, 2, 7, 2), Child = label, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 5, 3) };
        SetThemeBrush(pill, Border.BackgroundProperty, background ?? Brush("#F3ECE0"));
        pill.SetResourceReference(Border.CornerRadiusProperty, "Files.Radius.6");
        return pill;
    }

    internal static Border FileBadge(string ext, double size = 40)
    {
        string label = ext.TrimStart('.').ToUpperInvariant();
        if (label.Length == 0) label = "FILE";
        (string Surface, string Pill, string LineTint) colors = label switch
        {
            "PDF" => ("#FCE4E2", "#E5483B", "#F5B8B3"),
            "XLSX" or "CSV" => ("#DEF0E6", "#1E9E5A", "#A8DFC2"),
            "PNG" or "JPG" or "JPEG" or "GIF" or "SVG" or "BMP" or "TIFF" => ("#F3E8FF", "#7E42D9", "#D7BAFA"),
            "DOCX" or "DOC" => ("#DBEAFE", "#2E6BE6", "#AFCBFA"),
            "PPTX" or "PPT" => ("#FFF2E6", "#E86B22", "#F7C5A3"),
            "ZIP" or "RAR" or "7Z" => ("#FEF3C7", "#C87D16", "#F3D27A"),
            _ => ("#F3ECE0", "#7D7166", "#D9CFC3")
        };

        double sheetWidth = Math.Round(size * 0.72);
        double sheetHeight = Math.Round(size * 0.84);
        var sheetLayout = new Grid();
        var topLines = new StackPanel
        {
            Margin = new Thickness(4, 4, 4, 0),
            VerticalAlignment = VerticalAlignment.Top
        };
        topLines.Children.Add(new Border
        {
            Height = 2.2,
            Width = Math.Max(8, sheetWidth * 0.45),
            HorizontalAlignment = HorizontalAlignment.Left,
            CornerRadius = new CornerRadius(1),
            Background = Brush(colors.LineTint),
            Margin = new Thickness(0, 0, 0, 2)
        });
        topLines.Children.Add(new Border
        {
            Height = 1.8,
            CornerRadius = new CornerRadius(1),
            Background = Brush("#ECE7DF"),
            Margin = new Thickness(0, 0, 0, 1.5)
        });
        sheetLayout.Children.Add(topLines);

        TextBlock title = Text(label, label.Length > 4 ? 7.5 : 8.5, Brushes.White, true);
        title.TextWrapping = TextWrapping.NoWrap;
        title.Margin = new Thickness(0);
        title.LineHeight = 10;
        title.HorizontalAlignment = HorizontalAlignment.Center;
        title.VerticalAlignment = VerticalAlignment.Center;

        var typePill = new Border
        {
            Background = Brush(colors.Pill),
            CornerRadius = new CornerRadius(3.5),
            Padding = new Thickness(3, 1, 3, 1),
            Margin = new Thickness(2, 0, 2, 2.5),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Bottom,
            Child = title
        };
        sheetLayout.Children.Add(typePill);

        var sheet = new Border
        {
            Width = sheetWidth,
            Height = sheetHeight,
            CornerRadius = new CornerRadius(4.5),
            BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Child = sheetLayout
        };
        SetThemeBrush(sheet, Border.BackgroundProperty, Brush("#FFFFFF"));
        SetThemeBrush(sheet, Border.BorderBrushProperty, Brush("#E6DDD0"));

        var badge = new Border { Width = size, Height = size, Child = sheet };
        SetThemeBrush(badge, Border.BackgroundProperty, Brush(colors.Surface));
        badge.SetResourceReference(Border.CornerRadiusProperty, "Files.Radius.12");
        return badge;
    }

    /// <summary>原稿线性 SVG 的原生 WPF 路径；统一 24 单位画布和圆端点，不使用图标字体。</summary>
    internal static UIElement Icon(string name, double size = 16, Brush? foreground = null, bool bindToTheme = true)
    {
        string path = name switch
        {
            "inbox" => "M4 4 H20 L23 13 V20 H1 V13 Z M1 13 H7 L9 17 H15 L17 13 H23",
            "folder" or "location" => "M3 7 V5 A2 2 0 0 1 5 3 H9 L12 6 H19 A2 2 0 0 1 21 8 V19 A2 2 0 0 1 19 21 H5 A2 2 0 0 1 3 19 Z M3 10 H21",
            "file" => "M5 3 H14 L19 8 V21 H5 Z M14 3 V8 H19",
            "star" => "M12 3 L14.8 8.8 L21.2 9.7 L16.6 14.2 L17.7 20.6 L12 17.6 L6.3 20.6 L7.4 14.2 L2.8 9.7 L9.2 8.8 Z",
            "recent" or "clock" => "M12 3 A9 9 0 1 1 11.99 3 M12 7 V12 L16 14",
            "rules" or "sparkles" or "bolt" => "M13 2 L4 14 H11 L10 22 L20 9 H13 Z",
            "duplicate" or "duplicates" => "M4 8 V4 A1 1 0 0 1 5 3 H15 V7 M9 7 H19 A1 1 0 0 1 20 8 V20 A1 1 0 0 1 19 21 H9 A1 1 0 0 1 8 20 V8 A1 1 0 0 1 9 7 Z",
            "search" => "M10.5 3 A7.5 7.5 0 1 1 10.49 3 M16 16 L21 21",
            "list" => "M4 6 H20 M4 12 H20 M4 18 H20",
            "grid" => "M4 4 H9 V9 H4 Z M15 4 H20 V9 H15 Z M4 15 H9 V20 H4 Z M15 15 H20 V20 H15 Z",
            "panel" => "M3 4 H21 V20 H3 Z M14 4 V20 M8 4 V20",
            "shield" => "M12 3 C9 5 6 6 3 6 V11 C3 17 7 20 12 22 C17 20 21 17 21 11 V6 C18 6 15 5 12 3 Z M8 12 L11 15 L16 9",
            "plus" => "M12 5 V19 M5 12 H19",
            "arrow" or "arrow-right" => "M4 12 H20 M14 6 L20 12 L14 18",
            "close" => "M6 6 L18 18 M18 6 L6 18",
            "minimize" or "minus" => "M5 12 H19",
            "maximize" => "M5 5 H19 V19 H5 Z",
            "check" => "M5 12 L10 17 L20 6",
            "trash" => "M4 6 H20 M9 6 V3 H15 V6 M6 6 L7 21 H17 L18 6 M10 10 V17 M14 10 V17",
            "edit" => "M14 4 L20 10 M3 21 L5 14 L16 3 Q18 1 21 4 Q23 6 21 8 L10 19 Z",
            "history" or "database" => "M4 6 C4 1 20 1 20 6 C20 11 4 11 4 6 M4 6 V18 C4 23 20 23 20 18 V6 M4 12 C4 17 20 17 20 12",
            "settings" => "M12 3 V5 M12 19 V21 M3 12 H5 M19 12 H21 M6 6 L7 7 M17 17 L18 18 M6 18 L7 17 M17 7 L18 6 M12 7 A5 5 0 1 1 11.99 7",
            "refresh" => "M20 7 V3 M20 7 H16 M20 7 A9 9 0 1 0 21 14",
            "pin" => "M8 3 H16 L15 10 L19 14 H5 L9 10 Z M12 14 V22",
            "bell" => "M6 10 C6 3 18 3 18 10 V16 L21 19 H3 L6 16 Z M10 22 H14",
            "download" => "M12 3 V15 M7 10 L12 15 L17 10 M4 15 V21 H20 V15",
            "copy" => "M8 8 H20 V21 H8 Z M4 16 H2 V3 H15 V5",
            "more" => "M4 12 H4.1 M12 12 H12.1 M20 12 H20.1",
            "chevron" => "M6 9 L12 15 L18 9",
            "chevron-right" => "M9 6 L15 12 L9 18",
            "target" => "M12 3 A9 9 0 1 1 11.99 3 M12 7 A5 5 0 1 1 11.99 7 M12 11 A1 1 0 1 1 11.99 11",
            _ => "M5 5 H19 V19 H5 Z"
        };
        string referenceName = name switch { "location" => "locations", "panel" => "inspector", "duplicate" => "duplicates", _ => name };
        if (FileReferenceIcons.Paths.TryGetValue(referenceName, out string? referencePath)) path = referencePath;
        var shape = new System.Windows.Shapes.Path { Data = Geometry.Parse(path), Stroke = foreground ?? Muted,
            StrokeThickness = name switch { "more" => 3.5, "shield" => 2.2, _ => 2 }, StrokeLineJoin = PenLineJoin.Round,
            StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, Stretch = Stretch.None };
        if (bindToTheme) SetThemeBrush(shape, System.Windows.Shapes.Shape.StrokeProperty, foreground ?? Muted);
        var canvas = new Canvas { Width = 24, Height = 24 }; canvas.Children.Add(shape);
        return new Viewbox { Width = size, Height = size, Child = canvas, Stretch = Stretch.Uniform };
    }

    internal static Border Card(UIElement content, Brush? background = null)
    {
        var card = new Border
        {
            Child = content, BorderThickness = new Thickness(1),
            Padding = new Thickness(16), Margin = new Thickness(0, 0, 0, 12)
        };
        SetThemeBrush(card, Border.BackgroundProperty, background ?? Brush("#FFFFFF"));
        SetThemeBrush(card, Border.BorderBrushProperty, Brush("#EEE8DF"));
        card.SetResourceReference(Border.CornerRadiusProperty, "Files.Radius.16");
        card.SetResourceReference(UIElement.EffectProperty, "Files.CardShadow");
        return card;
    }

    internal static ComboBox Choice(IEnumerable<string> choices, int selected = 0)
    {
        var combo = new ComboBox
        {
            ItemsSource = choices.ToArray(), SelectedIndex = selected, MinHeight = 31,
            Margin = new Thickness(0, 3, 7, 7), Padding = new Thickness(8, 6, 8, 6), MinWidth = 90, FontFamily = DesignFont
        };
        return combo;
    }

    internal static void Field(Panel panel, string label, UIElement control)
    {
        panel.Children.Add(Text(label, 12, Muted));
        panel.Children.Add(control);
    }

    internal static ScrollViewer Scroll(UIElement content) => new()
    {
        Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
    };

    private static SolidColorBrush OriginalBrush(string value)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(value));
        brush.Freeze();
        return brush;
    }
    internal static UIElement Mascot(double size)
    {
        var drawing = new DrawingGroup();
        using (DrawingContext context = drawing.Open())
        {
            context.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, 64, 64));
            var outline = new Pen(OriginalBrush("#5C4940"), 2.5);
            foreach (double x in new[] { 16d, 48d }) { context.DrawEllipse(OriginalBrush("#E8A57B"), null, new Point(x, 18), 8, 8); context.DrawEllipse(OriginalBrush("#F7CBB2"), null, new Point(x, 18), 4.5, 4.5); }
            context.DrawRoundedRectangle(OriginalBrush("#FFFDF9"), outline, new Rect(8, 14, 48, 42), 22, 22);
            context.DrawGeometry(OriginalBrush("#F0B289"), null, Geometry.Parse("M18 15 C24 14 40 14 46 15 C44 24 38 26 32 26 C26 26 20 24 18 15 Z"));
            foreach (double x in new[] { 17d, 47d }) context.DrawEllipse(OriginalBrush("#BFF99B93"), null, new Point(x, 38), 4.5, 2.8);
            foreach (double x in new[] { 23d, 41d }) { context.DrawEllipse(Ink, null, new Point(x, 33), 3, 3); context.DrawEllipse(Brushes.White, null, new Point(x - 1, 32), 1, 1); }
            context.DrawGeometry(null, new Pen(OriginalBrush("#5C4940"), 2.2) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, Geometry.Parse("M28 37 Q30 40 32 37 Q34 40 36 37"));
            foreach (double x in new[] { 25d, 39d }) context.DrawEllipse(OriginalBrush("#FFFDF9"), new Pen(OriginalBrush("#5C4940"), 2), new Point(x, 48), 3.5, 3.5);
        }
        drawing.Freeze();
        var image = new Image { Source = new DrawingImage(drawing), Width = size, Height = size, Stretch = Stretch.Uniform };
        return new Border { Background = PaleCaramel, CornerRadius = new CornerRadius(size / 2), Width = size, Height = size, Child = image };
    }

    internal static string Size(long bytes)
    {
        if (bytes >= 1024L * 1024 * 1024) return (bytes / (1024d * 1024 * 1024)).ToString("0.##", CultureInfo.CurrentCulture) + " GB";
        if (bytes >= 1024L * 1024) return (bytes / (1024d * 1024)).ToString("0.##", CultureInfo.CurrentCulture) + " MB";
        if (bytes >= 1024) return (bytes / 1024d).ToString("0.##", CultureInfo.CurrentCulture) + " KB";
        return bytes + " B";
    }

    internal static string? PickFolder(Window owner, string title)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = title, Multiselect = false };
        bool? accepted = owner is DesktopFolderWindow { IsDesktopAttached: true }
            ? dialog.ShowDialog() : dialog.ShowDialog(owner);
        return accepted == true ? dialog.FolderName : null;
    }

    /// <summary>在同一收纳入口选择文件或文件夹，选择器取消时不调用收纳回调。</summary>
    internal static void ShowIntakeSourceMenu(Window owner, FrameworkElement anchor, Action<string[], bool> selected)
    {
        ContextMenu menu = CreateIntakeSourceMenu(() =>
        {
            var picker = new Microsoft.Win32.OpenFileDialog { Title = "选择要收纳的文件", Multiselect = true, CheckFileExists = true };
            if (picker.ShowDialog(owner) == true) selected(picker.FileNames, false);
        }, () =>
        {
            var picker = new Microsoft.Win32.OpenFolderDialog { Title = "选择要收纳的文件夹", Multiselect = true };
            if (picker.ShowDialog(owner) == true) selected(picker.FolderNames, true);
        });
        menu.PlacementTarget = anchor;
        menu.Placement = PlacementMode.Bottom;
        menu.VerticalOffset = 4;
        menu.IsOpen = true;
    }

    /// <summary>原生来源菜单分别派发文件和目录选择，不改变调用方的收纳模式。</summary>
    internal static ContextMenu CreateIntakeSourceMenu(Action pickFiles, Action pickFolders)
    {
        var menu = new ContextMenu { FontFamily = DesignFont, MinWidth = 210 };
        menu.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/Tuantuan;component/Files/Shared/Styles/FileVisuals.xaml", UriKind.Relative) });
        menu.SetResourceReference(FrameworkElement.StyleProperty, "Files.IntakeMenu");
        var files = new MenuItem { Header = "选择文件…", Icon = Icon("copy"), ToolTip = "选择一个或多个文件" };
        var folders = new MenuItem { Header = "选择文件夹…", Icon = Icon("folder"), ToolTip = "收纳文件夹内的文件，可选择是否包含子文件夹" };
        files.SetResourceReference(FrameworkElement.StyleProperty, "Files.IntakeMenuItem");
        folders.SetResourceReference(FrameworkElement.StyleProperty, "Files.IntakeMenuItem");
        files.Click += (_, _) => { menu.IsOpen = false; pickFiles(); };
        folders.Click += (_, _) => { menu.IsOpen = false; pickFolders(); };
        menu.Items.Add(files); menu.Items.Add(folders);
        return menu;
    }

    internal static bool Confirm(Window owner, string title, string message)
    {
        var form = new FileForm(owner, title);
        form.Fields.Children.Add(Text(message, 13, Muted));
        return form.ShowDialog() == true;
    }

    internal static string? Prompt(Window owner, string title, string label, string initial = "")
    {
        var form = new FileForm(owner, title);
        TextBox input = form.AddText(label, initial);
        form.Validate = () => !string.IsNullOrWhiteSpace(input.Text) ? null : "请填写内容。";
        return form.ShowDialog() == true ? input.Text.Trim() : null;
    }

    internal static void ShowText(Window owner, string title, string text)
    {
        var dialog = new FileForm(owner, title) { Width = 760, Height = 570 };
        TextBox body = dialog.AddText("可选择并复制以下内容", text, true);
        body.IsReadOnly = true;
        body.Height = 390;
        dialog.ShowDialog();
    }
}
