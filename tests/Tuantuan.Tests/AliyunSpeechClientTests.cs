using System.Net;
using System.Text;
using System.Text.Json;
using Tuantuan.AI;
using Xunit;

namespace Tuantuan.Tests;

public sealed class AliyunSpeechClientTests
{
    private const string AudioUrl = "http://dashscope-result-bj.oss-cn-beijing.aliyuncs.com/audio.wav?Signature=fake%2Bsignature&Expires=1900000000";
    private static readonly SpeechSettings TestSettings = new()
    {
        Provider = SpeechProvider.Aliyun,
        Aliyun = new SpeechSettings().Aliyun with { ProtectedApiKey = AiSecret.Protect("fake-aliyun-key") }
    };

    [Theory]
    [InlineData("cn-beijing", "dashscope.aliyuncs.com")]
    [InlineData("ap-southeast-1", "dashscope-intl.aliyuncs.com")]
    public async Task GenerateAsync_OfficialResponse_DownloadsWithTlsAndWithoutKey(string region, string expectedHost)
    {
        int calls = 0;
        byte[] wave = WaveSpeechAudioTests.CreateWave([1, 2]);
        using var client = new AliyunSpeechClient(new AiClientTests.StubHandler(async (request, token) =>
        {
            calls++;
            if (request.Method == HttpMethod.Post)
            {
                Assert.Equal(expectedHost, request.RequestUri!.Host);
                Assert.Equal("/api/v1/services/aigc/multimodal-generation/generation", request.RequestUri.AbsolutePath);
                Assert.Equal("Bearer", request.Headers.Authorization!.Scheme);
                Assert.Equal("fake-aliyun-key", request.Headers.Authorization.Parameter);
                using JsonDocument body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
                Assert.Equal("qwen3-tts-flash", body.RootElement.GetProperty("model").GetString());
                JsonElement input = body.RootElement.GetProperty("input");
                Assert.Equal("Hello <speech> & 你好", input.GetProperty("text").GetString());
                Assert.Equal("Cherry", input.GetProperty("voice").GetString());
                Assert.Equal("Auto", input.GetProperty("language_type").GetString());
                Assert.False(input.TryGetProperty("speed", out _));
                return JsonResponse(new { output = new { audio = new { url = AudioUrl } } });
            }
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal(AudioUrl.Replace("http://", "https://"), request.RequestUri!.AbsoluteUri);
            Assert.Null(request.Headers.Authorization);
            Assert.Empty(request.Headers);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(wave) };
        }));

        byte[] audio = await client.GenerateAsync(TestSettings with { Aliyun = TestSettings.Aliyun with { Region = region } }, "Hello <speech> & 你好");

