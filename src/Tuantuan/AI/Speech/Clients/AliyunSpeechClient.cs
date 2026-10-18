using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace Tuantuan.AI;

/// <summary>调用百炼 Qwen TTS，下载官方 OSS 的 WAV 并合并长文本分段；下载时不携带 API Key。</summary>
internal sealed class AliyunSpeechClient : IDisposable
{
    private const int MaximumSegmentCharacters = 600;
    private const int MaximumJsonBytes = 1024 * 1024;
    private const string ProviderName = "阿里云百炼语音";
    private readonly HttpClient _httpClient;

    internal AliyunSpeechClient(HttpMessageHandler? handler = null) => _httpClient = SpeechHttp.CreateClient(handler);

    /// <summary>按 600 字符分段请求并返回完整 PCM WAV；取消与总超时涵盖所有分段及下载。</summary>
    internal async Task<byte[]> GenerateAsync(SpeechSettings settings, string text, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        settings.ValidateCloudSpeech(SpeechProvider.Aliyun);
        SpeechHttp.ValidateText(text);
        string key = SpeechHttp.ReadSecret(settings.Aliyun.ProtectedApiKey, ProviderName);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(settings.TimeoutSeconds));
        using var audio = new WaveSpeechAudio();
        // 旧 Qwen-TTS 使用 512 token 限制；UTF-8 字节上限是无需新增 tokenizer 的保守分段边界。
        int maximumUtf8Bytes = settings.Aliyun.Model.StartsWith("qwen3-tts", StringComparison.OrdinalIgnoreCase) ? int.MaxValue : 480;
        foreach (string segment in WaveSpeechAudio.SplitText(text, MaximumSegmentCharacters, maximumUtf8Bytes))
        {
            timeout.Token.ThrowIfCancellationRequested();
            using HttpRequestMessage request = CreateRequest(settings.Aliyun, key, segment);
            using HttpResponseMessage response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            SpeechHttp.EnsureSuccess(response.StatusCode, ProviderName);
            using JsonDocument document = await SpeechHttp.ReadJsonAsync(response.Content, MaximumJsonBytes, timeout.Token).ConfigureAwait(false);
            Uri audioUri = ReadAudioUri(document.RootElement);
            // OSS 预签名查询参数只用于此次下载；API 鉴权不写入共享默认 Header，也不随下载请求转发。
            using var download = new HttpRequestMessage(HttpMethod.Get, audioUri);
            using HttpResponseMessage audioResponse = await _httpClient.SendAsync(download, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            SpeechHttp.EnsureSuccess(audioResponse.StatusCode, ProviderName);
            byte[] segmentAudio = await SpeechHttp.ReadBytesAsync(audioResponse.Content, SpeechClient.MaximumAudioBytes, timeout.Token).ConfigureAwait(false);
            audio.Append(segmentAudio);
        }
        timeout.Token.ThrowIfCancellationRequested();
        return audio.ToWave();
    }

    public void Dispose() => _httpClient.Dispose();

    #region 百炼请求和下载地址校验

    private static HttpRequestMessage CreateRequest(CloudSpeechProfile profile, string key, string text)
    {
        string host = profile.Region.Trim().ToLowerInvariant() switch
        {
            "cn-beijing" => "dashscope.aliyuncs.com",
            "ap-southeast-1" => "dashscope-intl.aliyuncs.com",
            _ => throw new AiException("百炼语音区域须为 cn-beijing 或 ap-southeast-1。")
        };
        string body = JsonSerializer.Serialize(new
        {
            model = profile.Model.Trim(),
            input = new { text, voice = profile.Voice.Trim(), language_type = string.IsNullOrWhiteSpace(profile.Language) ? "Auto" : profile.Language.Trim() }
        });
        var request = new HttpRequestMessage(HttpMethod.Post, $"https://{host}/api/v1/services/aigc/multimodal-generation/generation")
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        return request;
    }

    private static Uri ReadAudioUri(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object
            || root.TryGetProperty("code", out JsonElement code) && code.ValueKind == JsonValueKind.String && !string.IsNullOrEmpty(code.GetString()))
            throw new AiException("百炼语音合成失败，请检查 Key、模型权限和账户额度。");
        if (root.TryGetProperty("status_code", out JsonElement status)
            && (status.ValueKind != JsonValueKind.Number || !status.TryGetInt32(out int statusCode) || statusCode is < 200 or >= 300))
            throw new AiException("百炼语音合成失败，请检查模型、音色和账户额度。");
        if (!root.TryGetProperty("output", out JsonElement output) || output.ValueKind != JsonValueKind.Object
            || !output.TryGetProperty("audio", out JsonElement audio) || audio.ValueKind != JsonValueKind.Object
            || !audio.TryGetProperty("url", out JsonElement url) || url.ValueKind != JsonValueKind.String
            || !Uri.TryCreate(url.GetString(), UriKind.Absolute, out Uri? address)
            || address.Scheme is not ("http" or "https") || !address.IsDefaultPort
            || address.UserInfo.Length != 0 || address.Fragment.Length != 0 || address.IsLoopback
            || !IsOfficialAudioHost(address.IdnHost))
            throw new AiException("百炼语音未返回有效的官方音频下载地址。");

        // 官方示例会返回 HTTP 的 OSS 预签名 URL；OSS 签名不绑定协议，保持路径和查询并强制 TLS。
        return address.Scheme == Uri.UriSchemeHttps ? address : new Uri("https://" + address.Authority + address.PathAndQuery);
    }

    private static bool IsOfficialAudioHost(string host)
    {
        string[] labelArray = host.ToLowerInvariant().Split('.');
        return labelArray.Length == 4 && labelArray[0].StartsWith("dashscope-result-", StringComparison.Ordinal)
            && labelArray[0].Length > "dashscope-result-".Length
            && labelArray[1].StartsWith("oss-", StringComparison.Ordinal)
            && labelArray[1].Length > "oss-".Length
            && labelArray[2] == "aliyuncs" && labelArray[3] == "com";
    }

    #endregion
}
