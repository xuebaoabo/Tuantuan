using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using Tuantuan.AI;
using Tuantuan.Data;
using Tuantuan.Desktop;
using Tuantuan.Features;
using Xunit;

namespace Tuantuan.Tests;

/// <summary>使用隔离草稿和无声生成替身验证朗读内容、窗口切换与关闭取消。</summary>
[Collection("Hidden WPF draft lifecycle")]
public sealed class SpeechWindowTests(HiddenWpfHost host)
{
    [Fact]
    public async Task ChatSpeech_OnlyCompletedRepliesAndSelection_AreSentOnClick()
    {
        using var data = new IsolatedData();
        using var client = new AiClient();
        var spokenTextList = new List<string>();
        SpeechService? speech = null;
        ChatWindow? window = null;
        Task? speaking = null;
        try
        {
            host.Run(() =>
            {
                speech = new SpeechService((settings, text, _) =>
                {
                    Assert.Equal("independent-speech-model", settings.Model);
                    spokenTextList.Add(text);
                    return Task.FromException<byte[]>(new AiException("隔离测试结束"));
                }, () => throw new InvalidOperationException("测试不得播放声音"));
                window = new ChatWindow(data.Store, client, () => { }, speech: speech);
                Assert.Empty(spokenTextList);
                Assert.Equal(Visibility.Collapsed, Field<TextBlock>(window, "_speechStatus").Visibility);
                ChatState state = Field<ChatState>(window, "_state");
                Dictionary<ChatTurn, Button> buttons = Field<Dictionary<ChatTurn, Button>>(window, "_speechButtonDictionaryByTurn");
                Assert.True(buttons[state.TurnList[0]].IsEnabled);
                Assert.False(buttons[state.TurnList[1]].IsEnabled);
                speaking = window.ToggleReplySpeechAsync(state.TurnList[1]);
            });
            await speaking!;
            Assert.Empty(spokenTextList);
            host.Run(() => speaking = window!.ToggleReplySpeechAsync(Field<ChatState>(window, "_state").TurnList[0], "选中的回复"));
            await speaking!;
            Assert.Equal(["选中的回复"], spokenTextList);
            host.Run(() => Assert.Equal(Visibility.Visible, Field<TextBlock>(window!, "_speechStatus").Visibility));
            host.Run(() => speaking = window!.ToggleReplySpeechAsync(Field<ChatState>(window, "_state").TurnList[0]));
            await speaking!;
            Assert.Equal(["选中的回复", "完整回复，不含用户问题或其他轮次"], spokenTextList);
        }
        finally { host.Run(() => { window?.Close(); speech?.Dispose(); }); }
    }

    [Fact]
    public async Task TranslationSpeech_SourceAndResultUseSelection_ChangedDraftDisablesOldResult()
    {
        using var data = new IsolatedData();
        using var client = new AiClient();
        var spokenTextList = new List<string>();
        SpeechService? speech = null;
        TranslationWindow? window = null;
        Task? speaking = null;
        try
        {
            host.Run(() =>
            {
                speech = new SpeechService((_, text, _) =>
                {
                    spokenTextList.Add(text);
                    return Task.FromException<byte[]>(new AiException("隔离测试结束"));
                }, () => throw new InvalidOperationException("测试不得播放声音"));
                window = new TranslationWindow(data.Store, client, () => { }, speech);
                Assert.Empty(spokenTextList);
                Assert.Equal(Visibility.Collapsed, Field<TextBlock>(window, "_speechStatus").Visibility);
                Assert.True(Field<Button>(window, "_speakSource").IsEnabled);
                Assert.True(Field<Button>(window, "_speakTranslation").IsEnabled);
                Field<TextBox>(window, "_source").Select(0, 5);
                speaking = window.ToggleSpeechAsync(false);
            });
            await speaking!;
            host.Run(() => speaking = window!.ToggleSpeechAsync(true));
            await speaking!;
            Assert.Equal(["Hello", "你好，世界"], spokenTextList);
            host.Run(() =>
            {
                Field<TextBox>(window!, "_source").Text = "新的原文";
                Assert.False(Field<Button>(window!, "_speakTranslation").IsEnabled);
                speaking = window!.ToggleSpeechAsync(true);
            });
            await speaking!;
            Assert.Equal(2, spokenTextList.Count);
        }
        finally { host.Run(() => { window?.Close(); speech?.Dispose(); }); }
    }

    [Fact]
    public async Task SharedSpeech_SwitchWindowsAndClose_CancelsOnlyTheCurrentOwner()
    {
        using var data = new IsolatedData();
        using var client = new AiClient();
        var cancellationTokenList = new List<CancellationToken>();
        SpeechService? speech = null;
        ChatWindow? chat = null;
        TranslationWindow? translation = null;
        Task? chatSpeaking = null;
        Task? translationSpeaking = null;
        try
        {
            host.Run(() =>
            {
                speech = new SpeechService(async (_, _, token) =>
                {
                    cancellationTokenList.Add(token);
                    await Task.Delay(Timeout.Infinite, token);
                    return [];
                }, () => throw new InvalidOperationException("测试不得播放声音"));
                chat = new ChatWindow(data.Store, client, () => { }, speech: speech);
                translation = new TranslationWindow(data.Store, client, () => { }, speech);
                chatSpeaking = chat.ToggleReplySpeechAsync(Field<ChatState>(chat, "_state").TurnList[0]);
                Assert.Equal(SpeechPlaybackState.Generating, speech.State);
                translationSpeaking = translation.ToggleSpeechAsync(false);
                Assert.True(cancellationTokenList[0].IsCancellationRequested);
                Assert.Same(translation, speech.CurrentOwner);
                chat.Close();
                Assert.False(cancellationTokenList[1].IsCancellationRequested);
                translation.Close();
                Assert.True(cancellationTokenList[1].IsCancellationRequested);
                Assert.Equal(SpeechPlaybackState.Idle, speech.State);
            });
            await Task.WhenAll(chatSpeaking!, translationSpeaking!).WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally { host.Run(() => { chat?.Close(); translation?.Close(); speech?.Dispose(); }); }
    }

    private static T Field<T>(object instance, string name) =>
        (T)instance.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(instance)!;

    private sealed class IsolatedData : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "TuantuanSpeechWindowTests");
        private readonly string _directory;
        internal DataStore Store { get; }

        internal IsolatedData()
        {
            _directory = Path.Combine(_root, Guid.NewGuid().ToString("N"));
            Store = new DataStore(_directory);
            Store.Initialize();
            Store.SetSetting(AiSettingsWindow.SettingsKey, AiClientTests.LocalSettings);
            Store.SetSetting(SpeechSettings.SettingsKey, new SpeechSettings { Model = "independent-speech-model" });
            Store.SetSetting("ai.chat.local", new ChatState
            {
                TurnList =
                [
                    new ChatTurn { UserText = "用户问题", AssistantText = "完整回复，不含用户问题或其他轮次", IsComplete = true },
                    new ChatTurn { UserText = "第二条问题", AssistantText = "未完成回复", IsComplete = false }
                ]
            });
            Store.SetSetting("ai.translation", new TranslationState
            {
                SourceText = "Hello, world", TranslatedText = "你好，世界", Status = "翻译完成"
            });
        }

        public void Dispose()
        {
            Assert.StartsWith(Path.GetFullPath(_root) + Path.DirectorySeparatorChar, Path.GetFullPath(_directory));
            Directory.Delete(_directory, true);
        }
    }
}
