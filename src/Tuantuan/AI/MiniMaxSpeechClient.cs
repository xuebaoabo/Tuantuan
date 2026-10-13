using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace Tuantuan.AI;

/// <summary>调用 MiniMax 国内同步语音接口，校验业务状态并解码十六进制 MP3；不下载返回的第三方 URL。</summary>
internal sealed class MiniMaxSpeechClient : IDisposable
{
    private const string ProviderName = "MiniMax";
    private const int MaximumResponseBytes = SpeechClient.MaximumAudioBytes * 2 + 256 * 1024;
    private readonly HttpClient _httpClient;

    internal MiniMaxSpeechClient(HttpMessageHandler? handler = null) => _httpClient = SpeechHttp.CreateClient(handler);

    /// <summary>生成完整 MP3；取消和超时覆盖整个请求与下载，业务错误不会返回部分音频。</summary>
    internal async Task<byte[]> GenerateAsync(SpeechSettings settings, string text, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        settings.ValidateCloudSpeech(SpeechProvider.MiniMax);
        SpeechHttp.ValidateText(text);
        string apiKey = SpeechHttp.ReadSecret(settings.MiniMax.ProtectedApiKey, ProviderName);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(settings.TimeoutSeconds));
        string payload = JsonSerializer.Serialize(new
        {
            model = settings.MiniMax.Model.Trim(),
            text,
            stream = false,
            voice_setting = new { voice_id = settings.MiniMax.Voice.Trim(), speed = settings.Speed, vol = 1, pitch = 0 },
            audio_setting = new { sample_rate = 32000, bitrate = 128000, format = "mp3", channel = 1 },
            output_format = "hex"
        });
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://api.minimax.cn/v1/t2a_v2")
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/json")
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        using HttpResponseMessage response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
        SpeechHttp.EnsureSuccess(response.StatusCode, ProviderName);
        using JsonDocument document = await SpeechHttp.ReadJsonAsync(response.Content, MaximumResponseBytes, timeout.Token).ConfigureAwait(false);
        byte[] audio = ParseAudio(document.RootElement);
        timeout.Token.ThrowIfCancellationRequested();
        return audio;
    }

    public void Dispose() => _httpClient.Dispose();

    private static byte[] ParseAudio(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("base_resp", out JsonElement status)
            || status.ValueKind != JsonValueKind.Object
            || !status.TryGetProperty("status_code", out JsonElement codeElement)
            || codeElement.ValueKind != JsonValueKind.Number || !codeElement.TryGetInt32(out int code))
            throw new AiException("MiniMax 返回了无效的业务状态。");
        if (code != 0)
            throw new AiException($"MiniMax 语音合成失败（错误码 {code}），请检查 API Key、余额、模型和音色。");
        if (!root.TryGetProperty("data", out JsonElement data) || data.ValueKind != JsonValueKind.Object
            || !data.TryGetProperty("status", out JsonElement completion) || completion.ValueKind != JsonValueKind.Number
            || !completion.TryGetInt32(out int completionCode) || completionCode != 2
            || !data.TryGetProperty("audio", out JsonElement audioElement) || audioElement.ValueKind != JsonValueKind.String)
            throw new AiException("MiniMax 未返回完整音频，请重试。");

        string encodedAudio = audioElement.GetString()!;
        if (encodedAudio.Length == 0 || encodedAudio.Length % 2 != 0)
            throw new AiException("MiniMax 返回了空音频或无效的音频编码。");
        if (encodedAudio.Length / 2 > SpeechClient.MaximumAudioBytes)
            throw new AiException("语音文件过大，已停止接收，请缩短文字。");
        byte[] audio;
        try { audio = Convert.FromHexString(encodedAudio); }
        catch (FormatException) { throw new AiException("MiniMax 返回了无效的音频编码。"); }
        if (root.TryGetProperty("extra_info", out JsonElement details) && details.ValueKind != JsonValueKind.Null)
        {
            if (details.ValueKind != JsonValueKind.Object)
                throw new AiException("MiniMax 返回了无效的音频信息。");
            if (details.TryGetProperty("audio_format", out JsonElement format)
                && (format.ValueKind != JsonValueKind.String || !string.Equals(format.GetString(), "mp3", StringComparison.OrdinalIgnoreCase)))
                throw new AiException("MiniMax 未返回 MP3 音频。");
            if (details.TryGetProperty("audio_size", out JsonElement size)
                && (size.ValueKind != JsonValueKind.Number || !size.TryGetInt64(out long expectedSize) || expectedSize != audio.Length))
                throw new AiException("MiniMax 音频长度与响应信息不一致，请重试。");
        }
        return audio;
    }
}
