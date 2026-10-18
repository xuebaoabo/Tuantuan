using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;

namespace Tuantuan.AI;

/// <summary>服务报告的账户可用状态和各币种余额；币种之间不进行换算或合并。</summary>
internal sealed record AiBalance(bool IsAvailable, IReadOnlyList<AiCurrencyBalance> Balances);

/// <summary>指定币种的账户总余额，可为负数以表示欠费。</summary>
internal sealed record AiCurrencyBalance(string Currency, decimal TotalBalance);

/// <summary>仅向 DeepSeek 官方接口查询余额；不跟随重定向，不发送模型生成请求。</summary>
internal sealed class AiBalanceClient : IDisposable
{
    private const int MaximumResponseBytes = 64 * 1024;
    private const int BalanceTimeoutSeconds = 15;
    private const string InvalidResponseMessage = "余额服务返回的数据无效，请稍后重试。";
    private static readonly Uri BalanceUri = new("https://api.deepseek.com/user/balance");
    private readonly HttpClient _httpClient;

    internal AiBalanceClient(HttpMessageHandler? handler = null)
    {
        _httpClient = new HttpClient(handler ?? new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
        {
            Timeout = Timeout.InfiniteTimeSpan
        };
    }

    /// <summary>只支持云端模式下使用官方 HTTPS 主机、默认端口和已知兼容路径的配置。</summary>
    internal static bool SupportsBalance(AiSettings settings)
    {
        if (settings.Provider != AiProvider.Cloud || settings.Cloud?.BaseUrl is not string baseUrl
            || !Uri.TryCreate(baseUrl.Trim(), UriKind.Absolute, out Uri? address)
            || address.Scheme != Uri.UriSchemeHttps || !address.IsWellFormedOriginalString()) return false;
        string trimmedBaseUrl = baseUrl.Trim();
        int pathStart = trimmedBaseUrl.IndexOf('/', Uri.UriSchemeHttps.Length + 3);
        string path = pathStart < 0 ? "/" : trimmedBaseUrl[pathStart..];
        return address.IsDefaultPort
            && string.Equals(address.Host, "api.deepseek.com", StringComparison.OrdinalIgnoreCase)
            && string.IsNullOrEmpty(address.UserInfo) && string.IsNullOrEmpty(address.Query)
            && string.IsNullOrEmpty(address.Fragment)
            && path is "/" or "/v1" or "/v1/" or "/chat/completions" or "/chat/completions/"
                or "/v1/chat/completions" or "/v1/chat/completions/";
    }

    /// <summary>读取账户余额。调用方取消保持取消语义；网络、超时和响应错误转为可显示的安全消息。</summary>
    internal async Task<AiBalance> GetBalanceAsync(AiSettings settings, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!SupportsBalance(settings)) throw new AiException("此 AI 服务不支持余额查询。");
        string apiKey = AiSecret.Unprotect(settings.Cloud.ProtectedApiKey);
        if (string.IsNullOrWhiteSpace(apiKey)) throw new AiException("请先在 AI 设置中填写并保存云端 API Key。");
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(BalanceTimeoutSeconds));
            using var request = new HttpRequestMessage(HttpMethod.Get, BalanceUri);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            using HttpResponseMessage response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            EnsureSuccess(response.StatusCode);
            if (response.Content.Headers.ContentLength > MaximumResponseBytes)
                throw new AiException("余额响应过大，请稍后重试。");
            using Stream stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            using var responseBuffer = new MemoryStream();
            byte[] readBuffer = new byte[4096];
            while (true)
            {
                int bytesRead = await stream.ReadAsync(readBuffer, timeout.Token).ConfigureAwait(false);
                if (bytesRead == 0) break;
                if (responseBuffer.Length + bytesRead > MaximumResponseBytes)
                    throw new AiException("余额响应过大，请稍后重试。");
                responseBuffer.Write(readBuffer, 0, bytesRead);
            }
            timeout.Token.ThrowIfCancellationRequested();
            using JsonDocument document = JsonDocument.Parse(responseBuffer.GetBuffer().AsMemory(0, checked((int)responseBuffer.Length)));
            return ParseBalance(document.RootElement);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new AiException("余额查询超时，请稍后重试。");
        }
        catch (HttpRequestException)
        {
            throw new AiException("无法连接余额服务，请检查网络后重试。");
        }
        catch (IOException)
        {
            throw new AiException("读取余额响应失败，请稍后重试。");
        }
        catch (JsonException)
        {
            throw new AiException(InvalidResponseMessage);
        }
        catch (FormatException)
        {
            throw new AiException("API Key 格式无效，请在 AI 设置中重新填写。");
        }
    }

    /// <summary>释放客户端和构造时交给本实例的 HTTP 处理器。</summary>
    public void Dispose() => _httpClient.Dispose();

    private static AiBalance ParseBalance(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("is_available", out JsonElement available)
            || available.ValueKind is not (JsonValueKind.True or JsonValueKind.False)
            || !root.TryGetProperty("balance_infos", out JsonElement balances)
            || balances.ValueKind != JsonValueKind.Array || balances.GetArrayLength() == 0)
            throw new AiException(InvalidResponseMessage);
        var balanceList = new List<AiCurrencyBalance>();
        var currencySet = new HashSet<string>(StringComparer.Ordinal);
        foreach (JsonElement balance in balances.EnumerateArray())
        {
            if (balance.ValueKind != JsonValueKind.Object
                || !balance.TryGetProperty("currency", out JsonElement currencyValue) || currencyValue.ValueKind != JsonValueKind.String
                || currencyValue.GetString() is not string currency || currency is not ("CNY" or "USD")
                || !currencySet.Add(currency)
                || !balance.TryGetProperty("total_balance", out JsonElement totalValue) || totalValue.ValueKind != JsonValueKind.String
                || !decimal.TryParse(totalValue.GetString(), NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
                    CultureInfo.InvariantCulture, out decimal totalBalance))
                throw new AiException(InvalidResponseMessage);
            balanceList.Add(new AiCurrencyBalance(currency, totalBalance));
        }
        return new AiBalance(available.GetBoolean(), balanceList.AsReadOnly());
    }

    private static void EnsureSuccess(HttpStatusCode statusCode)
    {
        if ((int)statusCode is >= 200 and < 300) return;
        string message = statusCode switch
        {
            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => "余额查询权限不足，请检查 API Key。",
            HttpStatusCode.TooManyRequests => "余额查询过于频繁，请稍后重试。",
            _ when (int)statusCode is >= 300 and < 400 => "余额服务要求重定向，已停止查询。",
            _ when (int)statusCode >= 500 => "余额服务暂时不可用，请稍后重试。",
            _ => "余额查询失败，请稍后重试。"
        };
        throw new AiException(message);
    }
}
