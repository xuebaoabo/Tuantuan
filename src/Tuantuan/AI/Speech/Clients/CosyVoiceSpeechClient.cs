using System.Buffers.Binary;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;

namespace Tuantuan.AI;

/// <summary>调用本机 CosyVoice 官方 FastAPI 服务，将其 16 位单声道 PCM 封装为 WAV。</summary>
internal sealed class CosyVoiceSpeechClient : IDisposable
{
    internal const int MaximumPromptAudioBytes = 10 * 1024 * 1024;
    private const int WaveHeaderBytes = 44;
    private readonly HttpClient _httpClient;

    internal CosyVoiceSpeechClient(HttpMessageHandler? handler = null)
    {
        _httpClient = new HttpClient(handler ?? new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
        {
            Timeout = Timeout.InfiniteTimeSpan
        };
    }

    /// <summary>上传文字及可选参考 WAV，返回完整 WAV；取消与秒制超时覆盖参考文件读取、请求和下载。</summary>
    internal async Task<byte[]> GenerateAsync(SpeechSettings settings, string text, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        settings.ValidateCosyVoice();
        if (string.IsNullOrWhiteSpace(text)) throw new AiException("没有可播放的文字。");
        if (text.Length > SpeechClient.MaximumInputCharacters)
            throw new AiException($"一次语音最多支持 {SpeechClient.MaximumInputCharacters} 个字符，请缩短文字或分段播放。");

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(settings.TimeoutSeconds));
        using HttpRequestMessage request = await CreateRequestAsync(settings, text, timeout.Token).ConfigureAwait(false);
        using HttpResponseMessage response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
        EnsureSuccess(response.StatusCode);
        byte[] pcmAudioArray = await ReadPcmAudioAsync(response.Content, timeout.Token).ConfigureAwait(false);
        return CreateWaveAudio(pcmAudioArray, settings.CosyVoiceSampleRate);
    }

    public void Dispose() => _httpClient.Dispose();

    #region 官方请求协议与参考音频

