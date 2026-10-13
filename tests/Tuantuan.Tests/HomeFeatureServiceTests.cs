using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Windows.Threading;
using Tuantuan.AI;
using Tuantuan.Data;
using Tuantuan.Desktop;
using Tuantuan.Features;
using Tuantuan.Home;
using Tuantuan.HomeLink;
using Xunit;

namespace Tuantuan.Tests;

/// <summary>使用隔离数据库、真实功能窗口状态与真实管道；AI HTTP 和播放设备仅在测试中替换，避免真实额度或声音。</summary>
[Collection("Hidden WPF draft lifecycle")]
public sealed class HomeFeatureServiceTests(HiddenWpfHost host)
{
    [Fact]
    public async Task Notes_SaveConflictAndRestore_ReuseOriginalStoreWithoutLostEdits()
    {
        using var fixture = new Fixture(host);
        string id = Guid.NewGuid().ToString("N");
        HomeReply saved = await fixture.Send(new HomeRequest { Operation = "notes.save", ItemId = id, Title = "家园备忘", Text = "第一版", Flag = true });
        Assert.True(saved.Ok);
        Assert.Equal("第一版", fixture.Store.LoadNotes().Single().Body);
        Assert.True(saved.Item.Flag);
        fixture.Store.SaveNote(fixture.Store.LoadNotes().Single() with { Body = "原窗口的新内容" });
        HomeReply conflict = await fixture.Send(new HomeRequest { Operation = "notes.save", ItemId = id, Title = "过期编辑", Text = "不应覆盖", ExpectedVersion = saved.Item.Version });
        Assert.False(conflict.Ok);
        Assert.Equal("原窗口的新内容", fixture.Store.LoadNotes().Single().Body);
        HomeReply listed = await fixture.Send(new HomeRequest { Operation = "notes.list", Search = "家园" });
        HomeReply notConfirmed = await fixture.Send(new HomeRequest { Operation = "notes.delete", ItemId = id, ExpectedVersion = listed.Items.Single().Version });
        Assert.False(notConfirmed.Ok);
        Assert.True((await fixture.Send(new HomeRequest { Operation = "notes.delete", ItemId = id, ExpectedVersion = listed.Items.Single().Version, Flag = true })).Ok);
        HomeReply trash = await fixture.Send(new HomeRequest { Operation = "notes.list", IncludeDeleted = true });
        Assert.True(trash.Items.Single().Deleted);
        Assert.True((await fixture.Send(new HomeRequest { Operation = "notes.restore", ItemId = id, ExpectedVersion = trash.Items.Single().Version })).Ok);
        Assert.Single(fixture.Store.LoadNotes());
    }

    [Fact]
    public async Task Todos_Complete_CancelsTheOriginalLinkedReminder()
    {
        using var fixture = new Fixture(host);
        string id = Guid.NewGuid().ToString("N");
        HomeReply created = await fixture.Send(new HomeRequest { Operation = "todos.save", ItemId = id, Title = "同一条待办", Text = "详情", Status = "InProgress", Priority = 2 });
        Assert.True(created.Ok);
        fixture.Store.SaveReminder(new Reminder { Title = "关联提醒", TodoId = id, DueUtc = DateTimeOffset.UtcNow.AddDays(1) });
        HomeReply completed = await fixture.Send(new HomeRequest { Operation = "todos.status", ItemId = id, Status = "Completed", ExpectedVersion = created.Item.Version });
        Assert.True(completed.Ok);
        Assert.True(fixture.Store.LoadTodos().Single().IsCompleted);
        Assert.False(fixture.Store.LoadReminders().Single().IsEnabled);
        HomeReply stale = await fixture.Send(new HomeRequest { Operation = "todos.status", ItemId = id, Status = "NotStarted", ExpectedVersion = created.Item.Version });
        Assert.False(stale.Ok);
    }

    [Fact]
    public async Task Reminders_DueSnoozeAndAcknowledge_UsePersistedOccurrences()
    {
        using var fixture = new Fixture(host);
        DateTime due = DateTime.Now.AddMinutes(-1);
        HomeReply saved = await fixture.Send(new HomeRequest { Operation = "reminders.save", ItemId = Guid.NewGuid().ToString("N"), Title = "测试提醒",
            Date = due.ToString("yyyy-MM-dd"), Time = due.ToString("HH:mm:ss"), Repeat = 0, Flag = true });
        Assert.True(saved.Ok);
        fixture.Store.CheckDue(DateTimeOffset.UtcNow);
        HomeReply state = await fixture.Send(new HomeRequest { Operation = "host.state" });
        string occurrence = Assert.Single(state.Items).Id;
        Assert.True((await fixture.Send(new HomeRequest { Operation = "reminders.snooze", ItemId = occurrence })).Ok);
        Assert.Empty((await fixture.Send(new HomeRequest { Operation = "host.state" })).Items);
        Assert.True((await fixture.Send(new HomeRequest { Operation = "reminders.ack", ItemId = occurrence })).Ok);
        Assert.Empty(fixture.Store.LoadPendingOccurrences());
    }

