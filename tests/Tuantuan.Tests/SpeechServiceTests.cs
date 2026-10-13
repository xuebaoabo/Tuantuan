using System.Net.Http;
using Tuantuan.AI;
using Tuantuan.Desktop;
using Xunit;

namespace Tuantuan.Tests;

/// <summary>使用隐藏 WPF Dispatcher、可控生成任务和持有文件的假播放器验证；不调用网络、不发声。</summary>
[Collection("Hidden WPF draft lifecycle")]
public sealed class SpeechServiceTests(HiddenWpfHost host)
{
    [Fact]
    public async Task ToggleAsync_SameGeneratingItem_CancelsAndIgnoresLateAudio()
    {
        var generated = NewAudioCompletion();
        CancellationToken requestToken = default;
        using var scenario = new PlaybackScenario(host, (_, _, token) =>
        {
            requestToken = token;
            return generated.Task;
        });
        var owner = new object();
        var item = new object();
        Task generating = scenario.Toggle(owner, item);
        await scenario.Toggle(owner, item);
        Assert.True(requestToken.IsCancellationRequested);
        host.Run(() =>
        {
            Assert.Equal(SpeechPlaybackState.Idle, scenario.Service.State);
            Assert.False(scenario.Service.IsError);
            Assert.Contains("停止", scenario.Service.Status);
        });
        generated.SetResult([1, 2, 3]);
        await generating.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Empty(scenario.PlayerList);
        Assert.Empty(Directory.GetFiles(scenario.DirectoryPath));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ToggleAsync_ReplaceGeneratingOwner_LateResultCannotReplaceCurrentPlayback(bool lateFailure)
    {
        var firstGenerated = NewAudioCompletion();
        var secondGenerated = NewAudioCompletion();
        CancellationToken firstToken = default;
        int calls = 0;
        using var scenario = new PlaybackScenario(host, (_, _, token) =>
        {
            if (++calls == 1)
            {
                firstToken = token;
                return firstGenerated.Task;
            }
            return secondGenerated.Task;
        });
        var firstOwner = new object();
        var secondOwner = new object();
        var secondItem = new object();
        Task first = scenario.Toggle(firstOwner, new object());
        Task second = scenario.Toggle(secondOwner, secondItem);
        Assert.True(firstToken.IsCancellationRequested);
        secondGenerated.SetResult([4, 5, 6]);
        await second.WaitAsync(TimeSpan.FromSeconds(5));
        if (lateFailure) firstGenerated.SetException(new HttpRequestException("private-server-response"));
        else firstGenerated.SetResult([1, 2, 3]);
        await first.WaitAsync(TimeSpan.FromSeconds(5));
        host.Run(() =>
        {
            Assert.Same(secondOwner, scenario.Service.CurrentOwner);
            Assert.Same(secondItem, scenario.Service.CurrentItem);
            Assert.Equal(SpeechPlaybackState.Playing, scenario.Service.State);
            Assert.False(scenario.Service.IsError);
            Assert.Equal(new byte[] { 4, 5, 6 }, File.ReadAllBytes(Assert.Single(scenario.PlayerList).AudioPath!));
        });
        Assert.Single(Directory.GetFiles(scenario.DirectoryPath));
    }

    [Fact]
    public async Task Stop_OtherOwner_DoesNotInterruptCurrentPlayback()
    {
        using var scenario = new PlaybackScenario(host);
        var owner = new object();
        await scenario.Toggle(owner, new object());
        host.Run(() =>
        {
            FakeSpeechPlayer player = Assert.Single(scenario.PlayerList);
            scenario.Service.Stop(new object());
            Assert.Equal(SpeechPlaybackState.Playing, scenario.Service.State);
            Assert.False(player.IsDisposed);
            Assert.True(File.Exists(player.AudioPath));
            scenario.Service.Stop(owner);
            Assert.True(player.IsDisposed);
            Assert.False(File.Exists(player.AudioPath));
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Playback_EndsOrFails_ReleasesFileAndRetainsOwnerStatus(bool failure)
    {
        using var scenario = new PlaybackScenario(host);
        var owner = new object();
        var item = new object();
        await scenario.Toggle(owner, item);
        host.Run(() =>
        {
            FakeSpeechPlayer player = Assert.Single(scenario.PlayerList);
            if (failure) player.Fail();
            else player.End();
            Assert.Equal(SpeechPlaybackState.Idle, scenario.Service.State);
            Assert.Same(owner, scenario.Service.CurrentOwner);
            Assert.Same(item, scenario.Service.CurrentItem);
            Assert.Equal(failure, scenario.Service.IsError);
            Assert.Contains(failure ? "失败" : "完毕", scenario.Service.Status);
            Assert.True(player.IsDisposed);
            Assert.False(File.Exists(player.AudioPath));
        });
        Assert.Empty(Directory.GetFiles(scenario.DirectoryPath));
    }

    [Fact]
    public async Task ToggleAsync_ReplacePlayingItem_ClosesOldAudioAndIgnoresItsLateEvents()
    {
        using var scenario = new PlaybackScenario(host);
        var owner = new object();
        var secondItem = new object();
        await scenario.Toggle(owner, new object());
        await scenario.Toggle(owner, secondItem);
        host.Run(() =>
        {
            Assert.Equal(2, scenario.PlayerList.Count);
            FakeSpeechPlayer firstPlayer = scenario.PlayerList[0];
            FakeSpeechPlayer secondPlayer = scenario.PlayerList[1];
            Assert.True(firstPlayer.IsDisposed);
            Assert.False(File.Exists(firstPlayer.AudioPath));
            firstPlayer.End();
            firstPlayer.Fail();
            Assert.Same(secondItem, scenario.Service.CurrentItem);
            Assert.Equal(SpeechPlaybackState.Playing, scenario.Service.State);
            Assert.False(secondPlayer.IsDisposed);
            Assert.False(scenario.Service.IsError);
        });
    }

    [Fact]
    public async Task ToggleAsync_StoppedItem_CanGenerateAndPlayAgain()
    {
        using var scenario = new PlaybackScenario(host);
        var owner = new object();
        var item = new object();
        await scenario.Toggle(owner, item);
        await scenario.Toggle(owner, item);
        host.Run(() => Assert.Equal(SpeechPlaybackState.Idle, scenario.Service.State));
        await scenario.Toggle(owner, item);
        host.Run(() =>
        {
            Assert.Equal(SpeechPlaybackState.Playing, scenario.Service.State);
            Assert.Equal(2, scenario.PlayerList.Count);
            Assert.True(scenario.PlayerList[0].IsDisposed);
            Assert.False(scenario.PlayerList[1].IsDisposed);
        });
    }

    [Fact]
    public async Task Dispose_DuringGeneration_CancelsAndPreventsLatePlayback()
    {
        var generated = NewAudioCompletion();
        CancellationToken requestToken = default;
        using var scenario = new PlaybackScenario(host, (_, _, token) =>
        {
            requestToken = token;
            return generated.Task;
        });
        Task generating = scenario.Toggle(new object(), new object());
        host.Run(scenario.Service.Dispose);
        Assert.True(requestToken.IsCancellationRequested);
        generated.SetResult([1, 2, 3]);
        await generating.WaitAsync(TimeSpan.FromSeconds(5));
        await scenario.Toggle(new object(), new object());
        Assert.Empty(scenario.PlayerList);
        Assert.Empty(Directory.GetFiles(scenario.DirectoryPath));
        host.Run(() => Assert.Equal(SpeechPlaybackState.Idle, scenario.Service.State));
    }

    [Fact]
    public async Task Dispose_DuringPlayback_ClosesPlayerBeforeDeletingAudio()
    {
        using var scenario = new PlaybackScenario(host);
        await scenario.Toggle(new object(), new object());
        host.Run(() =>
        {
            FakeSpeechPlayer player = Assert.Single(scenario.PlayerList);
            Assert.True(File.Exists(player.AudioPath));
            scenario.Service.Dispose();
            scenario.Service.Dispose();
            Assert.True(player.IsDisposed);
            Assert.False(File.Exists(player.AudioPath));
            Assert.Equal(SpeechPlaybackState.Idle, scenario.Service.State);
        });
    }

    [Theory]
    [InlineData("network", "网络")]
    [InlineData("timeout", "超时")]
    [InlineData("unexpected-cancel", "超时")]
    [InlineData("unknown", "生成失败")]
    public async Task ToggleAsync_GenerationFails_ShowsSafeActionableStatus(string failure, string expectedStatus)
    {
        const string privateText = "https://private.example/secret?api_key=private-key";
        Exception exception = failure switch
        {
            "network" => new HttpRequestException(privateText),
            "timeout" => new TimeoutException(privateText),
            "unexpected-cancel" => new OperationCanceledException(privateText),
            _ => new InvalidOperationException(privateText)
        };
        using var scenario = new PlaybackScenario(host, (_, _, _) => Task.FromException<byte[]>(exception));
        await scenario.Toggle(new object(), new object());
        host.Run(() =>
        {
            Assert.Equal(SpeechPlaybackState.Idle, scenario.Service.State);
            Assert.True(scenario.Service.IsError);
            Assert.Contains(expectedStatus, scenario.Service.Status);
            Assert.DoesNotContain(privateText, scenario.Service.Status);
        });
        Assert.Empty(scenario.PlayerList);
        Assert.Empty(Directory.GetFiles(scenario.DirectoryPath));
    }

    [Fact]
    public async Task ToggleAsync_PlayerThrows_ReleasesAudioAndAllowsRetry()
    {
        using var scenario = new PlaybackScenario(host) { ShouldFailPlayback = true };
        var owner = new object();
        var item = new object();
        await scenario.Toggle(owner, item);
        host.Run(() =>
        {
            Assert.True(scenario.Service.IsError);
            Assert.Equal(SpeechPlaybackState.Idle, scenario.Service.State);
            Assert.True(Assert.Single(scenario.PlayerList).IsDisposed);
            scenario.ShouldFailPlayback = false;
        });
        Assert.Empty(Directory.GetFiles(scenario.DirectoryPath));
        await scenario.Toggle(owner, item);
        host.Run(() => Assert.Equal(SpeechPlaybackState.Playing, scenario.Service.State));
    }

    [Fact]
    public async Task ToggleAsync_StoppedByStateSubscriber_DoesNotStartDisposedPlayer()
    {
        using var scenario = new PlaybackScenario(host);
        var owner = new object();
        host.Run(() => scenario.Service.Changed += () =>
        {
            if (scenario.Service.State == SpeechPlaybackState.Playing) scenario.Service.Stop(owner);
        });
        await scenario.Toggle(owner, new object());
        host.Run(() =>
        {
            FakeSpeechPlayer player = Assert.Single(scenario.PlayerList);
            Assert.True(player.IsDisposed);
            Assert.Null(player.AudioPath);
            Assert.Equal(SpeechPlaybackState.Idle, scenario.Service.State);
        });
        Assert.Empty(Directory.GetFiles(scenario.DirectoryPath));
    }

    [Fact]
    public async Task ToggleAsync_WaveAudio_UsesWaveExtensionAndCleansFileOnStop()
    {
        byte[] audio = new byte[46];
        "RIFF"u8.CopyTo(audio);
        "WAVE"u8.CopyTo(audio.AsSpan(8));
        using var scenario = new PlaybackScenario(host, (_, _, _) => Task.FromResult(audio));
        var owner = new object();
        await scenario.Toggle(owner, new object());
        host.Run(() =>
        {
            FakeSpeechPlayer player = Assert.Single(scenario.PlayerList);
            Assert.Equal(".wav", Path.GetExtension(player.AudioPath));
            Assert.Equal(audio, File.ReadAllBytes(player.AudioPath!));
            scenario.Service.Stop(owner);
            Assert.False(File.Exists(player.AudioPath));
        });
    }

    private static TaskCompletionSource<byte[]> NewAudioCompletion() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private sealed class PlaybackScenario : IDisposable
    {
        private readonly HiddenWpfHost _host;

        internal PlaybackScenario(HiddenWpfHost host, Func<SpeechSettings, string, CancellationToken, Task<byte[]>>? generate = null)
        {
            _host = host;
            DirectoryPath = Path.Combine(Path.GetTempPath(), "Tuantuan-SpeechTests-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(DirectoryPath);
            SpeechService? service = null;
            host.Run(() => service = new SpeechService(generate ?? ((_, _, _) => Task.FromResult<byte[]>([1, 2, 3])), () =>
            {
                var player = new FakeSpeechPlayer { ShouldFailPlayback = ShouldFailPlayback };
                PlayerList.Add(player);
                return player;
            }, DirectoryPath));
            Service = service!;
        }

        internal SpeechService Service { get; }
        internal string DirectoryPath { get; }
        internal List<FakeSpeechPlayer> PlayerList { get; } = [];
        internal bool ShouldFailPlayback { get; set; }

        internal Task Toggle(object owner, object item)
        {
            Task? generation = null;
            _host.Run(() => generation = Service.ToggleAsync(owner, item, new SpeechSettings(), "需要朗读的文字"));
            return generation!.WaitAsync(TimeSpan.FromSeconds(5));
        }

        public void Dispose()
        {
            _host.Run(Service.Dispose);
            Directory.Delete(DirectoryPath, true);
        }
    }

    private sealed class FakeSpeechPlayer : ISpeechPlayer
    {
        private FileStream? _audioStream;

        public event Action? Ended;
        public event Action? Failed;
        internal bool ShouldFailPlayback { get; init; }
        internal bool IsDisposed { get; private set; }
        internal string? AudioPath { get; private set; }

        public void Play(Uri audioUri)
        {
            Assert.False(IsDisposed);
            AudioPath = audioUri.LocalPath;
            // 不共享删除：测试只有先释放播放器、再删除临时文件才能通过。
            _audioStream = new FileStream(AudioPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (ShouldFailPlayback) throw new IOException("private decoder details");
        }

        internal void End() => Ended?.Invoke();
        internal void Fail() => Failed?.Invoke();

        public void Dispose()
        {
            _audioStream?.Dispose();
            IsDisposed = true;
        }
    }
}
