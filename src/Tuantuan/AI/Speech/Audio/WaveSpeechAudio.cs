using System.Buffers.Binary;
using System.Text;

namespace Tuantuan.AI;

/// <summary>按服务限制切分文字，并有界合并格式一致的 PCM WAV；不重复保留已合并的音频段。</summary>
internal sealed class WaveSpeechAudio : IDisposable
{
    private const int HeaderBytes = 44;
    private readonly MemoryStream _sampleStream = new();
    private byte[]? _formatArray;

    /// <summary>逐段验证 RIFF、PCM 格式与数据长度，拒绝格式变化及超过 32 MiB 的合成结果。</summary>
    internal void Append(byte[] audio)
    {
        if (audio.Length < HeaderBytes || audio.Length > SpeechClient.MaximumAudioBytes
            || !audio.AsSpan(0, 4).SequenceEqual("RIFF"u8)
            || !audio.AsSpan(8, 4).SequenceEqual("WAVE"u8)
            || BinaryPrimitives.ReadUInt32LittleEndian(audio.AsSpan(4, 4)) != audio.Length - 8)
            throw new AiException("语音服务返回了无效或不完整的 WAV 音频。");

        ReadOnlySpan<byte> format = default;
        ReadOnlySpan<byte> samples = default;
        int position = 12;
        while (position + 8 <= audio.Length)
        {
            ReadOnlySpan<byte> chunkName = audio.AsSpan(position, 4);
            uint chunkLength = BinaryPrimitives.ReadUInt32LittleEndian(audio.AsSpan(position + 4, 4));
            position += 8;
            if (chunkLength > audio.Length - position)
                throw new AiException("语音服务返回了不完整的 WAV 音频。");
            int length = (int)chunkLength;
            if (chunkName.SequenceEqual("fmt "u8))
            {
                if (!format.IsEmpty || length < 16)
                    throw new AiException("语音服务返回了无效的 WAV 格式。");
                format = audio.AsSpan(position, 16);
            }
            else if (chunkName.SequenceEqual("data"u8))
            {
                if (!samples.IsEmpty || length == 0)
                    throw new AiException("语音服务返回了空音频或重复的数据段。");
                samples = audio.AsSpan(position, length);
            }
            position += length + (length & 1);
        }

        if (position != audio.Length || format.IsEmpty || samples.IsEmpty)
            throw new AiException("语音服务返回了无效或空的 WAV 音频。");
        ushort channels = BinaryPrimitives.ReadUInt16LittleEndian(format[2..]);
        uint sampleRate = BinaryPrimitives.ReadUInt32LittleEndian(format[4..]);
        uint byteRate = BinaryPrimitives.ReadUInt32LittleEndian(format[8..]);
        ushort blockAlign = BinaryPrimitives.ReadUInt16LittleEndian(format[12..]);
        ushort bitsPerSample = BinaryPrimitives.ReadUInt16LittleEndian(format[14..]);
        if (BinaryPrimitives.ReadUInt16LittleEndian(format) != 1 || channels is < 1 or > 2
            || sampleRate is < 8000 or > 192000 || bitsPerSample != 16
            || blockAlign != channels * 2 || byteRate != sampleRate * blockAlign
            || samples.Length % blockAlign != 0)
            throw new AiException("语音服务未返回支持的 16 位 PCM WAV 音频。");
        if (_formatArray is not null && !format.SequenceEqual(_formatArray))
            throw new AiException("语音分段的音频格式不一致，请检查模型和音色。");
        if (_sampleStream.Length + samples.Length + HeaderBytes > SpeechClient.MaximumAudioBytes)
            throw new AiException("语音文件过大，已停止接收，请缩短文字。");
        _formatArray ??= format.ToArray();
        _sampleStream.Write(samples);
    }

    internal byte[] ToWave()
    {
        if (_formatArray is null || _sampleStream.Length == 0)
            throw new AiException("语音服务返回了空音频。");
        var audioArray = new byte[HeaderBytes + (int)_sampleStream.Length];
        "RIFF"u8.CopyTo(audioArray);
        BinaryPrimitives.WriteUInt32LittleEndian(audioArray.AsSpan(4), (uint)audioArray.Length - 8);
        "WAVEfmt "u8.CopyTo(audioArray.AsSpan(8));
        BinaryPrimitives.WriteUInt32LittleEndian(audioArray.AsSpan(16), 16);
        _formatArray.CopyTo(audioArray, 20);
        "data"u8.CopyTo(audioArray.AsSpan(36));
        BinaryPrimitives.WriteUInt32LittleEndian(audioArray.AsSpan(40), (uint)_sampleStream.Length);
        _sampleStream.GetBuffer().AsSpan(0, (int)_sampleStream.Length).CopyTo(audioArray.AsSpan(HeaderBytes));
        return audioArray;
    }

    public void Dispose() => _sampleStream.Dispose();

    /// <summary>优先在标点或空白处分段，保留非空白文字，不拆开 UTF-16 代理对；可额外限定 UTF-8 字节数。</summary>
    internal static IEnumerable<string> SplitText(string text, int maximumCharacters, int maximumUtf8Bytes = int.MaxValue)
    {
        int start = 0;
        while (start < text.Length)
        {
            int end = start;
            int lastBoundary = start;
            int byteCount = 0;
            while (end < text.Length)
            {
                int characterLength = char.IsHighSurrogate(text[end]) && end + 1 < text.Length && char.IsLowSurrogate(text[end + 1]) ? 2 : 1;
                int characterBytes = Encoding.UTF8.GetByteCount(text.AsSpan(end, characterLength));
                if (end + characterLength - start > maximumCharacters || byteCount + characterBytes > maximumUtf8Bytes) break;
                byteCount += characterBytes;
                end += characterLength;
                if (char.IsWhiteSpace(text[end - 1]) || "。！？.!?；;，,".Contains(text[end - 1])) lastBoundary = end;
            }
            if (end == start) throw new AiException("语音分段限制无法容纳当前文字。");
            if (end < text.Length && lastBoundary > start) end = lastBoundary;
            string segment = text[start..end];
            if (!string.IsNullOrWhiteSpace(segment)) yield return segment;
            start = end;
        }
    }
}
