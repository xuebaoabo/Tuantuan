using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;

namespace TactileUI.Wpf;

/// <summary>所请求的背景来源；系统材质由宿主窗口提供，本库不修改窗口。</summary>
public enum BackdropMode
{
    /// <summary>半透明填充、高光和描边，没有背景采样。</summary>
    StyleGlass,
    /// <summary>采样宿主明确提供的独立应用内背景层。</summary>
    ApplicationBlur,
    /// <summary>请求系统材质；当前版本明确降级为样式玻璃。</summary>
    SystemBackdrop
}

/// <summary>将清晰的内容层置于独立玻璃装饰层之上；绝不模糊正文或倾斜输入。</summary>
[TemplatePart(Name = "PART_Backdrop", Type = typeof(Rectangle))]
[TemplatePart(Name = "PART_Glow", Type = typeof(Border))]
public class SurfaceCard : ContentControl
{
    #region 依赖属性
    /// <summary>卡片圆角。</summary>
    public static readonly DependencyProperty CornerRadiusProperty = DependencyProperty.Register(nameof(CornerRadius), typeof(CornerRadius), typeof(SurfaceCard), new PropertyMetadata(new CornerRadius(18)));
    /// <summary>弱跟随光开关。</summary>
    public static readonly DependencyProperty HoverGlowEnabledProperty = DependencyProperty.Register(nameof(HoverGlowEnabled), typeof(bool), typeof(SurfaceCard), new PropertyMetadata(false, OnAppearanceChanged));
    /// <summary>装饰阴影开关；重复列表摘要可关闭以降低成本。</summary>
    public static readonly DependencyProperty ShadowEnabledProperty = DependencyProperty.Register(nameof(ShadowEnabled), typeof(bool), typeof(SurfaceCard), new PropertyMetadata(true));
    /// <summary>独立背景 Visual；不能包含卡片或作为卡片的子级。</summary>
    public static readonly DependencyProperty BackgroundVisualProperty = DependencyProperty.Register(nameof(BackgroundVisual), typeof(Visual), typeof(SurfaceCard), new PropertyMetadata(null, OnAppearanceChanged));
    /// <summary>请求的材质模式。</summary>
    public static readonly DependencyProperty BackdropModeProperty = DependencyProperty.Register(nameof(BackdropMode), typeof(BackdropMode), typeof(SurfaceCard), new PropertyMetadata(BackdropMode.StyleGlass, OnAppearanceChanged));
    private static readonly DependencyPropertyKey ActualBackdropModePropertyKey = DependencyProperty.RegisterReadOnly(nameof(ActualBackdropMode), typeof(BackdropMode), typeof(SurfaceCard), new PropertyMetadata(BackdropMode.StyleGlass));
    /// <summary>实际使用的材质模式。</summary>
    public static readonly DependencyProperty ActualBackdropModeProperty = ActualBackdropModePropertyKey.DependencyProperty;
    private static readonly DependencyPropertyKey BackdropStatusPropertyKey = DependencyProperty.RegisterReadOnly(nameof(BackdropStatus), typeof(string), typeof(SurfaceCard), new PropertyMetadata("样式玻璃：未采样背景"));
    /// <summary>实际材质和降级原因。</summary>
    public static readonly DependencyProperty BackdropStatusProperty = BackdropStatusPropertyKey.DependencyProperty;
    #endregion

    private Rectangle? _backdrop;
    private Border? _glow;
    private RadialGradientBrush? _glowBrush;
    private bool _watchesLayout;

    static SurfaceCard() => DefaultStyleKeyProperty.OverrideMetadata(typeof(SurfaceCard), new FrameworkPropertyMetadata(typeof(SurfaceCard)));

    /// <summary>创建无全局订阅的卡片。</summary>
    public SurfaceCard()
    {
        Loaded += (_, _) => { UpdateLayoutSubscription(); UpdateBackdrop(); };
        SizeChanged += (_, _) => UpdateBackdrop();
        Unloaded += (_, _) =>
        {
            LayoutUpdated -= OnBackgroundLayoutUpdated;
            _watchesLayout = false;
            if (_backdrop != null) _backdrop.Fill = null;
            if (_glow != null) _glow.Opacity = 0;
        };
    }

