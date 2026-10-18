using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Xml;

namespace Tuantuan.AI;

/// <summary>调用 Azure Speech 区域接口并返回 MP3；不自动重试、跟随重定向或切换服务。</summary>
internal sealed class AzureSpeechClient : IDisposable
{
    internal const int MaximumInputCharacters = 4096;
    internal const int MaximumAudioBytes = 32 * 1024 * 1024;
    private const string SynthesisNamespace = "http://www.w3.org/2001/10/synthesis";
    private readonly HttpClient _httpClient;

    internal AzureSpeechClient(HttpMessageHandler? handler = null)
    {
        _httpClient = new HttpClient(handler ?? new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
        {
            Timeout = Timeout.InfiniteTimeSpan
        };
    }

    /// <summary>以文字内容生成语音，拒绝超长或无法用 XML 表示的文字；超时与取消覆盖请求和下载。</summary>
    internal async Task<byte[]> GenerateAsync(SpeechSettings settings, string text, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        settings.ValidateAzure();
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

    public void Dispose() => _httpClient.Dispose();

    #region 请求与 SSML

    private static HttpRequestMessage CreateRequest(SpeechSettings settings, string text)
    {
        string key = AiSecret.Unprotect(settings.AzureProtectedApiKey);
        if (string.IsNullOrWhiteSpace(key) || key.Any(character => char.IsControl(character) || char.IsWhiteSpace(character)))
            throw new AiException("Azure Speech Key 格式无效，请在语音设置中重新填写。");
        string ssml = CreateSsml(settings, text);
        var request = new HttpRequestMessage(HttpMethod.Post, settings.GetAzureSpeechUri())
        {
            Content = new StringContent(ssml, Encoding.UTF8, "application/ssml+xml")
        };
        request.Headers.Add("Ocp-Apim-Subscription-Key", key);
        request.Headers.Add("X-Microsoft-OutputFormat", "audio-24khz-48kbitrate-mono-mp3");
        request.Headers.UserAgent.ParseAdd("Tuantuan");
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("audio/mpeg"));
        return request;
    }

    private static string CreateSsml(SpeechSettings settings, string text)
    {
        string voice = settings.AzureVoice.Trim();
        try
        {
            XmlConvert.VerifyXmlChars(text);
            XmlConvert.VerifyXmlChars(voice);
        }
        catch (XmlException)
        {
            throw new AiException("文字或 Azure 音色包含无效字符，请调整后重试。");
        }

        int localeEnd = voice.LastIndexOf('-');
        string language = localeEnd > 0 ? voice[..localeEnd] : "zh-CN";
        var ssml = new StringBuilder();
        using (XmlWriter writer = XmlWriter.Create(ssml, new XmlWriterSettings
        {
            OmitXmlDeclaration = true,
            NewLineHandling = NewLineHandling.Entitize
        }))
        {
            writer.WriteStartElement("speak", SynthesisNamespace);
            writer.WriteAttributeString("version", "1.0");
            writer.WriteAttributeString("xml", "lang", null, language);
            writer.WriteStartElement("voice", SynthesisNamespace);
            writer.WriteAttributeString("name", voice);
            writer.WriteStartElement("prosody", SynthesisNamespace);
            writer.WriteAttributeString("rate", settings.Speed.ToString(CultureInfo.InvariantCulture));
            // 回复和译文始终作为文本写入，不能通过标签触发外部音频或修改声音。
            writer.WriteString(text);
            writer.WriteEndElement();
            writer.WriteEndElement();
            writer.WriteEndElement();
        }
        return ssml.ToString();
    }

    #endregion

    #region 音频校验与错误提示

    private static async Task<byte[]> ReadAudioAsync(HttpContent content, CancellationToken cancellationToken)
    {
        long? expectedLength = content.Headers.ContentLength;
        if (expectedLength > MaximumAudioBytes) throw new AiException("语音文件过大，已停止接收，请缩短文字。");
        if (expectedLength == 0) throw new AiException("Azure Speech 返回了空音频，请重试。");
        string? mediaType = content.Headers.ContentType?.MediaType;
        if (!string.Equals(mediaType, "audio/mpeg", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(mediaType, "audio/mp3", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(mediaType, "application/octet-stream", StringComparison.OrdinalIgnoreCase))
            throw new AiException("Azure Speech 未返回 MP3 音频，请检查区域和音色设置。");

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
        if (audio.Length == 0) throw new AiException("Azure Speech 返回了空音频，请重试。");
        if (expectedLength.HasValue && expectedLength.Value != audio.Length)
            throw new AiException("语音文件未完整接收，请重试。");
        return audio.ToArray();
    }

    private static void EnsureSuccess(HttpStatusCode status)
    {
        if ((int)status is >= 200 and < 300) return;
        throw new AiException(status switch
        {
            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => "Azure Speech Key 无效、区域不匹配或没有访问权限，请检查语音设置。",
            HttpStatusCode.PaymentRequired => "Azure Speech 账户余额不足，请前往 Azure 账户检查。",
            HttpStatusCode.NotFound => "Azure Speech 区域或音色不存在，请检查语音设置。",
            HttpStatusCode.TooManyRequests => "Azure Speech 请求过于频繁或额度受限，请稍后重试。",
            HttpStatusCode.BadRequest or HttpStatusCode.UnprocessableEntity => "Azure Speech 拒绝了请求，请检查音色和语速；可缩短文字后重试。",
            _ when (int)status is >= 300 and < 400 => "Azure Speech 接口发生重定向，已停止请求，请检查区域设置。",
            _ when (int)status >= 500 => "Azure Speech 暂时不可用，请稍后重试。",
            _ => $"Azure Speech 返回 HTTP {(int)status}，请检查语音设置后重试。"
        });
    }

    #endregion
}
