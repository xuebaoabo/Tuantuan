using System.Reflection;
using System.Text.Json;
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

/// <summary>验证待办到期时间的保存、草稿和日期联动；所有数据和窗口均隔离，不显示桌面窗口。</summary>
[Collection("Hidden WPF draft lifecycle")]
public sealed class TodoTimeTests(HiddenWpfHost host)
{
    #region 保存与编辑

    /// <summary>午夜、普通时分和含秒时间都保存为明确的时间，并在列表与重开编辑器中保留。</summary>
    [Theory]
    [InlineData("00:00", 0, 0, 0)]
    [InlineData("09:05", 9, 5, 0)]
    [InlineData("21:42:17", 21, 42, 17)]
    public void SaveTodo_NewTimedDeadline_RestoresTimeAfterReopeningAndDoesNotCreateReminder(string input, int hour, int minute, int second)
    {
        RunWithStore((store, windowList) =>
        {
            var reminderCallbackList = new List<string>();
            TodosWindow window = CreateWindow(store, windowList, reminderCallbackList.Add);
            Click(window, "＋ 新建");
            FindTextBox(window, "待办标题").Text = "带时间的待办";
            FindDatePicker(window).SelectedDate = new DateTime(2036, 1, 2);
            FindTimeEditor(window).Text = input;

            Click(window, "保存");

            TodoItem saved = Assert.Single(store.LoadTodos());
            Assert.Equal(new DateOnly(2036, 1, 2), saved.DueDate);
            Assert.Equal(new TimeOnly(hour, minute, second), saved.DueTime);
            Assert.Contains(Descendants(window).OfType<TextBlock>(), text =>
                text.Text.Contains("01 月 02 日", StringComparison.Ordinal) && text.Text.Contains(input, StringComparison.Ordinal));
            Assert.Empty(reminderCallbackList);
            Assert.Empty(store.LoadReminders());
            window.Close();

            var reopenedStore = new DataStore(store.DataDirectory);
            reopenedStore.Initialize();
            TodosWindow reopened = CreateWindow(reopenedStore, windowList);
            ClickNamed(reopened, "编辑待办：带时间的待办");
            Assert.Equal(new DateTime(2036, 1, 2), FindDatePicker(reopened).SelectedDate);
            Assert.True(TimePicker.TryParseTime(FindTimeEditor(reopened).Text, out TimeOnly restoredTime));
            Assert.Equal(new TimeOnly(hour, minute, second), restoredTime);
            Assert.Equal(saved.DueTime, Assert.Single(reopenedStore.LoadTodos()).DueTime);
        });
    }

    /// <summary>修改时间后可单独清空时间，日期仍然保留为全天到期信息。</summary>
    [Fact]
    public void SaveTodo_ChangeThenClearTime_PreservesDueDate()
    {
        RunWithStore((store, windowList) =>
        {
            store.SaveTodo(new TodoItem { Title = "修改时间", DueDate = new DateOnly(2036, 2, 3), DueTime = new TimeOnly(9, 10) });
            TodosWindow window = CreateWindow(store, windowList);
            ClickNamed(window, "编辑待办：修改时间");
            FindTimeEditor(window).Text = "16:25";
            Click(window, "保存");
            Assert.Equal(new TimeOnly(16, 25), Assert.Single(store.LoadTodos()).DueTime);

            ClickNamed(window, "编辑待办：修改时间");
            FindTimeEditor(window).Text = "";
            Click(window, "保存");

            TodoItem saved = Assert.Single(store.LoadTodos());
            Assert.Equal(new DateOnly(2036, 2, 3), saved.DueDate);
            Assert.Null(saved.DueTime);
            ClickNamed(window, "编辑待办：修改时间");
            Assert.Empty(FindTimeEditor(window).Text);
            Assert.True(FindTimeEditor(window).IsEnabled);
            Assert.Empty(store.LoadReminders());
        });
    }

