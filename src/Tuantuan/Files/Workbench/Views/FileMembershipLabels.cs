namespace Tuantuan.Files.Views;

internal sealed record FileCollectionMembershipEntry(
    FileCollection Collection,
    string DisplayName,
    string FullPath,
    IReadOnlyList<string> BranchCollectionIds);

/// <summary>按真实集合层级显示直接分类，不改动文件的集合关系或原始路径。</summary>
internal static class FileMembershipLabels
{
    /// <summary>省略同一分支的重复祖先；集合显示单层名称，提示保留完整分类路径。</summary>
    internal static IReadOnlyList<FileMembershipLabel> CreateLabels(ManagedFile file, IReadOnlyList<FileCollectionTreeNode> collectionTree)
    {
        IReadOnlyList<FileCollectionMembershipEntry> entries = CreateCollectionEntries(file, collectionTree);
        var labelList = new List<FileMembershipLabel>();
        foreach (FileCollectionMembershipEntry entry in entries)
            labelList.Add(new FileMembershipLabel(entry.DisplayName, FileUi.Brush("#F3ECE0"), FileUi.Brush("#5C4940"), entry.FullPath));
        if (labelList.Count == 0) labelList.Add(new FileMembershipLabel("未归类", FileUi.Sidebar, FileUi.Muted));
        labelList.AddRange(file.Tags.Take(2).Select(tag => new FileMembershipLabel("#" + tag.Name, FileUi.PaleCaramel, FileUi.Caramel)));
        return labelList;
    }

    /// <summary>返回文件当前所属的有效收纳集合（自动合并同分支冗余父级集合 ID），供详情栏展示与移入其他集合使用。</summary>
    internal static IReadOnlyList<FileCollectionMembershipEntry> CreateCollectionEntries(
        ManagedFile file,
        IReadOnlyList<FileCollectionTreeNode> collectionTree)
    {
        var membershipIdSet = new HashSet<string>(file.Collections.Select(collection => collection.Id), StringComparer.Ordinal);
        var displayDictionaryById = new Dictionary<string, (string Name, string FullName, bool IsAncestor, IReadOnlyList<string> BranchIds)>(StringComparer.Ordinal);
        CollectMemberships(collectionTree, "", [], membershipIdSet, displayDictionaryById);

        var entryList = new List<FileCollectionMembershipEntry>();
        foreach (FileCollection collection in file.Collections.DistinctBy(collection => collection.Id))
        {
            if (displayDictionaryById.TryGetValue(collection.Id, out var display))
            {
                if (!display.IsAncestor)
                    entryList.Add(new FileCollectionMembershipEntry(collection, display.Name, display.FullName, display.BranchIds));
            }
            else
            {
                // 手工集合名称可以包含斜杠；没有身份层级时不能把名称拆成路径。
                entryList.Add(new FileCollectionMembershipEntry(collection, collection.Name, collection.Name, [collection.Id]));
            }
        }
        return entryList;
    }

    private static bool CollectMemberships(
        IReadOnlyList<FileCollectionTreeNode> nodes,
        string parentPath,
        IReadOnlyList<string> ancestorMemberIds,
        IReadOnlySet<string> membershipIds,
        IDictionary<string, (string Name, string FullName, bool IsAncestor, IReadOnlyList<string> BranchIds)> displayDictionaryById)
    {
        bool hasMembership = false;
        foreach (FileCollectionTreeNode node in nodes)
        {
            string fullName = parentPath.Length == 0 ? node.Name : parentPath + " / " + node.Name;
            bool isMember = node.Collection is not null && membershipIds.Contains(node.Collection.Id);
            IReadOnlyList<string> currentBranchIds = isMember
                ? [.. ancestorMemberIds, node.Collection!.Id]
                : ancestorMemberIds;
            bool hasDescendantMembership = CollectMemberships(node.Children, fullName, currentBranchIds, membershipIds, displayDictionaryById);
            if (isMember)
                displayDictionaryById[node.Collection!.Id] = (node.Name, fullName, hasDescendantMembership, currentBranchIds);
            hasMembership |= isMember || hasDescendantMembership;
        }
        return hasMembership;
    }
}
