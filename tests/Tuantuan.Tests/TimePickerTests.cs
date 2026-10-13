using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Markup;
using System.Windows.Media;
using Tuantuan.Features;
using Xunit;
using Xunit.Abstractions;

namespace Tuantuan.Tests;

/// <summary>在现有隔离 STA 中验证时间提交边界和日历模板导航，不创建桌面窗口。</summary>
[Collection("Hidden WPF draft lifecycle")]
public sealed class TimePickerTests(HiddenWpfHost host, ITestOutputHelper output)
{
    [Theory]
    [InlineData(null, "提醒时间")]
    [InlineData("待办到期时间", "待办到期时间")]
    public void TimePicker_ContextLabel_NamesEditorButtonAndNumberSelectors(string? label, string expectedLabel)
    {
        host.Run(() =>
        {
            TimePicker picker = label is null ? new() : new(label);
            Grid root = Assert.IsType<Grid>(picker.Content);
            TextBox editor = Assert.Single(root.Children.OfType<TextBox>());
            Button openButton = Assert.Single(root.Children.OfType<Button>());
            Popup popup = Assert.Single(root.Children.OfType<Popup>());

            Assert.Equal($"{expectedLabel}，时:分", AutomationProperties.GetName(editor));
            Assert.Equal($"选择{expectedLabel}", AutomationProperties.GetName(openButton));
            Assert.Equal(new[] { $"{expectedLabel}小时", $"{expectedLabel}分钟", $"{expectedLabel}秒" },
                Descendants(popup.Child).OfType<ComboBox>().Select(AutomationProperties.GetName));
            Assert.False(popup.IsOpen);
            Assert.Equal("", picker.Text);
        });
    }

    [Theory]
    [InlineData(140)]
    [InlineData(190)]
    public void DatePicker_SingleLineAtMinimumCardWidth_FitsDateWithoutExtraPadding(double width)
    {
        host.Run(() =>
        {
            var datePicker = new DatePicker
            {
                SelectedDate = new DateTime(2026, 10, 28), Language = XmlLanguage.GetLanguage("zh-CN"),
                FontFamily = new FontFamily("Microsoft YaHei UI"), FontSize = 13
            };
            datePicker.Resources.MergedDictionaries.Add(new ResourceDictionary
            {
                Source = new Uri("/Tuantuan;component/Resources/Styles.xaml", UriKind.Relative)
            });
            datePicker.Measure(new Size(width, double.PositiveInfinity));
            datePicker.Arrange(new Rect(0, 0, width, datePicker.DesiredSize.Height));
            datePicker.UpdateLayout();
            DatePickerTextBox textBox = Assert.IsType<DatePickerTextBox>(datePicker.Template.FindName("PART_TextBox", datePicker));
            output.WriteLine($"日期控件 {datePicker.ActualWidth:0.##} × {datePicker.ActualHeight:0.##} DIP；文本={textBox.Text}；文字范围 {textBox.ExtentWidth:0.##} / 可视范围 {textBox.ViewportWidth:0.##} DIP。");
            Assert.InRange(datePicker.DesiredSize.Height, 32, 36);
            Assert.True(textBox.ExtentWidth <= textBox.ViewportWidth + 0.1, "最小卡片宽度应完整显示日期，不需要横向滚动。");
        });
    }

