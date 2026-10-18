using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Interop;
using System.Windows.Media;
using Tuantuan.Desktop;
using Path = System.Windows.Shapes.Path;

namespace Tuantuan.Pet;

/// <summary>跟随桌宠的 AI 统计窗口，支持普通卡片和紧凑流量悬浮窗，不抢占输入焦点。</summary>
internal sealed class AiUsageWindow : Window
{
    private const double CardWidth = 188;
    private const double CardHeight = 128;
    private const double OrbDiameter = 52;
    private const double TrafficWidth = OrbDiameter + 182;
    private const double TrafficHeight = 66;
    private const double PetGap = 10;
    private const double TrafficAnchorHeightRatio = 0.5;
    private readonly PetWindow _pet;
    private readonly ContextMenu? _petContextMenu;
    private readonly Action? _collapse;
    private readonly Action<AiUsageDisplayMode>? _changeDisplayMode;
    private readonly Border _detailsSurface;
    private readonly Border _trafficSurface;
    private readonly ContextMenu _trafficMenu;
    private readonly AiUsageOrbVisual _orbVisual;
    private readonly TextBlock _consumption;
    private readonly TextBlock _tokens;
    private readonly TextBlock _balance;
    private readonly TextBlock _trafficConsumption;
    private readonly TextBlock _trafficTokens;
    private readonly TextBlock _trafficBalance;
    private readonly TextBlock _detail;
    private AiUsageDisplayMode _displayMode;
    private bool _isUserVisible = true;
    private bool _isInitialized;
    private bool _isSuppressed;
    private bool _isClosed;
    private bool _isPositioning;

    #region 卡片内容与用户操作

    /// <summary>创建窗口，刷新、设置及可选持久化回调由应用负责；应在桌宠的 UI 线程调用。</summary>
    public AiUsageWindow(PetWindow pet, Action refresh, Action openSettings,
        Action? collapse = null, Action<AiUsageDisplayMode>? changeDisplayMode = null)
    {
        _pet = pet;
        _petContextMenu = pet.ContextMenu;
        _collapse = collapse;
        _changeDisplayMode = changeDisplayMode;
        Title = "团团 · AI 消耗";
        Width = CardWidth;
        Height = CardHeight;
        AllowsTransparency = true;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Focusable = false;
        FontFamily = new FontFamily("Microsoft YaHei UI");
        FontSize = 11;
        UseLayoutRounding = true;
        SnapsToDevicePixels = true;
        SetBinding(TopmostProperty, new Binding(nameof(Topmost)) { Source = pet, Mode = BindingMode.OneWay });
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
        if (Application.Current?.TryFindResource("CompanionControl") is null)
            Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/Tuantuan;component/Resources/Styles.xaml", UriKind.Relative) });
        SystemSkin.RegisterDialog(this);
        var detailsView = new AiUsageDetailsView();
        var trafficView = new AiUsageTrafficView();
        _detailsSurface = detailsView.AiUsageDetails;
        _trafficSurface = trafficView.AiUsageTraffic;
        detailsView.Content = null;
        trafficView.Content = null;
        _consumption = detailsView.Consumption;
        _tokens = detailsView.Tokens;
        _balance = detailsView.Balance;
        _detail = detailsView.Detail;
        _trafficConsumption = trafficView.Consumption;
        _trafficTokens = trafficView.Tokens;
        _trafficBalance = trafficView.Balance;
        _orbVisual = trafficView.OrbVisual;
        _trafficMenu = trafficView.TrafficMenu;
        trafficView.AiUsageOrb.SetBinding(ToolTipProperty, new Binding(nameof(ToolTip)) { Source = _orbVisual });
        _trafficConsumption.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
        _trafficConsumption.Margin = new Thickness(2, 0, 19, 0);
        detailsView.CollapseButton.ToolTip = "收起 AI 消耗（可从轮盘、右键菜单或快捷键重新显示）";
        detailsView.CollapseButton.Click += (_, _) => CollapseCard();
        detailsView.SettingsButton.Click += (_, _) => openSettings();
        detailsView.RefreshButton.Click += (_, _) => refresh();
        detailsView.FlowModeButton.Click += (_, _) => ChangeDisplayMode(AiUsageDisplayMode.Flow);
        trafficView.DetailsModeButton.Click += (_, _) => ChangeDisplayMode(AiUsageDisplayMode.Details);
        trafficView.DetailsMenuItem.Click += (_, _) => ChangeDisplayMode(AiUsageDisplayMode.Details);
        trafficView.FlowMenuItem.Click += (_, _) => ChangeDisplayMode(AiUsageDisplayMode.Flow);
        trafficView.RefreshMenuItem.Click += (_, _) => refresh();
        trafficView.SettingsMenuItem.Click += (_, _) => openSettings();
        trafficView.CollapseMenuItem.Click += (_, _) => CollapseCard();
        trafficView.AiUsageOrb.Click += (_, _) =>
        {
            _trafficMenu.PlacementTarget = trafficView.AiUsageOrb;
            _trafficMenu.Placement = PlacementMode.Bottom;
            _trafficMenu.IsOpen = true;
        };
        _trafficSurface.ContextMenuOpening += (_, _) =>
        {
            _trafficMenu.PlacementTarget = _trafficSurface;
            _trafficMenu.Placement = PlacementMode.MousePoint;
        };
        Content = _detailsSurface;
        UpdateUsage("—", "0", "未配置", "本次启动 · 悬停查看详情");
        SourceInitialized += (_, _) => DesktopInterop.PreventActivation(this);
        SizeChanged += (_, _) => SynchronizeWithPet();
        DpiChanged += (_, _) => Dispatcher.BeginInvoke(SynchronizeWithPet);
        _pet.Loaded += OnPetLoaded;
        _pet.LocationChanged += OnPetLocationChanged;
        _pet.SizeChanged += OnPetSizeChanged;
        _pet.IsVisibleChanged += OnPetVisibilityChanged;
        if (_petContextMenu is not null)
        {
            _petContextMenu.Opened += OnPetContextMenuChanged;
            _petContextMenu.Closed += OnPetContextMenuChanged;
        }
        _isInitialized = true;
    }

