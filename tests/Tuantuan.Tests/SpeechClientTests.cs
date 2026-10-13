using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Tuantuan.AI;
using Xunit;

namespace Tuantuan.Tests;

public sealed class SpeechClientTests
{
    private static readonly SpeechSettings TestSettings = new() { Provider = SpeechProvider.OpenAi, ProtectedApiKey = AiSecret.Protect("fake-speech-key") };
    private static readonly byte[] AudioBytes = [0x49, 0x44, 0x33, 0x04, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00];

    [Fact]
    public async Task GenerateAsync_ValidRequest_PreservesTextAndSendsSpeechConfiguration()
    {
        const string text = "  你好\nHello 🙂  ";
        SpeechSettings settings = TestSettings with { BaseUrl = "https://speech.example.test/proxy/v1/", Model = " custom-tts ", Voice = " coral ", Speed = 1.25 };
        using var client = new SpeechClient(new AiClientTests.StubHandler(async (request, token) =>
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("https://speech.example.test/proxy/v1/audio/speech", request.RequestUri!.AbsoluteUri);
            Assert.Equal("Bearer", request.Headers.Authorization!.Scheme);
            Assert.Equal("fake-speech-key", request.Headers.Authorization.Parameter);
            Assert.Equal("application/json", request.Content!.Headers.ContentType!.MediaType);
            using JsonDocument payload = JsonDocument.Parse(await request.Content.ReadAsStringAsync(token));
            Assert.Equal("custom-tts", payload.RootElement.GetProperty("model").GetString());
            Assert.Equal(text, payload.RootElement.GetProperty("input").GetString());
            Assert.Equal("coral", payload.RootElement.GetProperty("voice").GetString());
            Assert.Equal("mp3", payload.RootElement.GetProperty("response_format").GetString());
            Assert.Equal(1.25, payload.RootElement.GetProperty("speed").GetDouble());
            Assert.False(payload.RootElement.TryGetProperty("messages", out _));
            return AudioResponse(new MemoryStream(AudioBytes));
        }));

