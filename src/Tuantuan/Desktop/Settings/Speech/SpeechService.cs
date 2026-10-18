using System.Diagnostics;
using System.Windows.Media;
using System.Windows.Threading;
using Tuantuan.AI;

namespace Tuantuan.Desktop;

internal enum SpeechPlaybackState { Idle, Generating, Playing }

/// <summary>仅供语音播放生命周期使用；工厂创建的播放器由 SpeechService 释放。</summary>
internal interface ISpeechPlayer : IDisposable
{
    event Action? Ended;
    event Action? Failed;
    void Play(Uri audioUri);
}

/// <summary>聊天与翻译共用的单路语音播放；所有调用、通知与播放器事件均属于创建它的 WPF UI 线程。</summary>
internal sealed class SpeechService : IDisposable
{
    /// <summary>当前播放操作代次，用于让家园只取消它自己启动的语音，不影响后来来自其他窗口的播放。</summary>
    internal long OperationGeneration => _operationId;
    #region 字段与构造

    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
    private readonly SpeechClient? _ownedClient;
    private readonly Func<SpeechSettings, string, CancellationToken, Task<byte[]>> _generate;
    private readonly Func<ISpeechPlayer> _createPlayer;
    private readonly string _temporaryDirectory;
    private readonly HashSet<string> _pendingFilePathSet = new(StringComparer.OrdinalIgnoreCase);
    private CancellationTokenSource? _requestCancellation;
    private ISpeechPlayer? _player;
    private string? _audioPath;
    private long _operationId;
    private bool _isDisposed;

    internal SpeechService()
    {
        _ownedClient = new SpeechClient();
        _generate = _ownedClient.GenerateAsync;
        _createPlayer = () => new WpfSpeechPlayer();
        _temporaryDirectory = Path.GetTempPath();
    }

    /// <summary>替换生成和播放边界以便隔离测试；生成委托由调用方持有，工厂返回的播放器交由本服务管理。</summary>
    internal SpeechService(
        Func<SpeechSettings, string, CancellationToken, Task<byte[]>> generate,
        Func<ISpeechPlayer> createPlayer,
        string? temporaryDirectory = null)
    {
        _generate = generate ?? throw new ArgumentNullException(nameof(generate));
        _createPlayer = createPlayer ?? throw new ArgumentNullException(nameof(createPlayer));
        _temporaryDirectory = temporaryDirectory ?? Path.GetTempPath();
    }

    #endregion

    #region 播放状态与操作

    internal object? CurrentOwner { get; private set; }
    internal object? CurrentItem { get; private set; }
    internal SpeechPlaybackState State { get; private set; }
    internal string Status { get; private set; } = "";
    internal bool IsError { get; private set; }
    internal event Action? Changed;

    /// <summary>点击当前项停止；点击其他项替换当前生成或播放。返回时已开始播放或已终止，不等待音频播放结束。</summary>
    internal async Task ToggleAsync(object owner, object item, SpeechSettings settings, string text)
    {
        _dispatcher.VerifyAccess();
        if (_isDisposed) return;
        if (State != SpeechPlaybackState.Idle && ReferenceEquals(owner, CurrentOwner) && ReferenceEquals(item, CurrentItem))
        {
            Stop(owner);
            return;
        }

        StopCurrentOperation();
        CurrentOwner = owner;
        CurrentItem = item;
        long operationId = _operationId;
        using var cancellation = new CancellationTokenSource();
        _requestCancellation = cancellation;
        string? pendingAudioPath = null;
        bool isOpeningAudio = false;
        string speechLabel = settings.Provider == SpeechProvider.Windows ? "Windows 本地语音" : "AI 语音";
        try
        {
            UpdateStatus(SpeechPlaybackState.Generating, $"正在合成 {speechLabel}…");
            if (!IsCurrentOperation(operationId)) return;
            byte[] audioBytes = await _generate(settings, text, cancellation.Token);
            if (!IsCurrentOperation(operationId)) return;
            cancellation.Token.ThrowIfCancellationRequested();
            if (audioBytes.Length == 0) throw new AiException("语音服务未返回音频，请稍后重试。");

            isOpeningAudio = true;
            bool isWave = audioBytes.Length >= 12 && audioBytes.AsSpan(0, 4).SequenceEqual("RIFF"u8)
                && audioBytes.AsSpan(8, 4).SequenceEqual("WAVE"u8);
            string extension = isWave ? ".wav" : ".mp3";
            string candidatePath = Path.Combine(_temporaryDirectory, $"tuantuan-speech-{Guid.NewGuid():N}{extension}");
            await using (var audioStream = new FileStream(candidatePath, FileMode.CreateNew, FileAccess.Write, FileShare.Delete, 81920, FileOptions.Asynchronous))
            {
                // 只有成功创建的文件才归当前操作所有，避免失败时误删同名文件。
                pendingAudioPath = candidatePath;
                // 停止或退出时可立即标记正在写入的音频删除，不依赖 UI 关闭后的异步延续。
                _audioPath = candidatePath;
                await audioStream.WriteAsync(audioBytes, cancellation.Token);
            }
            if (!IsCurrentOperation(operationId)) return;
            cancellation.Token.ThrowIfCancellationRequested();

            ISpeechPlayer player = _createPlayer();
            _player = player;
            _audioPath = pendingAudioPath;
            pendingAudioPath = null;
            player.Ended += () => FinishPlayback(operationId, false, speechLabel);
            player.Failed += () => FinishPlayback(operationId, true, speechLabel);
            UpdateStatus(SpeechPlaybackState.Playing, $"正在播放 {speechLabel}…再次点击可停止。");
            // 状态订阅方可以同步关闭窗口或停止播放；不能再启动已释放的播放器。
            if (IsCurrentOperation(operationId)) player.Play(new Uri(_audioPath!, UriKind.Absolute));
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            if (IsCurrentOperation(operationId)) FinishOperation("语音已停止。", false);
        }
        catch (TimeoutException)
        {
            if (IsCurrentOperation(operationId)) FinishOperation("语音生成超时，请稍后重试或调整语音设置。", true);
        }
        catch (Exception exception)
        {
            // UI 操作边界仅展示固定说明，不能把网络响应、正文、地址或密钥带入状态与日志。
            Debug.WriteLine($"Speech operation failed: {exception.GetType().Name}");
            if (IsCurrentOperation(operationId))
                FinishOperation(isOpeningAudio
                    ? "语音播放失败，请检查音频输出设备和临时目录后重试。"
                    : SpeechClient.DescribeFailure(exception, cancellation.IsCancellationRequested), true);
        }
        finally
        {
            if (ReferenceEquals(_requestCancellation, cancellation)) _requestCancellation = null;
            if (pendingAudioPath is not null) DeleteAudioFile(pendingAudioPath);
        }
    }

