using System.Text.Json;
using Microsoft.Data.Sqlite;
using Tuantuan.Data;
using Tuantuan.Files;
using Xunit;

namespace Tuantuan.Tests;

/// <summary>智能多级分类的确认、移动边界及持久恢复；仅操作隔离临时文件。</summary>
public sealed class SmartHierarchyOrganizationTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "TuantuanSmartHierarchyTests", Guid.NewGuid().ToString("N"));
    private DataStore _store;
    private FileAssistantService _service;

    public SmartHierarchyOrganizationTests()
    {
        _store = new DataStore(Path.Combine(_directory, "state"));
        _store.Initialize();
        _service = new FileAssistantService(_store);
    }

    [Fact]
    public async Task Analyze_DefaultHierarchy_DoesNotCreateParentsOrChangeMetadata()
    {
        ManagedFile file = Register("in/接口协议.txt", "寄存器地址与功能码");
        string metadataBefore = JsonSerializer.Serialize(_service.Catalog.FindFile(file.Id));

        FileSmartOrganizationItem item = Assert.Single((await _service.AnalyzeSmartOrganizationAsync([file.Id], true)).Items);

        Assert.Equal("技术资料", item.ParentCategoryPath);
        Assert.Equal("设备协议", item.CollectionName);
        Assert.Equal(item.ParentCategoryPath, item.Suggestion.ParentCategoryPath);
        Assert.Empty(_service.LoadCollectionTree());
        Assert.Empty(_service.Catalog.LoadCollections());
        Assert.Empty(_service.Catalog.LoadOperations());
        Assert.Equal(metadataBefore, JsonSerializer.Serialize(_service.Catalog.FindFile(file.Id)));
        Assert.Equal("寄存器地址与功能码", File.ReadAllText(file.Path));
    }

    [Fact]
    public async Task ApplyCollections_EditedThreeLevelParent_PreservesSourceAndBuildsNavigableTree()
    {
        ManagedFile file = Register("in/接口协议.txt", "unchanged physical source");
        DateTime modified = File.GetLastWriteTimeUtc(file.Path);
        FileSmartOrganizationAnalysis analysis = await _service.AnalyzeSmartOrganizationAsync([file.Id], false);
        FileSmartOrganizationItem item = Assert.Single(analysis.Items);
        item.ParentCategoryPath = " 工作文档 / 设备资料 / 雷达 ";
        item.CollectionName = " 协议 ";

        FileOperationRecord record = Assert.Single(await _service.ApplySmartCollectionsAsync(analysis));

        Assert.Equal(FileOperationStatus.Succeeded, record.Status);
        FileCollectionTreeNode root = Assert.Single(_service.LoadCollectionTree());
        Assert.Equal("工作文档", root.Name);
        FileCollectionTreeNode device = Assert.Single(root.Children);
        Assert.Equal("设备资料", device.Name);
        FileCollectionTreeNode radar = Assert.Single(device.Children);
        Assert.Equal("雷达", radar.Name);
        FileCollectionTreeNode leaf = Assert.Single(radar.Children);
        Assert.Equal("协议", leaf.Name);
        Assert.Equal(file.Id, Assert.Single(_service.Catalog.LoadFiles(new FileQuery { CollectionIds = root.CollectionIds })).Id);
        ManagedFile updated = _service.Catalog.FindFile(file.Id)!;
        Assert.Equal(leaf.Collection!.Id, Assert.Single(updated.Collections).Id);
        Assert.False(updated.Inbox);
        Assert.Equal(file.Path, updated.Path);
        Assert.Equal("unchanged physical source", File.ReadAllText(file.Path));
        Assert.Equal(modified, File.GetLastWriteTimeUtc(file.Path));
        FileSmartClassificationIntent intent = JsonSerializer.Deserialize<FileSmartClassificationIntent>(record.TargetValue)!;
        Assert.Equal("工作文档 / 设备资料 / 雷达", intent.ParentCategoryPath);
        Assert.Equal("协议", intent.CollectionName);
        RestartService();
        Assert.Equal(root.CollectionIds, Assert.Single(_service.LoadCollectionTree()).CollectionIds);
    }

    [Fact]
    public async Task ApplyCollections_SameLeafUnderDifferentParents_UsesDifferentCollections()
    {
        ManagedFile first = Register("in/采购合同.txt", "one");
        ManagedFile second = Register("in/销售合同.txt", "two");
        FileSmartOrganizationAnalysis analysis = await _service.AnalyzeSmartOrganizationAsync([first.Id, second.Id], false);
        analysis.Items[0].ParentCategoryPath = "客户甲 / 项目";
        analysis.Items[1].ParentCategoryPath = "客户乙 / 项目";
        foreach (FileSmartOrganizationItem item in analysis.Items) item.CollectionName = "合同";

        IReadOnlyList<FileOperationRecord> records = await _service.ApplySmartCollectionsAsync(analysis);

        Assert.All(records, record => Assert.Equal(FileOperationStatus.Succeeded, record.Status));
        string firstCollectionId = Assert.Single(_service.Catalog.FindFile(first.Id)!.Collections).Id;
        string secondCollectionId = Assert.Single(_service.Catalog.FindFile(second.Id)!.Collections).Id;
        Assert.NotEqual(firstCollectionId, secondCollectionId);
        IReadOnlyList<FileCollectionTreeNode> roots = _service.LoadCollectionTree();
        Assert.Equal(2, roots.Count);
        FileCollectionTreeNode firstRoot = Assert.Single(roots, node => node.Name == "客户甲");
        FileCollectionTreeNode secondRoot = Assert.Single(roots, node => node.Name == "客户乙");
        Assert.Contains(firstCollectionId, firstRoot.CollectionIds);
        Assert.DoesNotContain(secondCollectionId, firstRoot.CollectionIds);
        Assert.Equal("合同", Assert.Single(Assert.Single(firstRoot.Children).Children).Name);
        Assert.Equal("合同", Assert.Single(Assert.Single(secondRoot.Children).Children).Name);
    }

    [Fact]
    public async Task ApplyCollections_EmptyParent_AllowsExplicitTopLevelClassification()
    {
        ManagedFile file = Register("in/采购合同.txt", "one");
        FileSmartOrganizationAnalysis analysis = await _service.AnalyzeSmartOrganizationAsync([file.Id], false);
        analysis.Items[0].ParentCategoryPath = "";
        analysis.Items[0].CollectionName = "自定顶层";

        Assert.Equal(FileOperationStatus.Succeeded, Assert.Single(await _service.ApplySmartCollectionsAsync(analysis)).Status);

        FileCollectionTreeNode root = Assert.Single(_service.LoadCollectionTree());
        Assert.Equal("自定顶层", root.Name);
        Assert.Empty(root.Children);
    }

    [Fact]
    public async Task PreviewAndExecuteMoves_UsesEveryParentSegmentAndHonorsExclusion()
    {
        ManagedFile first = Register("in/采购合同.txt", "one");
        ManagedFile excluded = Register("in/销售合同.txt", "two");
        FileSmartOrganizationAnalysis analysis = await _service.AnalyzeSmartOrganizationAsync([first.Id, excluded.Id], false);
        foreach (FileSmartOrganizationItem item in analysis.Items) { item.ParentCategoryPath = "工作 / 客户甲 / 已签"; item.CollectionName = "合同"; }
        string targetRoot = Path.Combine(_directory, "target");

        FileOperationPlan plan = await _service.PreviewSmartMovesAsync(analysis, targetRoot);

        Assert.Equal(Path.Combine(targetRoot, "工作", "客户甲", "已签", "合同", "采购合同.txt"), plan.Steps[0].TargetPath);
        Assert.All(plan.Steps, step => Assert.Equal("工作 / 客户甲 / 已签 / 合同", step.TargetValue));
        Assert.False(Directory.Exists(targetRoot));
        Assert.Empty(_service.LoadCollectionTree());
        plan.Steps[1].IsExcluded = true;
        IReadOnlyList<FileOperationRecord> results = await _service.ExecuteSmartMovesAsync(analysis, plan);

        Assert.Equal(FileOperationStatus.Succeeded, results[0].Status);
        Assert.Equal(FileOperationStatus.Skipped, results[1].Status);
        Assert.False(File.Exists(first.Path));
        Assert.Equal("one", File.ReadAllText(plan.Steps[0].TargetPath));
        Assert.Equal("two", File.ReadAllText(excluded.Path));
        Assert.Empty(_service.Catalog.FindFile(excluded.Id)!.Collections);
        FileCollectionTreeNode root = Assert.Single(_service.LoadCollectionTree());
        Assert.Equal("工作", root.Name);
        Assert.Equal(first.Id, Assert.Single(_service.Catalog.LoadFiles(new FileQuery { CollectionIds = root.CollectionIds })).Id);
    }

    [Theory]
    [InlineData("客户 / 改后")]
    [InlineData("")]
    [InlineData("../escape")]
    public async Task ExecuteMoves_ParentEditedAfterPreview_RejectsBeforeAnyWrite(string changedParent)
    {
        ManagedFile file = Register("in/采购合同.txt", "one");
        FileSmartOrganizationAnalysis analysis = await _service.AnalyzeSmartOrganizationAsync([file.Id], false);
        FileOperationPlan plan = await _service.PreviewSmartMovesAsync(analysis, Path.Combine(_directory, "target"));
        analysis.Items[0].ParentCategoryPath = changedParent;

        await Assert.ThrowsAsync<InvalidOperationException>(() => _service.ExecuteSmartMovesAsync(analysis, plan));

        Assert.Empty(_service.Catalog.LoadOperations());
        Assert.Empty(_service.LoadCollectionTree());
        Assert.True(File.Exists(file.Path));
        Assert.False(Directory.Exists(Path.Combine(_directory, "target")));
    }

    [Theory]
    [InlineData("../outside")]
    [InlineData("C:/outside")]
    [InlineData("父级/../outside")]
    [InlineData("父级//子级")]
    [InlineData("父级/CON")]
    [InlineData("父级/LPT1.txt")]
    [InlineData("父级/COM¹")]
    [InlineData("父级/name.")]
    public async Task PreviewMoves_InvalidParentSegment_SkipsWithoutCreatingDirectories(string parentPath)
    {
        ManagedFile file = Register("in/采购合同.txt", "one");
        FileSmartOrganizationAnalysis analysis = await _service.AnalyzeSmartOrganizationAsync([file.Id], false);
        analysis.Items[0].ParentCategoryPath = parentPath;
        string targetRoot = Path.Combine(_directory, "target");

        FileOperationPlan preview = await _service.PreviewSmartMovesAsync(analysis, targetRoot);

        Assert.Equal(FileOperationStatus.Skipped, Assert.Single(preview.Steps).Status);
        Assert.Equal(FileOperationStatus.Skipped, Assert.Single(await _service.ExecuteSmartMovesAsync(analysis, preview)).Status);
        Assert.False(Directory.Exists(targetRoot));
        Assert.True(File.Exists(file.Path));
        Assert.Empty(_service.LoadCollectionTree());
    }

    [Fact]
    public async Task PreviewMoves_ExistingFileInsideNestedTarget_IsNeverOverwritten()
    {
        ManagedFile file = Register("in/采购合同.txt", "incoming");
        string existing = WriteFile("target/商务资料/合同协议/采购合同.txt", "existing original");
        FileSmartOrganizationAnalysis analysis = await _service.AnalyzeSmartOrganizationAsync([file.Id], false);

        FileOperationPlan preview = await _service.PreviewSmartMovesAsync(analysis, Path.Combine(_directory, "target"));
        FileOperationRecord result = Assert.Single(await _service.ExecuteSmartMovesAsync(analysis, preview));

        Assert.Equal(FileOperationStatus.Skipped, result.Status);
        Assert.Equal("existing original", File.ReadAllText(existing));
        Assert.Equal("incoming", File.ReadAllText(file.Path));
        Assert.Empty(_service.LoadCollectionTree());
    }

    [Fact]
    public async Task ResumeClassification_AfterMoveClassificationFailure_UsesPersistedParentAfterRestart()
    {
        ManagedFile file = Register("in/采购合同.txt", "one");
        FileSmartOrganizationAnalysis analysis = await _service.AnalyzeSmartOrganizationAsync([file.Id], false);
        analysis.Items[0].ParentCategoryPath = "确认时 / 客户甲";
        analysis.Items[0].CollectionName = "已签合同";
        FileOperationPlan preview = await _service.PreviewSmartMovesAsync(analysis, Path.Combine(_directory, "target"));
        FileOperationStep step = Assert.Single(preview.Steps);
        bool failedOnce = false;
        void FailClassificationOnce()
        {
            if (failedOnce || _service.Catalog.FindOperation(step.Id)?.Status != FileOperationStatus.Succeeded
                || _service.Catalog.FindOperation(step.Id + ":smart")?.ResultFileId.Length == 0) return;
            failedOnce = true;
            throw new IOException("isolated simulated metadata interruption");
        }
        _store.Changed += FailClassificationOnce;
        IReadOnlyList<FileOperationRecord> results;
        try { results = await _service.ExecuteSmartMovesAsync(analysis, preview); }
        finally { _store.Changed -= FailClassificationOnce; }

        Assert.True(failedOnce);
        Assert.Equal(FileOperationStatus.Succeeded, results[0].Status);
        Assert.Equal(FileOperationStatus.Failed, results[1].Status);
        Assert.Empty(_service.LoadCollectionTree());
        analysis.Items[0].ParentCategoryPath = "后来编辑";
        analysis.Items[0].CollectionName = "不应使用";
        RestartService();
        FileOperationRecord resumed = await _service.ResumeSmartClassificationAsync(step.Id + ":smart");

        Assert.Equal(FileOperationStatus.Succeeded, resumed.Status);
        FileCollectionTreeNode root = Assert.Single(_service.LoadCollectionTree());
        Assert.Equal("确认时", root.Name);
        FileCollectionTreeNode customer = Assert.Single(root.Children);
        Assert.Equal("客户甲", customer.Name);
        Assert.Equal("已签合同", Assert.Single(customer.Children).Name);
        Assert.Single(_service.Catalog.LoadOperations(kind: FileActionKind.Move));
        Assert.Equal("one", File.ReadAllText(step.TargetPath));
        Assert.False(File.Exists(file.Path));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ResumeClassification_LegacyIntentWithoutParent_RemainsSingleLevel(bool moved)
    {
        ManagedFile file = Register("in/采购合同.txt", "legacy bytes");
        string diskId = "";
        string targetPath = "";
        if (moved)
        {
            FileOperationPlan plan = await _service.Operations.PreviewAsync([file], FileActionKind.Move, Path.Combine(_directory, "target"));
            plan.Steps[0] = plan.Steps[0] with { TargetValue = "旧分类" };
            FileOperationRecord disk = Assert.Single(await _service.Operations.ExecuteAsync(plan));
            diskId = disk.Id;
            targetPath = disk.TargetPath;
        }
        var intent = new FileOperationRecord { FileId = file.Id, SourcePath = file.Path, TargetPath = targetPath,
            SourceVersion = new FileVersion(file.Size, file.ModifiedUtc, ""), Kind = FileActionKind.SmartClassify,
            Status = FileOperationStatus.NeedsReview,
            TargetValue = JsonSerializer.Serialize(new { DiskOperationId = diskId, CollectionName = "旧分类" }) };
        _service.Catalog.AppendOperation(intent);
        RestartService();

        FileOperationRecord resumed = await _service.ResumeSmartClassificationAsync(intent.Id);

        Assert.Equal(FileOperationStatus.Succeeded, resumed.Status);
        FileCollectionTreeNode root = Assert.Single(_service.LoadCollectionTree());
        Assert.Equal("旧分类", root.Name);
        Assert.Empty(root.Children);
        Assert.Equal("legacy bytes", File.ReadAllText(moved ? targetPath : file.Path));
        Assert.Equal(moved ? 1 : 0, _service.Catalog.LoadOperations(kind: FileActionKind.Move).Count);
    }

    [Fact]
    public async Task ApplyHierarchy_CorruptedSettings_RecordsFailureWithoutCreatingOrOverwritingCollections()
    {
        ManagedFile file = Register("in/采购合同.txt", "original bytes");
        FileSmartOrganizationAnalysis analysis = await _service.AnalyzeSmartOrganizationAsync([file.Id], false);
        const string hierarchyKey = "files.smart-collection-hierarchy.v1";
        _store.SetSetting(hierarchyKey, "unreadable hierarchy object");

        FileOperationRecord record = Assert.Single(await _service.ApplySmartCollectionsAsync(analysis));

        Assert.Equal(FileOperationStatus.Failed, record.Status);
        Assert.NotEmpty(record.Message);
        Assert.Empty(_service.Catalog.LoadCollections());
        Assert.Equal("unreadable hierarchy object", _store.GetSetting(hierarchyKey, ""));
        Assert.True(_service.Catalog.FindFile(file.Id)!.Inbox);
        Assert.Equal("original bytes", File.ReadAllText(file.Path));
    }

    private ManagedFile Register(string relativePath, string text) => _service.Catalog.RegisterFile(WriteFile(relativePath, text));

    private string WriteFile(string relativePath, string text)
    {
        string path = Path.Combine(_directory, relativePath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    private void RestartService()
    {
        _service.Dispose();
        _store = new DataStore(Path.Combine(_directory, "state"));
        _store.Initialize();
        _service = new FileAssistantService(_store);
    }

    public void Dispose()
    {
        _service.Dispose();
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_directory)) Directory.Delete(_directory, true);
    }
}
