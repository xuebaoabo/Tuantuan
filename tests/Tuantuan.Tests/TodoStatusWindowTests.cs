using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Tuantuan.Data;
using Tuantuan.Desktop;
using Tuantuan.Features;
using Xunit;

namespace Tuantuan.Tests;

/// <summary>用隔离数据库和隐藏 WPF 控件验证待办三态、筛选、草稿保护及最小尺寸布局。</summary>
[Collection("Hidden WPF draft lifecycle")]
public sealed class TodoStatusWindowTests(HiddenWpfHost host)
{
    [Fact]
    public void StatusPicker_ProgressPersistsAndFilterShowsOnlyProgress_AfterReopen()
    {
        WithStore((store, windows) =>
        {
            var target = new TodoItem { Title = "准备报告", DueDate = DateOnly.FromDateTime(DateTime.Now) };
            store.SaveTodo(target);
            store.SaveTodo(new TodoItem { Title = "尚未开始" });
            store.SaveTodo(new TodoItem { Title = "已经完成", IsCompleted = true });
            TodosWindow window = AddWindow(store, windows);
            ListBox filters = Assert.Single(Descendants(window).OfType<ListBox>());
            Assert.Equal(new[] { "今日", "全部", "已完成", "进行中" }, filters.Items.Cast<string>());
            Assert.Equal(1, filters.SelectedIndex);
            Button original = FindStatus(window, target.Title);
            Assert.Equal("未开始 ▾", original.Content);
            ContextMenu menu = Assert.IsType<ContextMenu>(original.ContextMenu);
            menu.RaiseEvent(new RoutedEventArgs(ContextMenu.OpenedEvent));
            menu.RaiseEvent(new RoutedEventArgs(ContextMenu.ClosedEvent));
            Assert.Equal(TodoStatus.NotStarted, Assert.Single(store.LoadTodos(), todo => todo.Id == target.Id).Status);
            Assert.Equal("未开始 ▾", original.Content);

            ChooseStatus(window, target.Title, TodoStatus.InProgress);

            Assert.Equal("进行中 ▾", FindStatus(window, target.Title).Content);
            filters.SelectedIndex = 3;
            Assert.Equal("待办状态：准备报告", AutomationProperties.GetName(Assert.Single(StatusButtons(window))));
            filters.SelectedIndex = 0;
            Assert.Equal("待办状态：准备报告", AutomationProperties.GetName(Assert.Single(StatusButtons(window))));
            filters.SelectedIndex = 2;
            Assert.Equal("待办状态：已经完成", AutomationProperties.GetName(Assert.Single(StatusButtons(window))));
            window.Close();
            var reopenedStore = new DataStore(store.DataDirectory);
            reopenedStore.Initialize();
            TodosWindow reopened = AddWindow(reopenedStore, windows);
            Assert.Equal("进行中 ▾", FindStatus(reopened, target.Title).Content);
            Assert.Single(Descendants(reopened).OfType<ListBox>()).SelectedIndex = 3;
            ChooseStatus(reopened, target.Title, TodoStatus.NotStarted);
            Assert.Empty(StatusButtons(reopened));
            Assert.Contains(Descendants(reopened).OfType<TextBlock>(), text => text.Text == "还没有进行中的事项。");
        });
    }

    [Fact]
    public void StatusChanges_OnlyEnteringCompleted_CelebratesAndCancelsReminder()
    {
        WithStore((store, windows) =>
        {
            var todo = new TodoItem { Title = "推进工作" };
            store.SaveTodo(todo);
            store.SaveReminder(new Reminder { Title = "关联提醒", TodoId = todo.Id, DueUtc = DateTimeOffset.UtcNow.AddDays(1) });
            int celebrations = 0;
            var window = new TodosWindow(store, _ => { }, () => celebrations++);
            windows.Add(window);
            ChooseStatus(window, todo.Title, TodoStatus.InProgress);
            Assert.Equal(0, celebrations);
            Assert.True(Assert.Single(store.LoadReminders()).IsEnabled);
            ChooseStatus(window, todo.Title, TodoStatus.Completed);
            Assert.Equal(1, celebrations);
            Assert.False(Assert.Single(store.LoadReminders()).IsEnabled);
            Assert.Equal("已完成 ▾", FindStatus(window, todo.Title).Content);
            ChooseStatus(window, todo.Title, TodoStatus.Completed);
            Assert.Equal(1, celebrations);
            ChooseStatus(window, todo.Title, TodoStatus.InProgress);
            Assert.Equal(1, celebrations);
            Assert.False(Assert.Single(store.LoadReminders()).IsEnabled);
            CheckBox completed = Assert.Single(Descendants(window).OfType<CheckBox>(),
                box => AutomationProperties.GetName(box) == "完成待办：推进工作");
            completed.IsChecked = true;
            completed.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
            Assert.Equal(2, celebrations);
            Assert.Equal(TodoStatus.Completed, Assert.Single(store.LoadTodos()).Status);
            Assert.Equal("已完成 ▾", FindStatus(window, todo.Title).Content);
        });
    }

