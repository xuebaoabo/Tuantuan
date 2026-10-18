using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Tuantuan.Files;

internal enum FileRuleMatchState { NoMatch, Match, Unknown }
internal enum FileRuleConditionField { Extension, Name, Content, NameOrContent, Size, ModifiedUtc }
internal enum FileRuleSubdirectory { None, FileType, YearMonth }

/// <summary>条件以确定性的关键词、范围和排除组合，不执行文件中的表达式。</summary>
internal sealed record FileRuleCondition
{
    public FileRuleConditionField Field { get; init; }
    public string Value { get; init; } = "";
    public bool Exclude { get; init; }
    public long? MinimumSize { get; init; }
    public long? MaximumSize { get; init; }
    public DateTimeOffset? AfterUtc { get; init; }
    public DateTimeOffset? BeforeUtc { get; init; }
}

internal sealed record FileRuleAction
{
    public FileActionKind Kind { get; init; }
    public string TargetDirectory { get; init; } = "";
    public string TargetId { get; init; } = "";
    public FileRuleSubdirectory Subdirectory { get; init; }
    public FileConflictPolicy ConflictPolicy { get; init; }
}

/// <summary>自动授权绑定完整规则配置；扩大条件、来源或动作后旧授权自动失效。</summary>
internal sealed record FileRule
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public string Name { get; init; } = "";
    public bool Enabled { get; init; } = true;
    public int Priority { get; init; }
    public string SourceDirectory { get; init; } = "";
    public bool MatchAny { get; init; }
    public IReadOnlyList<FileRuleCondition> Conditions { get; init; } = [];
    public IReadOnlyList<FileRuleAction> Actions { get; init; } = [];
    public bool AutoRun { get; init; }
    public string AuthorizationFingerprint { get; init; } = "";
    public DateTimeOffset? AuthorizedUtc { get; init; }
}

internal sealed record FileRuleEvaluation(ManagedFile File, FileRule? Rule, FileRuleMatchState State, string Reason);
internal sealed record FileRuleCounts(string RuleId, int RawMatches, int ClaimedMatches, int TakenByEarlierRules, int PendingContent);

/// <summary>建议与执行共用的三值规则判断；高优先规则未知时阻止低优先规则接管。</summary>
internal sealed class FileRuleEngine(FileCatalog catalog)
{
    /// <summary>按列表优先级返回每份文件唯一归属；未知正文保持未知。</summary>
    public IReadOnlyList<FileRuleEvaluation> EvaluateRules(IEnumerable<ManagedFile> files, IEnumerable<FileRule>? rules = null)
    {
        List<FileRule> ruleList = (rules ?? catalog.LoadRules()).Where(rule => rule.Enabled).OrderBy(rule => rule.Priority).ThenBy(rule => rule.Id).ToList();
        List<FileRuleEvaluation> evaluationList = [];
        foreach (ManagedFile file in files.DistinctBy(file => file.Id))
        {
            ManagedFile evaluationFile = LoadContentForRules(file, ruleList);
            FileRuleEvaluation evaluation = new(file, null, FileRuleMatchState.NoMatch, "没有适用规则");
            foreach (FileRule rule in ruleList)
            {
                FileRuleMatchState state = EvaluateRule(evaluationFile, rule);
                if (state == FileRuleMatchState.NoMatch) continue;
                evaluation = new(file, rule, state, state == FileRuleMatchState.Unknown ? $"等待正文或访问权限；优先规则“{rule.Name}”尚未判定" : $"采用优先规则“{rule.Name}”");
                break;
            }
            evaluationList.Add(evaluation);
        }
        return evaluationList;
    }

