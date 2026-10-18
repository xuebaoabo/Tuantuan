using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Tuantuan.Files;

/// <summary>智能分类使用的逻辑路径；斜杠只表示层级，不能作为单层名称的一部分。</summary>
internal static class FileSmartCategoryPath
{
    internal const int MaximumDepth = 16;
    private const int MaximumSegmentLength = 100;

    /// <summary>规范父级路径；空值表示顶级，父级最多十五层，为最终分类留出一层。</summary>
    public static string NormalizeParent(string path)
    {
        IReadOnlyList<string> segments = GetSegments(path);
        if (segments.Count >= MaximumDepth) throw new ArgumentException("父级分类最多支持 15 层。", nameof(path));
        return string.Join(" / ", segments);
    }

    /// <summary>规范逻辑分类名称；磁盘模式另外逐级校验文件夹名称，软件内分类保留普通标点。</summary>
    public static string NormalizeLeaf(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        string normalizedName = name.Trim();
        bool isDriveName = normalizedName.Length == 2 && char.IsAsciiLetter(normalizedName[0]) && normalizedName[1] == ':';
        if (normalizedName.Length == 0 || normalizedName.Length > MaximumSegmentLength || normalizedName is "." or ".." || isDriveName ||
            normalizedName.Any(character => char.IsControl(character) || character is '/' or '\\'))
            throw new ArgumentException("每级分类需为 1–100 字，不能包含斜杠、反斜杠、控制字符、驱动器名称或 .、..。", nameof(name));
        return normalizedName;
    }

    /// <summary>校验并合成规范完整分类路径。</summary>
    public static string Combine(string parentPath, string leafName)
    {
        string parent = NormalizeParent(parentPath);
        string leaf = NormalizeLeaf(leafName);
        return parent.Length == 0 ? leaf : parent + " / " + leaf;
    }

    /// <summary>只读拆分并验证完整路径，空路径返回空集合；不会读取或修改磁盘目录。</summary>
    public static IReadOnlyList<string> GetSegments(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (string.IsNullOrWhiteSpace(path)) return [];
        string[] segmentArray = path.Split('/');
        if (segmentArray.Length > MaximumDepth) throw new ArgumentException("分类最多支持 16 层。", nameof(path));
        return segmentArray.Select(NormalizeLeaf).ToArray();
    }
}

/// <summary>集合层级按身份保存；原始存储名称用于识别后续重命名，不拆解手工集合的名称。</summary>
internal sealed record FileSmartCollectionRelation
{
    public string ParentKey { get; init; } = "";
    public string Name { get; init; } = "";
    public string StoredName { get; init; } = "";
    public string FolderAnchorKey { get; init; } = "";
}

internal sealed partial class FileAssistantService
{
    private const string SmartCollectionHierarchySetting = "files.smart-collection-hierarchy.v1";
    private readonly object _smartCollectionHierarchyLock = new();

