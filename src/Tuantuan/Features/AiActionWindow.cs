using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Tuantuan.AI;
using Tuantuan.Data;

namespace Tuantuan.Features;

/// <summary>编辑聊天生成的待确认候选；只有明确确认才调用创建操作，关闭仅保存候选。</summary>
internal sealed class AiActionWindow : CardWindow
{
    #region 候选与编辑控件
    private static readonly string[] WeekdayNameArray = ["日", "一", "二", "三", "四", "五", "六"];
    private readonly AiActionProposal _proposal;
    private readonly Action<AiActionProposal> _confirm;
    private readonly Action<AiActionProposal> _saveDraft;
    private readonly TextBox _titleBox = CreateTextBox("候选标题");
    private readonly TextBox _bodyBox = CreateTextBox("候选正文", true);
    private readonly DatePicker _datePicker = new();
    private readonly TimePicker _timeBox = new();
    private readonly ComboBox _priorityBox = new() { ItemsSource = new[] { "普通", "重要", "优先" } };
    private readonly ComboBox _repeatBox = new() { ItemsSource = new[] { "一次", "每天", "每周 · 指定星期" } };
    private readonly WrapPanel _weekdaysPanel = new();
    private readonly List<CheckBox> _weekdayCheckList = [];
    private readonly TextBlock _scheduleSummary = new() { TextWrapping = TextWrapping.Wrap, LineHeight = 19, FontSize = 11 };
    private readonly Button _confirmButton;
    private bool _isBusy;
    private bool _isConfirmed;
    #endregion

    internal AiActionWindow(AiActionProposal proposal, Action<AiActionProposal> confirm, Action<AiActionProposal> saveDraft)
        : base(GetActionTitle(proposal.Kind), "", "#ECF7FF", 390, 550)
    {
        ArgumentNullException.ThrowIfNull(confirm);
        ArgumentNullException.ThrowIfNull(saveDraft);
        if (proposal.Status != AiActionStatus.Pending) throw new InvalidOperationException("只能编辑待确认候选。");
        _proposal = proposal;
        _confirm = confirm;
        _saveDraft = saveDraft;
        _confirmButton = CreateButton("确认创建", ConfirmProposal, true);
        _confirmButton.IsDefault = false;
        AutomationProperties.SetName(_confirmButton, "确认创建");
        SetEditorPresentation(true);
        BuildEditorView();
        LoadProposal();
        _datePicker.SelectedDateChanged += (_, _) => RefreshScheduleSummary();
        _timeBox.TextChanged += (_, _) => RefreshScheduleSummary();
        _repeatBox.SelectionChanged += (_, _) => RefreshScheduleSummary();
        Closing += SaveDraftBeforeClosing;
        Loaded += (_, _) => _titleBox.Focus();
    }

