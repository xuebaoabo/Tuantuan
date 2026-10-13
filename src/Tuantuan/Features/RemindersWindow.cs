using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Tuantuan.Data;
using Tuantuan.Desktop;
using Path = System.Windows.Shapes.Path;

namespace Tuantuan.Features;

/// <summary>编辑提醒计划、查看持久化未确认事项；调度不由此窗口控制。</summary>
internal sealed class RemindersWindow : CardWindow
{
    #region 状态与控件
    private const string DraftSettingKey = "ReminderEditorDrafts";
    private readonly DataStore _store;
    private readonly Button _cancelReminderButton;
    private readonly Dictionary<string, ReminderDraft> _reminderDraftDictionaryById;
    private readonly Grid _listView = new();
    private readonly Grid _editorView = new();
    private readonly StackPanel _reminderList = new();
    private readonly ListBox _filterBox = CreateSegmentedFilter(["提醒", "未确认"], 0);
    private readonly TextBox _titleBox = CreateTextBox("提醒事项");
    private readonly DatePicker _datePicker = new();
    private readonly TimePicker _timeBox = new();
    private readonly ComboBox _repeatBox = new() { ItemsSource = new[] { "一次", "每天", "每周 · 指定星期" }, SelectedIndex = 0 };
    private readonly ComboBox _todoBox = new() { DisplayMemberPath = nameof(TodoChoice.Label) };
    private readonly CheckBox _enabledBox = new() { Content = "启用这个提醒", IsChecked = true };
    private readonly WrapPanel _weekdaysPanel = new();
    private readonly List<CheckBox> _weekdayCheckList = [];
    private Reminder? _currentReminder;
    private bool _isLoading;
    private bool _isDirty;
    private bool _isClosed;
    #endregion

    internal RemindersWindow(DataStore store, string? todoId = null)
        : base("提醒", "", "#FFF4E0", 356, 460)
    {
        _store = store;
        _cancelReminderButton = CreateButton("取消此提醒", CancelCurrentReminder);
        _cancelReminderButton.Visibility = Visibility.Collapsed;
        _reminderDraftDictionaryById = store.GetSetting(DraftSettingKey, new Dictionary<string, ReminderDraft>());
        BuildListView();
        BuildEditorView();
        Body.Children.Add(_listView);
        Body.Children.Add(_editorView);
        _editorView.Visibility = Visibility.Collapsed;
        _filterBox.SelectionChanged += (_, _) => ReloadReminders();
        _titleBox.TextChanged += (_, _) => MarkDirty();
        _timeBox.TextChanged += (_, _) => MarkDirty();
        _datePicker.SelectedDateChanged += (_, _) => MarkDirty();
        _repeatBox.SelectionChanged += (_, _) => { _weekdaysPanel.Visibility = _repeatBox.SelectedIndex == 2 ? Visibility.Visible : Visibility.Collapsed; MarkDirty(); };
        _todoBox.SelectionChanged += (_, _) => MarkDirty();
        _enabledBox.Click += (_, _) => MarkDirty();
        _store.Changed += RefreshFromDataChange;
        Activated += (_, _) => { if (_listView.Visibility == Visibility.Visible) ReloadReminders(); };
        Closing += SaveDraftBeforeClosing;
        Closed += (_, _) => { _isClosed = true; _store.Changed -= RefreshFromDataChange; };
        ReloadReminders();
        if (todoId is not null) ShowNewReminder(todoId);
    }

    /// <summary>开始一个独立或关联待办的提醒；保留正在编辑的草稿。</summary>
    internal void ShowNewReminder(string? todoId = null)
    {
        if (!SaveDraft()) return;
        RunAction(() =>
        {
            DateTimeOffset due = DateTimeOffset.Now.AddMinutes(5);
            TodoItem? todo = todoId is null ? null : _store.LoadTodos().FirstOrDefault(todo => todo.Id == todoId);
            if (todo is { DueDate: DateOnly dueDate, DueTime: TimeOnly dueTime })
                due = ReminderSchedule.ResolveLocalTime(dueDate, dueTime, TimeZoneInfo.Local).ToLocalTime();
            OpenReminder(new Reminder
            {
                Title = todo?.Title ?? "", TodoId = todoId, DueUtc = due.ToUniversalTime(),
                LocalTime = TimeOnly.FromDateTime(due.LocalDateTime), WeekdaysMask = 1 << (int)due.DayOfWeek
            });
        }, "创建提醒编辑器失败");
    }

