using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

namespace Tuantuan.AI;

/// <summary>使用已安装的 Windows SAPI 音色离线生成 WAV；所有 COM 操作及释放均在独立 STA 线程完成。</summary>
internal sealed class WindowsSpeechClient
{
    #region 字段与构造

    internal const int MaximumInputCharacters = 4096;
    internal const int MaximumAudioBytes = 32 * 1024 * 1024;
    private const int WaveHeaderBytes = 44;
    private const int SampleRate = 22050;
    private const int CompletionPollMilliseconds = 50;
    private readonly Func<IWindowsSpeechSession> _createSession;
    private readonly TimeProvider _timeProvider;

    internal WindowsSpeechClient(Func<IWindowsSpeechSession>? createSession = null, TimeProvider? timeProvider = null)
    {
        _createSession = createSession ?? (() => new SapiSpeechSession());
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    #endregion

    #region 本地合成与音色枚举

    /// <summary>生成 22,050 Hz、16 位、单声道 PCM WAV；不连接网络或直接播放，取消和超时会清除当前合成。</summary>
    internal async Task<byte[]> GenerateAsync(SpeechSettings settings, string text, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        settings.ValidateWindows();
        if (string.IsNullOrWhiteSpace(text)) throw new AiException("没有可播放的文字。");
        if (text.Length > MaximumInputCharacters)
            throw new AiException($"一次语音最多支持 {MaximumInputCharacters} 个字符，请缩短文字或分段播放。");
        for (int index = 0; index < text.Length; index++)
        {
            char character = text[index];
            if (character == '\0' || char.IsLowSurrogate(character)
                || (char.IsHighSurrogate(character) && (index + 1 >= text.Length || !char.IsLowSurrogate(text[++index]))))
                throw new AiException("朗读文字包含无效字符，请调整后重试。");
        }

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(settings.TimeoutSeconds), _timeProvider);
        using var linkedCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        try
        {
            return await RunOnStaAsync(() => GenerateAudio(settings, text, linkedCancellation.Token)).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw new OperationCanceledException(cancellationToken);
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        {
            throw new AiException("Windows 本地朗读生成超时，请缩短文字或提高语速后重试。");
        }
    }

    /// <summary>只读列出当前进程可用的 SAPI 音色；系统未安装音色时返回空列表，枚举失败时提示本地组件不可用。</summary>
    internal static IReadOnlyList<WindowsSpeechVoice> GetInstalledVoices() => GetInstalledVoices(() => new SapiSpeechSession());

    internal static IReadOnlyList<WindowsSpeechVoice> GetInstalledVoices(Func<IWindowsSpeechSession> createSession)
    {
        // 同步设置窗口边界；工作线程不依赖 UI，也不会产生音频或调度回 UI。
        return RunOnStaAsync(() =>
        {
            using IWindowsSpeechSession session = createSession();
            return session.GetInstalledVoices();
        }).GetAwaiter().GetResult();
    }

    private byte[] GenerateAudio(SpeechSettings settings, string text, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using IWindowsSpeechSession session = _createSession();
        IReadOnlyList<WindowsSpeechVoice> voices = session.GetInstalledVoices();
        string requestedVoiceId = settings.WindowsVoiceId.Trim();
        string defaultVoiceId = requestedVoiceId.Length == 0 && voices.Count > 0 ? session.DefaultVoiceId : "";
        WindowsSpeechVoice voice = SelectVoice(voices, requestedVoiceId, defaultVoiceId);
        cancellationToken.ThrowIfCancellationRequested();
        session.Configure(voice.Id, settings.WindowsRate);
        bool hasStarted = false;
        bool hasCompleted = false;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            hasStarted = true;
            session.SpeakText(text);
            do
            {
                cancellationToken.ThrowIfCancellationRequested();
                hasCompleted = session.WaitUntilDone(CompletionPollMilliseconds);
            }
            while (!hasCompleted);

            cancellationToken.ThrowIfCancellationRequested();
            long pcmLength = session.GetPcmLength();
            ValidatePcmLength(pcmLength);
            byte[] pcmAudioArray = session.ReadPcm();
            cancellationToken.ThrowIfCancellationRequested();
            if (pcmAudioArray.LongLength != pcmLength)
                throw new AiException("Windows 本地朗读返回了不完整的音频，请重试。");
            return CreateWaveAudio(pcmAudioArray);
        }
        finally
        {
            if (hasStarted && !hasCompleted) session.Stop();
        }
    }

