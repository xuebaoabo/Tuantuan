using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;

namespace Tuantuan.AI;

/// <summary>使用 Cartesia 2026-08-14 版原生接口生成 MP3；支持 Sonic 3 及更新型号。</summary>
internal sealed class CartesiaSpeechClient : IDisposable
{
    private const string ApiVersion = "2026-08-14";
    private readonly HttpClient _httpClient;

    internal CartesiaSpeechClient(HttpMessageHandler? handler = null) => _httpClient = SpeechHttp.CreateClient(handler);

    /// <summary>生成不超过 4096 字符的语音；取消和超时同时覆盖请求及音频接收。</summary>
    internal async Task<byte[]> GenerateAsync(SpeechSettings settings, string text, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        settings.ValidateCloudSpeech(SpeechProvider.Cartesia);
        SpeechHttp.ValidateText(text);
        CloudSpeechProfile profile = settings.Cartesia;
        string model = profile.Model.Trim();
        if (model is not ("sonic-3" or "sonic-3.5" or "sonic-3.6" or "sonic-latest"))
            throw new AiException("Cartesia 请选择 sonic-3、sonic-3.5、sonic-3.6 或 sonic-latest 模型。");

        var payload = new Dictionary<string, object>
        {
            ["model_id"] = model,
            ["transcript"] = text,
            ["voice"] = profile.Voice.Trim(),
            ["output_format"] = new { container = "mp3", sample_rate = 44100, bit_rate = 128000 },
            ["generation_config"] = new { speed = settings.Speed }
        };
        if (!string.IsNullOrWhiteSpace(profile.Language)) payload["language"] = profile.Language.Trim();
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://api.cartesia.ai/tts/bytes")
        {
            Content = JsonContent.Create(payload)
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", SpeechHttp.ReadSecret(profile.ProtectedApiKey, "Cartesia"));
        request.Headers.Add("Cartesia-Version", ApiVersion);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("audio/mpeg"));
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(settings.TimeoutSeconds));
        using HttpResponseMessage response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
        SpeechHttp.EnsureSuccess(response.StatusCode, "Cartesia");
        return await SpeechHttp.ReadMp3Async(response.Content, timeout.Token).ConfigureAwait(false);
    }

    public void Dispose() => _httpClient.Dispose();
}
