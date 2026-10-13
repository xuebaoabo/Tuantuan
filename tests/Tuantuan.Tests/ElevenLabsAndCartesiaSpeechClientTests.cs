using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Tuantuan.AI;
using Xunit;

namespace Tuantuan.Tests;

public sealed class ElevenLabsAndCartesiaSpeechClientTests
{
    private static readonly byte[] AudioBytes = [0x49, 0x44, 0x33, 0x04, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00];
    private static readonly SpeechSettings TestSettings = new()
    {
        ElevenLabs = new CloudSpeechProfile
        {
            Model = "eleven_multilingual_v2", Voice = "JBFqnCBsd6RMkjVDRZzb", ProtectedApiKey = AiSecret.Protect("fake-eleven-key")
        },
        Cartesia = new CloudSpeechProfile
        {
            Model = "sonic-3.6", Voice = "db6b0ed5-d5d3-463d-ae85-518a07d3c2b4", ProtectedApiKey = AiSecret.Protect("fake-cartesia-key")
        }
    };

    [Fact]
    public async Task ElevenLabs_ValidRequest_UsesVoicePathApiKeyAndSupportedSpeed()
    {
        const string text = "  中文与 English <tag> & 🙂\r\n  ";
        using var handler = new AiClientTests.StubHandler(async (request, token) =>
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("https://api.elevenlabs.io/v1/text-to-speech/JBFqnCBsd6RMkjVDRZzb?output_format=mp3_44100_128", request.RequestUri!.AbsoluteUri);
            Assert.Equal("fake-eleven-key", Assert.Single(request.Headers.GetValues("xi-api-key")));
            Assert.Null(request.Headers.Authorization);
            Assert.Equal("application/json", request.Content!.Headers.ContentType!.MediaType);
            using JsonDocument body = JsonDocument.Parse(await request.Content.ReadAsStringAsync(token));
            Assert.Equal(text, body.RootElement.GetProperty("text").GetString());
            Assert.Equal("eleven_multilingual_v2", body.RootElement.GetProperty("model_id").GetString());
            Assert.Equal(1.1, body.RootElement.GetProperty("voice_settings").GetProperty("speed").GetDouble());
            Assert.False(body.RootElement.TryGetProperty("language_code", out _));
            return AudioResponse();
        });
        Assert.Equal(AudioBytes, await GenerateAsync(false, handler, TestSettings with { Speed = 1.1 }, text));
    }

    [Theory]
    [InlineData("eleven_v3")]
    [InlineData("eleven_v4")]
    [InlineData("eleven_v4_turbo")]
    [InlineData("future-model")]
    public async Task ElevenLabs_ModelWithoutConfirmedSpeed_OmitsUnsupportedSettings(string model)
    {
        using var handler = new AiClientTests.StubHandler(async (request, token) =>
        {
            using JsonDocument body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            Assert.Equal(model, body.RootElement.GetProperty("model_id").GetString());
            Assert.False(body.RootElement.TryGetProperty("voice_settings", out _));
            return AudioResponse();
        });
        SpeechSettings settings = TestSettings with { ElevenLabs = TestSettings.ElevenLabs with { Model = model } };
        Assert.Equal(AudioBytes, await GenerateAsync(false, handler, settings, "hello"));
        await Assert.ThrowsAsync<AiException>(() => GenerateAsync(false, handler, settings with { Speed = 1.1 }, "hello"));
    }

    [Theory]
    [InlineData("../private")]
    [InlineData("voice?key=private")]
    [InlineData("voice#private")]
    [InlineData("https://private.example")]
    [InlineData("voice%2fprivate")]
    public async Task ElevenLabs_UnsafeVoicePath_RejectsBeforeSending(string voice)
    {
        using var handler = new AiClientTests.StubHandler((_, _) => throw new InvalidOperationException("must not send"));
        SpeechSettings settings = TestSettings with { ElevenLabs = TestSettings.ElevenLabs with { Voice = voice } };
        AiException error = await Assert.ThrowsAsync<AiException>(() => GenerateAsync(false, handler, settings, "hello"));
        Assert.DoesNotContain("private", error.ToString());
    }

    [Theory]
    [InlineData("", false)]
    [InlineData("zh", true)]
    public async Task Cartesia_ValidRequest_UsesCurrentVersionAndNativeMp3Payload(string language, bool hasLanguage)
    {
        CultureInfo previousCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
            using var handler = new AiClientTests.StubHandler(async (request, token) =>
            {
                Assert.Equal(HttpMethod.Post, request.Method);
                Assert.Equal("https://api.cartesia.ai/tts/bytes", request.RequestUri!.AbsoluteUri);
                Assert.Equal("Bearer", request.Headers.Authorization!.Scheme);
                Assert.Equal("fake-cartesia-key", request.Headers.Authorization.Parameter);
                Assert.Equal("2026-08-14", Assert.Single(request.Headers.GetValues("Cartesia-Version")));
                Assert.Equal("audio/mpeg", Assert.Single(request.Headers.Accept).MediaType);
                using JsonDocument body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
                JsonElement payload = body.RootElement;
                Assert.Equal("  你好 English 🙂  ", payload.GetProperty("transcript").GetString());
                Assert.Equal("sonic-3.6", payload.GetProperty("model_id").GetString());
                Assert.Equal("db6b0ed5-d5d3-463d-ae85-518a07d3c2b4", payload.GetProperty("voice").GetString());
                Assert.Equal("mp3", payload.GetProperty("output_format").GetProperty("container").GetString());
                Assert.Equal(44100, payload.GetProperty("output_format").GetProperty("sample_rate").GetInt32());
                Assert.Equal(128000, payload.GetProperty("output_format").GetProperty("bit_rate").GetInt32());
                Assert.Equal(1.25, payload.GetProperty("generation_config").GetProperty("speed").GetDouble());
                Assert.Equal(hasLanguage, payload.TryGetProperty("language", out JsonElement requestedLanguage));
                if (hasLanguage) Assert.Equal(language, requestedLanguage.GetString());
                Assert.False(payload.TryGetProperty("locale", out _));
                return AudioResponse();
            });
            SpeechSettings settings = TestSettings with { Speed = 1.25, Cartesia = TestSettings.Cartesia with { Language = language } };
            Assert.Equal(AudioBytes, await GenerateAsync(true, handler, settings, "  你好 English 🙂  "));
        }
        finally { CultureInfo.CurrentCulture = previousCulture; }
    }

    [Theory]
    [InlineData("sonic-2")]
    [InlineData("sonic-turbo")]
    [InlineData("unknown-model")]
    public async Task Cartesia_UnsupportedModel_RejectsBeforeSending(string model)
    {
        using var handler = new AiClientTests.StubHandler((_, _) => throw new InvalidOperationException("must not send"));
        SpeechSettings settings = TestSettings with { Cartesia = TestSettings.Cartesia with { Model = model } };
        await Assert.ThrowsAsync<AiException>(() => GenerateAsync(true, handler, settings, "hello"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GenerateAsync_InvalidInputOrSecret_DoesNotSend(bool isCartesia)
    {
        using var handler = new AiClientTests.StubHandler((_, _) => throw new InvalidOperationException("must not send"));
        await Assert.ThrowsAsync<AiException>(() => GenerateAsync(isCartesia, handler, TestSettings, " \r\n"));
        await Assert.ThrowsAsync<AiException>(() => GenerateAsync(isCartesia, handler, TestSettings, new string('中', 4097)));
        foreach (string secret in new[] { "", "invalid-base64", AiSecret.Protect("private\nkey") })
        {
            SpeechSettings settings = TestSettings with
            {
                ElevenLabs = TestSettings.ElevenLabs with { ProtectedApiKey = secret },
                Cartesia = TestSettings.Cartesia with { ProtectedApiKey = secret }
            };
            AiException error = await Assert.ThrowsAsync<AiException>(() => GenerateAsync(isCartesia, handler, settings, "hello"));
            Assert.DoesNotContain("private", error.ToString());
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GenerateAsync_InputAtLimit_PreservesEntireText(bool isCartesia)
    {
        string text = new('中', 4096);
        using var handler = new AiClientTests.StubHandler(async (request, token) =>
        {
            using JsonDocument body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            Assert.Equal(text, body.RootElement.GetProperty(isCartesia ? "transcript" : "text").GetString());
            return AudioResponse();
        });
        Assert.Equal(AudioBytes, await GenerateAsync(isCartesia, handler, TestSettings, text));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GenerateAsync_HttpFailure_NeverRetriesOrExposesBody(bool isCartesia)
    {
        foreach (int status in new[] { 400, 401, 403, 429, 500, 307 })
        {
            int calls = 0;
            using var handler = new AiClientTests.StubHandler((_, _) =>
            {
                calls++;
                return Task.FromResult(new HttpResponseMessage((HttpStatusCode)status)
                {
                    Content = new StringContent("private key and private user text")
                });
            });
            AiException error = await Assert.ThrowsAsync<AiException>(() => GenerateAsync(isCartesia, handler, TestSettings, "private text"));
            Assert.DoesNotContain("private", error.ToString());
            Assert.Equal(1, calls);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GenerateAsync_UnexpectedMediaOrInvalidLength_RejectsResponse(bool isCartesia)
    {
        foreach (string? mediaType in new[] { "application/json", "text/html", "audio/wav", null })
        {
            using var handler = new AiClientTests.StubHandler((_, _) => Task.FromResult(AudioResponse(mediaType: mediaType)));
            await Assert.ThrowsAsync<AiException>(() => GenerateAsync(isCartesia, handler, TestSettings, "hello"));
        }
        foreach (long length in new[] { 0L, 11L, SpeechClient.MaximumAudioBytes + 1L })
        {
            using var handler = new AiClientTests.StubHandler((_, _) =>
            {
                HttpResponseMessage response = AudioResponse();
                response.Content.Headers.ContentLength = length;
                return Task.FromResult(response);
            });
            await Assert.ThrowsAsync<AiException>(() => GenerateAsync(isCartesia, handler, TestSettings, "hello"));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GenerateAsync_CancelBeforeRequest_DoesNotSend(bool isCartesia)
    {
        using var handler = new AiClientTests.StubHandler((_, _) => throw new InvalidOperationException("must not send"));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => GenerateAsync(isCartesia, handler, TestSettings, "hello", cancellation.Token));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GenerateAsync_CancelDownload_DisposesStream(bool isCartesia)
    {
        using var stream = new BlockingAudioStream();
        using var handler = new AiClientTests.StubHandler((_, _) => Task.FromResult(AudioResponse(stream)));
        using var cancellation = new CancellationTokenSource();
        Task<byte[]> pending = GenerateAsync(isCartesia, handler, TestSettings, "hello", cancellation.Token);
        await stream.HasStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        Assert.True(stream.IsDisposed);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GenerateAsync_DownloadTimeout_CancelsWithoutCancellingCaller(bool isCartesia)
    {
        using var stream = new BlockingAudioStream();
        using var handler = new AiClientTests.StubHandler((_, _) => Task.FromResult(AudioResponse(stream)));
        using var cancellation = new CancellationTokenSource();
        Task<byte[]> pending = GenerateAsync(isCartesia, handler, TestSettings with { TimeoutSeconds = 10 }, "hello", cancellation.Token);
        await stream.HasStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending.WaitAsync(TimeSpan.FromSeconds(15)));
        Assert.False(cancellation.IsCancellationRequested);
        Assert.True(stream.IsDisposed);
    }

    private static async Task<byte[]> GenerateAsync(
        bool isCartesia, HttpMessageHandler handler, SpeechSettings settings, string text, CancellationToken cancellationToken = default)
    {
        if (isCartesia)
        {
            using var client = new CartesiaSpeechClient(handler);
            return await client.GenerateAsync(settings, text, cancellationToken);
        }
        using var elevenClient = new ElevenLabsSpeechClient(handler);
        return await elevenClient.GenerateAsync(settings, text, cancellationToken);
    }

    private static HttpResponseMessage AudioResponse(Stream? stream = null, string? mediaType = "audio/mpeg")
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(stream ?? new MemoryStream(AudioBytes)) };
        if (mediaType is not null) response.Content.Headers.ContentType = new MediaTypeHeaderValue(mediaType);
        return response;
    }

    private sealed class BlockingAudioStream : MemoryStream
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