    #region 表单与计划摘要
    private void BuildEditorView()
    {
        Body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var form = new StackPanel();
        form.Children.Add(BindBrush(new TextBlock
        {
            Text = "尚未创建，确认后保存。",
            TextWrapping = TextWrapping.Wrap, FontSize = 11, LineHeight = 18, 
        }, TextBlock.ForegroundProperty, "InfoTextBrush"));
        form.Children.Add(CreateLabel("标题（必填）"));
        _titleBox.MaxLength = AiActionProtocol.MaximumTitleCharacters;
        form.Children.Add(_titleBox);
        if (_proposal.Kind is AiActionKind.Note or AiActionKind.Todo)
        {
            string bodyLabel = _proposal.Kind == AiActionKind.Note ? "备忘正文" : "补充说明（可选）";
            form.Children.Add(CreateLabel(bodyLabel));
            AutomationProperties.SetName(_bodyBox, bodyLabel);
            _bodyBox.MaxLength = AiActionProtocol.MaximumBodyCharacters;
            _bodyBox.Height = _proposal.Kind == AiActionKind.Note ? 190 : 100;
            form.Children.Add(_bodyBox);
        }
        if (_proposal.Kind == AiActionKind.Todo)
        {
            form.Children.Add(CreateLabel("到期日期（可选）"));
            form.Children.Add(BuildDateSelector("待办到期日期"));
            form.Children.Add(CreateLabel("优先级"));
            AutomationProperties.SetName(_priorityBox, "待办优先级");
            form.Children.Add(_priorityBox);
        }
        else if (_proposal.Kind == AiActionKind.Reminder)
        {
            form.Children.Add(CreateLabel("开始日期（必填）"));
            form.Children.Add(BuildDateSelector("提醒开始日期"));
            form.Children.Add(CreateLabel("时间（必填）"));
            _timeBox.ToolTip = "24 小时制，可输入时:分或时:分:秒。";
            AutomationProperties.SetName(_timeBox, "提醒时间");
            form.Children.Add(_timeBox);
            form.Children.Add(CreateLabel("重复方式"));
            AutomationProperties.SetName(_repeatBox, "提醒重复方式");
            form.Children.Add(_repeatBox);
            for (int weekday = 0; weekday < WeekdayNameArray.Length; weekday++)
            {
                var weekdayCheck = new CheckBox
                {
                    Content = $"周{WeekdayNameArray[weekday]}", Tag = weekday, Margin = new Thickness(0, 9, 9, 0)
                };
                AutomationProperties.SetName(weekdayCheck, $"每周星期{WeekdayNameArray[weekday]}");
                weekdayCheck.Checked += (_, _) => RefreshScheduleSummary();
                weekdayCheck.Unchecked += (_, _) => RefreshScheduleSummary();
                _weekdayCheckList.Add(weekdayCheck);
                _weekdaysPanel.Children.Add(weekdayCheck);
            }
            form.Children.Add(_weekdaysPanel);
            form.Children.Add(CreateLabel("提醒预览"));
            AutomationProperties.SetName(_scheduleSummary, "提醒创建时间预览");
            _scheduleSummary.SetResourceReference(TextBlock.ForegroundProperty, "InfoTextBrush");
            form.Children.Add(_scheduleSummary);
        }
        Body.Children.Add(new ScrollViewer
        {
            Content = form, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Padding = new Thickness(0, 0, 4, 0)
        });
        var actions = new WrapPanel { Margin = new Thickness(0, 12, 0, 0) };
        actions.Children.Add(_confirmButton);
        Button keepDraftButton = CreateButton("保留候选", Close);
        keepDraftButton.ToolTip = "保存编辑内容并关闭，不创建事项";
        AutomationProperties.SetName(keepDraftButton, "保留候选并关闭");
        actions.Children.Add(keepDraftButton);
        Grid.SetRow(actions, 1);
        Body.Children.Add(actions);
    }

    private FrameworkElement BuildDateSelector(string label)
    {
        var dateRow = new Grid();
        dateRow.ColumnDefinitions.Add(new ColumnDefinition());
        dateRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _datePicker.Margin = new Thickness(0, 0, 6, 0);
        _datePicker.ToolTip = _proposal.Kind == AiActionKind.Todo
            ? "到期日期可留空；设置日期不会自动创建提醒。"
            : "点击日历选择日期；使用清空按钮保留为未指定。";
        AutomationProperties.SetName(_datePicker, label);
        _datePicker.Loaded += (_, _) =>
        {
            // DatePicker 会在非法输入失焦时回退文本；日历选择避免未完成草稿被静默替换。
            _datePicker.ApplyTemplate();
            if (_datePicker.Template.FindName("PART_TextBox", _datePicker) is DatePickerTextBox dateTextBox)
                dateTextBox.IsReadOnly = true;
        };
        dateRow.Children.Add(_datePicker);
        Button clearDateButton = CreateButton("清空", () => _datePicker.SelectedDate = null);
        clearDateButton.Margin = new Thickness(0);
        AutomationProperties.SetName(clearDateButton, $"清空{label}");
        Grid.SetColumn(clearDateButton, 1);
        dateRow.Children.Add(clearDateButton);
        return dateRow;
    }