        Assert.Equal(AudioBytes, await client.GenerateAsync(settings, text));
        Assert.DoesNotContain("fake-speech-key", JsonSerializer.Serialize(settings));
    }

    [Theory]
    [InlineData("https://speech.example.test/v1/", "https://speech.example.test/v1/audio/speech")]
    [InlineData("https://speech.example.test/audio/speech", "https://speech.example.test/audio/speech")]
    [InlineData("https://speech.example.test/audio/speech/", "https://speech.example.test/audio/speech")]
    public void GetSpeechUri_CompatibleAddress_PreservesBasePath(string address, string expected)
    {
        Assert.Equal(expected, (TestSettings with { BaseUrl = address }).GetSpeechUri().AbsoluteUri);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("relative/v1")]
    [InlineData("http://speech.example.test/v1")]
    [InlineData("file:///C:/data")]
    [InlineData("https://user:secret@speech.example.test/v1")]
    [InlineData("https://speech.example.test/v1?key=private")]
    [InlineData("https://speech.example.test/v1#private")]
    [InlineData("https://speech.example.test/v1\n")]
    public void Validate_UnsafeAddress_RejectsWithoutExposingAddress(string? address)
    {
        AiException exception = Assert.Throws<AiException>(() => (TestSettings with { BaseUrl = address! }).Validate());
        Assert.DoesNotContain("private", exception.Message);
        Assert.DoesNotContain("secret", exception.Message);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(0.249)]
    [InlineData(4.001)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void Validate_InvalidSpeed_RejectsConfiguration(double speed)
    {
        Assert.Throws<AiException>(() => (TestSettings with { Speed = speed }).Validate());
    }

    [Fact]
    public void Validate_InvalidModelVoiceTimeoutOrMissingKey_RejectsConfiguration()
    {
        Assert.Throws<AiException>(() => (TestSettings with { Model = " " }).Validate());
        Assert.Throws<AiException>(() => (TestSettings with { Voice = "" }).Validate());
        Assert.Throws<AiException>(() => (TestSettings with { TimeoutSeconds = 9 }).Validate());
        Assert.Throws<AiException>(() => (TestSettings with { TimeoutSeconds = 601 }).Validate());
        Assert.Throws<AiException>(() => new SpeechSettings { Provider = SpeechProvider.OpenAi }.Validate());
        new SpeechSettings { Provider = SpeechProvider.OpenAi }.Validate(false);
        Assert.Equal(SpeechProvider.Windows, new SpeechSettings().Provider);
        new SpeechSettings().Validate();
    }

    [Fact]
    public async Task GenerateAsync_EmptyOrOversizedInput_DoesNotSendRequest()
    {
        int calls = 0;
        using var client = new SpeechClient(new AiClientTests.StubHandler((_, _) =>
        {
            calls++;
            return Task.FromResult(AudioResponse(new MemoryStream(AudioBytes)));
        }));
        await Assert.ThrowsAsync<AiException>(() => client.GenerateAsync(TestSettings, " \r\n"));
        await Assert.ThrowsAsync<AiException>(() => client.GenerateAsync(TestSettings, new string('中', SpeechClient.MaximumInputCharacters + 1)));
        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task GenerateAsync_InputAtLimit_SendsAllCharacters()
    {
        string text = new('中', SpeechClient.MaximumInputCharacters);
        using var client = new SpeechClient(new AiClientTests.StubHandler(async (request, token) =>
        {
            using JsonDocument payload = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            Assert.Equal(text, payload.RootElement.GetProperty("input").GetString());
            return AudioResponse(new MemoryStream(AudioBytes));
        }));
        Assert.Equal(AudioBytes, await client.GenerateAsync(TestSettings, text));
    }

    [Theory]
    [InlineData("not-base64")]
    [InlineData("")]
    public async Task GenerateAsync_InvalidProtectedKey_DoesNotSendRequest(string protectedKey)
    {
        int calls = 0;
        using var client = new SpeechClient(new AiClientTests.StubHandler((_, _) =>
        {
            calls++;
            return Task.FromResult(AudioResponse(new MemoryStream(AudioBytes)));
        }));
        await Assert.ThrowsAsync<AiException>(() => client.GenerateAsync(TestSettings with { ProtectedApiKey = protectedKey }, "hello"));
        Assert.Equal(0, calls);
    }

    [Theory]
    [InlineData(401, "权限")]
    [InlineData(402, "余额")]
    [InlineData(404, "不存在")]
    [InlineData(429, "频繁")]
    [InlineData(500, "暂时不可用")]
    [InlineData(307, "重定向")]
    [InlineData(400, "拒绝")]
    public async Task GenerateAsync_HttpFailure_ReportsSafeErrorWithoutRetry(int statusCode, string expected)
    {
        int calls = 0;
        using var client = new SpeechClient(new AiClientTests.StubHandler((_, _) =>
        {
            calls++;
            return Task.FromResult(new HttpResponseMessage((HttpStatusCode)statusCode)
            {
                Content = new StringContent("private-server-response-with-user-text-and-key")
            });
        }));
        AiException exception = await Assert.ThrowsAsync<AiException>(() => client.GenerateAsync(TestSettings, "private-user-text"));
        Assert.Contains(expected, exception.Message);
        Assert.DoesNotContain("private", exception.ToString());
        Assert.Equal(1, calls);
    }

    [Theory]
    [InlineData("audio/mpeg")]
    [InlineData("audio/mp3")]
    [InlineData("application/octet-stream")]
    public async Task GenerateAsync_SupportedMediaType_ReturnsAudio(string mediaType)
    {
        using var client = new SpeechClient(new AiClientTests.StubHandler((_, _) =>
            Task.FromResult(AudioResponse(new MemoryStream(AudioBytes), mediaType))));
        Assert.Equal(AudioBytes, await client.GenerateAsync(TestSettings, "hello"));
    }

    [Theory]
    [InlineData("application/json")]
    [InlineData("text/html")]
    [InlineData("audio/wav")]
    [InlineData(null)]
    public async Task GenerateAsync_UnexpectedMediaType_RejectsResponse(string? mediaType)
    {
        using var client = new SpeechClient(new AiClientTests.StubHandler((_, _) =>
            Task.FromResult(AudioResponse(new MemoryStream(AudioBytes), mediaType))));
        AiException exception = await Assert.ThrowsAsync<AiException>(() => client.GenerateAsync(TestSettings, "hello"));
        Assert.Contains("MP3", exception.Message);
    }

    [Fact]
    public async Task GenerateAsync_EmptyAudio_RejectsResponse()
    {
        using var client = new SpeechClient(new AiClientTests.StubHandler((_, _) =>
            Task.FromResult(AudioResponse(new UnknownLengthStream([])))));
        AiException exception = await Assert.ThrowsAsync<AiException>(() => client.GenerateAsync(TestSettings, "hello"));
        Assert.Contains("空音频", exception.Message);
    }

    [Fact]
    public async Task GenerateAsync_AdvertisedOversizedAudio_RejectsBeforeReading()
    {
        using var client = new SpeechClient(new AiClientTests.StubHandler((_, _) =>
        {
            HttpResponseMessage response = AudioResponse(new MemoryStream(AudioBytes));
            response.Content.Headers.ContentLength = SpeechClient.MaximumAudioBytes + 1L;
            return Task.FromResult(response);
        }));
        AiException exception = await Assert.ThrowsAsync<AiException>(() => client.GenerateAsync(TestSettings, "hello"));
        Assert.Contains("过大", exception.Message);
    }

    [Fact]
    public async Task GenerateAsync_OversizedAudioWithoutContentLength_StopsReadingAtLimit()
    {
        using var stream = new RepeatingStream(SpeechClient.MaximumAudioBytes + 1);
        using var client = new SpeechClient(new AiClientTests.StubHandler((_, _) => Task.FromResult(AudioResponse(stream))));
        AiException exception = await Assert.ThrowsAsync<AiException>(() => client.GenerateAsync(TestSettings, "hello"));
        Assert.Contains("过大", exception.Message);
        Assert.True(stream.IsDisposed);
    }

    [Fact]
    public async Task GenerateAsync_TruncatedAudio_RejectsIncompleteResponse()
    {
        using var client = new SpeechClient(new AiClientTests.StubHandler((_, _) =>
        {
            HttpResponseMessage response = AudioResponse(new MemoryStream(AudioBytes));
            response.Content.Headers.ContentLength = AudioBytes.Length + 1;
            return Task.FromResult(response);
        }));
        AiException exception = await Assert.ThrowsAsync<AiException>(() => client.GenerateAsync(TestSettings, "hello"));
        Assert.Contains("未完整", exception.Message);
    }

    [Fact]
    public async Task GenerateAsync_CancelDuringDownload_StopsAndDisposesStream()
    {
        using var stream = new BlockingStream();
        using var client = new SpeechClient(new AiClientTests.StubHandler((_, _) => Task.FromResult(AudioResponse(stream))));
        using var cancellation = new CancellationTokenSource();
        Task<byte[]> pending = client.GenerateAsync(TestSettings, "hello", cancellation.Token);
        await stream.HasStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        Assert.True(stream.IsDisposed);
    }

    [Fact]
    public async Task GenerateAsync_CancelledBeforeRequest_DoesNotSendRequest()
    {
        int calls = 0;
        using var client = new SpeechClient(new AiClientTests.StubHandler((_, _) =>
        {
            calls++;
            return Task.FromResult(AudioResponse(new MemoryStream(AudioBytes)));
        }));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.GenerateAsync(TestSettings, "hello", cancellation.Token));
        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task GenerateAsync_DownloadTimeout_CancelsStreamWithoutCallerCancellation()
    {
        using var stream = new BlockingStream();
        using var client = new SpeechClient(new AiClientTests.StubHandler((_, _) => Task.FromResult(AudioResponse(stream))));
        using var cancellation = new CancellationTokenSource();
        Task<byte[]> pending = client.GenerateAsync(TestSettings with { TimeoutSeconds = 10 }, "hello", cancellation.Token);
        await stream.HasStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        OperationCanceledException exception = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending.WaitAsync(TimeSpan.FromSeconds(20)));
        Assert.False(cancellation.IsCancellationRequested);
        Assert.Contains("超时", SpeechClient.DescribeFailure(exception, false));
        Assert.True(stream.IsDisposed);
    }

    [Fact]
    public void DescribeFailure_NetworkAndCancellation_DoesNotExposePrivateDetails()
    {
        Assert.DoesNotContain("private", SpeechClient.DescribeFailure(new HttpRequestException("private-url-and-key"), false));
        Assert.DoesNotContain("private", SpeechClient.DescribeFailure(new IOException("private-response"), false));
        Assert.DoesNotContain("private", SpeechClient.DescribeFailure(new InvalidOperationException("private-text"), false));
        Assert.Contains("停止", SpeechClient.DescribeFailure(new OperationCanceledException(), true));
        Assert.Contains("超时", SpeechClient.DescribeFailure(new OperationCanceledException(), false));
    }

    private static HttpResponseMessage AudioResponse(Stream stream, string? mediaType = "audio/mpeg")
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(stream) };
        if (mediaType is not null) response.Content.Headers.ContentType = new MediaTypeHeaderValue(mediaType);
        return response;
    }

    private sealed class UnknownLengthStream(byte[] buffer) : MemoryStream(buffer)
    {
        public override bool CanSeek => false;
    }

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

    private sealed class RepeatingStream(int length) : Stream
    {
        private int _remaining = length;

        internal bool IsDisposed { get; private set; }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override int Read(byte[] buffer, int offset, int count)
        {
            int read = Math.Min(_remaining, count);
            buffer.AsSpan(offset, read).Clear();
            _remaining -= read;
            return read;
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int read = Math.Min(_remaining, buffer.Length);
            buffer.Span[..read].Clear();
            _remaining -= read;
            return ValueTask.FromResult(read);
        }

        protected override void Dispose(bool disposing)
        {
            IsDisposed = true;
            base.Dispose(disposing);
        }
    }
}
