using System.Reflection;
using System.Text;
using System.Windows.Controls;
using System.Windows.Threading;
using Tuantuan.AI;
using Tuantuan.Data;
using Tuantuan.Desktop;
using Tuantuan.Features;
using Xunit;

namespace Tuantuan.Tests;

/// <summary>使用隔离数据、受控流和无声替身验证自动朗读的开关、完成边界与取消。</summary>
[Collection("Hidden WPF draft lifecycle")]
public sealed class AutoSpeechWindowTests(HiddenWpfHost host)
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task CompleteReply_IndependentAutoPlaySetting_ReadsOnlyNewCompleteText(bool isTranslation, bool isEnabled)
    {
        using var scenario = new SpeechWindowScenario(host, isTranslation, isEnabled);
        Assert.Empty(scenario.SpokenTextList);
        host.Run(scenario.Reopen);
        Assert.Empty(scenario.SpokenTextList);

        await scenario.StartAsync().WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(isEnabled ? ["你好\nworld"] : Array.Empty<string>(), scenario.SpokenTextList);
        host.Run(() => scenario.AssertTextCompletedAndControlsEnabled());
        await scenario.SetAutoPlayAsync(!isEnabled);
        Assert.Equal(isEnabled ? 1 : 0, scenario.SpokenTextList.Count);
    }

    [Theory]
    [InlineData(false, "disabled")]
    [InlineData(true, "disabled")]
    [InlineData(false, "failure")]
    [InlineData(true, "failure")]
    [InlineData(false, "closed")]
    [InlineData(true, "closed")]
    public async Task StreamingReply_DisabledFailedOrClosed_DoesNotReadPartialText(bool isTranslation, string outcome)
    {
        using var stream = new PausedReplyStream(outcome != "failure");
        using var scenario = new SpeechWindowScenario(host, isTranslation, true, stream);
        Task requesting = scenario.StartAsync();
        await stream.HasPaused.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Empty(scenario.SpokenTextList);

        if (outcome == "disabled") await scenario.SetAutoPlayAsync(false);
        else if (outcome == "closed") host.Run(scenario.Window.Close);
        stream.Resume.TrySetResult();
        await requesting.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Empty(scenario.SpokenTextList);
        if (outcome == "disabled") host.Run(() => scenario.AssertTextCompletedAndControlsEnabled());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AutomaticSpeech_GenerationPending_RestoresTextControlsAndCanBeDisabled(bool isTranslation)
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken speechToken = default;
        using var scenario = new SpeechWindowScenario(host, isTranslation, true, generate: async (_, _, token) =>
        {
            speechToken = token;
            started.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return [];
        });
        Task requesting = scenario.StartAsync();
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        host.Run(() =>
        {
            scenario.AssertTextCompletedAndControlsEnabled();
            Assert.Equal(SpeechPlaybackState.Generating, scenario.Speech.State);
        });

        await scenario.SetAutoPlayAsync(false);
        await requesting.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.True(speechToken.IsCancellationRequested);
        host.Run(() => Assert.Equal(SpeechPlaybackState.Idle, scenario.Speech.State));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AutomaticSpeech_NextRequestThenClose_CancelsEachPreviousGeneration(bool isTranslation)
    {
        var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var speechTokenList = new List<CancellationToken>();
        using var scenario = new SpeechWindowScenario(host, isTranslation, true, generate: async (_, _, token) =>
        {
            speechTokenList.Add(token);
            (speechTokenList.Count == 1 ? firstStarted : secondStarted).TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return [];
        });
        Task firstRequest = scenario.StartAsync();
        await firstStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Task secondRequest = scenario.StartAsync();
        await secondStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(speechTokenList[0].IsCancellationRequested);
        Assert.False(speechTokenList[1].IsCancellationRequested);

        host.Run(scenario.Window.Close);
        await Task.WhenAll(firstRequest, secondRequest).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.True(speechTokenList[1].IsCancellationRequested);
        Assert.Equal(2, scenario.SpokenTextList.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AutoPlaySetting_Disabled_StopsAutomaticPlaybackAndPreservesManualSelection(bool isTranslation)
    {
        using var scenario = new SpeechWindowScenario(host, isTranslation, true,
            generate: (_, _, _) => Task.FromResult<byte[]>([1, 2, 3]), allowSilentPlayback: true);
        await scenario.StartAsync().WaitAsync(TimeSpan.FromSeconds(5));
        host.Run(() => Assert.Equal(SpeechPlaybackState.Playing, scenario.Speech.State));

        await scenario.SetAutoPlayAsync(false);
        host.Run(() =>
        {
            Assert.Equal(SpeechPlaybackState.Idle, scenario.Speech.State);
            Assert.True(Assert.Single(scenario.PlayerList).IsDisposed);
        });
        await scenario.StartManualSelectionAsync().WaitAsync(TimeSpan.FromSeconds(5));
        await scenario.SetAutoPlayAsync(true);
        await scenario.SetAutoPlayAsync(false);

        host.Run(() =>
        {
            Assert.Equal(SpeechPlaybackState.Playing, scenario.Speech.State);
            Assert.False(scenario.PlayerList[1].IsDisposed);
        });
        Assert.Equal(["你好\nworld", "你好"], scenario.SpokenTextList);
    }

    private static T Field<T>(object instance, string name) =>
        (T)instance.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(instance)!;

    private sealed class SpeechWindowScenario : IDisposable
    {
        private readonly HiddenWpfHost _host;
        private readonly bool _isTranslation;
        private readonly string _root = Path.Combine(Path.GetTempPath(), "TuantuanAutoSpeechWindowTests");
        private readonly string _directory;
        private readonly DataStore _store;
        private readonly AiClient _client;

        internal SpeechWindowScenario(HiddenWpfHost host, bool isTranslation, bool isEnabled,
            Stream? stream = null, Func<SpeechSettings, string, CancellationToken, Task<byte[]>>? generate = null,
            bool allowSilentPlayback = false)
        {
            _host = host;
            _isTranslation = isTranslation;
            _directory = Path.Combine(_root, Guid.NewGuid().ToString("N"));
            _store = new DataStore(_directory);
            _store.Initialize();
            _store.SetSetting(AiSettingsWindow.SettingsKey, AiClientTests.LocalSettings);
            _store.SetSetting(SpeechSettings.SettingsKey, new SpeechSettings
            {
                AutoPlayChatReplies = isTranslation ? !isEnabled : isEnabled,
                AutoPlayTranslations = isTranslation ? isEnabled : !isEnabled
            });
            _store.SetSetting("ai.chat.local", new ChatState
            {
                ConnectionIdentity = AiClientTests.LocalSettings.ConnectionIdentity,
                TurnList = [new ChatTurn { UserText = "旧问题", AssistantText = "旧回复", IsComplete = true }]
            });
            _store.SetSetting("ai.translation", new TranslationState
            {
                SourceText = "old source", TranslatedText = "旧译文", Status = "翻译完成"
            });
            _client = new AiClient(new AiClientTests.StubHandler((_, _) => Task.FromResult(stream is null
                ? AiClientTests.EventResponse(AiClientTests.SuccessfulStream) : AiClientTests.EventResponse(stream))));
            host.Run(() =>
            {
                Speech = new SpeechService((settings, text, token) =>
                {
                    SpokenTextList.Add(text);
                    return generate is null ? Task.FromException<byte[]>(new AiException("隔离测试结束")) : generate(settings, text, token);
                }, () =>
                {
                    Assert.True(allowSilentPlayback, "当前用例不应进入音频播放。");
                    var player = new SilentSpeechPlayer();
                    PlayerList.Add(player);
                    return player;
                }, _directory);
                Reopen();
            });
        }

        internal CardWindow Window { get; private set; } = null!;
        internal SpeechService Speech { get; private set; } = null!;
        internal List<string> SpokenTextList { get; } = [];
        internal List<SilentSpeechPlayer> PlayerList { get; } = [];

        internal void Reopen()
        {
            Window?.Close();
            Window = _isTranslation ? new TranslationWindow(_store, _client, () => { }, Speech)
                : new ChatWindow(_store, _client, () => { }, speech: Speech);
        }

        internal Task StartAsync()
        {
            Task? requesting = null;
            _host.Run(() =>
            {
                Field<TextBox>(Window, _isTranslation ? "_source" : "_input").Text = "新输入，不应被自动朗读";
                requesting = _isTranslation ? ((TranslationWindow)Window).TranslateAsync() : ((ChatWindow)Window).SendAsync(false);
            });
            return requesting!;
        }

        internal Task StartManualSelectionAsync()
        {
            Task? speaking = null;
            _host.Run(() =>
            {
                if (_isTranslation)
                {
                    Field<TextBox>(Window, "_translation").Select(0, 2);
                    speaking = ((TranslationWindow)Window).ToggleSpeechAsync(true);
                }
                else speaking = ((ChatWindow)Window).ToggleReplySpeechAsync(Field<ChatState>(Window, "_state").TurnList[^1], "你好");
            });
            return speaking!;
        }

        internal Task SetAutoPlayAsync(bool isEnabled)
        {
            _host.Run(() =>
            {
                SpeechSettings settings = _store.GetSetting(SpeechSettings.SettingsKey, new SpeechSettings());
                _store.SetSetting(SpeechSettings.SettingsKey, _isTranslation
                    ? settings with { AutoPlayTranslations = isEnabled } : settings with { AutoPlayChatReplies = isEnabled });
            });
            // 等待保存触发的 Dispatcher 通知，不能把设置变更视为同步 UI 更新。
            return Window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle).Task.WaitAsync(TimeSpan.FromSeconds(5));
        }

        internal void AssertTextCompletedAndControlsEnabled()
        {
            Assert.True(Field<TextBox>(Window, _isTranslation ? "_source" : "_input").IsEnabled);
            Assert.True(Field<Button>(Window, _isTranslation ? "_translate" : "_send").IsEnabled);
            Assert.False(Field<Button>(Window, "_stop").IsEnabled);
            if (_isTranslation)
            {
                Assert.Equal("翻译完成", _store.GetSetting("ai.translation", new TranslationState()).Status);
                Assert.Equal("你好\nworld", Field<TextBox>(Window, "_translation").Text);
            }
            else
            {
                ChatTurn latest = _store.GetSetting("ai.chat.local", new ChatState()).TurnList[^1];
                Assert.True(latest.IsComplete);
                Assert.Equal("你好\nworld", latest.AssistantText);
            }
        }

        public void Dispose()
        {
            _host.Run(() => { Window.Close(); Speech.Dispose(); });
            _client.Dispose();
            Assert.StartsWith(Path.GetFullPath(_root) + Path.DirectorySeparatorChar, Path.GetFullPath(_directory));
            Directory.Delete(_directory, true);
        }
    }

    private sealed class PausedReplyStream(bool shouldComplete) : MemoryStream(Encoding.UTF8.GetBytes(
        shouldComplete ? AiClientTests.SuccessfulStream : "data: {\"choices\":[{\"delta\":{\"content\":\"未完成回复\"}}]}\n\n"))
    {
        private bool _hasReadFirstChunk;
        internal TaskCompletionSource HasPaused { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Resume { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (!_hasReadFirstChunk)
            {
                _hasReadFirstChunk = true;
                int firstEventLength = Encoding.UTF8.GetByteCount(AiClientTests.SuccessfulStream.Split("\n\n")[0] + "\n\n");
                return await base.ReadAsync(buffer[..Math.Min(buffer.Length, firstEventLength)], cancellationToken);
            }
            HasPaused.TrySetResult();
            await Resume.Task.WaitAsync(cancellationToken);
            return await base.ReadAsync(buffer, cancellationToken);
        }
    }

    private sealed class SilentSpeechPlayer : ISpeechPlayer
    {
        public event Action? Ended { add { } remove { } }
        public event Action? Failed { add { } remove { } }
        internal bool IsDisposed { get; private set; }
        public void Play(Uri audioUri) => Assert.True(File.Exists(audioUri.LocalPath));
        public void Dispose() => IsDisposed = true;
    }
}
