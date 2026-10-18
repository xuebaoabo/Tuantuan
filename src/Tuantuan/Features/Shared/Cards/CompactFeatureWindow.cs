using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Tuantuan.Data;
using Tuantuan.Desktop;

namespace Tuantuan.Features;

/// <summary>适合常驻桌面的轻量列表；按内容定高，完整编辑器由应用保留。</summary>
internal sealed class CompactFeatureWindow : CardWindow
{
    private const double AutomaticMaximumHeight = 260;
    private const double TodoRowHeight = 32;
    private const double GroupSidebarWidth = 120;
    private readonly DataStore _store;
    private readonly string _feature;
    private readonly Action _expand;
    private readonly Action? _celebrate;
    private readonly ContentGroupBar? _groupBar;
    private readonly Button? _groupButton;
    private readonly Button _collapseButton;
    private readonly ColumnDefinition _groupColumn;
    private readonly ColumnDefinition _groupGapColumn;
    private readonly StackPanel _recordList;
    private readonly ScrollViewer _recordViewport;
    private readonly double _collapsedFrameHeight;
    private readonly double _defaultBodyBottomMargin;
    private CompactCardAppearance _appearance = new();
    private bool _isCollapsed;
    private bool _hasUserResized;
    private double _expandedHeight;
    private volatile bool _isClosed;
    private int _isRefreshQueued;

    internal CompactFeatureWindow(DataStore store, string feature, Action expand, Action? celebrate = null)
        : base(GetFeatureTitle(feature), "", "#EBF8F6", 300, 120, compactChrome: true)
    {
        MinWidth = 260;
        MinHeight = 56;
        _store = store;
        _feature = feature;
        _expand = expand;
        _celebrate = celebrate;
        SetEditorPresentation(true);
        _collapseButton = AddHeaderButton("M4,13 L10,7 L16,13", $"收起{GetFeatureTitle(feature)}卡片", ToggleCardExpansion);
        MenuItem openEditor = AddCompactMenuAction("打开完整页面", ExpandFeature);
        AutomationProperties.SetName(openEditor, $"展开{GetFeatureTitle(feature)}完整页面");
        AddCompactMenuAction("卡片外观…", () => RunAction(OpenAppearanceEditor, "保存卡片外观失败"));
        var view = new CompactFeatureView();
        _groupColumn = view.GroupColumn;
        _groupGapColumn = view.GroupGapColumn;
        _recordList = view.RecordList;
        _recordViewport = view.RecordViewport;
        Body.Children.Add(view);
        if (feature is "notes" or "todos")
        {
            _groupBar = new ContentGroupBar(store,
                feature == "notes" ? ContentGroupKind.Notes : ContentGroupKind.Todos, ReloadRecords)
            {
                Visibility = Visibility.Collapsed
            };
            _groupButton = AddHeaderButton("M3,5 L9,5 L11,7 L18,7 L18,17 L3,17 Z", "展开分组", ToggleGroups);
            view.Root.Children.Add(_groupBar);
        }
        var content = (FrameworkElement)Content;
        content.Measure(new Size(Width - BorderThickness.Left - BorderThickness.Right, double.PositiveInfinity));
        _collapsedFrameHeight = content.DesiredSize.Height + BorderThickness.Top + BorderThickness.Bottom;
        _defaultBodyBottomMargin = Body.Margin.Bottom;
        RunAction(() =>
        {
            _appearance = _store.GetSetting("card.appearance." + _feature, new CompactCardAppearance()).Normalize();
            ApplyCompactAppearance(_appearance);
        }, "读取卡片外观失败");
        _store.Changed += OnStoreChanged;
        Activated += (_, _) => ReloadRecords();
        ReloadRecords();
    }

    protected override void OnClosed(EventArgs e)
    {
        _isClosed = true;
        _groupBar?.Dispose();
        _store.Changed -= OnStoreChanged;
        base.OnClosed(e);
    }

    protected override void OnCardResizeStarted() => _hasUserResized = true;

    private static string GetFeatureTitle(string feature) => feature switch
    {
        "notes" => "备忘", "todos" => "待办", "reminders" => "提醒",
        _ => throw new ArgumentException("此功能不支持简洁显示。", nameof(feature))
    };

