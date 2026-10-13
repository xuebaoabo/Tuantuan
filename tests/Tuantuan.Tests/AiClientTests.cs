using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using Tuantuan.AI;
using Xunit;

namespace Tuantuan.Tests;

public sealed class AiClientTests
{
    internal static AiSettings LocalSettings => new() { Provider = AiProvider.Local, Local = new AiEndpoint { BaseUrl = "http://127.0.0.1:11434/v1", Model = "test-local" } };
    internal const string SuccessfulStream = "data: {\"choices\":[{\"delta\":{\"content\":\"你好\\nworld\"},\"finish_reason\":null}]}\n\ndata: {\"choices\":[{\"delta\":{},\"finish_reason\":\"stop\"}]}\n\ndata: [DONE]\n\n";

    [Fact]
    public async Task StreamReplyAsync_CloudRequest_UsesChosenEndpointAndProtectedKey()
    {
        var settings = new AiSettings { Cloud = new AiEndpoint { BaseUrl = "https://api.deepseek.com/", Model = "deepseek-flash", ProtectedApiKey = AiSecret.Protect("fake-key-for-unit-test") } };
        var handler = new StubHandler(async (request, token) =>
        {
            Assert.Equal("https://api.deepseek.com/chat/completions", request.RequestUri!.AbsoluteUri);
            Assert.Equal("Bearer", request.Headers.Authorization!.Scheme);
            Assert.Equal("fake-key-for-unit-test", request.Headers.Authorization.Parameter);
            using JsonDocument payload = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            Assert.Equal("deepseek-flash", payload.RootElement.GetProperty("model").GetString());
            Assert.True(payload.RootElement.GetProperty("stream").GetBoolean());
            Assert.Equal("disabled", payload.RootElement.GetProperty("thinking").GetProperty("type").GetString());
            Assert.Equal(2048, payload.RootElement.GetProperty("max_tokens").GetInt32());
            Assert.Equal("test", payload.RootElement.GetProperty("messages")[0].GetProperty("content").GetString());
            return EventResponse(SuccessfulStream);
        });
        using var client = new AiClient(handler);
        Assert.Equal("你好\nworld", await ReadAllAsync(client, settings));
        Assert.DoesNotContain("fake-key-for-unit-test", JsonSerializer.Serialize(settings));
    }

    [Fact]
    public async Task StreamReplyAsync_LocalRequest_DoesNotSendCloudKeyOrDeepSeekFields()
    {
        var handler = new StubHandler(async (request, token) =>
        {
            Assert.Equal("http://127.0.0.1:11434/v1/chat/completions", request.RequestUri!.AbsoluteUri);
            Assert.Null(request.Headers.Authorization);
            string body = await request.Content!.ReadAsStringAsync(token);
            Assert.DoesNotContain("thinking", body);
            Assert.DoesNotContain("cloud-secret", body);
            return EventResponse(SuccessfulStream);
        });
        using var client = new AiClient(handler);
        AiSettings settings = LocalSettings with { Cloud = new AiEndpoint { ProtectedApiKey = AiSecret.Protect("cloud-secret") } };
        Assert.Equal("你好\nworld", await ReadAllAsync(client, settings));
    }

    [Theory]
    [InlineData("http://example.com/v1", false)]
    [InlineData("https://user:password@example.com", false)]
    [InlineData("https://example.com?key=secret", false)]
    [InlineData("https://example.com#fragment", false)]
    [InlineData("http://192.168.1.2:11434/v1", true)]
    [InlineData("https://api.deepseek.com", true)]
    [InlineData("file:///C:/data", true)]
    public void Validate_UnsafeAddress_RejectsBeforeSending(string address, bool isLocal)
    {
        var endpoint = new AiEndpoint { BaseUrl = address, Model = "test" };
        var settings = new AiSettings { Provider = isLocal ? AiProvider.Local : AiProvider.Cloud, Local = endpoint, Cloud = endpoint };
        Assert.Throws<AiException>(() => settings.Validate(false));
    }