    /// <summary>两种外观共享相同统计文本；完整数值、状态与统计口径保留在悬停提示中。</summary>
    public void UpdateUsage(string consumptionText, string tokenText, string balanceText, string detailText)
        => UpdateUsage(new AiUsageSummary(consumptionText, tokenText, balanceText, detailText));

    /// <summary>更新普通卡片和流量悬浮窗的显示值，不重新计算金额或推断账户额度。</summary>
    public void UpdateUsage(AiUsageSummary summary)
    {
        Dispatcher.VerifyAccess();
        if (_isClosed) return;
        foreach (TextBlock text in new[] { _consumption, _trafficConsumption })
        {
            text.Text = summary.Consumption;
            text.ToolTip = summary.Consumption;
        }
        foreach (TextBlock text in new[] { _tokens, _trafficTokens })
        {
            text.Text = summary.Tokens;
            text.ToolTip = summary.Tokens;
        }
        foreach (TextBlock text in new[] { _balance, _trafficBalance })
        {
            text.Text = summary.Balance;
            text.ToolTip = summary.Balance;
        }
        _orbVisual.UpdatePercent(summary.ConsumedPercent, summary.ConsumptionPercentDetail);
        _detail.ToolTip = summary.Details;
        ToolTip = summary.Details;
    }

    /// <summary>快捷轮盘等临时界面打开时隐藏窗口；解除不会覆盖用户主动收起的选择。</summary>
    public void SetSuppressed(bool suppressed)
    {
        Dispatcher.VerifyAccess();
        _isSuppressed = suppressed;
        SynchronizeWithPet();
    }

    /// <summary>应用持久化显隐和外观，更新置顶与位置；主题由公共动态资源即时更新。</summary>
    public void ApplySettings(AppSettings settings)
    {
        Dispatcher.VerifyAccess();
        if (_isClosed) return;
        _isUserVisible = settings.IsAiUsageVisible;
        _displayMode = settings.AiUsageDisplayMode == AiUsageDisplayMode.Flow ? AiUsageDisplayMode.Flow : AiUsageDisplayMode.Details;
        SetCurrentValue(TopmostProperty, settings.IsTopmost);
        ApplyDisplayMode();
    }

    private void CollapseCard()
    {
        if (_isClosed) return;
        _trafficMenu.IsOpen = false;
        if (_collapse is not null) { _collapse(); return; }
        _isUserVisible = false;
        SynchronizeWithPet();
    }

    private void ChangeDisplayMode(AiUsageDisplayMode mode)
    {
        if (_isClosed || mode == _displayMode) return;
        _trafficMenu.IsOpen = false;
        // 有持久化回调时，由成功保存后的 ApplySettings 更新界面，失败则保留当前外观。
        if (_changeDisplayMode is not null) { _changeDisplayMode(mode); return; }
        _displayMode = mode;
        ApplyDisplayMode();
    }

    private void ApplyDisplayMode()
    {
        bool isTraffic = _displayMode == AiUsageDisplayMode.Flow;
        _trafficMenu.IsOpen = false;
        Content = isTraffic ? _trafficSurface : _detailsSurface;
        Width = isTraffic ? TrafficWidth : CardWidth;
        Height = isTraffic ? TrafficHeight : CardHeight;
        SynchronizeWithPet();
    }