    /// <summary>区分原始匹配、实际接管、优先接管及待正文数量。</summary>
    public IReadOnlyList<FileRuleCounts> CountRuleMatches(IEnumerable<ManagedFile> files)
    {
        List<FileRule> ruleList = catalog.LoadRules().OrderBy(rule => rule.Priority).ThenBy(rule => rule.Id).ToList();
        Dictionary<string, FileRuleCounts> countDictionary = ruleList.ToDictionary(rule => rule.Id, rule => new FileRuleCounts(rule.Id, 0, 0, 0, 0));
        foreach (ManagedFile file in files.DistinctBy(file => file.Id))
        {
            ManagedFile evaluationFile = LoadContentForRules(file, ruleList);
            bool hasOwner = false;
            foreach (FileRule rule in ruleList)
            {
                FileRuleMatchState state = EvaluateRule(evaluationFile, rule);
                FileRuleCounts counts = countDictionary[rule.Id];
                if (state == FileRuleMatchState.Match)
                {
                    counts = counts with { RawMatches = counts.RawMatches + 1 };
                    counts = hasOwner ? counts with { TakenByEarlierRules = counts.TakenByEarlierRules + 1 } : counts with { ClaimedMatches = counts.ClaimedMatches + 1 };
                }
                else if (state == FileRuleMatchState.Unknown) counts = counts with { PendingContent = counts.PendingContent + 1 };
                countDictionary[rule.Id] = counts;
                hasOwner |= state != FileRuleMatchState.NoMatch;
            }
        }
        return ruleList.Select(rule => countDictionary[rule.Id]).ToList();
    }

