using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Xml.Linq;
using Tuantuan.AI;
using Xunit;

namespace Tuantuan.Tests;

public sealed class AzureSpeechClientTests
{
    private static readonly SpeechSettings TestSettings = new() { AzureProtectedApiKey = AiSecret.Protect("fake-azure-speech-key") };
    private static readonly byte[] AudioBytes = [0x49, 0x44, 0x33, 0x04, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00];
    private static readonly XNamespace SynthesisNamespace = "http://www.w3.org/2001/10/synthesis";

    [Fact]
    public async Task GenerateAsync_ValidRequest_SendsAzureHeadersAndEscapesLiteralText()
    {
        const string text = "  你好\r\nHello 🙂 <audio src=\"https://private.example.test\"/> & 'text'  ";
        SpeechSettings settings = TestSettings with { AzureRegion = "eastasia", AzureVoice = " zh-CN-XiaoxiaoNeural ", Speed = 1.25 };
        using var client = new AzureSpeechClient(new AiClientTests.StubHandler(async (request, token) =>
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("https://eastasia.tts.speech.microsoft.com/cognitiveservices/v1", request.RequestUri!.AbsoluteUri);
            Assert.Equal("fake-azure-speech-key", Assert.Single(request.Headers.GetValues("Ocp-Apim-Subscription-Key")));
            Assert.Null(request.Headers.Authorization);
            Assert.Equal("audio-24khz-48kbitrate-mono-mp3", Assert.Single(request.Headers.GetValues("X-Microsoft-OutputFormat")));
            Assert.Equal("Tuantuan", Assert.Single(request.Headers.UserAgent).Product!.Name);
            Assert.Equal("application/ssml+xml", request.Content!.Headers.ContentType!.MediaType);
            XDocument ssml = XDocument.Parse(await request.Content.ReadAsStringAsync(token), LoadOptions.PreserveWhitespace);
            XElement speak = ssml.Root!;
            Assert.Equal(SynthesisNamespace + "speak", speak.Name);
            Assert.Equal("1.0", (string?)speak.Attribute("version"));
            Assert.Equal("zh-CN", (string?)speak.Attribute(XNamespace.Xml + "lang"));
            XElement voice = Assert.Single(speak.Elements());
            Assert.Equal("zh-CN-XiaoxiaoNeural", (string?)voice.Attribute("name"));
            XElement prosody = Assert.Single(voice.Elements());
            Assert.Equal(SynthesisNamespace + "prosody", prosody.Name);
            Assert.Equal("1.25", (string?)prosody.Attribute("rate"));
            Assert.Equal(text, prosody.Value);
            Assert.Empty(prosody.Elements());
            return AudioResponse(new MemoryStream(AudioBytes));
        }));

