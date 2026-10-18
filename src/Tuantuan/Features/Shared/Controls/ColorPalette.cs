using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Tuantuan.Features;

/// <summary>使用原生渐变显示色相与饱和度、明度，用户选色时通知外观编辑器。</summary>
public sealed class ColorPalette : UserControl
{
    #region 选色状态

    private readonly PaletteSurface _saturationSurface;
    private readonly PaletteSurface _hueSurface;
    private Color _selectedColor = Colors.Red;
    private double _hue;
    private double _saturation = 1;
    private double _value = 1;

    public ColorPalette()
    {
        Focusable = false;
        Height = 170;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        _saturationSurface = new PaletteSurface(this, isHue: false);
        _hueSurface = new PaletteSurface(this, isHue: true);
        var view = new ColorPaletteView();
        view.SaturationHost.Content = _saturationSurface;
        view.HueHost.Content = _hueSurface;
        Content = view;
    }

    /// <summary>不透明 RGB 颜色；程序同步不触发 ColorChanged，也不重置相同颜色的选色位置。</summary>
    internal Color SelectedColor
    {
        get => _selectedColor;
        set
        {
            Color opaqueColor = Color.FromRgb(value.R, value.G, value.B);
            if (_selectedColor == opaqueColor) return;
            (double hue, double saturation, double brightness) = ToHsv(opaqueColor);
            // 灰度没有确定的色相，黑色也没有确定的饱和度；保留它们便于继续调色。
            if (saturation > 0) _hue = hue;
            if (brightness > 0) _saturation = saturation;
            _value = brightness;
            _selectedColor = opaqueColor;
            RefreshSurfaces();
        }
    }

    /// <summary>仅由鼠标或键盘选色触发；背景透明度由外观编辑器单独处理。</summary>
    internal event Action<Color>? ColorChanged;

    private void SelectColor(double hue, double saturation, double value)
    {
        hue = NormalizeHue(hue);
        saturation = Math.Clamp(saturation, 0, 1);
        value = Math.Clamp(value, 0, 1);
        if (_hue == hue && _saturation == saturation && _value == value) return;
        _hue = hue;
        _saturation = saturation;
        _value = value;
        _selectedColor = FromHsv(hue, saturation, value);
        RefreshSurfaces();
        ColorChanged?.Invoke(_selectedColor);
    }

    private void RefreshSurfaces()
    {
        _saturationSurface.InvalidateVisual();
        _hueSurface.InvalidateVisual();
    }

    #endregion

    #region 颜色换算

    /// <summary>将角度色相及 0–1 饱和度、明度转换为不透明 RGB；色相循环，饱和度与明度限幅。</summary>
    internal static Color FromHsv(double hue, double saturation, double value)
    {
        if (!double.IsFinite(hue)) throw new ArgumentOutOfRangeException(nameof(hue));
        if (!double.IsFinite(saturation)) throw new ArgumentOutOfRangeException(nameof(saturation));
        if (!double.IsFinite(value)) throw new ArgumentOutOfRangeException(nameof(value));
        hue = NormalizeHue(hue);
        saturation = Math.Clamp(saturation, 0, 1);
        value = Math.Clamp(value, 0, 1);
        double chroma = value * saturation;
        double secondary = chroma * (1 - Math.Abs(hue / 60 % 2 - 1));
        double offset = value - chroma;
        (double red, double green, double blue) = (int)(hue / 60) switch
        {
            0 => (chroma, secondary, 0d),
            1 => (secondary, chroma, 0d),
            2 => (0d, chroma, secondary),
            3 => (0d, secondary, chroma),
            4 => (secondary, 0d, chroma),
            _ => (chroma, 0d, secondary)
        };
        return Color.FromRgb(
            (byte)Math.Round((red + offset) * 255),
            (byte)Math.Round((green + offset) * 255),
            (byte)Math.Round((blue + offset) * 255));
    }

    /// <summary>返回 [0,360) 角度色相及 0–1 饱和度、明度；无色相的灰度返回色相 0。</summary>
    internal static (double Hue, double Saturation, double Value) ToHsv(Color color)
    {
        double red = color.R / 255d;
        double green = color.G / 255d;
        double blue = color.B / 255d;
        double maximum = Math.Max(red, Math.Max(green, blue));
        double minimum = Math.Min(red, Math.Min(green, blue));
        double chroma = maximum - minimum;
        if (chroma == 0) return (0, 0, maximum);
        double hue;
        if (maximum == red) hue = 60 * ((green - blue) / chroma % 6);
        else if (maximum == green) hue = 60 * ((blue - red) / chroma + 2);
        else hue = 60 * ((red - green) / chroma + 4);
        return (NormalizeHue(hue), chroma / maximum, maximum);
    }

    private static double NormalizeHue(double hue) => (hue % 360 + 360) % 360;

    #endregion

    #region 渐变表面与输入

    private sealed class PaletteSurface : FrameworkElement
    {
        private readonly ColorPalette _palette;
        private readonly bool _isHue;
        private readonly LinearGradientBrush _hueBrush;
        private readonly LinearGradientBrush _whiteBrush = new(
            Colors.White, Color.FromArgb(0, 255, 255, 255), new Point(0, 0), new Point(1, 0));
        private readonly LinearGradientBrush _blackBrush = new(
            Color.FromArgb(0, 0, 0, 0), Colors.Black, new Point(0, 0), new Point(0, 1));

