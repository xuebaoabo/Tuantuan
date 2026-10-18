using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using TactileUI.Wpf;
using Tuantuan.Data;
using Tuantuan.Desktop;
using Tuantuan.Features;
using Xunit;

namespace Tuantuan.Tests;

/// <summary>验证组件接入原有业务边界；只使用随机隔离数据和不显示的 WPF 窗口。</summary>
[Collection("Hidden WPF draft lifecycle")]
public sealed class TactileIntegrationTests(HiddenWpfHost host)
{
    [Theory]
    [InlineData("light")]
    [InlineData("dark")]
    public void Cards_UseExplicitStyleGlass_AndInheritReducedMotion(string skinId)
    {
        WithStore(store =>
        {
            SystemSkin.Apply(Application.Current, skinId);
            Window[] windowArray = [new NotesWindow(store), new TodosWindow(store), new RemindersWindow(store)];
            try
            {
                foreach (Window window in windowArray)
                {
                    SurfaceCard surface = Assert.Single(Descendants(window).OfType<SurfaceCard>(), card => card.Name == "FeatureSurface");
                    Assert.False(window.AllowsTransparency);
                    Assert.Equal(BackdropMode.StyleGlass, surface.BackdropMode);
                    Assert.False(surface.HoverGlowEnabled);
                    Assert.Same(window.FindResource("PanelSurfaceBrush"), surface.Background);
                    Assert.Same(window.FindResource("InkBrush"), window.FindResource("Tactile.ForegroundBrush"));
                    Motion.SetIsEnabled(window, false);
                    Assert.False(Motion.GetIsEnabled(surface));
                    Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window).Handle);
                }
            }
            finally
            {
                foreach (Window window in windowArray) window.Close();
                SystemSkin.Apply(Application.Current, "light");
            }
        });
    }

    [Fact]
    public void SharedSelector_UpdatesRealTodoFilterWithoutChangingStoredStatus()
    {
        WithStore(store =>
        {
            store.SaveTodo(new TodoItem { Title = "隔离未开始" });
            store.SaveTodo(new TodoItem { Title = "隔离进行中", IsInProgress = true });
            store.SaveTodo(new TodoItem { Title = "隔离已完成", IsCompleted = true });
            var window = new TodosWindow(store);
            try
            {
                LiquidSelector selector = Assert.IsType<LiquidSelector>(Field<ListBox>(window, "_filterBox"));
                Assert.Equal(3, VisibleTodos(window).Count);
                selector.SelectedIndex = 3;
                Assert.Equal("编辑待办：隔离进行中", Assert.Single(VisibleTodos(window)));
                selector.SelectedIndex = 2;
                Assert.Equal("编辑待办：隔离已完成", Assert.Single(VisibleTodos(window)));
                selector.SelectedIndex = 1;
                Assert.Equal(3, VisibleTodos(window).Count);
                Assert.Equal(new[] { TodoStatus.NotStarted, TodoStatus.InProgress, TodoStatus.Completed },
                    store.LoadTodos().Select(todo => todo.Status).OrderBy(status => status));
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void Notes_ExpandAndReturn_ReuseEditorAndPersistOnlyRealDraft()
    {
        WithStore(store =>
        {
            var window = new NotesWindow(store);
            try
            {
                TextBox body = Field<TextBox>(window, "_bodyBox");
                ContentGroupBar groups = Field<ContentGroupBar>(window, "_groupBar");
                window.OpenNewNote();
                Field<TextBox>(window, "_titleBox").Text = "隔离接入回归";
                body.Text = "原区域真实正文，不是截图。";
                FindButton(window, "返回").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Note saved = Assert.Single(store.LoadNotes());
                Assert.Equal("原区域真实正文，不是截图。", saved.Body);
                Button summary = Assert.Single(Descendants(window).OfType<Button>(), button => AutomationProperties.GetName(button) == "编辑备忘：隔离接入回归");
                Assert.True(Assert.IsType<SurfaceCard>(summary.Content).HoverGlowEnabled);
                summary.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Same(body, Field<TextBox>(window, "_bodyBox"));
                Assert.Equal(saved.Body, body.Text);
                Assert.Same(groups.Parent, Field<Grid>(window, "_editorView").Parent);
                Assert.Equal(Visibility.Visible, groups.Visibility);
                Assert.Equal(Visibility.Visible, Field<Grid>(window, "_editorView").Visibility);
                FindButton(window, "返回").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Single(store.LoadNotes());
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void DisablingMotion_SettlesActiveNoteTransitionWithoutSavingAgain()
    {
        WithStore(store =>
        {
            var window = new NotesWindow(store);
            try
            {
                window.OpenNewNote();
                Grid editor = Field<Grid>(window, "_editorView");
                ScaleTransform scale = Field<ScaleTransform>(window, "_editorScale");
                scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(.94, 1, TimeSpan.FromSeconds(10)));
                editor.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(.5, 1, TimeSpan.FromSeconds(10)));
                Assert.True(scale.HasAnimatedProperties);
                Motion.SetIsEnabled(window, false);
                Assert.False(scale.HasAnimatedProperties);
                Assert.False(editor.HasAnimatedProperties);
                Assert.Equal(1, scale.ScaleX);
                Assert.Equal(1, editor.Opacity);
                Assert.Empty(store.LoadNotes());
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void NotificationButtons_KeepSnoozeAndAcknowledgementSeparate()
    {
        WithStore(store =>
        {
            DateTimeOffset now = DateTimeOffset.UtcNow;
            store.SaveReminder(new Reminder { Title = "隔离按键提醒", DueUtc = now.AddMinutes(-1) });
            ReminderOccurrence occurrence = Assert.Single(store.CheckDue(now));
            int acknowledgeCount = 0;
            int snoozeCount = 0;
            var window = new NotificationWindow();
            try
            {
                window.ShowOccurrences([occurrence], id => { acknowledgeCount++; store.Acknowledge(id, now); },
                    id => { snoozeCount++; store.Snooze(id, now.AddMinutes(10)); }, () => { });
                Button snooze = FindButton(window, "稍后 10 分钟");
                Assert.True(UsesStyle(snooze.Style, (Style)window.FindResource("Tactile.Button")));
                snooze.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(1, snoozeCount);
                Assert.Equal(0, acknowledgeCount);
                Assert.Null(Assert.Single(store.LoadCurrentReminderOccurrences()).AcknowledgedUtc);
                FindButton(window, "确认提醒").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(1, acknowledgeCount);
                Assert.Empty(store.LoadPendingOccurrences(now.AddMinutes(11)));
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window).Handle);
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void LocalCatalogue_DispatchesOnlyExistingHostOperations()
    {
        var dispatchList = new List<string>();
        IReadOnlyList<CommandItem> commandList = LocalCommandWindow.CreateCommandItems(dispatchList.Add);
        foreach (CommandItem command in commandList)
        {
            Assert.True(command.Command.CanExecute(command.Parameter));
            command.Command.Execute(command.Parameter);
        }
        Assert.Equal(new[] { "files", "file-search", "file-panel", "notes", "new-note", "todos", "new-todo", "reminders", "new-reminder", "pending-reminders", "settings", "app-update", "hotkey-settings", "skins" }, dispatchList);
        Assert.Equal(dispatchList.Count, dispatchList.Distinct(StringComparer.Ordinal).Count());
    }

    private static bool UsesStyle(Style? style, Style expected)
    {
        while (style is not null)
        {
            if (ReferenceEquals(style, expected)) return true;
            style = style.BasedOn;
        }
        return false;
    }

    private static IReadOnlyList<string> VisibleTodos(TodosWindow window) => Descendants(Field<StackPanel>(window, "_todoList"))
        .OfType<Button>().Select(AutomationProperties.GetName).Where(name => name.StartsWith("编辑待办：", StringComparison.Ordinal)).ToArray();

    private static Button FindButton(DependencyObject parent, string caption) =>
        Assert.Single(Descendants(parent).OfType<Button>(), button => Equals(button.Content, caption));

    private static T Field<T>(object instance, string name) =>
        (T)instance.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(instance)!;

    private static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
    {
        foreach (object child in LogicalTreeHelper.GetChildren(parent))
        {
            if (child is not DependencyObject dependency) continue;
            yield return dependency;
            foreach (DependencyObject descendant in Descendants(dependency)) yield return descendant;
        }
    }

    private void WithStore(Action<DataStore> verify)
    {
        string directory = Directory.CreateTempSubdirectory("Tuantuan.TactileIntegration.Tests-").FullName;
        try
        {
            var store = new DataStore(directory);
            store.Initialize();
            host.Run(() => verify(store));
        }
        finally
        {
            string absoluteDirectory = Path.GetFullPath(directory);
            string tempRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath())) + Path.DirectorySeparatorChar;
            Assert.StartsWith(tempRoot, absoluteDirectory, StringComparison.OrdinalIgnoreCase);
            Assert.StartsWith("Tuantuan.TactileIntegration.Tests-", Path.GetFileName(absoluteDirectory), StringComparison.Ordinal);
            Directory.Delete(absoluteDirectory, true);
        }
    }
}
