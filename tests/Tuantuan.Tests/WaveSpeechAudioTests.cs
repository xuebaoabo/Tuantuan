using System.Buffers.Binary;
using System.Text;
using Tuantuan.AI;
using Xunit;

namespace Tuantuan.Tests;

public sealed class WaveSpeechAudioTests
{
    [Fact]
    public void Append_MatchingSegments_ProducesOneWaveWithCombinedSamples()
    {
        using var audio = new WaveSpeechAudio();
        audio.Append(CreateWave([1, 2, 3, 4]));
        audio.Append(CreateWave([5, 6]));

        byte[] combined = audio.ToWave();

        Assert.Equal(50, combined.Length);
        Assert.Equal(42u, BinaryPrimitives.ReadUInt32LittleEndian(combined.AsSpan(4)));
        Assert.Equal(6u, BinaryPrimitives.ReadUInt32LittleEndian(combined.AsSpan(40)));
        Assert.Equal(new byte[] { 1, 2, 3, 4, 5, 6 }, combined[44..]);
    }

    [Fact]
    public void Append_DifferentSampleRates_RejectsSecondSegment()
    {
        using var audio = new WaveSpeechAudio();
        audio.Append(CreateWave([1, 2], 16000));
        Assert.Throws<AiException>(() => audio.Append(CreateWave([3, 4], 24000)));
    }

    [Theory]
    [InlineData(4, 0)]
    [InlineData(16, 1)]
    [InlineData(20, 3)]
    [InlineData(22, 9)]
    [InlineData(32, 9)]
    [InlineData(34, 8)]
    [InlineData(40, 255)]
    public void Append_InvalidRiffOrPcm_RejectsAudio(int offset, byte value)
    {
        byte[] wave = CreateWave([1, 2]);
        wave[offset] = value;
        using var audio = new WaveSpeechAudio();
        Assert.Throws<AiException>(() => audio.Append(wave));
    }

    [Fact]
    public void Append_CombinedAudioExceedsLimit_RejectsBeforeAppending()
    {
        using var audio = new WaveSpeechAudio();
        byte[] samples = new byte[SpeechClient.MaximumAudioBytes / 2];
        audio.Append(CreateWave(samples));
        Assert.Throws<AiException>(() => audio.Append(CreateWave(samples)));
    }

    [Fact]
    public void SplitText_UnicodeAndByteLimit_PreservesTextAndSurrogatePairs()
    {
        string text = new string('中', 149) + "🙂。" + new string('a', 200);
        string[] segmentArray = WaveSpeechAudio.SplitText(text, 150, 450).ToArray();

        Assert.Equal(text, string.Concat(segmentArray));
        Assert.All(segmentArray, segment =>
        {
            Assert.InRange(segment.Length, 1, 150);
            Assert.InRange(Encoding.UTF8.GetByteCount(segment), 1, 450);
            Assert.False(char.IsHighSurrogate(segment[^1]));
            Assert.False(char.IsLowSurrogate(segment[0]));
        });
    }

    [Fact]
    public void SplitText_SentenceBoundary_UsesNaturalBreakBeforeLimit()
    {
        Assert.Equal(new[] { "你好。", "再见你好" }, WaveSpeechAudio.SplitText("你好。再见你好", 5));
    }

    internal static byte[] CreateWave(byte[] samples, int sampleRate = 16000)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.ASCII, leaveOpen: true);
        writer.Write(Encoding.ASCII.GetBytes("RIFF"));
        writer.Write(36 + samples.Length);
        writer.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)1);
        writer.Write(sampleRate);
        writer.Write(sampleRate * 2);
        writer.Write((short)2);
        writer.Write((short)16);
        writer.Write(Encoding.ASCII.GetBytes("data"));
        writer.Write(samples.Length);
        writer.Write(samples);
        writer.Flush();
        return stream.ToArray();
    }
}
