using System.Globalization;
using System.Windows.Threading;
using Tuantuan.AI;

namespace Tuantuan.Desktop;

internal sealed record AiUsageSummary(string Consumption, string Tokens, string Balance, string Details)
{
    /// <summary>单一币种的本次扣减占扣减加正余额的百分比；无最新余额或分母为零时未知。</summary>
    internal double? ConsumedPercent { get; init; }
    internal string ConsumptionPercentDetail { get; init; } = "";
}

/// <summary>在 UI 线程累计当前连接的本次用量，并以只读查询刷新账户余额；退出时取消查询。</summary>
internal sealed class AiUsageMonitor : IDisposable
{
    private readonly AiClient _aiClient;
    private readonly AiBalanceClient _balanceClient;
    private readonly Dispatcher _dispatcher;
    private readonly DispatcherTimer _refreshTimer;
    private readonly Action<AiUsageSummary> _update;
    private readonly Action<Exception> _reportError;
    private readonly Func<bool> _canRefresh;
    private CancellationTokenSource _configurationCancellation = new();
    private AiSettings? _settings;
    private AiUsageSession _session = new();
    private Task? _refreshTask;
    private string _balanceStatus = "未配置";
    private string _failureDetail = "";
    private int _configurationVersion;
    private bool _isDisposed;

    internal AiUsageMonitor(AiClient aiClient, Dispatcher dispatcher, Action<AiUsageSummary> update,
        Action<Exception> reportError, Func<bool> canRefresh, AiBalanceClient? balanceClient = null)
    {
        _aiClient = aiClient;
        _dispatcher = dispatcher;
        _update = update;
        _reportError = reportError;
        _canRefresh = canRefresh;
        _balanceClient = balanceClient ?? new AiBalanceClient();
        _refreshTimer = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = TimeSpan.FromMinutes(1) };
        _refreshTimer.Tick += RefreshOnTimer;
        _aiClient.UsageReceived += ReceiveUsage;
        _refreshTimer.Start();
    }

    /// <summary>仅连接或密钥变化时重置本次统计，取消旧查询，防止旧账户余额覆盖新账户。</summary>
    internal async Task ConfigureAsync(AiSettings settings)
    {
        _dispatcher.VerifyAccess();
        if (_isDisposed || HasSameConnection(_settings, settings)) return;
        _configurationVersion++;
        _configurationCancellation.Cancel();
        _configurationCancellation.Dispose();
        _configurationCancellation = new CancellationTokenSource();
        _refreshTask = null;
        _settings = settings;
        _session = new AiUsageSession();
        _failureDetail = "";
        _balanceStatus = GetUnavailableStatus(settings) ?? "查询中";
        PublishSummary();
        await RefreshAsync();
    }

    /// <summary>同一连接的并发刷新合并为一个请求；不发起生成或自动重试。</summary>
    internal Task RefreshAsync()
    {
        _dispatcher.VerifyAccess();
        if (_isDisposed || !_canRefresh() || _settings is null || GetUnavailableStatus(_settings) is not null)
            return Task.CompletedTask;
        if (_refreshTask is { IsCompleted: false }) return _refreshTask;
        _refreshTask = RefreshBalanceAsync(_settings, _configurationVersion, _configurationCancellation.Token);
        return _refreshTask;
    }

    /// <summary>停止订阅和定时器，取消在途余额查询；本实例拥有余额客户端。</summary>
    public void Dispose()
    {
        _dispatcher.VerifyAccess();
        if (_isDisposed) return;
        _isDisposed = true;
        _configurationVersion++;
        _refreshTimer.Stop();
        _refreshTimer.Tick -= RefreshOnTimer;
        _aiClient.UsageReceived -= ReceiveUsage;
        _configurationCancellation.Cancel();
        _configurationCancellation.Dispose();
        _balanceClient.Dispose();
    }

    private async Task RefreshBalanceAsync(AiSettings settings, int version, CancellationToken cancellationToken)
    {
        try
        {
            AiBalance balance = await _balanceClient.GetBalanceAsync(settings, cancellationToken);
            if (_isDisposed || version != _configurationVersion) return;
            _session.RecordBalance(balance, DateTimeOffset.Now);
            _balanceStatus = "";
            _failureDetail = "";
            PublishSummary();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception exception)
        {
            if (_isDisposed || version != _configurationVersion) return;
            _balanceStatus = "更新失败";
            _failureDetail = exception is AiException ? exception.Message : "余额查询失败，请稍后刷新。";
            _reportError(exception);
            PublishSummary();
        }
    }

    private async void RefreshOnTimer(object? sender, EventArgs e)
    {
        try { await RefreshAsync(); }
        catch (Exception exception) { _reportError(exception); }
    }

    private void ReceiveUsage(AiSettings settings, AiTokenUsage? usage)
    {
        if (_dispatcher.HasShutdownStarted || _dispatcher.HasShutdownFinished) return;
        _dispatcher.BeginInvoke(() => RecordUsageAndRefresh(settings, usage));
    }

    private async void RecordUsageAndRefresh(AiSettings settings, AiTokenUsage? usage)
    {
        try
        {
            if (_isDisposed || !HasSameConnection(_settings, settings)) return;
            int version = _configurationVersion;
            _session.RecordUsage(usage);
            PublishSummary();
            // 生成完成时若旧余额查询仍在途，等它结束后再查询一次，避免显示生成前余额。
            if (_refreshTask is { IsCompleted: false }) await _refreshTask;
            if (!_isDisposed && version == _configurationVersion) await RefreshAsync();
        }
        catch (Exception exception) { _reportError(exception); }
    }

    private void PublishSummary() => _update(_session.CreateSummary(_balanceStatus, _failureDetail));

    private static bool HasSameConnection(AiSettings? previous, AiSettings current) => previous is not null
        && previous.Provider == current.Provider && previous.ActiveEndpoint == current.ActiveEndpoint;

    private static string? GetUnavailableStatus(AiSettings settings)
    {
        if (settings.Provider == AiProvider.Local) return "本地模式";
        if (string.IsNullOrWhiteSpace(settings.ActiveEndpoint.ProtectedApiKey)) return "未配置";
        if (!AiBalanceClient.SupportsBalance(settings)) return "不支持查询";
        return null;
    }
}