    private static async Task<HttpRequestMessage> CreateRequestAsync(SpeechSettings settings, string text, CancellationToken cancellationToken)
    {
        Uri address = settings.GetCosyVoiceUri();
        if (settings.CosyVoiceMode == CosyVoiceMode.Sft)
        {
            return new HttpRequestMessage(HttpMethod.Post, address)
            {
                Content = new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["tts_text"] = text,
                    ["spk_id"] = settings.CosyVoiceSpeaker.Trim()
                })
            };
        }

        byte[] promptAudioArray = await ReadPromptAudioAsync(settings.CosyVoicePromptAudioPath, cancellationToken).ConfigureAwait(false);
        var content = new MultipartFormDataContent();
        content.Add(new StringContent(text, Encoding.UTF8), "tts_text");
        content.Add(new StringContent(settings.CosyVoicePromptText, Encoding.UTF8), "prompt_text");
        var promptContent = new ByteArrayContent(promptAudioArray);
        promptContent.Headers.ContentType = new MediaTypeHeaderValue("audio/wav");
        // 固定上传文件名，避免把本机路径或原始文件名发送给服务。
        content.Add(promptContent, "prompt_wav", "prompt.wav");
        return new HttpRequestMessage(HttpMethod.Post, address) { Content = content };
    }

    private static async Task<byte[]> ReadPromptAudioAsync(string path, CancellationToken cancellationToken)
    {
        try
        {
            await using var stream = new FileStream(path.Trim(), FileMode.Open, FileAccess.Read, FileShare.Read,
                81920, FileOptions.Asynchronous | FileOptions.SequentialScan);
            if (stream.Length > MaximumPromptAudioBytes)
                throw new AiException("CosyVoice 参考音频不能超过 10 MiB，请选择较短的 WAV 文件。");
            using var audio = new MemoryStream();
            var buffer = new byte[81920];
            while (true)
            {
                int count = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                if (count == 0) break;
                if (audio.Length + count > MaximumPromptAudioBytes)
                    throw new AiException("CosyVoice 参考音频不能超过 10 MiB，请选择较短的 WAV 文件。");
                audio.Write(buffer, 0, count);
            }
            byte[] promptAudioArray = audio.ToArray();
            if (promptAudioArray.Length < WaveHeaderBytes
                || !promptAudioArray.AsSpan(0, 4).SequenceEqual("RIFF"u8)
                || !promptAudioArray.AsSpan(8, 4).SequenceEqual("WAVE"u8))
                throw new AiException("CosyVoice 参考音频须为有效的 WAV 文件。");
            return promptAudioArray;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            throw new AiException("无法读取 CosyVoice 参考音频，请选择存在且可读取的本机 WAV 文件。");
        }
    }

    #endregion

    #region PCM 接收与 WAV 封装

    private static async Task<byte[]> ReadPcmAudioAsync(HttpContent content, CancellationToken cancellationToken)
    {
        long? expectedLength = content.Headers.ContentLength;
        if (expectedLength > SpeechClient.MaximumAudioBytes - WaveHeaderBytes)
            throw new AiException("语音文件过大，已停止接收，请缩短文字。");
        if (expectedLength == 0) throw new AiException("语音服务返回了空音频，请重试。");
        string? mediaType = content.Headers.ContentType?.MediaType;
        // 官方 StreamingResponse 未声明类型；不把 JSON/HTML 错误页当成 PCM 播放。
        if (mediaType is not null && !string.Equals(mediaType, "application/octet-stream", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(mediaType, "audio/pcm", StringComparison.OrdinalIgnoreCase))
            throw new AiException("CosyVoice 服务未返回原始 PCM 音频，请使用官方 FastAPI 接口。");

        using Stream stream = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var audio = new MemoryStream();
        var buffer = new byte[81920];
        while (true)
        {
            int count = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (count == 0) break;
            if (audio.Length + count > SpeechClient.MaximumAudioBytes - WaveHeaderBytes)
                throw new AiException("语音文件过大，已停止接收，请缩短文字。");
            audio.Write(buffer, 0, count);
        }
        if (audio.Length == 0) throw new AiException("语音服务返回了空音频，请重试。");
        if (expectedLength.HasValue && expectedLength.Value != audio.Length)
            throw new AiException("语音文件未完整接收，请重试。");
        if (audio.Length % sizeof(short) != 0)
            throw new AiException("CosyVoice 返回的 PCM 音频不完整，请重试。");
        return audio.ToArray();
    }

    private static byte[] CreateWaveAudio(byte[] pcmAudioArray, int sampleRate)
    {
        byte[] waveAudioArray = new byte[WaveHeaderBytes + pcmAudioArray.Length];
        Span<byte> header = waveAudioArray.AsSpan(0, WaveHeaderBytes);
        "RIFF"u8.CopyTo(header);
        BinaryPrimitives.WriteInt32LittleEndian(header[4..], waveAudioArray.Length - 8);
        "WAVEfmt "u8.CopyTo(header[8..]);
        BinaryPrimitives.WriteInt32LittleEndian(header[16..], 16);
        BinaryPrimitives.WriteInt16LittleEndian(header[20..], 1);
        BinaryPrimitives.WriteInt16LittleEndian(header[22..], 1);
        BinaryPrimitives.WriteInt32LittleEndian(header[24..], sampleRate);
        BinaryPrimitives.WriteInt32LittleEndian(header[28..], sampleRate * sizeof(short));
        BinaryPrimitives.WriteInt16LittleEndian(header[32..], sizeof(short));
        BinaryPrimitives.WriteInt16LittleEndian(header[34..], 16);
        "data"u8.CopyTo(header[36..]);
        BinaryPrimitives.WriteInt32LittleEndian(header[40..], pcmAudioArray.Length);
        pcmAudioArray.CopyTo(waveAudioArray, WaveHeaderBytes);
        return waveAudioArray;
    }

    private static void EnsureSuccess(HttpStatusCode status)
    {
        if ((int)status is >= 200 and < 300) return;
        throw new AiException(status switch
        {
            HttpStatusCode.NotFound => "CosyVoice API 路径不存在，请启动官方 FastAPI 服务并检查地址。",
            HttpStatusCode.BadRequest or HttpStatusCode.UnprocessableEntity => "CosyVoice 拒绝了请求，请检查推理模式、音色和参考音频设置。",
            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => "CosyVoice 服务拒绝了访问，请检查服务配置。",
            HttpStatusCode.TooManyRequests => "CosyVoice 服务繁忙，请稍后重试。",
            _ when (int)status is >= 300 and < 400 => "CosyVoice API 地址发生重定向，请填写本机服务的最终地址。",
            _ when (int)status >= 500 => "CosyVoice 生成失败，请检查已加载的模型、音色、参考音频及服务端日志。",
            _ => $"CosyVoice 服务返回 HTTP {(int)status}，请检查语音设置后重试。"
        });
    }

    #endregion
}
