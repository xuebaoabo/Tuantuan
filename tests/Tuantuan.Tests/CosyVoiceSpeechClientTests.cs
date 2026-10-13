using System.Buffers.Binary;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Tuantuan.AI;
using Xunit;

namespace Tuantuan.Tests;

public sealed class CosyVoiceSpeechClientTests
{
    private static readonly SpeechSettings TestSettings = new()
    {
        Provider = SpeechProvider.CosyVoice,
        CosyVoiceBaseUrl = "http://127.0.0.1:50000",
        CosyVoiceMode = CosyVoiceMode.Sft,
        CosyVoiceSpeaker = "中文女",
        CosyVoiceSampleRate = 22050
    };
    private static readonly byte[] PcmAudioArray = [0, 0, 255, 127, 0, 128, 255, 255];

    [Fact]
    public async Task GenerateAsync_SftRequest_SendsOfficialFormAndWrapsPcmWithConfiguredSampleRate()
    {
        const string text = "  你好 & Hello+🙂\n  ";
        using var client = new CosyVoiceSpeechClient(new AiClientTests.StubHandler(async (request, token) =>
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("http://127.0.0.1:50000/inference_sft", request.RequestUri!.AbsoluteUri);
            Assert.Null(request.Headers.Authorization);
            Assert.Equal("application/x-www-form-urlencoded", request.Content!.Headers.ContentType!.MediaType);
            string form = await request.Content.ReadAsStringAsync(token);
            Dictionary<string, string> formDictionary = form.Split('&').Select(field => field.Split('=', 2))
                .ToDictionary(field => WebUtility.UrlDecode(field[0]), field => WebUtility.UrlDecode(field[1]));
            Assert.Equal(text, formDictionary["tts_text"]);
            Assert.Equal("中文女", formDictionary["spk_id"]);
            Assert.Equal(2, formDictionary.Count);
            return PcmResponse();
        }));

        byte[] waveAudioArray = await client.GenerateAsync(TestSettings with { CosyVoiceSpeaker = " 中文女 " }, text);

