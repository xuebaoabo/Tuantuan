using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using Tuantuan.Data;
using Tuantuan.Features;
using Tuantuan.Pet;
using Xunit;

namespace Tuantuan.Tests;

/// <summary>专用 STA 线程创建真实控件但从不 Show，避免测试抢占用户桌面焦点。</summary>
[CollectionDefinition("Hidden WPF draft lifecycle", DisableParallelization = true)]
public sealed class HiddenWpfCollection : ICollectionFixture<HiddenWpfHost>;

/// <summary>WPF Application 在专用线程内运行，测试完成后停止自己拥有的 Dispatcher。</summary>
public sealed class HiddenWpfHost : IDisposable
{
    private readonly Thread _thread;
    private readonly Dispatcher _dispatcher;

    public HiddenWpfHost()
    {
        TaskCompletionSource<Dispatcher> initialized = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _thread = new Thread(() =>
        {
            try
            {
                _ = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                initialized.SetResult(Dispatcher.CurrentDispatcher);
                Dispatcher.Run();
            }
            catch (Exception exception)
            {
                initialized.TrySetException(exception);
            }
        }) { IsBackground = true, Name = "Tuantuan isolated WPF tests" };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
        // 测试夹具的同步创建边界；不阻塞应用的实际 UI 线程。
        _dispatcher = initialized.Task.WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult();
    }

    /// <summary>在唯一的测试 STA 上执行同步控件操作，异常返回 xUnit。</summary>
    public void Run(Action action) => _dispatcher.Invoke(action);

    public void Dispose()
    {
        _dispatcher.Invoke(() =>
        {
            Application.Current.Shutdown();
            Dispatcher.CurrentDispatcher.BeginInvokeShutdown(DispatcherPriority.ApplicationIdle);
        });
        Assert.True(_thread.Join(TimeSpan.FromSeconds(10)), "测试 Dispatcher 未能停止。");
    }
}

/// <summary>验证真实卡片关闭、恢复和保存流程；数据位于随机临时目录。</summary>
[Collection("Hidden WPF draft lifecycle")]
public sealed class DraftLifecycleTests(HiddenWpfHost host)
{
    [Fact]
    public void TryCloseFeatureWindows_PendingTodoDraft_SavesBeforeAllowingUpdate()
    {
        RunWithIsolatedStore(store =>
        {
            var editor = new TodosWindow(store);
            ClickButton(editor, "＋ 新建");
            SetText(editor, "待办标题", "升级前尚未正式保存的草稿");

            Assert.True(App.TryCloseFeatureWindows([editor]));

            Assert.Empty(store.LoadTodos());
            TodoItem draft = Assert.Single(store.GetSetting("TodoEditorDrafts", new Dictionary<string, TodoItem>()).Values);
            Assert.Equal("升级前尚未正式保存的草稿", draft.Title);
        });
    }

    [Fact]
    public void TryCloseFeatureWindows_DraftCannotBeSaved_RejectsUpdateAndAllowsRetry()
    {
        RunWithIsolatedStore(store =>
        {
            var editor = new TodosWindow(store);
            ClickButton(editor, "＋ 新建");
            SetText(editor, "待办标题", "保存失败时不能丢失的草稿");
            var followingWindow = new Window();
            bool hasClosedFollowingWindow = false;
            followingWindow.Closed += (_, _) => hasClosedFollowingWindow = true;
            File.SetAttributes(store.DatabasePath, FileAttributes.ReadOnly);
            try
            {
                Assert.False(App.TryCloseFeatureWindows([editor, followingWindow]));
                Assert.False(hasClosedFollowingWindow);
                Assert.Empty(store.GetSetting("TodoEditorDrafts", new Dictionary<string, TodoItem>()));
            }
            finally { File.SetAttributes(store.DatabasePath, FileAttributes.Normal); }

            Assert.True(App.TryCloseFeatureWindows([editor, followingWindow]));
            Assert.True(hasClosedFollowingWindow);
            Assert.Equal("保存失败时不能丢失的草稿", Assert.Single(store.GetSetting("TodoEditorDrafts", new Dictionary<string, TodoItem>()).Values).Title);
        });
    }

