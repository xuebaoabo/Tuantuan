using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Data.Sqlite;
using Tuantuan.Data;
using Tuantuan.Desktop;
using Tuantuan.Features;
using Xunit;

namespace Tuantuan.Tests;

/// <summary>待办文件夹筛选、新建归属、移动和草稿保护；只操作隔离数据库与隐藏窗口。</summary>
[Collection("Hidden WPF draft lifecycle")]
public sealed class TodoGroupWindowTests(HiddenWpfHost host)
{
    [Fact]
    public void SelectGroup_CombinedWithExistingStatusAndDateFilters_ShowsIntersection()
    {
        WithStore((store, windows) =>
        {
            ContentGroup work = store.CreateGroup(ContentGroupKind.Todos, "工作");
            ContentGroup home = store.CreateGroup(ContentGroupKind.Todos, "生活");
            store.CreateGroup(ContentGroupKind.Notes, "仅备忘使用的分组");
            DateOnly today = DateOnly.FromDateTime(DateTime.Now);
            store.SaveTodo(new TodoItem { Title = "工作进行中", GroupId = work.Id, IsInProgress = true, DueDate = today });
            store.SaveTodo(new TodoItem { Title = "工作稍后开始", GroupId = work.Id, DueDate = today.AddDays(1) });
            store.SaveTodo(new TodoItem { Title = "工作已完成", GroupId = work.Id, IsCompleted = true, DueDate = today });
            store.SaveTodo(new TodoItem { Title = "生活进行中", GroupId = home.Id, IsInProgress = true, DueDate = today });
            store.SaveTodo(new TodoItem { Title = "未分组进行中", IsInProgress = true, DueDate = today });
            TodosWindow window = AddWindow(store, windows);
            ContentGroupBar groups = FindGroups(window);
            ListBox status = Assert.Single(Descendants(window).OfType<ListBox>());
            Assert.Equal(5, EditButtons(window).Count());
            groups.SelectGroup(work.Id);
            Assert.Equal(3, EditButtons(window).Count());
            status.SelectedIndex = 3;
            Assert.Equal("编辑待办：工作进行中", AutomationProperties.GetName(Assert.Single(EditButtons(window))));
            status.SelectedIndex = 0;
            Assert.Equal("编辑待办：工作进行中", AutomationProperties.GetName(Assert.Single(EditButtons(window))));
            status.SelectedIndex = 2;
            Assert.Equal("编辑待办：工作已完成", AutomationProperties.GetName(Assert.Single(EditButtons(window))));
            groups.SelectGroup(home.Id);
            Assert.Empty(EditButtons(window));
            status.SelectedIndex = 3;
            Assert.Equal("编辑待办：生活进行中", AutomationProperties.GetName(Assert.Single(EditButtons(window))));
            groups.SelectGroup(null);
            Assert.Equal("编辑待办：未分组进行中", AutomationProperties.GetName(Assert.Single(EditButtons(window))));
            groups.SelectGroup(null, all: true);
            Assert.Equal(3, EditButtons(window).Count());
            MenuItem move = FindMoveMenu(Assert.Single(EditButtons(window), button => AutomationProperties.GetName(button) == "编辑待办：工作进行中"));
            Assert.DoesNotContain(move.Items.OfType<MenuItem>(), item => Equals(item.Header, "仅备忘使用的分组"));
        });
    }

    [Fact]
    public void OpenNewTodo_SwitchingFoldersSavesDraftInOriginalGroup_AndAllViewCreatesUngrouped()
    {
        WithStore((store, windows) =>
        {
            ContentGroup work = store.CreateGroup(ContentGroupKind.Todos, "工作");
            ContentGroup home = store.CreateGroup(ContentGroupKind.Todos, "生活");
            TodosWindow window = AddWindow(store, windows);
            ContentGroupBar groups = FindGroups(window);
            groups.SelectGroup(work.Id);
            ClickCaption(window, "＋ 新建");
            FindEditor(window, "待办标题").Text = "在工作分组新建";
            groups.SelectGroup(home.Id);
            Assert.Empty(store.LoadTodos());
            Assert.Equal(Visibility.Collapsed, FindEditorView(window).Visibility);
            groups.SelectGroup(work.Id);
            ClickCaption(window, "继续草稿 · 在工作分组新建");
            ClickCaption(window, "保存");
            TodoItem grouped = Assert.Single(store.LoadTodos());
            Assert.Equal(work.Id, grouped.GroupId);
            Assert.Equal(TodoStatus.NotStarted, grouped.Status);
            groups.SelectGroup(null, all: true);
            ClickCaption(window, "＋ 新建");
            FindEditor(window, "待办标题").Text = "在全部视图新建";
            ClickCaption(window, "保存");
            Assert.Null(Assert.Single(store.LoadTodos(), todo => todo.Title == "在全部视图新建").GroupId);
        });
    }