    /// <summary>展示未确认事项，不改变提醒的确认状态。</summary>
    internal void ShowPendingOccurrences()
    {
        if (!SaveDraft()) return;
        ShowReminderList();
        _filterBox.SelectedIndex = 1;
        ReloadReminders();
    }

    #region 列表
    private void BuildListView()
    {
        _listView.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _listView.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var toolbar = new DockPanel();
        Button newButton = CreateButton("＋ 新建", () => ShowNewReminder(), true);
        newButton.Margin = new Thickness(6, 0, 0, 0);
        newButton.Height = 26;
        newButton.MinHeight = 0;
        newButton.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(newButton, Dock.Right);
        toolbar.Children.Add(newButton);
        var headingIcon = CreateGlyph("M6,10 C6,5 18,5 18,10 L18,15 L21,18 L3,18 L6,15 Z M10,21 Q12,23 14,21 M12,3 L12,5", "#EEB05B", 13);
        headingIcon.VerticalAlignment = VerticalAlignment.Center;
        headingIcon.Margin = new Thickness(1, 0, 5, 0);
        toolbar.Children.Add(headingIcon);
        _filterBox.VerticalAlignment = VerticalAlignment.Center;
        toolbar.Children.Add(_filterBox);
        _listView.Children.Add(BindBrush(new Border
        {
            Child = toolbar, Height = 31, Padding = new Thickness(0, 0, 0, 2),
            BorderThickness = new Thickness(0, 0, 0, 1)
        }, Border.BorderBrushProperty, "ContentDividerBrush"));
        var scroll = new ScrollViewer { Content = _reminderList, Margin = new Thickness(0, 7, 0, 0) };
        Grid.SetRow(scroll, 1);
        _listView.Children.Add(scroll);
    }

    private void ReloadReminders()
    {
        RunAction(() =>
        {
            _reminderList.Children.Clear();
            if (_filterBox.SelectedIndex == 1)
            {
                IReadOnlyList<ReminderOccurrence> pending = _store.LoadPendingOccurrences();
                foreach (ReminderOccurrence occurrence in pending) _reminderList.Children.Add(CreatePendingRow(occurrence));
                if (pending.Count == 0) AddEmptyMessage("没有未确认事项。");
            }
            else
            {
                foreach (ReminderDraft draft in _reminderDraftDictionaryById.Values)
                {
                    Button draftButton = CreateButton($"继续草稿 · {(string.IsNullOrWhiteSpace(draft.Reminder.Title) ? "未命名提醒" : draft.Reminder.Title)}", () => OpenReminderDraft(draft));
                    draftButton.Margin = new Thickness(0, 0, 0, 8);
                    draftButton.HorizontalContentAlignment = HorizontalAlignment.Left;
                    _reminderList.Children.Add(draftButton);
                }
                IReadOnlyList<Reminder> reminders = _store.LoadReminders();
                Dictionary<string, ReminderOccurrence> occurrenceDictionaryByReminderId = _store.LoadCurrentReminderOccurrences()
                    .ToDictionary(occurrence => occurrence.ReminderId);
                DateTimeOffset now = DateTimeOffset.UtcNow;
                foreach (Reminder reminder in reminders)
                    _reminderList.Children.Add(CreateReminderRow(reminder, occurrenceDictionaryByReminderId.GetValueOrDefault(reminder.Id), now));
                if (reminders.Count == 0) AddEmptyMessage("还没有提醒。");
            }
        }, "读取提醒失败");
    }

    private void AddEmptyMessage(string message)
    {
        var emptyState = new StackPanel { Margin = new Thickness(14, 37, 14, 14), HorizontalAlignment = HorizontalAlignment.Center };
        emptyState.Children.Add(CreateReminderIcon(28));
        emptyState.Children.Add(BindBrush(new TextBlock
        {
            Text = message, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, Margin = new Thickness(0, 14, 0, 0), LineHeight = 20, FontSize = 11
        }, TextBlock.ForegroundProperty, "ReminderHintBrush"));
        _reminderList.Children.Add(emptyState);
    }

