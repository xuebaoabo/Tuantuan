using System.Net;
using System.Net.Http;
using System.Windows.Threading;
using Tuantuan.AI;
using Tuantuan.Desktop;
using Xunit;

namespace Tuantuan.Tests;

[Collection("Hidden WPF draft lifecycle")]
public sealed class AiUsageMonitorTests(HiddenWpfHost host)
{
    [Fact]
    public void CreateSummary_ConsumedPercent_TracksAccountDeductionAndRecharge()
    {
        var session = new AiUsageSession();
        Assert.Null(session.CreateSummary("未配置").ConsumedPercent);
        session.RecordBalance(Balance(100), DateTimeOffset.Now);
        Assert.Equal(0d, session.CreateSummary().ConsumedPercent);
        session.RecordBalance(Balance(75), DateTimeOffset.Now);
        AiUsageSummary summary = session.CreateSummary();
        Assert.Equal(25d, summary.ConsumedPercent);
        Assert.Contains("CNY", summary.ConsumptionPercentDetail);
        Assert.Contains("不是账户历史总消费比例", summary.ConsumptionPercentDetail);
        Assert.Contains("水位越高", summary.ConsumptionPercentDetail);
        session.RecordBalance(Balance(175), DateTimeOffset.Now);
        Assert.Equal(12.5d, session.CreateSummary().ConsumedPercent);
        Assert.Equal("¥25.00", session.CreateSummary().Consumption);
        Assert.Null(session.CreateSummary("更新失败").ConsumedPercent);
    }

