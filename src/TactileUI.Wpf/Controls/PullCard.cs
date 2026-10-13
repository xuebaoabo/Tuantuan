using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace TactileUI.Wpf;

/// <summary>通过专用把手抽拉的有限卡片堆；编辑区和按钮不会启动拖动。</summary>
[TemplatePart(Name = "PART_Handle", Type = typeof(Thumb))]
public class PullCard : ExpandableCard
{
    /// <summary>进入详情所需的抽拉距离，以设备无关像素计。</summary>
    public static readonly DependencyProperty DragThresholdProperty = DependencyProperty.Register(nameof(DragThreshold), typeof(double), typeof(PullCard), new PropertyMetadata(64d), value => value is double threshold && double.IsFinite(threshold) && threshold > 0);
    private Thumb? _handle;
    private TranslateTransform? _front;
    private TranslateTransform? _back;
    private TranslateTransform? _farBack;
    private double _dragDistance;

    static PullCard() => DefaultStyleKeyProperty.OverrideMetadata(typeof(PullCard), new FrameworkPropertyMetadata(typeof(PullCard)));

    /// <summary>创建可中止的把手交互。</summary>
    public PullCard() => Unloaded += (_, _) => ResetDrag(false);

    /// <summary>拖动不足该距离会返回原位。</summary>
    public double DragThreshold { get => (double)GetValue(DragThresholdProperty); set => SetValue(DragThresholdProperty, value); }

    /// <inheritdoc />
    public override void OnApplyTemplate()
    {
        if (_handle != null)
        {
            _handle.DragStarted -= OnDragStarted;
            _handle.DragDelta -= OnDragDelta;
            _handle.DragCompleted -= OnDragCompleted;
        }
        base.OnApplyTemplate();
        _handle = GetTemplateChild("PART_Handle") as Thumb;
        _front = CreateInstanceTransform("PART_Front");
        _back = CreateInstanceTransform("PART_Back");
        _farBack = CreateInstanceTransform("PART_FarBack");
        if (_handle != null)
        {
            _handle.DragStarted += OnDragStarted;
            _handle.DragDelta += OnDragDelta;
            _handle.DragCompleted += OnDragCompleted;
        }
    }

    /// <inheritdoc />
    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Key == Key.Escape && _handle?.IsDragging == true)
        {
            _handle.CancelDrag();
            ResetDrag(true);
            e.Handled = true;
        }
    }

    private void OnDragStarted(object sender, DragStartedEventArgs args)
    {
        _dragDistance = 0;
        if (_front != null) _front.BeginAnimation(TranslateTransform.YProperty, null);
        if (_back != null) _back.BeginAnimation(TranslateTransform.YProperty, null);
        if (_farBack != null) _farBack.BeginAnimation(TranslateTransform.YProperty, null);
    }

    private TranslateTransform? CreateInstanceTransform(string partName)
    {
        if (GetTemplateChild(partName) is not FrameworkElement element) return null;
        var transform = new TranslateTransform();
        element.RenderTransform = transform;
        return transform;
    }

    private void OnDragDelta(object sender, DragDeltaEventArgs args)
    {
        _dragDistance = Math.Clamp(_dragDistance + args.VerticalChange, 0, DragThreshold * 1.65);
        if (_front != null) _front.Y = _dragDistance;
        if (_back != null) _back.Y = _dragDistance * .16;
        if (_farBack != null) _farBack.Y = _dragDistance * .08;
    }

    private void OnDragCompleted(object sender, DragCompletedEventArgs args)
    {
        if (!args.Canceled && _dragDistance >= DragThreshold) SetCurrentValue(IsExpandedProperty, true);
        ResetDrag(true);
    }

    private void ResetDrag(bool animate)
    {
        _dragDistance = 0;
        foreach (TranslateTransform? transform in new[] { _front, _back, _farBack })
        {
            if (transform == null) continue;
            if (animate) Motion.AnimateSpring(this, transform, TranslateTransform.YProperty, 0);
            else { transform.BeginAnimation(TranslateTransform.YProperty, null); transform.Y = 0; }
        }
    }

    /// <inheritdoc />
    protected override void SettleMotion()
    {
        base.SettleMotion();
        if (_handle?.IsDragging == true) _handle.CancelDrag();
        ResetDrag(false);
    }
}
