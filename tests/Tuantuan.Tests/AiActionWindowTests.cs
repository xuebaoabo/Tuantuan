using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using Tuantuan.AI;
using Tuantuan.Data;
using Tuantuan.Features;
using Xunit;

namespace Tuantuan.Tests;

/// <summary>在隔离 STA 中验证候选确认和草稿关闭边界，不显示窗口或写入业务数据。</summary>
[Collection("Hidden WPF draft lifecycle")]
public sealed class AiActionWindowTests(HiddenWpfHost host)
{
    [Fact]
    public void Close_EditedNote_SavesPendingDraftWithoutConfirming()
    {
        var proposal = new AiActionProposal { Kind = AiActionKind.Note, Title = "原始标题", Body = "原始正文" };
        var draftList = new List<AiActionProposal>();
        int confirmationCount = 0;
        RunWithEditor(proposal, _ => confirmationCount++, draftList.Add, window =>
        {
            string editedBody = $"第一行{Environment.NewLine}第二行";
            Field<TextBox>(window, "_titleBox").Text = "修改后的标题";
            Field<TextBox>(window, "_bodyBox").Text = editedBody;

            window.Close();

            AiActionProposal draft = Assert.Single(draftList);
            Assert.Equal(0, confirmationCount);
            Assert.Equal(proposal.Id, draft.Id);
            Assert.Equal("修改后的标题", draft.Title);
            Assert.Equal(editedBody, draft.Body);
            Assert.Equal(AiActionStatus.Pending, draft.Status);
            Assert.Equal("原始标题", proposal.Title);
        });
    }

    [Fact]
    public void Confirm_EditedTodo_SubmitsEditedFieldsOnceAndSkipsClosingDraftWrite()
    {
        var proposal = new AiActionProposal { Kind = AiActionKind.Todo, Title = "原待办", Body = "原说明" };
        var confirmedList = new List<AiActionProposal>();
        var draftList = new List<AiActionProposal>();
        RunWithEditor(proposal, confirmedList.Add, draftList.Add, window =>
        {
            bool wasClosed = false;
            window.Closed += (_, _) => wasClosed = true;
            Field<TextBox>(window, "_titleBox").Text = "准备面试";
            Field<TextBox>(window, "_bodyBox").Text = "复习项目经验";
            Field<DatePicker>(window, "_datePicker").SelectedDate = new DateTime(2036, 5, 21);
            Field<ComboBox>(window, "_priorityBox").SelectedIndex = 2;
            Button confirmButton = Field<Button>(window, "_confirmButton");

            confirmButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            confirmButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            AiActionProposal confirmed = Assert.Single(confirmedList);
            Assert.Equal(proposal.Id, confirmed.Id);
            Assert.Equal("准备面试", confirmed.Title);
            Assert.Equal("复习项目经验", confirmed.Body);
            Assert.Equal(new DateOnly(2036, 5, 21), confirmed.DueDate);
            Assert.Equal(2, confirmed.Priority);
            Assert.True(wasClosed);
            Assert.Empty(draftList);
        });
    }

    [Theory]
    [InlineData(false, "")]
    [InlineData(true, "")]
    [InlineData(false, "09:30")]
    public void Confirm_MissingReminderDateOrTime_RejectsCreationButCloseKeepsPartialDraft(bool hasDate, string timeText)
    {
        var proposal = new AiActionProposal { Kind = AiActionKind.Reminder, Title = "尚待补充", TimeZoneId = "UTC" };
        var draftList = new List<AiActionProposal>();
        int confirmationCount = 0;
        RunWithEditor(proposal, _ => confirmationCount++, draftList.Add, window =>
        {
            bool wasClosed = false;
            window.Closed += (_, _) => wasClosed = true;
            Field<DatePicker>(window, "_datePicker").SelectedDate = hasDate ? new DateTime(2036, 5, 21) : null;
            Field<TimePicker>(window, "_timeBox").Text = timeText;

            ClickConfirm(window);

            Assert.Equal(0, confirmationCount);
            Assert.False(wasClosed);
            Assert.Contains("请选择明确", StatusText(window));
            window.Close();

            AiActionProposal draft = Assert.Single(draftList);
            Assert.True(wasClosed);
            Assert.Equal(hasDate ? new DateOnly(2036, 5, 21) : (DateOnly?)null, draft.ReminderDate);
            Assert.Equal(timeText.Length == 0 ? (TimeOnly?)null : new TimeOnly(9, 30), draft.ReminderTime);
            Assert.Equal(AiActionStatus.Pending, draft.Status);
        });
    }

