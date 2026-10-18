using Microsoft.Data.Sqlite;
using Tuantuan.Data;
using Tuantuan.Files;
using Xunit;

namespace Tuantuan.Tests;

public sealed class FileRuleEngineTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "TuantuanRuleTests", Guid.NewGuid().ToString("N"));
    private readonly FileCatalog _catalog;

    public FileRuleEngineTests()
    {
        DataStore store = new(Path.Combine(_directory, "database"));
        store.Initialize();
        _catalog = new FileCatalog(store);
    }

    [Fact]
    public void EvaluateRules_UnknownHighPriorityContent_BlocksLowerRule()
    {
        ManagedFile file = AddFile("report.txt", "正文尚未提取");
        FileRule high = Rule("正文优先", 0, new FileRuleCondition { Field = FileRuleConditionField.Content, Value = "发票", Exclude = true });
        FileRule low = Rule("任意txt", 1, new FileRuleCondition { Field = FileRuleConditionField.Extension, Value = "txt" });
        FileRuleEvaluation evaluation = Assert.Single(new FileRuleEngine(_catalog).EvaluateRules([file], [low, high]));
        Assert.Equal(FileRuleMatchState.Unknown, evaluation.State);
        Assert.Equal(high.Id, evaluation.Rule!.Id);
    }

    [Fact]
    public void EvaluateRule_AnyNameOrUnknownContent_UsesKnownTrue()
    {
        ManagedFile file = AddFile("发票.txt", "not indexed");
        FileRule rule = Rule("名称或正文", 0, new FileRuleCondition { Field = FileRuleConditionField.NameOrContent, Value = "发票" });
        Assert.Equal(FileRuleMatchState.Match, FileRuleEngine.EvaluateRule(file, rule));
    }

    [Fact]
    public void EvaluateRule_AllKnownFalseAndUnknownContent_UsesKnownFalse()
    {
        ManagedFile file = AddFile("report.txt", "not indexed");
        FileRule rule = Rule("全部满足", 0, new FileRuleCondition { Field = FileRuleConditionField.Extension, Value = ".pdf" }, new FileRuleCondition { Field = FileRuleConditionField.Content, Value = "发票" });
        Assert.Equal(FileRuleMatchState.NoMatch, FileRuleEngine.EvaluateRule(file, rule));
        Assert.Equal(FileRuleMatchState.Unknown, FileRuleEngine.EvaluateRule(file, rule with { MatchAny = true }));
    }

    [Fact]
    public void EvaluateRule_StaleContent_RemainsUnknownForNegativeCondition()
    {
        ManagedFile file = AddFile("report.txt", "发票关键词");
        file = file with { ContentState = FileContentState.Ready, ContentText = "其他", ContentSize = file.Size, ContentModifiedUtc = file.ModifiedUtc.AddSeconds(-1) };
        FileRule rule = Rule("排除正文", 0, new FileRuleCondition { Field = FileRuleConditionField.Content, Value = "发票", Exclude = true });
        Assert.Equal(FileRuleMatchState.Unknown, FileRuleEngine.EvaluateRule(file, rule));
    }

    [Fact]
    public void EvaluateRule_ExternalFileChangedBeforeScan_DoesNotUseOldReadyContent()
    {
        ManagedFile file = AddFile("report.txt", "发票");
        file = file with { ContentState = FileContentState.Ready, ContentText = "发票", ContentSize = file.Size, ContentModifiedUtc = file.ModifiedUtc };
        File.WriteAllText(file.Path, "内容已经改变");
        FileRule rule = Rule("正文条件", 0, new FileRuleCondition { Field = FileRuleConditionField.Content, Value = "发票" });
        Assert.Equal(FileRuleMatchState.Unknown, FileRuleEngine.EvaluateRule(file, rule));
    }

    [Fact]
    public void EvaluateRule_AnyMatchWithExcludedExtension_ExclusionStillBlocks()
    {
        ManagedFile file = AddFile("发票.txt", "text");
        FileRule rule = Rule("排除优先", 0, new FileRuleCondition { Field = FileRuleConditionField.Name, Value = "发票" }, new FileRuleCondition { Field = FileRuleConditionField.Extension, Value = "txt", Exclude = true }) with { MatchAny = true };
        Assert.Equal(FileRuleMatchState.NoMatch, FileRuleEngine.EvaluateRule(file, rule));
    }

    [Fact]
    public void EvaluateRules_PagedContentHasKeywordAfterSnippet_ReadsFullTextButReturnsSmallFile()
    {
        string body = new string('文', 1500) + "尾部发票";
        ManagedFile file = AddFile("report.txt", body);
        _catalog.SetContentReadGranted(file.Id, true);
        Assert.True(_catalog.SaveContent(file.Id, FileContentState.Ready, body, sourceSize: file.Size, sourceModifiedUtc: file.ModifiedUtc));
        FileRule rule = Rule("尾部正文", 0, new FileRuleCondition { Field = FileRuleConditionField.Content, Value = "尾部发票" });
        _catalog.SaveRule(rule);
        ManagedFile paged = Assert.Single(_catalog.LoadFiles());
        Assert.True(paged.ContentIsPartial);
        Assert.Equal(FileRuleMatchState.Unknown, FileRuleEngine.EvaluateRule(paged, rule));
        FileRuleEngine engine = new(_catalog);
        FileRuleEvaluation evaluation = Assert.Single(engine.EvaluateRules([paged]));
        Assert.Equal(FileRuleMatchState.Match, evaluation.State);
        Assert.True(evaluation.File.ContentIsPartial);
        Assert.Equal(1, Assert.Single(engine.CountRuleMatches([paged])).ClaimedMatches);
    }

    [Fact]
    public void AuthorizeAutomaticRule_ExpandedCondition_InvalidatesAuthorization()
    {
        FileRule rule = Rule("分类", 0, new FileRuleCondition { Field = FileRuleConditionField.Extension, Value = ".txt" }) with { SourceDirectory = Path.Combine(_directory, "source") };
        FileRule authorized = FileRuleEngine.AuthorizeAutomaticRule(rule);
        Assert.True(FileRuleEngine.HasCurrentAuthorization(authorized));
        Assert.False(FileRuleEngine.HasCurrentAuthorization(authorized with { Conditions = [] }));
        Assert.False(FileRuleEngine.HasCurrentAuthorization(authorized with { AutoRun = false }));
    }

    [Fact]
    public async Task PreviewRulesAsync_SingleRule_ExcludesEarlierClaimedFiles()
    {
        ManagedFile file = AddFile("report.txt", "ready");
        FileRule high = Rule("高优先", 0, new FileRuleCondition { Field = FileRuleConditionField.Extension, Value = "txt" });
        FileRule low = Rule("低优先", 1, new FileRuleCondition { Field = FileRuleConditionField.Extension, Value = "txt" });
        _catalog.SaveRule(high);
        _catalog.SaveRule(low);
        FileRuleEngine engine = new(_catalog);
        Assert.Empty((await engine.PreviewRulesAsync([file], low.Id)).Steps);
        Assert.Single((await engine.PreviewRulesAsync([file], high.Id)).Steps);
        FileRuleCounts counts = engine.CountRuleMatches([file]).Single(count => count.RuleId == low.Id);
        Assert.Equal(1, counts.RawMatches);
        Assert.Equal(0, counts.ClaimedMatches);
        Assert.Equal(1, counts.TakenByEarlierRules);
    }

    [Fact]
    public async Task ExecuteAsync_CombinedCopyAndCollection_AppliesToNewIdentity()
    {
        ManagedFile file = AddFile("report.txt", "content");
        FileCollection collection = _catalog.CreateCollection("副本");
        FileRule rule = Rule("组合动作", 0) with { Actions = [new FileRuleAction { Kind = FileActionKind.Copy, TargetDirectory = Path.Combine(_directory, "copies") }, new FileRuleAction { Kind = FileActionKind.AddCollection, TargetId = collection.Id }] };
        _catalog.SaveRule(rule);
        FileOperationPlan plan = await new FileRuleEngine(_catalog).PreviewRulesAsync([file]);
        IReadOnlyList<FileOperationRecord> results = await new FileOperationService(_catalog).ExecuteAsync(plan);
        Assert.Equal(2, results.Count);
        Assert.All(results, result => Assert.Equal(FileOperationStatus.Succeeded, result.Status));
        Assert.Empty(_catalog.FindFile(file.Id)!.Collections);
        Assert.Single(_catalog.FindFile(results[0].ResultFileId)!.Collections);
    }

    private FileRule Rule(string name, int priority, params FileRuleCondition[] conditions)
    {
        FileCollection collection = _catalog.CreateCollection(Guid.NewGuid().ToString("N"));
        return new FileRule { Name = name, Priority = priority, Conditions = conditions, Actions = [new FileRuleAction { Kind = FileActionKind.AddCollection, TargetId = collection.Id }] };
    }

    private ManagedFile AddFile(string name, string text)
    {
        string path = Path.Combine(_directory, "source", name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return _catalog.RegisterFile(path);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_directory)) Directory.Delete(_directory, true);
    }
}