    /// <summary>只读查找侧栏中已存在的完整分类路径；未建立真实集合时返回空，同名歧义报错。</summary>
    public FileCollection? FindSmartCollectionPath(string parentPath, string leafName)
    {
        IReadOnlyList<string> segments = FileSmartCategoryPath.GetSegments(FileSmartCategoryPath.Combine(parentPath, leafName));
        IReadOnlyList<FileCollectionTreeNode> nodes = LoadCollectionTree();
        FileCollectionTreeNode? match = null;
        foreach (string segment in segments)
        {
            FileCollectionTreeNode[] matchArray = nodes.Where(node => string.Equals(node.Name, segment, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (matchArray.Length > 1) throw new InvalidOperationException("当前路径存在同名分类，请先重命名以区分父级分类。");
            match = matchArray.SingleOrDefault();
            if (match is null) return null;
            nodes = match.Children;
        }
        return match?.Collection;
    }

    /// <summary>确认执行时按侧栏路径创建或复用分类；父子身份持久化，现有同名手工集合不会被改挂。</summary>
    public FileCollection ResolveSmartCollectionPath(string parentPath, string leafName)
    {
        string fullPath = FileSmartCategoryPath.Combine(parentPath, leafName);
        IReadOnlyList<string> segments = FileSmartCategoryPath.GetSegments(fullPath);
        lock (_smartCollectionHierarchyLock)
        {
            // Read strictly before creating anything: an unreadable setting must never be replaced with an empty hierarchy.
            _ = LoadSmartCollectionRelations();
            string parentKey = "";
            FileCollection? collection = null;
            for (int index = 0; index < segments.Count; index++)
            {
                IReadOnlyList<FileCollectionTreeNode> roots = LoadCollectionTree();
                IReadOnlyList<FileCollectionTreeNode> siblings = parentKey.Length == 0 ? roots : FindSmartTreeNode(roots, parentKey)?.Children
                    ?? throw new InvalidOperationException("父级分类已发生变化，请重新预览。");
                FileCollectionTreeNode[] matchArray = siblings.Where(node => string.Equals(node.Name, segments[index], StringComparison.OrdinalIgnoreCase)).ToArray();
                if (matchArray.Length > 1) throw new InvalidOperationException("当前路径存在同名分类，请先重命名以区分父级分类。");
                FileCollectionTreeNode? match = matchArray.SingleOrDefault();
                if (match is not null)
                {
                    string matchedParentKey = parentKey;
                    parentKey = match.Key;
                    collection = match.Collection;
                    if (collection is not null || index != segments.Count - 1) continue;
                    // A virtual folder is already visible: give that exact node a real collection identity.
                    collection = CreateSmartCollection(segments[index], fullPath + "|" + match.Key);
                    Dictionary<string, FileSmartCollectionRelation> promotedRelations = LoadSmartCollectionRelations();
                    promotedRelations[collection.Id] = new FileSmartCollectionRelation
                    {
                        ParentKey = matchedParentKey, Name = segments[index], StoredName = collection.Name, FolderAnchorKey = match.Key
                    };
                    Store.SetSetting(SmartCollectionHierarchySetting, promotedRelations);
                    Dictionary<string, string> folderMapping = Store.GetSetting(FolderCollectionMappingSetting, new Dictionary<string, string>());
                    folderMapping[NormalizeFolderMappingPath(match.FullName)] = collection.Id;
                    Store.SetSetting(FolderCollectionMappingSetting, folderMapping);
                    continue;
                }

                string storedPath = string.Join(" / ", segments.Take(index + 1));
                collection = CreateSmartCollection(storedPath, parentKey + "|" + segments[index]);
                Dictionary<string, FileSmartCollectionRelation> relations = LoadSmartCollectionRelations();
                relations[collection.Id] = new FileSmartCollectionRelation { ParentKey = parentKey, Name = segments[index], StoredName = collection.Name };
                Store.SetSetting(SmartCollectionHierarchySetting, relations);
                parentKey = "collection:" + collection.Id;
            }
            return collection ?? throw new InvalidOperationException("未能确定分类集合。");
        }
    }

    private FileCollection CreateSmartCollection(string displayName, string identity)
    {
        HashSet<string> occupiedNameSet = new(Catalog.LoadCollections().Select(collection => collection.Name), StringComparer.OrdinalIgnoreCase);
        for (int number = 1; number < 100000; number++)
        {
            string suffix = number == 1 ? "" : $" ({number})";
            string name = displayName;
            int available = 100 - suffix.Length;
            if (name.Length > available)
            {
                string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)))[..8];
                string ending = "… [" + hash + "]";
                int prefixLength = available - ending.Length;
                if (prefixLength > 0 && char.IsHighSurrogate(name[prefixLength - 1])) prefixLength--;
                name = name[..prefixLength].TrimEnd() + ending;
            }
            name += suffix;
            if (occupiedNameSet.Contains(name)) continue;
            try { return Catalog.CreateCollection(name); }
            catch (ArgumentException) when (Catalog.LoadCollections().Any(collection => string.Equals(collection.Name, name, StringComparison.OrdinalIgnoreCase)))
            {
                occupiedNameSet.Add(name);
            }
        }
        throw new InvalidOperationException("无法为分类生成未占用的集合名称。");
    }

    private Dictionary<string, FileSmartCollectionRelation> LoadSmartCollectionRelations() =>
        Store.GetSetting(SmartCollectionHierarchySetting, new Dictionary<string, FileSmartCollectionRelation>());

    /// <summary>在指定父节点下创建子集合；父节点为空时创建顶层集合。</summary>
    public FileCollection CreateChildCollection(string? parentNodeKey, string childName)
    {
        string normalizedParentKey = string.IsNullOrWhiteSpace(parentNodeKey) ? "" : parentNodeKey.Trim();
        if (normalizedParentKey.Length == 0) return Catalog.CreateCollection(childName);
        string leaf = FileSmartCategoryPath.NormalizeLeaf(childName);
        lock (_smartCollectionHierarchyLock)
        {
            Dictionary<string, FileSmartCollectionRelation> relations = LoadSmartCollectionRelations();
            IReadOnlyList<FileCollectionTreeNode> roots = LoadCollectionTree();
            FileCollectionTreeNode parentNode = FindSmartTreeNode(roots, normalizedParentKey)
                ?? throw new InvalidOperationException("父级收纳集合不存在。");
            IReadOnlyList<FileCollectionTreeNode> ancestors = FindAncestorChain(roots, parentNode.Key);
            if (ancestors.Count + 2 > FileSmartCategoryPath.MaximumDepth)
                throw new InvalidOperationException($"分类最多支持 {FileSmartCategoryPath.MaximumDepth} 层。");
            if (parentNode.Children.Any(child => string.Equals(child.Name, leaf, StringComparison.OrdinalIgnoreCase)))
                throw new ArgumentException($"“{parentNode.Name}”下已存在同名子集合“{leaf}”。", nameof(childName));
            string storedPath = string.Join(" / ", ancestors.Select(node => node.Name).Append(parentNode.Name).Append(leaf));
            FileCollection collection = CreateSmartCollection(storedPath, parentNode.Key + "|" + leaf);
            relations[collection.Id] = new FileSmartCollectionRelation
            {
                ParentKey = parentNode.Key,
                Name = leaf,
                StoredName = collection.Name
            };
            Store.SetSetting(SmartCollectionHierarchySetting, relations);
            return collection;
        }
    }

    /// <summary>返回可作为指定集合移入目标的候选集合节点（排除自身及所有下级子集合）。</summary>
    public IReadOnlyList<FileCollectionTreeNode> GetMovableCollectionTargets(string sourceNodeKey)
    {
        IReadOnlyList<FileCollectionTreeNode> roots = LoadCollectionTree();
        var list = new List<FileCollectionTreeNode>();
        CollectTargets(roots);
        return list;

        void CollectTargets(IEnumerable<FileCollectionTreeNode> nodes)
        {
            foreach (FileCollectionTreeNode node in nodes)
            {
                if (node.Key == sourceNodeKey) continue;
                list.Add(node);
                CollectTargets(node.Children);
            }
        }
    }

    /// <summary>仅调整软件内的集合层级或成员归属；移入、提升和合并均不改变原文件路径及内容。</summary>
    public string MoveCollectionNode(string sourceNodeKey, string? targetParentKey, bool mergeIntoTarget = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceNodeKey);
        string normalizedTargetKey = string.IsNullOrWhiteSpace(targetParentKey) ? "" : targetParentKey.Trim();
        if (mergeIntoTarget && normalizedTargetKey.Length == 0)
            throw new ArgumentException("将文件并入其他集合时，必须指定目标集合。", nameof(targetParentKey));

        lock (_smartCollectionHierarchyLock)
        {
            Dictionary<string, FileSmartCollectionRelation> relations = LoadSmartCollectionRelations();
            Dictionary<string, string> folderMapping = new(
                Store.GetSetting(FolderCollectionMappingSetting, new Dictionary<string, string>()),
                StringComparer.OrdinalIgnoreCase);
            IReadOnlyList<FileCollectionTreeNode> roots = LoadCollectionTree();
            FileCollectionTreeNode sourceNode = FindSmartTreeNode(roots, sourceNodeKey)
                ?? throw new InvalidOperationException("要移动的收纳集合不存在。");
            IReadOnlyList<FileCollectionTreeNode> sourceAncestors = FindAncestorChain(roots, sourceNode.Key);
            string currentParentKey = sourceAncestors.Count > 0 ? sourceAncestors[^1].Key : "";

            FileCollectionTreeNode? targetNode = null;
            IReadOnlyList<FileCollectionTreeNode> targetAncestors = [];
            if (normalizedTargetKey.Length > 0)
            {
                targetNode = FindSmartTreeNode(roots, normalizedTargetKey)
                    ?? throw new InvalidOperationException("目标收纳集合不存在。");
                if (targetNode.Key == sourceNode.Key || FindSmartTreeNode(sourceNode.Children, targetNode.Key) is not null)
                    throw new InvalidOperationException("不能将收纳集合移入自身或其下级子集合中。");
                targetAncestors = FindAncestorChain(roots, targetNode.Key);
            }

            if (!mergeIntoTarget)
            {
                if (normalizedTargetKey == currentParentKey) return sourceNode.Key;
                IReadOnlyList<FileCollectionTreeNode> targetSiblings = targetNode is null ? roots : targetNode.Children;
                if (targetSiblings.Any(sibling => sibling.Key != sourceNode.Key && string.Equals(sibling.Name, sourceNode.Name, StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidOperationException($"目标位置下已存在同名集合“{sourceNode.Name}”，请先重命名或选择“将集合内文件并入目标集合”。");
                int targetDepth = targetNode is null ? 0 : targetAncestors.Count + 1;
                if (targetDepth + GetSubtreeHeight(sourceNode) > FileSmartCategoryPath.MaximumDepth)
                    throw new InvalidOperationException($"集合层级最多支持 {FileSmartCategoryPath.MaximumDepth} 层。");
            }

            HashSet<string> retainedAncestorKeys = targetNode is null
                ? []
                : targetAncestors.Select(node => node.Key).Append(targetNode.Key).ToHashSet(StringComparer.Ordinal);
            var sourceFileList = new List<ManagedFile>();
            if (sourceNode.CollectionIds.Count > 0)
            {
                // 先读完所有分页再修改成员，避免合并或清理归属时使后续分页漏项。
                const int pageSize = 2000;
                while (true)
                {
                    IReadOnlyList<ManagedFile> page = Catalog.LoadFiles(new FileQuery
                    {
                        CollectionIds = sourceNode.CollectionIds, IncludeUnmanaged = true,
                        SortBy = "name", Descending = false, Limit = pageSize, Offset = sourceFileList.Count
                    });
                    sourceFileList.AddRange(page);
                    if (page.Count < pageSize) break;
                }
            }

            foreach (FileCollectionTreeNode oldAncestor in sourceAncestors)
            {
                if (oldAncestor.Collection is null || retainedAncestorKeys.Contains(oldAncestor.Key)) continue;
                HashSet<string> remainingDescendantIds = oldAncestor.CollectionIds
                    .Where(id => id != oldAncestor.Collection.Id && !sourceNode.CollectionIds.Contains(id))
                    .ToHashSet(StringComparer.Ordinal);
                foreach (ManagedFile file in sourceFileList)
                {
                    if (file.Collections.Any(collection => collection.Id == oldAncestor.Collection.Id)
                        && !file.Collections.Any(collection => remainingDescendantIds.Contains(collection.Id)))
                    {
                        Catalog.SetCollection(file.Id, oldAncestor.Collection.Id, false);
                    }
                }
            }

            if (mergeIntoTarget)
            {
                FileCollection targetCollection = EnsureNodeCollection(targetNode!, targetAncestors, relations, folderMapping);
                foreach (ManagedFile file in sourceFileList)
                    Catalog.SetCollection(file.Id, targetCollection.Id, true);
                DeleteSubtreeCollections(sourceNode, relations, folderMapping);
                Store.SetSetting(FolderCollectionMappingSetting, folderMapping);
                Store.SetSetting(SmartCollectionHierarchySetting, relations);
                return "collection:" + targetCollection.Id;
            }

            string newParentKey = targetNode?.Key ?? "";
            FileCollection movedRoot = ConvertSubtreeToSmartHierarchy(sourceNode, newParentKey, relations, folderMapping);
            Store.SetSetting(FolderCollectionMappingSetting, folderMapping);
            Store.SetSetting(SmartCollectionHierarchySetting, relations);
            return "collection:" + movedRoot.Id;
        }
    }

    private FileCollection EnsureNodeCollection(
        FileCollectionTreeNode node,
        IReadOnlyList<FileCollectionTreeNode> ancestors,
        Dictionary<string, FileSmartCollectionRelation> relations,
        Dictionary<string, string> folderMapping)
    {
        if (node.Collection is not null) return node.Collection;
        string parentKey = ancestors.Count > 0 ? ancestors[^1].Key : "";
        string fullPath = string.Join(" / ", ancestors.Select(item => item.Name).Append(node.Name));
        FileCollection collection = CreateSmartCollection(node.Name, fullPath + "|" + node.Key);
        relations[collection.Id] = new FileSmartCollectionRelation
        {
            ParentKey = parentKey,
            Name = node.Name,
            StoredName = collection.Name,
            FolderAnchorKey = node.Key
        };
        folderMapping[NormalizeFolderMappingPath(node.FullName)] = collection.Id;
        return collection;
    }

    private FileCollection ConvertSubtreeToSmartHierarchy(
        FileCollectionTreeNode node,
        string parentKey,
        Dictionary<string, FileSmartCollectionRelation> relations,
        Dictionary<string, string> folderMapping)
    {
        FileCollection collection = node.Collection ?? CreateSmartCollection(node.Name, parentKey + "|" + node.Name + "|" + node.Key);
        string[] removeKeys = folderMapping
            .Where(pair => pair.Value == collection.Id || (node.Key.StartsWith("folder-group:", StringComparison.Ordinal) && string.Equals(pair.Key, NormalizeFolderMappingPath(node.FullName), StringComparison.OrdinalIgnoreCase)))
            .Select(pair => pair.Key)
            .ToArray();
        foreach (string key in removeKeys) folderMapping.Remove(key);
        relations[collection.Id] = new FileSmartCollectionRelation
        {
            ParentKey = parentKey,
            Name = node.Name,
            StoredName = collection.Name
        };
        string currentKey = "collection:" + collection.Id;
        foreach (FileCollectionTreeNode child in node.Children)
            ConvertSubtreeToSmartHierarchy(child, currentKey, relations, folderMapping);
        return collection;
    }

    private void DeleteSubtreeCollections(
        FileCollectionTreeNode node,
        Dictionary<string, FileSmartCollectionRelation> relations,
        Dictionary<string, string> folderMapping)
    {
        foreach (FileCollectionTreeNode child in node.Children)
            DeleteSubtreeCollections(child, relations, folderMapping);
        if (node.Collection is null) return;
        string[] removeKeys = folderMapping.Where(pair => pair.Value == node.Collection.Id).Select(pair => pair.Key).ToArray();
        foreach (string key in removeKeys) folderMapping.Remove(key);
        relations.Remove(node.Collection.Id);
        Catalog.DeleteCollection(node.Collection.Id);
    }

    private static IReadOnlyList<FileCollectionTreeNode> FindAncestorChain(IEnumerable<FileCollectionTreeNode> roots, string targetKey)
    {
        var chain = new List<FileCollectionTreeNode>();
        FindPath(roots);
        return chain;

        bool FindPath(IEnumerable<FileCollectionTreeNode> nodes)
        {
            foreach (FileCollectionTreeNode node in nodes)
            {
                if (node.Key == targetKey) return true;
                chain.Add(node);
                if (FindPath(node.Children)) return true;
                chain.RemoveAt(chain.Count - 1);
            }
            return false;
        }
    }

    private static int GetSubtreeHeight(FileCollectionTreeNode node) =>
        node.Children.Count == 0 ? 1 : 1 + node.Children.Max(GetSubtreeHeight);

    private static FileCollectionTreeNode? FindSmartTreeNode(IEnumerable<FileCollectionTreeNode> nodes, string key)
    {
        foreach (FileCollectionTreeNode node in nodes)
        {
            if (node.Key == key) return node;
            FileCollectionTreeNode? descendant = FindSmartTreeNode(node.Children, key);
            if (descendant is not null) return descendant;
        }
        return null;
    }

    /// <summary>将有效身份关系合入目录树；失效父级提升为根，循环或损坏关系不使集合消失。</summary>
    private IReadOnlyList<FileCollectionTreeNode> MergeSmartCollectionHierarchy(IReadOnlyList<FileCollectionTreeNode> roots, IReadOnlySet<string> folderCollectionIds)
    {
        Dictionary<string, FileSmartCollectionRelation> relations;
        try { relations = LoadSmartCollectionRelations(); }
        catch (JsonException exception)
        {
            Trace.TraceWarning("智能集合层级配置读取失败；临时以平铺方式显示，原设置保留。{0}", exception.Message);
            return roots;
        }
        if (relations.Count == 0) return roots;
        var nodeDictionary = new Dictionary<string, SmartCollectionTreeBuilder>(StringComparer.Ordinal);
        AddNodes(roots, "");
        foreach ((string collectionId, FileSmartCollectionRelation? relation) in relations)
        {
            if (relation is null || !nodeDictionary.TryGetValue("collection:" + collectionId, out SmartCollectionTreeBuilder? builder)) continue;
            FileCollection collection = builder.Node.Collection!;
            bool isFolder = folderCollectionIds.Contains(collection.Id);
            // Imported directory relationships take precedence over stale or damaged smart metadata.
            if (isFolder && relation.FolderAnchorKey != "folder-group:" + builder.Node.FullName) continue;
            string name = collection.Name == relation.StoredName ? relation.Name : collection.Name;
            if (string.IsNullOrWhiteSpace(name) || name.Any(char.IsControl)) continue;
            builder.Name = name;
            if (isFolder) continue;
            builder.IsSmart = true;
            string parentKey = relation.ParentKey ?? "";
            if (parentKey.StartsWith("folder-group:", StringComparison.Ordinal) && !nodeDictionary.ContainsKey(parentKey))
            {
                string directory = parentKey["folder-group:".Length..];
                parentKey = nodeDictionary.Values.FirstOrDefault(node => string.Equals(node.Node.FullName, directory, StringComparison.OrdinalIgnoreCase))?.Node.Key ?? "";
            }
            builder.ParentKey = nodeDictionary.ContainsKey(parentKey) ? parentKey : "";
        }
        foreach (SmartCollectionTreeBuilder builder in nodeDictionary.Values.Where(node => node.IsSmart))
        {
            var ancestorKeySet = new HashSet<string>(StringComparer.Ordinal) { builder.Node.Key };
            string parentKey = builder.ParentKey;
            while (parentKey.Length > 0 && nodeDictionary.TryGetValue(parentKey, out SmartCollectionTreeBuilder? parent))
            {
                if (!ancestorKeySet.Add(parentKey) || ancestorKeySet.Count > 64)
                {
                    builder.ParentKey = "";
                    break;
                }
                parentKey = parent.ParentKey;
            }
        }
        foreach (SmartCollectionTreeBuilder builder in nodeDictionary.Values)
            if (builder.ParentKey.Length > 0) nodeDictionary[builder.ParentKey].Children.Add(builder);
        return nodeDictionary.Values.Where(node => node.ParentKey.Length == 0)
            .OrderBy(node => node.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(node => node.Node.Key, StringComparer.Ordinal)
            .Select(node => BuildSmartCollectionTreeNode(node, "")).ToArray();

        void AddNodes(IEnumerable<FileCollectionTreeNode> nodes, string parentKey)
        {
            foreach (FileCollectionTreeNode node in nodes)
            {
                nodeDictionary.Add(node.Key, new SmartCollectionTreeBuilder(node, parentKey));
                AddNodes(node.Children, node.Key);
            }
        }
    }

    private static FileCollectionTreeNode BuildSmartCollectionTreeNode(SmartCollectionTreeBuilder builder, string parentPath)
    {
        string displayPath = parentPath.Length == 0 ? builder.Name : parentPath + " / " + builder.Name;
        FileCollectionTreeNode[] children = builder.Children.OrderBy(child => child.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(child => child.Node.Key, StringComparer.Ordinal).Select(child => BuildSmartCollectionTreeNode(child, displayPath)).ToArray();
        IEnumerable<string> ownIds = builder.Node.Collection is null ? [] : [builder.Node.Collection.Id];
        return builder.Node with
        {
            Name = builder.Name,
            FullName = builder.IsSmart ? displayPath : builder.Node.FullName,
            Children = children,
            CollectionIds = ownIds.Concat(children.SelectMany(child => child.CollectionIds)).Distinct(StringComparer.Ordinal).ToArray()
        };
    }

    private sealed class SmartCollectionTreeBuilder(FileCollectionTreeNode node, string parentKey)
    {
        public FileCollectionTreeNode Node { get; } = node;
        public string Name { get; set; } = node.Name;
        public string ParentKey { get; set; } = parentKey;
        public bool IsSmart { get; set; }
        public List<SmartCollectionTreeBuilder> Children { get; } = [];
    }
}
