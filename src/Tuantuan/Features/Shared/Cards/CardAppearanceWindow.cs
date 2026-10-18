using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Tuantuan.Desktop;
using Path = System.Windows.Shapes.Path;

namespace Tuantuan.Features;

/// <summary>小卡片的背景外观编辑器；预览不写入设置，取消或关闭会恢复原来的外观。</summary>
internal sealed class CardAppearanceWindow : Window
{
    #region 编辑状态

    private const double MaximumTransparencyPercent = (1 - CompactCardAppearance.MinimumBackgroundOpacity) * 100;
    private readonly CompactCardAppearance _initialAppearance;
    private readonly Window _appearanceOwner;
    private readonly Action<CompactCardAppearance> _preview;
    private readonly ColorPalette _colorPalette;
    private readonly Button _paletteButton;
    private readonly List<(Button Button, string? BackgroundHex)> _presetButtonList = [];
    private readonly Slider _transparencySlider;
    private readonly TextBlock _transparencyValue;
    private readonly TextBox _customColorTextBox;
    private readonly TextBlock _validationText;
    private bool _isSynchronizing;
    private bool _hasPendingColor;

    #endregion

    #region 窗口与表单

    internal CardAppearanceWindow(Window owner, CompactCardAppearance initial, Action<CompactCardAppearance> preview)
    {
        _initialAppearance = initial;
        _appearanceOwner = owner;
        _preview = preview;
        SelectedAppearance = initial;
        Title = "团团 · 卡片外观";
        Width = 344;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        FontFamily = new FontFamily("Microsoft YaHei UI");
        FontSize = 12;
        UseLayoutRounding = true;
        SnapsToDevicePixels = true;
        if (Application.Current?.TryFindResource("CompanionControl") is null)
            Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/Tuantuan;component/Resources/Styles.xaml", UriKind.Relative) });
        SystemSkin.RegisterDialog(this);

        // 不通过设置 Owner 创建尚未显示的卡片句柄。
        if (owner is { IsLoaded: true, IsVisible: true } && PresentationSource.FromVisual(owner) is not null)
        {
            Owner = owner;
            Topmost = owner.Topmost;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }

        var view = new CardAppearanceView();
        _colorPalette = view.Palette;
        _paletteButton = view.PaletteButton;
        _transparencySlider = view.TransparencySlider;
        _transparencyValue = view.TransparencyValue;
        _customColorTextBox = view.CustomColorBox;
        _validationText = view.ValidationText;
        _transparencySlider.Maximum = MaximumTransparencyPercent;
        Content = view;
        view.CloseButton.Click += (_, _) => Close();
        view.Header.MouseLeftButtonDown += (_, args) =>
        {
            DependencyObject? source = args.OriginalSource as DependencyObject;
            while (source is not null && source != view.Header && source is not ButtonBase)
                source = VisualTreeHelper.GetParent(source);
            if (source is not ButtonBase && args.LeftButton == MouseButtonState.Pressed) DragMove();
        };
        foreach (Button button in view.Presets.Children.OfType<Button>())
        {
            string? hex = button.Tag as string;
            if (string.IsNullOrEmpty(hex)) hex = null;
            _presetButtonList.Add((button, hex));
            button.Click += (_, _) => PreviewAppearance(SelectedAppearance with { BackgroundHex = hex });
        }
        view.ApplyColorButton.Click += (_, _) => TryApplyCustomColor();
        view.PaletteButton.Click += (_, _) => ToggleColorPalette();
        view.ResetButton.Click += (_, _) => PreviewAppearance(new CompactCardAppearance());
        view.SaveButton.Click += (_, _) =>
        {
            if (_hasPendingColor && !TryApplyCustomColor()) return;
            DialogResult = true;
        };
        view.CancelButton.Click += (_, _) => Close();
        _transparencySlider.ValueChanged += (_, _) => PreviewTransparency();
        _colorPalette.ColorChanged += color => PreviewAppearance(SelectedAppearance with
        {
            BackgroundHex = $"#{color.R:X2}{color.G:X2}{color.B:X2}"
        });
        _customColorTextBox.TextChanged += (_, _) =>
        {
            if (_isSynchronizing) return;
            _hasPendingColor = true;
            _validationText.Visibility = Visibility.Collapsed;
        };
        SynchronizeControls();
        Loaded += (_, _) =>
        {
            if (Owner is { IsVisible: true } anchor && PresentationSource.FromVisual(anchor) is not null)
                DesktopInterop.PlaceBeside(this, anchor);
            else
                DesktopInterop.ConstrainWindow(this);
            _transparencySlider.Focus();
        };
        SizeChanged += (_, _) =>
        {
            if (IsLoaded && IsVisible) DesktopInterop.ConstrainWindow(this);
        };
        Closed += (_, _) =>
        {
            if (DialogResult == true || SelectedAppearance == _initialAppearance) return;
            SelectedAppearance = _initialAppearance;
            _preview(_initialAppearance);
        };
    }

