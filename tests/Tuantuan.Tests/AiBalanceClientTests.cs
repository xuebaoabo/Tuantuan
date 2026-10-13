using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Text;
using Tuantuan.AI;
using Xunit;

namespace Tuantuan.Tests;

public sealed class AiBalanceClientTests
{
    private const string TestApiKey = "fake-balance-key-for-unit-test";
    private const string ValidBalance = """{"is_available":true,"balance_infos":[{"currency":"CNY","total_balance":"12.3456"},{"currency":"USD","total_balance":"-0.01"}]}""";

    [Theory]
    [InlineData("https://api.deepseek.com")]
    [InlineData("https://api.deepseek.com/")]
    [InlineData("https://api.deepseek.com/v1")]
    [InlineData("https://api.deepseek.com/v1/")]
    [InlineData("https://api.deepseek.com/chat/completions")]
    [InlineData("https://api.deepseek.com/v1/chat/completions")]
    [InlineData("https://API.DEEPSEEK.COM:443/v1/chat/completions/")]
    public async Task GetBalanceAsync_OfficialEndpoint_UsesFixedGetAndProtectedKey(string baseUrl)
    {
        AiSettings settings = CreateSettings(baseUrl);
        int calls = 0;
        using var client = new AiBalanceClient(new AiClientTests.StubHandler((request, _) =>
        {
            calls++;
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("https://api.deepseek.com/user/balance", request.RequestUri!.AbsoluteUri);
            Assert.Equal("Bearer", request.Headers.Authorization!.Scheme);
            Assert.Equal(TestApiKey, request.Headers.Authorization.Parameter);
            Assert.Null(request.Content);
            return Task.FromResult(JsonResponse(ValidBalance));
        }));
        AiBalance balance = await client.GetBalanceAsync(settings);
        Assert.True(balance.IsAvailable);
        Assert.Equal(new[] { new AiCurrencyBalance("CNY", 12.3456m), new AiCurrencyBalance("USD", -0.01m) }, balance.Balances);
        Assert.Equal(1, calls);
    }

    [Theory]
    [InlineData("http://api.deepseek.com")]
    [InlineData("https://api.deepseek.com:8443")]
    [InlineData("https://api.deepseek.com.example.com")]
    [InlineData("https://api.deepseek.com.")]
    [InlineData("https://example.com")]
    [InlineData("https://user:secret@api.deepseek.com")]
    [InlineData("https://api.deepseek.com?key=secret")]
    [InlineData("https://api.deepseek.com#secret")]
    [InlineData("https://api.deepseek.com/private/v1")]
    [InlineData("https://api.deepseek.com/v1/other")]
    [InlineData("https://api.deepseek.com/private/../v1")]
    [InlineData("https://api.deepseek.com/%76%31")]
    [InlineData("https://api.deepseek.com/user/balance")]
    [InlineData("https://api.deepseek.com//chat/completions")]
    [InlineData("file:///C:/secret")]
    [InlineData("")]
    public async Task GetBalanceAsync_UnsupportedEndpoint_RejectsBeforeKeyAccessOrNetwork(string baseUrl)
    {
        var settings = new AiSettings { Cloud = new AiEndpoint { BaseUrl = baseUrl, ProtectedApiKey = "invalid-protected-key" } };
        int calls = 0;
        using var client = new AiBalanceClient(new AiClientTests.StubHandler((_, _) =>
        {
            calls++;
            return Task.FromResult(JsonResponse(ValidBalance));
        }));
        Assert.False(AiBalanceClient.SupportsBalance(settings));
        AiException error = await Assert.ThrowsAsync<AiException>(() => client.GetBalanceAsync(settings));
        Assert.Contains("不支持", error.Message);
        Assert.DoesNotContain("解密", error.Message);
        Assert.Equal(0, calls);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(42)]
    public void SupportsBalance_NonCloudProvider_ReturnsFalse(int provider)
    {
        Assert.False(AiBalanceClient.SupportsBalance(new AiSettings { Provider = (AiProvider)provider }));
    }

    [Fact]
    public async Task GetBalanceAsync_UnavailableAccount_PreservesNegativeAndZeroBalances()
    {
        const string payload = """{"is_available":false,"balance_infos":[{"currency":"CNY","total_balance":"-5.50"},{"currency":"USD","total_balance":"0.00"}]}""";
        using var client = new AiBalanceClient(new AiClientTests.StubHandler((_, _) => Task.FromResult(JsonResponse(payload))));
        AiBalance balance = await client.GetBalanceAsync(CreateSettings());
        Assert.False(balance.IsAvailable);
        Assert.Equal(-5.50m, balance.Balances[0].TotalBalance);
        Assert.Equal(0m, balance.Balances[1].TotalBalance);
    }

    [Theory]
    [InlineData("not-json-private-data")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("""{"is_available":"true","balance_infos":[{"currency":"CNY","total_balance":"1"}]}""")]
    [InlineData("""{"is_available":true,"balance_infos":[]}""")]
    [InlineData("""{"is_available":true,"balance_infos":[null]}""")]
    [InlineData("""{"is_available":true,"balance_infos":[{"currency":"EUR","total_balance":"1"}]}""")]
    [InlineData("""{"is_available":true,"balance_infos":[{"currency":"CNY","total_balance":1}]}""")]
    [InlineData("""{"is_available":true,"balance_infos":[{"currency":"CNY","total_balance":"1"},{"currency":"CNY","total_balance":"2"}]}""")]
    [InlineData("""{"is_available":true,"balance_infos":[{"currency":"CNY","total_balance":"1e3"}]}""")]
    [InlineData("""{"is_available":true,"balance_infos":[{"currency":"CNY","total_balance":"1,23"}]}""")]
    [InlineData("""{"is_available":true,"balance_infos":[{"currency":"CNY","total_balance":"NaN"}]}""")]
    [InlineData("""{"is_available":true,"balance_infos":[{"currency":"CNY","total_balance":" 1 "}]}""")]
    [InlineData("""{"is_available":true,"balance_infos":[{"currency":"CNY","total_balance":"999999999999999999999999999999999"}]}""")]
    public async Task GetBalanceAsync_MalformedBalance_ReturnsSafeError(string payload)
    {
        using var client = new AiBalanceClient(new AiClientTests.StubHandler((_, _) => Task.FromResult(JsonResponse(payload))));
        AiException error = await Assert.ThrowsAsync<AiException>(() => client.GetBalanceAsync(CreateSettings()));
        Assert.Contains("数据无效", error.Message);
        Assert.DoesNotContain("private-data", error.ToString());
        Assert.DoesNotContain(TestApiKey, error.ToString());
    }

