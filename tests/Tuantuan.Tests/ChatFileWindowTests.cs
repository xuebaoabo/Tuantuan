using System.Reflection;
using System.Windows.Controls;
using System.Windows.Interop;
using Tuantuan.AI;
using Tuantuan.Data;
using Tuantuan.Desktop;
using Tuantuan.Features;
using Tuantuan.Files;
using Xunit;

namespace Tuantuan.Tests;

[Collection("Hidden WPF draft lifecycle")]
public sealed class ChatFileWindowTests(HiddenWpfHost host)
{
    [Theory]
    [InlineData("确认", false)]
    [InlineData("取消", false)]
    [InlineData("确认", true)]
    [InlineData("取消", true)]
    public async Task SendAsync_OrdinaryConversationConfirmation_RemainsModelConversation(string message, bool hasPriorConversation)
    {
        using var context = new Context();
        context.Store.SetSetting(AiSettingsWindow.SettingsKey, AiClientTests.LocalSettings);
        int modelRequests = 0;
        using var client = new AiClient(new AiClientTests.StubHandler((_, _) =>
        {
            modelRequests++;
            return Task.FromResult(AiClientTests.EventResponse(AiClientTests.SuccessfulStream));
        }));
        ChatWindow? window = null;
        host.Run(() => window = new ChatWindow(context.Store, client, () => { },
            fileCommands: new ChatFileCommands(context.Service, _ => { }, () => { })));
        try
        {
            if (hasPriorConversation) await SendAsync(window!, "你好");
            await SendAsync(window!, message);

            host.Run(() =>
            {
                ChatTurn turn = Field<ChatState>(window!, "_state").TurnList.Last();
                Assert.Equal(message, turn.UserText);
                Assert.True(turn.IsComplete);
                Assert.False(turn.IsLocalFileCommand);
                Assert.Null(turn.FileReply);
                Assert.Equal("你好\nworld", turn.AssistantText);
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window!).Handle);
            });
            Assert.Equal(hasPriorConversation ? 2 : 1, modelRequests);
            Assert.Empty(context.Service.Catalog.LoadOperations());
        }
        finally { host.Run(() => window?.Close()); }
    }

    [Fact]
    public async Task SendAsync_FilePreviewAndConfirm_UsesLocalServiceWithoutModelOrExtraWindows()
    {
        using var context = new Context();
        ManagedFile file = context.Service.Catalog.RegisterFile(context.FilePath);
        int modelRequests = 0;
        using var client = new AiClient(new AiClientTests.StubHandler((_, _) =>
        {
            modelRequests++;
            throw new InvalidOperationException("本地命令不应请求模型");
        }));
        ChatWindow? window = null;
        host.Run(() => window = new ChatWindow(context.Store, client, () => { },
            fileCommands: new ChatFileCommands(context.Service, _ => { }, () => { })));
        try
        {
            await SendAsync(window!, "查找文件 合同");
            host.Run(() =>
            {
                ChatTurn found = Assert.Single(Field<ChatState>(window!, "_state").TurnList);
                Assert.True(found.IsLocalFileCommand);
                Assert.Equal(file.Id, Assert.Single(found.FileReply!.Files).FileId);
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window!).Handle);
            });
            await SendAsync(window!, "重命名文件 合同.txt 为 新合同.txt");
            Assert.True(File.Exists(context.FilePath));
            await SendAsync(window!, "确认执行");
            host.Run(() =>
            {
                Assert.Equal("新合同.txt", context.Service.Catalog.FindFile(file.Id)!.Name);
                Assert.Contains("已完成 1", Field<ChatState>(window!, "_state").TurnList.Last().AssistantText);
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window!).Handle);
            });
            Assert.Equal(0, modelRequests);
            Assert.Single(context.Service.Catalog.LoadOperations());
        }
        finally { host.Run(() => window?.Close()); }
    }

    [Fact]
    public async Task ReopenedChat_PendingPreview_IsVisibleButCannotExecute()
    {
        using var context = new Context();
        context.Service.Catalog.RegisterFile(context.FilePath);
        using var client = new AiClient(new AiClientTests.StubHandler((_, _) => throw new InvalidOperationException("不应请求模型")));
        ChatWindow? window = null;
        host.Run(() => window = new ChatWindow(context.Store, client, () => { }, fileCommands: new ChatFileCommands(context.Service, _ => { }, () => { })));
        try
        {
            await SendAsync(window!, "删除文件 合同.txt");
            host.Run(() =>
            {
                Assert.NotEmpty(Field<ChatState>(window!, "_state").TurnList.Last().FileReply!.PendingId);
                window!.Close();
                window = new ChatWindow(context.Store, client, () => { }, fileCommands: new ChatFileCommands(context.Service, _ => { }, () => { }));
            });
            await SendAsync(window!, "确认执行");
            host.Run(() => Assert.Contains("没有有效", Field<ChatState>(window!, "_state").TurnList.Last().AssistantText));
            Assert.True(File.Exists(context.FilePath));
            Assert.Empty(context.Service.Catalog.LoadOperations());
        }
        finally { host.Run(() => window?.Close()); }
    }

    private Task SendAsync(ChatWindow window, string text)
    {
        Task? sending = null;
        host.Run(() => { Field<TextBox>(window, "_input").Text = text; sending = window.SendAsync(false); });
        return sending!;
    }

    private static T Field<T>(object target, string name) => (T)target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(target)!;

    private sealed class Context : IDisposable
    {
        private readonly string _directory = Path.Combine(Path.GetTempPath(), "TuantuanChatFileWindowTests", Guid.NewGuid().ToString("N"));
        internal DataStore Store { get; }
        internal FileAssistantService Service { get; }
        internal string FilePath { get; }
        internal Context()
        {
            Store = new DataStore(Path.Combine(_directory, "data"));
            Store.Initialize();
            Service = new FileAssistantService(Store);
            FilePath = Path.Combine(_directory, "合同.txt");
            File.WriteAllText(FilePath, "正文不上传");
        }
        public void Dispose()
        {
            Service.Dispose();
            Assert.StartsWith(Path.GetFullPath(Path.Combine(Path.GetTempPath(), "TuantuanChatFileWindowTests")) + Path.DirectorySeparatorChar, Path.GetFullPath(_directory));
            Directory.Delete(_directory, true);
        }
    }
}
