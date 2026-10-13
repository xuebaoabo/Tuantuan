using System.Buffers.Binary;
using System.Runtime.InteropServices;
using Tuantuan.AI;
using Xunit;

namespace Tuantuan.Tests;

public sealed class WindowsSpeechClientTests
{
    private static readonly SpeechSettings TestSettings = new();
    private static readonly WindowsSpeechVoice EnglishVoice = new("english", "English", "en-US");
    private static readonly WindowsSpeechVoice ChineseVoice = new("chinese", "中文", "zh-CN");

    [Fact]
    public async Task GenerateAsync_ValidText_PreservesLiteralTextAndReturnsPcmWaveWithoutCloudSettings()
    {
        const string text = "  <audio src='https://private.test/audio.wav'/> 中文🙂 & text\r\n";
        var session = new StubSession { Voices = [EnglishVoice, ChineseVoice], DefaultVoiceId = EnglishVoice.Id };
        var client = new WindowsSpeechClient(() => session);

        byte[] audio = await client.GenerateAsync(TestSettings with { WindowsRate = -3, Speed = double.NaN, BaseUrl = "", Model = "" }, text);

        Assert.Equal(text, session.SpokenText);
        Assert.Equal(ChineseVoice.Id, session.SelectedVoiceId);
        Assert.Equal(-3, session.SelectedRate);
        Assert.Equal("RIFF"u8.ToArray(), audio[..4]);
        Assert.Equal(audio.Length - 8, BinaryPrimitives.ReadInt32LittleEndian(audio.AsSpan(4)));
        Assert.Equal(22050, BinaryPrimitives.ReadInt32LittleEndian(audio.AsSpan(24)));
        Assert.Equal(16, BinaryPrimitives.ReadInt16LittleEndian(audio.AsSpan(34)));
        Assert.Equal(session.PcmAudioArray, audio[44..]);
        using var wave = new WaveSpeechAudio();
        wave.Append(audio);
        Assert.Equal(audio, wave.ToWave());
        Assert.True(session.IsDisposed);
        Assert.Equal(0, session.StopCount);
        Assert.Single(session.ThreadIdList.Distinct());
        Assert.All(session.ApartmentStateList, state => Assert.Equal(ApartmentState.STA, state));
    }

    [Fact]
    public async Task GenerateAsync_ExplicitVoice_UsesSelectedVoiceInsteadOfChineseDefault()
    {
        var session = new StubSession { Voices = [EnglishVoice, ChineseVoice] };
        var client = new WindowsSpeechClient(() => session);
        await client.GenerateAsync(TestSettings with { WindowsVoiceId = " ENGLISH ", WindowsRate = 10 }, "Hello");
        Assert.Equal(EnglishVoice.Id, session.SelectedVoiceId);
        Assert.Equal(10, session.SelectedRate);
    }

    [Fact]
    public async Task GenerateAsync_NoChineseVoice_UsesSystemDefault()
    {
        var french = new WindowsSpeechVoice("french", "Français", "fr-FR");
        var session = new StubSession { Voices = [EnglishVoice, french], DefaultVoiceId = french.Id };
        var client = new WindowsSpeechClient(() => session);
        await client.GenerateAsync(TestSettings, "Bonjour");
        Assert.Equal(french.Id, session.SelectedVoiceId);
    }

