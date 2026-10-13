using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace TactileUI.Wpf;

/// <summary>小型筛选项的几何液态融合：胶囊之间出现桥、桥颈收细、断开并反向融合。</summary>
public class FusionFilter : ListBox, IMotionAware
{
    /// <summary>展开或收起，选择值立即更新。</summary>
    public static readonly DependencyProperty IsExpandedProperty = DependencyProperty.Register(nameof(IsExpanded), typeof(bool), typeof(FusionFilter), new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnExpandedChanged));
    /// <summary>零到一的几何进度；演示宿主可以直接控制以检查中间形态。</summary>
    public static readonly DependencyProperty ExpansionProgressProperty = DependencyProperty.Register(nameof(ExpansionProgress), typeof(double), typeof(FusionFilter), new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsRender, OnProgressChanged), value => value is double progress && double.IsFinite(progress) && progress >= 0 && progress <= 1);

    static FusionFilter() => DefaultStyleKeyProperty.OverrideMetadata(typeof(FusionFilter), new FrameworkPropertyMetadata(typeof(FusionFilter)));

    /// <summary>创建有限项筛选器，不用于大数据列表。</summary>
    public FusionFilter()
    {
        SelectionMode = SelectionMode.Single;
        Unloaded += (_, _) => BeginAnimation(ExpansionProgressProperty, null);
    }

    /// <summary>是否展开；选中其他项后收回。</summary>
    public bool IsExpanded { get => (bool)GetValue(IsExpandedProperty); set => SetValue(IsExpandedProperty, value); }
    /// <summary>几何过渡进度；停止活动动画后可手动设置。</summary>
    public double ExpansionProgress { get => (double)GetValue(ExpansionProgressProperty); set => SetValue(ExpansionProgressProperty, value); }

    /// <inheritdoc />
    protected override void OnSelectionChanged(SelectionChangedEventArgs e)
    {
        base.OnSelectionChanged(e);
        if (IsExpanded) SetCurrentValue(IsExpandedProperty, false);
        InvalidateArrange();
    }

    /// <inheritdoc />
    protected override void OnPreviewMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnPreviewMouseLeftButtonDown(e);
        if (!IsExpanded)
        {
            SetCurrentValue(IsExpandedProperty, true);
            Focus();
            e.Handled = true;
        }
        else if (ContainerFromElement(this, e.OriginalSource as DependencyObject) is ListBoxItem item && item.IsSelected)
        {
            SetCurrentValue(IsExpandedProperty, false);
            e.Handled = true;
        }
    }

    /// <inheritdoc />
    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key is Key.Enter or Key.Space or Key.Escape)
        {
            SetCurrentValue(IsExpandedProperty, e.Key != Key.Escape && !IsExpanded);
            e.Handled = true;
            return;
        }
        base.OnKeyDown(e);
    }

    private static void OnExpandedChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        var filter = (FusionFilter)sender;
        double current = filter.ExpansionProgress;
        double target = (bool)args.NewValue ? 1 : 0;
        filter.BeginAnimation(ExpansionProgressProperty, null);
        filter.SetCurrentValue(ExpansionProgressProperty, target);
        if (Motion.ShouldAnimate(filter) && filter.IsLoaded)
        {
            filter.BeginAnimation(ExpansionProgressProperty, new DoubleAnimation(current, target, Motion.GetDuration(filter, 2.4))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut },
                FillBehavior = FillBehavior.Stop
            });
        }
    }

    private static void OnProgressChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        var filter = (FusionFilter)sender;
        FindPanel(filter)?.InvalidateArrange();
        FindPanel(filter)?.InvalidateVisual();
    }

    private static FusionPanel? FindPanel(DependencyObject parent)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(parent, i);
            if (child is FusionPanel panel) return panel;
            FusionPanel? nested = FindPanel(child);
            if (nested != null) return nested;
        }
        return null;
    }

    void IMotionAware.SettleMotion()
    {
        BeginAnimation(ExpansionProgressProperty, null);
        SetCurrentValue(ExpansionProgressProperty, IsExpanded ? 1d : 0d);
    }
}