    [Fact]
    public void MoveTodo_MenuAction_PreservesContentStatusAndReminderAcrossRestart()
    {
        WithStore((store, windows) =>
        {
            ContentGroup work = store.CreateGroup(ContentGroupKind.Todos, "工作");
            ContentGroup home = store.CreateGroup(ContentGroupKind.Todos, "生活");
            var todo = new TodoItem
            {
                Title = "带有提醒的进行中事项", Details = "正文不应改变", GroupId = work.Id, IsInProgress = true,
                DueDate = DateOnly.FromDateTime(DateTime.Now).AddDays(2), DueTime = new TimeOnly(10, 30), Priority = 2
            };
            store.SaveTodo(todo);
            store.SaveReminder(new Reminder { Title = "已有提醒", TodoId = todo.Id, DueUtc = DateTimeOffset.UtcNow.AddDays(1) });
            TodoItem before = Assert.Single(store.LoadTodos());
            Reminder reminder = Assert.Single(store.LoadReminders());
            TodosWindow window = AddWindow(store, windows);
            FindGroups(window).SelectGroup(work.Id);
            MoveByMenu(window, todo.Title, home.Id);
            Assert.Empty(EditButtons(window));
            Assert.Equal(before with { GroupId = home.Id }, Assert.Single(store.LoadTodos()));
            Assert.Equal(reminder, Assert.Single(store.LoadReminders()));
            window.Close();
            var reopenedStore = new DataStore(store.DataDirectory);
            reopenedStore.Initialize();
            TodosWindow reopened = AddWindow(reopenedStore, windows);
            FindGroups(reopened).SelectGroup(home.Id);
            Assert.Equal("编辑待办：带有提醒的进行中事项", AutomationProperties.GetName(Assert.Single(EditButtons(reopened))));
            MoveByMenu(reopened, todo.Title, null);
            Assert.Empty(EditButtons(reopened));
            FindGroups(reopened).SelectGroup(null);
            Assert.Single(EditButtons(reopened));
            Assert.Null(Assert.Single(reopenedStore.LoadTodos()).GroupId);
            Assert.Equal(TodoStatus.InProgress, Assert.Single(reopenedStore.LoadTodos()).Status);
            Assert.True(Assert.Single(reopenedStore.LoadReminders()).IsEnabled);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SaveOldDraft_AfterExternalMoveOrGroupDeletion_PreservesLatestGroupAndStatus(bool deleteGroup)
    {
        WithStore((store, windows) =>
        {
            ContentGroup original = store.CreateGroup(ContentGroupKind.Todos, "原分组");
            ContentGroup destination = store.CreateGroup(ContentGroupKind.Todos, "新分组");
            var todo = new TodoItem { Title = "原始标题", GroupId = original.Id };
            store.SaveTodo(todo);
            TodosWindow window = AddWindow(store, windows);
            FindEdit(window, todo.Title).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            FindEditor(window, "待办标题").Text = "草稿修改标题";
            FindEditor(window, "补充说明").Text = "仍然保留的正文";
            window.Close();
            if (deleteGroup) store.DeleteGroup(original.Id);
            else store.MoveTodoToGroup(todo.Id, destination.Id);
            store.SetTodoStatus(todo.Id, TodoStatus.InProgress);
            TodosWindow reopened = AddWindow(store, windows);
            string? expectedGroup = deleteGroup ? null : destination.Id;
            FindGroups(reopened).SelectGroup(expectedGroup);
            ClickCaption(reopened, "继续草稿 · 草稿修改标题");
            ClickCaption(reopened, "保存");
            TodoItem saved = Assert.Single(store.LoadTodos());
            Assert.Equal(expectedGroup, saved.GroupId);
            Assert.Equal(TodoStatus.InProgress, saved.Status);
            Assert.Equal("草稿修改标题", saved.Title);
            Assert.Equal("仍然保留的正文", saved.Details);
            Assert.Single(EditButtons(reopened));
        });
    }

    [Fact]
    public void SaveNewDraft_AfterItsGroupWasDeleted_FallsBackToUngrouped()
    {
        WithStore((store, windows) =>
        {
            ContentGroup group = store.CreateGroup(ContentGroupKind.Todos, "暂时分组");
            TodosWindow original = AddWindow(store, windows);
            FindGroups(original).SelectGroup(group.Id);
            ClickCaption(original, "＋ 新建");
            FindEditor(original, "待办标题").Text = "未正式保存的新事项";
            original.Close();
            Assert.Empty(store.LoadTodos());
            store.DeleteGroup(group.Id);
            TodosWindow reopened = AddWindow(store, windows);
            FindGroups(reopened).SelectGroup(null);
            ClickCaption(reopened, "继续草稿 · 未正式保存的新事项");
            ClickCaption(reopened, "保存");
            TodoItem saved = Assert.Single(store.LoadTodos());
            Assert.Null(saved.GroupId);
            Assert.Equal("未正式保存的新事项", saved.Title);
            Assert.Equal(TodoStatus.NotStarted, saved.Status);
        });
    }

    [Fact]
    public void MoveMenu_StaleDeletedDestination_LeavesTodoInOriginalGroup()
    {
        WithStore((store, windows) =>
        {
            ContentGroup original = store.CreateGroup(ContentGroupKind.Todos, "原分组");
            ContentGroup destination = store.CreateGroup(ContentGroupKind.Todos, "即将删除的分组");
            var todo = new TodoItem { Title = "保留归属", GroupId = original.Id, IsInProgress = true };
            store.SaveTodo(todo);
            TodosWindow window = AddWindow(store, windows);
            MenuItem move = FindMoveMenu(FindEdit(window, todo.Title));
            MenuItem stale = Assert.Single(move.Items.OfType<MenuItem>(), item => Equals(item.Tag, destination.Id));
            store.DeleteGroup(destination.Id);
            stale.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Assert.Equal(original.Id, Assert.Single(store.LoadTodos()).GroupId);
            Assert.Equal(TodoStatus.InProgress, Assert.Single(store.LoadTodos()).Status);
            Assert.Contains(Descendants(window).OfType<TextBlock>(), text => text.Text.StartsWith("移动待办失败，原分组已保留", StringComparison.Ordinal));
        });
    }

    [Theory]
    [InlineData("light")]
    [InlineData("dark")]
    public void GroupTree_IsLeftOfListAndStatusToolbar_FitsMinimumCardAndRenders(string skinId)
    {
        WithStore((store, windows) =>
        {
            SystemSkin.Apply(Application.Current, skinId);
            try
            {
                ContentGroup group = store.CreateGroup(ContentGroupKind.Todos, "工作");
                ContentGroup project = store.CreateGroup(ContentGroupKind.Todos, "项目资料", group.Id);
                ContentGroup release = store.CreateGroup(ContentGroupKind.Todos, "本周交付", project.Id);
                store.CreateGroup(ContentGroupKind.Todos, "生活");
                store.SaveTodo(new TodoItem { Title = "准备季度回顾材料", GroupId = project.Id, IsInProgress = true, Priority = 2 });
                store.SaveTodo(new TodoItem { Title = "确认下周会议安排", GroupId = group.Id });
                store.SaveTodo(new TodoItem { Title = "归档已经确认的需求清单", GroupId = release.Id, IsCompleted = true });
                TodosWindow window = AddWindow(store, windows);
                FindGroups(window).SelectGroup(group.Id);
                foreach (TreeViewItem item in Descendants(FindGroups(window)).OfType<TreeViewItem>()) item.IsExpanded = true;
                foreach ((double width, double height, string suffix) in new[] { (520.0, 452.0, "normal"), (460.0, 300.0, "minimum") })
                {
                    window.Width = width;
                    window.Height = height;
                    RenderAndVerify(window, $"{skinId}-{suffix}.png");
                }
            }
            finally { SystemSkin.Apply(Application.Current, "light"); }
        });
    }

    [Fact]
    public void SelectParentGroup_IncludesChildrenAndGrandchildren_ThenIntersectsStatus()
    {
        WithStore((store, windows) =>
        {
            ContentGroup parent = store.CreateGroup(ContentGroupKind.Todos, "工作");
            ContentGroup project = store.CreateGroup(ContentGroupKind.Todos, "项目", parent.Id);
            ContentGroup delivery = store.CreateGroup(ContentGroupKind.Todos, "交付", project.Id);
            ContentGroup other = store.CreateGroup(ContentGroupKind.Todos, "其他");
            store.SaveTodo(new TodoItem { Title = "父目录事项", GroupId = parent.Id });
            store.SaveTodo(new TodoItem { Title = "子目录事项", GroupId = project.Id, IsInProgress = true });
            store.SaveTodo(new TodoItem { Title = "孙目录事项", GroupId = delivery.Id, IsInProgress = true });
            store.SaveTodo(new TodoItem { Title = "其他事项", GroupId = other.Id, IsInProgress = true });
            TodosWindow window = AddWindow(store, windows);
            ContentGroupBar groups = FindGroups(window);
            groups.SelectGroup(parent.Id);
            Assert.Equal(3, EditButtons(window).Count());
            Assert.Single(Descendants(window).OfType<ListBox>()).SelectedIndex = 3;
            Assert.Equal(2, EditButtons(window).Count());
            groups.SelectGroup(project.Id);
            Assert.Equal(2, EditButtons(window).Count());
            groups.SelectGroup(delivery.Id);
            Assert.Equal("编辑待办：孙目录事项", AutomationProperties.GetName(Assert.Single(EditButtons(window))));
            groups.SelectGroup(null, all: true);
            Assert.Equal(3, EditButtons(window).Count());
        });
    }

    [Fact]
    public void SelectDifferentFolder_WhileEditing_PreservesDraftAndKeepsTreeVisible()
    {
        WithStore((store, windows) =>
        {
            ContentGroup original = store.CreateGroup(ContentGroupKind.Todos, "工作");
            ContentGroup destination = store.CreateGroup(ContentGroupKind.Todos, "生活");
            var todo = new TodoItem { Title = "正在编辑", GroupId = original.Id, IsInProgress = true };
            store.SaveTodo(todo);
            TodosWindow window = AddWindow(store, windows);
            ContentGroupBar groups = FindGroups(window);
            groups.SelectGroup(original.Id);
            FindEdit(window, todo.Title).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            FindEditor(window, "待办标题").Text = "尚未正式保存的标题";
            FindEditor(window, "补充说明").Text = "切换目录后仍需保留";
            Assert.Equal(Visibility.Visible, groups.Visibility);
            Assert.Equal(0, Grid.GetColumn(groups));
            Assert.Equal(2, Grid.GetColumn(FindEditorView(window)));

            groups.SelectGroup(destination.Id);

            Assert.Equal(Visibility.Collapsed, FindEditorView(window).Visibility);
            Assert.Equal("正在编辑", Assert.Single(store.LoadTodos()).Title);
            TodoItem draft = Assert.Single(store.GetSetting("TodoEditorDrafts", new Dictionary<string, TodoItem>()).Values);
            Assert.Equal("尚未正式保存的标题", draft.Title);
            Assert.Equal(original.Id, draft.GroupId);
            groups.SelectGroup(original.Id);
            ClickCaption(window, "继续草稿 · 尚未正式保存的标题");
            Assert.Equal("切换目录后仍需保留", FindEditor(window, "补充说明").Text);
            ClickCaption(window, "保存");
            TodoItem saved = Assert.Single(store.LoadTodos());
            Assert.Equal(original.Id, saved.GroupId);
            Assert.Equal(TodoStatus.InProgress, saved.Status);
            Assert.Equal("尚未正式保存的标题", saved.Title);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SelectDifferentFolder_DraftSaveFails_RestoresSelectionAndKeepsEditor(bool originallyAll)
    {
        WithStore((store, windows) =>
        {
            ContentGroup original = store.CreateGroup(ContentGroupKind.Todos, "原目录");
            ContentGroup destination = store.CreateGroup(ContentGroupKind.Todos, "目标目录");
            var todo = new TodoItem { Title = "原始内容", GroupId = original.Id };
            store.SaveTodo(todo);
            TodosWindow window = AddWindow(store, windows);
            ContentGroupBar groups = FindGroups(window);
            groups.SelectGroup(originallyAll ? null : original.Id, originallyAll);
            FindEdit(window, todo.Title).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            FindEditor(window, "待办标题").Text = "不能丢失的输入";
            ExecuteSql(store, "CREATE TRIGGER RejectTodoDraft BEFORE INSERT ON Settings WHEN NEW.Key='TodoEditorDrafts' BEGIN SELECT RAISE(ABORT,'isolated draft save failure'); END;");
            try
            {
                groups.SelectGroup(destination.Id);
                Assert.Equal(Visibility.Visible, FindEditorView(window).Visibility);
                Assert.Equal("不能丢失的输入", FindEditor(window, "待办标题").Text);
                Assert.Equal(originallyAll, groups.IsAllSelected);
                Assert.Equal(originallyAll ? null : original.Id, groups.NewItemGroupId);
                Assert.Equal("原始内容", Assert.Single(store.LoadTodos()).Title);
                Assert.Contains(Descendants(window).OfType<TextBlock>(), text => text.Text.StartsWith("草稿未能保存", StringComparison.Ordinal));
            }
            finally { ExecuteSql(store, "DROP TRIGGER RejectTodoDraft;"); }
        });
    }

    private static void ExecuteSql(DataStore store, string sql)
    {
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = store.DatabasePath, Pooling = false }.ToString());
        connection.Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static Grid FindEditorView(DependencyObject parent)
    {
        Grid body = Assert.IsType<Grid>(FindGroups(parent).Parent);
        return Assert.Single(body.Children.OfType<Grid>(), grid => Descendants(grid).OfType<TextBox>()
            .Any(editor => AutomationProperties.GetName(editor) == "待办标题"));
    }
    private static void RenderAndVerify(TodosWindow window, string filename)
    {
        FrameworkElement content = Assert.IsAssignableFrom<FrameworkElement>(window.Content);
        window.Content = null;
        var frame = new Border
        {
            Width = window.Width, Height = window.Height, Child = content, Background = window.Background,
            Resources = window.Resources, UseLayoutRounding = true, SnapsToDevicePixels = true
        };
        frame.SetValue(TextElement.FontFamilyProperty, window.FontFamily);
        frame.SetValue(TextElement.FontSizeProperty, window.FontSize);
        var output = new StackPanel { Width = window.Width };
        output.Children.Add(frame);
        output.Children.Add(new TextBlock
        {
            Text = "离屏样例 · 待办分组树与三态 · 非桌面交互证据", FontFamily = window.FontFamily, FontSize = 10,
            Foreground = Brushes.DarkSlateGray, Background = Brushes.WhiteSmoke, Padding = new Thickness(7, 5, 7, 5)
        });
        try
        {
            output.Measure(new Size(window.Width, double.PositiveInfinity));
            output.Arrange(new Rect(output.DesiredSize));
            output.UpdateLayout();
            ContentGroupBar groups = FindGroups(content);
            ListBox filters = Assert.Single(Descendants(content).OfType<ListBox>());
            Rect groupBounds = groups.TransformToAncestor(frame).TransformBounds(new Rect(groups.RenderSize));
            Rect filterBounds = filters.TransformToAncestor(frame).TransformBounds(new Rect(filters.RenderSize));
            Assert.True(new Rect(frame.RenderSize).Contains(groupBounds));
            Assert.True(groupBounds.Right + 7 <= filterBounds.Left, "分组树应独占列表左侧，并保留列间留白。");
            TreeView tree = Assert.Single(Descendants(groups).OfType<TreeView>());
            Assert.True(tree.ActualWidth > 0 && tree.ActualHeight > 0);
            Assert.True(Descendants(tree).OfType<TreeViewItem>().Count() >= 6, "应显示根分组和展开的多级子目录。");
            foreach (FrameworkElement control in Descendants(groups).OfType<FrameworkElement>().Where(control => control is TreeView or Button))
            {
                Rect bounds = control.TransformToAncestor(groups).TransformBounds(new Rect(control.RenderSize));
                Assert.True(new Rect(groups.RenderSize).Contains(bounds),
                    $"分组选择或管理按钮不能越界。{AutomationProperties.GetName(control)}；控件={bounds}；分组栏={groups.RenderSize}；卡片={frame.RenderSize}；DPI={VisualTreeHelper.GetDpi(control).DpiScaleX}。");
                Assert.True(control.ActualWidth > 0 && control.ActualHeight > 0);
            }
            ScrollViewer list = Assert.Single(Descendants(content).OfType<ScrollViewer>(),
                viewer => viewer.Content is StackPanel panel && EditButtons(panel).Any());
            Assert.True(list.ExtentWidth <= list.ViewportWidth + 0.5);
            Assert.True(list.ViewportHeight >= 60, "最小尺寸仍须保留可滚动的待办正文。");
            var bitmap = new RenderTargetBitmap((int)Math.Ceiling(output.ActualWidth), (int)Math.Ceiling(output.ActualHeight), 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(output);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            string directory = Path.Combine(FindWorkspaceRoot(), "artifacts", "todo-group-previews");
            Directory.CreateDirectory(directory);
            using FileStream stream = File.Create(Path.Combine(directory, filename));
            encoder.Save(stream);
        }
        finally { frame.Child = null; window.Content = content; }
    }

    private void WithStore(Action<DataStore, List<TodosWindow>> verify)
    {
        string directory = Directory.CreateTempSubdirectory("Tuantuan.TodoGroup.Ui-").FullName;
        try
        {
            host.Run(() =>
            {
                var store = new DataStore(directory);
                store.Initialize();
                var windows = new List<TodosWindow>();
                try { verify(store, windows); }
                finally
                {
                    foreach (TodosWindow window in windows)
                    {
                        Assert.False(window.IsVisible);
                        Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window).Handle);
                        window.Close();
                    }
                }
            });
        }
        finally
        {
            Assert.StartsWith(Path.GetFullPath(Path.GetTempPath()), Path.GetFullPath(directory));
            Assert.StartsWith("Tuantuan.TodoGroup.Ui-", Path.GetFileName(directory));
            Directory.Delete(directory, true);
        }
    }

    private static TodosWindow AddWindow(DataStore store, List<TodosWindow> windows)
    {
        var window = new TodosWindow(store, _ => throw new InvalidOperationException("离屏测试不得打开提醒窗口。"));
        windows.Add(window);
        return window;
    }

    private static ContentGroupBar FindGroups(DependencyObject parent) => Assert.Single(Descendants(parent).OfType<ContentGroupBar>());
    private static IEnumerable<Button> EditButtons(DependencyObject parent) => Descendants(parent).OfType<Button>()
        .Where(button => AutomationProperties.GetName(button).StartsWith("编辑待办：", StringComparison.Ordinal));
    private static Button FindEdit(DependencyObject parent, string title) => Assert.Single(EditButtons(parent), button => AutomationProperties.GetName(button) == "编辑待办：" + title);
    private static TextBox FindEditor(DependencyObject parent, string name) => Assert.Single(Descendants(parent).OfType<TextBox>(), editor => AutomationProperties.GetName(editor) == name);
    private static void ClickCaption(DependencyObject parent, string caption) => Assert.Single(Descendants(parent).OfType<Button>(), button => Equals(button.Content, caption))
        .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private static MenuItem FindMoveMenu(Button edit) => Assert.Single(Assert.IsType<ContextMenu>(edit.ContextMenu).Items.OfType<MenuItem>());

    private static void MoveByMenu(DependencyObject parent, string title, string? groupId)
    {
        MenuItem menu = FindMoveMenu(FindEdit(parent, title));
        Assert.Single(menu.Items.OfType<MenuItem>(), item => Equals(item.Tag, groupId)).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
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

    private static string FindWorkspaceRoot()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Tuantuan.slnx"))) return directory.FullName;
            directory = directory.Parent;
        }
        throw new DirectoryNotFoundException("未找到项目工作目录，离屏截图未写入其他位置。");
    }
}