    /// <summary>仅停止指定窗口持有的操作；不影响另一个窗口的语音。保留最近操作项以便呈现完成或错误说明。</summary>
    internal void Stop(object owner)
    {
        _dispatcher.VerifyAccess();
        if (_isDisposed || !ReferenceEquals(owner, CurrentOwner) || State == SpeechPlaybackState.Idle) return;
        FinishOperation("语音已停止。", false);
    }

    /// <summary>取消正在生成的语音，关闭播放器并清理本服务创建的临时音频。</summary>
    public void Dispose()
    {
        _dispatcher.VerifyAccess();
        if (_isDisposed) return;
        _isDisposed = true;
        StopCurrentOperation();
        _ownedClient?.Dispose();
        State = SpeechPlaybackState.Idle;
        Status = "语音已停止。";
        IsError = false;
        Changed = null;
    }

    #endregion

    #region 完成与资源清理

    private bool IsCurrentOperation(long operationId) => !_isDisposed && _operationId == operationId;

    private void FinishPlayback(long operationId, bool isError, string speechLabel)
    {
        _dispatcher.VerifyAccess();
        if (!IsCurrentOperation(operationId)) return;
        FinishOperation(isError ? "语音播放失败，请检查音频输出设备后重试。" : $"{speechLabel}播放完毕。", isError);
    }

    private void FinishOperation(string status, bool isError)
    {
        StopCurrentOperation();
        UpdateStatus(SpeechPlaybackState.Idle, status, isError);
    }

    private void StopCurrentOperation()
    {
        // 先使请求和事件过期，再取消或关闭，避免同步回调污染下一次操作。
        _operationId++;
        CancellationTokenSource? cancellation = _requestCancellation;
        _requestCancellation = null;
        try { cancellation?.Cancel(); }
        catch (Exception exception) { Debug.WriteLine($"Speech cancellation failed: {exception.GetType().Name}"); }

        ISpeechPlayer? player = _player;
        _player = null;
        try { player?.Dispose(); }
        catch (Exception exception) { Debug.WriteLine($"Speech player cleanup failed: {exception.GetType().Name}"); }

        if (_audioPath is not null)
        {
            _pendingFilePathSet.Add(_audioPath);
            _audioPath = null;
        }
        foreach (string path in _pendingFilePathSet.ToArray()) DeleteAudioFile(path);
    }

    private void DeleteAudioFile(string path)
    {
        try
        {
            File.Delete(path);
            _pendingFilePathSet.Remove(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // 某些解码器可能延迟释放文件；下一次操作和应用关闭会再次尝试清理。
            _pendingFilePathSet.Add(path);
            Debug.WriteLine($"Speech temporary audio cleanup failed: {exception.GetType().Name}");
        }
    }

    private void UpdateStatus(SpeechPlaybackState state, string status, bool isError = false)
    {
        State = state;
        Status = status;
        IsError = isError;
        if (Changed is not { } changed) return;
        foreach (Action subscriber in changed.GetInvocationList().Cast<Action>())
        {
            try { subscriber(); }
            catch (Exception exception) { Debug.WriteLine($"Speech state notification failed: {exception.GetType().Name}"); }
        }
    }

    private sealed class WpfSpeechPlayer : ISpeechPlayer
    {
        private readonly MediaPlayer _mediaPlayer = new();

        internal WpfSpeechPlayer()
        {
            _mediaPlayer.MediaEnded += (_, _) => Ended?.Invoke();
            _mediaPlayer.MediaFailed += (_, _) => Failed?.Invoke();
        }

        public event Action? Ended;
        public event Action? Failed;

        public void Play(Uri audioUri)
        {
            _mediaPlayer.Open(audioUri);
            _mediaPlayer.Play();
        }

        public void Dispose()
        {
            Ended = null;
            Failed = null;
            _mediaPlayer.Close();
        }
    }

    #endregion
}
