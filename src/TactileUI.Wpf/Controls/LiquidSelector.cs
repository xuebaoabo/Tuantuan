using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace TactileUI.Wpf;

/// <summary>为整个选项列表移动一个共享胶囊指示器，支持非等宽标签。</summary>
[TemplatePart(Name = "PART_Indicator", Type = typeof(Border))]
[TemplatePart(Name = "PART_Track", Type = typeof(Grid))]
public class LiquidSelector : ListBox, IMotionAware
{
    private Border? _indicator;
    private Grid? _track;
    private TranslateTransform? _position;
    private DispatcherOperation? _pendingLayout;

    static LiquidSelector() => DefaultStyleKeyProperty.OverrideMetadata(typeof(LiquidSelector), new FrameworkPropertyMetadata(typeof(LiquidSelector)));

    /// <summary>创建单选列表；只在布局变化和选择变化时更新。</summary>
    public LiquidSelector()
    {
        SelectionMode = SelectionMode.Single;
        Loaded += (_, _) => QueueIndicator();
        SizeChanged += (_, _) => QueueIndicator();
        ItemContainerGenerator.StatusChanged += (_, _) => QueueIndicator();
        Unloaded += (_, _) =>
        {
            _pendingLayout?.Abort();
            _pendingLayout = null;
            StopIndicator();
        };
    }

    /// <inheritdoc />
    public override void OnApplyTemplate()
    {
        StopIndicator();
        base.OnApplyTemplate();
        _indicator = GetTemplateChild("PART_Indicator") as Border;
        _track = GetTemplateChild("PART_Track") as Grid;
        _position = new TranslateTransform();
        if (_indicator != null) _indicator.RenderTransform = _position;
        QueueIndicator();
    }

    /// <inheritdoc />
    protected override void OnSelectionChanged(SelectionChangedEventArgs e)
    {
        base.OnSelectionChanged(e);
        QueueIndicator();
    }

    private void QueueIndicator()
    {
        if (!IsLoaded || _pendingLayout?.Status == DispatcherOperationStatus.Pending) return;
        _pendingLayout = Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(UpdateIndicator));
    }

    private void UpdateIndicator()
    {
        _pendingLayout = null;
        if (_indicator == null || _track == null || _position == null) return;
        if (ItemContainerGenerator.ContainerFromItem(SelectedItem) is not FrameworkElement selected || selected.ActualWidth <= 0)
        {
            _indicator.Visibility = Visibility.Collapsed;
            return;
        }
        Point location = selected.TranslatePoint(new Point(), _track);
        double oldWidth = double.IsNaN(_indicator.Width) ? selected.ActualWidth : _indicator.Width;
        bool wasVisible = _indicator.Visibility == Visibility.Visible;
        _indicator.Visibility = Visibility.Visible;
        _indicator.Height = selected.ActualHeight;
        _indicator.Width = selected.ActualWidth;
        if (!wasVisible) { _position.X = location.X; _position.Y = location.Y; }
        else
        {
            Motion.Animate(this, _position, TranslateTransform.XProperty, location.X);
            Motion.Animate(this, _position, TranslateTransform.YProperty, location.Y);
            _indicator.BeginAnimation(WidthProperty, null);
            if (Motion.ShouldAnimate(this))
            {
                var stretch = new DoubleAnimationUsingKeyFrames { Duration = Motion.GetDuration(this), FillBehavior = FillBehavior.Stop };
                stretch.KeyFrames.Add(new LinearDoubleKeyFrame(oldWidth, KeyTime.FromPercent(0)));
                stretch.KeyFrames.Add(new EasingDoubleKeyFrame(Math.Max(oldWidth, selected.ActualWidth) + 12, KeyTime.FromPercent(.45)));
                stretch.KeyFrames.Add(new EasingDoubleKeyFrame(selected.ActualWidth, KeyTime.FromPercent(1), new CubicEase { EasingMode = EasingMode.EaseOut }));
                _indicator.BeginAnimation(WidthProperty, stretch);
            }
        }
    }

    private void StopIndicator()
    {
        _indicator?.BeginAnimation(WidthProperty, null);
        _position?.BeginAnimation(TranslateTransform.XProperty, null);
        _position?.BeginAnimation(TranslateTransform.YProperty, null);
    }

    void IMotionAware.SettleMotion() => StopIndicator();
}
