using Tuantuan.AI;
using Xunit;

namespace Tuantuan.Tests;

/// <summary>默认系统语音必须在本地完成，缺少音色时也不能发送云端请求。</summary>
public sealed class WindowsSpeechRoutingTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GenerateAsync_DefaultWindows_NeverUsesCloudCredentialsOrNetwork(bool hasNoVoice)
    {
        int networkCalls = 0;
        using var handler = new AiClientTests.StubHandler((_, _) =>
        {
            Interlocked.Increment(ref networkCalls);
            throw new InvalidOperationException("默认 Windows 模式不能访问 HTTP。");
        });
        var windowsClient = new WindowsSpeechClient(() => new FakeSession(hasNoVoice));
        using var client = new SpeechClient(handler, windowsClient);
        var settings = new SpeechSettings
        {
            BaseUrl = "invalid-unused-cloud-address", ProtectedApiKey = "invalid-unused-cloud-secret",
            Speed = double.NaN, WindowsRate = 0
        };
        Assert.Equal(SpeechProvider.Windows, settings.Provider);
        if (hasNoVoice)
        {
            AiException failure = await Assert.ThrowsAsync<AiException>(() => client.GenerateAsync(settings, "本地朗读测试"));
            Assert.Contains("音色", failure.Message);
        }
        else
        {
            byte[] wave = await client.GenerateAsync(settings, "本地朗读测试");
            Assert.Equal("RIFF"u8.ToArray(), wave[..4]);
            Assert.Equal("WAVE"u8.ToArray(), wave[8..12]);
        }
        Assert.Equal(0, networkCalls);
    }

    private sealed class FakeSession(bool hasNoVoice) : IWindowsSpeechSession
    {
        public string DefaultVoiceId => "test.zh";
        public IReadOnlyList<WindowsSpeechVoice> GetInstalledVoices() => hasNoVoice
            ? [] : [new WindowsSpeechVoice("test.zh", "隔离中文音色", "zh-CN")];
        public void Configure(string voiceId, int rate) { }
        public void SpeakText(string text) { }
        public bool WaitUntilDone(int timeoutMilliseconds) => true;
        public long GetPcmLength() => 4;
        public byte[] ReadPcm() => [0, 0, 1, 0];
        public void Stop() { }
        public void Dispose() { }
    }
}