        Assert.Equal(wave, audio);
        Assert.Equal(2, calls);
    }

    [Theory]
    [InlineData("https://127.0.0.1/audio.wav")]
    [InlineData("https://evil.example/audio.wav")]
    [InlineData("https://dashscope-result-bj.oss-cn-beijing.aliyuncs.com.evil.example/audio.wav")]
    [InlineData("https://bucket.oss-cn-beijing.aliyuncs.com/audio.wav")]
    [InlineData("https://key@dashscope-result-bj.oss-cn-beijing.aliyuncs.com/audio.wav")]
    [InlineData("https://dashscope-result-bj.oss-cn-beijing.aliyuncs.com:444/audio.wav")]
    [InlineData("file:///audio.wav")]
    public async Task GenerateAsync_UntrustedAudioUrl_RejectsBeforeDownload(string url)
    {
        int calls = 0;
        using var client = new AliyunSpeechClient(new AiClientTests.StubHandler((_, _) =>
        {
            calls++;
            return Task.FromResult(JsonResponse(new { output = new { audio = new { url } } }));
        }));

        await Assert.ThrowsAsync<AiException>(() => client.GenerateAsync(TestSettings, "你好"));
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task GenerateAsync_LongText_SendsEachSegmentOnceAndCombinesWav()
    {
        var segmentList = new List<string>();
        int downloads = 0;
        using var client = new AliyunSpeechClient(new AiClientTests.StubHandler(async (request, token) =>
        {
            if (request.Method == HttpMethod.Post)
            {
                using JsonDocument document = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
                segmentList.Add(document.RootElement.GetProperty("input").GetProperty("text").GetString()!);
                return JsonResponse(new { output = new { audio = new { url = AudioUrl } } });
            }
            downloads++;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(WaveSpeechAudioTests.CreateWave([1, 2], 24000)) };
        }));
        string text = new string('中', 599) + "🙂" + new string('a', 600);

        byte[] audio = await client.GenerateAsync(TestSettings, text);

        Assert.Equal(text, string.Concat(segmentList));
        Assert.All(segmentList, segment => Assert.InRange(segment.Length, 1, 600));
        Assert.Equal(3, downloads);
        Assert.Equal(new byte[] { 1, 2, 1, 2, 1, 2 }, audio[44..]);
    }

    [Fact]
    public async Task GenerateAsync_ApiError_DoesNotLeakBodyOrRetry()
    {
        int calls = 0;
        using var client = new AliyunSpeechClient(new AiClientTests.StubHandler((_, _) =>
        {
            calls++;
            return Task.FromResult(JsonResponse(new { code = "InvalidApiKey", message = "fake-aliyun-key-private-text" }));
        }));

        AiException error = await Assert.ThrowsAsync<AiException>(() => client.GenerateAsync(TestSettings, "你好"));
        Assert.DoesNotContain("fake-aliyun-key", error.Message);
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task GenerateAsync_DownloadRedirect_StopsWithoutFollowing()
    {
        int calls = 0;
        using var client = new AliyunSpeechClient(new AiClientTests.StubHandler((request, _) =>
        {
            calls++;
            return Task.FromResult(request.Method == HttpMethod.Post
                ? JsonResponse(new { output = new { audio = new { url = AudioUrl } } })
                : new HttpResponseMessage(HttpStatusCode.Redirect));
        }));

        await Assert.ThrowsAsync<AiException>(() => client.GenerateAsync(TestSettings, "你好"));
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task GenerateAsync_CancelAfterDownload_DoesNotRequestNextSegment()
    {
        using var cancellation = new CancellationTokenSource();
        int calls = 0;
        using var client = new AliyunSpeechClient(new AiClientTests.StubHandler((request, _) =>
        {
            calls++;
            if (request.Method == HttpMethod.Post) return Task.FromResult(JsonResponse(new { output = new { audio = new { url = AudioUrl } } }));
            cancellation.Cancel();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(WaveSpeechAudioTests.CreateWave([1, 2])) });
        }));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.GenerateAsync(TestSettings, new string('中', 601), cancellation.Token));
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task GenerateAsync_OversizeAudioHeader_RejectsBeforeReadingBody()
    {
        using var client = new AliyunSpeechClient(new AiClientTests.StubHandler((request, _) =>
        {
            if (request.Method == HttpMethod.Post) return Task.FromResult(JsonResponse(new { output = new { audio = new { url = AudioUrl } } }));
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([1, 2]) };
            response.Content.Headers.ContentLength = SpeechClient.MaximumAudioBytes + 1L;
            return Task.FromResult(response);
        }));

        AiException error = await Assert.ThrowsAsync<AiException>(() => client.GenerateAsync(TestSettings, "你好"));
        Assert.Contains("过大", error.Message);
    }

    [Fact]
    public async Task GenerateAsync_TooLongOrCancelled_DoesNotSendRequests()
    {
        int calls = 0;
        using var client = new AliyunSpeechClient(new AiClientTests.StubHandler((_, _) =>
        {
            calls++;
            return Task.FromResult(JsonResponse(new { }));
        }));

        await Assert.ThrowsAsync<AiException>(() => client.GenerateAsync(TestSettings, new string('a', 4097)));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.GenerateAsync(TestSettings, "你好", new CancellationToken(true)));
        Assert.Equal(0, calls);
    }

    private static HttpResponseMessage JsonResponse(object body) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json")
    };
}
