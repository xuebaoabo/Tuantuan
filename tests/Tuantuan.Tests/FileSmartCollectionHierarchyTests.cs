using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Tuantuan.Data;
using Tuantuan.Files;
using Xunit;

namespace Tuantuan.Tests;

/// <summary>智能集合层级只使用隔离数据库；分类路径不授权或创建真实磁盘目录。</summary>
public sealed class FileSmartCollectionHierarchyTests : IDisposable
{
    private const string HierarchyKey = "files.smart-collection-hierarchy.v1";
    private const string FolderMappingKey = "files.folder-collections.v1";
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "TuantuanSmartHierarchyTests", Guid.NewGuid().ToString("N"));
    private readonly DataStore _store;
    private readonly FileAssistantService _service;

    public FileSmartCollectionHierarchyTests()
    {
        _store = new DataStore(Path.Combine(_directory, "state"));
        _store.Initialize();
        _service = new FileAssistantService(_store);
    }

    [Fact]
    public void ResolveSmartCollectionPath_MultipleLevels_PersistsIdentityAndReusesAfterRestart()
    {
        FileCollection leaf = _service.ResolveSmartCollectionPath(" 技术资料/ 项目A ", " 协议 ");
        FileCollectionTreeNode root = Assert.Single(_service.LoadCollectionTree());
        FileCollectionTreeNode project = Assert.Single(root.Children);
        FileCollectionTreeNode child = Assert.Single(project.Children);
        Assert.Equal("技术资料", root.Name);
        Assert.Equal("项目A", project.Name);
        Assert.Equal("协议", child.Name);
        Assert.Equal("技术资料 / 项目A / 协议", child.FullName);
        Assert.Equal("collection:" + leaf.Id, child.Key);
        Assert.Equal([root.Collection!.Id, project.Collection!.Id, leaf.Id], root.CollectionIds);

        var restartedStore = new DataStore(Path.Combine(_directory, "state"));
        restartedStore.Initialize();
        using var restarted = new FileAssistantService(restartedStore);
        Assert.Equal(leaf.Id, restarted.ResolveSmartCollectionPath("技术资料 / 项目A", "协议").Id);
        Assert.Equal(3, restarted.Catalog.LoadCollections().Count);
        Assert.Equal(child.Key, Assert.Single(Assert.Single(Assert.Single(restarted.LoadCollectionTree()).Children).Children).Key);
        Assert.Empty(restarted.Catalog.LoadLocations());
    }

    [Fact]
    public void ResolveSmartCollectionPath_SameLeafUnderDifferentParents_UsesSeparateCollectionIdentities()
    {
        FileCollection first = _service.ResolveSmartCollectionPath("项目A", "合同");
        FileCollection second = _service.ResolveSmartCollectionPath("项目B", "合同");
        Assert.NotEqual(first.Id, second.Id);
        Assert.Equal(first.Id, _service.FindSmartCollectionPath("项目A", "合同")!.Id);
        Assert.Equal(second.Id, _service.FindSmartCollectionPath("项目B", "合同")!.Id);
        Assert.All(_service.LoadCollectionTree(), root => Assert.Equal("合同", Assert.Single(root.Children).Name));
    }

    [Fact]
    public void ResolveSmartCollectionPath_ManualSlashCollection_RemainsFlatAndSeparate()
    {
        FileCollection flat = _service.Catalog.CreateCollection("项目 / 商务");
        FileCollection root = _service.Catalog.CreateCollection("项目");
        FileCollection child = _service.ResolveSmartCollectionPath("项目", "商务");
        IReadOnlyList<FileCollectionTreeNode> roots = _service.LoadCollectionTree();
        Assert.Equal(2, roots.Count);
        Assert.Empty(Assert.Single(roots, node => node.Collection?.Id == flat.Id).Children);
        Assert.Equal(child.Id, Assert.Single(Assert.Single(roots, node => node.Collection?.Id == root.Id).Children).Collection!.Id);
        Assert.NotEqual(flat.Id, child.Id);
        Assert.Equal("商务", Assert.Single(Assert.Single(roots, node => node.Collection?.Id == root.Id).Children).Name);
        Assert.Equal("项目 / 商务", _service.Catalog.LoadCollections().Single(collection => collection.Id == flat.Id).Name);
    }

    [Fact]
    public void ResolveSmartCollectionPath_ExistingTopLevelCategory_ReusesWithoutWriting()
    {
        FileCollection existing = _service.Catalog.CreateCollection("发票报销");
        int changes = 0;
        _store.Changed += () => changes++;
        Assert.Equal(existing.Id, _service.ResolveSmartCollectionPath("", "发票报销").Id);
        Assert.Equal(0, changes);
    }

    [Fact]
    public void LoadCollectionTree_RenamedParentAndLeaf_KeepsRelationshipsAndStableKeys()
    {
        FileCollection leaf = _service.ResolveSmartCollectionPath("技术 / 项目A", "协议");
        FileCollectionTreeNode root = Assert.Single(_service.LoadCollectionTree());
        FileCollectionTreeNode project = Assert.Single(root.Children);
        _service.Catalog.RenameCollection(project.Collection!.Id, "项目B");
        _service.Catalog.RenameCollection(leaf.Id, "接口资料");
        FileCollectionTreeNode renamedProject = Assert.Single(Assert.Single(_service.LoadCollectionTree()).Children);
        Assert.Equal(project.Key, renamedProject.Key);
        Assert.Equal("项目B", renamedProject.Name);
        Assert.Equal("接口资料", Assert.Single(renamedProject.Children).Name);
        Assert.Equal(leaf.Id, _service.ResolveSmartCollectionPath("技术 / 项目B", "接口资料").Id);
        Assert.Equal(3, _service.Catalog.LoadCollections().Count);
    }

    [Fact]
    public void LoadCollectionTree_DeletedParent_PromotesChildrenWithoutLosingDescendantsOrWriting()
    {
        FileCollection leaf = _service.ResolveSmartCollectionPath("技术 / 项目A", "协议");
        FileCollectionTreeNode root = Assert.Single(_service.LoadCollectionTree());
        string projectId = Assert.Single(root.Children).Collection!.Id;
        _service.Catalog.DeleteCollection(root.Collection!.Id);
        int changes = 0;
        _store.Changed += () => changes++;
        FileCollectionTreeNode promoted = Assert.Single(_service.LoadCollectionTree());
        Assert.Equal(projectId, promoted.Collection!.Id);
        Assert.Equal("项目A", promoted.Name);
        Assert.Equal(leaf.Id, Assert.Single(promoted.Children).Collection!.Id);
        Assert.Equal(0, changes);
    }

    [Fact]
    public void LoadCollectionTree_ParentCycleAndMissingIds_RemainsVisibleAndReadOnly()
    {
        FileCollection first = _service.ResolveSmartCollectionPath("", "First");
        FileCollection second = _service.ResolveSmartCollectionPath("", "Second");
        FileCollection orphan = _service.ResolveSmartCollectionPath("", "Orphan");
        Dictionary<string, FileSmartCollectionRelation> relations = ReadRelations();
        relations[first.Id] = relations[first.Id] with { ParentKey = "collection:" + second.Id };
        relations[second.Id] = relations[second.Id] with { ParentKey = "collection:" + first.Id };
        relations[orphan.Id] = relations[orphan.Id] with { ParentKey = "collection:missing" };
        relations["missing-child"] = new FileSmartCollectionRelation { ParentKey = "collection:" + first.Id, Name = "gone" };
        _store.SetSetting(HierarchyKey, relations);
        int changes = 0;
        _store.Changed += () => changes++;
        IReadOnlyList<FileCollectionTreeNode> roots = _service.LoadCollectionTree();
        Assert.Equal(3, roots.SelectMany(node => node.CollectionIds).Distinct().Count());
        Assert.Contains(roots, node => node.Collection?.Id == orphan.Id);
        Assert.Equal(0, changes);
    }

    [Fact]
    public void LoadCollectionTree_InvalidSerializedHierarchy_FallsBackWithoutChangingCollections()
    {
        _service.Catalog.CreateCollection("One");
        _store.SetSetting(HierarchyKey, "invalid hierarchy payload");
        int changes = 0;
        _store.Changed += () => changes++;
        Assert.Equal("One", Assert.Single(_service.LoadCollectionTree()).Name);
        Assert.Throws<JsonException>(() => _service.ResolveSmartCollectionPath("新父级", "新子级"));
        Assert.Single(_service.Catalog.LoadCollections());
        Assert.Equal("invalid hierarchy payload", _store.GetSetting(HierarchyKey, ""));
        Assert.Equal(0, changes);
    }

    [Fact]
    public void ResolveSmartCollectionPath_ExistingVirtualFolderParent_AttachesBelowOriginalTree()
    {
        (FileCollection root, FileCollection nativeChild, string intermediateDirectory) = CreateFolderTree();
        FileCollection child = _service.ResolveSmartCollectionPath("工作 / 设备", "智能建议");
        FileCollectionTreeNode rootNode = Assert.Single(_service.LoadCollectionTree());
        FileCollectionTreeNode virtualParent = Assert.Single(rootNode.Children);
        Assert.Equal(root.Id, rootNode.Collection!.Id);
        Assert.Null(virtualParent.Collection);
        Assert.Equal("folder-group:" + CanonicalPath(intermediateDirectory), virtualParent.Key);
        Assert.Equal(2, virtualParent.Children.Count);
        Assert.Contains(virtualParent.Children, node => node.Collection?.Id == child.Id && node.Name == "智能建议");
        Assert.Contains(virtualParent.Children, node => node.Collection?.Id == nativeChild.Id);
    }

    [Fact]
    public void ResolveSmartCollectionPath_VirtualFolderAsLeaf_PromotesOnceAndRetainsAnchoredChildren()
    {
        (_, FileCollection nativeChild, _) = CreateFolderTree();
        _service.Catalog.CreateCollection("设备");
        FileCollection smartChild = _service.ResolveSmartCollectionPath("工作 / 设备", "智能建议");
        FileCollection promoted = _service.ResolveSmartCollectionPath("工作", "设备");
        FileCollectionTreeNode work = Assert.Single(_service.LoadCollectionTree(), node => node.Name == "工作");
        FileCollectionTreeNode parent = Assert.Single(work.Children);
        Assert.Equal(promoted.Id, parent.Collection!.Id);
        Assert.Equal("设备", parent.Name);
        Assert.Equal(2, parent.Children.Count);
        Assert.Contains(parent.CollectionIds, id => id == nativeChild.Id);
        Assert.Contains(parent.CollectionIds, id => id == smartChild.Id);
        Assert.Equal(promoted.Id, _service.ResolveSmartCollectionPath("工作", "设备").Id);
        Assert.Equal(smartChild.Id, _service.FindSmartCollectionPath("工作 / 设备", "智能建议")!.Id);
    }

    [Fact]
    public void ResolveSmartCollectionPath_LongFullPath_PreservesVisibleNamesAndUniqueStorage()
    {
        string parent = new('项', 100);
        string leaf = new('协', 100);
        FileCollection first = _service.ResolveSmartCollectionPath(parent, leaf);
        FileCollection second = _service.ResolveSmartCollectionPath(parent, leaf);
        Assert.Equal(first.Id, second.Id);
        FileCollectionTreeNode root = Assert.Single(_service.LoadCollectionTree());
        Assert.Equal(parent, root.Name);
        Assert.Equal(leaf, Assert.Single(root.Children).Name);
        Assert.All(_service.Catalog.LoadCollections(), collection => Assert.InRange(collection.Name.Length, 1, 100));
    }

    [Fact]
    public void FindSmartCollectionPath_MissingOrAmbiguousPath_NeverCreatesOrReparents()
    {
        Assert.Null(_service.FindSmartCollectionPath("未建立 / 项目", "协议"));
        Assert.Empty(_service.Catalog.LoadCollections());
        FileCollection first = _service.ResolveSmartCollectionPath("", "First");
        FileCollection second = _service.ResolveSmartCollectionPath("", "Second");
        Dictionary<string, FileSmartCollectionRelation> relations = ReadRelations();
        relations[first.Id] = relations[first.Id] with { Name = "重复" };
        relations[second.Id] = relations[second.Id] with { Name = "重复" };
        _store.SetSetting(HierarchyKey, relations);
        int changes = 0;
        _store.Changed += () => changes++;
        Assert.Throws<InvalidOperationException>(() => _service.FindSmartCollectionPath("", "重复"));
        Assert.Throws<InvalidOperationException>(() => _service.ResolveSmartCollectionPath("重复", "子级"));
        Assert.Equal(0, changes);
    }

    [Theory]
    [InlineData("/技术")]
    [InlineData("技术/")]
    [InlineData("技术//项目")]
    [InlineData("技术/ /项目")]
    [InlineData("技术/../项目")]
    [InlineData("技术/./项目")]
    [InlineData("C:/项目")]
    [InlineData("技术\\项目")]
    [InlineData("技术/项\n目")]
    public void NormalizeParent_InvalidSegments_RejectsBeforeCreatingCollections(string path)
    {
        Assert.Throws<ArgumentException>(() => _service.ResolveSmartCollectionPath(path, "协议"));
        Assert.Empty(_service.Catalog.LoadCollections());
    }

    [Fact]
    public void CategoryPath_DepthAndSegmentBounds_ApplyToFullHierarchy()
    {
        string parent = string.Join(" / ", Enumerable.Range(1, 15).Select(index => "分类" + index));
        Assert.Equal(16, FileSmartCategoryPath.GetSegments(FileSmartCategoryPath.Combine(parent, "末级")).Count);
        Assert.Throws<ArgumentException>(() => FileSmartCategoryPath.Combine(parent + "/多一级", "末级"));
        Assert.Throws<ArgumentException>(() => FileSmartCategoryPath.NormalizeLeaf(new string('字', 101)));
        Assert.Throws<ArgumentException>(() => FileSmartCategoryPath.NormalizeLeaf("父级/子级"));
        Assert.Equal("", FileSmartCategoryPath.NormalizeParent(" "));
        Assert.Equal("技术 / 项目", FileSmartCategoryPath.NormalizeParent(" 技术 / 项目 "));
    }

    [Fact]
    public void MoveCollectionNode_ReparentsCollectionAndCleansRedundantAncestorMemberships()
    {
        (FileCollection root, FileCollection child, _) = CreateFolderTree();
        FileCollection archive = _service.Catalog.CreateCollection("归档库");
        string filePath = Path.Combine(_directory, "sample.pdf");
        File.WriteAllText(filePath, "sample");
        ManagedFile imported = _service.Catalog.RegisterFile(filePath);
        byte[] originalHash = SHA256.HashData(File.ReadAllBytes(filePath));
        _service.Catalog.SetCollection(imported.Id, root.Id, true);
        _service.Catalog.SetCollection(imported.Id, child.Id, true);

        string newKey = _service.MoveCollectionNode("collection:" + child.Id, "collection:" + archive.Id);
        Assert.Equal("collection:" + child.Id, newKey);

        IReadOnlyList<FileCollectionTreeNode> roots = _service.LoadCollectionTree();
        FileCollectionTreeNode archiveNode = Assert.Single(roots, node => node.Collection?.Id == archive.Id);
        FileCollectionTreeNode movedChild = Assert.Single(archiveNode.Children);
        Assert.Equal(child.Id, movedChild.Collection!.Id);
        Assert.Equal("原始资料", movedChild.Name);

        ManagedFile reloaded = _service.Catalog.LoadFiles().Single(item => item.Id == imported.Id);
        Assert.Contains(reloaded.Collections, item => item.Id == child.Id);
        Assert.DoesNotContain(reloaded.Collections, item => item.Id == root.Id);
        AssertOriginalFileUnchanged(imported, originalHash);

        _service.MoveCollectionNode(movedChild.Key, null);
        Assert.Contains(_service.LoadCollectionTree(), node => node.Collection?.Id == child.Id);
        AssertOriginalFileUnchanged(imported, originalHash);
        Assert.Empty(_service.Catalog.LoadOperations());
    }

    [Fact]
    public void MoveCollectionNode_MergeIntoTarget_TransfersFilesAndRemovesSource()
    {
        FileCollection source = _service.Catalog.CreateCollection("待整理");
        FileCollection target = _service.Catalog.CreateCollection("正式资料");
        string filePath = Path.Combine(_directory, "merged.pdf");
        File.WriteAllText(filePath, "merged");
        ManagedFile imported = _service.Catalog.RegisterFile(filePath);
        byte[] originalHash = SHA256.HashData(File.ReadAllBytes(filePath));
        _service.Catalog.SetCollection(imported.Id, source.Id, true);

        string targetKey = _service.MoveCollectionNode("collection:" + source.Id, "collection:" + target.Id, mergeIntoTarget: true);
        Assert.Equal("collection:" + target.Id, targetKey);
        Assert.DoesNotContain(_service.Catalog.LoadCollections(), item => item.Id == source.Id);
        ManagedFile reloaded = _service.Catalog.LoadFiles().Single(item => item.Id == imported.Id);
        Assert.Equal([target.Id], reloaded.Collections.Select(item => item.Id).ToArray());
        AssertOriginalFileUnchanged(imported, originalHash);
        Assert.Empty(_service.Catalog.LoadOperations());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void MoveCollectionNode_MoreThanOnePage_PreservesEveryFileAndUpdatesAllMemberships(int mode)
    {
        const int fileCount = 2003;
        FileCollection oldParent = _service.Catalog.CreateCollection("原父集合");
        FileCollection source = _service.CreateChildCollection("collection:" + oldParent.Id, "图片");
        FileCollection child = _service.CreateChildCollection("collection:" + source.Id, "子集合");
        FileCollection target = _service.Catalog.CreateCollection("目标集合");
        SeedCollectionMembers(fileCount, oldParent.Id, source.Id, child.Id);
        string? targetKey = mode == 1 ? null : "collection:" + target.Id;

        string resultKey = _service.MoveCollectionNode("collection:" + source.Id, targetKey, mergeIntoTarget: mode == 2);

        Assert.Equal("collection:" + (mode == 2 ? target.Id : source.Id), resultKey);
        Assert.Equal(fileCount, _service.Catalog.CountFiles(new FileQuery { IncludeUnmanaged = true }));
        Assert.Equal(0, _service.Catalog.CountFiles(new FileQuery { CollectionId = oldParent.Id, IncludeUnmanaged = true }));
        string[] expectedCollectionIds = mode == 2 ? [target.Id] : [source.Id, child.Id];
        Assert.Equal(fileCount, _service.Catalog.CountFiles(new FileQuery { CollectionIds = expectedCollectionIds, IncludeUnmanaged = true }));
        Assert.Equal(fileCount - 1, _service.Catalog.CountFiles(new FileQuery { CollectionIds = expectedCollectionIds }));
        ManagedFile lastFile = _service.Catalog.FindFile("fixture-02002")!;
        Assert.False(lastFile.IsManaged);
        Assert.Equal(Path.Combine(_directory, "originals", "file-02002.txt"), lastFile.Path);
        Assert.Equal([mode == 2 ? target.Id : source.Id], lastFile.Collections.Select(collection => collection.Id).ToArray());
        Assert.Equal(mode != 2, _service.Catalog.LoadCollections().Any(collection => collection.Id == source.Id));
        Assert.Equal(mode != 2, _service.Catalog.LoadCollections().Any(collection => collection.Id == child.Id));
        Assert.False(Directory.Exists(Path.Combine(_directory, "originals")));
        Assert.Empty(_service.Catalog.LoadOperations());
    }

    [Fact]
    public void CreateChildCollection_AndRejectMoveIntoDescendant()
    {
        FileCollection parent = _service.Catalog.CreateCollection("产品文档");
        FileCollection child = _service.CreateChildCollection("collection:" + parent.Id, "中文手册");
        FileCollectionTreeNode parentNode = Assert.Single(_service.LoadCollectionTree());
        FileCollectionTreeNode childNode = Assert.Single(parentNode.Children);
        Assert.Equal(child.Id, childNode.Collection!.Id);
        Assert.Equal("中文手册", childNode.Name);
        Assert.DoesNotContain(_service.GetMovableCollectionTargets(parentNode.Key), node => node.Key == childNode.Key);
        Assert.Throws<InvalidOperationException>(() => _service.MoveCollectionNode(parentNode.Key, childNode.Key));
    }

    public void Dispose()
    {
        _service.Dispose();
        try { Directory.Delete(_directory, recursive: true); } catch (IOException) { }
    }

    private Dictionary<string, FileSmartCollectionRelation> ReadRelations() => _store.GetSetting(HierarchyKey, new Dictionary<string, FileSmartCollectionRelation>());

    private void AssertOriginalFileUnchanged(ManagedFile original, byte[] originalHash)
    {
        ManagedFile current = _service.Catalog.FindFile(original.Id)!;
        Assert.Equal(original.Path, current.Path);
        Assert.Equal(original.Name, current.Name);
        Assert.Equal(original.Size, current.Size);
        Assert.Equal(original.ModifiedUtc, current.ModifiedUtc);
        Assert.True(File.Exists(original.Path));
        Assert.Equal(originalHash, SHA256.HashData(File.ReadAllBytes(original.Path)));
    }

    private void SeedCollectionMembers(int count, string parentId, string sourceId, string childId)
    {
        // 大规模分页只需要索引样本；不创建或读取真实文件。
        using var connection = new SqliteConnection($"Data Source={_store.DatabasePath};Pooling=False;Foreign Keys=True");
        connection.Open();
        using SqliteTransaction transaction = connection.BeginTransaction();
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            WITH RECURSIVE numbers(n) AS (SELECT 0 UNION ALL SELECT n+1 FROM numbers WHERE n+1<@count)
            INSERT INTO ManagedFiles(Id,Path,PathKey,Name,Extension,Size,ModifiedUtc,AddedUtc,Inbox,IntakeKind,IsManaged,Missing)
            SELECT printf('fixture-%05d',n),@root||printf('file-%05d.txt',n),upper(@root)||printf('FILE-%05d.TXT',n),
            'same-name.txt','.txt',n,@now,@now,0,0,n<@count-1,1 FROM numbers;
            INSERT INTO FileCollectionMembers(FileId,CollectionId)
            SELECT Id,@parent FROM ManagedFiles;
            INSERT INTO FileCollectionMembers(FileId,CollectionId)
            SELECT Id,CASE WHEN Size%2=0 THEN @source ELSE @child END FROM ManagedFiles;
            """;
        command.Parameters.AddWithValue("@count", count);
        command.Parameters.AddWithValue("@root", Path.Combine(_directory, "originals") + Path.DirectorySeparatorChar);
        command.Parameters.AddWithValue("@now", DateTimeOffset.UtcNow.UtcTicks);
        command.Parameters.AddWithValue("@parent", parentId);
        command.Parameters.AddWithValue("@source", sourceId);
        command.Parameters.AddWithValue("@child", childId);
        command.ExecuteNonQuery();
        transaction.Commit();
    }

    private (FileCollection Root, FileCollection Child, string IntermediateDirectory) CreateFolderTree()
    {
        FileCollection root = _service.Catalog.CreateCollection("工作");
        FileCollection child = _service.Catalog.CreateCollection("工作 / 设备 / 原始资料");
        string rootDirectory = Path.Combine(_directory, "工作");
        string intermediateDirectory = Path.Combine(rootDirectory, "设备");
        _store.SetSetting(FolderMappingKey, new Dictionary<string, string>
        {
            [CanonicalPath(rootDirectory)] = root.Id,
            [CanonicalPath(Path.Combine(intermediateDirectory, "原始资料"))] = child.Id
        });
        return (root, child, intermediateDirectory);
    }

    private static string CanonicalPath(string directory) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory)).ToUpperInvariant();
}