/// <summary>FusionFilter 专用有限项布局与真实几何桥绘制。</summary>
public class FusionPanel : Panel
{
    internal const double CapsuleWidth = 84;
    internal const double CapsuleHeight = 42;
    internal const double ItemPitch = 120;
    private FusionFilter? Owner => ItemsControl.GetItemsOwner(this) as FusionFilter;

    /// <inheritdoc />
    protected override Size MeasureOverride(Size availableSize)
    {
        foreach (UIElement child in InternalChildren) child.Measure(new Size(CapsuleWidth, CapsuleHeight));
        return new Size(Math.Max(CapsuleWidth, (InternalChildren.Count - 1) * ItemPitch + CapsuleWidth), CapsuleHeight + 8);
    }

    /// <inheritdoc />
    protected override Size ArrangeOverride(Size finalSize)
    {
        double progress = Owner?.ExpansionProgress ?? 0;
        int selected = Math.Max(0, Owner?.SelectedIndex ?? 0);
        for (int i = 0; i < InternalChildren.Count; i++)
        {
            UIElement child = InternalChildren[i];
            child.Arrange(new Rect(i * ItemPitch * progress, 4, CapsuleWidth, CapsuleHeight));
            child.Opacity = i == selected ? 1 : Math.Clamp((progress - .45) / .45, 0, 1);
            child.IsHitTestVisible = progress > .65 || i == selected;
            SetZIndex(child, i == selected ? 1 : 0);
        }
        return finalSize;
    }

    /// <inheritdoc />
    protected override void OnRender(DrawingContext context)
    {
        base.OnRender(context);
        if (InternalChildren.Count == 0) return;
        double progress = Owner?.ExpansionProgress ?? 0;
        Geometry geometry = Geometry.Empty;
        for (int i = 0; i < InternalChildren.Count; i++)
        {
            double left = i * ItemPitch * progress;
            var capsule = new RectangleGeometry(new Rect(left, 4, CapsuleWidth, CapsuleHeight), CapsuleHeight / 2, CapsuleHeight / 2);
            geometry = new CombinedGeometry(GeometryCombineMode.Union, geometry, capsule);
            if (i > 0 && CreateBridge((i - 1) * ItemPitch * progress, left) is Geometry bridge)
                geometry = new CombinedGeometry(GeometryCombineMode.Union, geometry, bridge);
        }
        geometry.Freeze();
        Brush fill = TryFindResource("Tactile.FusionBrush") as Brush ?? Brushes.AliceBlue;
        Brush border = TryFindResource("Tactile.BorderBrush") as Brush ?? Brushes.White;
        context.DrawGeometry(fill, new Pen(border, 1), geometry);
    }

    // Cubic shoulders enter inside each rounded capsule; the neck continuously vanishes at the rupture distance.
    internal static Geometry? CreateBridge(double left, double right)
    {
        double gap = right - left - CapsuleWidth;
        const double ruptureGap = 26;
        if (gap < -12 || gap >= ruptureGap) return null;
        double neck = 14 * Math.Sqrt(Math.Clamp(1 - Math.Max(0, gap) / ruptureGap, 0, 1));
        double start = left + CapsuleWidth - 14;
        double end = right + 14;
        double middle = (start + end) / 2;
        const double center = 25;
        var geometry = new StreamGeometry();
        using (StreamGeometryContext path = geometry.Open())
        {
            path.BeginFigure(new Point(start, center - 17), true, true);
            path.BezierTo(new Point(start + 12, center - 17), new Point(middle - 10, center - neck), new Point(middle, center - neck), true, false);
            path.BezierTo(new Point(middle + 10, center - neck), new Point(end - 12, center - 17), new Point(end, center - 17), true, false);
            path.LineTo(new Point(end, center + 17), true, false);
            path.BezierTo(new Point(end - 12, center + 17), new Point(middle + 10, center + neck), new Point(middle, center + neck), true, false);
            path.BezierTo(new Point(middle - 10, center + neck), new Point(start + 12, center + 17), new Point(start, center + 17), true, false);
        }
        geometry.Freeze();
        return geometry;
    }
}