        internal PaletteSurface(ColorPalette palette, bool isHue)
        {
            _palette = palette;
            _isHue = isHue;
            Focusable = true;
            Cursor = Cursors.Cross;
            UseLayoutRounding = true;
            ToolTip = isHue ? "拖动选择色相，方向键微调" : "拖动选择颜色，左右调浓淡，上下调明暗";
            AutomationProperties.SetName(this, isHue ? "色相" : "饱和度和明度");
            KeyboardNavigation.SetIsTabStop(this, true);
            _hueBrush = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0) };
            for (int index = 0; index <= 6; index++)
                _hueBrush.GradientStops.Add(new GradientStop(FromHsv(index * 60, 1, 1), index / 6d));
            _hueBrush.Freeze();
            _whiteBrush.Freeze();
            _blackBrush.Freeze();
            SizeChanged += (_, _) => InvalidateVisual();
            Unloaded += (_, _) => ReleaseSelectionCapture();
            IsVisibleChanged += (_, _) =>
            {
                if (!IsVisible) ReleaseSelectionCapture();
            };
        }

        private Rect ColorBounds => new(2, 2, Math.Max(0, ActualWidth - 4), Math.Max(0, ActualHeight - 4));

        protected override AutomationPeer OnCreateAutomationPeer() => new FrameworkElementAutomationPeer(this);

        protected override void OnRender(DrawingContext drawingContext)
        {
            base.OnRender(drawingContext);
            Rect bounds = ColorBounds;
            if (bounds.Width <= 0 || bounds.Height <= 0) return;
            drawingContext.PushClip(new RectangleGeometry(bounds, 5, 5));
            if (_isHue)
                drawingContext.DrawRectangle(_hueBrush, null, bounds);
            else
            {
                drawingContext.DrawRectangle(new SolidColorBrush(FromHsv(_palette._hue, 1, 1)), null, bounds);
                drawingContext.DrawRectangle(_whiteBrush, null, bounds);
                drawingContext.DrawRectangle(_blackBrush, null, bounds);
            }
            drawingContext.Pop();
            Brush borderBrush = TryFindResource("InputBorderBrush") as Brush ?? Brushes.Gray;
            if (IsKeyboardFocused) borderBrush = TryFindResource("AccentBrush") as Brush ?? Brushes.DeepSkyBlue;
            drawingContext.DrawRoundedRectangle(null, new Pen(borderBrush, IsKeyboardFocused ? 2 : 1), bounds, 5, 5);

            double horizontalFraction = _isHue ? _palette._hue / 360 : _palette._saturation;
            double verticalFraction = _isHue ? 0.5 : 1 - _palette._value;
            double radius = _isHue ? 7 : 6;
            double insetX = Math.Min(radius + 1, bounds.Width / 2);
            double insetY = Math.Min(radius + 1, bounds.Height / 2);
            var center = new Point(
                Math.Clamp(bounds.Left + horizontalFraction * bounds.Width, bounds.Left + insetX, bounds.Right - insetX),
                Math.Clamp(bounds.Top + verticalFraction * bounds.Height, bounds.Top + insetY, bounds.Bottom - insetY));
            Color markerColor = _isHue ? FromHsv(_palette._hue, 1, 1) : _palette._selectedColor;
            drawingContext.DrawEllipse(new SolidColorBrush(markerColor), new Pen(Brushes.Black, 3.5), center, radius, radius);
            drawingContext.DrawEllipse(null, new Pen(Brushes.White, 2), center, radius, radius);
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonDown(e);
            Focus();
            CaptureMouse();
            SelectAtPosition(e.GetPosition(this));
            e.Handled = true;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (!IsMouseCaptured) return;
            if (e.LeftButton != MouseButtonState.Pressed)
            {
                ReleaseSelectionCapture();
                return;
            }
            SelectAtPosition(e.GetPosition(this));
            e.Handled = true;
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonUp(e);
            if (!IsMouseCaptured) return;
            try { SelectAtPosition(e.GetPosition(this)); }
            finally { ReleaseSelectionCapture(); }
            e.Handled = true;
        }

        private void SelectAtPosition(Point position)
        {
            Rect bounds = ColorBounds;
            if (bounds.Width <= 0 || bounds.Height <= 0) return;
            double horizontalFraction = Math.Clamp((position.X - bounds.Left) / bounds.Width, 0, 1);
            if (_isHue)
                _palette.SelectColor(Math.Min(horizontalFraction * 360, 359.999), _palette._saturation, _palette._value);
            else
                _palette.SelectColor(_palette._hue, horizontalFraction, 1 - (position.Y - bounds.Top) / bounds.Height);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            double step = (Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? 10 : 1;
            if (_isHue)
            {
                double hue;
                switch (e.Key)
                {
                    case Key.Left:
                    case Key.Down: hue = _palette._hue - step; break;
                    case Key.Right:
                    case Key.Up: hue = _palette._hue + step; break;
                    case Key.Home: hue = 0; break;
                    case Key.End: hue = 359; break;
                    default: return;
                }
                _palette.SelectColor(hue, _palette._saturation, _palette._value);
            }
            else
            {
                double saturation = _palette._saturation;
                double brightness = _palette._value;
                switch (e.Key)
                {
                    case Key.Left: saturation -= step / 100; break;
                    case Key.Right: saturation += step / 100; break;
                    case Key.Down: brightness -= step / 100; break;
                    case Key.Up: brightness += step / 100; break;
                    default: return;
                }
                _palette.SelectColor(_palette._hue, saturation, brightness);
            }
            e.Handled = true;
        }

        protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e)
        {
            base.OnGotKeyboardFocus(e);
            InvalidateVisual();
        }

        protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e)
        {
            base.OnLostKeyboardFocus(e);
            InvalidateVisual();
        }

        private void ReleaseSelectionCapture()
        {
            if (IsMouseCaptured) ReleaseMouseCapture();
        }
    }

    #endregion
}