    [Theory]
    [InlineData(false, "未找到")]
    [InlineData(true, "已不可用")]
    public async Task GenerateAsync_MissingVoice_FailsWithoutSynthesizingOrChangingProvider(bool hasVoices, string expectedMessage)
    {
        var session = new StubSession { Voices = hasVoices ? [EnglishVoice] : [] };
        var client = new WindowsSpeechClient(() => session);
        AiException exception = await Assert.ThrowsAsync<AiException>(() => client.GenerateAsync(
            TestSettings with { WindowsVoiceId = hasVoices ? "missing" : "" }, "hello"));
        Assert.Contains(expectedMessage, exception.Message);
        Assert.Null(session.SpokenText);
        Assert.True(session.IsDisposed);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" \r\n")]
    [InlineData("private\0text")]
    public async Task GenerateAsync_InvalidText_DoesNotCreateSession(string text)
    {
        int calls = 0;
        var client = new WindowsSpeechClient(() => { calls++; return new StubSession(); });
        AiException exception = await Assert.ThrowsAsync<AiException>(() => client.GenerateAsync(TestSettings, text));
        Assert.DoesNotContain("private", exception.ToString());
        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task GenerateAsync_InvalidUtf16_DoesNotCreateSession()
    {
        int calls = 0;
        var client = new WindowsSpeechClient(() => { calls++; return new StubSession(); });
        foreach (string text in new[] { "\ud800", "\udc00", "\ud800x" })
            await Assert.ThrowsAsync<AiException>(() => client.GenerateAsync(TestSettings, text));
        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task GenerateAsync_TextLimit_RejectsOversizedTextAndPreservesTextAtLimit()
    {
        var session = new StubSession();
        int calls = 0;
        var client = new WindowsSpeechClient(() => { calls++; return session; });
        await Assert.ThrowsAsync<AiException>(() => client.GenerateAsync(TestSettings, new string('中', WindowsSpeechClient.MaximumInputCharacters + 1)));
        Assert.Equal(0, calls);
        string text = new('中', WindowsSpeechClient.MaximumInputCharacters);
        await client.GenerateAsync(TestSettings, text);
        Assert.Equal(text, session.SpokenText);
    }

    [Fact]
    public async Task GenerateAsync_InvalidRateOrTimeout_DoesNotCreateSession()
    {
        int calls = 0;
        var client = new WindowsSpeechClient(() => { calls++; return new StubSession(); });
        await Assert.ThrowsAsync<AiException>(() => client.GenerateAsync(TestSettings with { WindowsRate = 11 }, "hello"));
        await Assert.ThrowsAsync<AiException>(() => client.GenerateAsync(TestSettings with { WindowsRate = -11 }, "hello"));
        await Assert.ThrowsAsync<AiException>(() => client.GenerateAsync(TestSettings with { TimeoutSeconds = 9 }, "hello"));
        Assert.Equal(0, calls);
    }

    [Theory]
    [InlineData(0, "空音频")]
    [InlineData(3, "不完整")]
    [InlineData(WindowsSpeechClient.MaximumAudioBytes, "过大")]
    public async Task GenerateAsync_InvalidAudioLength_RejectsBeforeAllocatingManagedAudio(long pcmLength, string expectedMessage)
    {
        var session = new StubSession { PcmLength = pcmLength };
        var client = new WindowsSpeechClient(() => session);
        AiException exception = await Assert.ThrowsAsync<AiException>(() => client.GenerateAsync(TestSettings, "hello"));
        Assert.Contains(expectedMessage, exception.Message);
        Assert.Equal(0, session.ReadCount);
        Assert.True(session.IsDisposed);
    }

    [Fact]
    public async Task GenerateAsync_InconsistentAudioLength_DoesNotReturnPartialAudio()
    {
        var session = new StubSession { PcmLength = 6 };
        var client = new WindowsSpeechClient(() => session);
        AiException exception = await Assert.ThrowsAsync<AiException>(() => client.GenerateAsync(TestSettings, "hello"));
        Assert.Contains("不完整", exception.Message);
        Assert.True(session.IsDisposed);
    }

    [Fact]
    public async Task GenerateAsync_AlreadyCanceled_DoesNotCreateSession()
    {
        int calls = 0;
        var client = new WindowsSpeechClient(() => { calls++; return new StubSession(); });
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.GenerateAsync(TestSettings, "hello", cancellation.Token));
        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task GenerateAsync_CanceledDuringSynthesis_PurgesAndDisposesOnOwningStaBeforeCompleting()
    {
        var session = new StubSession { ShouldComplete = false };
        var client = new WindowsSpeechClient(() => session);
        using var cancellation = new CancellationTokenSource();
        Task<byte[]> pending = client.GenerateAsync(TestSettings, "hello", cancellation.Token);
        await session.HasStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(pending.IsCompleted);
        cancellation.Cancel();

        OperationCanceledException exception = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(cancellation.Token, exception.CancellationToken);
        Assert.Equal(1, session.StopCount);
        Assert.Equal(0, session.ReadCount);
        Assert.True(session.IsDisposed);
        Assert.Single(session.ThreadIdList.Distinct());
        Assert.All(session.ApartmentStateList, state => Assert.Equal(ApartmentState.STA, state));
    }

    [Fact]
    public async Task GenerateAsync_Timeout_PurgesAndReportsTimeoutAfterReleasingSession()
    {
        var session = new StubSession { ShouldComplete = false };
        var timeProvider = new ManualTimeProvider();
        var client = new WindowsSpeechClient(() => session, timeProvider);
        Task<byte[]> pending = client.GenerateAsync(TestSettings with { TimeoutSeconds = 10 }, "hello");
        await session.HasStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(TimeSpan.FromSeconds(10), timeProvider.DueTime);
        timeProvider.Fire();

        AiException exception = await Assert.ThrowsAsync<AiException>(() => pending.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Contains("超时", exception.Message);
        Assert.Equal(1, session.StopCount);
        Assert.True(session.IsDisposed);
    }

    [Fact]
    public async Task GenerateAsync_CanceledWhileConfiguring_DoesNotStartSynthesis()
    {
        using var cancellation = new CancellationTokenSource();
        var session = new StubSession { OnConfigure = cancellation.Cancel };
        var client = new WindowsSpeechClient(() => session);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.GenerateAsync(TestSettings, "hello", cancellation.Token));
        Assert.Null(session.SpokenText);
        Assert.Equal(0, session.StopCount);
        Assert.True(session.IsDisposed);
    }

    [Fact]
    public async Task GenerateAsync_ComFailure_PurgesAndDisposesWithoutExposingRawError()
    {
        var session = new StubSession { WaitException = new COMException("private-user-text") };
        var client = new WindowsSpeechClient(() => session);
        AiException exception = await Assert.ThrowsAsync<AiException>(() => client.GenerateAsync(TestSettings, "hello"));
        Assert.Contains("Windows 本地语音组件不可用", exception.Message);
        Assert.DoesNotContain("private", exception.ToString());
        Assert.Equal(1, session.StopCount);
        Assert.True(session.IsDisposed);
    }

    [Fact]
    public void GetInstalledVoices_EnumeratesAndReleasesOnStaWithoutSynthesizing()
    {
        var session = new StubSession { Voices = [ChineseVoice, EnglishVoice] };
        IReadOnlyList<WindowsSpeechVoice> voices = WindowsSpeechClient.GetInstalledVoices(() => session);
        Assert.Equal(session.Voices, voices);
        Assert.Null(session.SpokenText);
        Assert.Null(session.SelectedVoiceId);
        Assert.True(session.IsDisposed);
        Assert.Single(session.ThreadIdList.Distinct());
        Assert.All(session.ApartmentStateList, state => Assert.Equal(ApartmentState.STA, state));
    }

    private sealed class StubSession : IWindowsSpeechSession
    {
        internal IReadOnlyList<WindowsSpeechVoice> Voices { get; init; } = [EnglishVoice];
        public string DefaultVoiceId { get; init; } = EnglishVoice.Id;
        internal byte[] PcmAudioArray { get; } = [1, 2, 3, 4];
        internal long PcmLength { get; init; } = 4;
        internal string? SelectedVoiceId { get; private set; }
        internal int SelectedRate { get; private set; }
        internal string? SpokenText { get; private set; }
        internal bool ShouldComplete { get; init; } = true;
        internal bool IsDisposed { get; private set; }
        internal int StopCount { get; private set; }
        internal int ReadCount { get; private set; }
        internal Exception? WaitException { get; init; }
        internal Action? OnConfigure { get; init; }
        internal List<int> ThreadIdList { get; } = [];
        internal List<ApartmentState> ApartmentStateList { get; } = [];
        internal TaskCompletionSource HasStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public IReadOnlyList<WindowsSpeechVoice> GetInstalledVoices() { RecordThread(); return Voices; }
        public void Configure(string voiceId, int rate) { RecordThread(); SelectedVoiceId = voiceId; SelectedRate = rate; OnConfigure?.Invoke(); }
        public void SpeakText(string text) { RecordThread(); SpokenText = text; HasStarted.TrySetResult(); }
        public bool WaitUntilDone(int timeoutMilliseconds)
        {
            RecordThread();
            Assert.InRange(timeoutMilliseconds, 1, 50);
            if (WaitException is not null) throw WaitException;
            if (!ShouldComplete) Thread.Sleep(Math.Min(timeoutMilliseconds, 10));
            return ShouldComplete;
        }
        public long GetPcmLength() { RecordThread(); return PcmLength; }
        public byte[] ReadPcm() { RecordThread(); ReadCount++; return PcmAudioArray; }
        public void Stop() { RecordThread(); StopCount++; }
        public void Dispose() { RecordThread(); IsDisposed = true; }

        private void RecordThread()
        {
            ThreadIdList.Add(Environment.CurrentManagedThreadId);
            ApartmentStateList.Add(Thread.CurrentThread.GetApartmentState());
        }
    }

    private sealed class ManualTimeProvider : TimeProvider
    {
        private TimerCallback? _callback;
        private object? _state;
        internal TimeSpan DueTime { get; private set; }
        internal void Fire() => _callback!(_state);

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            _callback = callback;
            _state = state;
            DueTime = dueTime;
            return new ManualTimer();
        }

        private sealed class ManualTimer : ITimer
        {
            public bool Change(TimeSpan dueTime, TimeSpan period) => true;
            public void Dispose() { }
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }
}
