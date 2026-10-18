using System.Security.Cryptography;
using System.Text;

namespace Tuantuan.Files;

/// <summary>集合侧栏的只读目录节点；虚拟中间目录没有可修改的集合身份。</summary>
internal sealed record FileCollectionTreeNode
{
    public string Key { get; init; } = "";
    public string Name { get; init; } = "";
    public string FullName { get; init; } = "";
    public FileCollection? Collection { get; init; }
    public IReadOnlyList<FileCollectionTreeNode> Children { get; init; } = [];
    /// <summary>自身及所有后代真实集合；用于合并查询，文件仍按身份去重。</summary>
    public IReadOnlyList<string> CollectionIds { get; init; } = [];
}

internal sealed partial class FileAssistantService
{
    /// <summary>根据持久目录身份组织集合；不访问磁盘、不写数据库，也不自动恢复已删除的集合。</summary>
    public IReadOnlyList<FileCollectionTreeNode> LoadCollectionTree()
    {
        IReadOnlyList<FileCollection> collections = Catalog.LoadCollections();
        Dictionary<string, FileCollection> collectionDictionaryById = collections.ToDictionary(collection => collection.Id);
        Dictionary<string, string> storedMappings = Store.GetSetting(FolderCollectionMappingSetting, new Dictionary<string, string>());
        var mappedCollectionDictionary = new Dictionary<string, FileCollection>(StringComparer.OrdinalIgnoreCase);
        var mappedCollectionIdSet = new HashSet<string>(StringComparer.Ordinal);
        foreach ((string directory, string collectionId) in storedMappings.OrderBy(mapping => mapping.Key, StringComparer.Ordinal))
        {
            if (string.IsNullOrEmpty(collectionId) || !collectionDictionaryById.TryGetValue(collectionId, out FileCollection? collection) || !Path.IsPathFullyQualified(directory)) continue;
            string directoryKey;
            try { directoryKey = NormalizeFolderMappingPath(directory); }
            catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException) { continue; }
            if (mappedCollectionDictionary.ContainsKey(directoryKey) || !mappedCollectionIdSet.Add(collection.Id)) continue;
            mappedCollectionDictionary.Add(directoryKey, collection);
        }

        var nodeDictionaryByDirectory = new Dictionary<string, FolderTreeBuilder>(StringComparer.OrdinalIgnoreCase);
        var rootList = new List<FolderTreeBuilder>();
        foreach ((string directory, FileCollection collection) in mappedCollectionDictionary.OrderBy(mapping => mapping.Key.Length).ThenBy(mapping => mapping.Key, StringComparer.Ordinal))
        {
            var missingDirectoryStack = new Stack<string>();
            string? parentDirectory = Path.GetDirectoryName(directory);
            FolderTreeBuilder? parent = null;
            while (parentDirectory is not null && !nodeDictionaryByDirectory.TryGetValue(parentDirectory, out parent))
            {
                missingDirectoryStack.Push(parentDirectory);
                parentDirectory = Path.GetDirectoryName(parentDirectory);
            }

            // Only bridge gaps below an existing imported root; do not expose drive or user-profile ancestors.
            if (parent is not null)
            {
                while (missingDirectoryStack.TryPop(out string? missingDirectory))
                {
                    var intermediate = new FolderTreeBuilder(missingDirectory, null, GetIntermediateFolderTreeName(missingDirectory, directory, collection.Name));
                    parent.Children.Add(intermediate);
                    nodeDictionaryByDirectory.Add(missingDirectory, intermediate);
                    parent = intermediate;
                }
            }
            string name = GetFolderTreeDisplayName(directory, collection, mappedCollectionDictionary);
            var node = new FolderTreeBuilder(directory, collection, name);
            if (parent is null) rootList.Add(node);
            else parent.Children.Add(node);
            nodeDictionaryByDirectory.Add(directory, node);
        }

        List<FileCollectionTreeNode> roots = rootList.Select(BuildFolderTreeNode).ToList();
        roots.AddRange(collections.Where(collection => !mappedCollectionIdSet.Contains(collection.Id)).Select(collection => new FileCollectionTreeNode
        {
            Key = "collection:" + collection.Id,
            Name = collection.Name,
            FullName = collection.Name,
            Collection = collection,
            CollectionIds = [collection.Id]
        }));
        return MergeSmartCollectionHierarchy(roots.OrderBy(node => node.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(node => node.Key, StringComparer.Ordinal).ToArray(), mappedCollectionIdSet);
    }