    [Theory]
    [InlineData(TodoStatus.NotStarted)]
    [InlineData(TodoStatus.InProgress)]
    [InlineData(TodoStatus.Completed)]
    public void SaveCurrentTodo_StalePersistedDraft_PreservesLatestStatus(TodoStatus latest)
    {
        WithStore((store, windows) =>
        {
            var todo = new TodoItem { Title = "编辑前标题", IsInProgress = latest == TodoStatus.NotStarted };
            store.SaveTodo(todo);
            TodosWindow original = AddWindow(store, windows);
            FindNamedButton(original, "编辑待办：编辑前标题").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            FindEditor(original, "待办标题").Text = "保留的标题修改";
            FindEditor(original, "补充说明").Text = "草稿正文保持不变";
            original.Close();
            store.SetTodoStatus(todo.Id, latest);
            TodosWindow reopened = AddWindow(store, windows);
            FindCaptionButton(reopened, "继续草稿 · 保留的标题修改").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            FindCaptionButton(reopened, "保存").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            TodoItem saved = Assert.Single(store.LoadTodos());
            Assert.Equal("保留的标题修改", saved.Title);
            Assert.Equal("草稿正文保持不变", saved.Details);
            Assert.Equal(latest, saved.Status);
            Assert.Equal(latest == TodoStatus.InProgress, saved.IsInProgress);
            Assert.Equal(latest == TodoStatus.Completed, saved.IsCompleted);
            Assert.Equal(TodoStatusPicker.GetLabel(latest) + " ▾", FindStatus(reopened, saved.Title).Content);
        });
    }

    [Fact]
    public void StatusPicker_DeletedItemCommitFails_KeepsLabelAndReportsFailure()
    {
        WithStore((store, windows) =>
        {
            var todo = new TodoItem { Title = "随后删除的待办" };
            store.SaveTodo(todo);
            int celebrations = 0;
            var window = new TodosWindow(store, _ => { }, () => celebrations++);
            windows.Add(window);
            Button stale = FindStatus(window, todo.Title);
            store.DeleteTodo(todo.Id);
            SelectMenuStatus(stale, TodoStatus.InProgress);
            Assert.Equal("未开始 ▾", stale.Content);
            Assert.Empty(store.LoadTodos());
            Assert.Equal(0, celebrations);
            Assert.Contains(Descendants(window).OfType<TextBlock>(), text => text.Text.StartsWith("更新失败，原状态已保留。", StringComparison.Ordinal));
        });
    }

