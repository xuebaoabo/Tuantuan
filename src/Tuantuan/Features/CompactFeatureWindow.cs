using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Tuantuan.Data;

namespace Tuantuan.Features;

/// <summary>备忘、待办和提醒的简洁列表；待办可切换状态，展开由应用保留完整编辑器。</summary>
internal sealed class CompactFeatureWindow : CardWindow
{
    private readonly DataStore _store;
    private readonly string _feature;
    private readonly Action _expand;
    private readonly Action? _celebrate;
    private readonly ContentGroupBar? _groupBar;
    private readonly StackPanel _recordList = new();
    private readonly TextBlock _summary = new() { FontSize = 10, VerticalAlignment = VerticalAlignment.Center };
    private volatile bool _isClosed;
    private int _isRefreshQueued;

    internal CompactFeatureWindow(DataStore store, string feature, Action expand, Action? celebrate = null)
        : base(GetFeatureTitle(feature), "", "#EBF8F6", 300, 300)
    {
        MinWidth = 260;
        MinHeight = 200;
        _store = store;
        _feature = feature;
        _expand = expand;
        _celebrate = celebrate;
        SetEditorPresentation(true);
        int contentColumn = 0;
        if (feature is "notes" or "todos")
        {
            Width = 420;
            MinWidth = 380;
            _groupBar = new ContentGroupBar(store,
                feature == "notes" ? ContentGroupKind.Notes : ContentGroupKind.Todos, ReloadRecords);
            Body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(112) });
            Body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
            Body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetRowSpan(_groupBar, 2);
            Body.Children.Add(_groupBar);
            contentColumn = 2;
        }
        Body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var toolbar = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 0, 0, 4) };
        Button expandButton = CreateButton("展开", ExpandFeature);
        expandButton.SetResourceReference(StyleProperty, "QuietButton");
        expandButton.MinHeight = 0;
        expandButton.Height = 24;
        expandButton.FontSize = 10;
        expandButton.Padding = new Thickness(8, 2, 8, 2);
        expandButton.Margin = new Thickness(0);
        expandButton.ToolTip = "打开完整页面";
        AutomationProperties.SetName(expandButton, $"展开{GetFeatureTitle(feature)}完整页面");
        DockPanel.SetDock(expandButton, Dock.Right);
        toolbar.Children.Add(expandButton);
        _summary.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
        toolbar.Children.Add(_summary);
        Grid.SetColumn(toolbar, contentColumn);
        Body.Children.Add(toolbar);
        var scroll = new ScrollViewer
        {
            Content = _recordList,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        Grid.SetRow(scroll, 1);
        Grid.SetColumn(scroll, contentColumn);
        Body.Children.Add(scroll);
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

    private static string GetFeatureTitle(string feature) => feature switch
    {
        "notes" => "备忘", "todos" => "待办", "reminders" => "提醒",
        _ => throw new ArgumentException("此功能不支持简洁显示。", nameof(feature))
    };

    private void ExpandFeature() => RunAction(_expand, "无法打开完整页面");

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
            _summary.Text = $"{rowList.Count} 条{GetFeatureTitle(_feature)}";
            if (rowList.Count == 0)
                _recordList.Children.Add(BindBrush(new TextBlock
                {
                    Text = $"还没有{GetFeatureTitle(_feature)}。", FontSize = 11, TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(4, 22, 4, 0)
                }, TextBlock.ForegroundProperty, "EmptyStateBrush"));
        }, "读取列表失败");
    }

    private Button CreateRecordButton(string title, string detail, bool isCompleted = false, string? recordId = null, string? groupId = null)
    {
        var text = new StackPanel();
        text.Children.Add(BindBrush(new TextBlock
        {
            Text = title, ToolTip = title, FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis,
            TextDecorations = isCompleted ? TextDecorations.Strikethrough : null
        }, TextBlock.ForegroundProperty, isCompleted ? "CompletedTextBrush" : "InkBrush"));
        text.Children.Add(BindBrush(new TextBlock
        {
            Text = detail, ToolTip = detail, FontSize = 10, Margin = new Thickness(0, 3, 0, 0),
            TextTrimming = TextTrimming.CharacterEllipsis
        }, TextBlock.ForegroundProperty, "SecondaryInkBrush"));
        Button button = CreateButton("", ExpandFeature);
        button.Content = text;
        button.SetResourceReference(StyleProperty, "QuietButton");
        button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        button.Background = Brushes.Transparent;
        button.BorderThickness = new Thickness(0);
        button.Padding = new Thickness(4, 6, 4, 6);
        button.Margin = new Thickness(0, 0, 0, 2);
        button.MinHeight = 42;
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
        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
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
        string dueText = todo.DueDate?.ToString("MM.dd", CultureInfo.InvariantCulture) ?? "无到期日";
        if (todo.DueDate.HasValue && todo.DueTime is TimeOnly dueTime)
            dueText += " " + dueTime.ToString(dueTime.Second == 0 ? "HH:mm" : "HH:mm:ss", CultureInfo.InvariantCulture);
        Button titleButton = CreateRecordButton(todo.Title, dueText, todo.IsCompleted, todo.Id, todo.GroupId);
        Grid.SetColumn(titleButton, 1);
        row.Children.Add(titleButton);
        Button statusButton = TodoStatusPicker.Create(todo, status => ChangeTodoStatus(todo, status));
        statusButton.Margin = new Thickness(3, 0, 0, 0);
        Grid.SetColumn(statusButton, 2);
        row.Children.Add(statusButton);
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
