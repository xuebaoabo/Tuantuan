using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;

namespace Tuantuan.AI;

/// <summary>调用 ElevenLabs 原生文字转语音接口并返回 MP3，不重试或跟随重定向。</summary>
internal sealed class ElevenLabsSpeechClient : IDisposable
{
    private readonly HttpClient _httpClient;

    internal ElevenLabsSpeechClient(HttpMessageHandler? handler = null) => _httpClient = SpeechHttp.CreateClient(handler);

    /// <summary>生成不超过 4096 字符的语音；取消和超时同时覆盖请求及音频接收。</summary>
    internal async Task<byte[]> GenerateAsync(SpeechSettings settings, string text, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        settings.ValidateCloudSpeech(SpeechProvider.ElevenLabs);
        SpeechHttp.ValidateText(text);
        CloudSpeechProfile profile = settings.ElevenLabs;
        string voice = profile.Voice.Trim();
        if (voice.Any(character => !char.IsAsciiLetterOrDigit(character) && character is not ('-' or '_')))
            throw new AiException("ElevenLabs Voice ID 格式无效，请复制音色 ID，不要填写网址。");
        string model = profile.Model.Trim();
        bool hasSpeedControl = SupportsSpeed(model);
        if (!hasSpeedControl && settings.Speed != 1)
            throw new AiException("此 ElevenLabs 模型尚未接入语速控制，请设为 1 倍或使用 eleven_multilingual_v2。");

        var payload = new Dictionary<string, object> { ["text"] = text, ["model_id"] = model };
        // v3/v4 的语速能力不同；只向已确认兼容的 v2 模型发送 speed。
        if (hasSpeedControl) payload["voice_settings"] = new { speed = settings.Speed };
        using var request = new HttpRequestMessage(HttpMethod.Post,
            $"https://api.elevenlabs.io/v1/text-to-speech/{voice}?output_format=mp3_44100_128")
        {
            Content = JsonContent.Create(payload)
        };
        request.Headers.Add("xi-api-key", SpeechHttp.ReadSecret(profile.ProtectedApiKey, "ElevenLabs"));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("audio/mpeg"));
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(settings.TimeoutSeconds));
        using HttpResponseMessage response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
        SpeechHttp.EnsureSuccess(response.StatusCode, "ElevenLabs");
        return await SpeechHttp.ReadMp3Async(response.Content, timeout.Token).ConfigureAwait(false);
    }

    /// <summary>仅对已确认支持 speed 的 v2 系列启用数值语速。</summary>
    internal static bool SupportsSpeed(string model) => model is
        "eleven_multilingual_v2" or "eleven_flash_v2" or "eleven_flash_v2_5" or "eleven_turbo_v2" or "eleven_turbo_v2_5";

    public void Dispose() => _httpClient.Dispose();
}
