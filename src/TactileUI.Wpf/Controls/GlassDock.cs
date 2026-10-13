using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace TactileUI.Wpf;

/// <summary>距离驱动的图标及邻居放大；名称由条目模板或 ToolTip 提供。</summary>
public class GlassDock : ListBox, IMotionAware
{
    static GlassDock() => DefaultStyleKeyProperty.OverrideMetadata(typeof(GlassDock), new FrameworkPropertyMetadata(typeof(GlassDock)));

    /// <summary>创建选择 Dock，无定时器和全局鼠标钩子。</summary>
    public GlassDock() => Unloaded += (_, _) => ResetScale(false);

    /// <inheritdoc />
    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        Point pointer = e.GetPosition(this);
        for (int i = 0; i < Items.Count; i++)
        {
            if (ItemContainerGenerator.ContainerFromIndex(i) is not FrameworkElement item) continue;
            Point center = item.TranslatePoint(new Point(item.ActualWidth / 2, item.ActualHeight / 2), this);
            double scale = 1 + .32 * Math.Max(0, 1 - Math.Abs(center.X - pointer.X) / 100);
            UpdateScale(item, scale, true);
        }
    }

    /// <inheritdoc />
    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        ResetScale(true);
    }

    private void ResetScale(bool animate)
    {
        for (int i = 0; i < Items.Count; i++)
            if (ItemContainerGenerator.ContainerFromIndex(i) is FrameworkElement item) UpdateScale(item, 1, animate);
    }

    private void UpdateScale(FrameworkElement item, double scale, bool animate)
    {
        if (item.RenderTransform is not ScaleTransform transform)
        {
            transform = new ScaleTransform();
            item.RenderTransform = transform;
            item.RenderTransformOrigin = new Point(.5, 1);
        }
        if (animate && Motion.ShouldAnimate(this))
        {
            Motion.Animate(this, transform, ScaleTransform.ScaleXProperty, scale, .55);
            Motion.Animate(this, transform, ScaleTransform.ScaleYProperty, scale, .55);
        }
        else
        {
            transform.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            transform.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            transform.ScaleX = transform.ScaleY = scale;
        }
    }

    void IMotionAware.SettleMotion() => ResetScale(false);
}