    [Fact]
    public void CardWindow_NoOperation_HidesStatusButActionFailureRemainsVisible()
    {
        host.Run(() =>
        {
            var card = new CardWindow("测试", "", "#FFFFFF");
            try
            {
                var status = (TextBlock)typeof(CardWindow).GetProperty("StatusText", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(card)!;
                var body = (Grid)typeof(CardWindow).GetProperty("Body", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(card)!;
                Assert.Equal(Visibility.Collapsed, status.Visibility);
                double emptyBottomMargin = body.Margin.Bottom;
                Action failedOperation = () => throw new IOException("隔离错误样例");
                typeof(CardWindow).GetMethod("RunAction", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(card, [failedOperation, "保存失败"]);
                Assert.Equal(Visibility.Visible, status.Visibility);
                Assert.Contains("保存失败", status.Text);
                Assert.Contains("隔离错误样例", status.Text);
                Assert.True(body.Margin.Bottom > emptyBottomMargin);
                typeof(CardWindow).GetMethod("SetStatus", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(card, ["", false]);
                Assert.Equal(Visibility.Collapsed, status.Visibility);
                Assert.Equal(emptyBottomMargin, body.Margin.Bottom);
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(card).Handle);
            }
            finally { card.Close(); }
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RadialMenuWindow_CloseDuringDeactivation_ClosesOnceWithoutReentry(bool isExternalClose)
    {
        host.Run(() =>
        {
            Window anchor = new() { Width = 140, Height = 140 };
            RadialMenuWindow radial = new(anchor, _ => throw new InvalidOperationException("关闭轮盘不得打开功能。"));
            int closedCount = 0;
            radial.Closed += (_, _) => closedCount++;
            System.ComponentModel.CancelEventHandler duringClosing = (_, _) => RaiseDeactivated(radial);
            radial.Closing += duringClosing;
            try
            {
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(radial).Handle);
                Exception? exception = Record.Exception(() =>
                {
                    if (isExternalClose) radial.Close();
                    else radial.CloseMenu();
                });
                Assert.Null(exception);
                Assert.True(radial.IsClosingOrClosed);
                RaiseDeactivated(radial);
                radial.CloseMenu();
                radial.CloseMenu();
                Assert.Equal(1, closedCount);
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(radial).Handle);
            }
            finally
            {
                radial.Closing -= duringClosing;
                radial.CloseMenu();
                anchor.Close();
            }
        });
    }

    [Fact]
    public void RadialMenuWindow_CloseCancelled_CanCloseAgainWithoutReentry()
    {
        host.Run(() =>
        {
            Window anchor = new() { Width = 140, Height = 140 };
            RadialMenuWindow radial = new(anchor, _ => throw new InvalidOperationException("关闭轮盘不得打开功能。"));
            bool shouldCancel = true;
            int closedCount = 0;
            radial.Closed += (_, _) => closedCount++;
            System.ComponentModel.CancelEventHandler duringClosing = (_, e) =>
            {
                e.Cancel = shouldCancel;
                RaiseDeactivated(radial);
            };
            radial.Closing += duringClosing;
            try
            {
                radial.CloseMenu();
                Assert.False(radial.IsClosingOrClosed);
                Assert.Equal(0, closedCount);
                shouldCancel = false;
                radial.CloseMenu();
                Assert.True(radial.IsClosingOrClosed);
                Assert.Equal(1, closedCount);
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(radial).Handle);
            }
            finally
            {
                radial.Closing -= duringClosing;
                radial.CloseMenu();
                anchor.Close();
            }
        });
    }

    [Fact]
    public void RadialMenuWindow_RepeatedEntryClick_OpensFeatureOnceAfterClosing()
    {
        host.Run(() =>
        {
            Window anchor = new() { Width = 140, Height = 140 };
            List<string> openedFeatureList = [];
            int closedCount = 0;
            RadialMenuWindow radial = new(anchor, feature =>
            {
                Assert.Equal(1, closedCount);
                openedFeatureList.Add(feature);
            });
            radial.Closed += (_, _) => closedCount++;
            radial.Closing += (_, _) => RaiseDeactivated(radial);
            try
            {
                Button entry = Assert.Single(Descendants(radial).OfType<Button>(), button => AutomationProperties.GetName(button) == "备忘");
                entry.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                entry.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal("notes", Assert.Single(openedFeatureList));
                Assert.True(radial.IsClosingOrClosed);
                Assert.Equal(1, closedCount);
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(radial).Handle);
            }
            finally
            {
                radial.CloseMenu();
                anchor.Close();
            }
        });
    }

    [Fact]
    public void NotesWindow_DeleteUntouchedNewNote_DiscardsDraftAndPreservesPreviousUndo()
    {
        RunWithIsolatedStore(store =>
        {
            Note previousNote = new() { Title = "保留撤销的备忘", Body = "原正文" };
            store.SaveNote(previousNote);
            NotesWindow editor = new(store);
            ClickNamedButton(editor, "编辑备忘：保留撤销的备忘");
            ClickButton(editor, "删除");
            Assert.True(Assert.Single(store.LoadNotes(includeDeleted: true)).IsDeleted);

            int changes = 0;
            store.Changed += () => changes++;
            ClickButton(editor, "＋ 新建");
            Button deleteButton = Assert.Single(Descendants(editor).OfType<Button>(), button => Equals(button.Content, "删除"));
            Assert.Equal(Visibility.Collapsed, ((FrameworkElement)deleteButton.Parent).Visibility);
            // 新建页不提供删除入口，仍验证内部防御不会误删上一次撤销目标。
            typeof(NotesWindow).GetMethod("DeleteCurrentNote", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(editor, null);

            var success = (TextBlock)typeof(CardWindow).GetField("_successText", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(editor)!;
            var toast = (Border)typeof(CardWindow).GetField("_successToast", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(editor)!;
            Assert.Equal("空白备忘已丢弃", success.Text);
            Assert.Equal(Visibility.Visible, toast.Visibility);
            Assert.Equal(0, changes);
            Assert.Single(store.LoadNotes(includeDeleted: true));
            ClickButton(editor, "撤销删除");
            Assert.Equal(previousNote.Id, Assert.Single(store.LoadNotes()).Id);
            editor.Close();
        });
    }

    [Fact]
    public void NotesWindow_SaveNewNote_KeepsSavedActionsHiddenUntilReopenedFromList()
    {
        RunWithIsolatedStore(store =>
        {
            NotesWindow editor = new(store);
            ClickButton(editor, "＋ 新建");
            Button copyButton = Assert.Single(Descendants(editor).OfType<Button>(), button => Equals(button.Content, "复制正文"));
            var savedActions = Assert.IsType<WrapPanel>(copyButton.Parent);
            Assert.Equal(Visibility.Collapsed, savedActions.Visibility);
            Assert.DoesNotContain(Descendants(editor).OfType<Button>(), button => Equals(button.Content, "置顶") || Equals(button.Content, "取消置顶"));

            SetText(editor, "备忘标题", "新建页保持简洁");
            SetText(editor, "备忘正文", "保存后的新建页面仍只有基本编辑操作。");
            ClickButton(editor, "保存");
            Note saved = Assert.Single(store.LoadNotes());
            Assert.Equal("新建页保持简洁", saved.Title);
            Assert.Equal(Visibility.Collapsed, savedActions.Visibility);

            ClickButton(editor, "返回");
            ClickNamedButton(editor, "编辑备忘：新建页保持简洁");
            Assert.Equal(Visibility.Visible, savedActions.Visibility);
            Assert.Equal(saved.Body, FindTextBox(editor, "备忘正文").Text);
            Assert.Equal(IntPtr.Zero, new WindowInteropHelper(editor).Handle);
            editor.Close();
        });
    }

    [Fact]
    public void NotesWindow_PinFromList_RefreshesStarAndPreservesStoredContent()
    {
        RunWithIsolatedStore(store =>
        {
            Note note = new() { Title = "列表置顶目标", Body = "原正文" };
            store.SaveNote(note);
            store.SaveNote(new Note { Title = "另一条备忘", Body = "保持独立" });
            NotesWindow notes = new(store);

            // 列表可能因另一处保存而持有旧快照，星标操作必须使用当前内容。
            store.SaveNote(note with { Body = "列表加载之后保存的新正文" });
            ClickNamedButton(notes, "置顶备忘：列表置顶目标");
            Note pinned = store.LoadNotes().First();
            Assert.Equal(note.Id, pinned.Id);
            Assert.True(pinned.IsPinned);
            Assert.Equal("列表加载之后保存的新正文", pinned.Body);
            Button unpinButton = Assert.Single(Descendants(notes).OfType<Button>(), button => AutomationProperties.GetName(button) == "取消置顶备忘：列表置顶目标");
            Assert.Equal("取消置顶", unpinButton.ToolTip);

            ClickNamedButton(notes, "取消置顶备忘：列表置顶目标");
            Note unpinned = Assert.Single(store.LoadNotes(), saved => saved.Id == note.Id);
            Assert.False(unpinned.IsPinned);
            Assert.Equal(pinned.Body, unpinned.Body);
            Assert.Contains(Descendants(notes).OfType<Button>(), button => AutomationProperties.GetName(button) == "置顶备忘：列表置顶目标");
            Assert.Equal(2, store.LoadNotes().Count);
            store.DeleteNote(note.Id);
            ClickNamedButton(notes, "置顶备忘：列表置顶目标");
            Assert.DoesNotContain(store.LoadNotes(), saved => saved.Id == note.Id);
            Assert.Contains(Descendants(notes).OfType<TextBlock>(), text => text.Text.StartsWith("置顶状态未能保存", StringComparison.Ordinal));
            Assert.Equal(IntPtr.Zero, new WindowInteropHelper(notes).Handle);
            notes.Close();
        });
    }

    [Fact]
    public void TodosWindow_TwoDraftsAndSaveOne_PreservesTheOtherDraftAfterReopening()
    {
        RunWithIsolatedStore(store =>
        {
            TodosWindow editor = new(store);
            ClickButton(editor, "＋ 新建");
            SetText(editor, "待办标题", "草稿甲");
            ClickButton(editor, "返回");
            ClickButton(editor, "＋ 新建");
            SetText(editor, "待办标题", "草稿乙");
            editor.Close();

            Assert.Empty(store.LoadTodos());
            Assert.Equal(2, store.GetSetting("TodoEditorDrafts", new Dictionary<string, TodoItem>()).Count);
            TodosWindow reopened = new(store);
            ClickButton(reopened, "继续草稿 · 草稿甲");
            SetText(reopened, "待办标题", "甲已正式保存");
            ClickButton(reopened, "保存");
            reopened.Close();

            Assert.Equal("甲已正式保存", Assert.Single(store.LoadTodos()).Title);
            TodoItem remainingDraft = Assert.Single(store.GetSetting("TodoEditorDrafts", new Dictionary<string, TodoItem>()).Values);
            Assert.Equal("草稿乙", remainingDraft.Title);
            TodosWindow finalReopen = new(store);
            Assert.Contains(Descendants(finalReopen).OfType<Button>(), button => Equals(button.Content, "继续草稿 · 草稿乙"));
            finalReopen.Close();
        });
    }

    [Fact]
    public void TodosWindow_SaveOldDraftOfCompletedTodo_PreservesCompletionAndCancelledReminder()
    {
        RunWithIsolatedStore(store =>
        {
            TodoItem todo = new() { Title = "完成前标题" };
            store.SaveTodo(todo);
            store.SaveReminder(new Reminder { Title = "关联提醒", TodoId = todo.Id });
            TodosWindow editor = new(store);
            ClickNamedButton(editor, "编辑待办：完成前标题");
            SetText(editor, "待办标题", "保留的文本修改");
            editor.Close();
            store.SetTodoCompleted(todo.Id, true);

            TodosWindow reopened = new(store);
            ClickButton(reopened, "继续草稿 · 保留的文本修改");
            ClickButton(reopened, "保存");
            reopened.Close();

            TodoItem saved = Assert.Single(store.LoadTodos());
            Assert.Equal("保留的文本修改", saved.Title);
            Assert.True(saved.IsCompleted);
            Assert.False(Assert.Single(store.LoadReminders()).IsEnabled);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TodosWindow_DeleteActionForDraft_RequiresAnAlreadySavedTodo(bool hasSavedTodo)
    {
        RunWithIsolatedStore(store =>
        {
            TodoItem original = new() { Title = "已保存的待办", Details = "原始说明" };
            if (hasSavedTodo) store.SaveTodo(original);
            TodosWindow editor = new(store);
            Button deleteButton = Assert.Single(Descendants(editor).OfType<Button>(), button => Equals(button.Content, "删除"));
            ClickButton(editor, "＋ 新建");
            Assert.Equal(Visibility.Collapsed, deleteButton.Visibility);
            if (hasSavedTodo)
            {
                ClickButton(editor, "返回");
                ClickNamedButton(editor, "编辑待办：已保存的待办");
            }
            Visibility expectedVisibility = hasSavedTodo ? Visibility.Visible : Visibility.Collapsed;
            Assert.Equal(expectedVisibility, deleteButton.Visibility);

            SetText(editor, "待办标题", "保留的待办草稿");
            SetText(editor, "补充说明", "尚未提交的说明");
            ClickButton(editor, "返回");
            Assert.Equal(hasSavedTodo ? 1 : 0, store.LoadTodos().Count);
            if (hasSavedTodo) Assert.Equal(original.Details, Assert.Single(store.LoadTodos()).Details);
            ClickButton(editor, "继续草稿 · 保留的待办草稿");
            Assert.Equal(expectedVisibility, deleteButton.Visibility);
            Assert.Equal("尚未提交的说明", FindTextBox(editor, "补充说明").Text);
            Assert.Equal(IntPtr.Zero, new WindowInteropHelper(editor).Handle);
            editor.Close();

            TodosWindow reopened = new(store);
            ClickButton(reopened, "继续草稿 · 保留的待办草稿");
            Button reopenedDeleteButton = Assert.Single(Descendants(reopened).OfType<Button>(), button => Equals(button.Content, "删除"));
            Assert.Equal(expectedVisibility, reopenedDeleteButton.Visibility);
            Assert.Equal("保留的待办草稿", FindTextBox(reopened, "待办标题").Text);
            Assert.Equal("尚未提交的说明", FindTextBox(reopened, "补充说明").Text);

            ClickButton(reopened, "保存");
            TodoItem saved = Assert.Single(store.LoadTodos());
            Assert.Equal("保留的待办草稿", saved.Title);
            Assert.Equal("尚未提交的说明", saved.Details);
            if (hasSavedTodo) Assert.Equal(original.Id, saved.Id);
            Assert.Empty(store.GetSetting("TodoEditorDrafts", new Dictionary<string, TodoItem>()));
            ClickNamedButton(reopened, "编辑待办：保留的待办草稿");
            Assert.Equal(Visibility.Visible, reopenedDeleteButton.Visibility);
            Assert.Equal(IntPtr.Zero, new WindowInteropHelper(reopened).Handle);
            reopened.Close();
        });
    }

    [Fact]
    public void TodosWindow_ActivateAfterLinkedReminderSaved_RefreshesHintAndPreservesDraft()
    {
        RunWithIsolatedStore(store =>
        {
            TodoItem todo = new() { Title = "关联摘要更新", Details = "已保存的说明" };
            store.SaveTodo(todo);
            TodosWindow editor = new(store);
            ClickNamedButton(editor, "编辑待办：关联摘要更新");
            SetText(editor, "补充说明", "仍在编辑、尚未提交的说明");
            Assert.Contains(Descendants(editor).OfType<TextBlock>(), text => text.Text == "尚无启用的关联提醒。");
            Assert.Equal(Visibility.Collapsed, Assert.Single(Descendants(editor).OfType<TextBlock>(),
                text => text.Text == "尚无启用的关联提醒。").Visibility);

            store.SaveReminder(new Reminder { Title = "外部新增的关联提醒", TodoId = todo.Id });
            // 激活回调不需要创建 HWND；保持测试窗口隐藏。
            MethodInfo activate = typeof(Window).GetMethod("OnActivated", BindingFlags.Instance | BindingFlags.NonPublic)!;
            activate.Invoke(editor, [EventArgs.Empty]);

            Assert.Contains(Descendants(editor).OfType<TextBlock>(), text => text.Text == "有 1 个启用的关联提醒。");
            Assert.Equal(Visibility.Visible, Assert.Single(Descendants(editor).OfType<TextBlock>(),
                text => text.Text == "有 1 个启用的关联提醒。").Visibility);
            Assert.Equal("仍在编辑、尚未提交的说明", FindTextBox(editor, "补充说明").Text);
            Assert.Equal("已保存的说明", Assert.Single(store.LoadTodos()).Details);
            editor.Close();
            Assert.Equal("仍在编辑、尚未提交的说明", Assert.Single(store.GetSetting("TodoEditorDrafts", new Dictionary<string, TodoItem>()).Values).Details);
        });
    }

    [Fact]
    public void RemindersWindow_InvalidTimeDraft_CloseAndReopenPreservesOriginalInputWithoutScheduling()
    {
        RunWithIsolatedStore(store =>
        {
            RemindersWindow editor = new(store);
            ClickButton(editor, "＋ 新建");
            SetText(editor, "提醒事项", "输入未完成的提醒");
            SetText(editor, "提醒时间，时:分", "明早九点（尚未改为时间）");
            editor.Close();
            Assert.Empty(store.LoadReminders());

            RemindersWindow reopened = new(store);
            ClickButton(reopened, "继续草稿 · 输入未完成的提醒");
            TextBox timeBox = FindTextBox(reopened, "提醒时间，时:分");
            Assert.Equal("明早九点（尚未改为时间）", timeBox.Text);
            ClickButton(reopened, "保存提醒");
            Assert.Empty(store.LoadReminders());
            Assert.Equal("明早九点（尚未改为时间）", timeBox.Text);
            reopened.Close();
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RemindersWindow_CancelActionForDraft_RequiresAnAlreadySavedPlan(bool hasSavedPlan)
    {
        RunWithIsolatedStore(store =>
        {
            Reminder original = new() { Title = "已保存的提醒计划", DueUtc = new DateTimeOffset(2036, 1, 1, 9, 0, 0, TimeSpan.Zero) };
            if (hasSavedPlan) store.SaveReminder(original);
            RemindersWindow editor = new(store);
            Button cancelButton = Assert.Single(Descendants(editor).OfType<Button>(), button => Equals(button.Content, "取消此提醒"));
            ClickButton(editor, "＋ 新建");
            Assert.Equal(Visibility.Collapsed, cancelButton.Visibility);
            if (hasSavedPlan)
            {
                ClickButton(editor, "返回");
                ClickNamedButton(editor, "编辑提醒：已保存的提醒计划");
            }
            Visibility expectedVisibility = hasSavedPlan ? Visibility.Visible : Visibility.Collapsed;
            Assert.Equal(expectedVisibility, cancelButton.Visibility);

            SetText(editor, "提醒事项", "保留的提醒草稿");
            ClickButton(editor, "返回");
            Assert.Equal(hasSavedPlan ? 1 : 0, store.LoadReminders().Count);
            if (hasSavedPlan) Assert.Equal(original.Title, Assert.Single(store.LoadReminders()).Title);
            ClickButton(editor, "继续草稿 · 保留的提醒草稿");
            Assert.Equal(expectedVisibility, cancelButton.Visibility);
            Assert.Equal("保留的提醒草稿", FindTextBox(editor, "提醒事项").Text);
            Assert.Equal(IntPtr.Zero, new WindowInteropHelper(editor).Handle);
            editor.Close();

            RemindersWindow reopened = new(store);
            ClickButton(reopened, "继续草稿 · 保留的提醒草稿");
            Button reopenedCancelButton = Assert.Single(Descendants(reopened).OfType<Button>(), button => Equals(button.Content, "取消此提醒"));
            Assert.Equal(expectedVisibility, reopenedCancelButton.Visibility);
            Assert.Equal("保留的提醒草稿", FindTextBox(reopened, "提醒事项").Text);

            ClickButton(reopened, "保存提醒");
            Reminder saved = Assert.Single(store.LoadReminders());
            Assert.Equal("保留的提醒草稿", saved.Title);
            if (hasSavedPlan) Assert.Equal(original.Id, saved.Id);
            Assert.DoesNotContain(Descendants(reopened).OfType<Button>(), button => Equals(button.Content, "继续草稿 · 保留的提醒草稿"));
            ClickNamedButton(reopened, "编辑提醒：保留的提醒草稿");
            Assert.Equal(Visibility.Visible, reopenedCancelButton.Visibility);
            Assert.Empty(store.LoadPendingOccurrences());
            Assert.Equal(IntPtr.Zero, new WindowInteropHelper(reopened).Handle);
            reopened.Close();
        });
    }

    private void RunWithIsolatedStore(Action<DataStore> testBody)
    {
        string directory = Path.Combine(Path.GetTempPath(), "TuantuanWpfTests", Guid.NewGuid().ToString("N"));
        try
        {
            host.Run(() =>
            {
                DataStore store = new(directory);
                store.Initialize();
                try { testBody(store); }
                finally
                {
                    foreach (Window window in Application.Current.Windows.Cast<Window>().ToArray()) window.Close();
                }
            });
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    private static void SetText(Window window, string name, string text) => FindTextBox(window, name).Text = text;

    private static void RaiseDeactivated(Window window) =>
        typeof(Window).GetMethod("OnDeactivated", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, [EventArgs.Empty]);

    private static TextBox FindTextBox(Window window, string name) =>
        Assert.Single(Descendants(window).OfType<TextBox>(), control => AutomationProperties.GetName(control) == name);

    private static void ClickButton(Window window, string caption)
    {
        Button button = Assert.Single(Descendants(window).OfType<Button>(), control => Equals(control.Content, caption));
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    private static void ClickNamedButton(Window window, string name)
    {
        Button button = Assert.Single(Descendants(window).OfType<Button>(), control => AutomationProperties.GetName(control) == name);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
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
}