    /// <summary>没有日期时不能输入时间，清除日期会一起清除此前输入的时间。</summary>
    [Fact]
    public void ClearDueDate_ExistingTime_ClearsAndDisablesTimeEditor()
    {
        RunWithStore((store, windowList) =>
        {
            TodosWindow window = CreateWindow(store, windowList);
            Click(window, "＋ 新建");
            FindTextBox(window, "待办标题").Text = "清除截止日期";
            TextBox time = FindTimeEditor(window);
            TimePicker timePicker = Assert.Single(Descendants(window).OfType<TimePicker>());
            DatePicker date = FindDatePicker(window);
            Button openTimeButton = Assert.Single(Descendants(timePicker).OfType<Button>(),
                button => AutomationProperties.GetName(button) == "选择待办到期时间");
            Assert.False(timePicker.IsEnabled);
            FrameworkElement content = Assert.IsAssignableFrom<FrameworkElement>(window.Content);
            window.Content = null;
            var frame = new Border
            {
                Width = window.Width, Height = window.Height, Child = content, Resources = window.Resources
            };
            try
            {
                // 离屏建立 UserControl 模板视觉父链，再检查实际子控件是否继承禁用状态。
                timePicker.ApplyTemplate();
                frame.Measure(new Size(frame.Width, frame.Height));
                frame.Arrange(new Rect(0, 0, frame.Width, frame.Height));
                frame.UpdateLayout();
                Assert.False(time.IsEnabled);
                Assert.False(openTimeButton.IsEnabled);
                date.SelectedDate = new DateTime(2036, 3, 4);
                frame.UpdateLayout();
                Assert.True(timePicker.IsEnabled);
                Assert.True(time.IsEnabled);
                Assert.True(openTimeButton.IsEnabled);
                time.Text = "00:00";

                date.SelectedDate = null;
                frame.UpdateLayout();

                Assert.Empty(time.Text);
                Assert.False(timePicker.IsEnabled);
                Assert.False(time.IsEnabled);
                Assert.False(openTimeButton.IsEnabled);
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window).Handle);
            }
            finally
            {
                frame.Child = null;
                window.Content = content;
            }
            Click(window, "保存");
            TodoItem saved = Assert.Single(store.LoadTodos());
            Assert.Null(saved.DueDate);
            Assert.Null(saved.DueTime);
            Assert.Empty(store.LoadReminders());
        });
    }

    /// <summary>旧版仅有日期的正式待办和扁平 JSON 草稿都不会凭空新增时间。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OpenLegacyDateOnlyTodo_SaveWithoutTime_PreservesDateOnlyDeadline(bool isDraft)
    {
        RunWithStore((store, windowList) =>
        {
            var original = new TodoItem { Title = "旧版日期待办", Details = "旧内容仍保留", DueDate = new DateOnly(2036, 4, 5) };
            if (isDraft) store.SetSetting("TodoEditorDrafts", new Dictionary<string, TodoItem> { [original.Id] = original });
            else store.SaveTodo(original);
            TodosWindow window = CreateWindow(store, windowList);
            if (isDraft) Click(window, "继续草稿 · 旧版日期待办");
            else ClickNamed(window, "编辑待办：旧版日期待办");
            Assert.Empty(FindTimeEditor(window).Text);
            Assert.True(FindTimeEditor(window).IsEnabled);

            Click(window, "保存");

            TodoItem saved = Assert.Single(store.LoadTodos());
            Assert.Equal(original.Id, saved.Id);
            Assert.Equal(original.Details, saved.Details);
            Assert.Equal(original.DueDate, saved.DueDate);
            Assert.Null(saved.DueTime);
            Assert.Empty(store.GetSetting("TodoEditorDrafts", new Dictionary<string, TodoItem>()));
        });
    }

    /// <summary>仅修改时间也会保存草稿；非法时间拒绝正式保存，并在关闭重开后保留原始输入。</summary>
    [Theory]
    [InlineData("09:")]
    [InlineData("25:10")]
    public void SaveTodo_TimeOnlyChangeWithInvalidInput_PreservesSavedTimeAndRestoresRawDraft(string input)
    {
        RunWithStore((store, windowList) =>
        {
            var original = new TodoItem { Title = "未完成的时间输入", DueDate = new DateOnly(2036, 5, 6), DueTime = new TimeOnly(9, 10) };
            store.SaveTodo(original);
            TodosWindow window = CreateWindow(store, windowList);
            ClickNamed(window, "编辑待办：未完成的时间输入");
            FindTimeEditor(window).Text = input;

            Click(window, "保存");

            Assert.Equal(original.DueTime, Assert.Single(store.LoadTodos()).DueTime);
            Assert.Equal(input, FindTimeEditor(window).Text);
            TextBlock status = (TextBlock)typeof(CardWindow).GetProperty("StatusText", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
            Assert.Equal(Visibility.Visible, status.Visibility);
            Assert.False(string.IsNullOrWhiteSpace(status.Text));
            window.Close();
            TodoItem compatibleDraft = Assert.Single(store.GetSetting("TodoEditorDrafts", new Dictionary<string, TodoItem>()).Values);
            Assert.Equal(original.Id, compatibleDraft.Id);
            JsonElement rawDraft = Assert.Single(store.GetSetting("TodoEditorDrafts", new Dictionary<string, JsonElement>()).Values);
            Assert.Equal(input, rawDraft.GetProperty("DueTimeText").GetString());

            TodosWindow reopened = CreateWindow(store, windowList);
            Click(reopened, "继续草稿 · 未完成的时间输入");
            Assert.Equal(input, FindTimeEditor(reopened).Text);
            Assert.Equal(new DateTime(2036, 5, 6), FindDatePicker(reopened).SelectedDate);
            Assert.Equal(original.DueTime, Assert.Single(store.LoadTodos()).DueTime);
            FindTimeEditor(reopened).Text = "10:20";
            Click(reopened, "保存");
            Assert.Equal(new TimeOnly(10, 20), Assert.Single(store.LoadTodos()).DueTime);
            Assert.Empty(store.GetSetting("TodoEditorDrafts", new Dictionary<string, TodoItem>()));
            Assert.Empty(store.LoadReminders());
        });
    }

    /// <summary>显式设置提醒时先提交待办，让回调读取完整的日期与时间；窗口本身不生成提醒。</summary>
    [Fact]
    public void SaveAndCreateReminder_TimedDeadline_CallbackReceivesCommittedTodo()
    {
        RunWithStore((store, windowList) =>
        {
            var callbackTodoList = new List<TodoItem>();
            TodosWindow window = CreateWindow(store, windowList, id => callbackTodoList.Add(Assert.Single(store.LoadTodos(), todo => todo.Id == id)));
            Click(window, "＋ 新建");
            FindTextBox(window, "待办标题").Text = "显式创建提醒";
            FindDatePicker(window).SelectedDate = new DateTime(2036, 6, 7);
            FindTimeEditor(window).Text = "23:59:17";

            Click(window, "保存并设提醒");

            TodoItem callbackTodo = Assert.Single(callbackTodoList);
            Assert.Equal(new DateOnly(2036, 6, 7), callbackTodo.DueDate);
            Assert.Equal(new TimeOnly(23, 59, 17), callbackTodo.DueTime);
            Assert.Equal(Assert.Single(store.LoadTodos()).Id, callbackTodo.Id);
            Assert.Empty(store.LoadReminders());
        });
    }

    #endregion

    #region 到期时间离屏布局

    /// <summary>浅色和深色下，正常及最小尺寸都能滚动到完整日期和时间，并保持保存按钮可见。</summary>
    [Theory]
    [InlineData("light", false)]
    [InlineData("light", true)]
    [InlineData("dark", false)]
    [InlineData("dark", true)]
    public void TodoDeadlineEditor_OffscreenLayout_KeepsDateTimeAndSaveActionsAccessible(string skinId, bool isMinimumSize)
    {
        RunWithStore((store, windowList) =>
        {
            SystemSkin.Apply(Application.Current, skinId);
            try
            {
                store.SaveTodo(new TodoItem
                {
                    Title = "离屏样例 · 安排明天的工作", Details = "整理材料后，在指定时间完成这件待办。",
                    DueDate = new DateOnly(2036, 7, 8), DueTime = new TimeOnly(15, 30, 25), Priority = 1
                });
                TodosWindow window = CreateWindow(store, windowList);
                ClickNamed(window, "编辑待办：离屏样例 · 安排明天的工作");
                string outputDirectory = Path.Combine(FindWorkspaceRoot(), "artifacts", "todo-time-previews");
                Directory.CreateDirectory(outputDirectory);
                string filename = $"editor-{skinId}{(isMinimumSize ? "-minimum" : "")}.png";
                RenderDeadlineEditor(window, Path.Combine(outputDirectory, filename), isMinimumSize);
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window).Handle);
                Assert.False(window.IsVisible);
            }
            finally { SystemSkin.Apply(Application.Current, "light"); }
        });
    }

    private static void RenderDeadlineEditor(TodosWindow window, string outputPath, bool isMinimumSize)
    {
        double width = isMinimumSize ? window.MinWidth : window.Width;
        double height = isMinimumSize ? 400 : window.Height;
        FrameworkElement content = Assert.IsAssignableFrom<FrameworkElement>(window.Content);
        window.Content = null;
        var frame = new Border
        {
            Width = width, Height = height, Background = window.Background, Child = content,
            Resources = window.Resources, CornerRadius = new CornerRadius(16), UseLayoutRounding = true
        };
        frame.SetValue(TextElement.FontFamilyProperty, window.FontFamily);
        frame.SetValue(TextElement.FontSizeProperty, window.FontSize);
        TextOptions.SetTextFormattingMode(frame, TextFormattingMode.Display);
        TextOptions.SetTextRenderingMode(frame, TextRenderingMode.ClearType);
        var output = new StackPanel { Width = width, Background = Brushes.White };
        output.Children.Add(frame);
        output.Children.Add(new TextBlock
        {
            Text = "离屏布局 · 到期时间 · 非桌面交互证据", FontFamily = window.FontFamily, FontSize = 10,
            Foreground = Brushes.DarkSlateGray, Background = Brushes.WhiteSmoke,
            Padding = new Thickness(7, 5, 7, 5), TextWrapping = TextWrapping.Wrap
        });
        try
        {
            output.Measure(new Size(width, double.PositiveInfinity));
            output.Arrange(new Rect(new Point(), output.DesiredSize));
            output.UpdateLayout();
            DatePicker date = FindDatePicker(content);
            TextBox time = FindTimeEditor(content);
            TimePicker timePicker = Assert.Single(Descendants(content).OfType<TimePicker>());
            ScrollViewer viewport = Assert.Single(Descendants(content).OfType<ScrollViewer>(),
                scroll => Descendants(scroll).Contains(time));
            Rect dateBounds = date.TransformToAncestor(viewport).TransformBounds(new Rect(date.RenderSize));
            viewport.ScrollToVerticalOffset(viewport.VerticalOffset + dateBounds.Top - 24);
            output.UpdateLayout();
            Assert.True(viewport.ExtentWidth <= viewport.ViewportWidth + 0.5, "到期日期和时间不能横向溢出。");
            AssertVisibleInViewport(date, viewport);
            AssertVisibleInViewport(timePicker, viewport);
            Assert.True(time.ActualWidth >= 65 && time.ActualHeight >= 28, "时间输入区域需要保留可用尺寸。");
            foreach (string caption in new[] { "保存", "保存并设提醒" })
            {
                Button button = FindButton(content, caption);
                Rect bounds = button.TransformToAncestor(frame).TransformBounds(new Rect(button.RenderSize));
                Assert.True(bounds.Width > 0 && bounds.Height > 0);
                Assert.True(bounds.Left >= 0 && bounds.Right <= width && bounds.Top >= 0 && bounds.Bottom <= height,
                    "到期时间编辑不能把保存操作挤出卡片。");
            }
            var bitmap = new RenderTargetBitmap((int)Math.Ceiling(output.ActualWidth), (int)Math.Ceiling(output.ActualHeight), 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(output);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using FileStream stream = File.Create(outputPath);
            encoder.Save(stream);
        }
        finally
        {
            frame.Child = null;
            window.Content = content;
        }
    }

    private static void AssertVisibleInViewport(FrameworkElement element, ScrollViewer viewport)
    {
        Rect bounds = element.TransformToAncestor(viewport).TransformBounds(new Rect(element.RenderSize));
        Assert.True(bounds.Width > 0 && bounds.Height > 0);
        Assert.True(bounds.Left >= -0.5 && bounds.Right <= viewport.ActualWidth + 0.5
            && bounds.Top >= -0.5 && bounds.Bottom <= viewport.ActualHeight + 0.5,
            $"{element.GetType().Name} 未能完整滚动到可用区域。");
    }

    #endregion

    #region 隔离测试辅助

    private void RunWithStore(Action<DataStore, List<TodosWindow>> assertion)
    {
        string directory = Directory.CreateTempSubdirectory("Tuantuan.TodoTime.Tests-").FullName;
        try
        {
            host.Run(() =>
            {
                var store = new DataStore(directory);
                store.Initialize();
                var windowList = new List<TodosWindow>();
                try { assertion(store, windowList); }
                finally
                {
                    foreach (TodosWindow window in windowList)
                    {
                        Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window).Handle);
                        window.Close();
                    }
                }
            });
        }
        finally
        {
            string tempRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath())) + Path.DirectorySeparatorChar;
            Assert.StartsWith(tempRoot, Path.GetFullPath(directory));
            Assert.StartsWith("Tuantuan.TodoTime.Tests-", Path.GetFileName(directory));
            Directory.Delete(directory, true);
        }
    }

    private static TodosWindow CreateWindow(DataStore store, List<TodosWindow> windowList, Action<string>? createReminder = null)
    {
        var window = new TodosWindow(store, createReminder ?? (_ => throw new InvalidOperationException("未授权的提醒入口不得打开窗口。")));
        windowList.Add(window);
        return window;
    }

    private static DatePicker FindDatePicker(DependencyObject parent) =>
        Assert.Single(Descendants(parent).OfType<DatePicker>(), picker => AutomationProperties.GetName(picker) == "待办到期日期");

    private static TextBox FindTimeEditor(DependencyObject parent) => FindTextBox(parent, "待办到期时间，时:分");

    private static TextBox FindTextBox(DependencyObject parent, string name) =>
        Assert.Single(Descendants(parent).OfType<TextBox>(), editor => AutomationProperties.GetName(editor) == name);

    private static Button FindButton(DependencyObject parent, string caption) =>
        Assert.Single(Descendants(parent).OfType<Button>(), button => Equals(button.Content, caption));

    private static void Click(DependencyObject parent, string caption) => FindButton(parent, caption).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static void ClickNamed(DependencyObject parent, string name) =>
        Assert.Single(Descendants(parent).OfType<Button>(), button => AutomationProperties.GetName(button) == name)
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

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
            if (File.Exists(Path.Combine(directory.FullName, "Tuantuan.slnx"))
                && File.Exists(Path.Combine(directory.FullName, "src", "Tuantuan", "Tuantuan.csproj"))) return directory.FullName;
            directory = directory.Parent;
        }
        throw new DirectoryNotFoundException("未找到项目工作目录，到期时间预览未写入其他位置。");
    }

    #endregion
}