    private void ExpandFeature() => RunAction(_expand, "无法打开完整页面");

    private void OpenAppearanceEditor()
    {
        var editor = new CardAppearanceWindow(this, _appearance, ApplyCompactAppearance);
        if (editor.ShowDialog() == true) SaveAppearance(editor.SelectedAppearance);
    }

    private void SaveAppearance(CompactCardAppearance appearance)
    {
        CompactCardAppearance normalized = appearance.Normalize();
        try
        {
            _store.SetSetting("card.appearance." + _feature, normalized);
            _appearance = normalized;
            ApplyCompactAppearance(_appearance);
            SetStatus("");
        }
        catch
        {
            ApplyCompactAppearance(_appearance);
            throw;
        }
    }

    private void ToggleCardExpansion()
    {
        if (!_isCollapsed) _expandedHeight = Height;
        _isCollapsed = !_isCollapsed;
        string action = _isCollapsed ? "展开" : "收起";
        string title = $"{action}{GetFeatureTitle(_feature)}卡片";
        _collapseButton.ToolTip = title;
        AutomationProperties.SetName(_collapseButton, title);
        if (_collapseButton.Content is System.Windows.Shapes.Path icon)
            icon.Data = Geometry.Parse(_isCollapsed ? "M4,7 L10,13 L16,7" : "M4,13 L10,7 L16,13");
        if (_isCollapsed && _groupBar?.Visibility == Visibility.Visible) ToggleGroups();
        _recordViewport.Visibility = _isCollapsed ? Visibility.Collapsed : Visibility.Visible;
        if (!_isCollapsed && _hasUserResized) Height = Math.Max(MinHeight, _expandedHeight);
        UpdateCardHeight();
    }

    private void ToggleGroups()
    {
        if (_groupBar is null || _groupButton is null) return;
        bool showGroups = _groupBar.Visibility != Visibility.Visible;
        if (showGroups && _isCollapsed) ToggleCardExpansion();
        double width = Width + (showGroups ? GroupSidebarWidth : -GroupSidebarWidth);
        _groupBar.Visibility = showGroups ? Visibility.Visible : Visibility.Collapsed;
        _groupColumn.Width = new GridLength(showGroups ? 112 : 0);
        _groupGapColumn.Width = new GridLength(showGroups ? 8 : 0);
        MinWidth = showGroups ? 260 + GroupSidebarWidth : 260;
        Width = Math.Max(MinWidth, width);
        MinHeight = showGroups ? 240 : 56;
        string title = showGroups ? "收起分组" : "展开分组";
        _groupButton.ToolTip = title;
        AutomationProperties.SetName(_groupButton, title);
        if (showGroups) _groupButton.SetResourceReference(BackgroundProperty, "AccentSoftBrush");
        else _groupButton.Background = Brushes.Transparent;
        UpdateCardHeight();
    }

    private void UpdateCardHeight()
    {
        double statusHeight = Math.Max(0, Body.Margin.Bottom - _defaultBodyBottomMargin);
        if (_isCollapsed)
        {
            Height = Math.Max(MinHeight, _collapsedFrameHeight + statusHeight);
            return;
        }
        if (_hasUserResized) return;
        // 直接测量当前行，避免根布局缓存旧高度；内容较多时才需要滚动。
        double horizontalMargin = 16 + BorderThickness.Left + BorderThickness.Right + Body.Margin.Left + Body.Margin.Right;
        _recordList.Measure(new Size(Math.Max(0, Width - horizontalMargin - _groupColumn.Width.Value - _groupGapColumn.Width.Value), double.PositiveInfinity));
        Height = Math.Clamp(_collapsedFrameHeight + _recordList.DesiredSize.Height + statusHeight,
            MinHeight, Math.Max(MinHeight, AutomaticMaximumHeight));
    }

