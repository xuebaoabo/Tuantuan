using System.Net;
using System.Net.Http;
using System.Text.Json;
using Tuantuan.AI;
using Xunit;

namespace Tuantuan.Tests;

public sealed class AiUsageTests
{
    private const string FinishEvent = "data: {\"choices\":[{\"delta\":{},\"finish_reason\":\"stop\"}]}\n\n";
    private const string TextEvent = "data: {\"choices\":[{\"delta\":{\"content\":\"reply\"},\"finish_reason\":null}]}\n\n";
    private const string DoneEvent = "data: [DONE]\n\n";
    private const string FullUsage = "{\"prompt_tokens\":100,\"completion_tokens\":25,\"total_tokens\":125,\"prompt_cache_hit_tokens\":80,\"prompt_cache_miss_tokens\":20}";

    [Fact]
    public async Task StreamReplyAsync_Request_EnablesReportedStreamUsage()
    {
        using var client = new AiClient(new AiClientTests.StubHandler(async (request, token) =>
        {
            using JsonDocument payload = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            Assert.True(payload.RootElement.GetProperty("stream_options").GetProperty("include_usage").GetBoolean());
            return AiClientTests.EventResponse(AiClientTests.SuccessfulStream);
        }));
        await AiClientTests.ReadAllAsync(client, AiClientTests.LocalSettings);
    }

    [Fact]
    public async Task StreamReplyAsync_CumulativeAndRepeatedUsage_ReportsLastSnapshotOnce()
    {
        string stream = TextEvent + UsageEvent("{\"prompt_tokens\":100,\"completion_tokens\":10,\"total_tokens\":110}")
            + FinishEvent + UsageEvent(FullUsage) + UsageEvent(FullUsage) + UsageEvent("{}") + UsageEvent("null") + DoneEvent;
        using var client = CreateClient(stream);
        var receivedUsageList = new List<AiTokenUsage?>();
        AiSettings settings = AiClientTests.LocalSettings;
        AiSettings? receivedSettings = null;
        client.UsageReceived += (reportedSettings, usage) =>
        {
            receivedSettings = reportedSettings;
            receivedUsageList.Add(usage);
        };

        Assert.Equal("reply", await AiClientTests.ReadAllAsync(client, settings));

        Assert.Same(settings, receivedSettings);
        Assert.Equal(new AiTokenUsage(100, 25, 125, 80, 20), Assert.Single(receivedUsageList));
    }

