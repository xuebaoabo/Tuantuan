using System;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace TactileUI.Wpf;

/// <summary>各数位在独立裁剪窗中滚动；显示过渡不承担业务计时。</summary>
[TemplatePart(Name = "PART_Digits", Type = typeof(StackPanel))]
public class MechanicalNumber : Control, IMotionAware
{
    /// <summary>真实显示值。</summary>
    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(nameof(Value), typeof(double), typeof(MechanicalNumber), new PropertyMetadata(0d, OnValueChanged), value => value is double number && double.IsFinite(number));
    /// <summary>标准 .NET 数字格式。</summary>
    public static readonly DependencyProperty FormatProperty = DependencyProperty.Register(nameof(Format), typeof(string), typeof(MechanicalNumber), new PropertyMetadata("N0", OnValueChanged));
    private StackPanel? _digits;
    private string _displayText = string.Empty;

    static MechanicalNumber() => DefaultStyleKeyProperty.OverrideMetadata(typeof(MechanicalNumber), new FrameworkPropertyMetadata(typeof(MechanicalNumber)));

    /// <summary>创建数字显示器，卸载停止所有位移动画。</summary>
    public MechanicalNumber() => Unloaded += (_, _) => StopAnimations();

    /// <summary>真实值；连续修改会替换先前的视觉过渡。</summary>
    public double Value { get => (double)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    /// <summary>格式字符串，例如 N0、F1；非法格式抛出 FormatException。</summary>
    public string Format { get => (string)GetValue(FormatProperty); set => SetValue(FormatProperty, value); }

    /// <inheritdoc />
    public override void OnApplyTemplate()
    {
        StopAnimations();
        base.OnApplyTemplate();
        _digits = GetTemplateChild("PART_Digits") as StackPanel;
        UpdateDigits();
    }

    /// <inheritdoc />
    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.Property == FontSizeProperty || e.Property == FontFamilyProperty || e.Property == FontWeightProperty || e.Property == ForegroundProperty)
            UpdateDigits();
    }

    private static void OnValueChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args) => ((MechanicalNumber)sender).UpdateDigits();

    private void UpdateDigits()
    {
        if (_digits == null) return;
        string nextText = Value.ToString(Format, CultureInfo.CurrentCulture);
        StopAnimations();
        _digits.Children.Clear();
        double lineHeight = FontSize * 1.45;
        for (int i = 0; i < nextText.Length; i++)
        {
            char next = nextText[i];
            int previousIndex = i + _displayText.Length - nextText.Length;
            char previous = previousIndex >= 0 && previousIndex < _displayText.Length ? _displayText[previousIndex] : next;
            var viewport = new Grid { Height = lineHeight, Width = char.IsDigit(next) ? FontSize * .7 : FontSize * .4, ClipToBounds = true };
            var transform = new TranslateTransform();
            var roller = new StackPanel { RenderTransform = transform };
            bool animate = char.IsDigit(next) && previous != next && Motion.ShouldAnimate(this) && IsLoaded;
            if (animate)
            {
                roller.Children.Add(CreateDigit(previous, lineHeight));
                roller.Children.Add(CreateDigit((char)('0' + (next - '0' + 9) % 10), lineHeight));
            }
            roller.Children.Add(CreateDigit(next, lineHeight));
            viewport.Children.Add(roller);
            _digits.Children.Add(viewport);
            if (animate)
            {
                transform.Y = -lineHeight * 2;
                transform.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0, -lineHeight * 2, Motion.GetDuration(this, 1 + (nextText.Length - i) * .09))
                {
                    EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = .16 },
                    FillBehavior = FillBehavior.Stop
                });
            }
        }
        _displayText = nextText;
        AutomationProperties.SetName(this, nextText);
    }

    private TextBlock CreateDigit(char digit, double height) => new()
    {
        Text = digit.ToString(), Height = height, TextAlignment = TextAlignment.Center,
        FontFamily = FontFamily, FontSize = FontSize, FontWeight = FontWeight, Foreground = Foreground,
        VerticalAlignment = VerticalAlignment.Center
    };

    private void StopAnimations()
    {
        if (_digits == null) return;
        foreach (Grid viewport in _digits.Children)
        {
            if (viewport.Children[0] is StackPanel roller && roller.RenderTransform is TranslateTransform transform)
                transform.BeginAnimation(TranslateTransform.YProperty, null);
        }
    }

    void IMotionAware.SettleMotion() => StopAnimations();
}
