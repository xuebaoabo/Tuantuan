using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Effects;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using TactileUI.Wpf;
using Tuantuan.Desktop;
using Tuantuan.Pet;
using Path = System.Windows.Shapes.Path;

namespace Tuantuan.Features;

/// <summary>可激活输入且跟随主题的独立卡片；角色位于正文面板右下角，并避让操作控件。</summary>
internal class CardWindow : Window
{
    private const string ShortcutHelp = "Ctrl+K  搜索已有功能和操作\nCtrl+1  备忘\nCtrl+2  待办\nCtrl+3  提醒\nCtrl+,  设置\nF1  查看此帮助\n\n以上快捷键只在团团具有焦点时生效。\n全局快捷键可在设置 → 快捷键中查看、修改或停用，支持备忘、待办、提醒和 AI 消耗。";
    private const double PetDecorationMinimumHeight = 400;
    private readonly DockPanel _header = new() { LastChildFill = true, Background = Brushes.Transparent };
    private readonly Button _pinButton;
    private readonly Image _petDecoration;
    private readonly string _defaultPetImageName;
    private readonly bool _hasPetDecoration;
    private readonly DispatcherTimer _successTimer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(2500) };
    private readonly TextBlock _successText;
    private readonly Border _successToast;
    private readonly Canvas _successLayer;
    private readonly TranslateTransform _successOffset = new();
    private bool _isClosed;
    private bool _isEditing;

    internal CardWindow(string title, string subtitle, string accentHex, double width = 340, double height = 430)
    {
        Title = $"团团 · {title}";
        Width = width;
        Height = height;
        MinWidth = 320;
        MinHeight = 300;
        FontFamily = new FontFamily("Microsoft YaHei UI, Segoe UI");
        FontSize = 12;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.CanResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ShowInTaskbar = true;
        UseLayoutRounding = true;
        SnapsToDevicePixels = true;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
        TextOptions.SetTextRenderingMode(this, TextRenderingMode.ClearType);
        RenderOptions.SetClearTypeHint(this, ClearTypeHint.Enabled);
        if (Application.Current.TryFindResource("CompanionControl") is null)
        {
            Resources.MergedDictionaries.Add(new ResourceDictionary
            {
                Source = new Uri("/Tuantuan;component/Resources/Styles.xaml", UriKind.Relative)
            });
        }

        SystemSkin.RegisterCard(this, title, accentHex);
        SetResourceReference(BorderBrushProperty, "WindowBorderBrush");
        BorderThickness = new Thickness(1);

        bool hasSubtitle = !string.IsNullOrWhiteSpace(subtitle);
        var shell = new Grid { Margin = new Thickness(14) };
        shell.RowDefinitions.Add(new RowDefinition { Height = new GridLength(hasSubtitle ? 27 : 44) });
        shell.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        shell.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Content = shell;

        DockPanel header = _header;
        header.MouseLeftButtonDown += (_, e) =>
        {
            DependencyObject? source = e.OriginalSource as DependencyObject;
            while (source is not null && source != header && source is not ButtonBase)
                source = VisualTreeHelper.GetParent(source);
            if (source is not ButtonBase && e.LeftButton == MouseButtonState.Pressed)
            {
                DragMove();
            }
        };
        var closeButton = CreateIconButton("M4,4 L16,16 M16,4 L4,16", "关闭卡片", Close);
        DockPanel.SetDock(closeButton, Dock.Right);
        header.Children.Add(closeButton);
        _pinButton = CreateIconButton("M6,3 L14,3 M7,3 L7,9 L4,13 L16,13 L13,9 L13,3 M10,13 L10,19", "固定在最前", ToggleWindowPin);
        DockPanel.SetDock(_pinButton, Dock.Right);
        header.Children.Add(_pinButton);
        Button commandButton = CreateIconButton("M14,8 A6,6 0 1 1 2,8 A6,6 0 1 1 14,8 M12,12 L18,18", "搜索功能与操作（Ctrl+K）", () =>
        {
            if (Application.Current is App app) app.OpenLocalCommandPanel(this);
        });
        DockPanel.SetDock(commandButton, Dock.Right);
        header.Children.Add(commandButton);
        var heading = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var headingIcon = new Path
        {
            Data = Geometry.Parse("M8,14 C5,17 5,21 9,21 C11,21 11,20 12,20 C13,20 13,21 15,21 C19,21 19,17 16,14 C14,11 10,11 8,14 Z M6,7 A2.2,3 0 1 0 6.01,7 Z M11,3 A2.1,2.8 0 1 0 11.01,3 Z M17,5 A2.1,2.8 0 1 0 17.01,5 Z M21,10 A1.9,2.4 0 1 0 21.01,10 Z"),
            Width = 19, Height = 19, Stretch = Stretch.Uniform, Margin = new Thickness(0, 0, 8, 0)
        };
        headingIcon.SetResourceReference(Path.FillProperty, "AccentBrush");
        heading.Children.Add(headingIcon);
        var headingText = new TextBlock { Text = title, FontSize = 17, FontWeight = FontWeights.SemiBold };
        headingText.SetResourceReference(TextBlock.ForegroundProperty, "HeaderInkBrush");
        heading.Children.Add(headingText);
        header.Children.Add(heading);
        shell.Children.Add(header);
        var subtitleText = new TextBlock
        {
            Text = subtitle, FontSize = 11, LineHeight = 15,
            TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 4, 0, 13),
            Visibility = hasSubtitle ? Visibility.Visible : Visibility.Collapsed
        };
        subtitleText.SetResourceReference(TextBlock.ForegroundProperty, "LabelBrush");
        Grid.SetRow(subtitleText, 1);
        shell.Children.Add(subtitleText);

        _hasPetDecoration = title is "备忘" or "待办" or "提醒" or "聊天" or "翻译";
        Body = new Grid();
        var innerContent = new Grid();
        innerContent.Children.Add(Body);
        var inner = new Grid();
        // 此处为样式玻璃：保持现有不透明原生窗口承载，不模糊文字或输入区域。
        var panelBorder = new SurfaceCard
        {
            Name = "FeatureSurface", CornerRadius = new CornerRadius(11), Content = innerContent,
            BorderThickness = new Thickness(1), Padding = new Thickness(0), HoverGlowEnabled = false,
            HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch,
            BackdropMode = BackdropMode.StyleGlass
        };
        panelBorder.SetResourceReference(BackgroundProperty, "PanelSurfaceBrush");
        panelBorder.SetResourceReference(BorderBrushProperty, "PanelBorderBrush");
        inner.Children.Add(panelBorder);
        Grid.SetRow(inner, 2);
        shell.Children.Add(inner);

        // Canvas 的期望尺寸为零；提示覆盖卡片顶部，不挤压或拦截正文控件。
        _successText = new TextBlock
        {
            FontSize = 12, TextWrapping = TextWrapping.Wrap,
            TextTrimming = TextTrimming.CharacterEllipsis, MaxHeight = 58, VerticalAlignment = VerticalAlignment.Center
        };
        _successText.SetResourceReference(TextBlock.ForegroundProperty, "SuccessForegroundBrush");
        var successContent = new Grid();
        successContent.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        successContent.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        successContent.Children.Add(BindBrush(new TextBlock
        {
            Text = "✓", FontSize = 15,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 9, 0)
        }, TextBlock.ForegroundProperty, "SuccessIconBrush"));
        Grid.SetColumn(_successText, 1);
        successContent.Children.Add(_successText);
        _successToast = new Border
        {
            Name = "SuccessToast", Visibility = Visibility.Collapsed, IsHitTestVisible = false, Focusable = false,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(9), Padding = new Thickness(13, 9, 13, 9),
            Child = successContent, RenderTransform = _successOffset,
            Effect = new DropShadowEffect { BlurRadius = 10, ShadowDepth = 2, Opacity = 0.12, Color = Color.FromRgb(70, 105, 87) }
        };
        _successToast.SetResourceReference(Border.BackgroundProperty, "SuccessBackgroundBrush");
        _successToast.SetResourceReference(Border.BorderBrushProperty, "SuccessBorderBrush");
        _successLayer = new Canvas { Name = "SuccessToastLayer", Visibility = Visibility.Collapsed, IsHitTestVisible = false };
        _successLayer.Children.Add(_successToast);
        Canvas.SetTop(_successToast, 10);
        _successLayer.SizeChanged += (_, e) =>
        {
            _successToast.MaxWidth = Math.Max(0, e.NewSize.Width - 24);
            CenterSuccessToast();
        };
        _successToast.SizeChanged += (_, _) => CenterSuccessToast();
        Grid.SetRow(_successLayer, 2);
        Panel.SetZIndex(_successLayer, 10);
        shell.Children.Add(_successLayer);
        _successTimer.Tick += OnSuccessTimerTick;
        Closed += (_, _) =>
        {
            _isClosed = true;
            HideSuccess();
            _successTimer.Tick -= OnSuccessTimerTick;
        };

        StatusText = new TextBlock
        {
            Visibility = Visibility.Collapsed, TextWrapping = TextWrapping.Wrap,
            FontSize = 10, VerticalAlignment = VerticalAlignment.Bottom,
            MaxHeight = 32, TextTrimming = TextTrimming.CharacterEllipsis
        };
        StatusText.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
        innerContent.Children.Add(StatusText);
        _petDecoration = new Image
        {
            Name = "CardPetDecoration", Width = 84, Height = 84, Stretch = Stretch.Uniform,
            IsHitTestVisible = false, Focusable = false, HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 3, 3)
        };
        RenderOptions.SetBitmapScalingMode(_petDecoration, BitmapScalingMode.HighQuality);
        innerContent.Children.Add(_petDecoration);
        SetEditorPresentation(false);
        _defaultPetImageName = title switch
            {
                "备忘" => "hold-note.png",
                "待办" => "hold-list.png",
                "提醒" => "reminder.png",
                "翻译" => "hold-book.png",
                "聊天" => "talking.png",
                _ => "idle.png"
            };
        try
        {
            string imagePath = System.IO.Path.Combine(AppContext.BaseDirectory, "Resources", "Pet", _defaultPetImageName);
            if (File.Exists(imagePath)) _petDecoration.Source = new BitmapImage(new Uri(imagePath));
        }
        catch (Exception exception) when (exception is System.IO.IOException or NotSupportedException)
        {
            _petDecoration.Visibility = Visibility.Collapsed;
        }
        shell.SizeChanged += (_, _) => UpdatePetDecoration(shell.ActualHeight + shell.Margin.Top + shell.Margin.Bottom);
        CardResizeBehavior.Attach(this, cornerRadius: 18);
    }

    /// <summary>派生卡片的白色正文区域；状态与角色安全留白不占用此网格。</summary>
    protected Grid Body { get; }
    protected TextBlock StatusText { get; }

    /// <summary>为支持简洁视图的内容卡片添加切换入口；由应用保留当前编辑器与未提交内容。</summary>
    internal void AddCompactSwitch(Action switchView)
    {
        Button button = CreateIconButton("M3,5 L17,5 M3,10 L13,10 M3,15 L9,15", "简洁显示", () => RunAction(switchView, "无法切换简洁显示"));
        DockPanel.SetDock(button, Dock.Right);
        _header.Children.Insert(_header.Children.Count - 1, button);
    }

    /// <summary>跟随桌宠更新卡片装饰；切换不重建窗口或丢弃正在编辑的内容。</summary>
    internal void ApplyPetAppearance(PetAppearance appearance)
    {
        if (!_hasPetDecoration) return;
        string path = appearance.Id == PetAppearanceCatalog.DefaultId
            ? System.IO.Path.Combine(appearance.AssetDirectory, _defaultPetImageName)
            : appearance.PreviewPath;
        try
        {
            using FileStream stream = File.OpenRead(path);
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.DecodePixelWidth = 168;
            bitmap.StreamSource = stream;
            bitmap.EndInit();
            bitmap.Freeze();
            _petDecoration.Source = bitmap;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException
            or FormatException or System.Runtime.InteropServices.COMException)
        {
            System.Diagnostics.Trace.TraceWarning("Tuantuan card appearance failed: {0}", exception.Message);
            _petDecoration.Source = null;
        }
    }

    /// <summary>编辑或窗口紧凑时收起角落装饰，给正文与操作控件留出空间。</summary>
    protected void SetEditorPresentation(bool isEditing)
    {
        _isEditing = isEditing;
        UpdatePetDecoration(ActualHeight > 0 ? ActualHeight : Height);
    }

    private void UpdatePetDecoration(double height)
    {
        bool showDecoration = _hasPetDecoration && !_isEditing && height >= PetDecorationMinimumHeight;
        _petDecoration.Visibility = showDecoration ? Visibility.Visible : Visibility.Collapsed;
        UpdateContentMargins();
    }

    protected void SetStatus(string text, bool isError = false)
    {
        HideSuccess();
        StatusText.Text = text;
        StatusText.ToolTip = text;
        StatusText.Visibility = string.IsNullOrWhiteSpace(text) ? Visibility.Collapsed : Visibility.Visible;
        StatusText.SetResourceReference(TextBlock.ForegroundProperty, isError ? "ErrorTextBrush" : "MutedBrush");
        UpdateContentMargins();
    }

    /// <summary>顶部显示单条成功反馈，2.5 秒后收起，不占正文空间；复制等旁支操作可保留未保存状态。</summary>
    protected void ShowSuccess(string message, bool clearStatus = true)
    {
        if (_isClosed || string.IsNullOrWhiteSpace(message)) return;
        if (clearStatus) SetStatus("");
        else HideSuccess();
        _successText.Text = message;
        _successToast.Visibility = Visibility.Visible;
        _successLayer.Visibility = Visibility.Visible;
        _successToast.Opacity = 1;
        _successOffset.Y = 0;
        if (PresentationSource.FromVisual(this) is not null && SystemParameters.ClientAreaAnimation && Motion.GetIsEnabled(this))
        {
            var duration = TimeSpan.FromMilliseconds(160);
            _successToast.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, duration) { FillBehavior = FillBehavior.Stop });
            _successOffset.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(-10, 0, duration)
            {
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }, FillBehavior = FillBehavior.Stop
            });
        }
        _successTimer.Start();
    }

    private void OnSuccessTimerTick(object? sender, EventArgs e) => HideSuccess();

    private void CenterSuccessToast() =>
        Canvas.SetLeft(_successToast, Math.Max(0, (_successLayer.ActualWidth - _successToast.ActualWidth) / 2));

    private void HideSuccess()
    {
        _successTimer.Stop();
        _successToast.BeginAnimation(OpacityProperty, null);
        _successOffset.BeginAnimation(TranslateTransform.YProperty, null);
        _successToast.Visibility = Visibility.Collapsed;
        _successLayer.Visibility = Visibility.Collapsed;
    }

    private void UpdateContentMargins()
    {
        bool showDecoration = _petDecoration.Visibility == Visibility.Visible;
        double bottomMargin = 11;
        if (showDecoration) bottomMargin = 91;
        else if (StatusText.Visibility == Visibility.Visible) bottomMargin = 44;
        Body.Margin = new Thickness(11, 11, 11, bottomMargin);
        StatusText.Margin = new Thickness(11, 0, showDecoration ? 95 : 11, 11);
    }

    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.Property != Motion.IsEnabledProperty || !Equals(e.NewValue, false)) return;
        _successToast?.BeginAnimation(OpacityProperty, null);
        _successOffset?.BeginAnimation(TranslateTransform.YProperty, null);
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (Keyboard.FocusedElement is TextBox { Tag: "HotkeyCapture" }) return;
        if (e.Key == Key.F1 && Keyboard.Modifiers == ModifierKeys.None)
        {
            e.Handled = true;
            CompanionDialog.ShowInfo(this, "快捷键", ShortcutHelp);
            return;
        }
        if (Keyboard.Modifiers != ModifierKeys.Control || Application.Current is not App app) return;
        string? feature = e.Key switch
        {
            Key.D1 or Key.NumPad1 => "notes",
            Key.D2 or Key.NumPad2 => "todos",
            Key.D3 or Key.NumPad3 => "reminders",
            Key.OemComma => "settings",
            _ => null
        };
        if (feature is null) return;
        e.Handled = true;
        RunAction(() => app.OpenShortcutFeature(feature), "功能卡片未能打开");
    }

    protected void RunAction(Action action, string failureMessage)
    {
        try { action(); }
        catch (Exception exception)
        {
            SetStatus($"{failureMessage}。{exception.Message}", true);
        }
    }

    protected static SolidColorBrush BrushFromHex(string value) => new((Color)ColorConverter.ConvertFromString(value));

    /// <summary>绑定语义画刷并返回控件，保证已打开页面随主题资源更新。</summary>
    internal static T BindBrush<T>(T element, DependencyProperty property, string resourceKey) where T : FrameworkElement
    {
        element.SetResourceReference(property, resourceKey);
        return element;
    }

    /// <summary>用于列表顶部的单选筛选栏，沿用 Selector 的键盘与选择事件行为。</summary>
    protected static ListBox CreateSegmentedFilter(string[] choices, int selectedIndex)
    {
        var filter = new LiquidSelector
        {
            ItemsSource = choices, SelectedIndex = selectedIndex, SelectionMode = SelectionMode.Single,
            FontFamily = new FontFamily("Microsoft YaHei UI"), FontSize = 11,
            Padding = new Thickness(0), BorderThickness = new Thickness(0), Background = Brushes.Transparent
        };
        filter.SetResourceReference(ForegroundProperty, "InkBrush");
        filter.SetResourceReference(ItemsControl.ItemContainerStyleProperty, "SegmentedFilterItem");
        return filter;
    }

    /// <summary>创建同一笔画风格的轻量功能图标，不使用彩色表情字符。</summary>
    protected static Path CreateGlyph(string geometry, string color, double size = 18) => new()
    {
        Data = Geometry.Parse(geometry), Stroke = BrushFromHex(color), StrokeThickness = 1.25,
        StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round,
        Stretch = Stretch.Uniform, Width = size, Height = size, IsHitTestVisible = false
    };

    protected static Button CreateButton(string caption, Action action, bool primary = false)
    {
        var button = new Button { Content = caption, Margin = new Thickness(0, 0, 5, 0) };
        if (primary) button.SetResourceReference(StyleProperty, "PrimaryButton");
        button.Click += (_, _) => action();
        return button;
    }

    protected static TextBlock CreateLabel(string text) => BindBrush(new TextBlock
    {
        Text = text, FontSize = 11, Margin = new Thickness(0, 11, 0, 5)
    }, TextBlock.ForegroundProperty, "LabelBrush");

    protected static TextBox CreateTextBox(string label, bool multiline = false)
    {
        var textBox = new TextBox
        {
            ToolTip = label, AcceptsReturn = multiline, TextWrapping = multiline ? TextWrapping.Wrap : TextWrapping.NoWrap,
            VerticalContentAlignment = multiline ? VerticalAlignment.Top : VerticalAlignment.Center,
            VerticalScrollBarVisibility = multiline ? ScrollBarVisibility.Auto : ScrollBarVisibility.Hidden
        };
        System.Windows.Automation.AutomationProperties.SetName(textBox, label);
        InputMethod.SetIsInputMethodEnabled(textBox, true);
        return textBox;
    }

    private static Button CreateIconButton(string geometry, string title, Action action)
    {
        var button = new Button
        {
            Width = 26, Height = 26, MinHeight = 0, Padding = new Thickness(6), Margin = new Thickness(2, 0, 0, 0),
            Background = Brushes.Transparent, BorderThickness = new Thickness(0), ToolTip = title,
            Content = BindBrush(new Path { Data = Geometry.Parse(geometry), StrokeThickness = 1.5, Width = 14, Height = 14, Stretch = Stretch.Uniform }, Path.StrokeProperty, "WindowIconBrush")
        };
        button.SetResourceReference(StyleProperty, "IconButton");
        System.Windows.Automation.AutomationProperties.SetName(button, title);
        button.Click += (_, e) => { e.Handled = true; action(); };
        return button;
    }

    private void ToggleWindowPin()
    {
        Topmost = !Topmost;
        if (Topmost) _pinButton.SetResourceReference(BackgroundProperty, "AccentSoftBrush");
        else _pinButton.Background = Brushes.Transparent;
        _pinButton.ToolTip = Topmost ? "取消固定在最前" : "固定在最前";
    }
}