    [Theory]
    [InlineData("http://localhost:11434/v1/", "http://localhost:11434/v1/chat/completions")]
    [InlineData("http://[::1]:1234/v1", "http://[::1]:1234/v1/chat/completions")]
    [InlineData("http://127.0.0.1:1234/v1/chat/completions", "http://127.0.0.1:1234/v1/chat/completions")]
    public void GetCompletionUri_LocalCompatibility_PreservesBasePath(string address, string expected)
    {
        AiSettings settings = LocalSettings with { Local = LocalSettings.Local with { BaseUrl = address } };
        Assert.Equal(expected, settings.GetCompletionUri().AbsoluteUri);
    }

    [Theory]
    [InlineData(401, "权限")]
    [InlineData(402, "余额")]
    [InlineData(404, "不存在")]
    [InlineData(429, "频繁")]
    [InlineData(500, "暂时不可用")]
    [InlineData(307, "重定向")]
    public async Task StreamReplyAsync_HttpFailure_ReportsSafeErrorWithoutRetry(int statusCode, string expected)
    {
        int calls = 0;
        using var client = new AiClient(new StubHandler((_, _) =>
        {
            calls++;
            return Task.FromResult(new HttpResponseMessage((HttpStatusCode)statusCode) { Content = new StringContent("secret-response-with-private-data") });
        }));
        AiException error = await Assert.ThrowsAsync<AiException>(() => ReadAllAsync(client, LocalSettings));
        Assert.Contains(expected, error.Message);
        Assert.DoesNotContain("private", error.ToString());
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task StreamReplyAsync_MultilineEventsAndSplitUtf8_PreservesText()
    {
        string events = ": heartbeat\r\n\r\ndata: {\"choices\":\r\ndata: [{\"delta\":{\"content\":\"中文🙂\"},\"finish_reason\":null}]}\r\n\r\n" +
            "data: {\"choices\":[{\"delta\":{},\"finish_reason\":\"stop\"}]}\r\n\r\ndata: {\"choices\":[],\"usage\":{}}\r\n\r\ndata: [DONE]";
        using var client = new AiClient(new StubHandler((_, _) => Task.FromResult(EventResponse(new OneByteStream(Encoding.UTF8.GetBytes(events))))));
        Assert.Equal("中文🙂", await ReadAllAsync(client, LocalSettings));
    }

    [Theory]
    [InlineData("data: {\"choices\":[{\"delta\":{\"content\":\"partial\"}}]}\n\n", "partial")]
    [InlineData("data: {\"choices\":[{\"delta\":{\"content\":\"partial\"}}]}\n\ndata: [DONE]\n\n", "partial")]
    [InlineData("data: {\"choices\":[{\"delta\":{\"content\":\"partial\"}}]}\n\ndata: {\"error\":\"private\"}\n\n", "partial")]
    [InlineData("data: {\"choices\":[{\"delta\":{},\"finish_reason\":\"stop\"}]}\n\ndata: [DONE]\n\n", "")]
    [InlineData("data: {\"choices\":[{\"delta\":{\"content\":\"partial\"},\"finish_reason\":\"length\"}]}\n\n", "partial")]
    public async Task StreamReplyAsync_IncompleteOrEmptyResponse_DoesNotReportSuccess(string stream, string expectedPartial)
    {
        using var client = new AiClient(new StubHandler((_, _) => Task.FromResult(EventResponse(stream))));
        var text = new StringBuilder();
        await Assert.ThrowsAsync<AiException>(async () =>
        {
            await foreach (string delta in client.StreamReplyAsync(LocalSettings, [new AiMessage("user", "test")])) text.Append(delta);
        });
        Assert.Equal(expectedPartial, text.ToString());
    }

    [Fact]
    public async Task StreamReplyAsync_CancelDuringStream_ReleasesGlobalRequestSlot()
    {
        int calls = 0;
        var blockingStream = new BlockingStream();
        using var client = new AiClient(new StubHandler((_, _) => Task.FromResult(++calls == 1 ? EventResponse(blockingStream) : EventResponse(SuccessfulStream))));
        using var cancellation = new CancellationTokenSource();
        Task<string> first = ReadAllAsync(client, LocalSettings, cancellation.Token);
        await blockingStream.HasStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        AiException busy = await Assert.ThrowsAsync<AiException>(() => ReadAllAsync(client, LocalSettings));
        Assert.Contains("另一个", busy.Message);
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        Assert.Equal("你好\nworld", await ReadAllAsync(client, LocalSettings));
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task StreamReplyAsync_OversizedLine_StopsBoundedReader()
    {
        using var client = new AiClient(new StubHandler((_, _) => Task.FromResult(EventResponse("data: " + new string('a', 300000)))));
        AiException error = await Assert.ThrowsAsync<AiException>(() => ReadAllAsync(client, LocalSettings));
        Assert.Contains("过大", error.Message);
    }

    [Fact]
    public void Secret_ProtectedValue_RoundTripsAndRejectsCorruptCiphertext()
    {
        string encrypted = AiSecret.Protect("test-key");
        Assert.NotEqual("test-key", encrypted);
        Assert.Equal("test-key", AiSecret.Unprotect(encrypted));
        Assert.Throws<AiException>(() => AiSecret.Unprotect("not-base64"));
    }

    [Fact]
    public void BuildMessages_ChatBudget_DropsOldCompletePairsAndIncompleteReplies()
    {
        var state = new ChatState { TurnList = [
            new ChatTurn { UserText = new string('x', 1100), AssistantText = "old", IsComplete = true },
            new ChatTurn { UserText = "failed", AssistantText = "partial", IsComplete = false },
            new ChatTurn { UserText = "recent", AssistantText = "answer", IsComplete = true }] };
        IReadOnlyList<AiMessage> messages = state.BuildMessages("new", 1000);
        Assert.Equal(new[] { "system", "user", "assistant", "user" }, messages.Select(message => message.Role));
        Assert.Equal(new[] { "recent", "answer", "new" }, messages.Skip(1).Select(message => message.Content));
        Assert.Throws<AiException>(() => state.BuildMessages(new string('x', 8001), 64000));
        Assert.Throws<AiException>(() => state.BuildMessages(new string('x', 1000), 1000));
    }

    [Fact]
    public void BuildMessages_Translation_ContainsOnlySourceAndLanguageInstruction()
    {
        var state = new TranslationState { SourceText = "第一行\nsecond line", SourceLanguage = "自动检测", TargetLanguage = "英语" };
        IReadOnlyList<AiMessage> messages = state.BuildMessages(12000);
        Assert.Equal(2, messages.Count);
        Assert.Contains("英语", messages[0].Content);
        Assert.Equal(state.SourceText, messages[1].Content);
        Assert.Throws<AiException>(() => (state with { TargetLanguage = "不合法语言" }).BuildMessages(12000));
    }

    internal static async Task<string> ReadAllAsync(AiClient client, AiSettings settings, CancellationToken cancellationToken = default)
    {
        var text = new StringBuilder();
        await foreach (string delta in client.StreamReplyAsync(settings, [new AiMessage("user", "test")], cancellationToken)) text.Append(delta);
        return text.ToString();
    }

    internal static HttpResponseMessage EventResponse(string payload) => EventResponse(new MemoryStream(Encoding.UTF8.GetBytes(payload)));
    internal static HttpResponseMessage EventResponse(Stream stream)
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(stream) };
        response.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("text/event-stream");
        return response;
    }

    internal sealed class StubHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => send(request, cancellationToken);
    }

    private sealed class OneByteStream(byte[] buffer) : MemoryStream(buffer)
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => base.ReadAsync(buffer[..Math.Min(buffer.Length, 1)], cancellationToken);
    }

    internal sealed class BlockingStream : MemoryStream
    {
        internal TaskCompletionSource HasStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            HasStarted.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return 0;
        }
    }
}
