using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using Tuantuan.Data;
using Tuantuan.Features;
using Xunit;

namespace Tuantuan.Tests;

/// <summary>验证简洁与完整视图交替使用的数据刷新；仅激活隐藏控件的事件，不显示原生窗口。</summary>
[Collection("Hidden WPF draft lifecycle")]
public sealed class FeatureDisplayUiTests(HiddenWpfHost host)
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Activated_HiddenListChanged_RefreshesCurrentStoredItems(bool isTodo)
    {
        WithHiddenWindow(isTodo, (window, store) =>
        {
            Panel list = ReadField<Panel>(window, isTodo ? "_todoList" : "_reminderList");
            Assert.Contains(Descendants(list).OfType<TextBlock>(), text => text.Text == "原有事项");
            Assert.False(window.IsVisible);
            if (isTodo) store.SaveTodo(new TodoItem { Title = "简洁视图新建的事项" });
            else store.SaveReminder(new Reminder { Title = "简洁视图新建的事项", DueUtc = DateTimeOffset.UtcNow.AddDays(1) });
            Assert.DoesNotContain(Descendants(list).OfType<TextBlock>(), text => text.Text == "简洁视图新建的事项");

            ActivateHiddenWindow(window);

            Assert.Contains(Descendants(list).OfType<TextBlock>(), text => text.Text == "简洁视图新建的事项");
            Assert.Equal(Visibility.Visible, ReadField<Grid>(window, "_listView").Visibility);
            Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window).Handle);
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Activated_HiddenEditorChangedExternally_PreservesUnsavedDraft(bool isTodo)
    {
        WithHiddenWindow(isTodo, (window, store) =>
        {
            if (isTodo) Invoke(window, "OpenTodo", Assert.Single(store.LoadTodos()));
            else Invoke(window, "OpenReminder", Assert.Single(store.LoadReminders()));
            TextBox titleEditor = ReadField<TextBox>(window, "_titleBox");
            titleEditor.Text = "尚未保存的完整视图草稿";
            Assert.True(ReadField<bool>(window, "_isDirty"));
            if (isTodo)
            {
                TodoItem saved = Assert.Single(store.LoadTodos());
                store.SaveTodo(saved with { Title = "来自其他视图的内容", IsCompleted = true });
            }
            else
            {
                Reminder saved = Assert.Single(store.LoadReminders());
                store.SaveReminder(saved with { Title = "来自其他视图的内容" });
            }

            ActivateHiddenWindow(window);

            Assert.Equal("尚未保存的完整视图草稿", titleEditor.Text);
            Assert.True(ReadField<bool>(window, "_isDirty"));
            Assert.Equal(Visibility.Visible, ReadField<Grid>(window, "_editorView").Visibility);
            Assert.Equal(Visibility.Collapsed, ReadField<Grid>(window, "_listView").Visibility);
            Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window).Handle);
        });
    }

    private void WithHiddenWindow(bool isTodo, Action<Window, DataStore> verify)
    {
        string testRoot = Path.Combine(Path.GetTempPath(), "TuantuanFeatureDisplayUiTests");
        string directory = Path.Combine(testRoot, Guid.NewGuid().ToString("N"));
        try
        {
            host.Run(() =>
            {
                var store = new DataStore(directory);
                store.Initialize();
                Window window;
                if (isTodo)
                {
                    store.SaveTodo(new TodoItem { Title = "原有事项" });
                    window = new TodosWindow(store);
                }
                else
                {
                    store.SaveReminder(new Reminder { Title = "原有事项", DueUtc = DateTimeOffset.UtcNow.AddDays(1) });
                    window = new RemindersWindow(store);
                }
                try { verify(window, store); }
                finally { window.Close(); }
            });
        }
        finally
        {
            Assert.StartsWith(Path.GetFullPath(testRoot) + Path.DirectorySeparatorChar, Path.GetFullPath(directory));
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    private static void ActivateHiddenWindow(Window window) =>
        typeof(Window).GetMethod("OnActivated", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, [EventArgs.Empty]);

    private static T ReadField<T>(object owner, string name) =>
        (T)owner.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(owner)!;

    private static void Invoke(object owner, string name, object argument) =>
        owner.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(owner, [argument]);

    private static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
    {
        foreach (object child in LogicalTreeHelper.GetChildren(parent))
        {
            if (child is not DependencyObject dependency) continue;
            yield return dependency;
            foreach (DependencyObject descendant in Descendants(dependency)) yield return descendant;
        }
    }
}