    [Fact]
    public void Close_InvalidReminderTime_KeepsOriginalTextAndBlocksClosingUntilCorrected()
    {
        var proposal = new AiActionProposal
        {
            Kind = AiActionKind.Reminder, Title = "输入尚未完成", ReminderDate = new DateOnly(2036, 5, 21), TimeZoneId = "UTC"
        };
        var draftList = new List<AiActionProposal>();
        int confirmationCount = 0;
        RunWithEditor(proposal, _ => confirmationCount++, draftList.Add, window =>
        {
            bool wasClosed = false;
            window.Closed += (_, _) => wasClosed = true;
            TimePicker timeBox = Field<TimePicker>(window, "_timeBox");
            timeBox.Text = "明早九点（未完成）";

            ClickConfirm(window);
            window.Close();

            Assert.False(wasClosed);
            Assert.Equal(0, confirmationCount);
            Assert.Empty(draftList);
            Assert.Equal("明早九点（未完成）", timeBox.Text);
            Assert.Contains("时间尚未完成", StatusText(window));

            timeBox.Text = "09:45:12";
            window.Close();

            Assert.True(wasClosed);
            Assert.Equal(new TimeOnly(9, 45, 12), Assert.Single(draftList).ReminderTime);
            Assert.Equal(0, confirmationCount);
        });
    }

    [Fact]
    public void Confirm_CallbackFails_KeepsEditsAndAllowsRetryWithoutSavingPendingAfterSuccess()
    {
        var proposal = new AiActionProposal { Kind = AiActionKind.Note, Title = "重试创建" };
        var confirmedList = new List<AiActionProposal>();
        var draftList = new List<AiActionProposal>();
        int attemptCount = 0;
        RunWithEditor(proposal, edited =>
        {
            attemptCount++;
            if (attemptCount == 1) throw new InvalidOperationException("模拟创建失败");
            confirmedList.Add(edited);
        }, draftList.Add, window =>
        {
            bool wasClosed = false;
            window.Closed += (_, _) => wasClosed = true;
            Field<TextBox>(window, "_bodyBox").Text = "保留这段内容";

            ClickConfirm(window);

            Assert.False(wasClosed);
            Assert.True(Field<Button>(window, "_confirmButton").IsEnabled);
            Assert.Equal("保留这段内容", Field<TextBox>(window, "_bodyBox").Text);
            Assert.Contains("模拟创建失败", StatusText(window));
            Assert.Empty(confirmedList);
            Assert.Empty(draftList);

            ClickConfirm(window);

            Assert.Equal(2, attemptCount);
            Assert.True(wasClosed);
            Assert.Equal("保留这段内容", Assert.Single(confirmedList).Body);
            Assert.Empty(draftList);
        });
    }

    [Fact]
    public void Close_DraftCallbackFails_BlocksClosingAndRetriesUnchangedDraft()
    {
        var proposal = new AiActionProposal { Kind = AiActionKind.Note, Title = "候选草稿" };
        var draftList = new List<AiActionProposal>();
        int saveCount = 0;
        int confirmationCount = 0;
        RunWithEditor(proposal, _ => confirmationCount++, edited =>
        {
            saveCount++;
            if (saveCount == 1) throw new IOException("模拟磁盘写入失败");
            draftList.Add(edited);
        }, window =>
        {
            bool wasClosed = false;
            window.Closed += (_, _) => wasClosed = true;
            Field<TextBox>(window, "_bodyBox").Text = "尚未保存的修改";

            window.Close();

            Assert.False(wasClosed);
            Assert.Empty(draftList);
            Assert.Equal("尚未保存的修改", Field<TextBox>(window, "_bodyBox").Text);
            Assert.Contains("候选未能保存", StatusText(window));

            window.Close();

            Assert.True(wasClosed);
            Assert.Equal(2, saveCount);
            Assert.Equal(0, confirmationCount);
            Assert.Equal("尚未保存的修改", Assert.Single(draftList).Body);
        });
    }

    [Fact]
    public void Confirm_EmptyTitle_IsNotDefaultAndRequiresTitleWhileCloseKeepsDraft()
    {
        var proposal = new AiActionProposal { Kind = AiActionKind.Note, Title = "原标题" };
        var draftList = new List<AiActionProposal>();
        int confirmationCount = 0;
        RunWithEditor(proposal, _ => confirmationCount++, draftList.Add, window =>
        {
            Button confirmButton = Field<Button>(window, "_confirmButton");
            Assert.Equal("确认创建", confirmButton.Content);
            Assert.False(confirmButton.IsDefault);
            Assert.True(Field<TextBox>(window, "_bodyBox").AcceptsReturn);
            Field<TextBox>(window, "_titleBox").Text = "";

            confirmButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            Assert.Equal(0, confirmationCount);
            Assert.Contains("请填写标题", StatusText(window));
            window.Close();
            Assert.Empty(Assert.Single(draftList).Title);
        });
    }