    [Fact]
    public void CreateSummary_ConsumedPercent_UnknownForEmptyBudgetOrMixedCurrencies()
    {
        var session = new AiUsageSession();
        session.RecordBalance(Balance(0), DateTimeOffset.Now);
        Assert.Null(session.CreateSummary().ConsumedPercent);
        Assert.Contains("没有可计算的额度", session.CreateSummary().ConsumptionPercentDetail);
        session.RecordBalance(new AiBalance(true, [new AiCurrencyBalance("CNY", 100), new AiCurrencyBalance("USD", 10)]), DateTimeOffset.Now);
        session.RecordBalance(new AiBalance(true, [new AiCurrencyBalance("CNY", 50), new AiCurrencyBalance("USD", 5)]), DateTimeOffset.Now);
        Assert.Null(session.CreateSummary().ConsumedPercent);
        Assert.Contains("多个币种", session.CreateSummary().ConsumptionPercentDetail);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void CreateSummary_ConsumedPercent_KnownDeductionWithNoRemainingBalanceIsFull(decimal remaining)
    {
        var session = new AiUsageSession();
        session.RecordBalance(Balance(1), DateTimeOffset.Now);
        session.RecordBalance(Balance(remaining), DateTimeOffset.Now);
        Assert.Equal(100d, session.CreateSummary().ConsumedPercent);
    }

    [Fact]
    public void CreateSummary_MultipleCurrencies_PreservesAmountsWithoutAddingProgressEstimates()
    {
        var session = new AiUsageSession();
        session.RecordBalance(new AiBalance(true, [new AiCurrencyBalance("CNY", 100), new AiCurrencyBalance("USD", 20)]), DateTimeOffset.Now);
        session.RecordBalance(new AiBalance(true, [new AiCurrencyBalance("CNY", 75), new AiCurrencyBalance("USD", 10)]), DateTimeOffset.Now);
        AiUsageSummary summary = session.CreateSummary();
        Assert.Equal("¥25.00 / $ 10.00", summary.Consumption);
        Assert.Equal("¥75.00 / $ 10.00", summary.Balance);
        Assert.DoesNotContain("%", summary.Details);
        session.RecordBalance(new AiBalance(true, [new AiCurrencyBalance("CNY", 175)]), DateTimeOffset.Now);
        Assert.Equal("¥25.00 / $ 10.00", session.CreateSummary().Consumption);
        Assert.Equal("¥175.00", session.CreateSummary().Balance);
        Assert.Equal("更新失败", session.CreateSummary("更新失败").Balance);
        Assert.Equal("未配置", new AiUsageSession().CreateSummary("未配置").Balance);
    }

    [Theory]
    [InlineData(0, 0, "¥0.00", "¥0.00")]
    [InlineData(1, 0, "¥1.00", "¥0.00")]
    [InlineData(1, -2, "¥3.00", "¥-2.00")]
    public void CreateSummary_ZeroOrNegativeBalance_PreservesExactAmounts(decimal starting, decimal remaining, string consumption, string balance)
    {
        var session = new AiUsageSession();
        session.RecordBalance(Balance(starting), DateTimeOffset.Now);
        session.RecordBalance(Balance(remaining), DateTimeOffset.Now);
        AiUsageSummary summary = session.CreateSummary();
        Assert.Equal(consumption, summary.Consumption);
        Assert.Equal(balance, summary.Balance);
    }

    [Fact]
    public async Task ReceiveUsage_CompletedStream_UpdatesTokensAndRefreshesBalance()
    {
        const string responseStream = "data: {\"choices\":[{\"delta\":{\"content\":\"OK\"},\"finish_reason\":\"stop\"}],\"usage\":{\"prompt_tokens\":40,\"completion_tokens\":2,\"total_tokens\":42}}\n\ndata: [DONE]\n\n";
        using var aiClient = new AiClient(new StubHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(responseStream, System.Text.Encoding.UTF8, "text/event-stream")
        })));
        int requests = 0;
        var balanceClient = new AiBalanceClient(new StubHandler((_, _) => Task.FromResult(Response(++requests == 1 ? 10 : 9.99m))));
        var updated = new TaskCompletionSource<AiUsageSummary>(TaskCreationOptions.RunContinuationsAsynchronously);
        AiUsageMonitor? monitor = null;
        Task? configure = null;
        AiSettings settings = CloudSettings();
        try
        {
            host.Run(() =>
            {
                monitor = new AiUsageMonitor(aiClient, Dispatcher.CurrentDispatcher, value =>
                {
                    if (value.Tokens == "42" && value.Balance == "¥9.99") updated.TrySetResult(value);
                }, exception => updated.TrySetException(exception), () => true, balanceClient);
                configure = monitor.ConfigureAsync(settings);
            });
            await configure!;
            await foreach (string _ in aiClient.StreamReplyAsync(settings, [new AiMessage("user", "test")])) { }
            AiUsageSummary summary = await updated.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal("¥0.01", summary.Consumption);
            Assert.Equal(2, requests);
        }
        finally { host.Run(() => monitor?.Dispose()); }
    }

    [Fact]
    public void CreateSummary_TinyDeduction_DoesNotRoundRealConsumptionToZero()
    {
        var session = new AiUsageSession();
        session.RecordBalance(Balance(1m), DateTimeOffset.Now);
        session.RecordBalance(Balance(0.99999999m), DateTimeOffset.Now);
        Assert.Equal("¥0.00000001", session.CreateSummary().Consumption);
    }

    [Fact]
    public void CreateSummary_MissingUsageAndRecharge_DoesNotInventTokensOrSubtractSpend()
    {
        var session = new AiUsageSession();
        session.RecordUsage(null);
        Assert.Equal("未返回", session.CreateSummary().Tokens);
        session.RecordUsage(new AiTokenUsage(100, 24, 124));
        Assert.Equal("124+", session.CreateSummary().Tokens);
        session.RecordBalance(Balance(10), DateTimeOffset.Now);
        session.RecordBalance(Balance(9.9876m), DateTimeOffset.Now);
        session.RecordBalance(Balance(20), DateTimeOffset.Now);
        session.RecordBalance(Balance(19.99m), DateTimeOffset.Now);
        AiUsageSummary summary = session.CreateSummary();
        Assert.Equal("¥0.0224", summary.Consumption);
        Assert.Equal("¥19.99", summary.Balance);
        Assert.Contains("其他应用", summary.Details);
        Assert.Contains("不完整", summary.Details);
        Assert.Contains("少计", summary.Details);
    }

    [Fact]
    public void CreateSummary_CurrencyChanges_DoesNotConvertOrCompareDifferentCurrencies()
    {
        var session = new AiUsageSession();
        session.RecordBalance(Balance(100), DateTimeOffset.Now);
        session.RecordBalance(new AiBalance(true, [new AiCurrencyBalance("USD", 10)]), DateTimeOffset.Now);
        session.RecordBalance(new AiBalance(true, [new AiCurrencyBalance("USD", 9), new AiCurrencyBalance("CNY", 50)]), DateTimeOffset.Now);
        AiUsageSummary summary = session.CreateSummary("更新失败", "稍后重试");
        Assert.Equal("¥0.00 / $ 1.00", summary.Consumption);
        Assert.Equal("更新失败", summary.Balance);
        Assert.Contains("¥50.00", summary.Details);
        Assert.Contains("稍后重试", summary.Details);
    }

    [Fact]
    public async Task ConfigureAsync_ConnectionSwitch_IgnoresOldBalanceAndRefreshesOnlySupportedProvider()
    {
        var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        int requests = 0;
        using var aiClient = new AiClient();
        var balanceClient = new AiBalanceClient(new StubHandler((_, _) => { requests++; return response.Task; }));
        AiUsageMonitor? monitor = null;
        AiUsageSummary? summary = null;
        Task? first = null;
        Task? second = null;
        try
        {
            host.Run(() =>
            {
                monitor = new AiUsageMonitor(aiClient, Dispatcher.CurrentDispatcher, value => summary = value,
                    exception => throw new Xunit.Sdk.XunitException(exception.ToString()), () => true, balanceClient);
                first = monitor.ConfigureAsync(CloudSettings());
                second = monitor.ConfigureAsync(AiClientTests.LocalSettings);
            });
            response.SetResult(Response(99));
            await Task.WhenAll(first!, second!).WaitAsync(TimeSpan.FromSeconds(10));
            host.Run(() =>
            {
                Assert.Equal("本地模式", summary!.Balance);
                Assert.Equal("—", summary.Consumption);
            });
            Assert.Equal(1, requests);
        }
        finally { host.Run(() => monitor?.Dispose()); }
    }

    [Fact]
    public async Task RefreshAsync_ConcurrentRefreshAndHiddenPet_CoalescesAndPausesRequests()
    {
        var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        int requests = 0;
        bool canRefresh = true;
        using var aiClient = new AiClient();
        var balanceClient = new AiBalanceClient(new StubHandler((_, _) => { requests++; return response.Task; }));
        AiUsageMonitor? monitor = null;
        Task? configuration = null;
        Task? refresh = null;
        Task? duplicate = null;
        try
        {
            host.Run(() =>
            {
                monitor = new AiUsageMonitor(aiClient, Dispatcher.CurrentDispatcher, _ => { }, _ => { }, () => canRefresh, balanceClient);
                configuration = monitor.ConfigureAsync(CloudSettings());
                refresh = monitor.RefreshAsync();
                duplicate = monitor.RefreshAsync();
            });
            Assert.Same(refresh, duplicate);
            Assert.Equal(1, requests);
            response.SetResult(Response(2));
            await Task.WhenAll(configuration!, refresh!).WaitAsync(TimeSpan.FromSeconds(10));
            host.Run(() => { canRefresh = false; refresh = monitor!.RefreshAsync(); });
            await refresh!;
            Assert.Equal(1, requests);
        }
        finally { host.Run(() => monitor?.Dispose()); }
    }

    [Fact]
    public async Task ConfigureAsync_ChangedApiKey_ResetsBaselineAndQueriesNewAccount()
    {
        int requests = 0;
        using var aiClient = new AiClient();
        var balanceClient = new AiBalanceClient(new StubHandler((_, _) => Task.FromResult(Response(++requests == 1 ? 100 : 1))));
        AiUsageMonitor? monitor = null;
        AiUsageSummary? summary = null;
        Task? configure = null;
        AiSettings original = CloudSettings();
        try
        {
            host.Run(() =>
            {
                monitor = new AiUsageMonitor(aiClient, Dispatcher.CurrentDispatcher, value => summary = value, _ => { }, () => true, balanceClient);
                configure = monitor.ConfigureAsync(original);
            });
            await configure!;
            host.Run(() => configure = monitor!.ConfigureAsync(original with { TimeoutSeconds = 60 }));
            await configure!;
            Assert.Equal(1, requests);
            host.Run(() => configure = monitor!.ConfigureAsync(original with
            {
                Cloud = original.Cloud with { ProtectedApiKey = AiSecret.Protect("another-fake-key") }
            }));
            await configure!;
            host.Run(() =>
            {
                Assert.Equal("¥0.00", summary!.Consumption);
                Assert.Equal("¥1.00", summary.Balance);
            });
            Assert.Equal(2, requests);
        }
        finally { host.Run(() => monitor?.Dispose()); }
    }

    [Fact]
    public async Task RefreshAsync_FailureAndDispose_DoesNotPublishStaleBalanceOrLateUpdates()
    {
        int requests = 0;
        int reports = 0;
        int updates = 0;
        var pendingResponse = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var aiClient = new AiClient();
        var balanceClient = new AiBalanceClient(new StubHandler((_, _) => ++requests switch
        {
            1 => Task.FromResult(Response(2)),
            2 => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized)),
            _ => pendingResponse.Task
        }));
        AiUsageMonitor? monitor = null;
        AiUsageSummary? summary = null;
        Task? refresh = null;
        try
        {
            host.Run(() =>
            {
                monitor = new AiUsageMonitor(aiClient, Dispatcher.CurrentDispatcher, value => { summary = value; updates++; },
                    _ => reports++, () => true, balanceClient);
                refresh = monitor.ConfigureAsync(CloudSettings());
            });
            await refresh!;
            host.Run(() => refresh = monitor!.RefreshAsync());
            await refresh!;
            host.Run(() =>
            {
                Assert.Equal("更新失败", summary!.Balance);
                Assert.Contains("¥2.00", summary.Details);
                Assert.Equal(1, reports);
                refresh = monitor!.RefreshAsync();
                monitor.Dispose();
            });
            int previousUpdates = updates;
            pendingResponse.SetResult(Response(1));
            await refresh!.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(previousUpdates, updates);
        }
        finally { host.Run(() => monitor?.Dispose()); }
    }

    private static AiSettings CloudSettings() => new()
    {
        Cloud = new AiEndpoint { BaseUrl = "https://api.deepseek.com", Model = "deepseek-flash", ProtectedApiKey = AiSecret.Protect("fake-test-key") }
    };

    private static AiBalance Balance(decimal amount) => new(true, [new AiCurrencyBalance("CNY", amount)]);

    private static HttpResponseMessage Response(decimal amount) => new(HttpStatusCode.OK)
    {
        Content = new StringContent($$"""{"is_available":true,"balance_infos":[{"currency":"CNY","total_balance":"{{amount.ToString(System.Globalization.CultureInfo.InvariantCulture)}}"}]}""")
    };

    private sealed class StubHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => send(request, cancellationToken);
    }
}