    private void LoadProposal()
    {
        _titleBox.Text = _proposal.Title;
        _bodyBox.Text = _proposal.Body;
        _priorityBox.SelectedIndex = _proposal.Priority;
        DateOnly? date = _proposal.Kind == AiActionKind.Todo ? _proposal.DueDate : _proposal.ReminderDate;
        _datePicker.SelectedDate = date?.ToDateTime(TimeOnly.MinValue);
        _timeBox.Text = _proposal.ReminderTime?.ToString("HH:mm:ss", CultureInfo.InvariantCulture) ?? "";
        _repeatBox.SelectedIndex = (int)_proposal.Repeat;
        for (int weekday = 0; weekday < _weekdayCheckList.Count; weekday++)
            _weekdayCheckList[weekday].IsChecked = (_proposal.WeekdaysMask & (1 << weekday)) != 0;
        RefreshScheduleSummary();
    }

    private void RefreshScheduleSummary()
    {
        if (_proposal.Kind != AiActionKind.Reminder) return;
        _weekdaysPanel.Visibility = _repeatBox.SelectedIndex == (int)RepeatKind.Weekly ? Visibility.Visible : Visibility.Collapsed;
        string timeZoneText = $"时区：{_proposal.TimeZoneId}";
        if (!_datePicker.SelectedDate.HasValue || !TimePicker.TryParseTime(_timeBox.Text, out TimeOnly time))
        {
            _scheduleSummary.Text = $"{timeZoneText}\n请补充日期和时间。";
            return;
        }
        try
        {
            TimeZoneInfo zone = TimeZoneInfo.FindSystemTimeZoneById(_proposal.TimeZoneId);
            DateOnly date = DateOnly.FromDateTime(_datePicker.SelectedDate.Value);
            DateTimeOffset startUtc = ReminderSchedule.ResolveLocalTime(date, time, zone);
            int weekdaysMask = ReadWeekdaysMask();
            if (_repeatBox.SelectedIndex == (int)RepeatKind.Weekly && weekdaysMask == 0)
            {
                _scheduleSummary.Text = $"{timeZoneText}\n请选择至少一个星期。";
                return;
            }
            var reminder = new Reminder
            {
                DueUtc = startUtc, LocalTime = time, TimeZoneId = _proposal.TimeZoneId,
                Repeat = (RepeatKind)_repeatBox.SelectedIndex, WeekdaysMask = weekdaysMask
            };
            DateTimeOffset dueUtc = ReminderSchedule.FindNext(reminder, startUtc)
                ?? throw new InvalidOperationException("无法计算首次提醒时间。");
            DateTimeOffset localDue = TimeZoneInfo.ConvertTime(dueUtc, zone);
            string repeatText = _repeatBox.SelectedIndex switch
            {
                (int)RepeatKind.Once => "仅这一次",
                (int)RepeatKind.Daily => "此后每天",
                (int)RepeatKind.Weekly => DescribeSelectedWeekdays(),
                _ => "请选择重复方式"
            };
            _scheduleSummary.Text = $"{timeZoneText}\n首次提醒：{localDue:yyyy-MM-dd HH:mm:ss zzz}\n{repeatText}";
            if (zone.IsInvalidTime(date.ToDateTime(time)) || TimeOnly.FromDateTime(localDue.DateTime) != time)
                _scheduleSummary.Text += "\n夏令时跳转，已调整至上述时间。";
            if (_repeatBox.SelectedIndex == (int)RepeatKind.Weekly && DateOnly.FromDateTime(localDue.DateTime) != date)
                _scheduleSummary.Text += "\n从开始日期起，按所选星期提醒。";
        }
        catch (Exception exception) when (exception is TimeZoneNotFoundException or InvalidTimeZoneException or ArgumentException or InvalidOperationException)
        {
            _scheduleSummary.Text = $"{timeZoneText}\n无法解析此计划时区，请重新生成候选。";
        }
    }

    private string DescribeSelectedWeekdays()
    {
        string[] selectedWeekdayArray = _weekdayCheckList
            .Where(weekdayCheck => weekdayCheck.IsChecked == true)
            .Select(weekdayCheck => $"周{WeekdayNameArray[(int)weekdayCheck.Tag]}").ToArray();
        return selectedWeekdayArray.Length == 0 ? "请选择至少一个星期" : $"此后每周：{string.Join("、", selectedWeekdayArray)}";
    }