    /// <summary>卡片圆角，以设备无关像素计。</summary>
    public CornerRadius CornerRadius { get => (CornerRadius)GetValue(CornerRadiusProperty); set => SetValue(CornerRadiusProperty, value); }
    /// <summary>鼠标移动时更新有限装饰，不订阅逐帧事件。</summary>
    public bool HoverGlowEnabled { get => (bool)GetValue(HoverGlowEnabledProperty); set => SetValue(HoverGlowEnabledProperty, value); }
    /// <summary>是否绘制外阴影，列表中建议关闭。</summary>
    public bool ShadowEnabled { get => (bool)GetValue(ShadowEnabledProperty); set => SetValue(ShadowEnabledProperty, value); }
    /// <summary>由宿主提供且不包含卡片的背景层。</summary>
    public Visual? BackgroundVisual { get => (Visual?)GetValue(BackgroundVisualProperty); set => SetValue(BackgroundVisualProperty, value); }
    /// <summary>请求的背景模式。</summary>
    public BackdropMode BackdropMode { get => (BackdropMode)GetValue(BackdropModeProperty); set => SetValue(BackdropModeProperty, value); }
    /// <summary>真正使用的模式，不把系统材质降级伪装成成功。</summary>
    public BackdropMode ActualBackdropMode => (BackdropMode)GetValue(ActualBackdropModeProperty);
    /// <summary>可显示给用户的模式说明。</summary>
    public string BackdropStatus => (string)GetValue(BackdropStatusProperty);

    /// <summary>宿主仅使用 RenderTransform 移动背景或卡片时，在位置改变后显式刷新采样坐标。</summary>
    public void RefreshBackdrop() => UpdateBackdrop();

    /// <inheritdoc />
    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        _backdrop = GetTemplateChild("PART_Backdrop") as Rectangle;
        _glow = GetTemplateChild("PART_Glow") as Border;
        _glowBrush = new RadialGradientBrush(Color.FromArgb(64, 255, 255, 255), Colors.Transparent) { RadiusX = .42, RadiusY = .6 };
        if (_glow != null) _glow.Background = _glowBrush;
        UpdateBackdrop();
    }

    /// <inheritdoc />
    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!HoverGlowEnabled || _glow == null || _glowBrush == null || ActualWidth <= 0 || ActualHeight <= 0) return;
        Point point = e.GetPosition(this);
        _glowBrush.Center = _glowBrush.GradientOrigin = new Point(point.X / ActualWidth, point.Y / ActualHeight);
        _glow.Opacity = 1;
    }

    /// <inheritdoc />
    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        if (_glow != null) _glow.Opacity = 0;
    }

    private static void OnAppearanceChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        var card = (SurfaceCard)sender;
        card.UpdateLayoutSubscription();
        card.UpdateBackdrop();
    }

    private void UpdateLayoutSubscription()
    {
        bool shouldWatch = IsLoaded && BackdropMode == BackdropMode.ApplicationBlur;
        if (shouldWatch == _watchesLayout) return;
        if (shouldWatch) LayoutUpdated += OnBackgroundLayoutUpdated;
        else LayoutUpdated -= OnBackgroundLayoutUpdated;
        _watchesLayout = shouldWatch;
    }

    private void OnBackgroundLayoutUpdated(object? sender, EventArgs args)
    {
        if (_backdrop?.Fill is not VisualBrush brush || brush.Visual == null) return;
        try
        {
            Rect region = TransformToVisual(brush.Visual).TransformBounds(new Rect(RenderSize));
            if (brush.Viewbox != region) brush.Viewbox = region;
        }
        catch (InvalidOperationException)
        {
            UpdateBackdrop();
        }
    }

    private void UpdateBackdrop()
    {
        if (_glow != null && !HoverGlowEnabled) _glow.Opacity = 0;
        SetValue(ActualBackdropModePropertyKey, BackdropMode.StyleGlass);
        if (_backdrop != null) _backdrop.Fill = null;
        string status = "样式玻璃：未采样背景";
        if (BackdropMode == BackdropMode.SystemBackdrop)
        {
            status = "条件降级：系统背景材质由宿主窗口承担；当前为样式玻璃";
        }
        else if (BackdropMode == BackdropMode.ApplicationBlur)
        {
            Visual? source = BackgroundVisual;
            if (source == null || source == this || source.IsAncestorOf(this) || IsAncestorOf(source))
            {
                status = "条件降级：需要不包含卡片的独立应用内背景层";
            }
            else if (_backdrop != null && IsLoaded && ActualWidth > 0 && ActualHeight > 0)
            {
                try
                {
                    Rect region = TransformToVisual(source).TransformBounds(new Rect(RenderSize));
                    _backdrop.Fill = new VisualBrush(source) { ViewboxUnits = BrushMappingMode.Absolute, Viewbox = region, Stretch = Stretch.Fill };
                    _backdrop.Effect = new BlurEffect { Radius = 18, RenderingBias = RenderingBias.Performance };
                    SetValue(ActualBackdropModePropertyKey, BackdropMode.ApplicationBlur);
                    status = "应用内背景模糊：仅采样独立背景；正文保持清晰";
                }
                catch (InvalidOperationException)
                {
                    status = "条件降级：背景不在同一视觉树，使用样式玻璃";
                }
            }
            else status = "等待独立背景层加载；当前为样式玻璃";
        }
        SetValue(BackdropStatusPropertyKey, status);
    }
}
