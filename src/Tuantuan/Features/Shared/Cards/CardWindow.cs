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
    private static readonly DependencyProperty CompactThemeBackgroundProperty = DependencyProperty.Register(
        "CompactThemeBackground", typeof(Brush), typeof(CardWindow),
        new PropertyMetadata(null, (source, _) => ((CardWindow)source).RefreshCompactBackground()));
    private readonly DockPanel _header;
    private readonly Button? _pinButton;
    private readonly ContextMenu? _compactMenu;
    private readonly MenuItem? _compactPinMenuItem;
    private readonly TextBlock? _compactSummary;
    private readonly Image _petDecoration;
    private readonly string _defaultPetImageName;
    private readonly bool _hasPetDecoration;
    private readonly bool _hasCompactChrome;
    private readonly Border? _compactBackground;
    private ResourceDictionary? _compactAppearanceResources;
    private string? _compactBackgroundHex;
    private double _compactBackgroundOpacity = 1;
    private readonly DispatcherTimer _successTimer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(2500) };
    private readonly TextBlock _successText;
    private readonly Border _successToast;
    private readonly Canvas _successLayer;
    private readonly TranslateTransform _successOffset;
    private bool _isClosed;
    private bool _isEditing;

    internal CardWindow(string title, string subtitle, string accentHex, double width = 340, double height = 430, bool compactChrome = false)
    {
        _hasCompactChrome = compactChrome;
        Title = $"团团 · {title}";
        Width = width;
        Height = height;
        MinWidth = 320;
        MinHeight = 300;
        FontFamily = new FontFamily("Microsoft YaHei UI, Segoe UI");
        FontSize = 12;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = compactChrome;
        ResizeMode = ResizeMode.CanResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ShowInTaskbar = title is not ("备忘" or "待办" or "提醒");
        UseLayoutRounding = true;
        SnapsToDevicePixels = true;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
        TextOptions.SetTextRenderingMode(this, compactChrome ? TextRenderingMode.Grayscale : TextRenderingMode.ClearType);
        RenderOptions.SetClearTypeHint(this, compactChrome ? ClearTypeHint.Auto : ClearTypeHint.Enabled);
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

        var view = new CardShell();
        Grid shell = view.Shell;
        view.Content = null;
        if (compactChrome) Content = view.CompactBackground;
        else
        {
            view.CompactBackground.Child = null;
            Content = shell;
        }
        _header = view.HeaderPanel;
        Body = view.BodyPanel;
        StatusText = view.StatusLabel;
        _petDecoration = view.CardPetDecoration;
        _successText = view.SuccessText;
        _successToast = view.SuccessToast;
        _successLayer = view.SuccessToastLayer;
        _successOffset = view.SuccessOffset;
        _hasPetDecoration = title is "备忘" or "待办" or "提醒" or "聊天" or "翻译";
        bool hasSubtitle = !string.IsNullOrWhiteSpace(subtitle);
        view.HeadingText.Text = title;
        view.SubtitleText.Text = subtitle;
        view.SubtitleText.Visibility = hasSubtitle ? Visibility.Visible : Visibility.Collapsed;
        view.HeaderRow.Height = new GridLength(compactChrome ? 26 : hasSubtitle ? 27 : 44);
        _header.MouseLeftButtonDown += (_, e) =>
        {
            DependencyObject? source = e.OriginalSource as DependencyObject;
            while (source is not null && source != _header && source is not ButtonBase)
                source = VisualTreeHelper.GetParent(source);
            if (source is not ButtonBase && e.LeftButton == MouseButtonState.Pressed) DragMove();
        };
        if (compactChrome)
        {
            Background = Brushes.Transparent;
            BorderThickness = new Thickness(0);
            _compactBackground = view.CompactBackground;
            _compactBackground.Name = "CompactCardBackground";
            _compactBackground.BorderThickness = new Thickness(1);
            _compactBackground.SetResourceReference(Border.BorderBrushProperty, "WindowBorderBrush");
            SetResourceReference(CompactThemeBackgroundProperty, "WindowBackgroundBrush");
            RefreshCompactBackground();
            shell.Margin = new Thickness(8);
            view.HeadingText.FontSize = 13;
            view.HeadingIcon.Width = view.HeadingIcon.Height = 14;
            view.HeadingIcon.Margin = new Thickness(0, 0, 5, 0);
            view.FeatureSurface.Content = null;
            view.Inner.Children.Clear();
            view.Inner.Name = "FeatureSurface";
            view.Inner.Children.Add(view.InnerContent);
            _header.Children.Remove(view.CloseButton);
            _header.Children.Remove(view.PinButton);
            _header.Children.Remove(view.CommandButton);
            view.MoreButton.Visibility = Visibility.Visible;
            _compactSummary = view.CompactSummary;
            _compactMenu = new ContextMenu();
            _compactPinMenuItem = new MenuItem { Header = "固定在最前", IsCheckable = true, IsChecked = Topmost };
            _compactPinMenuItem.Click += (_, _) => ToggleWindowPin();
            _compactMenu.Items.Add(_compactPinMenuItem);
            var searchMenuItem = new MenuItem { Header = "搜索功能与操作", InputGestureText = "Ctrl+K" };
            searchMenuItem.Click += (_, _) =>
            {
                if (Application.Current is App app) app.OpenLocalCommandPanel(this);
            };
            _compactMenu.Items.Add(searchMenuItem);
            _compactMenu.Items.Add(new Separator());
            var closeMenuItem = new MenuItem { Header = "关闭卡片" };
            closeMenuItem.Click += (_, _) => Close();
            _compactMenu.Items.Add(closeMenuItem);
            _compactMenu.Opened += (_, _) => _compactPinMenuItem.IsChecked = Topmost;
            _compactMenu.PlacementTarget = view.MoreButton;
            view.MoreButton.ContextMenu = _compactMenu;
            view.MoreButton.Click += (_, e) => { e.Handled = true; _compactMenu.Placement = PlacementMode.Bottom; _compactMenu.IsOpen = true; };
            _header.ContextMenu = _compactMenu;
            _header.ContextMenuOpening += (_, e) => _compactMenu.Placement =
                e.CursorLeft < 0 && e.CursorTop < 0 ? PlacementMode.Bottom : PlacementMode.MousePoint;
        }
        else
        {
            _header.Children.Remove(view.MoreButton);
            _pinButton = view.PinButton;
            view.CloseButton.Click += (_, e) => { e.Handled = true; Close(); };
            view.PinButton.Click += (_, e) => { e.Handled = true; ToggleWindowPin(); };
            view.CommandButton.Click += (_, e) =>
            {
                e.Handled = true;
                if (Application.Current is App app) app.OpenLocalCommandPanel(this);
            };
        }
        _successLayer.SizeChanged += (_, e) =>
        {
            _successToast.MaxWidth = Math.Max(0, e.NewSize.Width - 24);
            CenterSuccessToast();
        };
        _successToast.SizeChanged += (_, _) => CenterSuccessToast();
        _successTimer.Tick += OnSuccessTimerTick;
        Closed += (_, _) =>
        {
            _isClosed = true;
            HideSuccess();
            _successTimer.Tick -= OnSuccessTimerTick;
        };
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
        CardResizeBehavior.Attach(this, cornerRadius: compactChrome ? 12 : 18, resizeStarted: OnCardResizeStarted);
    }

    /// <summary>派生卡片的白色正文区域；状态与角色安全留白不占用此网格。</summary>
    protected Grid Body { get; }
    protected TextBlock StatusText { get; }

    /// <summary>通知派生卡片用户开始手动调整窗口尺寸。</summary>
    protected virtual void OnCardResizeStarted() { }

    /// <summary>仅改变当前紧凑卡片的背景和配套文字颜色；透明度不作用于窗口、文字或操作控件。</summary>
    protected void ApplyCompactAppearance(CompactCardAppearance appearance)
    {
        if (_compactBackground is null) return;
        CompactCardAppearance normalizedAppearance = appearance.Normalize();
        bool changesColor = normalizedAppearance.BackgroundHex != _compactBackgroundHex;
        _compactBackgroundHex = normalizedAppearance.BackgroundHex;
        _compactBackgroundOpacity = normalizedAppearance.BackgroundOpacity;
        // 拖动透明度滑块时只重画背景，不重复替换正文和菜单的整套资源。
        if (changesColor)
        {
            if (_compactAppearanceResources is not null)
            {
                Resources.MergedDictionaries.Remove(_compactAppearanceResources);
                _compactAppearanceResources = null;
            }
            if (_compactBackgroundHex is not null)
            {
                Color background = (Color)ColorConverter.ConvertFromString(_compactBackgroundHex);
                _compactAppearanceResources = CreateCompactPalette(background);
                Resources.MergedDictionaries.Add(_compactAppearanceResources);
            }
            // Tactile 使用窗口内的显式语义色映射；同步当前卡片即可，不能切换应用的全局主题。
            foreach ((string tactileKey, string hostKey) in new[]
            {
                ("Tactile.SurfaceBrush", "SurfaceBrush"), ("Tactile.InputBrush", "InputSurfaceBrush"),
                ("Tactile.ForegroundBrush", "InkBrush"), ("Tactile.MutedBrush", "MutedBrush"),
                ("Tactile.AccentBrush", "AccentBrush"), ("Tactile.BorderBrush", "InputBorderBrush"),
                ("Tactile.SelectionBrush", "AccentSoftBrush")
            })
            {
                if (TryFindResource(hostKey) is Brush brush) Resources[tactileKey] = brush;
            }
        }
        RefreshCompactBackground();
    }

    private void RefreshCompactBackground()
    {
        if (_compactBackground is null) return;
        Brush sourceBrush = _compactBackgroundHex is null
            ? (Brush?)GetValue(CompactThemeBackgroundProperty) ?? Brushes.White
            : BrushFromHex(_compactBackgroundHex);
        Brush background = sourceBrush.CloneCurrentValue();
        background.Opacity *= _compactBackgroundOpacity;
        background.Freeze();
        _compactBackground.Background = background;
    }

    private static ResourceDictionary CreateCompactPalette(Color background)
    {
        // 根据相对亮度选择对比度更高的文字；不推断透明背景后方桌面的实际颜色。
        double luminance = GetRelativeLuminance(background);
        Color darkInk = Color.FromRgb(28, 36, 44);
        Color lightInk = Color.FromRgb(248, 250, 252);
        double darkContrast = (luminance + 0.05) / (GetRelativeLuminance(darkInk) + 0.05);
        double lightContrast = (GetRelativeLuminance(lightInk) + 0.05) / (luminance + 0.05);
        bool usesLightText = lightContrast > darkContrast;
        var palette = new ResourceDictionary();
        SetBrush(usesLightText ? lightInk : darkInk,
            "InkBrush", "HeaderInkBrush", "MutedBrush", "LabelBrush", "SecondaryInkBrush", "SubtleInkBrush",
            "CompletedTextBrush", "EmptyStateBrush", "WindowIconBrush", "ListHeadingBrush", "AccentBrush",
            "TodoCheckBorderBrush", "CheckFocusBrush", "InputFocusBrush", "ComboForegroundBrush", "ComboChevronBrush",
            "TooltipForegroundBrush");
        SetBrush(usesLightText ? Color.FromRgb(42, 53, 64) : Color.FromRgb(246, 249, 251),
            "SurfaceBrush", "InputSurfaceBrush", "GroupSidebarBrush", "TooltipSurfaceBrush", "ComboSurfaceBrush");
        SetBrush(usesLightText ? Color.FromRgb(64, 80, 92) : Color.FromRgb(219, 231, 237),
            "SurfaceHoverBrush", "SurfacePressedBrush", "AccentSoftBrush", "InputSelectionBrush");
        SetBrush(usesLightText ? Color.FromRgb(129, 145, 155) : Color.FromRgb(128, 146, 159),
            "InputBorderBrush", "GroupSidebarBorderBrush", "TooltipBorderBrush", "AccentLineBrush", "LineBrush",
            "ScrollThumbBrush", "ScrollThumbHoverBrush");
        SetBrush(usesLightText ? darkInk : lightInk, "CheckmarkBrush");
        Color borderInk = usesLightText ? lightInk : darkInk;
        SetBrush(Color.FromArgb(50, borderInk.R, borderInk.G, borderInk.B), "WindowBorderBrush");
        return palette;

        void SetBrush(Color color, params string[] resourceKeyArray)
        {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            foreach (string resourceKey in resourceKeyArray) palette[resourceKey] = brush;
        }
    }

    private static double GetRelativeLuminance(Color color)
    {
        return 0.2126 * ToLinear(color.R) + 0.7152 * ToLinear(color.G) + 0.0722 * ToLinear(color.B);

        static double ToLinear(byte channel)
        {
            double value = channel / 255.0;
            return value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
        }
    }

    /// <summary>为支持简洁视图的内容卡片添加切换入口；由应用保留当前编辑器与未提交内容。</summary>
    internal void AddCompactSwitch(Action switchView)
    {
        AddHeaderButton("M3,5 L17,5 M3,10 L13,10 M3,15 L9,15", "简洁显示", () => RunAction(switchView, "无法切换简洁显示"));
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

    /// <summary>在标题右侧添加图标操作，并沿用当前卡片的标题栏尺寸。</summary>
    protected Button AddHeaderButton(string geometry, string title, Action action)
    {
        Button button = CreateIconButton(geometry, title, action);
        DockPanel.SetDock(button, Dock.Right);
        _header.Children.Insert(_header.Children.Count - 1, button);
        return button;
    }

    /// <summary>更新紧凑标题中的简短摘要；空文本时隐藏。</summary>
    protected void SetCompactSummary(string text, string toolTip)
    {
        if (_compactSummary is null) return;
        _compactSummary.Text = text;
        _compactSummary.ToolTip = toolTip;
        _compactSummary.Visibility = string.IsNullOrWhiteSpace(text) ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>在紧凑卡片的更多菜单顶部添加功能操作。</summary>
    protected MenuItem AddCompactMenuAction(string title, Action action)
    {
        if (_compactMenu is null) throw new InvalidOperationException("只有紧凑卡片支持更多操作菜单。");
        var menuItem = new MenuItem { Header = title };
        menuItem.Click += (_, _) => action();
        _compactMenu.Items.Insert(0, menuItem);
        return menuItem;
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
        double contentMargin = _hasCompactChrome ? 2 : 11;
        double topMargin = _hasCompactChrome ? 4 : contentMargin;
        double bottomMargin = contentMargin;
        if (showDecoration) bottomMargin = 91;
        else if (StatusText.Visibility == Visibility.Visible) bottomMargin = 44;
        Body.Margin = new Thickness(contentMargin, topMargin, contentMargin, bottomMargin);
        StatusText.Margin = new Thickness(contentMargin, 0, showDecoration ? 95 : contentMargin, contentMargin);
    }

    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.Property == TopmostProperty && _compactPinMenuItem is not null)
            _compactPinMenuItem.IsChecked = Topmost;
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

    private Button CreateIconButton(string geometry, string title, Action action)
    {
        double buttonSize = _hasCompactChrome ? 24 : 26;
        double glyphSize = _hasCompactChrome ? 13 : 14;
        var button = new Button
        {
            Width = buttonSize, Height = buttonSize, MinHeight = 0,
            Padding = new Thickness(_hasCompactChrome ? 5 : 6), Margin = new Thickness(_hasCompactChrome ? 1 : 2, 0, 0, 0),
            Background = Brushes.Transparent, BorderThickness = new Thickness(0), ToolTip = title,
            Content = BindBrush(new Path
            {
                Data = Geometry.Parse(geometry), StrokeThickness = 1.5, Width = glyphSize, Height = glyphSize, Stretch = Stretch.Uniform
            }, Path.StrokeProperty, "WindowIconBrush")
        };
        button.SetResourceReference(StyleProperty, "IconButton");
        System.Windows.Automation.AutomationProperties.SetName(button, title);
        button.Click += (_, e) => { e.Handled = true; action(); };
        return button;
    }

    private void ToggleWindowPin()
    {
        Topmost = !Topmost;
        if (_pinButton is null) return;
        if (Topmost) _pinButton.SetResourceReference(BackgroundProperty, "AccentSoftBrush");
        else _pinButton.Background = Brushes.Transparent;
        _pinButton.ToolTip = Topmost ? "取消固定在最前" : "固定在最前";
    }
}