    private int ReadWeekdaysMask()
    {
        int weekdaysMask = 0;
        for (int weekday = 0; weekday < _weekdayCheckList.Count; weekday++)
            if (_weekdayCheckList[weekday].IsChecked == true) weekdaysMask |= 1 << weekday;
        return weekdaysMask;
    }
    #endregion

    #region 明确确认与草稿保存
    private AiActionProposal ReadProposal(bool requireComplete)
    {
        if (_titleBox.Text.Length > AiActionProtocol.MaximumTitleCharacters || _bodyBox.Text.Length > AiActionProtocol.MaximumBodyCharacters)
            throw new InvalidOperationException("标题或正文过长，请缩短后保存。");
        if (requireComplete && string.IsNullOrWhiteSpace(_titleBox.Text))
        {
            _titleBox.Focus();
            throw new InvalidOperationException("请填写标题后再确认创建。");
        }
        AiActionProposal editedProposal = _proposal with { Title = _titleBox.Text, Body = _bodyBox.Text };
        if (_proposal.Kind == AiActionKind.Todo)
        {
            return editedProposal with
            {
                DueDate = _datePicker.SelectedDate is DateTime dueDate ? DateOnly.FromDateTime(dueDate) : null,
                Priority = _priorityBox.SelectedIndex
            };
        }
        if (_proposal.Kind != AiActionKind.Reminder) return editedProposal;
        TimeOnly? reminderTime = null;
        if (!string.IsNullOrWhiteSpace(_timeBox.Text))
        {
            if (!TimePicker.TryParseTime(_timeBox.Text, out TimeOnly parsedTime))
            {
                _timeBox.ShowValidationError();
                throw new InvalidOperationException("时间尚未完成，请改为 09:30 这样的时间或清空后保留候选。");
            }
            reminderTime = parsedTime;
        }
        DateOnly? reminderDate = _datePicker.SelectedDate is DateTime selectedDate ? DateOnly.FromDateTime(selectedDate) : null;
        if (requireComplete && (!reminderDate.HasValue || !reminderTime.HasValue))
            throw new InvalidOperationException("请选择明确的提醒日期和时间后再确认创建。");
        int weekdaysMask = _repeatBox.SelectedIndex == (int)RepeatKind.Weekly ? ReadWeekdaysMask() : 0;
        if (requireComplete && _repeatBox.SelectedIndex == (int)RepeatKind.Weekly && weekdaysMask == 0)
            throw new InvalidOperationException("每周提醒至少需要选择一个星期。");
        return editedProposal with
        {
            ReminderDate = reminderDate, ReminderTime = reminderTime,
            Repeat = (RepeatKind)_repeatBox.SelectedIndex, WeekdaysMask = weekdaysMask
        };
    }

    private void ConfirmProposal()
    {
        if (_isBusy || _isConfirmed) return;
        _isBusy = true;
        _confirmButton.IsEnabled = false;
        try
        {
            AiActionProposal editedProposal = ReadProposal(true);
            _confirm(editedProposal);
            _isConfirmed = true;
            Close();
        }
        catch (Exception exception)
        {
            SetStatus($"尚未创建。{exception.Message}", true);
        }
        finally
        {
            _isBusy = false;
            _confirmButton.IsEnabled = !_isConfirmed;
        }
    }

    private void SaveDraftBeforeClosing(object? sender, CancelEventArgs e)
    {
        // 确认回调已持久化创建状态，不能再用编辑前的 Pending 候选覆盖。
        if (_isConfirmed) return;
        if (_isBusy)
        {
            e.Cancel = true;
            return;
        }
        _isBusy = true;
        try
        {
            _saveDraft(ReadProposal(false));
        }
        catch (Exception exception)
        {
            e.Cancel = true;
            SetStatus($"候选未能保存，编辑内容已保留。{exception.Message}", true);
        }
        finally
        {
            _isBusy = false;
        }
    }

    private static string GetActionTitle(AiActionKind kind) => kind switch
    {
        AiActionKind.Note => "备忘",
        AiActionKind.Todo => "待办",
        AiActionKind.Reminder => "提醒",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), "不支持这种创建候选。")
    };
    #endregion
}
