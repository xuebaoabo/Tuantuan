using System.Reflection;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using Microsoft.Data.Sqlite;
using Tuantuan.AI;
using Tuantuan.Data;
using Tuantuan.Desktop;
using Tuantuan.Features;
using Xunit;

namespace Tuantuan.Tests;

[Collection("Hidden WPF draft lifecycle")]
public sealed class AiActionChatTests(HiddenWpfHost host)
{
    #region 自动添加与历史恢复

    [Theory]
    [InlineData("create_note", "{\"title\":\"备忘\",\"body\":\"正文\"}", "notes", "备忘")]
    [InlineData("create_todo", "{\"title\":\"待办\",\"details\":\"说明\",\"priority\":1}", "todos", "待办")]
    [InlineData("create_reminder", "{\"title\":\"提醒\",\"reminder_date\":\"2036-01-02\",\"reminder_time\":\"15:00:00\"}", "reminders", "提醒")]
    public async Task ChatAction_CompleteToolCall_CreatesImmediatelyWithoutConfirmationOrNavigation(string name, string arguments, string feature, string title)
    {
        using var data = new IsolatedData();
        using var client = CreateClient(name, arguments);
        ChatWindow window = CreateWindow(data.Store, client);
        int initialWindowCount = 0;
        host.Run(() => initialWindowCount = Application.Current.Windows.Count);
        try
        {
            await SendAsync(window, "请帮我创建一条事项");
            host.Run(() =>
            {
                ChatTurn turn = Assert.Single(Field<ChatState>(window, "_state").TurnList);
                AiActionProposal created = Assert.Single(turn.ActionList);
                Assert.True(turn.IsComplete);
                Assert.Equal(AiActionStatus.Created, created.Status);
                Assert.Contains("已添加", turn.AssistantText);
                Assert.NotNull(created.RecordId);
                Assert.Equal(created.RecordId, data.Store.GetAiActionReceipt(created.Id)?.RecordId);
                Assert.Equal(1, data.Store.LoadNotes().Count + data.Store.LoadTodos().Count + data.Store.LoadReminders().Count);
                string actualTitle = feature switch
                {
                    "notes" => Assert.Single(data.Store.LoadNotes()).Title,
                    "todos" => Assert.Single(data.Store.LoadTodos()).Title,
                    _ => Assert.Single(data.Store.LoadReminders()).Title
                };
                Assert.Equal(title, actualTitle);
                AssertPassiveActionUi(window, initialWindowCount);
                Assert.False(Field<Button>(window, "_retry").IsEnabled);
                window.Close();
                window = new ChatWindow(data.Store, client, () => { });
                ChatTurn restored = Assert.Single(Field<ChatState>(window, "_state").TurnList);
                Assert.Equal(created.Id, Assert.Single(restored.ActionList).Id);
                Assert.Equal(created.RecordId, restored.ActionList[0].RecordId);
                Assert.Equal(AiActionStatus.Created, restored.ActionList[0].Status);
                AssertPassiveActionUi(window, initialWindowCount);
            });
        }
        finally { host.Run(window.Close); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ChatAction_LegacyPendingOrCancelledHistory_ReopenDoesNotCreateRecord(bool isCancelled)
    {
        using var data = new IsolatedData();
        var proposal = new AiActionProposal
        {
            Kind = AiActionKind.Note, Title = "旧会话未添加事项",
            Status = isCancelled ? AiActionStatus.Cancelled : AiActionStatus.Pending
        };
        data.Store.SetSetting("ai.chat.local", new ChatState
        {
            TurnList = [new ChatTurn { UserText = "创建备忘", AssistantText = "正在添加事项…", IsComplete = true, ActionList = [proposal] }]
        });
        using var client = new AiClient();
        ChatWindow window = CreateWindow(data.Store, client);
        try
        {
            host.Run(() =>
            {
                ChatTurn turn = Assert.Single(Field<ChatState>(window, "_state").TurnList);
                AiActionProposal restored = Assert.Single(turn.ActionList);
                Assert.Equal(proposal.Id, restored.Id);
                Assert.Equal(proposal.Status, restored.Status);
                Assert.Empty(data.Store.LoadNotes());
                Assert.Null(data.Store.GetAiActionReceipt(proposal.Id));
                Assert.DoesNotContain("正在添加", turn.AssistantText);
                Assert.Contains(isCancelled ? "没有添加" : "未添加", turn.AssistantText);
                Assert.Equal(!isCancelled, Field<Button>(window, "_retry").IsEnabled);
                AssertPassiveActionUi(window, Application.Current.Windows.Count);
            });
        }
        finally { host.Run(window.Close); }
    }

    [Fact]
    public void ChatAction_ReceiptCommittedBeforeChatSave_ReopenRecoversAndDoesNotRecreateDeletedRecord()
    {
        using var data = new IsolatedData();
        var proposal = new AiActionProposal { Kind = AiActionKind.Todo, Title = "创建时标题" };
        var turn = new ChatTurn { UserText = "创建待办", AssistantText = "正在添加事项…", IsComplete = true, ActionList = [proposal] };
        data.Store.SetSetting("ai.chat.local", new ChatState { TurnList = [turn] });
        AiActionReceipt receipt = data.Store.CreateAiAction(proposal);
        data.Store.SaveTodo(Assert.Single(data.Store.LoadTodos()) with { Title = "工具中编辑后的标题", IsCompleted = true });
        using var client = new AiClient();
        ChatWindow window = CreateWindow(data.Store, client);
        try
        {
            host.Run(() =>
            {
                ChatTurn current = Assert.Single(Field<ChatState>(window, "_state").TurnList);
                AiActionProposal recovered = Assert.Single(current.ActionList);
                Assert.Equal(AiActionStatus.Created, recovered.Status);
                Assert.Equal(receipt.RecordId, recovered.RecordId);
                Assert.Contains("工具中编辑后的标题", recovered.RecordStatus);
                Assert.Contains("已完成", recovered.RecordStatus);
                Assert.Contains("已添加", current.AssistantText);
                Assert.DoesNotContain("正在添加", current.AssistantText);
                Assert.False(Field<Button>(window, "_retry").IsEnabled);
                data.Store.DeleteTodo(receipt.RecordId);
                window.Close();
                window = new ChatWindow(data.Store, client, () => { });
                current = Assert.Single(Field<ChatState>(window, "_state").TurnList);
                Assert.Contains("已删除", current.ActionList[0].RecordStatus);
                window.CreateActions(current);
                Assert.Empty(data.Store.LoadTodos());
                Assert.Equal(receipt.RecordId, current.ActionList[0].RecordId);
                Assert.Contains("已删除", current.GetAssistantContext());
            });
        }
        finally { host.Run(window.Close); }
    }

    #endregion

    #region 写入失败与安全重试

    [Fact]
    public async Task ChatAction_PartialCreationFailure_RetryPreservesIdsWithoutNewModelRequestOrDuplicate()
    {
        using var data = new IsolatedData();
        data.ExecuteSql("CREATE TRIGGER FailTodo BEFORE INSERT ON Todos BEGIN SELECT RAISE(ABORT,'test todo failure'); END;");
        string stream = AiToolCallTests.ToolEvent(0, "note", "create_note", "{\"title\":\"先创建备忘\"}")
            + AiToolCallTests.ToolEvent(1, "todo", "create_todo", "{\"title\":\"待重试待办\"}") + AiToolCallTests.Finish("tool_calls");
        int requests = 0;
        using var client = new AiClient(new AiClientTests.StubHandler((_, _) =>
        {
            requests++;
            return Task.FromResult(AiClientTests.EventResponse(stream));
        }));
        ChatWindow window = CreateWindow(data.Store, client);
        string[] originalIdArray = [];
        string? noteId = null;
        try
        {
            await SendAsync(window, "创建一条备忘和一条待办");
            host.Run(() =>
            {
                ChatTurn turn = Assert.Single(Field<ChatState>(window, "_state").TurnList);
                Assert.True(turn.IsComplete);
                Assert.Equal(2, turn.ActionList.Count);
                originalIdArray = turn.ActionList.Select(action => action.Id).ToArray();
                Assert.Equal(AiActionStatus.Created, turn.ActionList[0].Status);
                Assert.Equal(AiActionStatus.Pending, turn.ActionList[1].Status);
                Assert.False(string.IsNullOrWhiteSpace(turn.ActionList[1].RecordStatus));
                noteId = Assert.Single(data.Store.LoadNotes()).Id;
                Assert.Empty(data.Store.LoadTodos());
                Assert.True(Field<Button>(window, "_retry").IsEnabled);
                window.Close();
                window = new ChatWindow(data.Store, client, () => { });
                Assert.Empty(data.Store.LoadTodos());
                Assert.Equal(originalIdArray, Assert.Single(Field<ChatState>(window, "_state").TurnList).ActionList.Select(action => action.Id));
                data.ExecuteSql("DROP TRIGGER FailTodo;");
            });
            await RetryAsync(window);
            host.Run(() =>
            {
                ChatTurn turn = Assert.Single(Field<ChatState>(window, "_state").TurnList);
                Assert.True(turn.IsComplete);
                Assert.Equal(originalIdArray, turn.ActionList.Select(action => action.Id));
                Assert.All(turn.ActionList, action => Assert.Equal(AiActionStatus.Created, action.Status));
                Assert.Equal(noteId, Assert.Single(data.Store.LoadNotes()).Id);
                Assert.Single(data.Store.LoadTodos());
                Assert.Equal(1, requests);
                Assert.False(Field<Button>(window, "_retry").IsEnabled);
            });
        }
        finally { host.Run(window.Close); }
    }

    [Fact]
    public async Task ChatAction_ActionCheckpointFails_DoesNotWriteRecordUntilRetrySavesStableId()
    {
        using var data = new IsolatedData();
        data.ExecuteSql("CREATE TRIGGER FailActionCheckpoint BEFORE UPDATE ON Settings WHEN NEW.Key='ai.chat.local' AND instr(NEW.Value,'\"ActionList\":[{')>0 BEGIN SELECT RAISE(ABORT,'test checkpoint failure'); END;");
        int requests = 0;
        using var client = new AiClient(new AiClientTests.StubHandler((_, _) =>
        {
            requests++;
            return Task.FromResult(AiClientTests.EventResponse(AiToolCallTests.ToolEvent(0, "note", "create_note", "{\"title\":\"必须先存标识\"}") + AiToolCallTests.Finish("tool_calls")));
        }));
        ChatWindow window = CreateWindow(data.Store, client);
        string? originalId = null;
        try
        {
            await SendAsync(window, "创建备忘");
            host.Run(() =>
            {
                ChatTurn turn = Assert.Single(Field<ChatState>(window, "_state").TurnList);
                originalId = Assert.Single(turn.ActionList).Id;
                Assert.True(turn.IsComplete);
                Assert.Equal(AiActionStatus.Pending, turn.ActionList[0].Status);
                Assert.Empty(data.Store.LoadNotes());
                Assert.Null(data.Store.GetAiActionReceipt(originalId));
                Assert.True(Field<Button>(window, "_retry").IsEnabled);
                data.ExecuteSql("DROP TRIGGER FailActionCheckpoint;");
            });
            await RetryAsync(window);
            host.Run(() =>
            {
                AiActionProposal created = Assert.Single(Assert.Single(Field<ChatState>(window, "_state").TurnList).ActionList);
                Assert.Equal(originalId, created.Id);
                Assert.Equal(AiActionStatus.Created, created.Status);
                Assert.Equal(created.RecordId, Assert.Single(data.Store.LoadNotes()).Id);
                Assert.Equal(originalId, Assert.Single(Assert.Single(data.Store.GetSetting("ai.chat.local", new ChatState()).TurnList).ActionList).Id);
                Assert.Equal(1, requests);
            });
        }
        finally
        {
            data.ExecuteSql("DROP TRIGGER IF EXISTS FailActionCheckpoint;");
            host.Run(window.Close);
        }
    }

    [Fact]
    public async Task ChatAction_ChangedSubscriberThrowsAfterCommit_UsesReceiptAsSuccessfulResult()
    {
        using var data = new IsolatedData();
        using var client = CreateClient("create_note", "{\"title\":\"已提交的备忘\"}");
        ChatWindow window = CreateWindow(data.Store, client);
        bool hasThrown = false;
        Action failedSubscriber = () =>
        {
            if (hasThrown || data.Store.LoadNotes().Count == 0) return;
            hasThrown = true;
            throw new InvalidOperationException("test subscriber failure");
        };
        data.Store.Changed += failedSubscriber;
        try
        {
            await SendAsync(window, "创建备忘");
            host.Run(() =>
            {
                Assert.True(hasThrown);
                ChatTurn turn = Assert.Single(Field<ChatState>(window, "_state").TurnList);
                AiActionProposal created = Assert.Single(turn.ActionList);
                Assert.True(turn.IsComplete);
                Assert.Equal(AiActionStatus.Created, created.Status);
                Assert.Equal(created.RecordId, data.Store.GetAiActionReceipt(created.Id)?.RecordId);
                Assert.Equal(created.RecordId, Assert.Single(data.Store.LoadNotes()).Id);
                Assert.False(Field<Button>(window, "_retry").IsEnabled);
            });
        }
        finally
        {
            data.Store.Changed -= failedSubscriber;
            host.Run(window.Close);
        }
    }

    #endregion

    #region 不完整参数与流式取消

    [Theory]
    [InlineData("{\"title\":\"缺日期和时间\"}")]
    [InlineData("{\"title\":\"缺时间\",\"reminder_date\":\"2036-01-02\"}")]
    [InlineData("{\"title\":\"缺日期\",\"reminder_time\":\"15:00:00\"}")]
    [InlineData("{\"title\":\"缺星期\",\"reminder_date\":\"2036-01-02\",\"reminder_time\":\"15:00:00\",\"repeat\":\"weekly\"}")]
    public async Task ChatAction_IncompleteReminder_DoesNotGuessMissingScheduleOrWriteRecord(string arguments)
    {
        using var data = new IsolatedData();
        using var client = CreateClient("create_reminder", arguments);
        ChatWindow window = CreateWindow(data.Store, client);
        try
        {
            await SendAsync(window, "创建提醒");
            host.Run(() =>
            {
                ChatTurn turn = Assert.Single(Field<ChatState>(window, "_state").TurnList);
                AiActionProposal pending = Assert.Single(turn.ActionList);
                Assert.True(turn.IsComplete);
                Assert.Equal(AiActionStatus.Pending, pending.Status);
                Assert.False(string.IsNullOrWhiteSpace(pending.RecordStatus));
                Assert.Null(data.Store.GetAiActionReceipt(pending.Id));
                Assert.Empty(data.Store.LoadReminders());
                Assert.DoesNotContain("已创建", turn.AssistantText);
                AssertPassiveActionUi(window, Application.Current.Windows.Count);
            });
        }
        finally { host.Run(window.Close); }
    }

    [Fact]
    public async Task ChatAction_TruncatedToolStream_DoesNotExposeOrCreateAction()
    {
        using var data = new IsolatedData();
        using var client = new AiClient(new AiClientTests.StubHandler((_, _) => Task.FromResult(AiClientTests.EventResponse(
            AiToolCallTests.ToolEvent(0, "call", "create_note", "{\"title\":\"未完成\"}")))));
        ChatWindow window = CreateWindow(data.Store, client);
        try
        {
            await SendAsync(window, "创建备忘");
            host.Run(() =>
            {
                ChatTurn turn = Assert.Single(Field<ChatState>(window, "_state").TurnList);
                Assert.False(turn.IsComplete);
                Assert.Empty(turn.ActionList);
                Assert.Empty(data.Store.LoadNotes());
            });
        }
        finally { host.Run(window.Close); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ChatAction_StopOrCloseDuringToolStream_DoesNotWriteRecord(bool shouldClose)
    {
        using var data = new IsolatedData();
        using var stream = new PrefixBlockingStream(AiToolCallTests.ToolEvent(0, "call", "create_note", "{\"title\":\"尚未完成的请求\"}"));
        using var client = new AiClient(new AiClientTests.StubHandler((_, _) => Task.FromResult(AiClientTests.EventResponse(stream))));
        ChatWindow window = CreateWindow(data.Store, client);
        try
        {
            Task sending = SendAsync(window, "创建备忘");
            await stream.HasReadPrefix.Task.WaitAsync(TimeSpan.FromSeconds(5));
            host.Run(() =>
            {
                Assert.Empty(data.Store.LoadNotes());
                if (shouldClose) window.Close();
                else Field<Button>(window, "_stop").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            });
            await sending.WaitAsync(TimeSpan.FromSeconds(5));
            host.Run(() =>
            {
                ChatTurn turn = Assert.Single(Field<ChatState>(window, "_state").TurnList);
                Assert.False(turn.IsComplete);
                Assert.Empty(turn.ActionList);
                Assert.Empty(data.Store.LoadNotes());
                ChatTurn saved = Assert.Single(data.Store.GetSetting("ai.chat.local", new ChatState()).TurnList);
                Assert.False(saved.IsComplete);
                Assert.Empty(saved.ActionList);
            });
        }
        finally { host.Run(window.Close); }
    }

    #endregion

    #region 隔离测试辅助

    private ChatWindow CreateWindow(DataStore store, AiClient client)
    {
        ChatWindow? window = null;
        host.Run(() => window = new ChatWindow(store, client, () => { }));
        return window!;
    }

    private Task SendAsync(ChatWindow window, string input)
    {
        Task? sending = null;
        host.Run(() =>
        {
            Field<TextBox>(window, "_input").Text = input;
            sending = window.SendAsync(false);
        });
        return sending!;
    }

    private Task RetryAsync(ChatWindow window)
    {
        Task? sending = null;
        host.Run(() => sending = window.SendAsync(true));
        return sending!;
    }

    private static AiClient CreateClient(string name, string arguments) => new(new AiClientTests.StubHandler((_, _) => Task.FromResult(
        AiClientTests.EventResponse(AiToolCallTests.ToolEvent(0, "call", name, arguments) + AiToolCallTests.Finish("tool_calls")))));

    private static T Field<T>(object value, string name) => (T)value.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(value)!;

    private static void AssertPassiveActionUi(ChatWindow window, int expectedWindowCount)
    {
        Assert.Equal(expectedWindowCount, Application.Current.Windows.Count);
        Assert.All(Application.Current.Windows.Cast<Window>(), current =>
        {
            Assert.False(current.IsVisible);
            Assert.Equal(IntPtr.Zero, new WindowInteropHelper(current).Handle);
        });
        Assert.DoesNotContain(Descendants(window).OfType<Button>(), button => button.Content is string label
            && (label.Contains("确认", StringComparison.Ordinal) || label.StartsWith("打开", StringComparison.Ordinal) || label == "取消候选"));
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
    {
        foreach (object child in LogicalTreeHelper.GetChildren(parent))
        {
            if (child is not DependencyObject dependency) continue;
            yield return dependency;
            foreach (DependencyObject nested in Descendants(dependency)) yield return nested;
        }
    }

    private sealed class PrefixBlockingStream(string prefix) : MemoryStream(Encoding.UTF8.GetBytes(prefix))
    {
        internal TaskCompletionSource HasReadPrefix { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (Position < Length) return await base.ReadAsync(buffer, cancellationToken);
            HasReadPrefix.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return 0;
        }
    }

    private sealed class IsolatedData : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "TuantuanActionChatTests");
        private readonly string _directory;
        internal DataStore Store { get; }

        internal IsolatedData()
        {
            _directory = Path.Combine(_root, Guid.NewGuid().ToString("N"));
            Store = new DataStore(_directory);
            Store.Initialize();
            Store.SetSetting(AiSettingsWindow.SettingsKey, AiClientTests.LocalSettings);
        }

        internal void ExecuteSql(string sql)
        {
            using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Store.DatabasePath, Pooling = false }.ToString());
            connection.Open();
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = sql;
            command.ExecuteNonQuery();
        }

        public void Dispose()
        {
            Assert.StartsWith(Path.GetFullPath(_root) + Path.DirectorySeparatorChar, Path.GetFullPath(_directory));
            Directory.Delete(_directory, true);
        }
    }

    #endregion
}
