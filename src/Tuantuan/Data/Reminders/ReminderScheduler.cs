namespace Tuantuan.Data;

/// <summary>应用生命周期拥有的后台调度器；最近到期唤醒，并以最多 60 秒间隔校验时钟变化。</summary>
public sealed class ReminderScheduler : IDisposable
{
    private static readonly TimeSpan ValidationInterval = TimeSpan.FromSeconds(60);
    private readonly DataStore _store;
    private readonly System.Threading.Timer _timer;
    private readonly object _scheduleLock = new();
    private readonly HashSet<string> _deliveredTokenSet = [];
    private bool _isStarted;
    private bool _isDisposed;
    private int _isChecking;
    private int _changeVersion;
    private int _callbackThreadId;

    /// <summary>构建时不启动；应用订阅事件后调用 Start。</summary>
    public ReminderScheduler(DataStore store)
    {
        _store = store;
        _timer = new System.Threading.Timer(CheckDueReminders, null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        _store.Changed += Recheck;
    }

    /// <summary>后台线程上的到期批次，UI 调用方须 Dispatcher 调度；事件不代表用户确认。</summary>
    public event Action<IReadOnlyList<ReminderOccurrence>>? Due;
    /// <summary>后台异常边界，应用应记录并提示提醒校验失败。</summary>
    public event Action<Exception>? Error;

    /// <summary>启动并立即检查遗漏。</summary>
    public void Start()
    {
        lock (_scheduleLock)
        {
            ObjectDisposedException.ThrowIf(_isDisposed, this);
            _isStarted = true;
            _timer.Change(TimeSpan.Zero, Timeout.InfiniteTimeSpan);
        }
    }

    /// <summary>数据变更、系统唤醒、时间变化时请求立即校验。</summary>
    public void Recheck()
    {
        lock (_scheduleLock)
        {
            _changeVersion++;
            if (_isStarted && !_isDisposed) _timer.Change(TimeSpan.Zero, Timeout.InfiniteTimeSpan);
        }
    }

    /// <summary>停止后台计时并释放订阅；不关闭外部拥有的 DataStore。</summary>
    public void Dispose()
    {
        lock (_scheduleLock)
        {
            if (_isDisposed) return;
            _isDisposed = true;
            _store.Changed -= Recheck;
        }
        // 同步生命周期边界等待自有计时器停止，防止退出后继续访问数据库。
        // 如果订阅方从回调内关闭应用，则不可等待正在执行自己的回调。
        if (Volatile.Read(ref _callbackThreadId) == Environment.CurrentManagedThreadId)
        {
            _timer.Dispose();
            return;
        }
        using ManualResetEvent stopped = new(false);
        if (_timer.Dispose(stopped)) stopped.WaitOne();
    }

    private void CheckDueReminders(object? state)
    {
        // 一个线程检查及改变去重集合。计时器无周期，完成后重算最近目标。
        if (Interlocked.CompareExchange(ref _isChecking, 1, 0) != 0) return;
        Volatile.Write(ref _callbackThreadId, Environment.CurrentManagedThreadId);
        int checkVersion = 0;
        TimeSpan delay = ValidationInterval;
        try
        {
            lock (_scheduleLock)
            {
                if (!_isStarted || _isDisposed) return;
                checkVersion = _changeVersion;
            }
            try
            {
                DateTimeOffset now = DateTimeOffset.UtcNow;
                IReadOnlyList<ReminderOccurrence> occurrences = _store.CheckDue(now);
                List<ReminderOccurrence> deliveryList = [];
                foreach (ReminderOccurrence occurrence in occurrences)
                {
                    string token = DeliveryToken(occurrence);
                    if (!_deliveredTokenSet.Contains(token)) deliveryList.Add(occurrence);
                }

                if (deliveryList.Count > 0 && Due is not null)
                {
                    Due.Invoke(deliveryList);
                    foreach (ReminderOccurrence occurrence in deliveryList)
                        _deliveredTokenSet.Add(DeliveryToken(occurrence));
                }

                // 删除已确认/取消的 token，长驻时不会无限持有历史记录。
                HashSet<string> pendingTokenSet = _store.LoadPendingOccurrences().Select(DeliveryToken).ToHashSet();
                _deliveredTokenSet.IntersectWith(pendingTokenSet);
                DateTimeOffset? nextWake = _store.GetNextWakeUtc(now);
                delay = nextWake is { } target ? target - DateTimeOffset.UtcNow : ValidationInterval;
                if (delay < TimeSpan.FromMilliseconds(20)) delay = TimeSpan.FromMilliseconds(20);
                if (delay > ValidationInterval) delay = ValidationInterval;
            }
            catch (Exception exception)
            {
                delay = ValidationInterval;
                Error?.Invoke(exception);
            }
        }
        finally
        {
            lock (_scheduleLock)
            {
                // 释放检查标记与安排下一次唤醒保持同一边界；Recheck 的零延迟回调不会覆盖后被 CAS 丢弃。
                Volatile.Write(ref _callbackThreadId, 0);
                Volatile.Write(ref _isChecking, 0);
                if (_isStarted && !_isDisposed)
                    _timer.Change(checkVersion == _changeVersion ? delay : TimeSpan.FromMilliseconds(20), Timeout.InfiniteTimeSpan);
            }
        }
    }

    // 相同未确认记录在新的重复日期继续合并；次数增加时允许再通知一次，持续校验不会重弹。
    private static string DeliveryToken(ReminderOccurrence occurrence) =>
        $"{occurrence.Id}:{occurrence.SnoozedUntilUtc?.ToUnixTimeMilliseconds()}:{occurrence.MissedCount}";
}