    private static FileCollectionTreeNode BuildFolderTreeNode(FolderTreeBuilder builder)
    {
        FileCollectionTreeNode[] children = builder.Children
            .OrderBy(child => child.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(child => child.Directory, StringComparer.Ordinal)
            .Select(BuildFolderTreeNode).ToArray();
        IEnumerable<string> ownCollectionIds = builder.Collection is null ? [] : [builder.Collection.Id];
        return new FileCollectionTreeNode
        {
            Key = builder.Collection is null ? "folder-group:" + builder.Directory : "collection:" + builder.Collection.Id,
            Name = builder.Name,
            FullName = builder.Directory,
            Collection = builder.Collection,
            Children = children,
            CollectionIds = ownCollectionIds.Concat(children.SelectMany(child => child.CollectionIds)).Distinct(StringComparer.Ordinal).ToArray()
        };
    }

    private static string GetFolderTreeDisplayName(string directory, FileCollection collection, IReadOnlyDictionary<string, FileCollection> mappedCollections)
    {
        string nameWithoutSuffix = RemoveFolderCollectionCollisionSuffix(collection.Name, out string suffix);
        string? ancestorDirectory = directory;
        while (ancestorDirectory is not null)
        {
            string relative = Path.GetRelativePath(ancestorDirectory, directory);
            string relativeName = relative == "." ? "" : " / " + string.Join(" / ", relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            string defaultName = GetIntakeDirectoryName(ancestorDirectory) + relativeName;
            // 目录自身可能以“ (2)”结尾，先匹配完整名称，再将尾号当作集合重名后缀。
            if (IsGeneratedFolderCollectionName(collection.Name, defaultName, directory, 0))
                return collection.Name.Contains('…') ? GetIntakeDirectoryName(directory) : collection.Name.Split(" / ", StringSplitOptions.None)[^1];
            bool generatedName = IsGeneratedFolderCollectionName(nameWithoutSuffix, defaultName, directory, suffix.Length);
            if (!generatedName && ancestorDirectory != directory && mappedCollections.TryGetValue(ancestorDirectory, out FileCollection? ancestorCollection))
                generatedName = IsGeneratedFolderCollectionName(nameWithoutSuffix, ancestorCollection.Name + relativeName, directory, suffix.Length);
            if (generatedName)
            {
                if (nameWithoutSuffix.Contains('…')) return GetIntakeDirectoryName(directory) + suffix;
                return nameWithoutSuffix.Split(" / ", StringSplitOptions.None)[^1] + suffix;
            }
            ancestorDirectory = Path.GetDirectoryName(ancestorDirectory);
        }
        return collection.Name;
    }

    private static string GetIntermediateFolderTreeName(string directory, string descendantDirectory, string descendantName)
    {
        string fallback = GetIntakeDirectoryName(directory);
        int descendantDepth = Path.GetRelativePath(directory, descendantDirectory).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Length;
        string[] nameSegments = descendantName.Split(" / ", StringSplitOptions.None);
        int segmentIndex = nameSegments.Length - descendantDepth - 1;
        return segmentIndex >= 0 && string.Equals(nameSegments[segmentIndex], fallback, StringComparison.OrdinalIgnoreCase)
            ? nameSegments[segmentIndex] : fallback;
    }

    private static string RemoveFolderCollectionCollisionSuffix(string name, out string suffix)
    {
        int suffixStart = name.LastIndexOf(" (", StringComparison.Ordinal);
        if (suffixStart >= 0 && name.EndsWith(')') && int.TryParse(name.AsSpan(suffixStart + 2, name.Length - suffixStart - 3), out int number) && number >= 2)
        {
            suffix = name[suffixStart..];
            return name[..suffixStart];
        }
        suffix = "";
        return name;
    }

    private static bool IsGeneratedFolderCollectionName(string actualName, string expectedName, string directory, int suffixLength)
    {
        int available = MaximumFolderCollectionNameLength - suffixLength;
        if (expectedName.Length > available)
        {
            string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(directory)))[..8];
            string ending = "… [" + hash + "]";
            int prefixLength = available - ending.Length;
            if (prefixLength > 0 && char.IsHighSurrogate(expectedName[prefixLength - 1])) prefixLength--;
            expectedName = expectedName[..prefixLength].TrimEnd() + ending;
        }
        return string.Equals(actualName, expectedName, StringComparison.OrdinalIgnoreCase);
    }

    private sealed class FolderTreeBuilder(string directory, FileCollection? collection, string name)
    {
        public string Directory { get; } = directory;
        public FileCollection? Collection { get; } = collection;
        public string Name { get; } = name;
        public List<FolderTreeBuilder> Children { get; } = [];
    }
}