        Assert.Equal("RIFF", Encoding.ASCII.GetString(waveAudioArray, 0, 4));
        Assert.Equal(waveAudioArray.Length - 8, BinaryPrimitives.ReadInt32LittleEndian(waveAudioArray.AsSpan(4)));
        Assert.Equal("WAVEfmt ", Encoding.ASCII.GetString(waveAudioArray, 8, 8));
        Assert.Equal(1, BinaryPrimitives.ReadInt16LittleEndian(waveAudioArray.AsSpan(20)));
        Assert.Equal(1, BinaryPrimitives.ReadInt16LittleEndian(waveAudioArray.AsSpan(22)));
        Assert.Equal(22050, BinaryPrimitives.ReadInt32LittleEndian(waveAudioArray.AsSpan(24)));
        Assert.Equal(44100, BinaryPrimitives.ReadInt32LittleEndian(waveAudioArray.AsSpan(28)));
        Assert.Equal(2, BinaryPrimitives.ReadInt16LittleEndian(waveAudioArray.AsSpan(32)));
        Assert.Equal(16, BinaryPrimitives.ReadInt16LittleEndian(waveAudioArray.AsSpan(34)));
        Assert.Equal("data", Encoding.ASCII.GetString(waveAudioArray, 36, 4));
        Assert.Equal(PcmAudioArray.Length, BinaryPrimitives.ReadInt32LittleEndian(waveAudioArray.AsSpan(40)));
        Assert.Equal(PcmAudioArray, waveAudioArray[44..]);
    }

    [Fact]
    public async Task GenerateAsync_ZeroShotRequest_UploadsReferenceAudioAndPreservesPromptText()
    {
        string path = Path.GetTempFileName();
        byte[] referenceAudioArray = CreateReferenceWave();
        await File.WriteAllBytesAsync(path, referenceAudioArray);
        try
        {
            const string promptText = "You are a helpful assistant.<|endofprompt|>参考录音的原文。\n";
            SpeechSettings settings = TestSettings with
            {
                CosyVoiceMode = CosyVoiceMode.ZeroShot,
                CosyVoicePromptAudioPath = path,
                CosyVoicePromptText = promptText,
                CosyVoiceSampleRate = 24000
            };
            using var client = new CosyVoiceSpeechClient(new AiClientTests.StubHandler(async (request, token) =>
            {
                Assert.Equal("http://127.0.0.1:50000/inference_zero_shot", request.RequestUri!.AbsoluteUri);
                Assert.Null(request.Headers.Authorization);
                var multipart = Assert.IsType<MultipartFormDataContent>(request.Content);
                Dictionary<string, HttpContent> partDictionary = multipart.ToDictionary(part => part.Headers.ContentDisposition!.Name!.Trim('"'));
                Assert.Equal(3, partDictionary.Count);
                Assert.Equal("要朗读的文字。", await partDictionary["tts_text"].ReadAsStringAsync(token));
                Assert.Equal(promptText, await partDictionary["prompt_text"].ReadAsStringAsync(token));
                Assert.Equal("prompt.wav", partDictionary["prompt_wav"].Headers.ContentDisposition!.FileName!.Trim('"'));
                Assert.Equal("audio/wav", partDictionary["prompt_wav"].Headers.ContentType!.MediaType);
                Assert.Equal(referenceAudioArray, await partDictionary["prompt_wav"].ReadAsByteArrayAsync(token));
                return PcmResponse();
            }));

            byte[] waveAudioArray = await client.GenerateAsync(settings, "要朗读的文字。");
            Assert.Equal(24000, BinaryPrimitives.ReadInt32LittleEndian(waveAudioArray.AsSpan(24)));
            Assert.Equal(PcmAudioArray, waveAudioArray[44..]);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData("missing", "读取")]
    [InlineData("invalid", "WAV")]
    [InlineData("oversized", "10 MiB")]
    public async Task GenerateAsync_InvalidReferenceAudio_RejectsBeforeNetworkRequest(string scenario, string expected)
    {
        string path = Path.Combine(Path.GetTempPath(), $"tuantuan-prompt-{Guid.NewGuid():N}.wav");
        if (scenario == "invalid") await File.WriteAllBytesAsync(path, "invalid audio"u8.ToArray());
        if (scenario == "oversized")
        {
            using FileStream stream = File.Create(path);
            stream.SetLength(CosyVoiceSpeechClient.MaximumPromptAudioBytes + 1);
        }
        try
        {
            int calls = 0;
            using var client = new CosyVoiceSpeechClient(new AiClientTests.StubHandler((_, _) =>
            {
                calls++;
                return Task.FromResult(PcmResponse());
            }));
            SpeechSettings settings = TestSettings with
            {
                CosyVoiceMode = CosyVoiceMode.ZeroShot,
                CosyVoicePromptAudioPath = path,
                CosyVoicePromptText = "参考文本"
            };
            AiException exception = await Assert.ThrowsAsync<AiException>(() => client.GenerateAsync(settings, "hello"));
            Assert.Contains(expected, exception.Message);
            Assert.DoesNotContain(path, exception.ToString());
            Assert.Equal(0, calls);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData(" \n ")]
    public async Task GenerateAsync_EmptyText_RejectsBeforeNetworkRequest(string text)
    {
        using var client = new CosyVoiceSpeechClient(new AiClientTests.StubHandler((_, _) => throw new InvalidOperationException("Unexpected request.")));
        await Assert.ThrowsAsync<AiException>(() => client.GenerateAsync(TestSettings, text));
    }

    [Fact]
    public async Task GenerateAsync_OversizedText_RejectsBeforeNetworkRequest()
    {
        using var client = new CosyVoiceSpeechClient(new AiClientTests.StubHandler((_, _) => throw new InvalidOperationException("Unexpected request.")));
        await Assert.ThrowsAsync<AiException>(() => client.GenerateAsync(TestSettings, new string('中', SpeechClient.MaximumInputCharacters + 1)));
    }

    [Theory]
    [InlineData(302, "重定向")]
    [InlineData(404, "不存在")]
    [InlineData(422, "拒绝")]
    [InlineData(500, "模型")]
    public async Task GenerateAsync_ServerError_ReturnsSafeFailureWithoutRetry(int status, string expected)
    {
        int calls = 0;
        using var client = new CosyVoiceSpeechClient(new AiClientTests.StubHandler((_, _) =>
        {
            calls++;
            return Task.FromResult(new HttpResponseMessage((HttpStatusCode)status)
            {
                Content = new StringContent("private text and server traceback")
            });
        }));
        AiException exception = await Assert.ThrowsAsync<AiException>(() => client.GenerateAsync(TestSettings, "private text"));
        Assert.Contains(expected, exception.Message);
        Assert.DoesNotContain("private", exception.ToString());
        Assert.Equal(1, calls);
    }

    [Theory]
    [InlineData("application/json")]
    [InlineData("text/html")]
    [InlineData("audio/wav")]
    public async Task GenerateAsync_UnexpectedContentType_RejectsResponse(string mediaType)
    {
        using var client = new CosyVoiceSpeechClient(new AiClientTests.StubHandler((_, _) =>
        {
            HttpResponseMessage response = PcmResponse();
            response.Content.Headers.ContentType = new MediaTypeHeaderValue(mediaType);
            return Task.FromResult(response);
        }));
        AiException exception = await Assert.ThrowsAsync<AiException>(() => client.GenerateAsync(TestSettings, "hello"));
        Assert.Contains("PCM", exception.Message);
    }

    [Theory]
    [InlineData(0, "空音频")]
    [InlineData(3, "不完整")]
    public async Task GenerateAsync_InvalidPcmLength_RejectsResponse(int length, string expected)
    {
        using var client = new CosyVoiceSpeechClient(new AiClientTests.StubHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[length]) })));
        AiException exception = await Assert.ThrowsAsync<AiException>(() => client.GenerateAsync(TestSettings, "hello"));
        Assert.Contains(expected, exception.Message);
    }

    [Theory]
    [InlineData(33554432, "过大")]
    [InlineData(10, "未完整")]
    public async Task GenerateAsync_InvalidAdvertisedLength_RejectsResponse(int length, string expected)
    {
        using var client = new CosyVoiceSpeechClient(new AiClientTests.StubHandler((_, _) =>
        {
            HttpResponseMessage response = PcmResponse();
            response.Content.Headers.ContentLength = length;
            return Task.FromResult(response);
        }));
        AiException exception = await Assert.ThrowsAsync<AiException>(() => client.GenerateAsync(TestSettings, "hello"));
        Assert.Contains(expected, exception.Message);
    }

    [Fact]
    public async Task GenerateAsync_CancelDuringDownload_StopsAndDisposesStream()
    {
        using var stream = new BlockingStream();
        using var client = new CosyVoiceSpeechClient(new AiClientTests.StubHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(stream) })));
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
        using var client = new CosyVoiceSpeechClient(new AiClientTests.StubHandler((_, _) => throw new InvalidOperationException("Unexpected request.")));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.GenerateAsync(TestSettings, "hello", cancellation.Token));
    }

    private static HttpResponseMessage PcmResponse() => new(HttpStatusCode.OK) { Content = new ByteArrayContent(PcmAudioArray) };

    private static byte[] CreateReferenceWave()
    {
        byte[] waveAudioArray = new byte[48];
        "RIFF"u8.CopyTo(waveAudioArray);
        BinaryPrimitives.WriteInt32LittleEndian(waveAudioArray.AsSpan(4), 40);
        "WAVEfmt "u8.CopyTo(waveAudioArray.AsSpan(8));
        BinaryPrimitives.WriteInt32LittleEndian(waveAudioArray.AsSpan(16), 16);
        BinaryPrimitives.WriteInt16LittleEndian(waveAudioArray.AsSpan(20), 1);
        BinaryPrimitives.WriteInt16LittleEndian(waveAudioArray.AsSpan(22), 1);
        BinaryPrimitives.WriteInt32LittleEndian(waveAudioArray.AsSpan(24), 16000);
        BinaryPrimitives.WriteInt32LittleEndian(waveAudioArray.AsSpan(28), 32000);
        BinaryPrimitives.WriteInt16LittleEndian(waveAudioArray.AsSpan(32), 2);
        BinaryPrimitives.WriteInt16LittleEndian(waveAudioArray.AsSpan(34), 16);
        "data"u8.CopyTo(waveAudioArray.AsSpan(36));
        BinaryPrimitives.WriteInt32LittleEndian(waveAudioArray.AsSpan(40), 4);
        return waveAudioArray;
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
}