    [Theory]
    [InlineData("light")]
    [InlineData("dark")]
    public void StatusRows_AllStatesAndFilters_FitNormalAndMinimumCards(string skinId)
    {
        WithStore((store, windows) =>
        {
            SystemSkin.Apply(Application.Current, skinId);
            try
            {
                store.SaveTodo(new TodoItem { Title = "整理下周工作计划", Priority = 1, DueDate = new DateOnly(2030, 10, 9) });
                store.SaveTodo(new TodoItem
                {
                    Title = "准备项目汇报材料 · 这是一条很长的标题，用于验证状态按钮不会遮挡内容", IsInProgress = true,
                    DueDate = new DateOnly(2030, 10, 10), DueTime = new TimeOnly(9, 30, 15), Priority = 2
                });
                store.SaveTodo(new TodoItem { Title = "核对并发出会议纪要", IsCompleted = true });
                TodosWindow window = AddWindow(store, windows);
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
            Text = "离屏样例 · 待办三态 · 非桌面交互证据", FontFamily = window.FontFamily, FontSize = 10,
            Foreground = Brushes.DarkSlateGray, Background = Brushes.WhiteSmoke, Padding = new Thickness(7, 5, 7, 5)
        });
        try
        {
            output.Measure(new Size(window.Width, double.PositiveInfinity));
            output.Arrange(new Rect(output.DesiredSize));
            output.UpdateLayout();
            ListBox filters = Assert.Single(Descendants(content).OfType<ListBox>());
            for (int index = 0; index < filters.Items.Count; index++)
            {
                var item = Assert.IsType<ListBoxItem>(filters.ItemContainerGenerator.ContainerFromIndex(index));
                Rect bounds = item.TransformToAncestor(filters).TransformBounds(new Rect(item.RenderSize));
                Assert.True(new Rect(filters.RenderSize).Contains(bounds), "四个筛选标签必须完整显示。");
            }
            Button newButton = FindCaptionButton(content, "＋ 新建");
            Rect filterBounds = filters.TransformToAncestor(frame).TransformBounds(new Rect(filters.RenderSize));
            Rect newBounds = newButton.TransformToAncestor(frame).TransformBounds(new Rect(newButton.RenderSize));
            Assert.False(filterBounds.IntersectsWith(newBounds), "筛选栏不能压到新建按钮。");
            Assert.Equal(3, StatusButtons(content).Count());
            foreach (Button status in StatusButtons(content))
            {
                var row = Assert.IsType<Grid>(status.Parent);
                Button edit = Assert.Single(row.Children.OfType<Button>(), button => AutomationProperties.GetName(button).StartsWith("编辑待办：", StringComparison.Ordinal));
                Rect statusBounds = status.TransformToAncestor(row).TransformBounds(new Rect(status.RenderSize));
                Rect editBounds = edit.TransformToAncestor(row).TransformBounds(new Rect(edit.RenderSize));
                Assert.True(new Rect(row.RenderSize).Contains(statusBounds));
                Assert.True(status.ActualWidth >= 64 && status.ActualHeight >= 22);
                Assert.False(statusBounds.IntersectsWith(editBounds), "状态按钮不能遮挡编辑入口。");
            }
            ScrollViewer listScroll = Assert.Single(Descendants(content).OfType<ScrollViewer>(),
                viewer => viewer.Content is StackPanel panel && StatusButtons(panel).Any());
            Assert.True(listScroll.ExtentWidth <= listScroll.ViewportWidth + 0.5, "三态列表不能发生横向溢出。");
            var bitmap = new RenderTargetBitmap((int)Math.Ceiling(output.ActualWidth), (int)Math.Ceiling(output.ActualHeight), 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(output);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            string directory = Path.Combine(FindWorkspaceRoot(), "artifacts", "todo-status-previews");
            Directory.CreateDirectory(directory);
            using FileStream stream = File.Create(Path.Combine(directory, filename));
            encoder.Save(stream);
        }
        finally { frame.Child = null; window.Content = content; }
    }

    private void WithStore(Action<DataStore, List<TodosWindow>> verify)
    {
        string directory = Directory.CreateTempSubdirectory("Tuantuan.TodoStatus.Ui-").FullName;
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
            Assert.StartsWith("Tuantuan.TodoStatus.Ui-", Path.GetFileName(directory));
            Directory.Delete(directory, true);
        }
    }

    private static TodosWindow AddWindow(DataStore store, List<TodosWindow> windows)
    {
        var window = new TodosWindow(store, _ => throw new InvalidOperationException("离屏测试不得打开提醒窗口。"));
        windows.Add(window);
        return window;
    }

    private static IEnumerable<Button> StatusButtons(DependencyObject parent) => Descendants(parent).OfType<Button>()
        .Where(button => AutomationProperties.GetName(button).StartsWith("待办状态：", StringComparison.Ordinal));

    private static Button FindStatus(DependencyObject parent, string title) => FindNamedButton(parent, "待办状态：" + title);
    private static Button FindNamedButton(DependencyObject parent, string name) => Assert.Single(Descendants(parent).OfType<Button>(), button => AutomationProperties.GetName(button) == name);
    private static Button FindCaptionButton(DependencyObject parent, string caption) => Assert.Single(Descendants(parent).OfType<Button>(), button => Equals(button.Content, caption));
    private static TextBox FindEditor(DependencyObject parent, string name) => Assert.Single(Descendants(parent).OfType<TextBox>(), editor => AutomationProperties.GetName(editor) == name);
    private static void ChooseStatus(Window window, string title, TodoStatus status) => SelectMenuStatus(FindStatus(window, title), status);

    private static void SelectMenuStatus(Button button, TodoStatus status)
    {
        ContextMenu menu = Assert.IsType<ContextMenu>(button.ContextMenu);
        MenuItem item = Assert.Single(menu.Items.OfType<MenuItem>(), entry => Equals(entry.Tag, status));
        item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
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
