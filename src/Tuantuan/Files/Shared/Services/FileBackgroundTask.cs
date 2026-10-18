namespace Tuantuan.Files;

/// <summary>有限后台任务的协作暂停和取消；取消不撤回已完成的文件操作。</summary>
internal sealed class FileBackgroundTask(string name, Action changed, CancellationTokenSource cancellation)
{
    private volatile bool _isPaused;
    private volatile bool _isFinished;
    private int _completed;
    private int _total = -1;
    private string _status = "排队中";

    public string Id { get; } = Guid.NewGuid().ToString("N");
    public string Name { get; } = name;
    public string Status => _status;
    public int Completed => _completed;
    public int? Total => _total < 0 ? null : _total;
    public string? Error { get; private set; }
    public bool IsPaused => _isPaused;
    public bool IsFinished => _isFinished;
    public CancellationToken Token { get; } = cancellation.Token;

    /// <summary>下一协作检查点暂停；正在进行的单文件系统调用不能强制中止。</summary>
    public void Pause() { if (_isFinished) return; _isPaused = true; _status = "暂停中（等待检查点）"; changed(); }
    public void Resume() { if (_isFinished) return; _isPaused = false; _status = "处理中"; changed(); }
    public void Cancel() { if (_isFinished) return; _status = "正在取消后续项目"; cancellation.Cancel(); _isPaused = false; changed(); }

    /// <summary>报告实际处理数量；总量未知时不制造百分比。</summary>
    public void Report(int completed, int? total = null, string? status = null)
    {
        _completed = completed;
        _total = total ?? -1;
        if (status is not null) _status = status;
        changed();
    }

    public async Task WaitIfPausedAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        while (_isPaused) await Task.Delay(120, cancellationToken).ConfigureAwait(false);
    }

    internal void Finish(string status, string? error = null)
    {
        _isFinished = true;
        _isPaused = false;
        _status = status;
        Error = error;
        changed();
    }
}

internal sealed record FileReceipt(string Message, bool IsError = false, DateTimeOffset? Time = null);