    [Fact]
    public async Task ChatAndTranslation_ReuseWindowStateAndDoNotMixTheirHistory()
    {
        using var fixture = new Fixture(host);
        HomeReply chat = await fixture.Send(new HomeRequest { Operation = "chat.state" });
        HomeReply answer = await fixture.Send(new HomeRequest { Operation = "chat.send", Text = "家园的问题", ExpectedVersion = chat.ViewVersion });
        Assert.True(answer.Ok, answer.Message);
        ChatTurn turn = Assert.Single(fixture.Store.GetSetting("ai.chat.local", new ChatState()).TurnList);
        Assert.Equal("家园的问题", turn.UserText);
        Assert.Equal("你好\nworld", turn.AssistantText);
        HomeReply translated = await fixture.Send(new HomeRequest { Operation = "translation.state" });
        HomeReply translation = await fixture.Send(new HomeRequest { Operation = "translation.send", Text = "A quiet home", Language = "英语", TargetLanguage = "中文", ExpectedVersion = translated.ViewVersion });
        Assert.True(translation.Ok, translation.Message);
        Assert.Equal("A quiet home", fixture.Store.GetSetting("ai.translation", new TranslationState()).SourceText);
        Assert.Single(fixture.Store.GetSetting("ai.chat.local", new ChatState()).TurnList);
        Assert.Equal(2, fixture.AiCallCount);
    }

    [Fact]
    public async Task Chat_StaleDraft_IsRejectedBeforeAnExternalRequest()
    {
        using var fixture = new Fixture(host);
        HomeReply state = await fixture.Send(new HomeRequest { Operation = "chat.state" });
        HomeReply result = await fixture.Send(new HomeRequest { Operation = "chat.send", Text = "不发送", ExpectedVersion = state.ViewVersion + "outdated" });
        Assert.False(result.Ok);
        Assert.Equal(0, fixture.AiCallCount);
    }

    [Fact]
    public async Task Chat_StopFromHome_CancelsTheSameGeneratingRequest()
    {
        var stream = new AiClientTests.BlockingStream();
        using var fixture = new Fixture(host, stream);
        HomeReply state = await fixture.Send(new HomeRequest { Operation = "chat.state" });
        Task<HomeReply> pending = fixture.Send(new HomeRequest { Operation = "chat.send", Text = "等待停止", ExpectedVersion = state.ViewVersion });
        await stream.HasStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True((await fixture.Send(new HomeRequest { Operation = "chat.cancel" })).Ok);
        HomeReply final = await pending.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(final.Ok);
        Assert.False(Assert.Single(fixture.Store.GetSetting("ai.chat.local", new ChatState()).TurnList).IsComplete);
    }

    [Fact]
    public async Task Speech_UsesTheExistingSinglePlaybackService_AndStopsOnDisconnect()
    {
        using var fixture = new Fixture(host);
        HomeReply state = await fixture.Send(new HomeRequest { Operation = "chat.state" });
        Assert.True((await fixture.Send(new HomeRequest { Operation = "chat.send", Text = "请回答", ExpectedVersion = state.ViewVersion })).Ok);
        Assert.True((await fixture.Send(new HomeRequest { Operation = "chat.speak", Page = 0 })).Ok);
        Assert.Equal(1, fixture.Player.PlayCount);
        host.Run(() => fixture.Service.CancelOwnedOperations());
        Assert.True(fixture.Player.IsDisposed);
    }