    private void OnStoreChanged()
    {
        if (_isClosed || Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished
            || Interlocked.Exchange(ref _isRefreshQueued, 1) != 0) return;
        try
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
            {
                Interlocked.Exchange(ref _isRefreshQueued, 0);
                if (!_isClosed) ReloadRecords();
            });
        }
        catch (InvalidOperationException) when (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
        {
            Interlocked.Exchange(ref _isRefreshQueued, 0);
        }
    }

    private void ReloadRecords()
    {
        if (_isClosed) return;
        RunAction(() =>
        {
            var rowList = new List<FrameworkElement>();
            switch (_feature)
            {
                case "notes":
                    foreach (Note note in _store.LoadNotes().Where(note => _groupBar!.MatchesGroup(note.GroupId)))
                        rowList.Add(CreateRecordButton(note.Title, note.UpdatedUtc.ToLocalTime().ToString("MM.dd HH:mm", CultureInfo.InvariantCulture),
                            recordId: note.Id, groupId: note.GroupId));
                    break;
                case "todos":
                    foreach (TodoItem todo in _store.LoadTodos().Where(todo => _groupBar!.MatchesGroup(todo.GroupId))) rowList.Add(CreateTodoRow(todo));
                    break;
                case "reminders":
                    Dictionary<string, ReminderOccurrence> occurrenceDictionaryByReminderId = _store.LoadCurrentReminderOccurrences()
                        .ToDictionary(occurrence => occurrence.ReminderId);
                    DateTimeOffset now = DateTimeOffset.UtcNow;
                    foreach (Reminder reminder in _store.LoadReminders())
                        rowList.Add(CreateRecordButton(reminder.Title, RemindersWindow.DescribeReminderStatus(reminder,
                            occurrenceDictionaryByReminderId.GetValueOrDefault(reminder.Id), now)));
                    break;
            }
            _recordList.Children.Clear();
            foreach (FrameworkElement row in rowList) _recordList.Children.Add(row);
            SetCompactSummary(rowList.Count.ToString(CultureInfo.InvariantCulture), $"{rowList.Count} 条{GetFeatureTitle(_feature)}");
            if (rowList.Count == 0)
                _recordList.Children.Add(BindBrush(new TextBlock
                {
                    Text = $"还没有{GetFeatureTitle(_feature)}。", FontSize = 11, TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(4, 8, 4, 6)
                }, TextBlock.ForegroundProperty, "EmptyStateBrush"));
            UpdateCardHeight();
        }, "读取列表失败");
    }

    private Button CreateRecordButton(string title, string detail, bool isCompleted = false, string? recordId = null, string? groupId = null)
    {
        bool isTodo = _feature == "todos";
        var titleText = BindBrush(new TextBlock
        {
            Text = title, ToolTip = title, FontSize = isTodo ? 12 : 11,
            VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
            TextDecorations = isCompleted ? TextDecorations.Strikethrough : null
        }, TextBlock.ForegroundProperty, isCompleted ? "CompletedTextBrush" : "InkBrush");
        FrameworkElement content = titleText;
        if (!isTodo)
        {
            var text = new StackPanel();
            text.Children.Add(titleText);
            text.Children.Add(BindBrush(new TextBlock
            {
                Text = detail, ToolTip = detail, FontSize = 10, Margin = new Thickness(0, 3, 0, 0),
                TextTrimming = TextTrimming.CharacterEllipsis
            }, TextBlock.ForegroundProperty, "SecondaryInkBrush"));
            content = text;
        }
        Button button = CreateButton("", ExpandFeature);
        button.Content = content;
        button.SetResourceReference(StyleProperty, "QuietButton");
        button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        button.Background = Brushes.Transparent;
        button.BorderThickness = new Thickness(0);
        button.Padding = isTodo ? new Thickness(3, 4, 4, 4) : new Thickness(4, 6, 4, 6);
        button.Margin = new Thickness(0, 0, 0, isTodo ? 0 : 2);
        button.MinHeight = isTodo ? 0 : 42;
        if (isTodo) button.Height = TodoRowHeight;
        AutomationProperties.SetName(button, $"展开{GetFeatureTitle(_feature)}：{title}");
        if (_groupBar is not null && recordId is not null)
        {
            var menu = new ContextMenu();
            menu.Items.Add(_groupBar.CreateMoveMenu(groupId, destination => RunAction(() =>
            {
                if (_feature == "notes") _store.MoveNoteToGroup(recordId, destination);
                else _store.MoveTodoToGroup(recordId, destination);
                ReloadRecords();
            }, "移动分组失败")));
            button.ContextMenu = menu;
        }
        return button;
    }

    private FrameworkElement CreateTodoRow(TodoItem todo)
    {
        var row = new Grid { Height = TodoRowHeight };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(22) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var completedBox = new CheckBox
        {
            IsChecked = todo.IsCompleted, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(2, 0, 2, 0), ToolTip = todo.IsCompleted ? "改为未开始" : "标为完成"
        };
        AutomationProperties.SetName(completedBox, $"完成待办：{todo.Title}");
        completedBox.Click += (_, _) => SetTodoCompletion(todo, completedBox);
        row.Children.Add(completedBox);
        string dueText = todo.DueDate?.ToString("MM.dd", CultureInfo.InvariantCulture) ?? "";
        if (todo.DueDate.HasValue && todo.DueTime is TimeOnly dueTime)
            dueText += " " + dueTime.ToString(dueTime.Second == 0 ? "HH:mm" : "HH:mm:ss", CultureInfo.InvariantCulture);
        Button titleButton = CreateRecordButton(todo.Title, dueText, todo.IsCompleted, todo.Id, todo.GroupId);
        titleButton.ToolTip = $"{todo.Title}\n{TodoStatusPicker.GetLabel(todo.Status)}" + (dueText.Length == 0 ? "" : " · " + dueText);
        var statusMenu = new MenuItem { Header = "待办状态" };
        AutomationProperties.SetName(statusMenu, "待办状态：" + todo.Title);
        foreach (TodoStatus status in new[] { TodoStatus.NotStarted, TodoStatus.InProgress, TodoStatus.Completed })
        {
            var choice = new MenuItem
            {
                Header = TodoStatusPicker.GetLabel(status), Tag = status,
                IsCheckable = true, IsChecked = todo.Status == status, IsEnabled = todo.Status != status
            };
            choice.Click += (_, _) =>
            {
                if (ChangeTodoStatus(todo, status)) return;
                foreach (MenuItem item in statusMenu.Items) item.IsChecked = Equals(item.Tag, todo.Status);
            };
            statusMenu.Items.Add(choice);
        }
        titleButton.ContextMenu ??= new ContextMenu();
        titleButton.ContextMenu.Items.Insert(0, statusMenu);
        row.ContextMenu = titleButton.ContextMenu;
        Grid.SetColumn(titleButton, 1);
        row.Children.Add(titleButton);
        var detail = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        if (todo.Status == TodoStatus.InProgress)
        {
            var progressDot = new System.Windows.Shapes.Ellipse { Width = 5, Height = 5, Margin = new Thickness(5, 0, 5, 0), ToolTip = "进行中" };
            progressDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "AccentBrush");
            detail.Children.Add(progressDot);
        }
        detail.Children.Add(BindBrush(new TextBlock
        {
            Text = dueText, ToolTip = dueText, FontSize = 10, MaxWidth = 90,
            Visibility = dueText.Length == 0 ? Visibility.Collapsed : Visibility.Visible,
            TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(4, 0, 3, 0)
        }, TextBlock.ForegroundProperty, "SecondaryInkBrush"));
        Grid.SetColumn(detail, 2);
        row.Children.Add(detail);
        return row;
    }

    private bool ChangeTodoStatus(TodoItem todo, TodoStatus status)
    {
        bool shouldCelebrate;
        try
        {
            TodoItem current = _store.LoadTodos().FirstOrDefault(saved => saved.Id == todo.Id)
                ?? throw new KeyNotFoundException("待办已不存在。");
            shouldCelebrate = status == TodoStatus.Completed && !current.IsCompleted;
            _store.SetTodoStatus(todo.Id, status);
            SetStatus("");
            ReloadRecords();
        }
        catch (Exception exception)
        {
            SetStatus($"更新待办状态失败。{exception.Message}", true);
            UpdateCardHeight();
            return false;
        }
        if (shouldCelebrate && _celebrate is not null)
            RunAction(_celebrate, "待办已完成，但庆祝动作未能播放");
        return true;
    }

    private void SetTodoCompletion(TodoItem todo, CheckBox completedBox)
    {
        TodoStatus status = completedBox.IsChecked == true ? TodoStatus.Completed : TodoStatus.NotStarted;
        if (!ChangeTodoStatus(todo, status))
            completedBox.IsChecked = todo.IsCompleted;
    }
}
