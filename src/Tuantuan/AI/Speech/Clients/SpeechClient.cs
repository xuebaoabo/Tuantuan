using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace Tuantuan.AI;

/// <summary>按所选服务生成有长度上限的 MP3 或 WAV；不自动重试、跟随重定向或切换服务。</summary>
internal sealed class SpeechClient : IDisposable
{
    internal const int MaximumInputCharacters = 4096;
    internal const int MaximumAudioBytes = 32 * 1024 * 1024;
    private readonly HttpClient _httpClient;
    private readonly AzureSpeechClient _azureClient;
    private readonly CosyVoiceSpeechClient _cosyVoiceClient;
    private readonly DoubaoSpeechClient _doubaoClient;
    private readonly MiniMaxSpeechClient _miniMaxClient;
    private readonly AliyunSpeechClient _aliyunClient;
    private readonly TencentSpeechClient _tencentClient;
    private readonly ElevenLabsSpeechClient _elevenLabsClient;
    private readonly CartesiaSpeechClient _cartesiaClient;
    private readonly WindowsSpeechClient _windowsClient;

    internal SpeechClient(HttpMessageHandler? handler = null, WindowsSpeechClient? windowsClient = null)
    {
        _windowsClient = windowsClient ?? new WindowsSpeechClient();
        _azureClient = new AzureSpeechClient(handler);
        _cosyVoiceClient = new CosyVoiceSpeechClient(handler);
        _doubaoClient = new DoubaoSpeechClient(handler);
        _miniMaxClient = new MiniMaxSpeechClient(handler);
        _aliyunClient = new AliyunSpeechClient(handler);
        _tencentClient = new TencentSpeechClient(handler);
        _elevenLabsClient = new ElevenLabsSpeechClient(handler);
        _cartesiaClient = new CartesiaSpeechClient(handler);
        _httpClient = new HttpClient(handler ?? new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
        {
            Timeout = Timeout.InfiniteTimeSpan
        };
    }

    /// <summary>生成完整语音；文本超长时拒绝请求，不截断。超时与取消覆盖请求和音频下载，取消异常由调用方处理。</summary>
    internal async Task<byte[]> GenerateAsync(SpeechSettings settings, string text, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (settings.Provider == SpeechProvider.Windows)
            return await _windowsClient.GenerateAsync(settings, text, cancellationToken).ConfigureAwait(false);
        if (settings.Provider is >= SpeechProvider.Doubao and <= SpeechProvider.Cartesia)
        {
            Task<byte[]> generation = settings.Provider switch
            {
                SpeechProvider.Doubao => _doubaoClient.GenerateAsync(settings, text, cancellationToken),
                SpeechProvider.MiniMax => _miniMaxClient.GenerateAsync(settings, text, cancellationToken),
                SpeechProvider.Aliyun => _aliyunClient.GenerateAsync(settings, text, cancellationToken),
                SpeechProvider.Tencent => _tencentClient.GenerateAsync(settings, text, cancellationToken),
                SpeechProvider.ElevenLabs => _elevenLabsClient.GenerateAsync(settings, text, cancellationToken),
                SpeechProvider.Cartesia => _cartesiaClient.GenerateAsync(settings, text, cancellationToken),
                _ => throw new AiException("请选择语音服务。")
            };
            return await generation.ConfigureAwait(false);
        }
        if (settings.Provider == SpeechProvider.Azure)
            return await _azureClient.GenerateAsync(settings, text, cancellationToken).ConfigureAwait(false);
        if (settings.Provider == SpeechProvider.CosyVoice)
            return await _cosyVoiceClient.GenerateAsync(settings, text, cancellationToken).ConfigureAwait(false);
        settings.Validate();
        if (string.IsNullOrWhiteSpace(text)) throw new AiException("没有可播放的文字。");
        if (text.Length > MaximumInputCharacters)
            throw new AiException($"一次语音最多支持 {MaximumInputCharacters} 个字符，请缩短文字或分段播放。");

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(settings.TimeoutSeconds));
        using HttpRequestMessage request = CreateRequest(settings, text);
        using HttpResponseMessage response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
        EnsureSuccess(response.StatusCode);
        return await ReadAudioAsync(response.Content, timeout.Token).ConfigureAwait(false);
    }

    /// <summary>将协议、网络和取消错误转换为可展示的提示，不显示服务原文、密钥或请求文字。</summary>
    internal static string DescribeFailure(Exception exception, bool isCancelled) => exception switch
    {
        OperationCanceledException when isCancelled => "已停止语音播放。",
        OperationCanceledException => "语音生成超时，请重试或增加语音请求超时。",
        AiException => exception.Message,
        HttpRequestException or IOException => "语音连接失败或中断，请检查网络与语音 API 地址。",
        _ => "语音生成失败，请重试或检查语音设置。"
    };

