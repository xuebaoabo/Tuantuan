using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Tuantuan.Data;
using Tuantuan.Features;
using Xunit;

namespace Tuantuan.Tests;

/// <summary>待办到期时间只预填新提醒编辑器；明确保存前不创建或修改提醒计划。</summary>
[Collection("Hidden WPF draft lifecycle")]
public sealed class ReminderPrefillTests(HiddenWpfHost host)
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ShowNewReminder_TodoDeadline_PrefillsTimedDeadlineAndPreservesDateOnlyDefault(bool hasDueTime)
    {
        string directory = Path.Combine(Path.GetTempPath(), "TuantuanReminderPrefillTests", Guid.NewGuid().ToString("N"));
        try
        {
            host.Run(() =>
            {
                var store = new DataStore(directory);
                store.Initialize();
                var todo = new TodoItem
                {
                    Title = "提交待办", DueDate = new DateOnly(2036, 4, 17),
                    DueTime = hasDueTime ? new TimeOnly(9, 45, 30) : null
                };
                store.SaveTodo(todo);
                var existing = new Reminder
                {
                    Title = "原来的关联提醒", TodoId = todo.Id, DueUtc = DateTimeOffset.UtcNow.AddHours(2)
                };
                store.SaveReminder(existing);
                Reminder original = Assert.Single(store.LoadReminders());
                DateTime before = DateTime.Now.AddMinutes(5).AddSeconds(-1);
                var window = new RemindersWindow(store, todo.Id);
                DateTime after = DateTime.Now.AddMinutes(5);
                try
                {
                    DatePicker datePicker = Assert.Single(Descendants(window).OfType<DatePicker>(),
                        control => AutomationProperties.GetName(control) == "提醒开始日期");
                    TextBox timeEditor = FindTextBox(window, "提醒时间，时:分");
                    Assert.True(TimePicker.TryParseTime(timeEditor.Text, out TimeOnly time));
                    Assert.NotNull(datePicker.SelectedDate);
                    DateTime localDue = datePicker.SelectedDate.Value.Date + time.ToTimeSpan();
                    Assert.Equal(todo.Title, FindTextBox(window, "提醒事项").Text);
                    if (hasDueTime)
                    {
                        DateTime expected = ReminderSchedule.ResolveLocalTime(todo.DueDate.Value, todo.DueTime!.Value, TimeZoneInfo.Local).LocalDateTime;
                        Assert.Equal(expected, localDue);
                    }
                    else Assert.InRange(localDue, before, after);
                    Assert.Equal(original, Assert.Single(store.LoadReminders()));
                    Assert.Empty(store.LoadPendingOccurrences());

                    Button saveButton = Assert.Single(Descendants(window).OfType<Button>(), control => Equals(control.Content, "保存提醒"));
                    saveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

                    Reminder saved = Assert.Single(store.LoadReminders(), reminder => reminder.Id != original.Id);
                    Assert.Equal(todo.Id, saved.TodoId);
                    Assert.Equal(time, saved.LocalTime);
                    Assert.Equal(ReminderSchedule.ResolveLocalTime(DateOnly.FromDateTime(localDue), time, TimeZoneInfo.Local), saved.DueUtc);
                    Assert.Equal(original, Assert.Single(store.LoadReminders(), reminder => reminder.Id == original.Id));
                }
                finally { window.Close(); }
            });
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    private static TextBox FindTextBox(Window window, string name) =>
        Assert.Single(Descendants(window).OfType<TextBox>(), control => AutomationProperties.GetName(control) == name);

    private static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
    {
        foreach (object child in LogicalTreeHelper.GetChildren(parent))
        {
            if (child is not DependencyObject dependency) continue;
            yield return dependency;
            foreach (DependencyObject descendant in Descendants(dependency)) yield return descendant;
        }
    }
}
