using System;
using System.Globalization;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace TactileUI.Wpf;

/// <summary>具有刻度吸附、鼠标捕获和键盘输入的真实数值旋钮。Value 始终为实际值。</summary>
public class RotaryKnob : RangeBase
{
    /// <summary>吸附间隔；必须大于零。</summary>
    public static readonly DependencyProperty StepProperty = DependencyProperty.Register(nameof(Step), typeof(double), typeof(RotaryKnob), new FrameworkPropertyMetadata(1d, FrameworkPropertyMetadataOptions.AffectsRender), value => value is double step && double.IsFinite(step) && step > 0);
    private Point _dragStart;
    private double _dragValue;

    static RotaryKnob()
    {
        DefaultStyleKeyProperty.OverrideMetadata(typeof(RotaryKnob), new FrameworkPropertyMetadata(typeof(RotaryKnob)));
        FocusableProperty.OverrideMetadata(typeof(RotaryKnob), new FrameworkPropertyMetadata(true));
        MinimumProperty.OverrideMetadata(typeof(RotaryKnob), new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsRender));
        MaximumProperty.OverrideMetadata(typeof(RotaryKnob), new FrameworkPropertyMetadata(100d, FrameworkPropertyMetadataOptions.AffectsRender));
        ValueProperty.OverrideMetadata(typeof(RotaryKnob), new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));
    }

    /// <summary>创建旋钮；捕获仅在拖动期间存在。</summary>
    public RotaryKnob() => Unloaded += (_, _) => ReleaseMouseCapture();

    /// <summary>每次键盘、滚轮和拖动吸附的数值间隔。</summary>
    public double Step { get => (double)GetValue(StepProperty); set => SetValue(StepProperty, value); }

    /// <summary>将数值吸附至以 Minimum 为原点的刻度并限制在范围内。</summary>
    public double SnapValue(double value) => Math.Clamp(Minimum + Math.Round((value - Minimum) / Step, MidpointRounding.AwayFromZero) * Step, Minimum, Maximum);

    /// <inheritdoc />
    protected override Size MeasureOverride(Size constraint) => new(Math.Min(140, constraint.Width), Math.Min(140, constraint.Height));

    /// <inheritdoc />
    protected override void OnRender(DrawingContext context)
    {
        base.OnRender(context);
        double radius = Math.Max(1, Math.Min(ActualWidth, ActualHeight) / 2 - 10);
        var center = new Point(ActualWidth / 2, ActualHeight / 2);
        Brush accent = TryFindResource("Tactile.AccentBrush") as Brush ?? Brushes.RoyalBlue;
        Brush surface = Background ?? TryFindResource("Tactile.SurfaceBrush") as Brush ?? Brushes.Beige;
        context.DrawEllipse(surface, new Pen(IsKeyboardFocused ? accent : BorderBrush ?? Brushes.LightGray, IsKeyboardFocused ? 2 : 1), center, radius, radius);
        double fraction = Maximum > Minimum ? (Value - Minimum) / (Maximum - Minimum) : 0;
        int tickCount = Math.Clamp((int)Math.Min(20, Math.Ceiling((Maximum - Minimum) / Step)), 1, 20);
        Brush muted = TryFindResource("Tactile.MutedBrush") as Brush ?? Brushes.Gray;
        for (int i = 0; i <= tickCount; i++)
        {
            double tickAngle = (135 + 270d * i / tickCount) * Math.PI / 180;
            var start = new Point(center.X + Math.Cos(tickAngle) * (radius + 5), center.Y + Math.Sin(tickAngle) * (radius + 5));
            var end = new Point(center.X + Math.Cos(tickAngle) * (radius + 8), center.Y + Math.Sin(tickAngle) * (radius + 8));
            context.DrawLine(new Pen(i <= fraction * tickCount ? accent : muted, 1), start, end);
        }
        var arc = new StreamGeometry();
        using (StreamGeometryContext path = arc.Open())
        {
            for (int i = 0; i <= 60; i++)
            {
                double angle = (135 + 270 * fraction * i / 60) * Math.PI / 180;
                var point = new Point(center.X + Math.Cos(angle) * radius, center.Y + Math.Sin(angle) * radius);
                if (i == 0) path.BeginFigure(point, false, false);
                else path.LineTo(point, true, false);
            }
        }
        context.DrawGeometry(null, new Pen(accent, 4) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, arc);
        double pointer = (135 + 270 * fraction) * Math.PI / 180;
        context.DrawEllipse(accent, null, new Point(center.X + Math.Cos(pointer) * radius * .72, center.Y + Math.Sin(pointer) * radius * .72), 3, 3);
        var text = new FormattedText(Value.ToString("0.##", CultureInfo.CurrentCulture), CultureInfo.CurrentUICulture, FlowDirection, new Typeface(FontFamily, FontStyle, FontWeight, FontStretch), FontSize, Foreground, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        context.DrawText(text, new Point(center.X - text.Width / 2, center.Y - text.Height / 2));
    }

    /// <inheritdoc />
    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        Focus();
        _dragStart = e.GetPosition(this);
        _dragValue = Value;
        CaptureMouse();
        e.Handled = true;
    }

    /// <inheritdoc />
    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!IsMouseCaptured) return;
        Point position = e.GetPosition(this);
        double delta = (position.X - _dragStart.X) - (position.Y - _dragStart.Y);
        SetCurrentValue(ValueProperty, SnapValue(_dragValue + delta * (Maximum - Minimum) / 180));
    }

    /// <inheritdoc />
    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (IsMouseCaptured) { ReleaseMouseCapture(); e.Handled = true; }
    }

    /// <inheritdoc />
    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        if (!IsKeyboardFocused) return;
        SetCurrentValue(ValueProperty, SnapValue(Value + Math.Sign(e.Delta) * Step));
        e.Handled = true;
    }

    /// <inheritdoc />
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        double next = e.Key switch
        {
            Key.Up or Key.Right => Value + Step,
            Key.Down or Key.Left => Value - Step,
            Key.PageUp => Value + Step * 10,
            Key.PageDown => Value - Step * 10,
            Key.Home => Minimum,
            Key.End => Maximum,
            Key.Escape when IsMouseCaptured => _dragValue,
            _ => Value
        };
        if (e.Key == Key.Escape && IsMouseCaptured) ReleaseMouseCapture();
        else if (next == Value && e.Key != Key.Home && e.Key != Key.End) return;
        SetCurrentValue(ValueProperty, SnapValue(next));
        e.Handled = true;
    }

    /// <inheritdoc />
    protected override AutomationPeer OnCreateAutomationPeer() => new RangeBaseAutomationPeer(this);
}