    public void Dispose()
    {
        _httpClient.Dispose();
        _azureClient.Dispose();
        _cosyVoiceClient.Dispose();
        _doubaoClient.Dispose();
        _miniMaxClient.Dispose();
        _aliyunClient.Dispose();
        _tencentClient.Dispose();
        _elevenLabsClient.Dispose();
        _cartesiaClient.Dispose();
    }

    #region 语音请求与音频校验

    private static HttpRequestMessage CreateRequest(SpeechSettings settings, string text)
    {
        AuthenticationHeaderValue? authorization = null;
        if (settings.Provider is SpeechProvider.OpenAi or SpeechProvider.SiliconFlow)
        {
            string key = AiSecret.Unprotect(settings.Provider == SpeechProvider.SiliconFlow
                ? settings.SiliconFlow.ProtectedApiKey : settings.ProtectedApiKey);
            if (string.IsNullOrWhiteSpace(key) || key.Any(character => char.IsControl(character) || char.IsWhiteSpace(character)))
                throw new AiException("语音 API Key 格式无效，请在语音设置中重新填写。");
            authorization = new AuthenticationHeaderValue("Bearer", key);
        }
        string model = settings.Model;
        string voice = settings.Voice;
        if (settings.Provider == SpeechProvider.Kokoro) { model = settings.KokoroModel; voice = settings.KokoroVoice; }
        else if (settings.Provider == SpeechProvider.SiliconFlow) { model = settings.SiliconFlow.Model; voice = settings.SiliconFlow.Voice; }
        var payload = new
        {
            model = model.Trim(),
            input = text,
            voice = voice.Trim(),
            response_format = "mp3",
            speed = settings.Speed
        };
        var request = new HttpRequestMessage(HttpMethod.Post, settings.GetSpeechUri())
        {
            Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json")
        };
        request.Headers.Authorization = authorization;
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("audio/mpeg"));
        return request;
    }

    private static async Task<byte[]> ReadAudioAsync(HttpContent content, CancellationToken cancellationToken)
    {
        long? expectedLength = content.Headers.ContentLength;
        if (expectedLength > MaximumAudioBytes) throw new AiException("语音文件过大，已停止接收，请缩短文字。");
        if (expectedLength == 0) throw new AiException("语音服务返回了空音频，请重试。");
        string? mediaType = content.Headers.ContentType?.MediaType;
        if (!string.Equals(mediaType, "audio/mpeg", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(mediaType, "audio/mp3", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(mediaType, "application/octet-stream", StringComparison.OrdinalIgnoreCase))
            throw new AiException("语音服务未返回 MP3 音频，请检查语音接口兼容性。");

        using Stream stream = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var audio = new MemoryStream();
        var buffer = new byte[81920];
        while (true)
        {
            int count = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (count == 0) break;
            if (audio.Length + count > MaximumAudioBytes)
                throw new AiException("语音文件过大，已停止接收，请缩短文字。");
            audio.Write(buffer, 0, count);
        }
        if (audio.Length == 0) throw new AiException("语音服务返回了空音频，请重试。");
        if (expectedLength.HasValue && expectedLength.Value != audio.Length)
            throw new AiException("语音文件未完整接收，请重试。");
        return audio.ToArray();
    }

    private static void EnsureSuccess(HttpStatusCode status)
    {
        if ((int)status is >= 200 and < 300) return;
        throw new AiException(status switch
        {
            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => "语音 API Key 无效或没有访问权限，请检查语音设置。",
            HttpStatusCode.PaymentRequired => "语音账户余额不足，请前往服务商账户检查。",
            HttpStatusCode.NotFound => "语音 API 地址或模型不存在，请检查语音设置。",
            HttpStatusCode.TooManyRequests => "语音请求过于频繁或额度受限，请稍后重试。",
            HttpStatusCode.BadRequest or HttpStatusCode.UnprocessableEntity => "语音服务拒绝了请求，请检查模型、音色和文字长度；可缩短文字后重试。",
            _ when (int)status is >= 300 and < 400 => "语音 API 地址发生重定向，请直接填写服务商提供的最终地址。",
            _ when (int)status >= 500 => "语音服务暂时不可用，请稍后重试。",
            _ => $"语音服务返回 HTTP {(int)status}，请检查语音设置后重试。"
        });
    }

    #endregion
}