    [Fact]
    public void Confirm_WeeklyReminder_RequiresWeekdayAndPreviewsActualFirstOccurrence()
    {
        var startDate = new DateOnly(2036, 1, 1);
        DateOnly expectedFirstDate = startDate.AddDays(3);
        int selectedWeekday = (int)expectedFirstDate.DayOfWeek;
        var proposal = new AiActionProposal
        {
            Kind = AiActionKind.Reminder, Title = "每周复盘", ReminderDate = startDate,
            ReminderTime = new TimeOnly(9, 5, 7), TimeZoneId = "UTC", Repeat = RepeatKind.Once
        };
        var confirmedList = new List<AiActionProposal>();
        RunWithEditor(proposal, confirmedList.Add, _ => { }, window =>
        {
            Field<ComboBox>(window, "_repeatBox").SelectedIndex = (int)RepeatKind.Weekly;
            Assert.Equal(Visibility.Visible, Field<WrapPanel>(window, "_weekdaysPanel").Visibility);

            ClickConfirm(window);

            Assert.Empty(confirmedList);
            Assert.Contains("至少需要选择一个星期", StatusText(window));
            Field<List<CheckBox>>(window, "_weekdayCheckList")[selectedWeekday].IsChecked = true;
            string summary = Field<TextBlock>(window, "_scheduleSummary").Text;
            Assert.Contains("时区：UTC", summary);
            Assert.Contains($"首次提醒：{expectedFirstDate:yyyy-MM-dd} 09:05:07 +00:00", summary);
            Assert.Contains("从开始日期起", summary);

            ClickConfirm(window);

            AiActionProposal confirmed = Assert.Single(confirmedList);
            Assert.Equal(startDate, confirmed.ReminderDate);
            Assert.Equal(RepeatKind.Weekly, confirmed.Repeat);
            Assert.Equal(1 << selectedWeekday, confirmed.WeekdaysMask);
        });
    }

    [Fact]
    public void ReminderPreview_InvalidDaylightSavingTime_ShowsResolvedOccurrenceAndRetainsRequestedTime()
    {
        var marchFirst = new DateOnly(2036, 3, 1);
        DateOnly transitionDate = marchFirst.AddDays((7 - (int)marchFirst.DayOfWeek) % 7 + 7);
        var proposal = new AiActionProposal
        {
            Kind = AiActionKind.Reminder, Title = "夏令时边界", ReminderDate = transitionDate,
            ReminderTime = new TimeOnly(2, 30), TimeZoneId = "Eastern Standard Time"
        };
        var confirmedList = new List<AiActionProposal>();
        RunWithEditor(proposal, confirmedList.Add, _ => { }, window =>
        {
            string summary = Field<TextBlock>(window, "_scheduleSummary").Text;
            Assert.Contains("时区：Eastern Standard Time", summary);
            Assert.Contains($"首次提醒：{transitionDate:yyyy-MM-dd} 03:00:00 -04:00", summary);
            Assert.Contains("夏令时跳转", summary);

            ClickConfirm(window);

            AiActionProposal confirmed = Assert.Single(confirmedList);
            Assert.Equal(transitionDate, confirmed.ReminderDate);
            Assert.Equal(new TimeOnly(2, 30), confirmed.ReminderTime);
        });
    }

    private void RunWithEditor(AiActionProposal proposal, Action<AiActionProposal> confirm, Action<AiActionProposal> saveDraft, Action<AiActionWindow> testBody)
    {
        host.Run(() =>
        {
            var window = new AiActionWindow(proposal, confirm, saveDraft);
            bool isClosed = false;
            window.Closed += (_, _) => isClosed = true;
            try
            {
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window).Handle);
                Assert.False(window.IsVisible);
                testBody(window);
            }
            finally
            {
                for (int closeAttempt = 0; closeAttempt < 2 && !isClosed; closeAttempt++)
                {
                    // 未完成时间会阻止关闭；清理先移除该输入，避免污染后续隔离测试。
                    Field<TimePicker>(window, "_timeBox").Text = "";
                    window.Close();
                }
                Assert.True(isClosed, "测试窗口未能关闭，不能污染后续隔离测试。");
            }
        });
    }

    private static void ClickConfirm(AiActionWindow window) =>
        Field<Button>(window, "_confirmButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static string StatusText(AiActionWindow window) =>
        ((TextBlock)typeof(CardWindow).GetProperty("StatusText", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!).Text;

    private static T Field<T>(AiActionWindow window, string fieldName) =>
        (T)typeof(AiActionWindow).GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
}