    [Fact]
    public void TimePicker_SelectValues_LeavesInvalidDraftUntouchedUntilExplicitApply()
    {
        host.Run(() =>
        {
            var picker = new TimePicker { Text = "明早九点（未完成）" };
            int changes = 0;
            picker.TextChanged += (_, _) => changes++;
            Popup popup = (Popup)typeof(TimePicker).GetField("_popup", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(picker)!;
            ComboBox[] selectors = Descendants(popup.Child).OfType<ComboBox>().ToArray();
            Assert.Equal(3, selectors.Length);
            selectors[0].SelectedIndex = 23;
            selectors[1].SelectedIndex = 59;
            selectors[2].SelectedIndex = 47;

            Assert.Equal("明早九点（未完成）", picker.Text);
            Assert.Equal(0, changes);
            Button applyButton = Assert.Single(Descendants(popup.Child).OfType<Button>());
            applyButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            Assert.Equal("23:59:47", picker.Text);
            Assert.Equal(1, changes);
            Assert.False(popup.IsOpen);
        });
    }

    [Theory]
    [InlineData("9:05", true, 9, 5, 0)]
    [InlineData("09:05:59", true, 9, 5, 59)]
    [InlineData("23:59:59", true, 23, 59, 59)]
    [InlineData("24:00", false, 0, 0, 0)]
    [InlineData("09:60", false, 0, 0, 0)]
    [InlineData("09:", false, 0, 0, 0)]
    [InlineData("明早九点", false, 0, 0, 0)]
    public void TimePicker_TryParseTime_AcceptsExistingFormatsAndRejectsIncompleteInput(string input, bool valid, int hour, int minute, int second)
    {
        Assert.Equal(valid, TimePicker.TryParseTime(input, out TimeOnly time));
        if (valid) Assert.Equal(new TimeOnly(hour, minute, second), time);
    }

    [Fact]
    public void DatePicker_CustomCalendarTemplate_KeepsDateSelectionAndMonthYearNavigation()
    {
        host.Run(() =>
        {
            var datePicker = new DatePicker { SelectedDate = new DateTime(2026, 10, 7), DisplayDate = new DateTime(2026, 10, 7) };
            datePicker.Resources.MergedDictionaries.Add(new ResourceDictionary
            {
                Source = new Uri("/Tuantuan;component/Resources/Styles.xaml", UriKind.Relative)
            });
            datePicker.Measure(new Size(190, 38));
            datePicker.ApplyTemplate();
            Assert.IsType<DatePickerTextBox>(datePicker.Template.FindName("PART_TextBox", datePicker));
            Assert.IsType<Button>(datePicker.Template.FindName("PART_Button", datePicker));
            Popup popup = Assert.IsType<Popup>(datePicker.Template.FindName("PART_Popup", datePicker));
            Calendar calendar = Assert.IsType<Calendar>(popup.Child);
            calendar.Measure(new Size(320, 400));
            calendar.Arrange(new Rect(0, 0, 320, 400));
            calendar.UpdateLayout();

            CalendarItem calendarItem = Assert.Single(VisualDescendants(calendar).OfType<CalendarItem>());
            Assert.Equal(42, VisualDescendants(calendarItem).OfType<CalendarDayButton>().Count());
            Button nextButton = Assert.IsType<Button>(calendarItem.Template.FindName("PART_NextButton", calendarItem));
            nextButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(11, calendar.DisplayDate.Month);
            Assert.Equal(new DateTime(2026, 10, 7), datePicker.SelectedDate);

            Button headerButton = Assert.IsType<Button>(calendarItem.Template.FindName("PART_HeaderButton", calendarItem));
            headerButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(CalendarMode.Year, calendar.DisplayMode);
            headerButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(CalendarMode.Decade, calendar.DisplayMode);

            calendar.DisplayMode = CalendarMode.Month;
            calendar.DisplayDate = new DateTime(2026, 10, 1);
            calendar.UpdateLayout();
            CalendarDayButton day = Assert.Single(VisualDescendants(calendarItem).OfType<CalendarDayButton>(), button => Equals(button.DataContext, new DateTime(2026, 10, 12)));
            day.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(new DateTime(2026, 10, 12), datePicker.SelectedDate);
            Assert.False(popup.IsOpen);
        });
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
    {
        foreach (object child in LogicalTreeHelper.GetChildren(parent))
        {
            if (child is not DependencyObject dependency) continue;
            yield return dependency;
            foreach (DependencyObject descendant in Descendants(dependency)) yield return descendant;
        }
    }

    private static IEnumerable<DependencyObject> VisualDescendants(DependencyObject parent)
    {
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(parent, index);
            yield return child;
            foreach (DependencyObject descendant in VisualDescendants(child)) yield return descendant;
        }
    }
}