    private static WindowsSpeechVoice SelectVoice(IReadOnlyList<WindowsSpeechVoice> voices, string requestedVoiceId, string defaultVoiceId)
    {
        if (voices.Count == 0)
            throw new AiException("未找到可用的 Windows 本地音色，请安装 Windows 语音包后重试，或在语音设置中选择 AI 语音。");
        if (requestedVoiceId.Length > 0)
            return voices.FirstOrDefault(voice => string.Equals(voice.Id, requestedVoiceId, StringComparison.OrdinalIgnoreCase))
                ?? throw new AiException("所选 Windows 本地音色已不可用，请在语音设置中重新选择音色。");
        return voices.FirstOrDefault(voice => voice.Language.StartsWith("zh", StringComparison.OrdinalIgnoreCase))
            ?? voices.FirstOrDefault(voice => string.Equals(voice.Id, defaultVoiceId, StringComparison.OrdinalIgnoreCase))
            ?? voices[0];
    }

    private static Task<T> RunOnStaAsync<T>(Func<T> action)
    {
        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { completion.TrySetResult(action()); }
            catch (OperationCanceledException exception) { completion.TrySetCanceled(exception.CancellationToken); }
            catch (AiException exception) { completion.TrySetException(exception); }
            catch (Exception exception) when (exception is COMException or InvalidComObjectException
                or TypeLoadException or MissingMethodException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException)
            {
                // COM 的原始错误可能包含朗读文字或注册信息，不将其暴露给界面。
                completion.TrySetException(new AiException("Windows 本地语音组件不可用，请检查系统语音包或重新选择本地音色。"));
            }
            catch (Exception exception) { completion.TrySetException(exception); }
        }) { IsBackground = true, Name = "Tuantuan Windows speech" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completion.Task;
    }

    #endregion

    #region PCM 校验与 WAV 封装

    private static void ValidatePcmLength(long length)
    {
        if (length == 0) throw new AiException("Windows 本地朗读返回了空音频，请检查音色是否支持当前语言。");
        if (length < 0 || length > MaximumAudioBytes - WaveHeaderBytes)
            throw new AiException("本地语音文件过大，请缩短文字或提高语速。");
        if (length % sizeof(short) != 0)
            throw new AiException("Windows 本地朗读返回了不完整的音频，请重试。");
    }

    private static byte[] CreateWaveAudio(byte[] pcmAudioArray)
    {
        var waveAudioArray = new byte[WaveHeaderBytes + pcmAudioArray.Length];
        Span<byte> header = waveAudioArray.AsSpan(0, WaveHeaderBytes);
        "RIFF"u8.CopyTo(header);
        BinaryPrimitives.WriteInt32LittleEndian(header[4..], waveAudioArray.Length - 8);
        "WAVEfmt "u8.CopyTo(header[8..]);
        BinaryPrimitives.WriteInt32LittleEndian(header[16..], 16);
        BinaryPrimitives.WriteInt16LittleEndian(header[20..], 1);
        BinaryPrimitives.WriteInt16LittleEndian(header[22..], 1);
        BinaryPrimitives.WriteInt32LittleEndian(header[24..], SampleRate);
        BinaryPrimitives.WriteInt32LittleEndian(header[28..], SampleRate * sizeof(short));
        BinaryPrimitives.WriteInt16LittleEndian(header[32..], sizeof(short));
        BinaryPrimitives.WriteInt16LittleEndian(header[34..], 16);
        "data"u8.CopyTo(header[36..]);
        BinaryPrimitives.WriteInt32LittleEndian(header[40..], pcmAudioArray.Length);
        pcmAudioArray.CopyTo(waveAudioArray, WaveHeaderBytes);
        return waveAudioArray;
    }

    #endregion
}

internal sealed record WindowsSpeechVoice(string Id, string Name, string Language);

/// <summary>每次合成独占一个会话，创建、调用和释放都属于同一 STA 线程；PCM 固定为 22,050 Hz、16 位单声道。</summary>
internal interface IWindowsSpeechSession : IDisposable
{
    string DefaultVoiceId { get; }
    IReadOnlyList<WindowsSpeechVoice> GetInstalledVoices();
    void Configure(string voiceId, int rate);
    void SpeakText(string text);
    bool WaitUntilDone(int timeoutMilliseconds);
    long GetPcmLength();
    byte[] ReadPcm();
    void Stop();
}

/// <summary>只使用 SAPI 的内存输出，不写注册表、加载外部音频或访问云端语音服务。</summary>
internal sealed class SapiSpeechSession : IWindowsSpeechSession
{
    private const int Pcm22Khz16BitMono = 22;
    private const int SpeakAsync = 1;
    private const int PurgeBeforeSpeak = 2;
    private const int SpeakLiteralText = 16;
    private readonly object _voice = CreateComObject("SAPI.SpVoice");
    private object? _stream;
    private object? _format;