    [Fact]
    public async Task GetBalanceAsync_DifferentCurrentCulture_UsesInvariantDecimal()
    {
        CultureInfo previousCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
            using var client = new AiBalanceClient(new AiClientTests.StubHandler((_, _) => Task.FromResult(JsonResponse(ValidBalance))));
            AiBalance balance = await client.GetBalanceAsync(CreateSettings());
            Assert.Equal(12.3456m, balance.Balances[0].TotalBalance);
        }
        finally { CultureInfo.CurrentCulture = previousCulture; }
    }

    [Theory]
    [InlineData(401, "权限")]
    [InlineData(403, "权限")]
    [InlineData(429, "频繁")]
    [InlineData(500, "暂时不可用")]
    [InlineData(307, "重定向")]
    public async Task GetBalanceAsync_HttpFailure_DoesNotExposeBodyOrFollowRedirect(int statusCode, string expected)
    {
        int calls = 0;
        using var client = new AiBalanceClient(new AiClientTests.StubHandler((_, _) =>
        {
            calls++;
            var response = new HttpResponseMessage((HttpStatusCode)statusCode) { Content = new StringContent("private-response-" + TestApiKey) };
            response.Headers.Location = new Uri("https://other.example/user/balance");
            return Task.FromResult(response);
        }));
        AiException error = await Assert.ThrowsAsync<AiException>(() => client.GetBalanceAsync(CreateSettings()));
        Assert.Contains(expected, error.Message);
        Assert.DoesNotContain("private-response", error.ToString());
        Assert.DoesNotContain(TestApiKey, error.ToString());
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task GetBalanceAsync_NetworkFailure_DoesNotExposeExceptionDetails()
    {
        using var client = new AiBalanceClient(new AiClientTests.StubHandler((_, _) => throw new HttpRequestException("private-network-" + TestApiKey)));
        AiException error = await Assert.ThrowsAsync<AiException>(() => client.GetBalanceAsync(CreateSettings()));
        Assert.Contains("网络", error.Message);
        Assert.DoesNotContain("private-network", error.ToString());
        Assert.DoesNotContain(TestApiKey, error.ToString());
    }

    [Fact]
    public async Task GetBalanceAsync_CanceledBeforeRequest_DoesNotSend()
    {
        int calls = 0;
        using var client = new AiBalanceClient(new AiClientTests.StubHandler((_, _) =>
        {
            calls++;
            return Task.FromResult(JsonResponse(ValidBalance));
        }));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.GetBalanceAsync(CreateSettings(), cancellation.Token));
        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task GetBalanceAsync_CancelDuringBody_PreservesCancellationAndDisposesResponse()
    {
        var blockingStream = new AiClientTests.BlockingStream();
        using var client = new AiBalanceClient(new AiClientTests.StubHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StreamContent(blockingStream)
        })));
        using var cancellation = new CancellationTokenSource();
        Task<AiBalance> request = client.GetBalanceAsync(CreateSettings(), cancellation.Token);
        await blockingStream.HasStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => request);
        Assert.False(blockingStream.CanRead);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GetBalanceAsync_OversizedBody_RejectsWithAndWithoutContentLength(bool hasContentLength)
    {
        byte[] oversizedBody = Encoding.UTF8.GetBytes(new string(' ', 64 * 1024 + 1));
        using Stream stream = hasContentLength ? new MemoryStream(oversizedBody) : new NonSeekableStream(oversizedBody);
        using var client = new AiBalanceClient(new AiClientTests.StubHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StreamContent(stream)
        })));
        AiException error = await Assert.ThrowsAsync<AiException>(() => client.GetBalanceAsync(CreateSettings()));
        Assert.Contains("过大", error.Message);
    }

    [Fact]
    public async Task GetBalanceAsync_MissingKey_DoesNotSend()
    {
        int calls = 0;
        using var client = new AiBalanceClient(new AiClientTests.StubHandler((_, _) =>
        {
            calls++;
            return Task.FromResult(JsonResponse(ValidBalance));
        }));
        AiException error = await Assert.ThrowsAsync<AiException>(() => client.GetBalanceAsync(new AiSettings()));
        Assert.Contains("API Key", error.Message);
        Assert.Equal(0, calls);
    }

    private static AiSettings CreateSettings(string baseUrl = "https://api.deepseek.com") => new()
    {
        Cloud = new AiEndpoint { BaseUrl = baseUrl, Model = "deepseek-flash", ProtectedApiKey = AiSecret.Protect(TestApiKey) }
    };

    private static HttpResponseMessage JsonResponse(string payload) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(payload, Encoding.UTF8, "application/json")
    };

    private sealed class NonSeekableStream(byte[] buffer) : MemoryStream(buffer)
    {
        public override bool CanSeek => false;
    }
}