    [Fact]
    public async Task Pipe_AuthenticationFragmentedFramesAndIdempotency_AreEnforced()
    {
        using var fixture = new Fixture(host);
        string pipeName = "TuantuanHomeTest-" + Guid.NewGuid().ToString("N");
        string token = Guid.NewGuid().ToString("N");
        HomePipeServer? server = null;
        host.Run(() => { server = new HomePipeServer(pipeName, token, Dispatcher.CurrentDispatcher, fixture.Service.HandleRequestAsync); server.StartListening(); });
        try
        {
            using (var denied = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous))
            {
                await denied.ConnectAsync(5000);
                HomeReply rejection = await Exchange(denied, new HomeRequest { Id = Guid.NewGuid().ToString("N"), Operation = "hello", Token = "wrong" });
                Assert.False(rejection.Ok);
            }
            using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            await client.ConnectAsync(5000);
            HomeReply hello = await Exchange(client, new HomeRequest { Id = Guid.NewGuid().ToString("N"), Operation = "hello", Token = token });
            Assert.True(hello.Ok);
            var write = new HomeRequest { Id = Guid.NewGuid().ToString("N"), Session = hello.Session, Operation = "notes.save", ItemId = Guid.NewGuid().ToString("N"), Title = "真实管道", Text = "中文与换行\n第二行" };
            HomeReply first = await Exchange(client, write);
            HomeReply replay = await Exchange(client, write);
            Assert.True(first.Ok); Assert.True(replay.Ok);
            Assert.Equal(first.Item.Version, replay.Item.Version);
            Assert.Single(fixture.Store.LoadNotes());
            write.Text = "不同载荷";
            Assert.Equal("IdConflict", (await Exchange(client, write)).Code);
        }
        finally { if (server != null) await server.DisposeAsync(); }
    }

    [Fact]
    public async Task UnknownOrOversizedOperations_DoNotWriteData()
    {
        using var fixture = new Fixture(host);
        Assert.False((await fixture.Send(new HomeRequest { Operation = "execute.script", Text = "arbitrary" })).Ok);
        Assert.False((await fixture.Send(new HomeRequest { Operation = "notes.save", ItemId = Guid.NewGuid().ToString("N"), Title = new string('x', 501) })).Ok);
        Assert.Empty(fixture.Store.LoadNotes());
        byte[] frame = BitConverter.GetBytes(HomePipeServer.MaximumFrameBytes + 1);
        await Assert.ThrowsAsync<InvalidDataException>(() => HomePipeServer.ReadRequestAsync(new MemoryStream(frame), CancellationToken.None));
    }

    private static async Task<HomeReply> Exchange(Stream stream, HomeRequest request)
    {
        var options = new JsonSerializerOptions { IncludeFields = true };
        byte[] payload = JsonSerializer.SerializeToUtf8Bytes(request, options);
        byte[] header = BitConverter.GetBytes(payload.Length);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        // Exercise framing with deliberately fragmented prefix and UTF-8 body.
        foreach (byte value in header) await stream.WriteAsync(new byte[] { value }, timeout.Token);
        for (int offset = 0; offset < payload.Length; offset += 7)
            await stream.WriteAsync(payload.AsMemory(offset, Math.Min(7, payload.Length - offset)), timeout.Token);
        await stream.FlushAsync(timeout.Token);
        await stream.ReadExactlyAsync(header, timeout.Token);
        int size = BitConverter.ToInt32(header);
        Assert.InRange(size, 1, HomePipeServer.MaximumFrameBytes);
        byte[] response = new byte[size];
        await stream.ReadExactlyAsync(response, timeout.Token);
        return JsonSerializer.Deserialize<HomeReply>(response, options)!;
    }

    private sealed class Fixture : IDisposable
    {
        private readonly HiddenWpfHost _host;
        private readonly string _root;
        private readonly AiClient _client;
        private SpeechService _speech = null!;
        private ChatWindow? _chat;
        private TranslationWindow? _translation;
        internal DataStore Store { get; }
        internal HomeFeatureService Service { get; private set; } = null!;
        internal FakePlayer Player { get; } = new();
        internal int AiCallCount;
        internal Fixture(HiddenWpfHost host, Stream? blocking = null)
        {
            _host = host;
            _root = Path.Combine(Path.GetTempPath(), "TuantuanHomeBridgeTests", Guid.NewGuid().ToString("N"));
            Store = new DataStore(_root); Store.Initialize();
            Store.SetSetting(AiSettingsWindow.SettingsKey, AiClientTests.LocalSettings);
            _client = new AiClient(new AiClientTests.StubHandler((_, _) =>
            {
                AiCallCount++;
                return Task.FromResult(blocking == null ? AiClientTests.EventResponse(AiClientTests.SuccessfulStream) : AiClientTests.EventResponse(blocking));
            }));
            host.Run(() =>
            {
                _speech = new SpeechService((_, _, _) => Task.FromResult(Encoding.ASCII.GetBytes("RIFF0000WAVEfixture")), () => Player, _root);
                Service = new HomeFeatureService(Store,
                    () => _chat ??= new ChatWindow(Store, _client, () => { }, _speech),
                    () => _translation ??= new TranslationWindow(Store, _client, () => { }, _speech),
                    _speech, _ => { }, () => new AppSettings { PetAppearanceId = "blue-fat-fish" }, Dispatcher.CurrentDispatcher);
            });
        }
        internal Task<HomeReply> Send(HomeRequest request)
        {
            Task<HomeReply>? result = null;
            _host.Run(() => result = Service.HandleRequestAsync(request));
            return result!;
        }
        public void Dispose()
        {
            _host.Run(() => { Service.Dispose(); _chat?.Close(); _translation?.Close(); _speech.Dispose(); });
            _client.Dispose();
            string parent = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "TuantuanHomeBridgeTests")) + Path.DirectorySeparatorChar;
            Assert.StartsWith(parent, Path.GetFullPath(_root));
            Directory.Delete(_root, true);
        }
    }

    internal sealed class FakePlayer : ISpeechPlayer
    {
        public event Action? Ended;
        public event Action? Failed;
        internal int PlayCount;
        internal bool IsDisposed;
        public void Play(Uri audioUri) { PlayCount++; Assert.True(File.Exists(audioUri.LocalPath)); }
        internal void SignalEnded() => Ended?.Invoke();
        internal void SignalFailed() => Failed?.Invoke();
        public void Dispose() { IsDisposed = true; Ended = null; Failed = null; }
    }
}
