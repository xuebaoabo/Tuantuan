using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace TactileUI.Wpf;

// Templates keep normal ButtonBase semantics. Descriptors are attached only while loaded, and detached on unload.
internal sealed class NativeFeedback
{
    private static readonly DependencyProperty SubscriptionProperty = DependencyProperty.RegisterAttached("Subscription", typeof(NativeFeedback), typeof(NativeFeedback));
    private readonly ButtonBase _button;
    private readonly DependencyPropertyDescriptor _pressed = DependencyPropertyDescriptor.FromProperty(ButtonBase.IsPressedProperty, typeof(ButtonBase));
    private readonly DependencyPropertyDescriptor _hovered = DependencyPropertyDescriptor.FromProperty(UIElement.IsMouseOverProperty, typeof(ButtonBase));
    private readonly DependencyPropertyDescriptor? _checked;
    private bool _subscribed;

    private NativeFeedback(ButtonBase button)
    {
        _button = button;
        if (button is ToggleButton) _checked = DependencyPropertyDescriptor.FromProperty(ToggleButton.IsCheckedProperty, typeof(ToggleButton));
        button.Loaded += OnLoaded;
        button.Unloaded += OnUnloaded;
        if (button.IsLoaded) Subscribe();
    }

    internal static void SetEnabled(ButtonBase button, bool enabled)
    {
        if (button.GetValue(SubscriptionProperty) is NativeFeedback previous)
        {
            previous.Unsubscribe();
            button.Loaded -= previous.OnLoaded;
            button.Unloaded -= previous.OnUnloaded;
            button.ClearValue(SubscriptionProperty);
        }
        if (enabled) button.SetValue(SubscriptionProperty, new NativeFeedback(button));
    }

    internal static void SettleFeedback(ButtonBase button)
    {
        if (button.GetValue(SubscriptionProperty) is NativeFeedback feedback) feedback.ApplyState(false);
    }

    private void OnLoaded(object sender, RoutedEventArgs args) => Subscribe();
    private void OnUnloaded(object sender, RoutedEventArgs args) => Unsubscribe();
    private void OnStateChanged(object? sender, EventArgs args) => ApplyState(true);

    private void Subscribe()
    {
        if (_subscribed) return;
        _pressed.AddValueChanged(_button, OnStateChanged);
        _hovered.AddValueChanged(_button, OnStateChanged);
        _checked?.AddValueChanged(_button, OnStateChanged);
        _subscribed = true;
        ApplyState(false);
    }

    private void Unsubscribe()
    {
        if (!_subscribed) return;
        _pressed.RemoveValueChanged(_button, OnStateChanged);
        _hovered.RemoveValueChanged(_button, OnStateChanged);
        _checked?.RemoveValueChanged(_button, OnStateChanged);
        _subscribed = false;
        ApplyState(false);
    }

    private void ApplyState(bool animate)
    {
        if (_button.Template == null) return;
        if (_button.Template.FindName("PART_Press", _button) is FrameworkElement keycap && keycap.RenderTransform is TranslateTransform press)
        {
            if (press.IsFrozen) { press = press.Clone(); keycap.RenderTransform = press; }
            double target = _button.IsMouseOver ? -1 : 0;
            if (_button is ToggleButton { IsChecked: true }) target = 1;
            if (_button.IsPressed) target = 2;
            UpdateTransform(press, TranslateTransform.YProperty, target, animate);
        }
        if (_button.Template.FindName("PART_SwitchKnob", _button) is FrameworkElement knob && knob.RenderTransform is TranslateTransform slide)
        {
            if (slide.IsFrozen) { slide = slide.Clone(); knob.RenderTransform = slide; }
            double target = _button is ToggleButton { IsChecked: true } ? 18 : 0;
            UpdateTransform(slide, TranslateTransform.XProperty, target, animate);
        }
    }

    private void UpdateTransform(TranslateTransform transform, DependencyProperty property, double target, bool animate)
    {
        if (animate && _button.IsEnabled) Motion.AnimateSpring(_button, transform, property, target);
        else { transform.BeginAnimation(property, null); transform.SetValue(property, target); }
    }
}
