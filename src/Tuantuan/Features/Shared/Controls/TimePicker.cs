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
public sealed class TimePicker : UserControl
{
    #region 控件与文本状态
    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(
        nameof(Text), typeof(string), typeof(TimePicker), new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, UpdateEditorText));
    private readonly TextBox _textBox;
    private readonly Popup _popup;
    private readonly ComboBox _hourBox;
    private readonly ComboBox _minuteBox;
    private readonly ComboBox _secondBox;
    private readonly Button _openButton;
    #endregion

    public TimePicker() : this("提醒时间") { }

    internal TimePicker(string label)
    {
        var view = new TimePickerView();
        view.Content = null;
        Content = view.Root;
        _textBox = view.Editor;
        _popup = view.SelectorPopup;
        _popup.PlacementTarget = view.Root;
        _hourBox = view.HourBox;
        _minuteBox = view.MinuteBox;
        _secondBox = view.SecondBox;
        _openButton = view.OpenButton;
        InitializeNumberSelector(_hourBox, 24, $"{label}小时");
        InitializeNumberSelector(_minuteBox, 60, $"{label}分钟");
        InitializeNumberSelector(_secondBox, 60, $"{label}秒");
        Focusable = false;
        MinHeight = 36;
        AutomationProperties.SetName(_textBox, $"{label}，时:分");
        AutomationProperties.SetName(view.OpenButton, $"选择{label}");
        _textBox.TextChanged += (_, e) =>
        {
            _textBox.ClearValue(BorderBrushProperty);
            _textBox.ToolTip = "可输入时:分，或时:分:秒";
            if (Text != _textBox.Text) SetCurrentValue(TextProperty, _textBox.Text);
            TextChanged?.Invoke(this, e);
        };
        view.OpenButton.Click += (_, _) => OpenTimeSelector();
        view.ApplyButton.Click += (_, _) =>
        {
            Text = new TimeOnly(_hourBox.SelectedIndex, _minuteBox.SelectedIndex, _secondBox.SelectedIndex).ToString("HH:mm:ss", CultureInfo.InvariantCulture);
            _popup.IsOpen = false;
            _textBox.Focus();
            _textBox.SelectAll();
        };
        view.SelectorBorder.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            _popup.IsOpen = false;
            _textBox.Focus();
            e.Handled = true;
        };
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

    internal void SetInputLabel(string label)
    {
        AutomationProperties.SetName(_textBox, $"{label}，时:分");
        AutomationProperties.SetName(_openButton, $"选择{label}");
        AutomationProperties.SetName(_hourBox, $"{label}小时");
        AutomationProperties.SetName(_minuteBox, $"{label}分钟");
        AutomationProperties.SetName(_secondBox, $"{label}秒");
    }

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

    private static void InitializeNumberSelector(ComboBox selector, int count, string label)
    {
        selector.ItemsSource = Enumerable.Range(0, count).Select(number => number.ToString("00", CultureInfo.InvariantCulture)).ToArray();
        selector.SelectedIndex = 0;
        AutomationProperties.SetName(selector, label);
    }

    private static void UpdateEditorText(DependencyObject sender, DependencyPropertyChangedEventArgs e)
    {
        var picker = (TimePicker)sender;
        string text = e.NewValue as string ?? "";
        if (picker._textBox.Text != text) picker._textBox.Text = text;
    }
    #endregion
}
