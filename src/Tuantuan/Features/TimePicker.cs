using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Path = System.Windows.Shapes.Path;

namespace Tuantuan.Features;

/// <summary>保留原始时间草稿，并通过独立选择层明确提交时、分、秒。</summary>
internal sealed class TimePicker : UserControl
{
    #region 控件与文本状态
    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(
        nameof(Text), typeof(string), typeof(TimePicker), new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, UpdateEditorText));
    private readonly TextBox _textBox = new() { Padding = new Thickness(9, 7, 29, 7), VerticalContentAlignment = VerticalAlignment.Center };
    private readonly Popup _popup = new() { AllowsTransparency = true, StaysOpen = false, Placement = PlacementMode.Bottom, VerticalOffset = 6 };
    private readonly ComboBox _hourBox;
    private readonly ComboBox _minuteBox;
    private readonly ComboBox _secondBox;
    #endregion

    internal TimePicker(string label = "提醒时间")
    {
        _hourBox = CreateNumberSelector(24, $"{label}小时");
        _minuteBox = CreateNumberSelector(60, $"{label}分钟");
        _secondBox = CreateNumberSelector(60, $"{label}秒");
        Focusable = false;
        MinHeight = 36;
        AutomationProperties.SetName(_textBox, $"{label}，时:分");
        InputMethod.SetIsInputMethodEnabled(_textBox, true);
        _textBox.TextChanged += (_, e) =>
        {
            _textBox.ClearValue(BorderBrushProperty);
            _textBox.ToolTip = "可输入时:分，或时:分:秒";
            if (Text != _textBox.Text) SetCurrentValue(TextProperty, _textBox.Text);
            TextChanged?.Invoke(this, e);
        };
        var root = new Grid();
        root.Children.Add(_textBox);
        var openButton = new Button
        {
            Width = 27, Height = 28, MinHeight = 0, Padding = new Thickness(6),
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 3, 0), Background = Brushes.Transparent, BorderThickness = new Thickness(0),
            ToolTip = "选择时间", Content = new Path
            {
                Data = Geometry.Parse("M 8,1 A 7,7 0 1 1 7.99,1 M 8,4 L 8,8 11,10"),
                StrokeThickness = 1.3, Stretch = Stretch.Uniform, Width = 14, Height = 14
            }
        };
        ((Path)openButton.Content).SetResourceReference(Path.StrokeProperty, "MutedBrush");
        AutomationProperties.SetName(openButton, $"选择{label}");
        openButton.Click += (_, _) => OpenTimeSelector();
        root.Children.Add(openButton);
        _popup.PlacementTarget = root;
        _popup.Child = BuildTimeSelector();
        root.Children.Add(_popup);
        Content = root;
        Unloaded += (_, _) => _popup.IsOpen = false;
        _textBox.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Down && (Keyboard.Modifiers & ModifierKeys.Alt) != 0)
            {
                OpenTimeSelector();
                e.Handled = true;
            }
        };
    }

    /// <summary>未提交的原始输入；非法或不完整文字也会原样保留。</summary>
    public string Text
    {
        get => (string)GetValue(TextProperty);
        set => SetValue(TextProperty, value ?? "");
    }

    /// <summary>文本实际改变时通知编辑器，不因仅打开选择层而触发。</summary>
    internal event TextChangedEventHandler? TextChanged;

    /// <summary>保存校验失败时标出时间字段；继续编辑会清除视觉错误，不改动原始文字。</summary>
    internal void ShowValidationError()
    {
        _textBox.SetResourceReference(BorderBrushProperty, "TimeValidationBorderBrush");
        _textBox.ToolTip = "请输入有效的24小时时间，例如09:30或09:30:15";
        _textBox.Focus();
    }

    /// <summary>仅接受 24 小时时间，兼容既有 HH:mm 与 HH:mm:ss 草稿。</summary>
    internal static bool TryParseTime(string text, out TimeOnly time) => TimeOnly.TryParseExact(
        text.Trim(), ["H:mm", "HH:mm", "H:mm:ss", "HH:mm:ss"], CultureInfo.InvariantCulture, DateTimeStyles.None, out time);

    #region 时间选择
    private FrameworkElement BuildTimeSelector()
    {
        var panel = new StackPanel { Width = 224 };
        panel.Children.Add(new TextBlock { Text = "选择时间", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 12) });
        var selectors = new Grid();
        selectors.ColumnDefinitions.Add(new ColumnDefinition());
        selectors.ColumnDefinitions.Add(new ColumnDefinition());
        selectors.ColumnDefinitions.Add(new ColumnDefinition());
        ComboBox[] selectorArray = [_hourBox, _minuteBox, _secondBox];
        string[] labelArray = ["时", "分", "秒"];
        for (int index = 0; index < selectorArray.Length; index++)
        {
            var column = new StackPanel { Margin = new Thickness(index == 0 ? 0 : 6, 0, 0, 0) };
            var label = new TextBlock { Text = labelArray[index], FontSize = 11, Margin = new Thickness(2, 0, 0, 5) };
            label.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
            column.Children.Add(label);
            column.Children.Add(selectorArray[index]);
            Grid.SetColumn(column, index);
            selectors.Children.Add(column);
        }
        panel.Children.Add(selectors);
        var applyButton = new Button { Content = "使用这个时间", HorizontalAlignment = HorizontalAlignment.Stretch, IsDefault = true, Margin = new Thickness(0, 12, 0, 0) };
        applyButton.SetResourceReference(StyleProperty, "PrimaryButton");
        applyButton.Click += (_, _) =>
        {
            Text = new TimeOnly(_hourBox.SelectedIndex, _minuteBox.SelectedIndex, _secondBox.SelectedIndex).ToString("HH:mm:ss", CultureInfo.InvariantCulture);
            _popup.IsOpen = false;
            _textBox.Focus();
            _textBox.SelectAll();
        };
        panel.Children.Add(applyButton);
        var border = new Border
        {
            Child = panel, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(13), Padding = new Thickness(14)
        };
        border.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush");
        border.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
        border.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            _popup.IsOpen = false;
            _textBox.Focus();
            e.Handled = true;
        };
        return border;
    }

    private void OpenTimeSelector()
    {
        if (_popup.IsOpen) { _popup.IsOpen = false; return; }
        TimeOnly selectedTime = TryParseTime(Text, out TimeOnly parsedTime) ? parsedTime : TimeOnly.FromDateTime(DateTime.Now);
        _hourBox.SelectedIndex = selectedTime.Hour;
        _minuteBox.SelectedIndex = selectedTime.Minute;
        _secondBox.SelectedIndex = selectedTime.Second;
        _popup.IsOpen = true;
        _hourBox.Focus();
    }

    private static ComboBox CreateNumberSelector(int count, string label)
    {
        var selector = new ComboBox
        {
            ItemsSource = Enumerable.Range(0, count).Select(number => number.ToString("00", CultureInfo.InvariantCulture)).ToArray(),
            SelectedIndex = 0, MinWidth = 60, Padding = new Thickness(7, 7, 4, 7), MaxDropDownHeight = 180
        };
        AutomationProperties.SetName(selector, label);
        return selector;
    }

    private static void UpdateEditorText(DependencyObject sender, DependencyPropertyChangedEventArgs e)
    {
        var picker = (TimePicker)sender;
        string text = e.NewValue as string ?? "";
        if (picker._textBox.Text != text) picker._textBox.Text = text;
    }
    #endregion
}
