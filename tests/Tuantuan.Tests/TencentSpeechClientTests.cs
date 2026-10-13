using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using Tuantuan.AI;
using Xunit;

namespace Tuantuan.Tests;

public sealed class TencentSpeechClientTests
{
    private static readonly SpeechSettings TestSettings = new()
    {
        Provider = SpeechProvider.Tencent,
        Tencent = new SpeechSettings().Tencent with { SecretId = "test-secret-id", ProtectedSecretKey = AiSecret.Protect("test-secret-key") }
    };

    [Fact]
    public void CreateAuthorization_FixedUtf8Fixture_MatchesIndependentTc3Signature()
    {
        // 独立 Python hashlib/hmac 按官方 TC3 规范计算；日期必须为 UTC 2019-02-25。
        const string body = "{\"Text\":\"你好\",\"SessionId\":\"fixture\",\"Codec\":\"wav\"}";
        string authorization = TencentSpeechClient.CreateAuthorization("test-secret-id", "test-secret-key", body, 1551113065);

        Assert.Equal("TC3-HMAC-SHA256 Credential=test-secret-id/2019-02-25/tts/tc3_request, SignedHeaders=content-type;host;x-tc-action, Signature=8cb55d282303982d0a5f23911e582a289f0b221659170f0b9bfdab65e63570f4", authorization);
    }

    [Theory]
    [InlineData(0.6, -2)]
    [InlineData(0.8, -1)]
    [InlineData(1, 0)]
    [InlineData(1.2, 1)]
    [InlineData(1.5, 2)]
    [InlineData(2.5, 6)]
    public async Task GenerateAsync_ValidSettings_SignsActualBodyAndMapsSpeed(double speed, double expectedSpeed)
    {
        byte[] wave = WaveSpeechAudioTests.CreateWave([1, 2]);
        using var client = new TencentSpeechClient(new AiClientTests.StubHandler(async (request, token) =>
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("https://tts.tencentcloudapi.com/", request.RequestUri!.AbsoluteUri);
            Assert.Equal("application/json; charset=utf-8", request.Content!.Headers.ContentType!.ToString());
            Assert.Equal("TextToVoice", Assert.Single(request.Headers.GetValues("X-TC-Action")));
            Assert.Equal("2019-08-23", Assert.Single(request.Headers.GetValues("X-TC-Version")));
            Assert.Equal("ap-guangzhou", Assert.Single(request.Headers.GetValues("X-TC-Region")));
            string bodyText = await request.Content.ReadAsStringAsync(token);
            long timestamp = long.Parse(Assert.Single(request.Headers.GetValues("X-TC-Timestamp")), CultureInfo.InvariantCulture);
            Assert.Equal(TencentSpeechClient.CreateAuthorization("test-secret-id", "test-secret-key", bodyText, timestamp), Assert.Single(request.Headers.GetValues("Authorization")));
            using JsonDocument body = JsonDocument.Parse(bodyText);
            Assert.Equal("你好 & hello", body.RootElement.GetProperty("Text").GetString());
            Assert.Equal(101001, body.RootElement.GetProperty("VoiceType").GetInt32());
            Assert.Equal(2, body.RootElement.GetProperty("PrimaryLanguage").GetInt32());
            Assert.Equal(expectedSpeed, body.RootElement.GetProperty("Speed").GetDouble());
            Assert.Equal("wav", body.RootElement.GetProperty("Codec").GetString());
            Assert.Equal(16000, body.RootElement.GetProperty("SampleRate").GetInt32());
            Assert.True(Guid.TryParse(body.RootElement.GetProperty("SessionId").GetString(), out _));
            return AudioResponse(wave);
        }));