    #endregion

    #region 桌宠同步与窗口生命周期

    protected override void OnClosed(EventArgs e)
    {
        _isClosed = true;
        _trafficMenu.IsOpen = false;
        _pet.Loaded -= OnPetLoaded;
        _pet.LocationChanged -= OnPetLocationChanged;
        _pet.SizeChanged -= OnPetSizeChanged;
        _pet.IsVisibleChanged -= OnPetVisibilityChanged;
        if (_petContextMenu is not null)
        {
            _petContextMenu.Opened -= OnPetContextMenuChanged;
            _petContextMenu.Closed -= OnPetContextMenuChanged;
        }
        BindingOperations.ClearBinding(this, TopmostProperty);
        base.OnClosed(e);
    }

    /// <summary>使用设备像素选择空位；流量悬浮窗对齐桌宠中央，普通卡片保持底部对齐。</summary>
    internal static (int X, int Y)? CalculatePlacement(
        DesktopInterop.PixelRect pet, Size cardSize, DesktopInterop.PixelRect work, int horizontalGap, int verticalGap,
        AiUsageDisplayMode mode = AiUsageDisplayMode.Details)
    {
        if (mode != AiUsageDisplayMode.Flow)
            return PetWindow.CalculateContextMenuPlacement(pet, cardSize, work, horizontalGap, verticalGap);
        int width = (int)Math.Ceiling(cardSize.Width);
        int height = (int)Math.Ceiling(cardSize.Height);
        if (width > work.Width || height > work.Height) return null;
        // 圆球与文字整体对齐角色中心，随角色缩放保持适中的高度。
        int y = Math.Clamp((int)Math.Round(pet.Top + pet.Height * TrafficAnchorHeightRatio - height / 2.0),
            work.Top, work.Bottom - height);
        if (pet.Right + horizontalGap + width <= work.Right) return (pet.Right + horizontalGap, y);
        if (pet.Left - horizontalGap - width >= work.Left) return (pet.Left - horizontalGap - width, y);
        int x = Math.Clamp(pet.Left + (pet.Width - width) / 2, work.Left, work.Right - width);
        if (pet.Top - verticalGap - height >= work.Top) return (x, pet.Top - verticalGap - height);
        if (pet.Bottom + verticalGap + height <= work.Bottom) return (x, pet.Bottom + verticalGap);
        return null;
    }

    private void OnPetLoaded(object sender, RoutedEventArgs e) => SynchronizeWithPet();
    private void OnPetLocationChanged(object? sender, EventArgs e) => SynchronizeWithPet();
    private void OnPetSizeChanged(object sender, SizeChangedEventArgs e) => SynchronizeWithPet();
    private void OnPetVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e) => SynchronizeWithPet();
    private void OnPetContextMenuChanged(object sender, RoutedEventArgs e) => SynchronizeWithPet();

    private void SynchronizeWithPet()
    {
        if (!_isInitialized || _isClosed || _isPositioning) return;
        if (!_isUserVisible || _isSuppressed || !_pet.IsVisible || !_pet.IsLoaded || _petContextMenu is { IsOpen: true })
        {
            _trafficMenu.IsOpen = false;
            if (IsVisible) Hide();
            return;
        }
        _isPositioning = true;
        try
        {
            DesktopInterop.PixelRect pet = DesktopInterop.GetWindowBounds(_pet);
            DesktopInterop.PixelRect work = DesktopInterop.GetWorkingArea(pet);
            DpiScale dpi = VisualTreeHelper.GetDpi(_pet);
            int horizontalGap = (int)Math.Ceiling(PetGap * dpi.DpiScaleX);
            int verticalGap = (int)Math.Ceiling(PetGap * dpi.DpiScaleY);
            (int X, int Y)? position = CalculatePlacement(pet,
                new Size(Width * dpi.DpiScaleX, Height * dpi.DpiScaleY), work, horizontalGap, verticalGap, _displayMode);
            if (!position.HasValue) { if (IsVisible) Hide(); return; }

            // 先创建不可见句柄并移入目标显示器；DPI 切换后再按实际像素尺寸校准。
            _ = new WindowInteropHelper(this).EnsureHandle();
            DesktopInterop.MoveWindow(this, position.Value.X, position.Value.Y, false);
            DesktopInterop.PixelRect card = DesktopInterop.GetWindowBounds(this);
            position = CalculatePlacement(pet, new Size(card.Width, card.Height), work, horizontalGap, verticalGap, _displayMode);
            if (!position.HasValue) { if (IsVisible) Hide(); return; }
            DesktopInterop.MoveWindow(this, position.Value.X, position.Value.Y, false);
            if (!IsVisible) Show();
        }
        finally { _isPositioning = false; }
    }

    #endregion
}

