using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Tuantuan.Data;
using Tuantuan.Desktop;
using Tuantuan.Features;
using Xunit;

namespace Tuantuan.Tests;

/// <summary>简洁视图使用临时数据和隐藏 WPF 线程；不显示窗口、不注册全局快捷键。</summary>
[Collection("Hidden WPF draft lifecycle")]
public sealed class CompactFeatureWindowTests(HiddenWpfHost host)
{
    [Theory]
    [InlineData("notes", "备忘")]
    [InlineData("todos", "待办")]
    [InlineData("reminders", "提醒")]
    public void Constructor_EmptyStore_ShowsSmallCardWithFullPageActionInMenu(string feature, string title)
    {
        RunWithStore(store =>
        {
            int expansionCount = 0;
            var window = new CompactFeatureWindow(store, feature, () => expansionCount++);
            try
            {
                Assert.Equal(300, window.Width);
                Assert.InRange(window.Height, 56, 100);
                Assert.Equal(260, window.MinWidth);
                Assert.True(window.MinHeight <= window.Height);
                Assert.False(window.ShowInTaskbar);
                Assert.Empty(Descendants(window).OfType<TextBox>());
                Assert.Empty(Descendants(window).OfType<DatePicker>());
                AssertGroupTree(window, feature);
                Assert.All(Descendants(window).OfType<ContentGroupBar>(), groups => Assert.Equal(Visibility.Collapsed, groups.Visibility));
                FindNamedButton(window, $"收起{title}卡片");
                Assert.Contains(Descendants(window).OfType<TextBlock>(), text => text.Text == $"还没有{title}。");
                Assert.Equal(Visibility.Collapsed, Assert.Single(Descendants(window).OfType<Image>(), image => image.Name == "CardPetDecoration").Visibility);
                Assert.DoesNotContain(Descendants(window).OfType<Button>(), button => Equals(button.Content, "展开"));
                AssertSummary(window, 0, title);
                MenuItem expand = FindFullPageMenu(window, title);
                expand.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                Assert.Equal(1, expansionCount);
                Assert.Empty(store.LoadNotes());
                Assert.Empty(store.LoadTodos());
                Assert.Empty(store.LoadReminders());
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window).Handle);
            }
            finally { window.Close(); }
        });
    }

    [Theory]
    [InlineData("notes", "备忘")]
    [InlineData("todos", "待办")]
    [InlineData("reminders", "提醒")]
    public void CompactList_CollapseRefreshAndExpand_KeepsAllRecordsAndUpdatesSummary(string feature, string title)
    {
        RunWithStore(store =>
        {
            for (int index = 1; index <= 5; index++) SavePreviewRecord(store, feature, $"内容 {index}");
            int editorExpansionCount = 0;
            var window = new CompactFeatureWindow(store, feature, () => editorExpansionCount++);
            try
            {
                Assert.Equal(5, RecordTitles(window, feature).Count);
                double expandedHeight = window.Height;
                Assert.InRange(expandedHeight, 100, 280);
                AssertSummary(window, 5, title);

                FindNamedButton(window, $"收起{title}卡片").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(5, RecordTitles(window, feature).Count);
                double collapsedHeight = window.Height;
                Assert.True(collapsedHeight < expandedHeight);
                Assert.Equal(Visibility.Collapsed, Assert.Single(Descendants(window).OfType<ScrollViewer>()).Visibility);
                Assert.Equal(0, editorExpansionCount);

                SavePreviewRecord(store, feature, "收起时新增");
                DrainPendingRefresh();
                Assert.Equal(6, RecordTitles(window, feature).Count);
                Assert.Contains("收起时新增", RecordTitles(window, feature));
                Assert.Equal(collapsedHeight, window.Height);
                AssertSummary(window, 6, title);

                FindNamedButton(window, $"展开{title}卡片").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(6, RecordTitles(window, feature).Count);
                Assert.True(window.Height > collapsedHeight);
                Assert.Equal(Visibility.Visible, Assert.Single(Descendants(window).OfType<ScrollViewer>()).Visibility);

                SavePreviewRecord(store, feature, "展开时新增");
                DrainPendingRefresh();
                Assert.Equal(7, RecordTitles(window, feature).Count);
                Assert.Contains("展开时新增", RecordTitles(window, feature));
                AssertSummary(window, 7, title);
                Assert.Equal(0, editorExpansionCount);
                Assert.False(window.ShowInTaskbar);
            }
            finally { window.Close(); }
        });
    }

    [Theory]
    [InlineData("notes")]
    [InlineData("todos")]
    public void GroupToggle_SelectThenHide_PreservesFilterAndRestoresCompactWidth(string feature)
    {
        RunWithStore(store =>
        {
            ContentGroupKind kind = feature == "notes" ? ContentGroupKind.Notes : ContentGroupKind.Todos;
            ContentGroup selected = store.CreateGroup(kind, "当前分组");
            ContentGroup other = store.CreateGroup(kind, "另一分组");
            SaveGroupRecord(store, feature, "当前分组内容", selected.Id);
            SaveGroupRecord(store, feature, "其他分组内容", other.Id);
            var window = new CompactFeatureWindow(store, feature, () => { });
            try
            {
                ContentGroupBar groups = Assert.Single(Descendants(window).OfType<ContentGroupBar>());
                Assert.Equal(Visibility.Collapsed, groups.Visibility);
                double compactWidth = window.Width;
                FindNamedButton(window, "展开分组").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(Visibility.Visible, groups.Visibility);
                Assert.True(window.Width > compactWidth);
                groups.SelectGroup(selected.Id);
                Assert.Equal("当前分组内容", Assert.Single(RecordTitles(window, feature)));

                FindNamedButton(window, "收起分组").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(Visibility.Collapsed, groups.Visibility);
                Assert.Equal(compactWidth, window.Width);
                Assert.Equal("当前分组内容", Assert.Single(RecordTitles(window, feature)));
                SaveGroupRecord(store, feature, "当前分组新增", selected.Id);
                DrainPendingRefresh();
                Assert.Equal(2, RecordTitles(window, feature).Count);
                Assert.DoesNotContain("其他分组内容", RecordTitles(window, feature));

                FindNamedButton(window, "展开分组").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(Visibility.Visible, groups.Visibility);
                Assert.Equal(selected.Id, groups.NewItemGroupId);
                Assert.False(groups.MatchesGroup(other.Id));

                string title = FeatureTitle(feature);
                FindNamedButton(window, $"收起{title}卡片").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(Visibility.Collapsed, groups.Visibility);
                Assert.Equal(compactWidth, window.Width);
                Assert.Equal(2, RecordTitles(window, feature).Count);
                Assert.Equal(selected.Id, groups.NewItemGroupId);
                FindNamedButton(window, $"展开{title}卡片").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(2, RecordTitles(window, feature).Count);
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void Todos_ResizeThenRefreshAndCollapse_PreservesUserSizeWhenExpanded()
    {
        RunWithStore(store =>
        {
            var todo = new TodoItem { Title = "保留我的卡片尺寸" };
            store.SaveTodo(todo);
            var window = new CompactFeatureWindow(store, "todos", () => { });
            try
            {
                CardResizeBehavior.Attach(window).BeginResize();
                window.Width = 400;
                window.Height = 340;
                SelectStatus(window, todo.Title, TodoStatus.InProgress);
                DrainPendingRefresh();
                Assert.Equal(400, window.Width);
                Assert.Equal(340, window.Height);

                FindNamedButton(window, "收起待办卡片").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                double collapsedHeight = window.Height;
                Assert.True(collapsedHeight < 340);
                SavePreviewRecord(store, "todos", "收起时收到的新待办");
                DrainPendingRefresh();
                Assert.Equal(collapsedHeight, window.Height);
                FindNamedButton(window, "展开待办卡片").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(2, RecordTitles(window, "todos").Count);
                Assert.Equal(400, window.Width);
                Assert.Equal(340, window.Height);
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window).Handle);
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void Notes_StoreChanges_RefreshesLatestSavedContentAndStopsAfterClose()
    {
        RunWithStore(store =>
        {
            var note = new Note { Title = "原始标题", Body = "完整正文保留" };
            store.SaveNote(note);
            var window = new CompactFeatureWindow(store, "notes", () => { });
            try
            {
                store.SaveNote(note with { Title = "中间版本" });
                store.SaveNote(note with { Title = "最终标题" });
                DrainPendingRefresh();
                Assert.Contains(Descendants(window).OfType<TextBlock>(), text => text.Text == "最终标题");
                Assert.DoesNotContain(Descendants(window).OfType<TextBlock>(), text => text.Text is "原始标题" or "中间版本");
                Assert.Equal("完整正文保留", Assert.Single(store.LoadNotes()).Body);

                store.SaveNote(note with { Title = "关闭前排队的变化" });
                window.Close();
                store.SaveNote(note with { Title = "关闭后的变化" });
                DrainPendingRefresh();

                Assert.DoesNotContain(Descendants(window).OfType<TextBlock>(), text => text.Text is "关闭前排队的变化" or "关闭后的变化");
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void Todos_Completion_PreservesFieldsAndCancelsLinkedReminder()
    {
        RunWithStore(store =>
        {
            var todo = new TodoItem
            {
                Title = "准备周报", Details = "保留完整说明", Priority = 2,
                DueDate = new DateOnly(2036, 1, 2), DueTime = new TimeOnly(14, 35, 12)
            };
            store.SaveTodo(todo);
            store.SaveReminder(new Reminder { Title = "周报提醒", TodoId = todo.Id, DueUtc = DateTimeOffset.UtcNow.AddHours(1) });
            int celebrationCount = 0;
            var window = new CompactFeatureWindow(store, "todos", () => { }, () => celebrationCount++);
            try
            {
                CheckBox complete = Assert.Single(Descendants(window).OfType<CheckBox>());
                complete.IsChecked = true;
                complete.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
                DrainPendingRefresh();

                TodoItem saved = Assert.Single(store.LoadTodos());
                Assert.True(saved.IsCompleted);
                Assert.Equal(todo.Title, saved.Title);
                Assert.Equal(todo.Details, saved.Details);
                Assert.Equal(todo.Priority, saved.Priority);
                Assert.Equal(todo.DueDate, saved.DueDate);
                Assert.Equal(todo.DueTime, saved.DueTime);
                Assert.False(Assert.Single(store.LoadReminders()).IsEnabled);
                Assert.Equal(1, celebrationCount);
                Assert.Contains(Descendants(window).OfType<TextBlock>(), text => text.Text == "01.02 14:35:12");
                AssertSelectedStatus(window, todo.Title, TodoStatus.Completed);

                CheckBox undoComplete = Assert.Single(Descendants(window).OfType<CheckBox>());
                undoComplete.IsChecked = false;
                undoComplete.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
                DrainPendingRefresh();
                Assert.False(Assert.Single(store.LoadTodos()).IsCompleted);
                Assert.False(Assert.Single(store.LoadReminders()).IsEnabled);
                Assert.Equal(1, celebrationCount);
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void Todos_DeletedRecordBeforeClick_ReportsFailureWithoutRecreatingRecord()
    {
        RunWithStore(store =>
        {
            var todo = new TodoItem { Title = "即将删除的待办" };
            store.SaveTodo(todo);
            var window = new CompactFeatureWindow(store, "todos", () => { });
            try
            {
                CheckBox complete = Assert.Single(Descendants(window).OfType<CheckBox>());
                store.DeleteTodo(todo.Id);
                complete.IsChecked = true;
                complete.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
                Assert.False(complete.IsChecked);
                Assert.Empty(store.LoadTodos());
                Assert.Contains(Descendants(window).OfType<TextBlock>(), text => text.Text.Contains("更新待办状态失败", StringComparison.Ordinal));
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void Todos_StatusMenuTransitions_PersistAndCancelRemindersOnlyWhenCompleted()
    {
        RunWithStore(store =>
        {
            var todo = new TodoItem { Title = "跟进三阶段工作", Details = "状态切换保留说明", Priority = 1 };
            store.SaveTodo(todo);
            store.SaveReminder(new Reminder { Title = "工作提醒", TodoId = todo.Id, DueUtc = DateTimeOffset.UtcNow.AddHours(1) });
            int celebrationCount = 0;
            var window = new CompactFeatureWindow(store, "todos", () => { }, () => celebrationCount++);
            try
            {
                AssertSelectedStatus(window, todo.Title, TodoStatus.NotStarted);
                SelectStatus(window, todo.Title, TodoStatus.InProgress);
                DrainPendingRefresh();
                TodoItem ongoing = Assert.Single(store.LoadTodos());
                Assert.Equal(TodoStatus.InProgress, ongoing.Status);
                Assert.False(ongoing.IsCompleted);
                Assert.True(ongoing.IsInProgress);
                Assert.Equal(todo.Details, ongoing.Details);
                Assert.Equal(todo.Priority, ongoing.Priority);
                Assert.True(Assert.Single(store.LoadReminders()).IsEnabled);
                AssertSelectedStatus(window, todo.Title, TodoStatus.InProgress);
                Assert.Equal(0, celebrationCount);

                SelectStatus(window, todo.Title, TodoStatus.NotStarted);
                DrainPendingRefresh();
                Assert.Equal(TodoStatus.NotStarted, Assert.Single(store.LoadTodos()).Status);
                Assert.True(Assert.Single(store.LoadReminders()).IsEnabled);
                AssertSelectedStatus(window, todo.Title, TodoStatus.NotStarted);

                SelectStatus(window, todo.Title, TodoStatus.Completed);
                DrainPendingRefresh();
                TodoItem completed = Assert.Single(store.LoadTodos());
                Assert.Equal(TodoStatus.Completed, completed.Status);
                Assert.False(completed.IsInProgress);
                Assert.False(Assert.Single(store.LoadReminders()).IsEnabled);
                AssertSelectedStatus(window, todo.Title, TodoStatus.Completed);
                Assert.Equal(1, celebrationCount);

                SelectStatus(window, todo.Title, TodoStatus.InProgress);
                DrainPendingRefresh();
                Assert.Equal(TodoStatus.InProgress, Assert.Single(store.LoadTodos()).Status);
                Assert.False(Assert.Single(store.LoadReminders()).IsEnabled);
                Assert.Equal(1, celebrationCount);
                window.Close();

                var reopenedStore = new DataStore(store.DataDirectory);
                reopenedStore.Initialize();
                var reopened = new CompactFeatureWindow(reopenedStore, "todos", () => { });
                try
                {
                    Assert.Equal(TodoStatus.InProgress, Assert.Single(reopenedStore.LoadTodos()).Status);
                    AssertSelectedStatus(reopened, todo.Title, TodoStatus.InProgress);
                    Assert.False(Assert.Single(reopenedStore.LoadReminders()).IsEnabled);
                    Assert.Equal(IntPtr.Zero, new WindowInteropHelper(reopened).Handle);
                }
                finally { reopened.Close(); }
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void Todos_StatusMenuWithoutSelection_DoesNotWriteOrChangeStatus()
    {
        RunWithStore(store =>
        {
            var todo = new TodoItem { Title = "只查看状态选项", IsInProgress = true };
            store.SaveTodo(todo);
            TodoItem original = Assert.Single(store.LoadTodos());
            int changes = 0;
            store.Changed += () => changes++;
            var window = new CompactFeatureWindow(store, "todos", () => { });
            try
            {
                Button titleButton = FindRecordButton(window, "todos", todo.Title);
                ContextMenu menu = Assert.IsType<ContextMenu>(titleButton.ContextMenu);
                menu.RaiseEvent(new RoutedEventArgs(ContextMenu.OpenedEvent));
                MenuItem statusMenu = FindStatusMenu(window, todo.Title);
                MenuItem selected = Assert.Single(statusMenu.Items.Cast<MenuItem>(), item => Equals(item.Tag, TodoStatus.InProgress));
                Assert.True(selected.IsChecked);
                Assert.False(selected.IsEnabled);
                Assert.Equal(new[] { "未开始", "进行中", "已完成" }, statusMenu.Items.Cast<MenuItem>().Select(item => item.Header));
                menu.RaiseEvent(new RoutedEventArgs(ContextMenu.ClosedEvent));
                DrainPendingRefresh();
                Assert.Equal(original, Assert.Single(store.LoadTodos()));
                AssertSelectedStatus(window, todo.Title, TodoStatus.InProgress);
                Assert.Equal(0, changes);
                Assert.False(menu.IsOpen);
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window).Handle);
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void Todos_DeletedBeforeStatusSelection_DoesNotResurrectOrChangeSelectedStatus()
    {
        RunWithStore(store =>
        {
            var todo = new TodoItem { Title = "删除后状态不可修改", IsInProgress = true };
            store.SaveTodo(todo);
            int celebrationCount = 0;
            var window = new CompactFeatureWindow(store, "todos", () => { }, () => celebrationCount++);
            try
            {
                MenuItem originalMenu = FindStatusMenu(window, todo.Title);
                store.DeleteTodo(todo.Id);
                MenuItem completed = Assert.Single(originalMenu.Items.Cast<MenuItem>(), item => Equals(item.Tag, TodoStatus.Completed));
                completed.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                Assert.Empty(store.LoadTodos());
                Assert.Equal(TodoStatus.InProgress, Assert.Single(originalMenu.Items.Cast<MenuItem>(), item => item.IsChecked).Tag);
                Assert.Equal(0, celebrationCount);
                Assert.Contains(Descendants(window).OfType<TextBlock>(), text => text.Text.Contains("更新待办状态失败", StringComparison.Ordinal));
                DrainPendingRefresh();
                Assert.Empty(store.LoadTodos());
                Assert.Empty(RecordTitles(window, "todos"));
            }
            finally { window.Close(); }
        });
    }
    [Fact]
    public void Reminders_DueOccurrence_ShowsPendingWithoutAcknowledgingOnOpenOrExpand()
    {
        RunWithStore(store =>
        {
            DateTimeOffset now = DateTimeOffset.UtcNow;
            var reminder = new Reminder { Title = "需要确认的提醒", DueUtc = now.AddMinutes(-1) };
            store.SaveReminder(reminder);
            ReminderOccurrence occurrence = Assert.Single(store.CheckDue(now));
            int expansionCount = 0;
            var window = new CompactFeatureWindow(store, "reminders", () => expansionCount++);
            try
            {
                Assert.Contains(Descendants(window).OfType<TextBlock>(), text => text.Text == "待确认 · 一次");
                Assert.Empty(Descendants(window).OfType<CheckBox>());
                Button row = Assert.Single(Descendants(window).OfType<Button>(), button =>
                    AutomationProperties.GetName(button) == "展开提醒：需要确认的提醒");
                row.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(1, expansionCount);
                ReminderOccurrence saved = Assert.Single(store.LoadPendingOccurrences());
                Assert.Equal(occurrence.Id, saved.Id);
                Assert.Null(saved.AcknowledgedUtc);
                Assert.Null(saved.DisplayedUtc);
            }
            finally { window.Close(); }
        });
    }

    [Theory]
    [InlineData("notes")]
    [InlineData("todos")]
    public void GroupedRecords_FilterAndMoveBetweenGroups_ReopeningStartsWithAllRecords(string feature)
    {
        RunWithStore(store =>
        {
            ContentGroupKind kind = feature == "notes" ? ContentGroupKind.Notes : ContentGroupKind.Todos;
            ContentGroup first = store.CreateGroup(kind, "收集");
            ContentGroup second = store.CreateGroup(kind, "整理");
            SaveGroupRecord(store, feature, "需要移动的内容", first.Id);
            SaveGroupRecord(store, feature, "第二组原有内容", second.Id);
            SaveGroupRecord(store, feature, "原有未分组内容", null);
            var window = new CompactFeatureWindow(store, feature, () => { });
            try
            {
                ContentGroupBar groups = Assert.Single(Descendants(window).OfType<ContentGroupBar>());
                groups.SelectGroup(first.Id);
                Assert.Equal("需要移动的内容", Assert.Single(RecordTitles(window, feature)));
                MoveFromRow(window, feature, "需要移动的内容", second.Id);
                DrainPendingRefresh();
                Assert.Empty(RecordTitles(window, feature));
                Assert.Equal(second.Id, ReadGroupId(store, feature, "需要移动的内容"));

                groups.SelectGroup(second.Id);
                Assert.Equal(2, RecordTitles(window, feature).Count);
                MoveFromRow(window, feature, "需要移动的内容", null);
                DrainPendingRefresh();
                Assert.Equal("第二组原有内容", Assert.Single(RecordTitles(window, feature)));
                Assert.Null(ReadGroupId(store, feature, "需要移动的内容"));
                groups.SelectGroup(null);
                Assert.Equal(2, RecordTitles(window, feature).Count);
                Assert.Contains("需要移动的内容", RecordTitles(window, feature));
                Assert.Contains("原有未分组内容", RecordTitles(window, feature));
                window.Close();

                var reopened = new CompactFeatureWindow(store, feature, () => { });
                try
                {
                    Assert.Equal(3, RecordTitles(reopened, feature).Count);
                    ContentGroupBar reopenedGroups = Assert.Single(Descendants(reopened).OfType<ContentGroupBar>());
                    Assert.True(reopenedGroups.MatchesGroup(null));
                    Assert.True(reopenedGroups.MatchesGroup(first.Id));
                    Assert.True(reopenedGroups.MatchesGroup(second.Id));
                    Assert.Equal(IntPtr.Zero, new WindowInteropHelper(reopened).Handle);
                }
                finally { reopened.Close(); }
            }
            finally { window.Close(); }
        });
    }

    [Theory]
    [InlineData("notes")]
    [InlineData("todos")]
    public void GroupedRecords_DeletedSelectedGroup_RefreshesToUngroupedWithoutChangingContents(string feature)
    {
        RunWithStore(store =>
        {
            ContentGroupKind kind = feature == "notes" ? ContentGroupKind.Notes : ContentGroupKind.Todos;
            ContentGroup deleted = store.CreateGroup(kind, "会删除的分组");
            ContentGroup retained = store.CreateGroup(kind, "保留的分组");
            SaveGroupRecord(store, feature, "保留所有内容", deleted.Id);
            SaveGroupRecord(store, feature, "原本未分组", null);
            SaveGroupRecord(store, feature, "另一个分组", retained.Id);
            Note? originalNote = feature == "notes" ? store.LoadNotes().Single(note => note.Title == "保留所有内容") : null;
            TodoItem? originalTodo = feature == "todos" ? store.LoadTodos().Single(todo => todo.Title == "保留所有内容") : null;
            var window = new CompactFeatureWindow(store, feature, () => { });
            try
            {
                ContentGroupBar groups = Assert.Single(Descendants(window).OfType<ContentGroupBar>());
                groups.SelectGroup(deleted.Id);
                Assert.Equal("保留所有内容", Assert.Single(RecordTitles(window, feature)));
                store.DeleteGroup(deleted.Id);
                DrainPendingRefresh();
                Assert.True(groups.MatchesGroup(null));
                Assert.False(groups.MatchesGroup(retained.Id));
                Assert.Equal(2, RecordTitles(window, feature).Count);
                Assert.Contains("保留所有内容", RecordTitles(window, feature));
                Assert.Contains("原本未分组", RecordTitles(window, feature));
                if (originalNote is not null)
                {
                    Assert.Equal(originalNote with { GroupId = null }, store.LoadNotes().Single(note => note.Id == originalNote.Id));
                    Assert.Equal(3, store.LoadNotes().Count);
                }
                else
                {
                    Assert.Equal(originalTodo! with { GroupId = null }, store.LoadTodos().Single(todo => todo.Id == originalTodo!.Id));
                    Assert.Equal(3, store.LoadTodos().Count);
                }
                Button row = FindRecordButton(window, feature, "保留所有内容");
                MenuItem move = Assert.Single(row.ContextMenu.Items.OfType<MenuItem>(), item => Equals(item.Header, "移动到分组"));
                Assert.DoesNotContain(move.Items.Cast<MenuItem>(), item => Equals(item.Tag, deleted.Id));
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void GroupedTodo_StatusChanges_PreserveSelectedGroupAndMembership()
    {
        RunWithStore(store =>
        {
            ContentGroup group = store.CreateGroup(ContentGroupKind.Todos, "当前项目");
            var todo = new TodoItem { Title = "分组中的待办", GroupId = group.Id, Details = "保留事项说明" };
            store.SaveTodo(todo);
            var window = new CompactFeatureWindow(store, "todos", () => { });
            try
            {
                ContentGroupBar groups = Assert.Single(Descendants(window).OfType<ContentGroupBar>());
                groups.SelectGroup(group.Id);
                foreach (TodoStatus status in new[] { TodoStatus.InProgress, TodoStatus.Completed, TodoStatus.NotStarted })
                {
                    SelectStatus(window, todo.Title, status);
                    DrainPendingRefresh();
                    TodoItem saved = Assert.Single(store.LoadTodos());
                    Assert.Equal(status, saved.Status);
                    Assert.Equal(group.Id, saved.GroupId);
                    Assert.Equal(todo.Details, saved.Details);
                    Assert.True(groups.MatchesGroup(group.Id));
                    Assert.False(groups.MatchesGroup(null));
                    Assert.Equal(todo.Title, Assert.Single(RecordTitles(window, "todos")));
                }
            }
            finally { window.Close(); }
        });
    }

    [Theory]
    [InlineData("notes")]
    [InlineData("todos")]
    public void NestedGroups_SelectionAndMove_KeepCurrentBranchAndRecordState(string feature)
    {
        RunWithStore(store =>
        {
            ContentGroupKind kind = feature == "notes" ? ContentGroupKind.Notes : ContentGroupKind.Todos;
            ContentGroup parent = store.CreateGroup(kind, "父分组");
            ContentGroup child = store.CreateGroup(kind, "子分组", parent.Id);
            ContentGroup leaf = store.CreateGroup(kind, "第三层", child.Id);
            SaveGroupRecord(store, feature, "父层内容", parent.Id);
            SaveGroupRecord(store, feature, "子层内容", child.Id);
            SaveGroupRecord(store, feature, "第三层内容", leaf.Id);
            var window = new CompactFeatureWindow(store, feature, () => { });
            try
            {
                ContentGroupBar groups = Assert.Single(Descendants(window).OfType<ContentGroupBar>());
                groups.SelectGroup(parent.Id);
                Assert.Equal(3, RecordTitles(window, feature).Count);
                groups.SelectGroup(child.Id);
                Assert.Equal(2, RecordTitles(window, feature).Count);
                if (feature == "todos")
                {
                    SelectStatus(window, "子层内容", TodoStatus.Completed);
                    DrainPendingRefresh();
                    Assert.Equal(TodoStatus.Completed, store.LoadTodos().Single(todo => todo.Title == "子层内容").Status);
                    Assert.Equal(child.Id, groups.NewItemGroupId);
                }
                MoveFromRow(window, feature, "第三层内容", parent.Id);
                DrainPendingRefresh();
                Assert.Equal("子层内容", Assert.Single(RecordTitles(window, feature)));
                Assert.Equal(child.Id, groups.NewItemGroupId);
                Assert.Equal(parent.Id, ReadGroupId(store, feature, "第三层内容"));
                if (feature == "todos")
                    Assert.Equal(TodoStatus.Completed, store.LoadTodos().Single(todo => todo.Title == "子层内容").Status);
                groups.SelectGroup(parent.Id);
                Assert.Equal(3, RecordTitles(window, feature).Count);
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window).Handle);
            }
            finally { window.Close(); }
        });
    }

    [Theory]
    [InlineData("notes", "light")]
    [InlineData("notes", "dark")]
    [InlineData("todos", "light")]
    [InlineData("todos", "dark")]
    [InlineData("reminders", "light")]
    [InlineData("reminders", "dark")]
    public void CompactLists_ThemesAndMinimumSize_RenderAllRecordsCollapsedHeaderAndGroupLayouts(string feature, string skinId)
    {
        RunWithStore(store =>
        {
            ContentGroup noteRoot = store.CreateGroup(ContentGroupKind.Notes, "工作与生活");
            ContentGroup noteGroup = store.CreateGroup(ContentGroupKind.Notes, "本周灵感", noteRoot.Id);
            ContentGroup todoRoot = store.CreateGroup(ContentGroupKind.Todos, "当前项目");
            ContentGroup todoGroup = store.CreateGroup(ContentGroupKind.Todos, "执行计划", todoRoot.Id);
            for (int index = 1; index <= 8; index++)
            {
                store.SaveNote(new Note { Title = $"备忘 {index} · 给明天留一点准备时间", Body = "简洁视图不会编辑这段正文。", GroupId = noteGroup.Id });
                store.SaveTodo(new TodoItem
                {
                    Title = $"待办 {index} · 整理计划与工作记录", DueDate = new DateOnly(2036, 1, index),
                    DueTime = new TimeOnly(14, 30), IsCompleted = index % 3 == 0, IsInProgress = index % 3 == 2, GroupId = todoGroup.Id
                });
                store.SaveReminder(new Reminder { Title = $"提醒 {index} · 记得喝水与休息", DueUtc = new DateTimeOffset(2036, 1, index, 6, 30, 0, TimeSpan.Zero) });
            }
            SystemSkin.Apply(Application.Current, skinId);
            var window = new CompactFeatureWindow(store, feature, () => { });
            try
            {
                if (feature is "notes" or "todos")
                    Assert.Single(Descendants(window).OfType<ContentGroupBar>()).SelectGroup(feature == "notes" ? noteRoot.Id : todoRoot.Id);
                Assert.Equal(8, RecordTitles(window, feature).Count);
                RenderPreview(window, $"{feature}-{skinId}.png", shouldScroll: true);
                string title = FeatureTitle(feature);
                double expandedHeight = window.Height;
                FindNamedButton(window, $"收起{title}卡片").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.True(window.Height < expandedHeight);
                RenderPreview(window, $"{feature}-{skinId}-collapsed.png", shouldScroll: false, isCollapsed: true);
                FindNamedButton(window, $"展开{title}卡片").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(8, RecordTitles(window, feature).Count);
                RenderPreview(window, $"{feature}-{skinId}-expanded.png", shouldScroll: true);
                if (feature is "notes" or "todos")
                {
                    FindNamedButton(window, "展开分组").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    RenderPreview(window, $"{feature}-{skinId}-groups.png", shouldScroll: true);
                    FindNamedButton(window, "收起分组").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
                window.Width = window.MinWidth;
                window.Height = window.MinHeight;
                RenderPreview(window, $"{feature}-{skinId}-minimum.png", shouldScroll: true);
                Assert.Empty(Descendants(window).OfType<TextBox>());
                AssertGroupTree(window, feature);
                Assert.False(window.IsVisible);
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window).Handle);
            }
            finally
            {
                window.Close();
                SystemSkin.Apply(Application.Current, "light");
            }
        });
    }

    [Theory]
    [InlineData("light")]
    [InlineData("dark")]
    public void Todos_TwoDesktopRecords_ShowSingleLineContentAndActionsInMenus(string skinId)
    {
        RunWithStore(store =>
        {
            var pending = new TodoItem { Title = "出重构方案", DueDate = new DateOnly(2036, 10, 14) };
            var completed = new TodoItem { Title = "接入04b雷达", DueDate = new DateOnly(2036, 10, 8), IsCompleted = true };
            store.SaveTodo(pending);
            store.SaveTodo(completed);
            int editorExpansionCount = 0;
            SystemSkin.Apply(Application.Current, skinId);
            var window = new CompactFeatureWindow(store, "todos", () => editorExpansionCount++);
            try
            {
                Assert.InRange(window.Height, 80, 140);
                AssertSummary(window, 2, "待办");
                Assert.Equal(2, RecordTitles(window, "todos").Count);
                Assert.Equal(2, Descendants(window).OfType<CheckBox>().Count());
                Assert.DoesNotContain(Descendants(window).OfType<TextBlock>(), text => text.Text is "2 条待办" or "未开始" or "已完成" or "无到期日");
                Assert.DoesNotContain(Descendants(window).OfType<Button>(), button =>
                    AutomationProperties.GetName(button).StartsWith("待办状态：", StringComparison.Ordinal)
                    || Equals(button.Content, "展开")
                    || AutomationProperties.GetName(button).StartsWith("搜索功能与操作", StringComparison.Ordinal)
                    || AutomationProperties.GetName(button) is "关闭卡片" or "固定在最前");
                ContextMenu more = Assert.IsType<ContextMenu>(FindNamedButton(window, "更多操作").ContextMenu);
                Assert.Contains(more.Items.OfType<MenuItem>(), item => Equals(item.Header, "搜索功能与操作"));
                Assert.Contains(more.Items.OfType<MenuItem>(), item => Equals(item.Header, "关闭卡片"));
                Assert.Contains(more.Items.OfType<MenuItem>(), item => Equals(item.Header, "固定在最前") && item.IsCheckable);
                FindFullPageMenu(window, "待办").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                FindRecordButton(window, "todos", pending.Title).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(2, editorExpansionCount);
                AssertSelectedStatus(window, completed.Title, TodoStatus.Completed);
                RenderPreview(window, $"todos-{skinId}-desktop-two-records.png", shouldScroll: false);

                SelectStatus(window, pending.Title, TodoStatus.InProgress);
                DrainPendingRefresh();
                Assert.Equal(TodoStatus.InProgress, store.LoadTodos().Single(todo => todo.Id == pending.Id).Status);
                AssertSelectedStatus(window, pending.Title, TodoStatus.InProgress);
                Assert.Equal(2, RecordTitles(window, "todos").Count);

                store.SaveTodo(pending with { DueDate = null });
                DrainPendingRefresh();
                Assert.DoesNotContain(Descendants(window).OfType<TextBlock>(), text => text.Text is "10.14" or "无到期日");
                Assert.False(window.IsVisible);
                Assert.False(window.ShowInTaskbar);
            }
            finally
            {
                window.Close();
                SystemSkin.Apply(Application.Current, "light");
            }
        });
    }

    private static void AssertGroupTree(DependencyObject parent, string feature)
    {
        Assert.Empty(Descendants(parent).OfType<ComboBox>());
        if (feature == "reminders") Assert.Empty(Descendants(parent).OfType<TreeView>());
        else
        {
            TreeView tree = Assert.Single(Descendants(parent).OfType<TreeView>());
            Assert.Equal(feature == "notes" ? "备忘分组树" : "待办分组树", AutomationProperties.GetName(tree));
        }
    }

    private static void SaveGroupRecord(DataStore store, string feature, string title, string? groupId)
    {
        if (feature == "notes") store.SaveNote(new Note { Title = title, Body = "保留正文", IsPinned = true, GroupId = groupId });
        else store.SaveTodo(new TodoItem { Title = title, Details = "保留说明", IsInProgress = true, Priority = 2, GroupId = groupId });
    }

    private static void SavePreviewRecord(DataStore store, string feature, string title)
    {
        if (feature == "reminders") store.SaveReminder(new Reminder { Title = title, DueUtc = DateTimeOffset.UtcNow.AddDays(1) });
        else SaveGroupRecord(store, feature, title, null);
    }

    private static string? ReadGroupId(DataStore store, string feature, string title) => feature == "notes"
        ? store.LoadNotes().Single(note => note.Title == title).GroupId
        : store.LoadTodos().Single(todo => todo.Title == title).GroupId;

    private static string FeatureTitle(string feature) => feature switch
    {
        "notes" => "备忘", "todos" => "待办", "reminders" => "提醒",
        _ => throw new ArgumentException("未识别的简洁卡片。", nameof(feature))
    };

    private static string RecordPrefix(string feature) => $"展开{FeatureTitle(feature)}：";

    private static Button FindNamedButton(DependencyObject parent, string name) =>
        Assert.Single(Descendants(parent).OfType<Button>(), button => AutomationProperties.GetName(button) == name);

    private static void AssertSummary(DependencyObject parent, int count, string title)
    {
        TextBlock summary = Assert.Single(Descendants(parent).OfType<TextBlock>(), text => AutomationProperties.GetName(text) == "卡片摘要");
        Assert.Equal(count.ToString(System.Globalization.CultureInfo.InvariantCulture), summary.Text);
        Assert.Equal($"{count} 条{title}", summary.ToolTip);
    }

    private static MenuItem FindFullPageMenu(DependencyObject parent, string title)
    {
        ContextMenu menu = Assert.IsType<ContextMenu>(FindNamedButton(parent, "更多操作").ContextMenu);
        return Assert.Single(menu.Items.OfType<MenuItem>(), item =>
            Equals(item.Header, "打开完整页面") && AutomationProperties.GetName(item) == $"展开{title}完整页面");
    }

    private static IReadOnlyList<string> RecordTitles(DependencyObject parent, string feature) => Descendants(parent).OfType<Button>()
        .Select(AutomationProperties.GetName).Where(name => name.StartsWith(RecordPrefix(feature), StringComparison.Ordinal))
        .Select(name => name[RecordPrefix(feature).Length..]).ToArray();

    private static Button FindRecordButton(DependencyObject parent, string feature, string title) =>
        Assert.Single(Descendants(parent).OfType<Button>(), button => AutomationProperties.GetName(button) == RecordPrefix(feature) + title);

    private static void MoveFromRow(DependencyObject parent, string feature, string title, string? destination)
    {
        ContextMenu context = FindRecordButton(parent, feature, title).ContextMenu;
        MenuItem move = Assert.Single(context.Items.OfType<MenuItem>(), item => Equals(item.Header, "移动到分组"));
        MenuItem choice = Assert.Single(MenuItems(move), item => item.IsCheckable && Equals(item.Tag, destination));
        choice.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
    }

    private static IEnumerable<MenuItem> MenuItems(MenuItem parent)
    {
        foreach (MenuItem item in parent.Items.OfType<MenuItem>())
        {
            yield return item;
            foreach (MenuItem descendant in MenuItems(item)) yield return descendant;
        }
    }

    private static MenuItem FindStatusMenu(DependencyObject parent, string title)
    {
        ContextMenu menu = Assert.IsType<ContextMenu>(FindRecordButton(parent, "todos", title).ContextMenu);
        return Assert.Single(menu.Items.OfType<MenuItem>(), item => Equals(item.Header, "待办状态"));
    }

    private static void AssertSelectedStatus(DependencyObject parent, string title, TodoStatus status)
    {
        MenuItem selected = Assert.Single(FindStatusMenu(parent, title).Items.Cast<MenuItem>(), item => item.IsChecked);
        Assert.Equal(status, selected.Tag);
        Assert.False(selected.IsEnabled);
    }

    private static void SelectStatus(DependencyObject parent, string title, TodoStatus status)
    {
        MenuItem choice = Assert.Single(FindStatusMenu(parent, title).Items.Cast<MenuItem>(), item => Equals(item.Tag, status));
        choice.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
    }
    private static void DrainPendingRefresh()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () => frame.Continue = false);
        Dispatcher.PushFrame(frame);
    }

    private void RunWithStore(Action<DataStore> action)
    {
        string directory = Directory.CreateTempSubdirectory("Tuantuan.CompactFeature.Tests-").FullName;
        try
        {
            var store = new DataStore(directory);
            store.Initialize();
            host.Run(() => action(store));
        }
        finally
        {
            string absoluteDirectory = Path.GetFullPath(directory);
            string tempRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath())) + Path.DirectorySeparatorChar;
            if (!absoluteDirectory.StartsWith(tempRoot, StringComparison.OrdinalIgnoreCase)
                || !Path.GetFileName(absoluteDirectory).StartsWith("Tuantuan.CompactFeature.Tests-", StringComparison.Ordinal))
                throw new InvalidOperationException("隔离测试目录不在临时目录内，未执行清理。");
            Directory.Delete(absoluteDirectory, true);
        }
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

    private static void RenderPreview(CompactFeatureWindow window, string filename, bool shouldScroll, bool isCollapsed = false)
    {
        FrameworkElement content = Assert.IsAssignableFrom<FrameworkElement>(window.Content);
        window.Content = null;
        var frame = new Border
        {
            Width = window.Width, Height = window.Height, Child = content, Resources = window.Resources,
            Background = window.Background, UseLayoutRounding = true, SnapsToDevicePixels = true
        };
        frame.SetValue(TextElement.FontFamilyProperty, window.FontFamily);
        frame.SetValue(TextElement.FontSizeProperty, window.FontSize);
        TextOptions.SetTextFormattingMode(frame, TextFormattingMode.Display);
        var output = new StackPanel { Width = window.Width, Background = Brushes.White };
        output.Children.Add(frame);
        output.Children.Add(new TextBlock
        {
            Text = "离屏样例 · 非桌面交互证据", FontSize = 10, Padding = new Thickness(5),
            FontFamily = window.FontFamily, Foreground = Brushes.DarkSlateGray, Background = Brushes.WhiteSmoke
        });
        try
        {
            output.Measure(new Size(window.Width, double.PositiveInfinity));
            output.Arrange(new Rect(output.DesiredSize));
            output.UpdateLayout();
            ScrollViewer scroll = Assert.Single(Descendants(content).OfType<ScrollViewer>());
            Assert.Equal(isCollapsed ? Visibility.Collapsed : Visibility.Visible, scroll.Visibility);
            if (!isCollapsed)
            {
                Assert.True(scroll.ActualWidth > 0);
                Assert.True(scroll.ActualHeight > 0);
                if (shouldScroll) Assert.True(scroll.ExtentHeight > scroll.ViewportHeight);
                else Assert.True(scroll.ExtentHeight <= scroll.ViewportHeight + 1);
                Assert.True(scroll.ExtentWidth <= scroll.ViewportWidth + 1);
            }
            Assert.Equal(Visibility.Collapsed, Assert.Single(Descendants(content).OfType<Image>(), image => image.Name == "CardPetDecoration").Visibility);
            Button more = FindNamedButton(content, "更多操作");
            Rect moreBounds = more.TransformToAncestor(frame).TransformBounds(new Rect(more.RenderSize));
            Assert.True(new Rect(frame.RenderSize).Contains(moreBounds));
            ContentGroupBar? groups = Descendants(content).OfType<ContentGroupBar>().SingleOrDefault();
            if (groups is { Visibility: Visibility.Visible })
            {
                Rect groupBounds = groups.TransformToAncestor(frame).TransformBounds(new Rect(groups.RenderSize));
                Rect listBounds = scroll.TransformToAncestor(frame).TransformBounds(new Rect(scroll.RenderSize));
                Assert.True(groupBounds.Width > 0);
                Assert.True(listBounds.Left > groupBounds.Right);
                Assert.InRange(Math.Abs(groupBounds.Top - listBounds.Top), 0, 0.5);
                Assert.InRange(Math.Abs(groupBounds.Bottom - listBounds.Bottom), 0, 0.5);
                TreeView tree = Assert.Single(Descendants(groups).OfType<TreeView>());
                Assert.True(tree.ActualHeight > 0 && tree.ActualWidth > 0);
            }
            string directory = Path.Combine(FindWorkspaceRoot(), "artifacts", "compact-feature-previews");
            Directory.CreateDirectory(directory);
            var bitmap = new RenderTargetBitmap((int)window.Width, (int)Math.Ceiling(output.ActualHeight), 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(output);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using FileStream stream = File.Create(Path.Combine(directory, filename));
            encoder.Save(stream);
        }
        finally
        {
            frame.Child = null;
            window.Content = content;
        }
    }

    private static string FindWorkspaceRoot()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Tuantuan.slnx"))) return directory.FullName;
            directory = directory.Parent;
        }
        throw new DirectoryNotFoundException("未找到项目工作目录，未写入离屏预览。");
    }
}