    /// <summary>在共享优先级中产生指定规则或合并规则的真实计划。</summary>
    public async Task<FileOperationPlan> PreviewRulesAsync(IEnumerable<ManagedFile> files, string? ruleId = null, CancellationToken cancellationToken = default, bool automatic = false)
    {
        FileOperationService operations = new(catalog);
        FileOperationPlan plan = new() { Scope = ruleId == null ? "当前文件范围的规则预览" : "指定规则实际接管的文件", IsAutomatic = automatic };
        foreach (FileRuleEvaluation evaluation in EvaluateRules(files))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (evaluation.Rule == null || (ruleId != null && evaluation.Rule.Id != ruleId)) continue;
            FileRule rule = evaluation.Rule;
            if (automatic && !HasCurrentAuthorization(rule))
            {
                plan.Steps.Add(new FileOperationStep { FileId = evaluation.File.Id, SourcePath = evaluation.File.Path, RuleId = rule.Id, Status = FileOperationStatus.Skipped, Message = "此规则没有当前范围的自动执行授权" });
                continue;
            }
            if (evaluation.State == FileRuleMatchState.Unknown)
            {
                plan.Steps.Add(new FileOperationStep { FileId = evaluation.File.Id, SourcePath = evaluation.File.Path, RuleId = rule.Id, RuleFingerprint = ComputeAuthorizationFingerprint(rule), Status = FileOperationStatus.Skipped, Message = evaluation.Reason });
                continue;
            }
            ValidateRule(rule);
            foreach (FileRuleAction action in rule.Actions.OrderBy(action => action.Kind is FileActionKind.Move or FileActionKind.Copy ? 0 : 1))
            {
                string targetDirectory = action.TargetDirectory;
                if (action.Subdirectory == FileRuleSubdirectory.FileType)
                    targetDirectory = Path.Combine(targetDirectory, evaluation.File.Extension.TrimStart('.') is { Length: > 0 } extension ? extension : "无扩展名");
                else if (action.Subdirectory == FileRuleSubdirectory.YearMonth)
                    targetDirectory = Path.Combine(targetDirectory, evaluation.File.ModifiedUtc.ToLocalTime().ToString("yyyy-MM"));
                FileOperationPlan actionPlan = await operations.PreviewAsync([evaluation.File], action.Kind, targetDirectory, action.ConflictPolicy, cancellationToken: cancellationToken, automatic: automatic);
                foreach (FileOperationStep step in actionPlan.Steps)
                {
                    FileVersion? version = step.SourceVersion;
                    if (step.Status == FileOperationStatus.Ready && action.Kind is FileActionKind.AddCollection or FileActionKind.AddTag)
                    {
                        try
                        {
                            version = await FileOperationService.CaptureVersionAsync(evaluation.File.Path, cancellationToken);
                            if (version.Size != evaluation.File.Size || version.ModifiedUtc != evaluation.File.ModifiedUtc) throw new IOException("文件已变化，请先刷新再计算规则。");
                        }
                        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                        {
                            step.Status = FileOperationStatus.Skipped;
                            step.Message = exception.Message;
                        }
                    }
                    plan.Steps.Add(step with { RuleId = rule.Id, RuleFingerprint = ComputeAuthorizationFingerprint(rule), TargetValue = action.TargetId, RuleName = rule.Name, SourceVersion = version });
                }
            }
        }
        operations.ResolvePlanConflicts(plan);
        return plan;
    }

    /// <summary>调用方仅在展示完整授权范围并获得用户确认后保存返回的规则。</summary>
    public static FileRule AuthorizeAutomaticRule(FileRule rule)
    {
        ValidateRule(rule);
        if (string.IsNullOrWhiteSpace(rule.SourceDirectory)) throw new InvalidOperationException("自动规则必须指定已授权来源目录。");
        return rule with { AutoRun = true, AuthorizedUtc = DateTimeOffset.UtcNow, AuthorizationFingerprint = ComputeAuthorizationFingerprint(rule) };
    }

    public static bool HasCurrentAuthorization(FileRule rule) => rule.Enabled && rule.AutoRun && rule.AuthorizedUtc != null && rule.AuthorizationFingerprint == ComputeAuthorizationFingerprint(rule);

    public static string ComputeAuthorizationFingerprint(FileRule rule) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { rule.SourceDirectory, rule.Priority, rule.MatchAny, rule.Conditions, rule.Actions }))));

    /// <summary>拒绝自动删除、多个磁盘动作及无效范围，防止循环计划。</summary>
    public static void ValidateRule(FileRule rule)
    {
        if (string.IsNullOrWhiteSpace(rule.Name)) throw new ArgumentException("请填写规则名称。");
        if (rule.SourceDirectory.Length > 0 && !Path.IsPathFullyQualified(rule.SourceDirectory)) throw new ArgumentException("来源目录应为完整绝对路径。");
        if (rule.Actions.Count == 0) throw new ArgumentException("请至少选择一个动作。");
        if (rule.Actions.Count(action => action.Kind is FileActionKind.Move or FileActionKind.Copy) > 1) throw new ArgumentException("一条规则仅允许一个移动或复制动作，可组合集合和标签。");
        foreach (FileRuleAction action in rule.Actions)
        {
            if (action.Kind is not (FileActionKind.Move or FileActionKind.Copy or FileActionKind.AddCollection or FileActionKind.AddTag)) throw new ArgumentException("规则仅支持移动、复制、加入集合和添加标签。");
            if (action.Kind is FileActionKind.Move or FileActionKind.Copy)
            {
                if (!Path.IsPathFullyQualified(action.TargetDirectory)) throw new ArgumentException("磁盘动作需要完整目标目录。");
                if (!string.IsNullOrWhiteSpace(rule.SourceDirectory) && FileOperationService.IsPathWithin(action.TargetDirectory, rule.SourceDirectory)) throw new ArgumentException("规则目标不能位于来源内部，以避免重复收纳和归档循环。");
            }
            else if (string.IsNullOrWhiteSpace(action.TargetId)) throw new ArgumentException("请选择目标集合或标签。");
        }
        foreach (FileRuleCondition condition in rule.Conditions)
        {
            if (condition.Field is not (FileRuleConditionField.Size or FileRuleConditionField.ModifiedUtc) && string.IsNullOrWhiteSpace(condition.Value)) throw new ArgumentException("关键词或扩展名不能为空。");
            if (condition.MinimumSize < 0 || condition.MaximumSize < 0 || condition.MinimumSize > condition.MaximumSize || condition.AfterUtc > condition.BeforeUtc) throw new ArgumentException("条件范围不能为负，起点不能大于终点。");
        }
    }

    public static FileRuleMatchState EvaluateRule(ManagedFile file, FileRule rule)
    {
        if (!rule.Enabled || file.Missing || !file.IsManaged) return FileRuleMatchState.NoMatch;
        if (!string.IsNullOrWhiteSpace(rule.SourceDirectory) && !FileOperationService.IsPathWithin(file.Path, rule.SourceDirectory)) return FileRuleMatchState.NoMatch;
        bool unknownExclusion = false;
        foreach (FileRuleCondition exclusion in rule.Conditions.Where(condition => condition.Exclude))
        {
            FileRuleMatchState state = EvaluateCondition(file, exclusion);
            if (state == FileRuleMatchState.NoMatch) return FileRuleMatchState.NoMatch;
            unknownExclusion |= state == FileRuleMatchState.Unknown;
        }
        bool hasUnknown = false;
        bool hasPositive = false;
        foreach (FileRuleCondition condition in rule.Conditions.Where(condition => !condition.Exclude))
        {
            hasPositive = true;
            FileRuleMatchState state = EvaluateCondition(file, condition);
            if (rule.MatchAny && state == FileRuleMatchState.Match) return unknownExclusion ? FileRuleMatchState.Unknown : FileRuleMatchState.Match;
            if (!rule.MatchAny && state == FileRuleMatchState.NoMatch) return FileRuleMatchState.NoMatch;
            hasUnknown |= state == FileRuleMatchState.Unknown;
        }
        if (rule.MatchAny && hasPositive && !hasUnknown) return FileRuleMatchState.NoMatch;
        return hasUnknown || unknownExclusion ? FileRuleMatchState.Unknown : FileRuleMatchState.Match;
    }

    private static FileRuleMatchState EvaluateCondition(ManagedFile file, FileRuleCondition condition)
    {
        bool contentReady = HasCurrentContent(file);
        FileRuleMatchState state = condition.Field switch
        {
            FileRuleConditionField.Extension => Match(condition.Value.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries).Any(extension => file.Extension.Equals(extension.StartsWith('.') ? extension : "." + extension, StringComparison.OrdinalIgnoreCase))),
            FileRuleConditionField.Name => Match(file.Name.Contains(condition.Value, StringComparison.OrdinalIgnoreCase)),
            FileRuleConditionField.Content => contentReady ? Match(file.ContentText.Contains(condition.Value, StringComparison.OrdinalIgnoreCase)) : FileRuleMatchState.Unknown,
            FileRuleConditionField.NameOrContent => MatchNameOrContent(file, condition.Value, contentReady),
            FileRuleConditionField.Size => Match((condition.MinimumSize == null || file.Size >= condition.MinimumSize) && (condition.MaximumSize == null || file.Size <= condition.MaximumSize)),
            FileRuleConditionField.ModifiedUtc => Match((condition.AfterUtc == null || file.ModifiedUtc >= condition.AfterUtc) && (condition.BeforeUtc == null || file.ModifiedUtc <= condition.BeforeUtc)),
            _ => FileRuleMatchState.Unknown
        };
        if (!condition.Exclude || state == FileRuleMatchState.Unknown) return state;
        return state == FileRuleMatchState.Match ? FileRuleMatchState.NoMatch : FileRuleMatchState.Match;
    }

    private static FileRuleMatchState MatchNameOrContent(ManagedFile file, string keyword, bool contentReady)
    {
        if (file.Name.Contains(keyword, StringComparison.OrdinalIgnoreCase)) return FileRuleMatchState.Match;
        return contentReady ? Match(file.ContentText.Contains(keyword, StringComparison.OrdinalIgnoreCase)) : FileRuleMatchState.Unknown;
    }

    private static bool HasCurrentContent(ManagedFile file)
    {
        if (file.ContentIsPartial || file.ContentState != FileContentState.Ready || file.ContentSize != file.Size || file.ContentModifiedUtc != file.ModifiedUtc) return false;
        try
        {
            FileInfo disk = new(file.Path);
            return disk.Exists && disk.Length == file.ContentSize && disk.LastWriteTimeUtc == file.ContentModifiedUtc.Value.UtcDateTime;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { return false; }
    }

    private ManagedFile LoadContentForRules(ManagedFile file, IReadOnlyList<FileRule> rules)
    {
        if (!file.ContentIsPartial || !rules.Any(rule => rule.Enabled && rule.Conditions.Any(condition => condition.Field is FileRuleConditionField.Content or FileRuleConditionField.NameOrContent))) return file;
        return catalog.FindFile(file.Id) ?? file;
    }

    private static FileRuleMatchState Match(bool matches) => matches ? FileRuleMatchState.Match : FileRuleMatchState.NoMatch;
}