        Assert.Equal(AudioBytes, await client.GenerateAsync(settings, text));
    }

    [Theory]
    [InlineData(0.5, "0.5")]
    [InlineData(1, "1")]
    [InlineData(1.25, "1.25")]
    [InlineData(2, "2")]
    public async Task GenerateAsync_EnglishVoiceAndCulture_UsesVoiceLocaleAndInvariantRate(double speed, string expectedRate)
    {
        CultureInfo previousCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
            using var client = new AzureSpeechClient(new AiClientTests.StubHandler(async (request, token) =>
            {
                XDocument ssml = XDocument.Parse(await request.Content!.ReadAsStringAsync(token));
                Assert.Equal("en-US", (string?)ssml.Root!.Attribute(XNamespace.Xml + "lang"));
                Assert.Equal(expectedRate, (string?)ssml.Descendants(SynthesisNamespace + "prosody").Single().Attribute("rate"));
                return AudioResponse(new MemoryStream(AudioBytes));
            }));

            await client.GenerateAsync(TestSettings with { AzureVoice = "en-US-JennyNeural", Speed = speed }, "hello");
        }
        finally
        {
            CultureInfo.CurrentCulture = previousCulture;
        }
    }

    [Fact]
    public async Task GenerateAsync_EmptyOversizedOrInvalidXmlText_DoesNotSendRequest()
    {
        int calls = 0;
        using var client = new AzureSpeechClient(new AiClientTests.StubHandler((_, _) =>
        {
            calls++;
            return Task.FromResult(AudioResponse(new MemoryStream(AudioBytes)));
        }));
        await Assert.ThrowsAsync<AiException>(() => client.GenerateAsync(TestSettings, " \r\n"));
        await Assert.ThrowsAsync<AiException>(() => client.GenerateAsync(TestSettings, new string('中', AzureSpeechClient.MaximumInputCharacters + 1)));
        AiException exception = await Assert.ThrowsAsync<AiException>(() => client.GenerateAsync(TestSettings, "private-text\0"));
        Assert.DoesNotContain("private", exception.ToString());
        await Assert.ThrowsAsync<AiException>(() => client.GenerateAsync(TestSettings, "\ud800"));
        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task GenerateAsync_InputAtLimit_PreservesAllCharacters()
    {
        string text = new('中', AzureSpeechClient.MaximumInputCharacters);
        using var client = new AzureSpeechClient(new AiClientTests.StubHandler(async (request, token) =>
        {
            XDocument ssml = XDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            Assert.Equal(text, ssml.Root!.Value);
            return AudioResponse(new MemoryStream(AudioBytes));
        }));
        Assert.Equal(AudioBytes, await client.GenerateAsync(TestSettings, text));
    }

    [Fact]
    public async Task GenerateAsync_InvalidKeys_DoesNotSendRequest()
    {
        int calls = 0;
        using var client = new AzureSpeechClient(new AiClientTests.StubHandler((_, _) =>
        {
            calls++;
            return Task.FromResult(AudioResponse(new MemoryStream(AudioBytes)));
        }));
        await Assert.ThrowsAsync<AiException>(() => client.GenerateAsync(TestSettings with { AzureProtectedApiKey = "" }, "hello"));
        await Assert.ThrowsAsync<AiException>(() => client.GenerateAsync(TestSettings with { AzureProtectedApiKey = "invalid-base64" }, "hello"));
        AiException exception = await Assert.ThrowsAsync<AiException>(() => client.GenerateAsync(
            TestSettings with { AzureProtectedApiKey = AiSecret.Protect("private-key\nheader") }, "hello"));
        Assert.DoesNotContain("private", exception.ToString());
        Assert.Equal(0, calls);
    }

    [Theory]
    [InlineData(401, "区域不匹配")]
    [InlineData(403, "权限")]
    [InlineData(429, "额度")]
    [InlineData(500, "暂时不可用")]
    [InlineData(307, "重定向")]
    [InlineData(400, "拒绝")]
    public async Task GenerateAsync_HttpFailure_DoesNotRetryOrExposeServerBody(int statusCode, string expected)
    {
        int calls = 0;
        using var client = new AzureSpeechClient(new AiClientTests.StubHandler((_, _) =>
        {
            calls++;
            return Task.FromResult(new HttpResponseMessage((HttpStatusCode)statusCode)
            {
                Content = new StringContent("private-server-body-with-key-and-user-text")
            });
        }));
        AiException exception = await Assert.ThrowsAsync<AiException>(() => client.GenerateAsync(TestSettings, "private-user-text"));
        Assert.Contains(expected, exception.Message);
        Assert.DoesNotContain("private", exception.ToString());
        Assert.Equal(1, calls);
    }

    [Theory]
    [InlineData("application/json")]
    [InlineData("text/html")]
    [InlineData("audio/wav")]
    [InlineData(null)]
    public async Task GenerateAsync_UnexpectedMediaType_RejectsResponse(string? mediaType)
    {
        using var client = new AzureSpeechClient(new AiClientTests.StubHandler((_, _) =>
            Task.FromResult(AudioResponse(new MemoryStream(AudioBytes), mediaType))));
        AiException exception = await Assert.ThrowsAsync<AiException>(() => client.GenerateAsync(TestSettings, "hello"));
        Assert.Contains("MP3", exception.Message);
    }

    [Fact]
    public async Task GenerateAsync_EmptyAudio_RejectsResponse()
    {
        using var client = new AzureSpeechClient(new AiClientTests.StubHandler((_, _) =>
            Task.FromResult(AudioResponse(new RepeatingStream(0)))));
        AiException exception = await Assert.ThrowsAsync<AiException>(() => client.GenerateAsync(TestSettings, "hello"));
        Assert.Contains("空音频", exception.Message);
    }

    [Theory]
    [InlineData(0, "空音频")]
    [InlineData(AzureSpeechClient.MaximumAudioBytes + 1L, "过大")]
    [InlineData(11, "未完整")]
    public async Task GenerateAsync_InvalidContentLength_RejectsResponse(long expectedLength, string expectedMessage)
    {
        using var client = new AzureSpeechClient(new AiClientTests.StubHandler((_, _) =>
        {
            HttpResponseMessage response = AudioResponse(new MemoryStream(AudioBytes));
            response.Content.Headers.ContentLength = expectedLength;
            return Task.FromResult(response);
        }));
        AiException exception = await Assert.ThrowsAsync<AiException>(() => client.GenerateAsync(TestSettings, "hello"));
        Assert.Contains(expectedMessage, exception.Message);
    }

    [Fact]
    public async Task GenerateAsync_OversizedUnknownLengthAudio_StopsReadingAndDisposesStream()
    {
        using var stream = new RepeatingStream(AzureSpeechClient.MaximumAudioBytes + 1);
        using var client = new AzureSpeechClient(new AiClientTests.StubHandler((_, _) => Task.FromResult(AudioResponse(stream))));
        AiException exception = await Assert.ThrowsAsync<AiException>(() => client.GenerateAsync(TestSettings, "hello"));
        Assert.Contains("过大", exception.Message);
        Assert.True(stream.IsDisposed);
    }

    [Fact]
    public async Task GenerateAsync_CancelDuringDownload_StopsAndDisposesStream()
    {
        using var stream = new BlockingStream();
        using var client = new AzureSpeechClient(new AiClientTests.StubHandler((_, _) => Task.FromResult(AudioResponse(stream))));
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
        using var client = new AzureSpeechClient(new AiClientTests.StubHandler((_, _) =>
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
    public async Task GenerateAsync_DownloadTimeout_CancelsAndDisposesStream()
    {
        using var stream = new BlockingStream();
        using var client = new AzureSpeechClient(new AiClientTests.StubHandler((_, _) => Task.FromResult(AudioResponse(stream))));
        using var cancellation = new CancellationTokenSource();
        Task<byte[]> pending = client.GenerateAsync(TestSettings with { TimeoutSeconds = 10 }, "hello", cancellation.Token);
        await stream.HasStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending.WaitAsync(TimeSpan.FromSeconds(15)));
        Assert.False(cancellation.IsCancellationRequested);
        Assert.True(stream.IsDisposed);
    }

    private static HttpResponseMessage AudioResponse(Stream stream, string? mediaType = "audio/mpeg")
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(stream) };
        if (mediaType is not null) response.Content.Headers.ContentType = new MediaTypeHeaderValue(mediaType);
        return response;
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
