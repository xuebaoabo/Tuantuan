using System.Reflection;
using System.Windows.Controls;
using Tuantuan.AI;
using Tuantuan.Data;
using Tuantuan.Desktop;
using Xunit;

namespace Tuantuan.Tests;

/// <summary>试听使用隐藏 Dispatcher、隔离配置与假播放器；不访问语音服务或真实音频设备。</summary>
[Collection("Hidden WPF draft lifecycle")]
public sealed class SpeechSettingsViewTests(HiddenWpfHost host)
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PreviewSpeechAsync_UsesCurrentDraftWithoutSaving_AndReportsPlaybackResult(bool failPlayback)
    {
        SpeechSettings? requestedSettings = null;
        string? requestedText = null;
        int generationCount = 0;
        using var scenario = new PreviewScenario(host, (settings, text, _) =>
        {
            requestedSettings = settings;
            requestedText = text;
            generationCount++;
            return Task.FromResult<byte[]>([1, 2, 3]);
        });
        SpeechSettings original = scenario.Store.GetSetting(SpeechSettings.SettingsKey, new SpeechSettings());
        host.Run(() =>
        {
            Assert.Equal(0, generationCount);
            Field<TextBox>(scenario.Editor, "_windowsRate").Text = "3";
            Field<CheckBox>(scenario.Editor, "_autoPlayChatReplies").IsChecked = true;
        });

        await scenario.Preview().WaitAsync(TimeSpan.FromSeconds(5));

        host.Run(() =>
        {
            Assert.Equal(1, generationCount);
            Assert.Equal(3, requestedSettings!.WindowsRate);
            Assert.True(requestedSettings.AutoPlayChatReplies);
            Assert.StartsWith("你好，我是团团。", requestedText);
            Assert.Equal(original, scenario.Store.GetSetting(SpeechSettings.SettingsKey, new SpeechSettings()));
            Assert.Equal("停止试听", Field<Button>(scenario.Editor, "_preview").Content);
            Assert.Same(scenario.Editor, scenario.Service.CurrentOwner);
            scenario.Player.Complete(failPlayback);
            Assert.Equal("试听", Field<Button>(scenario.Editor, "_preview").Content);
            if (failPlayback)
            {
                Assert.Empty(scenario.SuccessList);
                Assert.True(scenario.FeedbackList[^1].IsError);
                Assert.Contains("语音播放失败", scenario.FeedbackList[^1].Message);
            }
            else Assert.Equal("试听结束", Assert.Single(scenario.SuccessList));
            Assert.True(scenario.Player.IsDisposed);
        });
        Assert.Empty(Directory.GetFiles(scenario.AudioDirectory));
    }

    [Fact]
    public async Task PreviewSpeechAsync_CloudDraft_UsesUnsavedCredentialsWithoutPersistingThem()
    {
        SpeechSettings? requestedSettings = null;
        using var scenario = new PreviewScenario(host, (settings, _, _) =>
        {
            requestedSettings = settings;
            return Task.FromResult<byte[]>([1, 2, 3]);
        });
        SpeechSettings original = scenario.Store.GetSetting(SpeechSettings.SettingsKey, new SpeechSettings());
        host.Run(() =>
        {
            Field<ComboBox>(scenario.Editor, "_provider").SelectedValue = SpeechProvider.Doubao;
            Field<PasswordBox>(scenario.Editor, "_apiKey").Password = "test-preview-key";
        });

        await scenario.Preview().WaitAsync(TimeSpan.FromSeconds(5));

        host.Run(() =>
        {
            Assert.Equal(SpeechProvider.Doubao, requestedSettings!.Provider);
            Assert.Equal("test-preview-key", AiSecret.Unprotect(requestedSettings.GetCloudProfile(SpeechProvider.Doubao).ProtectedApiKey));
            Assert.Equal("test-preview-key", Field<PasswordBox>(scenario.Editor, "_apiKey").Password);
            Assert.Equal(original, scenario.Store.GetSetting(SpeechSettings.SettingsKey, new SpeechSettings()));
            scenario.Editor.Dispose();
            Assert.Equal("", Field<PasswordBox>(scenario.Editor, "_apiKey").Password);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PreviewSpeechAsync_StopOrDisposeDuringGeneration_CancelsAndIgnoresLateAudio(bool dispose)
    {
        var generated = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken requestToken = default;
        using var scenario = new PreviewScenario(host, (_, _, token) =>
        {
            requestToken = token;
            return generated.Task;
        });
        Task pending = scenario.Preview();
        if (dispose) host.Run(scenario.Editor.Dispose);
        else await scenario.Preview();
        Assert.True(requestToken.IsCancellationRequested);
        int feedbackCount = scenario.FeedbackList.Count;
        generated.SetResult([1, 2, 3]);
        await pending.WaitAsync(TimeSpan.FromSeconds(5));

        host.Run(() =>
        {
            Assert.Equal(SpeechPlaybackState.Idle, scenario.Service.State);
            Assert.False(scenario.Player.HasPlayed);
            Assert.Empty(scenario.SuccessList);
            Assert.Equal(feedbackCount, scenario.FeedbackList.Count);
        });
        Assert.Empty(Directory.GetFiles(scenario.AudioDirectory));
    }

    [Fact]
    public async Task Dispose_AfterAnotherOwnerStarts_DoesNotStopItsPlayback()
    {
        using var scenario = new PreviewScenario(host, (_, _, _) => Task.FromResult<byte[]>([1, 2, 3]));
        var otherOwner = new object();
        Task? playing = null;
        host.Run(() => playing = scenario.Service.ToggleAsync(otherOwner, new object(), new SpeechSettings(), "其他窗口的文字"));
        await playing!.WaitAsync(TimeSpan.FromSeconds(5));
        host.Run(() =>
        {
            scenario.Editor.Dispose();
            Assert.Same(otherOwner, scenario.Service.CurrentOwner);
            Assert.Equal(SpeechPlaybackState.Playing, scenario.Service.State);
            Assert.False(scenario.Player.IsDisposed);
            Assert.Empty(scenario.SuccessList);
            Assert.Empty(scenario.FeedbackList);
        });
    }

    [Fact]
    public async Task PreviewSpeechAsync_InvalidDraft_ReportsFailureWithoutGeneratingOrSaving()
    {
        int generationCount = 0;
        using var scenario = new PreviewScenario(host, (_, _, _) =>
        {
            generationCount++;
            return Task.FromResult<byte[]>([1, 2, 3]);
        });
        SpeechSettings original = scenario.Store.GetSetting(SpeechSettings.SettingsKey, new SpeechSettings());
        host.Run(() => Field<TextBox>(scenario.Editor, "_windowsRate").Text = "99");
        await scenario.Preview();
        host.Run(() =>
        {
            Assert.Equal(0, generationCount);
            Assert.Equal(original, scenario.Store.GetSetting(SpeechSettings.SettingsKey, new SpeechSettings()));
            (string message, bool isError) = Assert.Single(scenario.FeedbackList);
            Assert.True(isError);
            Assert.Contains("语速", message);
            Assert.Empty(scenario.SuccessList);
        });
    }

    private static T Field<T>(object instance, string name) =>
        (T)instance.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(instance)!;

    private sealed class PreviewScenario : IDisposable
    {
        private readonly HiddenWpfHost _host;
        private readonly string _root = Path.Combine(Path.GetTempPath(), "TuantuanSpeechPreviewTests");
        private readonly string _directory;

        internal PreviewScenario(HiddenWpfHost host, Func<SpeechSettings, string, CancellationToken, Task<byte[]>> generate)
        {
            _host = host;
            _directory = Path.Combine(_root, Guid.NewGuid().ToString("N"));
            AudioDirectory = Path.Combine(_directory, "audio");
            Directory.CreateDirectory(AudioDirectory);
            Store = new DataStore(Path.Combine(_directory, "data"));
            Store.Initialize();
            host.Run(() =>
            {
                Service = new SpeechService(generate, () => Player, AudioDirectory);
                Editor = new SpeechSettingsView(Store, (message, isError) => FeedbackList.Add((message, isError)),
                    SuccessList.Add, Service, () => Array.Empty<WindowsSpeechVoice>());
            });
        }

        internal DataStore Store { get; }
        internal SpeechService Service { get; private set; } = null!;
        internal SpeechSettingsView Editor { get; private set; } = null!;
        internal FakeSpeechPlayer Player { get; } = new();
        internal List<(string Message, bool IsError)> FeedbackList { get; } = [];
        internal List<string> SuccessList { get; } = [];
        internal string AudioDirectory { get; }

        internal Task Preview()
        {
            Task? pending = null;
            _host.Run(() => pending = (Task)typeof(SpeechSettingsView)
                .GetMethod("PreviewSpeechAsync", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(Editor, null)!);
            return pending!;
        }

        public void Dispose()
        {
            _host.Run(() =>
            {
                Editor.Dispose();
                Service.Dispose();
            });
            Assert.StartsWith(Path.GetFullPath(_root) + Path.DirectorySeparatorChar, Path.GetFullPath(_directory));
            Directory.Delete(_directory, true);
        }
    }

    private sealed class FakeSpeechPlayer : ISpeechPlayer
    {
        public event Action? Ended;
        public event Action? Failed;
        internal bool HasPlayed { get; private set; }
        internal bool IsDisposed { get; private set; }

        public void Play(Uri audioUri) => HasPlayed = true;

        internal void Complete(bool fail)
        {
            if (fail) Failed?.Invoke();
            else Ended?.Invoke();
        }

        public void Dispose()
        {
            IsDisposed = true;
            Ended = null;
            Failed = null;
        }
    }
}
