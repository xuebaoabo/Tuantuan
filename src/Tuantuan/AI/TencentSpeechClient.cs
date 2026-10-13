using System.Globalization;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Tuantuan.AI;

/// <summary>以 TC3-HMAC-SHA256 调用腾讯云 TextToVoice，并有界合并 Base64 PCM WAV 音频。</summary>
internal sealed class TencentSpeechClient : IDisposable
{
    private const string Host = "tts.tencentcloudapi.com";
    private const string ProviderName = "腾讯云语音";
    private const string SignedHeaders = "content-type;host;x-tc-action";
    private const int MaximumJsonBytes = SpeechClient.MaximumAudioBytes / 3 * 4 + 1024 * 1024;
    private readonly HttpClient _httpClient;

    internal TencentSpeechClient(HttpMessageHandler? handler = null) => _httpClient = SpeechHttp.CreateClient(handler);

    /// <summary>按最多 150 字符且 450 UTF-8 字节分段合成；取消和总超时覆盖所有请求。</summary>
    internal async Task<byte[]> GenerateAsync(SpeechSettings settings, string text, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        settings.ValidateCloudSpeech(SpeechProvider.Tencent);
        SpeechHttp.ValidateText(text);
        string secretKey = SpeechHttp.ReadSecret(settings.Tencent.ProtectedSecretKey, ProviderName);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(settings.TimeoutSeconds));
        using var audio = new WaveSpeechAudio();
        foreach (string segment in WaveSpeechAudio.SplitText(text, 150, 450))
        {
            timeout.Token.ThrowIfCancellationRequested();
            using HttpRequestMessage request = CreateRequest(settings, secretKey, segment);
            using HttpResponseMessage response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            SpeechHttp.EnsureSuccess(response.StatusCode, ProviderName);
            using JsonDocument document = await SpeechHttp.ReadJsonAsync(response.Content, MaximumJsonBytes, timeout.Token).ConfigureAwait(false);
            audio.Append(ReadAudio(document.RootElement));
        }
        timeout.Token.ThrowIfCancellationRequested();
        return audio.ToWave();
    }

    public void Dispose() => _httpClient.Dispose();

    #region 腾讯云请求和 TC3 签名

    private static HttpRequestMessage CreateRequest(SpeechSettings settings, string secretKey, string text)
    {
        CloudSpeechProfile profile = settings.Tencent;
        string body = JsonSerializer.Serialize(new
        {
            Text = text,
            SessionId = Guid.NewGuid().ToString("N"),
            ModelType = 1,
            VoiceType = long.Parse(profile.Voice.Trim(), CultureInfo.InvariantCulture),
            PrimaryLanguage = profile.Language.Trim() == "2" ? 2 : 1,
            Speed = ConvertSpeed(settings.Speed),
            SampleRate = 16000,
            Codec = "wav"
        });
        long timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var request = new HttpRequestMessage(HttpMethod.Post, $"https://{Host}/")
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };
        request.Headers.Host = Host;
        request.Headers.Add("X-TC-Action", "TextToVoice");
        request.Headers.Add("X-TC-Version", "2019-08-23");
        request.Headers.Add("X-TC-Timestamp", timestamp.ToString(CultureInfo.InvariantCulture));
        if (!string.IsNullOrWhiteSpace(profile.Region)) request.Headers.Add("X-TC-Region", profile.Region.Trim());
        request.Headers.TryAddWithoutValidation("Authorization", CreateAuthorization(profile.SecretId.Trim(), secretKey, body, timestamp));
        return request;
    }

    /// <summary>使用 UTC 日期和实际发送的 UTF-8 JSON 生成 TC3 签名；不返回或记录 SecretKey。</summary>
    internal static string CreateAuthorization(string secretId, string secretKey, string body, long timestamp)
    {
        string date = DateTimeOffset.FromUnixTimeSeconds(timestamp).UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        string scope = date + "/tts/tc3_request";
        string canonicalHeaders = $"content-type:application/json; charset=utf-8\nhost:{Host}\nx-tc-action:texttovoice\n";
        string canonicalRequest = "POST\n/\n\n" + canonicalHeaders + "\n" + SignedHeaders + "\n" + HashHex(body);
        string stringToSign = "TC3-HMAC-SHA256\n" + timestamp.ToString(CultureInfo.InvariantCulture) + "\n" + scope + "\n" + HashHex(canonicalRequest);
        byte[] dateKey = Hmac(Encoding.UTF8.GetBytes("TC3" + secretKey), date);
        byte[] serviceKey = Hmac(dateKey, "tts");
        byte[] signingKey = Hmac(serviceKey, "tc3_request");
        try
        {
            string signature = Convert.ToHexStringLower(Hmac(signingKey, stringToSign));
            return $"TC3-HMAC-SHA256 Credential={secretId}/{scope}, SignedHeaders={SignedHeaders}, Signature={signature}";
        }
        finally
        {
            CryptographicOperations.ZeroMemory(dateKey);
            CryptographicOperations.ZeroMemory(serviceKey);
            CryptographicOperations.ZeroMemory(signingKey);
        }
    }

    private static byte[] Hmac(byte[] key, string text) => HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(text));
    private static string HashHex(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    private static double ConvertSpeed(double multiplier)
    {
        // 服务的 Speed 是档位值；在官方列出的倍速锚点之间插值，1 倍速对应 0。
        double speed = multiplier switch
        {
            <= 1.2 => (multiplier - 1) / 0.2,
            <= 1.5 => 1 + (multiplier - 1.2) / 0.3,
            _ => 2 + (multiplier - 1.5) / 0.25
        };
        return Math.Round(speed, 2);
    }

    #endregion

    #region 响应音频和脱敏错误

    private static byte[] ReadAudio(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("Response", out JsonElement response)
            || response.ValueKind != JsonValueKind.Object)
            throw new AiException("腾讯云语音返回了无效数据。");
        if (response.TryGetProperty("Error", out JsonElement error))
        {
            string? code = error.ValueKind == JsonValueKind.Object && error.TryGetProperty("Code", out JsonElement errorCode)
                && errorCode.ValueKind == JsonValueKind.String ? errorCode.GetString() : null;
            throw new AiException(code switch
            {
                "UnsupportedOperation.AccountArrears" or "UnsupportedOperation.NoFreeAccount" or "UnsupportedOperation.PkgExhausted"
                    => "腾讯云语音额度不足，请到腾讯云控制台检查资源包及余额。",
                "UnsupportedOperation.ServerNotOpen" or "InvalidParameterValue.AppIdNotRegistered"
                    => "请先在腾讯云控制台开通语音合成服务。",
                "UnsupportedOperation.AuthorizationExpired" or "AuthFailure.SignatureExpire"
                    => "腾讯云语音签名已过期，请检查电脑时间是否准确。",
                "AuthFailure.SignatureFailure" or "AuthFailure.InvalidAuthorization" or "UnsupportedOperation.AuthorizationFailed"
                    => "腾讯云语音凭据或签名无效，请检查 SecretId 和 SecretKey。",
                _ => "腾讯云语音合成失败，请检查凭据、音色权限和账户额度。"
            });
        }
        if (!response.TryGetProperty("Audio", out JsonElement audio) || audio.ValueKind != JsonValueKind.String)
            throw new AiException("腾讯云语音未返回音频。");
        string encoded = audio.GetString() ?? "";
        if (encoded.Length == 0 || encoded.Length > (SpeechClient.MaximumAudioBytes + 2) / 3 * 4)
            throw new AiException("腾讯云语音返回了空音频或过大的音频。");
        try
        {
            byte[] audioArray = Convert.FromBase64String(encoded);
            if (audioArray.Length == 0 || audioArray.Length > SpeechClient.MaximumAudioBytes)
                throw new AiException("腾讯云语音返回了空音频或过大的音频。");
            return audioArray;
        }
        catch (FormatException) { throw new AiException("腾讯云语音返回了无效的音频编码。"); }
    }

    #endregion
}