    /// <summary>当前预览值；只有 ShowDialog 返回 true 时，调用方才应持久化此值。</summary>
    internal CompactCardAppearance SelectedAppearance { get; private set; }

    #endregion

    #region 草稿预览与校验

    private void ToggleColorPalette()
    {
        bool isExpanded = _colorPalette.Visibility != Visibility.Visible;
        if (isExpanded && _hasPendingColor) TryApplyCustomColor();
        _colorPalette.Visibility = isExpanded ? Visibility.Visible : Visibility.Collapsed;
        _paletteButton.Content = isExpanded ? "收起" : "调色盘";
        AutomationProperties.SetName(_paletteButton, isExpanded ? "收起调色盘" : "展开调色盘");
    }

    private void PreviewTransparency()
    {
        if (_isSynchronizing) return;
        SelectedAppearance = SelectedAppearance with { BackgroundOpacity = 1 - _transparencySlider.Value / 100 };
        _transparencyValue.Text = $"{_transparencySlider.Value:0}%";
        _preview(SelectedAppearance);
    }

    private void PreviewAppearance(CompactCardAppearance appearance)
    {
        SelectedAppearance = appearance;
        SynchronizeControls();
        _preview(SelectedAppearance);
    }

    private bool TryApplyCustomColor()
    {
        string colorText = _customColorTextBox.Text.Trim();
        string? backgroundHex = null;
        if (colorText.Length > 0)
        {
            if (colorText.Length != 7 || colorText[0] != '#' ||
                !int.TryParse(colorText.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out int rgb))
            {
                _validationText.Text = "请输入 #RRGGBB 格式的颜色。";
                _validationText.Visibility = Visibility.Visible;
                _customColorTextBox.Focus();
                return false;
            }
            backgroundHex = $"#{rgb:X6}";
        }
        PreviewAppearance(SelectedAppearance with { BackgroundHex = backgroundHex });
        return true;
    }

    private void SynchronizeControls()
    {
        _isSynchronizing = true;
        try
        {
            _transparencySlider.Value = (1 - SelectedAppearance.BackgroundOpacity) * 100;
            _transparencyValue.Text = $"{_transparencySlider.Value:0}%";
            _customColorTextBox.Text = SelectedAppearance.BackgroundHex ?? "";
            _colorPalette.SelectedColor = SelectedAppearance.BackgroundHex is string backgroundHex
                ? (Color)ColorConverter.ConvertFromString(backgroundHex) : GetThemeBackgroundColor();
            _hasPendingColor = false;
            _validationText.Visibility = Visibility.Collapsed;
            foreach ((Button button, string? hex) in _presetButtonList)
            {
                bool isSelected = string.Equals(hex, SelectedAppearance.BackgroundHex, StringComparison.OrdinalIgnoreCase);
                if (isSelected) button.SetResourceReference(BorderBrushProperty, "AccentBrush");
                else button.BorderBrush = Brushes.Transparent;
            }
        }
        finally { _isSynchronizing = false; }
    }

    private Color GetThemeBackgroundColor() => _appearanceOwner.TryFindResource("WindowBackgroundBrush") switch
    {
        SolidColorBrush solid => solid.Color,
        GradientBrush gradient when gradient.GradientStops.Count > 0 => gradient.GradientStops[0].Color,
        _ => Colors.White
    };

    #endregion
}