/// <summary>当前连接的内存统计；金额仅累计相邻余额快照的减少量，不推算单价或混合币种。</summary>
internal sealed class AiUsageSession
{
    private readonly Dictionary<string, decimal> _deductionDictionaryByCurrency = new(StringComparer.Ordinal);
    private AiBalance? _lastBalance;
    private DateTimeOffset? _lastBalanceTime;
    private decimal _totalTokens;
    private int _missingUsageCount;

    internal void RecordUsage(AiTokenUsage? usage)
    {
        if (usage is null) _missingUsageCount++;
        else _totalTokens += usage.TotalTokens;
    }

    internal void RecordBalance(AiBalance balance, DateTimeOffset timestamp)
    {
        foreach (AiCurrencyBalance current in balance.Balances)
        {
            _deductionDictionaryByCurrency.TryAdd(current.Currency, 0);
            AiCurrencyBalance? previous = _lastBalance?.Balances.FirstOrDefault(value => value.Currency == current.Currency);
            if (previous is not null && previous.TotalBalance > current.TotalBalance)
                _deductionDictionaryByCurrency[current.Currency] += previous.TotalBalance - current.TotalBalance;
        }
        _lastBalance = balance;
        _lastBalanceTime = timestamp;
    }

    internal AiUsageSummary CreateSummary(string balanceStatus = "", string failureDetail = "")
    {
        string tokens = _totalTokens.ToString("N0", CultureInfo.InvariantCulture);
        if (_missingUsageCount > 0) tokens = _totalTokens == 0 ? "未返回" : tokens + "+";
        string consumption = _lastBalance is null ? "—" : string.Join(" / ",
            _deductionDictionaryByCurrency.Select(pair => FormatAmount(pair.Key, pair.Value)));
        string balanceText = balanceStatus;
        if (balanceText.Length == 0)
            balanceText = _lastBalance is null ? "—" : string.Join(" / ",
                _lastBalance.Balances.Select(value => FormatAmount(value.Currency, value.TotalBalance)));
        string details = "本次统计从启动或切换 AI 连接后开始，重启清零。\n"
            + "Token：当前已保存 AI 连接的聊天、翻译和连接测试中服务实际返回的用量，不含语音。\n"
            + "账户扣减：首次成功查询后，累计相邻账户余额的减少量，可能包含其他应用用量；"
            + "充值、赠额或退款与扣费同时发生时可能少计，不是服务商账单。\n"
            + "余额每分钟及 AI 请求结束后刷新；仅 DeepSeek 官方接口支持查询。";
        if (_missingUsageCount > 0) details += $"\n{_missingUsageCount} 次请求未返回用量，Token 合计不完整。";
        if (_lastBalanceTime is DateTimeOffset lastTime)
            details += $"\n最近成功查询：{lastTime:HH:mm:ss} · " + string.Join(" / ",
                _lastBalance!.Balances.Select(value => FormatAmount(value.Currency, value.TotalBalance)));
        if (_lastBalance is { IsAvailable: false }) details += "\n服务商提示账户额度不足或不可用。";
        if (failureDetail.Length != 0) details += "\n" + failureDetail;
        double? consumedPercent = null;
        string percentDetail = "余额未知，暂时无法计算消耗百分比。";
        if (_lastBalance is not null && balanceStatus.Length == 0)
        {
            if (_lastBalance.Balances.Count == 1)
            {
                AiCurrencyBalance balance = _lastBalance.Balances[0];
                decimal consumed = _deductionDictionaryByCurrency.GetValueOrDefault(balance.Currency);
                // 百分比仅用于绘制；先转换后相加，避免合法 decimal 金额相加溢出。
                double total = (double)consumed + (double)Math.Max(0, balance.TotalBalance);
                if (total > 0) consumedPercent = Math.Clamp((double)consumed / total * 100, 0, 100);
                percentDetail = $"{balance.Currency} · 本次消耗 {FormatAmount(balance.Currency, consumed)}；当前余额 {FormatAmount(balance.Currency, balance.TotalBalance)}。\n"
                    + "水位表示本次扣减 ÷（本次扣减＋当前非负余额），水位越高表示消耗占比越高；不是账户历史总消费比例。充值后占比可能下降。\n"
                    + "扣减按账户余额变化记录，可能包含共用账户的其他应用消耗。";
                if (total == 0) percentDetail += "\n当前没有可计算的额度，百分比显示为未知。";
            }
            else percentDetail = "账户包含多个币种，不能合并计算一个消耗百分比；请分别查看金额。";
        }
        return new AiUsageSummary(consumption, tokens, balanceText, details)
        {
            ConsumedPercent = consumedPercent,
            ConsumptionPercentDetail = percentDetail
        };
    }

    private static string FormatAmount(string currency, decimal amount) =>
        (currency == "CNY" ? "¥" : "$ ") + amount.ToString("0.00##########################", CultureInfo.InvariantCulture);
}
