namespace Tuantuan.Files;

/// <summary>收纳仅记录引用；复制和移动由经过预览的文件操作服务执行。</summary>
internal enum FileIntakeKind { Reference, Copy, Move, Location }

/// <summary>未提取与提取失败不能当作正文不匹配。</summary>
internal enum FileContentState { NotExtracted, Queued, Extracting, Ready, Stale, Failed, Unsupported, Restricted }

/// <summary>关联团团已有事项，不复制事项数据。</summary>
internal enum FileLinkKind { Note, Todo, Reminder }

/// <summary>同一路径共用稳定身份；失联、移动与取消管理均保留身份及关联。</summary>
internal sealed record ManagedFile
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public string Path { get; init; } = "";
    public string Name => System.IO.Path.GetFileName(Path);
    public string Extension => System.IO.Path.GetExtension(Path).ToLowerInvariant();
    public long Size { get; init; }
    public DateTimeOffset ModifiedUtc { get; init; }
    public DateTimeOffset AddedUtc { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? LastOpenedUtc { get; init; }
    public bool Inbox { get; init; } = true;
    public bool Starred { get; init; }
    public bool Missing { get; init; }
    public bool IsManaged { get; init; } = true;
    public FileIntakeKind IntakeKind { get; init; }
    public string? LocationId { get; init; }
    public string Note { get; init; } = "";
    public bool ContentReadGranted { get; init; }
    public FileContentState ContentState { get; init; }
    public string ContentText { get; init; } = "";
    /// <summary>分页列表只加载有界片段；为 true 时不可用片段判定正文规则。</summary>
    public bool ContentIsPartial { get; init; }
    public string ContentError { get; init; } = "";
    public long? ContentSize { get; init; }
    public DateTimeOffset? ContentModifiedUtc { get; init; }
    public IReadOnlyList<FileCollection> Collections { get; init; } = [];
    public IReadOnlyList<FileTag> Tags { get; init; } = [];
    public IReadOnlyList<FileItemLink> Links { get; init; } = [];
    public int PendingItemCount => Links.Count(link => link.IsAvailable && !link.IsCompleted && link.Kind != FileLinkKind.Note);
}

/// <summary>虚拟集合；删除只解除集合关系。</summary>
internal sealed record FileCollection
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public string Name { get; init; } = "";
    public int FileCount { get; init; }
}

/// <summary>跨文件共用的标签。</summary>
internal sealed record FileTag
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public string Name { get; init; } = "";
    public int FileCount { get; init; }
}

/// <summary>事项状态从原事项表读取；原事项不存在时保留关系并标示不可用。</summary>
internal sealed record FileItemLink
{
    public string FileId { get; init; } = "";
    public FileLinkKind Kind { get; init; }
    public string TargetId { get; init; } = "";
    public string Title { get; init; } = "";
    public bool IsCompleted { get; init; }
    public bool IsAvailable { get; init; } = true;
    public DateTimeOffset? DueUtc { get; init; }
}

/// <summary>目录索引、监控、正文及手动操作权限分别保存；不隐含自动规则授权。</summary>
internal sealed record FileLocation
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public string Path { get; init; } = "";
    public bool CanIndexMetadata { get; init; } = true;
    public bool IncludeSubdirectories { get; init; } = true;
    public IReadOnlyList<string> ExcludePatterns { get; init; } = [];
    public IReadOnlyList<string> AutoExcludePatterns { get; init; } = [];
    public bool IsMonitoring { get; init; }
    public bool CanReadContent { get; init; }
    public bool CanOrganizeManually { get; init; }
    public bool CanAutoOrganize { get; init; }
    public bool InboxForNewFiles { get; init; }
    public DateTimeOffset? LastScannedUtc { get; init; }
    public string Status { get; init; } = "未扫描";
    public string LastError { get; init; } = "";
}

/// <summary>组合查询；Offset 从零开始，Limit 默认 200，最大 2000；顺序以身份补齐。</summary>
internal sealed record FileQuery
{
    public string Search { get; init; } = "";
    public bool SearchContent { get; init; }
    /// <summary>默认只返回最多 1000 字符的原文片段；完整正文须按需显式读取。</summary>
    public bool IncludeContent { get; init; }
    public bool? Inbox { get; init; }
    public bool? Starred { get; init; }
    public bool? Missing { get; init; }
    public bool IncludeUnmanaged { get; init; }
    public bool RecentlyOpened { get; init; }
    public string? Extension { get; init; }
    /// <summary>类型分段筛选的扩展名集合；空集合不限制类型。</summary>
    public IReadOnlyList<string> Extensions { get; init; } = [];
    /// <summary>“其他”类别排除已知扩展名，不改变其他查询条件。</summary>
    public IReadOnlyList<string> ExcludeExtensions { get; init; } = [];
    public string? LocationId { get; init; }
    public string? CollectionId { get; init; }
    /// <summary>匹配任一集合成员；空集合不限制，和 CollectionId 及其他筛选条件同时生效。</summary>
    public IReadOnlyList<string> CollectionIds { get; init; } = [];
    /// <summary>排除任一指定集合的成员；用于侧栏只显示当前节点的直属文件。</summary>
    public IReadOnlyList<string> ExcludeCollectionIds { get; init; } = [];
    public string? TagId { get; init; }
    public bool? HasPendingItems { get; init; }
    public long? MinimumSize { get; init; }
    public long? MaximumSize { get; init; }
    public DateTimeOffset? ModifiedAfterUtc { get; init; }
    public DateTimeOffset? ModifiedBeforeUtc { get; init; }
    public DateTimeOffset? AddedAfterUtc { get; init; }
    public string SortBy { get; init; } = "added";
    public bool Descending { get; init; } = true;
    public int Offset { get; init; }
    public int Limit { get; init; } = 200;
}
