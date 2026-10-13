using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace Tuantuan.AI;

/// <summary>调用豆包语音新版 HTTP 接口，合并完整响应中的 MP3 分片；只向官方主机发送独立 API Key。</summary>
internal sealed class DoubaoSpeechClient : IDisposable
{
    private const string ProviderName = "豆包语音";
    private const int MaximumResponseBytes = 48 * 1024 * 1024;
    private readonly HttpClient _httpClient;

    internal DoubaoSpeechClient(HttpMessageHandler? handler = null) => _httpClient = SpeechHttp.CreateClient(handler);

    /// <summary>生成 MP3；取消和超时覆盖请求与接收，不重试计费请求，不播放部分失败的响应。</summary>
    internal async Task<byte[]> GenerateAsync(SpeechSettings settings, string text, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        settings.ValidateCloudSpeech(SpeechProvider.Doubao);
        SpeechHttp.ValidateText(text);
        string apiKey = SpeechHttp.ReadSecret(settings.Doubao.ProtectedApiKey, ProviderName);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(settings.TimeoutSeconds));
        string payload = JsonSerializer.Serialize(new
        {
            req_params = new
            {
                text,
                speaker = settings.Doubao.Voice.Trim(),
                audio_params = new
                {
                    format = "mp3",
                    sample_rate = 24000,
                    speech_rate = (int)Math.Round((settings.Speed - 1) * 100, MidpointRounding.AwayFromZero)
                }
            }
        });
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://openspeech.bytedance.com/api/v3/tts/unidirectional")
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/json")
        };
        request.Headers.Add("X-Api-Key", apiKey);
        request.Headers.Add("X-Api-Resource-Id", settings.Doubao.ResourceId.Trim());
        request.Headers.Add("X-Api-Request-Id", Guid.NewGuid().ToString("D"));
        using HttpResponseMessage response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
        SpeechHttp.EnsureSuccess(response.StatusCode, ProviderName);
        byte[] responseBytes = await SpeechHttp.ReadBytesAsync(response.Content, MaximumResponseBytes, timeout.Token).ConfigureAwait(false);
        return ParseAudio(responseBytes, timeout.Token);
    }

    public void Dispose() => _httpClient.Dispose();

    private static byte[] ParseAudio(byte[] responseBytes, CancellationToken cancellationToken)
    {
        using var audio = new MemoryStream();
        try
        {
            // 官方 HTTP 响应是连续 JSON 对象；允许空白分隔和对象内换行，不依赖 HTTP 分块边界。
            var reader = new Utf8JsonReader(responseBytes, new JsonReaderOptions { AllowMultipleValues = true, MaxDepth = 32 });
            bool hasCompleted = false;
            while (reader.Read())
            {
                cancellationToken.ThrowIfCancellationRequested();
                using JsonDocument frame = JsonDocument.ParseValue(ref reader);
                JsonElement root = frame.RootElement;
                if (hasCompleted || root.ValueKind != JsonValueKind.Object
                    || !root.TryGetProperty("code", out JsonElement codeElement)
                    || codeElement.ValueKind != JsonValueKind.Number || !codeElement.TryGetInt32(out int code))
                    throw new AiException("豆包语音返回了无效的响应结构。");
                if (code == 20000000) hasCompleted = true;
                else if (code != 0)
                    throw new AiException($"豆包语音合成失败（错误码 {code}），请检查服务开通、API Key、资源 ID 和音色。");

                if (!root.TryGetProperty("data", out JsonElement audioElement) || audioElement.ValueKind == JsonValueKind.Null)
                    continue;
                if (audioElement.ValueKind != JsonValueKind.String)
                    throw new AiException("豆包语音返回了无效的音频数据。");
                string encodedAudio = audioElement.GetString()!;
                if (encodedAudio.Length == 0) continue;
                byte[] chunk = Convert.FromBase64String(encodedAudio);
                if (audio.Length + chunk.Length > SpeechClient.MaximumAudioBytes)
                    throw new AiException("语音文件过大，已停止接收，请缩短文字。");
                audio.Write(chunk);
            }
        }
        catch (JsonException) { throw new AiException("豆包语音返回了无法解析或不完整的数据。"); }
        catch (FormatException) { throw new AiException("豆包语音返回了无效的音频编码。"); }

        cancellationToken.ThrowIfCancellationRequested();
        // 新版接口以 code=0 的音频帧和正常 HTTP EOF 完成，兼容带 20000000 结束帧的响应。
        if (audio.Length == 0) throw new AiException("豆包语音返回了空音频，请检查音色设置。");
        return audio.ToArray();
    }
}