/// <summary>在圆形裁切内绘制静态水面，水位表示已提供的消耗百分比；未知值不会假装为零。</summary>
public sealed class AiUsageOrbVisual : FrameworkElement
{
    internal double? ConsumedPercent { get; private set; }

    internal string DisplayText
    {
        get
        {
            if (ConsumedPercent is not double percent) return "—";
            if (percent > 0 && percent < 0.1) return "<0.1%";
            return percent.ToString("0.#", CultureInfo.InvariantCulture) + "%";
        }
    }

    /// <summary>只更新展示，统计计算由账户监视器负责；不启动动画或计时器。</summary>
    internal void UpdatePercent(double? consumedPercent, string detail)
    {
        Dispatcher.VerifyAccess();
        ConsumedPercent = consumedPercent is double percent && double.IsFinite(percent) ? Math.Clamp(percent, 0, 100) : null;
        ToolTip = (string.IsNullOrWhiteSpace(detail) ? "消耗百分比暂无可用数据。" : detail)
            + "\n\n点击圆球：切换外观、刷新或收起";
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext drawing)
    {
        base.OnRender(drawing);
        double diameter = Math.Min(ActualWidth, ActualHeight);
        if (diameter <= 0) return;
        var bounds = new Rect((ActualWidth - diameter) / 2, (ActualHeight - diameter) / 2, diameter, diameter);
        var center = new Point(bounds.Left + diameter / 2, bounds.Top + diameter / 2);
        var sphere = new RadialGradientBrush
        {
            GradientOrigin = new Point(0.28, 0.22), Center = new Point(0.5, 0.5), RadiusX = 0.75, RadiusY = 0.75,
            GradientStops = new GradientStopCollection
            {
                new(ConsumedPercent.HasValue ? Color.FromRgb(235, 252, 255) : Color.FromRgb(233, 238, 241), 0),
                new(ConsumedPercent.HasValue ? Color.FromRgb(183, 226, 235) : Color.FromRgb(194, 209, 218), 1)
            }
        };
        drawing.PushClip(new EllipseGeometry(bounds));
        drawing.DrawRectangle(sphere, null, bounds);
        if (ConsumedPercent is double percent && percent > 0)
        {
            var water = new LinearGradientBrush(Color.FromRgb(129, 218, 232), Color.FromRgb(64, 172, 200),
                new Point(0, bounds.Top), new Point(0, bounds.Bottom)) { MappingMode = BrushMappingMode.Absolute };
            if (percent >= 100) drawing.DrawRectangle(water, null, bounds);
            else
            {
                double waterY = bounds.Bottom - diameter * percent / 100;
                double amplitude = Math.Min(1.6, Math.Min(waterY - bounds.Top, bounds.Bottom - waterY) * 0.6);
                var shape = new StreamGeometry();
                using (StreamGeometryContext curve = shape.Open())
                {
                    curve.BeginFigure(new Point(bounds.Left - 2, waterY), true, true);
                    curve.BezierTo(new Point(bounds.Left + diameter * 0.2, waterY - amplitude),
                        new Point(bounds.Left + diameter * 0.3, waterY - amplitude), new Point(center.X, waterY), true, false);
                    curve.BezierTo(new Point(bounds.Left + diameter * 0.7, waterY + amplitude),
                        new Point(bounds.Left + diameter * 0.8, waterY + amplitude), new Point(bounds.Right + 2, waterY), true, false);
                    curve.LineTo(new Point(bounds.Right + 2, bounds.Bottom + 2), true, false);
                    curve.LineTo(new Point(bounds.Left - 2, bounds.Bottom + 2), true, false);
                }
                drawing.DrawGeometry(water, new Pen(new SolidColorBrush(Color.FromArgb(155, 255, 255, 255)), 0.8), shape);
            }
        }
        drawing.DrawEllipse(new SolidColorBrush(Color.FromArgb(52, 255, 255, 255)), null,
            new Point(bounds.Left + diameter * 0.34, bounds.Top + diameter * 0.19), diameter * 0.19, diameter * 0.055);
        drawing.Pop();
        drawing.DrawEllipse(null, new Pen(new SolidColorBrush(Color.FromArgb(160, 255, 255, 255)), 0.8),
            center, diameter / 2 - 0.5, diameter / 2 - 0.5);
        var text = new FormattedText(DisplayText, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal),
            9.5 * diameter / 42, new SolidColorBrush(Color.FromRgb(22, 74, 96)), VisualTreeHelper.GetDpi(this).PixelsPerDip);
        drawing.DrawText(text, new Point(center.X - text.Width / 2, center.Y - text.Height / 2));
    }
}