        byte[] audio = await client.GenerateAsync(TestSettings with { Speed = speed, Tencent = TestSettings.Tencent with { Language = "2" } }, "你好 & hello");
        Assert.Equal(wave, audio);
    }

    [Fact]
    public async Task GenerateAsync_LongText_UsesBoundedSegmentsAndDistinctSessionIds()
    {
        var segmentList = new List<string>();
        var sessionIdSet = new HashSet<string>();
        using var client = new TencentSpeechClient(new AiClientTests.StubHandler(async (request, token) =>
        {
            using JsonDocument body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            string text = body.RootElement.GetProperty("Text").GetString()!;
            segmentList.Add(text);
            Assert.InRange(text.Length, 1, 150);
            Assert.InRange(Encoding.UTF8.GetByteCount(text), 1, 450);
            Assert.True(sessionIdSet.Add(body.RootElement.GetProperty("SessionId").GetString()!));
            return AudioResponse(WaveSpeechAudioTests.CreateWave([1, 2]));
        }));
        string text = new string('中', 149) + "🙂" + new string('a', 150);

        byte[] audio = await client.GenerateAsync(TestSettings, text);
        Assert.Equal(text, string.Concat(segmentList));
        Assert.Equal(3, segmentList.Count);
        Assert.Equal(new byte[] { 1, 2, 1, 2, 1, 2 }, audio[44..]);
    }

    [Theory]
    [InlineData("{\"Response\":{\"Audio\":\"not-base64\"}}")]
    [InlineData("{\"Response\":{\"Audio\":\"\"}}")]
    [InlineData("{\"Response\":{\"Audio\":\"bm90IHdhdg==\"}}")]
    [InlineData("{\"Response\":null}")]
    [InlineData("{\"Response\":{\"Error\":{\"Code\":\"AuthFailure.InvalidAuthorization\",\"Message\":\"test-secret-key-private-text\"}}}")]
    public async Task GenerateAsync_InvalidOrFailedResponse_RejectsWithoutLeakingBody(string json)
    {
        int calls = 0;
        using var client = new TencentSpeechClient(new AiClientTests.StubHandler((_, _) =>
        {
            calls++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") });
        }));

        AiException error = await Assert.ThrowsAsync<AiException>(() => client.GenerateAsync(TestSettings, "你好"));
        Assert.DoesNotContain("test-secret-key", error.Message);
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task GenerateAsync_TooLongOrCancelled_DoesNotSendRequests()
    {
        int calls = 0;
        using var client = new TencentSpeechClient(new AiClientTests.StubHandler((_, _) =>
        {
            calls++;
            return Task.FromResult(AudioResponse(WaveSpeechAudioTests.CreateWave([1, 2])));
        }));

        await Assert.ThrowsAsync<AiException>(() => client.GenerateAsync(TestSettings, new string('a', 4097)));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.GenerateAsync(TestSettings, "你好", new CancellationToken(true)));
        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task GenerateAsync_CancelDuringFirstRequest_DoesNotSendNextSegment()
    {
        using var cancellation = new CancellationTokenSource();
        int calls = 0;
        using var client = new TencentSpeechClient(new AiClientTests.StubHandler((_, _) =>
        {
            calls++;
            cancellation.Cancel();
            return Task.FromResult(AudioResponse(WaveSpeechAudioTests.CreateWave([1, 2])));
        }));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.GenerateAsync(TestSettings, new string('中', 151), cancellation.Token));
        Assert.Equal(1, calls);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Redirect)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    public async Task GenerateAsync_HttpFailure_StopsWithoutRetryOrExposingBody(HttpStatusCode status)
    {
        int calls = 0;
        using var client = new TencentSpeechClient(new AiClientTests.StubHandler((_, _) =>
        {
            calls++;
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent("test-secret-key-private-text") });
        }));

        AiException error = await Assert.ThrowsAsync<AiException>(() => client.GenerateAsync(TestSettings, "你好"));
        Assert.DoesNotContain("test-secret-key", error.Message);
        Assert.Equal(1, calls);
    }

    private static HttpResponseMessage AudioResponse(byte[] wave) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(JsonSerializer.Serialize(new { Response = new { Audio = Convert.ToBase64String(wave) } }), Encoding.UTF8, "application/json")
    };
}
