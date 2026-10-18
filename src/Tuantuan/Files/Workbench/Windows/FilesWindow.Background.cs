using System.Security.Cryptography;
using System.Text;

namespace Tuantuan.Files;

internal sealed partial class FilesWindow
{
    private IReadOnlyDictionary<string, FileRuleEvaluation> _evaluationCache = new Dictionary<string, FileRuleEvaluation>();
    private IReadOnlyList<FileRuleCounts> _countsCache = [];
    private string _evaluationCacheKey = "";
    private string _requestedEvaluationKey = "";
    private string _countsCacheKey = "";
    private string _requestedCountsKey = "";
    private bool _evaluationPending;
    private CancellationTokenSource? _evaluationCancellation;
    private CancellationTokenSource? _countsCancellation;
    private Task? _evaluationTask;
    private Task? _countsTask;
    private string _evaluationError = "";
    private string _countsError = "";

    private IReadOnlyDictionary<string, FileRuleEvaluation> GetOrQueueEvaluations(IReadOnlyList<ManagedFile> files)
    {
        IReadOnlyList<FileRule> rules = _service.Catalog.LoadRules();
        string key = CreateEvaluationKey(files, rules);
        if (!rules.Any(rule => rule.Enabled))
        {
            _evaluationCancellation?.Cancel();
            _requestedEvaluationKey = key; _evaluationCacheKey = key; _evaluationPending = false; _evaluationError = "";
            _evaluationCache = new Dictionary<string, FileRuleEvaluation>();
            return _evaluationCache;
        }
        _evaluationPending = key != _evaluationCacheKey;
        if (!_evaluationPending) return _evaluationCache;
        if (_requestedEvaluationKey != key)
        {
            _requestedEvaluationKey = key; _evaluationError = "";
            _evaluationCancellation?.Cancel(); _evaluationCancellation?.Dispose();
            _evaluationCancellation = new CancellationTokenSource();
            _evaluationTask = ComputeEvaluationsAsync(files, rules, key, _evaluationCancellation.Token);
        }
        return new Dictionary<string, FileRuleEvaluation>();
    }

    private async Task ComputeEvaluationsAsync(IReadOnlyList<ManagedFile> files, IReadOnlyList<FileRule> rules, string key, CancellationToken cancellationToken)
    {
        try
        {
            Dictionary<string, FileRuleEvaluation> evaluations = await _service.RunBackgroundAsync("计算文件分类建议", async (task, token) =>
            {
                var results = new Dictionary<string, FileRuleEvaluation>();
                foreach (ManagedFile file in files)
                {
                    await task.WaitIfPausedAsync(token);
                    FileRuleEvaluation evaluation = _service.Rules.EvaluateRules([file], rules).Single();
                    results[file.Id] = evaluation;
                    if (results.Count % 20 == 0) task.Report(results.Count, files.Count);
                }
                task.Report(results.Count, files.Count); return results;
            }, cancellationToken);
            if (_isClosed || cancellationToken.IsCancellationRequested || _requestedEvaluationKey != key) return;
            _evaluationCache = evaluations; _evaluationCacheKey = key; _evaluationPending = false;
            UpdateVisibleFileSuggestions();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception exception)
        {
            if (_isClosed || cancellationToken.IsCancellationRequested || _requestedEvaluationKey != key) return;
            _evaluationError = exception.Message; _evaluationPending = false; NotifyFailure("计算分类建议", exception); UpdateVisibleFileSuggestions();
        }
    }

    private IReadOnlyList<FileRuleCounts>? GetOrQueueRuleCounts(IReadOnlyList<FileRule> rules)
    {
        string key = _catalogRevision + ":" + RuleSignature(rules);
        if (rules.Count == 0)
        {
            _countsCancellation?.Cancel(); _requestedCountsKey = key; _countsCacheKey = key; _countsCache = []; _countsError = "";
            return _countsCache;
        }
        if (_countsCacheKey == key) return _countsCache;
        if (_requestedCountsKey != key)
        {
            _requestedCountsKey = key; _countsError = ""; _countsCancellation?.Cancel(); _countsCancellation?.Dispose();
            _countsCancellation = new CancellationTokenSource();
            _countsTask = ComputeRuleCountsAsync(key, _countsCancellation.Token);
        }
        return null;
    }

    private async Task ComputeRuleCountsAsync(string key, CancellationToken cancellationToken)
    {
        try
        {
            IReadOnlyList<FileRuleCounts> counts = await _service.RunBackgroundAsync("统计规则真实命中", async (task, token) =>
            {
                var totals = new Dictionary<string, FileRuleCounts>();
                int total = _service.Catalog.CountFiles(); int completed = 0;
                for (int offset = 0; ; offset += 50)
                {
                    await task.WaitIfPausedAsync(token);
                    IReadOnlyList<ManagedFile> batch = _service.Catalog.LoadFiles(new FileQuery { Offset = offset, Limit = 50 });
                    foreach (FileRuleCounts count in _service.Rules.CountRuleMatches(batch))
                    {
                        FileRuleCounts previous = totals.GetValueOrDefault(count.RuleId) ?? new FileRuleCounts(count.RuleId, 0, 0, 0, 0);
                        totals[count.RuleId] = new FileRuleCounts(count.RuleId, previous.RawMatches + count.RawMatches,
                            previous.ClaimedMatches + count.ClaimedMatches, previous.TakenByEarlierRules + count.TakenByEarlierRules, previous.PendingContent + count.PendingContent);
                    }
                    completed += batch.Count; task.Report(completed, total);
                    if (batch.Count < 50) break;
                }
                return (IReadOnlyList<FileRuleCounts>)totals.Values.ToList();
            }, cancellationToken);
            if (_isClosed || cancellationToken.IsCancellationRequested || _requestedCountsKey != key) return;
            _countsCache = counts; _countsCacheKey = key; if (_view == "rules") RefreshRuleCountsView();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception exception)
        {
            if (_isClosed || cancellationToken.IsCancellationRequested || _requestedCountsKey != key) return;
            _countsError = exception.Message; NotifyFailure("统计规则命中", exception); if (_view == "rules") RefreshRuleCountsView();
        }
    }

    private static string CreateEvaluationKey(IReadOnlyList<ManagedFile> files, IReadOnlyList<FileRule> rules)
    {
        var signature = new StringBuilder(RuleSignature(rules));
        foreach (ManagedFile file in files)
        {
            signature.Append('|').Append(file.Id).Append('|').Append(file.Path).Append('|').Append(file.Size).Append('|')
                .Append(file.ModifiedUtc.UtcTicks).Append('|').Append(file.Missing).Append('|').Append(file.IsManaged).Append('|')
                .Append(file.ContentState).Append('|').Append(file.ContentReadGranted).Append('|').Append(file.ContentSize).Append('|')
                .Append(file.ContentModifiedUtc?.UtcTicks);
        }
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(signature.ToString())));
    }

    private static string RuleSignature(IReadOnlyList<FileRule> rules) => string.Join("|", rules.Select(rule =>
        rule.Id + ":" + rule.Name + ":" + rule.Enabled + ":" + rule.Priority + ":" + FileRuleEngine.ComputeAuthorizationFingerprint(rule)));
}
