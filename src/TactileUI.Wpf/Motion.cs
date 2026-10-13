using System;
using System.Windows;
using System.Windows.Media.Animation;
using System.Windows.Controls.Primitives;

namespace TactileUI.Wpf;

/// <summary>继承的动效开关；不创建计时器或全局渲染订阅。</summary>
public static class Motion
{
    /// <summary>关闭时所有库控件直接显示最终状态。</summary>
    public static readonly DependencyProperty IsEnabledProperty = DependencyProperty.RegisterAttached(
        "IsEnabled", typeof(bool), typeof(Motion), new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.Inherits, OnMotionChanged));

    /// <summary>为标准 Button、ToggleButton 和 CheckBox 模板提供有限按压与拨动动画。</summary>
    public static readonly DependencyProperty FeedbackEnabledProperty = DependencyProperty.RegisterAttached(
        "FeedbackEnabled", typeof(bool), typeof(Motion), new PropertyMetadata(false, OnFeedbackChanged));

    /// <summary>读取当前节点的动效偏好。</summary>
    public static bool GetIsEnabled(DependencyObject element) => (bool)element.GetValue(IsEnabledProperty);

    /// <summary>设置当前节点及其后代的动效偏好。</summary>
    public static void SetIsEnabled(DependencyObject element, bool value) => element.SetValue(IsEnabledProperty, value);

    /// <summary>读取标准控件的反馈启用状态。</summary>
    public static bool GetFeedbackEnabled(DependencyObject element) => (bool)element.GetValue(FeedbackEnabledProperty);

    /// <summary>显式启用标准控件模板反馈。</summary>
    public static void SetFeedbackEnabled(DependencyObject element, bool value) => element.SetValue(FeedbackEnabledProperty, value);

    /// <summary>尊重应用与 Windows 的动画开关。</summary>
    public static bool ShouldAnimate(DependencyObject element) => GetIsEnabled(element) && SystemParameters.ClientAreaAnimation;

    /// <summary>显示真实内容时作有限淡入；不负责业务状态或焦点。</summary>
    public static void AnimateElement(FrameworkElement element)
    {
        element.BeginAnimation(UIElement.OpacityProperty, null);
        if (ShouldAnimate(element) && element.IsVisible)
        {
            element.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0.55, 1, GetDuration(element))
            {
                FillBehavior = FillBehavior.Stop
            });
        }
    }

    internal static Duration GetDuration(FrameworkElement element, double multiplier = 1)
    {
        double milliseconds = element.TryFindResource("Tactile.MotionMilliseconds") is double configured ? configured : 220;
        return new Duration(TimeSpan.FromMilliseconds(Math.Clamp(milliseconds * multiplier, 0, 1000)));
    }

    internal static void Animate(FrameworkElement owner, Animatable target, DependencyProperty property, double value, double multiplier = 1)
    {
        double current = (double)target.GetValue(property);
        target.BeginAnimation(property, null);
        target.SetValue(property, value);
        if (ShouldAnimate(owner) && owner.IsLoaded && owner.IsVisible)
        {
            target.BeginAnimation(property, new DoubleAnimation(current, value, GetDuration(owner, multiplier))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                FillBehavior = FillBehavior.Stop
            });
        }
    }

    internal static void AnimateSpring(FrameworkElement owner, Animatable target, DependencyProperty property, double value)
    {
        double current = (double)target.GetValue(property);
        target.BeginAnimation(property, null);
        target.SetValue(property, value);
        if (ShouldAnimate(owner) && owner.IsLoaded && owner.IsVisible)
            target.BeginAnimation(property, new DoubleAnimation(current, value, GetDuration(owner))
            {
                EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = .28 },
                FillBehavior = FillBehavior.Stop
            });
    }

    private static void OnMotionChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        if ((bool)args.NewValue) return;
        if (sender is IMotionAware control) control.SettleMotion();
        if (sender is ButtonBase button) NativeFeedback.SettleFeedback(button);
    }

    private static void OnFeedbackChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        if (sender is ButtonBase button) NativeFeedback.SetEnabled(button, (bool)args.NewValue);
    }
}

internal interface IMotionAware
{
    void SettleMotion();
}