    private FrameworkElement CreateReminderRow(Reminder reminder, ReminderOccurrence? occurrence, DateTimeOffset now)
    {
        var row = new Grid { Margin = new Thickness(0, 0, 0, 2), MinHeight = 43 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var text = new StackPanel { Margin = new Thickness(7, 0, 7, 0) };
        text.Children.Add(BindBrush(new TextBlock { Text = reminder.Title, TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 11, ToolTip = reminder.Title }, TextBlock.ForegroundProperty, "InkBrush"));
        text.Children.Add(BindBrush(new TextBlock
        {
            Text = DescribeReminderStatus(reminder, occurrence, now),
            FontSize = 10,
            Margin = new Thickness(0, 3, 0, 0), TextWrapping = TextWrapping.Wrap
        }, TextBlock.ForegroundProperty, reminder.IsEnabled || occurrence is { AcknowledgedUtc: null } ? "ReminderActiveBrush" : "SecondaryInkBrush"));
        Action editReminder = () =>
        {
            if (_reminderDraftDictionaryById.TryGetValue(reminder.Id, out ReminderDraft? draft)) OpenReminderDraft(draft);
            else OpenReminder(reminder);
        };
        Button editButton = CreateButton("", editReminder);
        var rowContent = new DockPanel { LastChildFill = true };
        FrameworkElement icon = CreateReminderIcon(19);
        icon.VerticalAlignment = VerticalAlignment.Top;
        icon.Margin = new Thickness(0, 2, 0, 0);
        rowContent.Children.Add(icon);
        rowContent.Children.Add(text);
        editButton.Content = rowContent;
        editButton.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        editButton.Background = Brushes.Transparent;
        editButton.BorderThickness = new Thickness(0);
        editButton.Padding = new Thickness(5, 7, 0, 7);
        editButton.Margin = new Thickness(0);
        System.Windows.Automation.AutomationProperties.SetName(editButton, $"编辑提醒：{reminder.Title}");
        row.Children.Add(editButton);
        if (reminder.Repeat == RepeatKind.Once && occurrence is not null)
        {
            // 一次计划到期后的停用不代表本次提醒已确认，不再展示含义容易混淆的关闭开关。
            Button action = occurrence.AcknowledgedUtc is null
                ? CreateButton("查看", ShowPendingOccurrences)
                : CreateButton("编辑", editReminder);
            action.SetResourceReference(StyleProperty, "QuietButton");
            action.Margin = new Thickness(7, 0, 0, 0);
            action.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(action, 1);
            row.Children.Add(action);
            return row;
        }
        var enabledBox = new CheckBox
        {
            IsChecked = reminder.IsEnabled, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(7, 0, 7, 0),
            ToolTip = reminder.IsEnabled ? "暂停并取消此计划未确认提醒" : "重新启用此计划"
        };
        enabledBox.SetResourceReference(StyleProperty, "SwitchCheckBox");
        System.Windows.Automation.AutomationProperties.SetName(enabledBox, $"启用提醒：{reminder.Title}");
        enabledBox.Click += (_, _) =>
        {
            try
            {
                _store.SaveReminder(reminder with { IsEnabled = enabledBox.IsChecked == true });
                ShowSuccess(enabledBox.IsChecked == true ? "提醒已启用" : "提醒已暂停");
            }
            catch (Exception exception)
            {
                enabledBox.IsChecked = reminder.IsEnabled;
                SetStatus($"更新提醒失败。{exception.Message}", true);
            }
        };
        Grid.SetColumn(enabledBox, 1);
        row.Children.Add(enabledBox);
        return row;
    }

    /// <summary>发生项的确认和稍后状态独立于计划启用状态，一次到期不能误报成手动暂停。</summary>
    internal static string DescribeReminderStatus(Reminder reminder, ReminderOccurrence? occurrence, DateTimeOffset now)
    {
        string repeatText = reminder.Repeat switch { RepeatKind.Daily => "每天", RepeatKind.Weekly => "每周", _ => "一次" };
        string scheduleText = reminder.IsEnabled
            ? reminder.NextDueUtc?.ToLocalTime().ToString("MM.dd HH:mm") ?? "等待调度"
            : "已暂停";
        if (occurrence is { IsCancelled: false, AcknowledgedUtc: null })
        {
            string pendingText = occurrence.SnoozedUntilUtc is { } snoozed && snoozed > now
                ? $"稍后至 {snoozed.ToLocalTime():MM.dd HH:mm}" : "待确认";
            if (reminder.Repeat == RepeatKind.Once) return $"{pendingText} · {repeatText}";
            return $"{scheduleText} · {repeatText} · {pendingText}";
        }
        if (reminder.Repeat == RepeatKind.Once && occurrence is { IsCancelled: false, AcknowledgedUtc: not null })
            return "已确认 · 一次";
        return $"{scheduleText} · {repeatText}";
    }

    private FrameworkElement CreatePendingRow(ReminderOccurrence occurrence)
    {
        var panel = new StackPanel { Margin = new Thickness(9) };
        panel.Children.Add(BindBrush(new TextBlock { Text = occurrence.Title, FontSize = 12, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap }, TextBlock.ForegroundProperty, "WarningTitleBrush"));
        string detail = $"到期 {occurrence.ScheduledUtc.ToLocalTime():MM.dd HH:mm}";
        if (occurrence.MissedCount > 1) detail += $" · 合并错过的 {occurrence.MissedCount} 次";
        if (occurrence.SnoozedUntilUtc.HasValue) detail += $"\n稍后至 {occurrence.SnoozedUntilUtc.Value.ToLocalTime():MM.dd HH:mm}";
        panel.Children.Add(BindBrush(new TextBlock { Text = detail, FontSize = 10, Margin = new Thickness(0, 5, 0, 8), TextWrapping = TextWrapping.Wrap, LineHeight = 16 }, TextBlock.ForegroundProperty, "WarningTextBrush"));
        var actions = new WrapPanel();
        actions.Children.Add(CreateButton("稍后 10 分钟", () => RunAction(() =>
        {
            _store.Snooze(occurrence.Id, DateTimeOffset.UtcNow.AddMinutes(10));
            ShowSuccess("将在 10 分钟后再提醒");
            ReloadReminders();
        }, "稍后提醒未能保存")));
        actions.Children.Add(CreateButton("确认", () => RunAction(() =>
        {
            _store.Acknowledge(occurrence.Id);
            ShowSuccess("本次提醒已确认");
            ReloadReminders();
        }, "确认未能保存"), true));
        panel.Children.Add(actions);
        var surface = new Border
        {
            Child = panel,
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Margin = new Thickness(0, 0, 0, 8)
        };
        surface.SetResourceReference(Border.BackgroundProperty, "WarningBackgroundBrush");
        surface.SetResourceReference(Border.BorderBrushProperty, "WarningBorderBrush");
        return surface;
    }

    private static FrameworkElement CreateReminderIcon(double size) => new Path
    {
        Data = Geometry.Parse("M6,10 C6,5 18,5 18,10 L18,15 L21,18 L3,18 L6,15 Z M10,21 Q12,23 14,21 M12,3 L12,5"),
        Width = size, Height = size * 21 / 19, Stretch = Stretch.Uniform, Fill = BrushFromHex("#FFE8B4"), Stroke = BrushFromHex("#F4B154"),
        StrokeThickness = 1.2, StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round
    };
    #endregion

    #region 计划编辑
    private void BuildEditorView()
    {
        _editorView.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _editorView.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _editorView.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var toolbar = new WrapPanel();
        toolbar.Children.Add(CreateButton("返回", () => { if (SaveDraft()) ShowReminderList(); }));
        _cancelReminderButton.SetResourceReference(StyleProperty, "DestructiveButton");
        toolbar.Children.Add(_cancelReminderButton);
        _editorView.Children.Add(BindBrush(new Border
        {
            Child = toolbar, MinHeight = 31, Padding = new Thickness(0, 0, 0, 2),
            BorderThickness = new Thickness(0, 0, 0, 1)
        }, Border.BorderBrushProperty, "ContentDividerBrush"));
        var form = new StackPanel();
        form.Children.Add(CreateLabel("提醒事项"));
        form.Children.Add(_titleBox);
        form.Children.Add(CreateLabel("开始日期与时间"));
        var dateRow = new Grid();
        dateRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        dateRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(112) });
        _datePicker.Margin = new Thickness(0, 0, 8, 0);
        System.Windows.Automation.AutomationProperties.SetName(_datePicker, "提醒开始日期");
        dateRow.Children.Add(_datePicker);
        Grid.SetColumn(_timeBox, 1);
        dateRow.Children.Add(_timeBox);
        form.Children.Add(dateRow);
        form.Children.Add(CreateLabel("重复方式"));
        form.Children.Add(_repeatBox);
        string[] weekdayNames = ["日", "一", "二", "三", "四", "五", "六"];
        for (int weekday = 0; weekday < weekdayNames.Length; weekday++)
        {
            var checkBox = new CheckBox { Content = weekdayNames[weekday], Tag = weekday, Margin = new Thickness(0, 7, 8, 0) };
            checkBox.Click += (_, _) => MarkDirty();
            _weekdayCheckList.Add(checkBox);
            _weekdaysPanel.Children.Add(checkBox);
        }
        form.Children.Add(_weekdaysPanel);
        form.Children.Add(CreateLabel("关联待办（可选）"));
        form.Children.Add(_todoBox);
        _enabledBox.Margin = new Thickness(0, 14, 0, 0);
        _enabledBox.SetResourceReference(StyleProperty, "SwitchCheckBox");
        form.Children.Add(_enabledBox);
        var scroll = new ScrollViewer { Content = form };
        Grid.SetRow(scroll, 1);
        _editorView.Children.Add(scroll);
        Button saveButton = CreateButton("保存提醒", SaveCurrentReminder, true);
        saveButton.HorizontalAlignment = HorizontalAlignment.Right;
        saveButton.Margin = new Thickness(0, 10, 0, 0);
        Grid.SetRow(saveButton, 2);
        _editorView.Children.Add(saveButton);
    }

    private void OpenReminder(Reminder reminder)
    {
        RunAction(() =>
        {
            _currentReminder = reminder;
            _cancelReminderButton.Visibility = _store.LoadReminders().Any(saved => saved.Id == reminder.Id)
                ? Visibility.Visible : Visibility.Collapsed;
            _isLoading = true;
            _titleBox.Text = reminder.Title;
            TimeZoneInfo zone = TimeZoneInfo.FindSystemTimeZoneById(reminder.TimeZoneId);
            DateTimeOffset localDue = TimeZoneInfo.ConvertTime(reminder.DueUtc, zone);
            _datePicker.SelectedDate = localDue.Date;
            _timeBox.Text = reminder.Repeat == RepeatKind.Once ? localDue.ToString("HH:mm:ss") : reminder.LocalTime.ToString("HH:mm:ss");
            _datePicker.ToolTip = $"计划时区：{zone.DisplayName}";
            _timeBox.ToolTip = $"计划时区：{zone.DisplayName}";
            _repeatBox.SelectedIndex = (int)reminder.Repeat;
            _weekdaysPanel.Visibility = reminder.Repeat == RepeatKind.Weekly ? Visibility.Visible : Visibility.Collapsed;
            for (int weekday = 0; weekday < _weekdayCheckList.Count; weekday++) _weekdayCheckList[weekday].IsChecked = (reminder.WeekdaysMask & (1 << weekday)) != 0;
            _enabledBox.IsChecked = reminder.IsEnabled;
            var choiceList = new List<TodoChoice> { new(null, "不关联，独立提醒") };
            choiceList.AddRange(_store.LoadTodos().Where(todo => !todo.IsCompleted || todo.Id == reminder.TodoId).Select(todo => new TodoChoice(todo.Id, todo.Title)));
            _todoBox.ItemsSource = choiceList;
            _todoBox.SelectedItem = choiceList.FirstOrDefault(choice => choice.Id == reminder.TodoId) ?? choiceList[0];
            _isLoading = false;
            _isDirty = false;
            _listView.Visibility = Visibility.Collapsed;
            _editorView.Visibility = Visibility.Visible;
            SetEditorPresentation(true);
            SetStatus("");
            _titleBox.Focus();
        }, "打开提醒失败");
        _isLoading = false;
    }

    private void ShowReminderList()
    {
        _currentReminder = null;
        _isDirty = false;
        _editorView.Visibility = Visibility.Collapsed;
        _listView.Visibility = Visibility.Visible;
        SetEditorPresentation(false);
        ReloadReminders();
    }

    private void SaveCurrentReminder()
    {
        RunAction(() =>
        {
            if (_currentReminder is null) return;
            if (string.IsNullOrWhiteSpace(_titleBox.Text)) throw new InvalidOperationException("请填写提醒事项。");
            if (!_datePicker.SelectedDate.HasValue) throw new InvalidOperationException("请选择开始日期。");
            if (!TimePicker.TryParseTime(_timeBox.Text, out TimeOnly time))
            {
                _timeBox.ShowValidationError();
                throw new InvalidOperationException("请输入 09:30 这样的时间。");
            }
            Reminder reminder = ReadDraftReminder() with
            {
                DueUtc = ReminderSchedule.ResolveLocalTime(DateOnly.FromDateTime(_datePicker.SelectedDate.Value), time, TimeZoneInfo.FindSystemTimeZoneById(_currentReminder.TimeZoneId)),
                LocalTime = time
            };
            if (reminder.Repeat == RepeatKind.Weekly && reminder.WeekdaysMask == 0) throw new InvalidOperationException("每周提醒至少选择一个星期。");
            _store.SaveReminder(reminder);
            _currentReminder = reminder;
            _isDirty = false;
            RemoveCurrentDraft(reminder.Id);
            ShowReminderList();
            ShowSuccess("提醒已保存");
        }, "提醒未能保存");
    }

    private Reminder ReadDraftReminder()
    {
        if (_currentReminder is null) throw new InvalidOperationException("未选择提醒。");
        int mask = 0;
        for (int weekday = 0; weekday < _weekdayCheckList.Count; weekday++)
            if (_weekdayCheckList[weekday].IsChecked == true) mask |= 1 << weekday;
        return _currentReminder with
        {
            Title = _titleBox.Text.Trim(), TodoId = (_todoBox.SelectedItem as TodoChoice)?.Id,
            Repeat = (RepeatKind)Math.Max(0, _repeatBox.SelectedIndex), WeekdaysMask = mask,
            IsEnabled = _enabledBox.IsChecked == true
        };
    }

    private void MarkDirty()
    {
        if (_isLoading || _currentReminder is null) return;
        _isDirty = true;
        SetStatus("尚未保存");
    }

    private bool SaveDraft()
    {
        if (!_isDirty || _currentReminder is null) return true;
        try
        {
            var draft = new ReminderDraft(ReadDraftReminder(), _datePicker.SelectedDate, _timeBox.Text);
            var updatedDraftDictionary = new Dictionary<string, ReminderDraft>(_reminderDraftDictionaryById) { [draft.Reminder.Id] = draft };
            _store.SetSetting(DraftSettingKey, updatedDraftDictionary);
            _reminderDraftDictionaryById[draft.Reminder.Id] = draft;
            _isDirty = false;
            ShowSuccess("草稿已保留");
            return true;
        }
        catch (Exception exception)
        {
            SetStatus($"草稿保存失败，编辑器已保留。{exception.Message}", true);
            return false;
        }
    }

    private void SaveDraftBeforeClosing(object? sender, CancelEventArgs e)
    {
        if (!SaveDraft()) e.Cancel = true;
    }

    private void CancelCurrentReminder()
    {
        if (_currentReminder is null) return;
        if (!CompanionDialog.Confirm(this, "取消这个提醒？", "这个提醒计划及其未确认提醒都会取消。关联待办会继续保留。", "取消提醒", "保留提醒")) return;
        RunAction(() =>
        {
            _store.DeleteReminder(_currentReminder.Id);
            RemoveCurrentDraft(_currentReminder.Id);
            _isDirty = false;
            ShowReminderList();
            ShowSuccess("提醒已取消");
        }, "取消提醒失败");
    }

    private void RefreshFromDataChange() => Dispatcher.BeginInvoke(() =>
    {
        if (!_isClosed && _listView.IsVisible) ReloadReminders();
    });

    private void OpenReminderDraft(ReminderDraft draft)
    {
        OpenReminder(draft.Reminder);
        _isLoading = true;
        _datePicker.SelectedDate = draft.SelectedDate;
        _timeBox.Text = draft.TimeText;
        _isLoading = false;
        _isDirty = false;
        SetStatus("草稿已恢复 · 尚未保存");
    }

    private void RemoveCurrentDraft(string reminderId)
    {
        var updatedDraftDictionary = new Dictionary<string, ReminderDraft>(_reminderDraftDictionaryById);
        updatedDraftDictionary.Remove(reminderId);
        _store.SetSetting(DraftSettingKey, updatedDraftDictionary);
        _reminderDraftDictionaryById.Remove(reminderId);
    }
    #endregion

    private sealed record TodoChoice(string? Id, string Label);
    private sealed record ReminderDraft(Reminder Reminder, DateTime? SelectedDate, string TimeText);
}
