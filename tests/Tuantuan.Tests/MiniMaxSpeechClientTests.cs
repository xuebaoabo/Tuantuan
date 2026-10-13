using System.Net;
using System.Text;
using System.Text.Json;
using Tuantuan.AI;
using Xunit;

namespace Tuantuan.Tests;

/// <summary>用模拟 HTTP 验证 MiniMax 十六进制音频、业务状态、独立凭据和完整性校验。</summary>
public sealed class MiniMaxSpeechClientTests
{
    private const string ValidResponse = "{\"base_resp\":{\"status_code\":0},\"data\":{\"status\":2,\"audio\":\"494433040000\"}}";

    [Fact]
    public async Task GenerateAsync_UsesOfficialHostAndHexOutputWithoutOtherCredentials()
    {
        using var handler = new AiClientTests.StubHandler(async (request, cancellationToken) =>
        {
            Assert.Equal("https://api.minimax.cn/v1/t2a_v2", request.RequestUri!.AbsoluteUri);
            Assert.Equal("Bearer", request.Headers.Authorization!.Scheme);
            Assert.Equal("test-minimax-key", request.Headers.Authorization.Parameter);
            Assert.False(request.Headers.Contains("X-Api-Key"));
            string body = await request.Content!.ReadAsStringAsync(cancellationToken);
            Assert.DoesNotContain("key", body);
            using JsonDocument document = JsonDocument.Parse(body);
            JsonElement root = document.RootElement;
            Assert.Equal("speech-2.8-hd", root.GetProperty("model").GetString());
            Assert.Equal("中文，English！", root.GetProperty("text").GetString());
            Assert.False(root.GetProperty("stream").GetBoolean());
            Assert.Equal("hex", root.GetProperty("output_format").GetString());
            Assert.Equal("female-shaonv", root.GetProperty("voice_setting").GetProperty("voice_id").GetString());
            Assert.Equal(1.25, root.GetProperty("voice_setting").GetProperty("speed").GetDouble());
            Assert.Equal("mp3", root.GetProperty("audio_setting").GetProperty("format").GetString());
            return CreateResponse(ValidResponse);
        });
        using var client = new MiniMaxSpeechClient(handler);
        Assert.Equal(new byte[] { 0x49, 0x44, 0x33, 4, 0, 0 }, await client.GenerateAsync(CreateSettings() with
        {
            Speed = 1.25, ProtectedApiKey = "unreadable-other-key"
        }, "中文，English！"));
    }

    [Theory]
    [InlineData("{\"base_resp\":{\"status_code\":1004,\"status_msg\":\"private-key\"},\"data\":null}")]
    [InlineData("{\"base_resp\":{\"status_code\":\"private-key\"}}")]
    [InlineData("{\"data\":{\"status\":2,\"audio\":\"494433\"}}")]
    [InlineData("{\"base_resp\":{\"status_code\":0},\"data\":{\"status\":1,\"audio\":\"494433\"}}")]
    [InlineData("{\"base_resp\":{\"status_code\":0},\"data\":{\"audio\":\"494433\"}}")]
    [InlineData("{\"base_resp\":{\"status_code\":0},\"data\":{\"status\":2,\"audio\":\"https://private.example.test/audio.mp3\"}}")]
    [InlineData("{\"base_resp\":{\"status_code\":0},\"data\":{\"status\":2,\"audio\":\"494\"}}")]
    [InlineData("{\"base_resp\":{\"status_code\":0},\"data\":{\"status\":2,\"audio\":\"\"}}")]
    [InlineData("{\"base_resp\":{\"status_code\":0},\"data\":{\"status\":2,\"audio\":null}}")]
    [InlineData("{\"base_resp\":{\"status_code\":0},\"data\":{\"status\":2,\"audio\":\"SUQz\"}}")]
    [InlineData("{\"base_resp\":{\"status_code\":0},\"data\":null}")]
    [InlineData("{\"base_resp\":null}")]
    [InlineData("null")]
    [InlineData("{\"private-key\":")]
    public async Task GenerateAsync_InvalidOrFailedResponse_RejectsWithoutSensitiveDetails(string body)
    {
        int count = 0;
        using var handler = new AiClientTests.StubHandler((_, _) =>
        {
            count++;
            return Task.FromResult(CreateResponse(body));
        });
        using var client = new MiniMaxSpeechClient(handler);
        AiException exception = await Assert.ThrowsAsync<AiException>(() => client.GenerateAsync(CreateSettings(), "private-user-text"));
        Assert.DoesNotContain("private", exception.ToString());
        Assert.Equal(1, count);
    }

    [Theory]
    [InlineData("{\"audio_format\":\"wav\"}")]
    [InlineData("{\"audio_size\":7}")]
    [InlineData("{\"audio_size\":\"6\"}")]
    [InlineData("[]")]
    public async Task GenerateAsync_InconsistentAudioMetadata_Rejects(string details)
    {
        string body = ValidResponse[..^1] + ",\"extra_info\":" + details + "}";
        using var handler = new AiClientTests.StubHandler((_, _) => Task.FromResult(CreateResponse(body)));
        using var client = new MiniMaxSpeechClient(handler);
        await Assert.ThrowsAsync<AiException>(() => client.GenerateAsync(CreateSettings(), "测试"));
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Redirect)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    public async Task GenerateAsync_HttpFailure_DoesNotRetryOrLeakResponse(HttpStatusCode status)
    {
        int count = 0;
        using var handler = new AiClientTests.StubHandler((_, _) =>
        {
            count++;
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent("private-key") });
        });
        using var client = new MiniMaxSpeechClient(handler);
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
            HttpResponseMessage response = CreateResponse(ValidResponse);
            response.Content.Headers.ContentLength = length;
            return Task.FromResult(response);
        });
        using var client = new MiniMaxSpeechClient(handler);
        await Assert.ThrowsAsync<AiException>(() => client.GenerateAsync(CreateSettings(), "测试"));
    }

    [Fact]
    public async Task GenerateAsync_InvalidInputOrAlreadyCancelled_DoesNotSendRequest()
    {
        int count = 0;
        using var handler = new AiClientTests.StubHandler((_, _) =>
        {
            count++;
            return Task.FromResult(CreateResponse(ValidResponse));
        });
        using var client = new MiniMaxSpeechClient(handler);
        await Assert.ThrowsAsync<AiException>(() => client.GenerateAsync(CreateSettings(), new string('字', 4097)));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.GenerateAsync(CreateSettings(), "测试", new CancellationToken(true)));
        Assert.Equal(0, count);
    }

    private static SpeechSettings CreateSettings() => new()
    {
        Provider = SpeechProvider.MiniMax,
        MiniMax = new CloudSpeechProfile
        {
            Model = "speech-2.8-hd", Voice = "female-shaonv", ProtectedApiKey = AiSecret.Protect("test-minimax-key")
        }
    };

    private static HttpResponseMessage CreateResponse(string body) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(body, Encoding.UTF8, "application/json")
    };
}