    [Theory]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("[]")]
    [InlineData("{\"total_tokens\":125}")]
    [InlineData("{\"prompt_tokens\":-1,\"completion_tokens\":25,\"total_tokens\":24}")]
    [InlineData("{\"prompt_tokens\":\"100\",\"completion_tokens\":25,\"total_tokens\":125}")]
    [InlineData("{\"prompt_tokens\":1.5,\"completion_tokens\":25,\"total_tokens\":26.5}")]
    [InlineData("{\"prompt_tokens\":9223372036854775808,\"completion_tokens\":25,\"total_tokens\":9223372036854775833}")]
    public async Task StreamReplyAsync_InvalidOrUnknownUsage_PreservesSuccessfulTextAndReportsUnknown(string usageJson)
    {
        using var client = CreateClient(TextEvent + FinishEvent + UsageEvent(usageJson) + DoneEvent);
        var receivedUsageList = new List<AiTokenUsage?>();
        client.UsageReceived += (_, usage) => receivedUsageList.Add(usage);

        Assert.Equal("reply", await AiClientTests.ReadAllAsync(client, AiClientTests.LocalSettings));

        Assert.Null(Assert.Single(receivedUsageList));
    }

    [Fact]
    public async Task StreamReplyAsync_NoUsageFields_ReportsUnknownOnce()
    {
        using var client = CreateClient(AiClientTests.SuccessfulStream);
        var receivedUsageList = new List<AiTokenUsage?>();
        client.UsageReceived += (_, usage) => receivedUsageList.Add(usage);

        await AiClientTests.ReadAllAsync(client, AiClientTests.LocalSettings);

        Assert.Null(Assert.Single(receivedUsageList));
    }

    [Fact]
    public async Task StreamReplyAsync_InvalidOptionalCacheFields_KeepsActualCoreTokenCounts()
    {
        const string usageJson = "{\"prompt_tokens\":100,\"completion_tokens\":25,\"total_tokens\":125,\"prompt_cache_hit_tokens\":\"invalid\",\"prompt_cache_miss_tokens\":-10}";
        using var client = CreateClient(TextEvent + FinishEvent + UsageEvent(usageJson) + DoneEvent);
        AiTokenUsage? receivedUsage = null;
        client.UsageReceived += (_, usage) => receivedUsage = usage;

        Assert.Equal("reply", await AiClientTests.ReadAllAsync(client, AiClientTests.LocalSettings));

        Assert.Equal(new AiTokenUsage(100, 25, 125), receivedUsage);
    }

    [Fact]
    public async Task StreamReplyAsync_OpenAiCachedTokens_UsesProviderReportedCacheCount()
    {
        const string usageJson = "{\"prompt_tokens\":100,\"completion_tokens\":25,\"total_tokens\":125,\"prompt_tokens_details\":{\"cached_tokens\":80}}";
        using var client = CreateClient(TextEvent + FinishEvent + UsageEvent(usageJson) + DoneEvent);
        AiTokenUsage? receivedUsage = null;
        client.UsageReceived += (_, usage) => receivedUsage = usage;

        await AiClientTests.ReadAllAsync(client, AiClientTests.LocalSettings);

        Assert.Equal(new AiTokenUsage(100, 25, 125, 80), receivedUsage);
    }

    [Fact]
    public async Task StreamReplyAsync_IncompleteStream_KeepsReportedUsageAndOriginalFailure()
    {
        using var client = CreateClient(TextEvent + UsageEvent(FullUsage));
        var receivedUsageList = new List<AiTokenUsage?>();
        client.UsageReceived += (_, usage) => receivedUsageList.Add(usage);

        await Assert.ThrowsAsync<AiException>(() => AiClientTests.ReadAllAsync(client, AiClientTests.LocalSettings));

        Assert.Equal(new AiTokenUsage(100, 25, 125, 80, 20), Assert.Single(receivedUsageList));
    }

    [Fact]
    public async Task StreamReplyAsync_CanceledAfterUsage_ReportsObservedCountsOnce()
    {
        string stream = "data: {\"choices\":[{\"delta\":{\"content\":\"partial\"}}],\"usage\":" + FullUsage + "}\n\n" + FinishEvent + DoneEvent;
        using var client = CreateClient(stream);
        using var cancellation = new CancellationTokenSource();
        var receivedUsageList = new List<AiTokenUsage?>();
        client.UsageReceived += (_, usage) => receivedUsageList.Add(usage);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await foreach (string _ in client.StreamReplyAsync(AiClientTests.LocalSettings, [new AiMessage("user", "test")], cancellation.Token))
                cancellation.Cancel();
        });

        Assert.Equal(new AiTokenUsage(100, 25, 125, 80, 20), Assert.Single(receivedUsageList));
    }

    [Fact]
    public async Task StreamReplyAsync_CanceledBeforeUsage_ReportsUnknownOnce()
    {
        var blockingStream = new AiClientTests.BlockingStream();
        using var client = new AiClient(new AiClientTests.StubHandler((_, _) => Task.FromResult(AiClientTests.EventResponse(blockingStream))));
        using var cancellation = new CancellationTokenSource();
        var receivedUsageList = new List<AiTokenUsage?>();
        client.UsageReceived += (_, usage) => receivedUsageList.Add(usage);

        Task<string> reply = AiClientTests.ReadAllAsync(client, AiClientTests.LocalSettings, cancellation.Token);
        await blockingStream.HasStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reply);

        Assert.Null(Assert.Single(receivedUsageList));
    }

    [Fact]
    public async Task StreamReplyAsync_HttpFailure_StillNotifiesUsageObserver()
    {
        using var client = new AiClient(new AiClientTests.StubHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.PaymentRequired))));
        var receivedUsageList = new List<AiTokenUsage?>();
        client.UsageReceived += (_, usage) => receivedUsageList.Add(usage);

        await Assert.ThrowsAsync<AiException>(() => AiClientTests.ReadAllAsync(client, AiClientTests.LocalSettings));

        Assert.Null(Assert.Single(receivedUsageList));
    }

    [Fact]
    public async Task StreamReplyAsync_TransportFailure_StillNotifiesUsageObserver()
    {
        using var client = new AiClient(new AiClientTests.StubHandler((_, _) =>
            throw new HttpRequestException("test connection failure")));
        var receivedUsageList = new List<AiTokenUsage?>();
        client.UsageReceived += (_, usage) => receivedUsageList.Add(usage);

        await Assert.ThrowsAsync<HttpRequestException>(() => AiClientTests.ReadAllAsync(client, AiClientTests.LocalSettings));

        Assert.Null(Assert.Single(receivedUsageList));
    }

    [Fact]
    public async Task StreamReplyAsync_InvalidSettings_DoesNotReportAnAttemptedRequest()
    {
        using var client = CreateClient(AiClientTests.SuccessfulStream);
        int notificationCount = 0;
        client.UsageReceived += (_, _) => notificationCount++;
        AiSettings settings = AiClientTests.LocalSettings with { MaxOutputTokens = 0 };

        await Assert.ThrowsAsync<AiException>(() => AiClientTests.ReadAllAsync(client, settings));

        Assert.Equal(0, notificationCount);
    }

    [Fact]
    public async Task StreamReplyAsync_StoppedEnumeration_ReportsUsageAndReleasesRequestSlot()
    {
        string stream = UsageEvent(FullUsage) + TextEvent + FinishEvent + DoneEvent;
        using var client = CreateClient(stream);
        var receivedUsageList = new List<AiTokenUsage?>();
        client.UsageReceived += (_, usage) => receivedUsageList.Add(usage);

        await foreach (string _ in client.StreamReplyAsync(AiClientTests.LocalSettings, [new AiMessage("user", "test")]))
            break;

        Assert.Equal(new AiTokenUsage(100, 25, 125, 80, 20), Assert.Single(receivedUsageList));
        Assert.Equal("reply", await AiClientTests.ReadAllAsync(client, AiClientTests.LocalSettings));
        Assert.Equal(2, receivedUsageList.Count);
    }

    [Fact]
    public async Task StreamReplyAsync_FailedUsageObserver_PreservesReplyAndNotifiesOtherObservers()
    {
        using var client = CreateClient(TextEvent + FinishEvent + UsageEvent(FullUsage) + DoneEvent);
        var receivedUsageList = new List<AiTokenUsage?>();
        client.UsageReceived += (_, _) => throw new InvalidOperationException("observer failure");
        client.UsageReceived += (_, usage) => receivedUsageList.Add(usage);

        Assert.Equal("reply", await AiClientTests.ReadAllAsync(client, AiClientTests.LocalSettings));

        Assert.Equal(new AiTokenUsage(100, 25, 125, 80, 20), Assert.Single(receivedUsageList));
    }

    private static string UsageEvent(string usageJson) => "data: {\"choices\":[],\"usage\":" + usageJson + "}\n\n";

    private static AiClient CreateClient(string stream) => new(new AiClientTests.StubHandler((_, _) =>
        Task.FromResult(AiClientTests.EventResponse(stream))));
}
