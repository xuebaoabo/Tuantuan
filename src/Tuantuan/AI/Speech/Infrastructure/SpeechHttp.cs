using System.Net;
using System.Net.Http;
using System.Text.Json;

namespace Tuantuan.AI;

/// <summary>云端语音适配器的有界接收与安全错误边界；不自动重试或跟随重定向。</summary>
internal static class SpeechHttp
{
    /// <summary>默认拥有处理器；测试或路由注入的处理器由调用方管理。</summary>
    internal static HttpClient CreateClient(HttpMessageHandler? handler = null) => new(
        handler ?? new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false }, disposeHandler: handler is null)
    {
        Timeout = Timeout.InfiniteTimeSpan
    };

    internal static void ValidateText(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) throw new AiException("没有可播放的文字。");
        if (text.Length > SpeechClient.MaximumInputCharacters)
            throw new AiException($"一次语音最多支持 {SpeechClient.MaximumInputCharacters} 个字符，请缩短文字或分段播放。");
    }

    internal static string ReadSecret(string encrypted, string provider)
    {
        string secret = AiSecret.Unprotect(encrypted);
        if (string.IsNullOrWhiteSpace(secret) || secret.Any(character => char.IsControl(character) || char.IsWhiteSpace(character)))
            throw new AiException($"{provider}凭据无效，请在语音设置中重新填写。");
        return secret;
    }

    internal static void EnsureSuccess(HttpStatusCode status, string provider)
    {
        if ((int)status is >= 200 and < 300) return;
        throw new AiException(status switch
        {
            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => $"{provider}凭据无效或权限不足，请检查语音设置及服务开通状态。",
            HttpStatusCode.NotFound => $"{provider}接口、模型或音色不存在，请检查语音设置。",
            HttpStatusCode.TooManyRequests or HttpStatusCode.PaymentRequired => $"{provider}额度不足或请求受限，请到服务商控制台检查。",
            HttpStatusCode.BadRequest or HttpStatusCode.UnprocessableEntity => $"{provider}拒绝了请求，请检查模型、音色、语速和文字长度。",
            _ when (int)status is >= 300 and < 400 => $"{provider}接口发生重定向，已停止请求。",
            _ when (int)status >= 500 => $"{provider}暂时不可用，请稍后重试。",
            _ => $"{provider}返回 HTTP {(int)status}，请检查配置后重试。"
        });
    }

    internal static async Task<byte[]> ReadBytesAsync(HttpContent content, int maximumBytes, CancellationToken cancellationToken)
    {
        long? expectedLength = content.Headers.ContentLength;
        if (expectedLength > maximumBytes) throw new AiException("语音响应过大，已停止接收，请缩短文字。");
        if (expectedLength == 0) throw new AiException("语音服务返回了空响应。");
        using Stream stream = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var output = new MemoryStream();
        var buffer = new byte[81920];
        while (true)
        {
            int count = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (count == 0) break;
            if (output.Length + count > maximumBytes) throw new AiException("语音响应过大，已停止接收，请缩短文字。");
            output.Write(buffer, 0, count);
        }
        if (output.Length == 0 || expectedLength.HasValue && expectedLength != output.Length)
            throw new AiException("语音响应为空或未完整接收，请重试。");
        return output.ToArray();
    }

    internal static async Task<byte[]> ReadMp3Async(HttpContent content, CancellationToken cancellationToken)
    {
        string? type = content.Headers.ContentType?.MediaType;
        if (!string.Equals(type, "audio/mpeg", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(type, "audio/mp3", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(type, "application/octet-stream", StringComparison.OrdinalIgnoreCase))
            throw new AiException("语音服务未返回 MP3 音频，请检查接口兼容性。");
        return await ReadBytesAsync(content, SpeechClient.MaximumAudioBytes, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>返回的 JSON 文档由调用方释放。</summary>
    internal static async Task<JsonDocument> ReadJsonAsync(HttpContent content, int maximumBytes, CancellationToken cancellationToken)
    {
        byte[] json = await ReadBytesAsync(content, maximumBytes, cancellationToken).ConfigureAwait(false);
        try { return JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 32 }); }
        catch (JsonException) { throw new AiException("语音服务返回了无法解析的数据。"); }
    }
}
