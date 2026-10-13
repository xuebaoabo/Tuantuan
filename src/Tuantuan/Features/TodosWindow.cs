using System.ComponentModel;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Tuantuan.Data;
using Tuantuan.Desktop;

namespace Tuantuan.Features;

/// <summary>管理待办，完成操作通过数据层同时取消关联提醒。</summary>
internal sealed class TodosWindow : CardWindow
{
    #region 状态与控件
    private const string DraftSettingKey = "TodoEditorDrafts";
    private readonly DataStore _store;
    private readonly ContentGroupBar _groupBar;
    private readonly Button _deleteTodoButton;
    private readonly Action<string>? _createReminder;
    private readonly Action? _celebrate;
    private readonly Dictionary<string, int> _todoOrderDictionaryById = [];
    private readonly Dictionary<string, TodoItem> _todoDraftDictionaryById;
    private readonly Dictionary<string, string> _todoTimeDraftDictionaryById = [];
    private readonly Grid _listView = new();
    private readonly Grid _editorView = new();
    private readonly StackPanel _todoList = new();
    private readonly ListBox _filterBox = CreateSegmentedFilter(["今日", "全部", "已完成", "进行中"], 1);
    private readonly TextBox _titleBox = CreateTextBox("待办标题");
    private readonly TextBox _detailsBox = CreateTextBox("补充说明", true);
    private readonly DatePicker _duePicker = new();
    private readonly TimePicker _dueTimePicker = new("待办到期时间") { IsEnabled = false };
    private readonly ComboBox _priorityBox = new() { ItemsSource = new[] { "普通", "重要", "优先" }, SelectedIndex = 0 };
    private readonly TextBlock _reminderHint = BindBrush(new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 11, Margin = new Thickness(0, 5, 0, 0) }, TextBlock.ForegroundProperty, "TodoHintBrush");
    private TodoItem? _currentTodo;
    private string? _selectedGroupId;
    private bool _isAllGroupsSelected = true;
    private bool _isRestoringGroupSelection;
    private bool _isDirty;
    private bool _isLoading;
    private bool _isClosed;
    #endregion

    internal TodosWindow(DataStore store, Action<string>? createReminder = null, Action? celebrate = null)
        : base("待办", "", "#EDF8EF", 520, 452)
    {
        _store = store;
        MinWidth = 460;
        _deleteTodoButton = CreateButton("删除", DeleteCurrentTodo);
        _deleteTodoButton.Visibility = Visibility.Collapsed;
        _todoDraftDictionaryById = LoadTodoDrafts();
        _createReminder = createReminder;
        _celebrate = celebrate;
        _groupBar = new ContentGroupBar(store, ContentGroupKind.Todos, ChangeSelectedGroup)
        {
            Width = double.NaN, HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch
        };
        _selectedGroupId = _groupBar.NewItemGroupId;
        _isAllGroupsSelected = _groupBar.IsAllSelected;
        BuildListView();
        BuildEditorView();
        Body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(140) });
        Body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
        Body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Body.Children.Add(_groupBar);
        Grid.SetColumn(_listView, 2);
        Grid.SetColumn(_editorView, 2);
        Body.Children.Add(_listView);
        Body.Children.Add(_editorView);
        _editorView.Visibility = Visibility.Collapsed;
        _filterBox.SelectionChanged += (_, _) => ReloadTodos();
        _titleBox.TextChanged += (_, _) => MarkDirty();
        _detailsBox.TextChanged += (_, _) => MarkDirty();
        _duePicker.SelectedDateChanged += (_, _) => { UpdateTimeAvailability(); MarkDirty(); };
        _dueTimePicker.TextChanged += (_, _) => MarkDirty();
        _priorityBox.SelectionChanged += (_, _) => MarkDirty();
        _store.Changed += RefreshFromDataChange;
        Activated += (_, _) =>
        {
            // 简洁视图可能在完整卡片隐藏期间改变状态；只重载列表，不覆盖编辑中的草稿。
            if (_listView.Visibility == Visibility.Visible) ReloadTodos();
            else RefreshReminderHint();
        };
        Closing += SaveDraftBeforeClosing;
        Closed += (_, _) => { _isClosed = true; _store.Changed -= RefreshFromDataChange; _groupBar.Dispose(); };
        ReloadTodos();
    }

    #region 列表与编辑
    private void ChangeSelectedGroup()
    {
        if (_isClosed || _isRestoringGroupSelection) return;
        if (_editorView.Visibility == Visibility.Visible && !SaveDraft())
        {
            _isRestoringGroupSelection = true;
            try
            {
                _groupBar.SelectGroup(_selectedGroupId, _isAllGroupsSelected);
                _selectedGroupId = _groupBar.NewItemGroupId;
                _isAllGroupsSelected = _groupBar.IsAllSelected;
            }
            finally { _isRestoringGroupSelection = false; }
            return;
        }
        _selectedGroupId = _groupBar.NewItemGroupId;
        _isAllGroupsSelected = _groupBar.IsAllSelected;
        ShowTodoList();
    }

    private void BuildListView()
    {
        _listView.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _listView.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var toolbar = new DockPanel();
        Button newButton = CreateButton("＋ 新建", OpenNewTodo, true);
        newButton.Margin = new Thickness(6, 0, 0, 0);
        newButton.Height = 26;
        newButton.MinHeight = 0;
        newButton.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(newButton, Dock.Right);
        toolbar.Children.Add(newButton);
        var headingIcon = CreateGlyph("M8,4 L5,4 Q3,4 3,6 L3,21 L21,21 L21,6 Q21,4 18,4 M8,3 L16,3 L16,7 L8,7 Z M7,12 L10,15 L17,10 M7,18 L15,18", "#68BD96", 13);
        headingIcon.VerticalAlignment = VerticalAlignment.Center;
        headingIcon.Margin = new Thickness(1, 0, 5, 0);
        toolbar.Children.Add(headingIcon);
        _filterBox.VerticalAlignment = VerticalAlignment.Center;
        var filterItemStyle = new Style(typeof(ListBoxItem), (Style)FindResource("SegmentedFilterItem"));
        filterItemStyle.Setters.Add(new Setter(PaddingProperty, new Thickness(4, 4, 4, 4)));
        _filterBox.ItemContainerStyle = filterItemStyle;
        toolbar.Children.Add(_filterBox);
        Border toolbarBorder = BindBrush(new Border
        {
            Child = toolbar, Height = 31, Padding = new Thickness(0, 0, 0, 2),
            BorderThickness = new Thickness(0, 0, 0, 1)
        }, Border.BorderBrushProperty, "ContentDividerBrush");
        Grid.SetRow(toolbarBorder, 0);
        _listView.Children.Add(toolbarBorder);
        var scroll = new ScrollViewer { Content = _todoList, Margin = new Thickness(0, 7, 0, 0) };
        Grid.SetRow(scroll, 1);
        _listView.Children.Add(scroll);
    }

    private void BuildEditorView()
    {
        _editorView.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _editorView.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _editorView.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var toolbar = new WrapPanel();
        toolbar.Children.Add(CreateButton("返回", () => { if (SaveDraft()) ShowTodoList(); }));
        toolbar.Children.Add(_deleteTodoButton);
        _editorView.Children.Add(BindBrush(new Border
        {
            Child = toolbar, MinHeight = 31, Padding = new Thickness(0, 0, 0, 2),
            BorderThickness = new Thickness(0, 0, 0, 1)
        }, Border.BorderBrushProperty, "ContentDividerBrush"));
        var form = new StackPanel();
        form.Children.Add(CreateLabel("标题"));
        form.Children.Add(_titleBox);
        form.Children.Add(CreateLabel("补充说明"));
        _detailsBox.Height = 86;
        form.Children.Add(_detailsBox);
        form.Children.Add(CreateLabel("到期日期（可选）"));
        _duePicker.ToolTip = "到期日期可留空；设置日期不会自动创建提醒。";
        System.Windows.Automation.AutomationProperties.SetName(_duePicker, "待办到期日期");
        form.Children.Add(_duePicker);
        form.Children.Add(CreateLabel("到期时间（可选）"));
        _dueTimePicker.ToolTip = "先选择到期日期；时间留空时仅保存日期。";
        form.Children.Add(_dueTimePicker);
        form.Children.Add(CreateLabel("优先级"));
        form.Children.Add(_priorityBox);
        form.Children.Add(_reminderHint);
        var scroll = new ScrollViewer { Content = form };
        Grid.SetRow(scroll, 1);
        _editorView.Children.Add(scroll);
        var actions = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
        actions.Children.Add(CreateButton("保存", () => { if (SaveCurrentTodo()) ShowTodoList(); }, true));
        actions.Children.Add(CreateButton("保存并设提醒", SaveAndCreateReminder));
        Grid.SetRow(actions, 2);
        _editorView.Children.Add(actions);
    }

    private void ReloadTodos()
    {
        RunAction(() =>
        {
            DateOnly today = DateOnly.FromDateTime(DateTime.Now);
            IReadOnlyList<TodoItem> todos = _store.LoadTodos();
            // 同一卡片打开期间保留行序，完成操作不会把其他事项突然挪动。
            foreach (TodoItem todo in todos)
            {
                if (!_todoOrderDictionaryById.ContainsKey(todo.Id)) _todoOrderDictionaryById[todo.Id] = _todoOrderDictionaryById.Count;
            }
            IEnumerable<TodoItem> filteredTodos = _filterBox.SelectedIndex switch
            {
                0 => todos.Where(todo => !todo.IsCompleted && todo.DueDate.HasValue && todo.DueDate <= today),
                2 => todos.Where(todo => todo.IsCompleted),
                3 => todos.Where(todo => todo.Status == TodoStatus.InProgress),
                _ => todos
            };
            List<TodoItem> visibleTodoList = filteredTodos.Where(todo => _groupBar.MatchesGroup(todo.GroupId))
                .OrderBy(todo => _todoOrderDictionaryById[todo.Id]).ToList();
            _todoList.Children.Clear();
            HashSet<string> groupIdSet = _todoDraftDictionaryById.Count == 0 ? []
                : _store.LoadGroups(ContentGroupKind.Todos).Select(group => group.Id).ToHashSet(StringComparer.Ordinal);
            foreach (TodoItem draft in _todoDraftDictionaryById.Values)
            {
                TodoItem? savedDraftTodo = todos.FirstOrDefault(todo => todo.Id == draft.Id);
                string? draftGroupId = savedDraftTodo is not null ? savedDraftTodo.GroupId : draft.GroupId;
                if (draftGroupId is not null && !groupIdSet.Contains(draftGroupId)) draftGroupId = null;
                if (!_groupBar.MatchesGroup(draftGroupId)) continue;
                Button draftButton = CreateButton($"继续草稿 · {(string.IsNullOrWhiteSpace(draft.Title) ? "未命名待办" : draft.Title)}", () => OpenTodo(draft));
                draftButton.Margin = new Thickness(0, 0, 0, 8);
                draftButton.HorizontalContentAlignment = HorizontalAlignment.Left;
                _todoList.Children.Add(draftButton);
            }
            if (visibleTodoList.Count == 0)
            {
                _todoList.Children.Add(BindBrush(new TextBlock
                {
                    Text = _filterBox.SelectedIndex switch { 0 => "今天没有到期事项。", 3 => "还没有进行中的事项。", _ => "这里还没有待办。" },
                    TextWrapping = TextWrapping.Wrap, Margin = new Thickness(8, 30, 8, 8), LineHeight = 20, FontSize = 11
                }, TextBlock.ForegroundProperty, "EmptyStateBrush"));
            }
            foreach (TodoItem todo in visibleTodoList) _todoList.Children.Add(CreateTodoRow(todo));
        }, "读取待办失败");
    }

    private FrameworkElement CreateTodoRow(TodoItem todo)
    {
        var row = new Grid { Margin = new Thickness(0, 0, 0, 2), MinHeight = 43 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(26) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var completedBox = new CheckBox
        {
            IsChecked = todo.IsCompleted, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 0, 0),
            ToolTip = todo.IsCompleted ? "撤销完成" : "完成待办"
        };
        completedBox.SetResourceReference(BorderBrushProperty, "TodoCheckBorderBrush");
        System.Windows.Automation.AutomationProperties.SetName(completedBox, $"完成待办：{todo.Title}");
        completedBox.Click += (_, _) =>
        {
            TodoStatus status = completedBox.IsChecked == true ? TodoStatus.Completed : TodoStatus.NotStarted;
            if (!SaveTodoStatus(todo.Id, status)) completedBox.IsChecked = todo.IsCompleted;
        };
        row.Children.Add(completedBox);
        var text = new StackPanel();
        text.Children.Add(BindBrush(new TextBlock
        {
            Text = todo.Title, TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 11, ToolTip = todo.Title,
            TextDecorations = todo.IsCompleted ? TextDecorations.Strikethrough : null,
        }, TextBlock.ForegroundProperty, todo.IsCompleted ? "CompletedTextBrush" : "InkBrush"));
        string dueText = todo.DueDate?.ToString("MM 月 dd 日") ?? "无到期日";
        if (todo.DueDate.HasValue && todo.DueTime.HasValue) dueText += " " + FormatDueTime(todo.DueTime);
        string priorityText = todo.Priority switch { 1 => " · 重要", 2 => " · 优先", _ => "" };
        text.Children.Add(BindBrush(new TextBlock
        {
            Text = dueText + priorityText, ToolTip = dueText + priorityText, FontSize = 10,
            TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 2, 0, 0)
        }, TextBlock.ForegroundProperty, "SecondaryInkBrush"));
        Button editButton = CreateButton("", () => OpenTodo(_todoDraftDictionaryById.GetValueOrDefault(todo.Id, todo)));
        editButton.SetResourceReference(StyleProperty, "QuietButton");
        editButton.Content = text;
        editButton.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        editButton.Background = Brushes.Transparent;
        editButton.BorderThickness = new Thickness(0);
        editButton.Margin = new Thickness(0);
        editButton.Padding = new Thickness(4, 5, 4, 5);
        System.Windows.Automation.AutomationProperties.SetName(editButton, $"编辑待办：{todo.Title}");
        var moveMenu = new ContextMenu();
        moveMenu.Items.Add(_groupBar.CreateMoveMenu(todo.GroupId, groupId => RunAction(() =>
        {
            _store.MoveTodoToGroup(todo.Id, groupId);
            ReloadTodos();
            ShowSuccess("待办已移动分组");
        }, "移动待办失败，原分组已保留")));
        editButton.ContextMenu = moveMenu;
        Grid.SetColumn(editButton, 1);
        row.Children.Add(editButton);
        Button statusButton = TodoStatusPicker.Create(todo, status => { SaveTodoStatus(todo.Id, status); });
        statusButton.VerticalAlignment = VerticalAlignment.Center;
        statusButton.Margin = new Thickness(4, 0, 2, 0);
        Grid.SetColumn(statusButton, 2);
        row.Children.Add(statusButton);
        return row;
    }

    /// <summary>从已有列表或本地命令入口打开新待办，沿用草稿保护与真实保存。</summary>
    internal void OpenNewTodo() => OpenTodo(new TodoItem { GroupId = _groupBar.NewItemGroupId });

    private void OpenTodo(TodoItem todo)
    {
        _deleteTodoButton.Visibility = _store.LoadTodos().Any(saved => saved.Id == todo.Id)
            ? Visibility.Visible : Visibility.Collapsed;
        _currentTodo = todo;
        _isLoading = true;
        _titleBox.Text = todo.Title;
        _detailsBox.Text = todo.Details;
        _duePicker.SelectedDate = todo.DueDate?.ToDateTime(TimeOnly.MinValue);
        UpdateTimeAvailability();
        _dueTimePicker.Text = _todoTimeDraftDictionaryById.GetValueOrDefault(todo.Id, FormatDueTime(todo.DueTime));
        _priorityBox.SelectedIndex = Math.Clamp(todo.Priority, 0, 2);
        _isLoading = false;
        _isDirty = false;
        RefreshReminderHint();
        _listView.Visibility = Visibility.Collapsed;
        _editorView.Visibility = Visibility.Visible;
        SetEditorPresentation(true);
        SetStatus("");
        _titleBox.Focus();
    }

    private void ShowTodoList()
    {
        _currentTodo = null;
        _isDirty = false;
        _editorView.Visibility = Visibility.Collapsed;
        _listView.Visibility = Visibility.Visible;
        SetEditorPresentation(false);
        ReloadTodos();
    }
    #endregion

    #region 写入与关联提醒
    private bool SaveTodoStatus(string todoId, TodoStatus status)
    {
        TodoStatus previousStatus;
        try
        {
            TodoItem saved = _store.LoadTodos().FirstOrDefault(todo => todo.Id == todoId)
                ?? throw new KeyNotFoundException("待办已不存在。");
            previousStatus = saved.Status;
            if (previousStatus == status) { ReloadTodos(); return true; }
            _store.SetTodoStatus(todoId, status);
            ReloadTodos();
            ShowSuccess(status switch
            {
                TodoStatus.Completed => "已完成 · 关联提醒已取消",
                TodoStatus.InProgress => "已标记为进行中",
                _ => "已标记为未开始"
            });
        }
        catch (Exception exception)
        {
            SetStatus($"更新失败，原状态已保留。{exception.Message}", true);
            return false;
        }
        if (status == TodoStatus.Completed && previousStatus != TodoStatus.Completed && _celebrate is not null)
            RunAction(_celebrate, "待办已完成，但庆祝动作未能播放");
        return true;
    }

    private TodoItem ReadEditorTodo()
    {
        if (_currentTodo is null) throw new InvalidOperationException("未选择待办。");
        return _currentTodo with
        {
            Title = _titleBox.Text.Trim(), Details = _detailsBox.Text,
            DueDate = _duePicker.SelectedDate.HasValue ? DateOnly.FromDateTime(_duePicker.SelectedDate.Value) : null,
            DueTime = _duePicker.SelectedDate.HasValue && TimePicker.TryParseTime(_dueTimePicker.Text, out TimeOnly time) ? time : null,
            Priority = Math.Max(0, _priorityBox.SelectedIndex), UpdatedUtc = DateTimeOffset.UtcNow
        };
    }

    private void MarkDirty()
    {
        if (_isLoading || _currentTodo is null) return;
        _isDirty = true;
        SetStatus("尚未保存");
    }

    private bool SaveCurrentTodo()
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(_dueTimePicker.Text) && !TimePicker.TryParseTime(_dueTimePicker.Text, out _))
            {
                SetStatus("请输入有效的到期时间，例如 09:30 或 09:30:15；也可留空。", true);
                _dueTimePicker.ShowValidationError();
                return false;
            }
            TodoItem todo = ReadEditorTodo();
            if (string.IsNullOrWhiteSpace(todo.Title))
            {
                SetStatus("请填写待办标题。", true);
                _titleBox.Focus();
                return false;
            }
            // 草稿只保存编辑字段；最新状态和分组可能已由另一视图更新，不能被旧草稿覆盖。
            TodoItem? savedTodo = _store.LoadTodos().FirstOrDefault(saved => saved.Id == todo.Id);
            if (savedTodo is not null)
                todo = todo with { IsCompleted = savedTodo.IsCompleted, IsInProgress = savedTodo.IsInProgress, GroupId = savedTodo.GroupId };
            else if (todo.GroupId is not null && !_store.LoadGroups(ContentGroupKind.Todos).Any(group => group.Id == todo.GroupId))
                todo = todo with { GroupId = null };
            _store.SaveTodo(todo);
            _currentTodo = todo;
            _isDirty = false;
            RemoveCurrentDraft(todo.Id);
            ShowSuccess("待办已保存");
            return true;
        }
        catch (Exception exception)
        {
            SetStatus($"保存失败，编辑内容已保留。{exception.Message}", true);
            return false;
        }
    }

    private bool SaveDraft()
    {
        if (!_isDirty || _currentTodo is null) return true;
        try
        {
            TodoItem draft = ReadEditorTodo();
            var updatedDraftDictionary = new Dictionary<string, TodoItem>(_todoDraftDictionaryById) { [draft.Id] = draft };
            var updatedTimeDraftDictionary = new Dictionary<string, string>(_todoTimeDraftDictionaryById) { [draft.Id] = _dueTimePicker.Text };
            SaveTodoDrafts(updatedDraftDictionary, updatedTimeDraftDictionary);
            _todoDraftDictionaryById[draft.Id] = draft;
            _todoTimeDraftDictionaryById[draft.Id] = _dueTimePicker.Text;
            _isDirty = false;
            ShowSuccess("草稿已保留");
            return true;
        }
        catch (Exception exception)
        {
            SetStatus($"草稿未能保存，窗口将保持打开。{exception.Message}", true);
            return false;
        }
    }

    private void SaveDraftBeforeClosing(object? sender, CancelEventArgs e)
    {
        if (!SaveDraft()) e.Cancel = true;
    }

    private void SaveAndCreateReminder()
    {
        if (!SaveCurrentTodo() || _currentTodo is null) return;
        if (_currentTodo.IsCompleted)
        {
            SetStatus("这项待办已完成，请先撤销完成再设置提醒。", true);
            return;
        }
        RunAction(() =>
        {
            if (_createReminder is not null) _createReminder(_currentTodo.Id);
            else new RemindersWindow(_store, _currentTodo.Id).Show();
        }, "待办已保存，但提醒卡未能打开");
    }

    private void DeleteCurrentTodo()
    {
        if (_currentTodo is null) return;
        if (!CompanionDialog.Confirm(this, "删除待办", "删除这项待办后，关联的提醒也会取消。", "删除待办", "保留待办")) return;
        RunAction(() =>
        {
            _store.DeleteTodo(_currentTodo.Id);
            RemoveCurrentDraft(_currentTodo.Id);
            _isDirty = false;
            ShowTodoList();
            ShowSuccess("待办已删除，关联提醒已取消");
        }, "删除失败");
    }

    private void RefreshFromDataChange()
    {
        // 分组树先在 Background 队列更新父子关系，列表随后按最新树计算筛选。
        Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            if (_isClosed) return;
            if (_listView.IsVisible) ReloadTodos();
            else RefreshReminderHint();
        });
    }

    private void RefreshReminderHint()
    {
        if (_isClosed || _currentTodo is null) return;
        RunAction(() =>
        {
            int linkedCount = _store.LoadReminders().Count(reminder => reminder.TodoId == _currentTodo.Id && reminder.IsEnabled);
            _reminderHint.Text = linkedCount == 0 ? "尚无启用的关联提醒。" : $"有 {linkedCount} 个启用的关联提醒。";
            _reminderHint.Visibility = linkedCount == 0 ? Visibility.Collapsed : Visibility.Visible;
        }, "读取关联提醒失败");
    }

    private void RemoveCurrentDraft(string todoId)
    {
        var updatedDraftDictionary = new Dictionary<string, TodoItem>(_todoDraftDictionaryById);
        updatedDraftDictionary.Remove(todoId);
        var updatedTimeDraftDictionary = new Dictionary<string, string>(_todoTimeDraftDictionaryById);
        updatedTimeDraftDictionary.Remove(todoId);
        SaveTodoDrafts(updatedDraftDictionary, updatedTimeDraftDictionary);
        _todoDraftDictionaryById.Remove(todoId);
        _todoTimeDraftDictionaryById.Remove(todoId);
    }

    private void UpdateTimeAvailability()
    {
        _dueTimePicker.IsEnabled = _duePicker.SelectedDate.HasValue;
        if (!_dueTimePicker.IsEnabled) _dueTimePicker.Text = "";
    }

    private static string FormatDueTime(TimeOnly? dueTime)
    {
        if (dueTime is not TimeOnly time) return "";
        return time.ToString(time.Second == 0 ? "HH:mm" : "HH:mm:ss", CultureInfo.InvariantCulture);
    }

    private Dictionary<string, TodoItem> LoadTodoDrafts()
    {
        var savedDraftDictionary = _store.GetSetting(DraftSettingKey, new Dictionary<string, JsonObject>());
        var draftDictionary = new Dictionary<string, TodoItem>();
        foreach ((string id, JsonObject savedDraft) in savedDraftDictionary)
        {
            TodoItem draft = savedDraft.Deserialize<TodoItem>() ?? throw new InvalidDataException("待办草稿不可用。");
            draftDictionary.Add(id, draft);
            _todoTimeDraftDictionaryById[id] = savedDraft["DueTimeText"]?.GetValue<string>() ?? FormatDueTime(draft.DueTime);
        }
        return draftDictionary;
    }

    private void SaveTodoDrafts(IReadOnlyDictionary<string, TodoItem> drafts, IReadOnlyDictionary<string, string> timeDrafts)
    {
        // 保留原有扁平草稿格式，仅增加原始时间文本；旧草稿及读取 TodoItem 的调用方继续兼容。
        var savedDraftDictionary = new Dictionary<string, JsonObject>();
        foreach ((string id, TodoItem draft) in drafts)
        {
            JsonObject savedDraft = JsonSerializer.SerializeToNode(draft)!.AsObject();
            savedDraft["DueTimeText"] = timeDrafts.GetValueOrDefault(id, FormatDueTime(draft.DueTime));
            savedDraftDictionary.Add(id, savedDraft);
        }
        _store.SetSetting(DraftSettingKey, savedDraftDictionary);
    }
    #endregion
}
