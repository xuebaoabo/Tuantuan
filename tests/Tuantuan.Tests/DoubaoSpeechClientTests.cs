using System.Net;
using System.Text;
using System.Text.Json;
using Tuantuan.AI;
using Xunit;

namespace Tuantuan.Tests;

/// <summary>用模拟 HTTP 响应验证豆包独立鉴权、分片协议和失败边界，不调用真实语音服务。</summary>
public sealed class DoubaoSpeechClientTests
{
    private const string ValidAudioFrame = "{\"code\":0,\"data\":\"SUQz\"}";

    [Theory]
    [InlineData(0.5, -50)]
    [InlineData(1, 0)]
    [InlineData(2, 100)]
    public async Task GenerateAsync_UsesOfficialHostIndependentKeyAndMappedSpeed(double speed, int expectedRate)
    {
        SpeechSettings settings = CreateSettings() with { Speed = speed, ProtectedApiKey = "unreadable-other-provider-key" };
        using var handler = new AiClientTests.StubHandler(async (request, cancellationToken) =>
        {
            Assert.Equal("https://openspeech.bytedance.com/api/v3/tts/unidirectional", request.RequestUri!.AbsoluteUri);
            Assert.Equal("test-doubao-key", request.Headers.GetValues("X-Api-Key").Single());
            Assert.Equal("seed-tts-2.0", request.Headers.GetValues("X-Api-Resource-Id").Single());
            Assert.True(Guid.TryParse(request.Headers.GetValues("X-Api-Request-Id").Single(), out _));
            Assert.Null(request.Headers.Authorization);
            Assert.False(request.Headers.Contains("X-Api-App-Id"));
            string body = await request.Content!.ReadAsStringAsync(cancellationToken);
            Assert.DoesNotContain("key", body);
            using JsonDocument document = JsonDocument.Parse(body);
            JsonElement parameters = document.RootElement.GetProperty("req_params");
            Assert.Equal("中文，English！", parameters.GetProperty("text").GetString());
            Assert.Equal("zh_female_vv_uranus_bigtts", parameters.GetProperty("speaker").GetString());
            Assert.Equal(expectedRate, parameters.GetProperty("audio_params").GetProperty("speech_rate").GetInt32());
            Assert.Equal("mp3", parameters.GetProperty("audio_params").GetProperty("format").GetString());
            return CreateResponse(ValidAudioFrame);
        });
        using var client = new DoubaoSpeechClient(handler);
        Assert.Equal(Encoding.ASCII.GetBytes("ID3"), await client.GenerateAsync(settings, "中文，English！"));
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    [InlineData("")]
    public async Task GenerateAsync_CombinesJsonFramesAndAcceptsCompletion(string separator)
    {
        string body = ValidAudioFrame + separator + "{\"code\":0,\"data\":null}" + separator
            + "{\"code\":0,\"data\":\"BAAA\"}" + separator + "{\"code\":20000000,\"data\":null}";
        using var handler = new AiClientTests.StubHandler((_, _) => Task.FromResult(CreateResponse(body)));
        using var client = new DoubaoSpeechClient(handler);
        Assert.Equal(new byte[] { 0x49, 0x44, 0x33, 4, 0, 0 }, await client.GenerateAsync(CreateSettings(), "测试"));
    }

    [Theory]
    [InlineData("{\"code\":45000001,\"message\":\"private-user-text-key\"}")]
    [InlineData("{\"code\":\"private-key\",\"data\":\"SUQz\"}")]
    [InlineData("{\"code\":0,\"data\":17}")]
    [InlineData("{\"code\":0,\"data\":\"private-invalid-base64\"}")]
    [InlineData("{\"code\":0,\"data\":\"SUQz\"")]
    [InlineData("{\"data\":\"SUQz\"}")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{\"code\":20000000}{\"code\":0,\"data\":\"SUQz\"}")]
    public async Task GenerateAsync_BadFrameAfterAudio_RejectsWholeResponseAndRedacts(string trailingFrame)
    {
        using var handler = new AiClientTests.StubHandler((_, _) => Task.FromResult(CreateResponse(ValidAudioFrame + "\n" + trailingFrame)));
        using var client = new DoubaoSpeechClient(handler);
        AiException exception = await Assert.ThrowsAsync<AiException>(() => client.GenerateAsync(CreateSettings(), "private-user-text"));
        Assert.DoesNotContain("private", exception.ToString());
    }

    [Theory]
    [InlineData("{\"code\":0,\"data\":null}")]
    [InlineData("{\"code\":0,\"data\":\"\"}")]
    [InlineData("{\"code\":20000000}")]
    public async Task GenerateAsync_NoAudio_RejectsEmptyResponse(string body)
    {
        using var handler = new AiClientTests.StubHandler((_, _) => Task.FromResult(CreateResponse(body)));
        using var client = new DoubaoSpeechClient(handler);
        await Assert.ThrowsAsync<AiException>(() => client.GenerateAsync(CreateSettings(), "测试"));
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Redirect)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    public async Task GenerateAsync_HttpError_NoRetryOrResponseLeak(HttpStatusCode status)
    {
        int count = 0;
        using var handler = new AiClientTests.StubHandler((_, _) =>
        {
            count++;
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent("private-text-key") });
        });
        using var client = new DoubaoSpeechClient(handler);
        AiException exception = await Assert.ThrowsAsync<AiException>(() => client.GenerateAsync(CreateSettings(), "测试"));
        Assert.DoesNotContain("private", exception.ToString());
        Assert.Equal(1, count);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(100_000_000)]
    public async Task GenerateAsync_IncorrectOrOversizedContentLength_RejectsResponse(int length)
    {
        using var handler = new AiClientTests.StubHandler((_, _) =>
        {
            HttpResponseMessage response = CreateResponse(ValidAudioFrame);
            response.Content.Headers.ContentLength = length;
            return Task.FromResult(response);
        });
        using var client = new DoubaoSpeechClient(handler);
        await Assert.ThrowsAsync<AiException>(() => client.GenerateAsync(CreateSettings(), "测试"));
    }

    [Fact]
    public async Task GenerateAsync_CancellationDuringBody_DisposesStream()
    {
        using var stream = new BlockingStream();
        using var handler = new AiClientTests.StubHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StreamContent(stream)
        }));
        using var client = new DoubaoSpeechClient(handler);
        using var cancellation = new CancellationTokenSource();
        Task<byte[]> pending = client.GenerateAsync(CreateSettings(), "测试", cancellation.Token);
        await stream.HasStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        Assert.True(stream.IsDisposed);
    }

    [Fact]
    public async Task GenerateAsync_InvalidInputOrAlreadyCancelled_DoesNotSendRequest()
    {
        int count = 0;
        using var handler = new AiClientTests.StubHandler((_, _) =>
        {
            count++;
            return Task.FromResult(CreateResponse(ValidAudioFrame));
        });
        using var client = new DoubaoSpeechClient(handler);
        await Assert.ThrowsAsync<AiException>(() => client.GenerateAsync(CreateSettings(), new string('字', 4097)));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.GenerateAsync(CreateSettings(), "测试", new CancellationToken(true)));
        Assert.Equal(0, count);
    }

    private static SpeechSettings CreateSettings() => new()
    {
        Provider = SpeechProvider.Doubao,
        Doubao = new CloudSpeechProfile
        {
            Voice = "zh_female_vv_uranus_bigtts", ResourceId = "seed-tts-2.0", ProtectedApiKey = AiSecret.Protect("test-doubao-key")
        }
    };

    private static HttpResponseMessage CreateResponse(string body) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(body, Encoding.UTF8, "application/json")
    };

    private sealed class BlockingStream : MemoryStream
    {
        public override bool CanSeek => false;
        internal bool IsDisposed { get; private set; }
        internal TaskCompletionSource HasStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            HasStarted.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return 0;
        }

        protected override void Dispose(bool disposing)
        {
            IsDisposed = true;
            base.Dispose(disposing);
        }
    }
}