    public string DefaultVoiceId
    {
        get
        {
            object token = ((dynamic)_voice).Voice;
            try { return (string)((dynamic)token).Id; }
            finally { ReleaseComObject(token); }
        }
    }

    public IReadOnlyList<WindowsSpeechVoice> GetInstalledVoices()
    {
        object tokens = ((dynamic)_voice).GetVoices("", "");
        try
        {
            var voiceList = new List<WindowsSpeechVoice>();
            int count = (int)((dynamic)tokens).Count;
            for (int index = 0; index < count; index++)
            {
                object token = ((dynamic)tokens).Item(index);
                try
                {
                    voiceList.Add(new WindowsSpeechVoice((string)((dynamic)token).Id,
                        (string)((dynamic)token).GetDescription(0), GetVoiceLanguage(token)));
                }
                finally { ReleaseComObject(token); }
            }
            return voiceList;
        }
        finally { ReleaseComObject(tokens); }
    }

    public void Configure(string voiceId, int rate)
    {
        object tokens = ((dynamic)_voice).GetVoices("", "");
        bool hasSelectedVoice = false;
        try
        {
            int count = (int)((dynamic)tokens).Count;
            for (int index = 0; index < count; index++)
            {
                object token = ((dynamic)tokens).Item(index);
                try
                {
                    if (!string.Equals((string)((dynamic)token).Id, voiceId, StringComparison.OrdinalIgnoreCase)) continue;
                    ((dynamic)_voice).Voice = token;
                    hasSelectedVoice = true;
                    break;
                }
                finally { ReleaseComObject(token); }
            }
        }
        finally { ReleaseComObject(tokens); }
        if (!hasSelectedVoice) throw new AiException("所选 Windows 本地音色已不可用，请重新选择音色。");

        _stream = CreateComObject("SAPI.SpMemoryStream");
        _format = ((dynamic)_stream).Format;
        ((dynamic)_format).Type = Pcm22Khz16BitMono;
        ((dynamic)_voice).AllowAudioOutputFormatChangesOnNextSet = false;
        ((dynamic)_voice).AudioOutputStream = _stream;
        ((dynamic)_voice).Rate = rate;
    }

    public void SpeakText(string text) => ((dynamic)_voice).Speak(text, SpeakAsync | SpeakLiteralText);
    public bool WaitUntilDone(int timeoutMilliseconds) => (bool)((dynamic)_voice).WaitUntilDone(timeoutMilliseconds);

    // 完成合成后才 Seek，避免与 SAPI 的写入位置发生竞争；先校验长度再将整个 PCM 拷贝到托管内存。
    public long GetPcmLength() => Convert.ToInt64(((dynamic)_stream!).Seek(0, 2), CultureInfo.InvariantCulture);
    public byte[] ReadPcm() => (byte[])((dynamic)_stream!).GetData();

    public void Stop()
    {
        try { ((dynamic)_voice).Speak("", SpeakAsync | PurgeBeforeSpeak | SpeakLiteralText); }
        catch (Exception exception) when (exception is COMException or InvalidComObjectException)
        {
            Debug.WriteLine("Windows speech purge failed; releasing the owned COM session.");
        }
    }

    public void Dispose()
    {
        ReleaseComObject(_voice);
        ReleaseComObject(_format);
        ReleaseComObject(_stream);
    }

    private static object CreateComObject(string programId)
    {
        Type type = Type.GetTypeFromProgID(programId, throwOnError: true)!;
        return Activator.CreateInstance(type) ?? throw new AiException("Windows 本地语音组件未安装。");
    }

    private static string GetVoiceLanguage(object token)
    {
        string language;
        try { language = (string)((dynamic)token).GetAttribute("Language"); }
        catch (COMException) { return ""; }
        foreach (string languageId in language.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            if (!int.TryParse(languageId, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int cultureId)) continue;
            try { return CultureInfo.GetCultureInfo(cultureId).Name; }
            catch (CultureNotFoundException) { continue; }
        }
        return "";
    }

    private static void ReleaseComObject(object? value)
    {
        if (value is null || !Marshal.IsComObject(value)) return;
        try { Marshal.FinalReleaseComObject(value); }
        catch (Exception exception) when (exception is COMException or InvalidComObjectException)
        {
            Debug.WriteLine("Windows speech COM object could not be released again.");
        }
    }
}
