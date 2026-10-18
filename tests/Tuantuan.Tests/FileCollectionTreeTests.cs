using Tuantuan.Data;
using Tuantuan.Files;
using Xunit;

namespace Tuantuan.Tests;

/// <summary>目录树和跨集合查询只使用独立临时数据库，不读取或改动用户目录。</summary>
public sealed class FileCollectionTreeTests : IDisposable
{
    private const string FolderMappingKey = "files.folder-collections.v1";
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "TuantuanCollectionTreeTests", Guid.NewGuid().ToString("N"));
    private readonly DataStore _store;
    private readonly FileAssistantService _service;

    public FileCollectionTreeTests()
    {
        _store = new DataStore(Path.Combine(_directory, "state"));
        _store.Initialize();
        _service = new FileAssistantService(_store);
    }

    [Fact]
    public void LoadCollectionTree_MissingIntermediateDirectory_BridgesWithVirtualNodeWithoutWriting()
    {
        FileCollection root = _service.Catalog.CreateCollection("工作文档");
        FileCollection leaf = _service.Catalog.CreateCollection("工作文档 / 设备协议 / 印尼");
        string rootPath = Path.Combine(_directory, "工作文档");
        string intermediatePath = Path.Combine(rootPath, "设备协议");
        string leafPath = Path.Combine(intermediatePath, "印尼");
        StoreMappings((rootPath, root), (leafPath, leaf));
        int changedCount = 0;
        _store.Changed += () => changedCount++;

        FileCollectionTreeNode rootNode = Assert.Single(_service.LoadCollectionTree());

        Assert.Equal("collection:" + root.Id, rootNode.Key);
        Assert.Equal("工作文档", rootNode.Name);
        FileCollectionTreeNode intermediateNode = Assert.Single(rootNode.Children);
        Assert.Equal("设备协议", intermediateNode.Name);
        Assert.Equal("folder-group:" + CanonicalPath(intermediatePath), intermediateNode.Key);
        Assert.Null(intermediateNode.Collection);
        FileCollectionTreeNode leafNode = Assert.Single(intermediateNode.Children);
        Assert.Equal("印尼", leafNode.Name);
        Assert.Equal(leaf.Id, leafNode.Collection!.Id);
        Assert.Equal(CanonicalPath(leafPath), leafNode.FullName);
        Assert.Equal([root.Id, leaf.Id], rootNode.CollectionIds);
        Assert.Equal([leaf.Id], intermediateNode.CollectionIds);
        Assert.Equal(2, _service.Catalog.LoadCollections().Count);
        Assert.Equal(0, changedCount);
    }

    [Fact]
    public void LoadCollectionTree_SameFolderNamesFromDifferentPaths_RemainSeparateRoots()
    {
        FileCollection firstRoot = _service.Catalog.CreateCollection("Project");
        FileCollection secondRoot = _service.Catalog.CreateCollection("Project (2)");
        FileCollection firstChild = _service.Catalog.CreateCollection("Project / Docs");
        FileCollection secondChild = _service.Catalog.CreateCollection("Project (2) / Docs");
        string firstPath = Path.Combine(_directory, "first", "Project");
        string secondPath = Path.Combine(_directory, "second", "Project");
        StoreMappings((firstPath, firstRoot), (secondPath, secondRoot), (Path.Combine(firstPath, "Docs"), firstChild), (Path.Combine(secondPath, "Docs"), secondChild));

        IReadOnlyList<FileCollectionTreeNode> roots = _service.LoadCollectionTree();

        Assert.Equal(2, roots.Count);
        FileCollectionTreeNode firstNode = Assert.Single(roots, node => node.Collection!.Id == firstRoot.Id);
        FileCollectionTreeNode secondNode = Assert.Single(roots, node => node.Collection!.Id == secondRoot.Id);
        Assert.Equal("Docs", Assert.Single(firstNode.Children).Name);
        Assert.Equal(firstChild.Id, Assert.Single(firstNode.Children).Collection!.Id);
        Assert.Equal("Docs", Assert.Single(secondNode.Children).Name);
        Assert.Equal(secondChild.Id, Assert.Single(secondNode.Children).Collection!.Id);
        Assert.DoesNotContain(secondChild.Id, firstNode.CollectionIds);
    }

    [Fact]
    public void LoadCollectionTree_CustomNamesAndManualSlashCollections_PreservesNamesAndDirectoryPosition()
    {
        FileCollection root = _service.Catalog.CreateCollection("Project");
        FileCollection child = _service.Catalog.CreateCollection("Project / Contracts");
        FileCollection manual = _service.Catalog.CreateCollection("Project / Manual category");
        string rootPath = Path.Combine(_directory, "Project");
        StoreMappings((rootPath, root), (Path.Combine(rootPath, "Contracts"), child));
        _service.Catalog.RenameCollection(root.Id, "客户交付");
        _service.Catalog.RenameCollection(child.Id, "签字 / 待处理");

        IReadOnlyList<FileCollectionTreeNode> roots = _service.LoadCollectionTree();

        FileCollectionTreeNode mapped = Assert.Single(roots, node => node.Collection!.Id == root.Id);
        Assert.Equal("客户交付", mapped.Name);
        Assert.Equal("签字 / 待处理", Assert.Single(mapped.Children).Name);
        FileCollectionTreeNode manualNode = Assert.Single(roots, node => node.Collection!.Id == manual.Id);
        Assert.Equal("Project / Manual category", manualNode.Name);
        Assert.Empty(manualNode.Children);
    }

    [Fact]
    public void LoadCollectionTree_RenamedParent_StillShortensUnchangedGeneratedChildName()
    {
        FileCollection root = _service.Catalog.CreateCollection("Project");
        FileCollection child = _service.Catalog.CreateCollection("Project / Contracts");
        string rootPath = Path.Combine(_directory, "Project");
        StoreMappings((rootPath, root), (Path.Combine(rootPath, "Contracts"), child));
        _service.Catalog.RenameCollection(root.Id, "客户交付");

        FileCollectionTreeNode rootNode = Assert.Single(_service.LoadCollectionTree());

        Assert.Equal("客户交付", rootNode.Name);
        Assert.Equal("Contracts", Assert.Single(rootNode.Children).Name);
    }

    [Fact]
    public void LoadCollectionTree_DeletedMappingsAndCaseVariants_DoesNotReviveOrDuplicateCollections()
    {
        FileCollection removedRoot = _service.Catalog.CreateCollection("Project");
        FileCollection leaf = _service.Catalog.CreateCollection("Project / Leaf");
        string rootPath = Path.Combine(_directory, "Project");
        string leafPath = Path.Combine(rootPath, "Leaf");
        _store.SetSetting(FolderMappingKey, new Dictionary<string, string>
        {
            [CanonicalPath(rootPath)] = removedRoot.Id,
            [leafPath] = leaf.Id,
            [leafPath.ToUpperInvariant()] = leaf.Id,
            ["relative\\invalid"] = leaf.Id,
            [Path.Combine(_directory, "Gone")] = "missing-id"
        });
        _service.Catalog.DeleteCollection(removedRoot.Id);

        FileCollectionTreeNode root = Assert.Single(_service.LoadCollectionTree());

        Assert.Equal(leaf.Id, root.Collection!.Id);
        Assert.Equal("Leaf", root.Name);
        Assert.Empty(root.Children);
        Assert.Single(_service.Catalog.LoadCollections());
    }

    [Fact]
    public void LoadCollectionTree_PathPrefixSiblingsAndUncRoots_AreNotFalseAncestors()
    {
        FileCollection first = _service.Catalog.CreateCollection("Work");
        FileCollection sibling = _service.Catalog.CreateCollection("Workshop");
        FileCollection uncRoot = _service.Catalog.CreateCollection("共享资料");
        FileCollection uncLeaf = _service.Catalog.CreateCollection("共享资料 / 合同 / 交付");
        StoreMappings((Path.Combine(_directory, "Work"), first), (Path.Combine(_directory, "Workshop"), sibling),
            (@"\\fileserver\archive\共享资料", uncRoot), (@"\\fileserver\archive\共享资料\合同\交付", uncLeaf));

        IReadOnlyList<FileCollectionTreeNode> roots = _service.LoadCollectionTree();

        Assert.Equal(3, roots.Count);
        Assert.Empty(Assert.Single(roots, node => node.Collection!.Id == first.Id).Children);
        Assert.Empty(Assert.Single(roots, node => node.Collection!.Id == sibling.Id).Children);
        FileCollectionTreeNode share = Assert.Single(roots, node => node.Collection!.Id == uncRoot.Id);
        Assert.Equal("合同", Assert.Single(share.Children).Name);
        Assert.Equal(uncLeaf.Id, Assert.Single(Assert.Single(share.Children).Children).Collection!.Id);
    }

    [Fact]
    public async Task LoadCollectionTree_LongGeneratedName_UsesDirectoryLeafAndStableKeysAfterRestart()
    {
        string parentName = new('工', 70);
        string childName = new('协', 40);
        string leafPath = Path.Combine(_directory, parentName, childName);
        Directory.CreateDirectory(leafPath);
        File.WriteAllText(Path.Combine(leafPath, "one.txt"), "one");
        await _service.IntakeAsync([Path.Combine(_directory, parentName)]);

        FileCollectionTreeNode before = Assert.Single(_service.LoadCollectionTree());
        var restartedStore = new DataStore(Path.Combine(_directory, "state"));
        restartedStore.Initialize();
        using var restarted = new FileAssistantService(restartedStore);
        FileCollectionTreeNode after = Assert.Single(restarted.LoadCollectionTree());

        Assert.Equal(parentName, before.Name);
        Assert.Equal(childName, Assert.Single(before.Children).Name);
        Assert.Equal(before.Key, after.Key);
        Assert.Equal(Assert.Single(before.Children).Key, Assert.Single(after.Children).Key);
        Assert.Equal(before.CollectionIds, after.CollectionIds);
    }

    [Fact]
    public void LoadCollectionTree_EnglishVirtualSegment_UsesOriginalGeneratedCasing()
    {
        FileCollection root = _service.Catalog.CreateCollection("Project");
        FileCollection leaf = _service.Catalog.CreateCollection("Project / Customer Contracts / Signed");
        string rootPath = Path.Combine(_directory, "Project");
        StoreMappings((rootPath, root), (Path.Combine(rootPath, "Customer Contracts", "Signed"), leaf));

        FileCollectionTreeNode intermediate = Assert.Single(Assert.Single(_service.LoadCollectionTree()).Children);

        Assert.Equal("Customer Contracts", intermediate.Name);
        Assert.Equal("Signed", Assert.Single(intermediate.Children).Name);
    }

    [Fact]
    public void LoadCollectionTree_DirectoryWithNumericSuffix_KeepsOnlyItsOwnName()
    {
        FileCollection root = _service.Catalog.CreateCollection("Project");
        FileCollection leaf = _service.Catalog.CreateCollection("Project / Customer (2)");
        string rootPath = Path.Combine(_directory, "Project");
        StoreMappings((rootPath, root), (Path.Combine(rootPath, "Customer (2)"), leaf));

        FileCollectionTreeNode child = Assert.Single(Assert.Single(_service.LoadCollectionTree()).Children);

        Assert.Equal("Customer (2)", child.Name);
    }

    [Fact]
    public void LoadFiles_MultipleCollections_UnionsMembershipWithoutDuplicateRowsAndKeepsOtherFilters()
    {
        FileCollection first = _service.Catalog.CreateCollection("First");
        FileCollection second = _service.Catalog.CreateCollection("Second");
        FileCollection unrelated = _service.Catalog.CreateCollection("Other");
        ManagedFile both = RegisterFile("both.txt");
        ManagedFile secondOnly = RegisterFile("second.txt");
        ManagedFile other = RegisterFile("other.txt");
        ManagedFile removed = RegisterFile("removed.txt");
        _service.Catalog.SetCollection(both.Id, first.Id, true);
        _service.Catalog.SetCollection(both.Id, second.Id, true);
        _service.Catalog.SetCollection(secondOnly.Id, second.Id, true);
        _service.Catalog.SetCollection(other.Id, unrelated.Id, true);
        _service.Catalog.SetCollection(removed.Id, first.Id, true);
        _service.Catalog.SetStarred(secondOnly.Id, true);
        _service.Catalog.ForgetFile(removed.Id);
        var query = new FileQuery { CollectionIds = [first.Id, second.Id, first.Id], SortBy = "name", Descending = false };

        IReadOnlyList<ManagedFile> files = _service.Catalog.LoadFiles(query);

        Assert.Equal([both.Id, secondOnly.Id], files.Select(file => file.Id));
        Assert.Equal(2, _service.Catalog.CountFiles(query));
        Assert.Equal(secondOnly.Id, Assert.Single(_service.Catalog.LoadFiles(query with { Starred = true })).Id);
        Assert.Equal(both.Id, Assert.Single(_service.Catalog.LoadFiles(query with { CollectionId = first.Id })).Id);
        Assert.Equal(secondOnly.Id, Assert.Single(_service.Catalog.LoadFiles(query with { Offset = 1, Limit = 1 })).Id);
        Assert.Empty(_service.Catalog.LoadFiles(query with { CollectionIds = ["' OR 1=1; --"] }));
        Assert.Equal(3, _service.Catalog.CountFiles(query with { IncludeUnmanaged = true }));
        Assert.Equal(3, _service.Catalog.CountFiles(query with { CollectionIds = [] }));
    }

    public void Dispose()
    {
        _service.Dispose();
        try { Directory.Delete(_directory, recursive: true); } catch (IOException) { }
    }

    private static string CanonicalPath(string directory) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory)).ToUpperInvariant();

    private void StoreMappings(params (string Path, FileCollection Collection)[] mappings) =>
        _store.SetSetting(FolderMappingKey, mappings.ToDictionary(mapping => CanonicalPath(mapping.Path), mapping => mapping.Collection.Id));

    private ManagedFile RegisterFile(string name)
    {
        string path = Path.Combine(_directory, name);
        File.WriteAllText(path, name);
        return _service.Catalog.RegisterFile(path);
    }
}
