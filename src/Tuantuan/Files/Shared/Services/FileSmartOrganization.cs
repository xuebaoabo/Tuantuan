using System.Data.Common;
using System.Text.Json;

namespace Tuantuan.Files;

/// <summary>一次只读分析；用户只修改建议集合与勾选状态，文件身份及来源版本保持不变。</summary>
internal sealed record FileSmartOrganizationItem
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public string FileId { get; init; } = "";
    public string SourcePath { get; init; } = "";
    public long SourceSize { get; init; }
    public DateTimeOffset SourceModifiedUtc { get; init; }
    public FileSmartSuggestion Suggestion { get; init; } = new();
    public string ContentStatus { get; init; } = "";
    /// <summary>可在预览中编辑的父级路径，空值表示顶层。</summary>
    public string ParentCategoryPath { get; set; } = "";
    public string CollectionName { get; set; } = "";
    public bool IsSelected { get; set; }
    public FileOperationStatus Status { get; init; } = FileOperationStatus.Ready;
    public string Message { get; init; } = "";
    public bool CanApply => Status == FileOperationStatus.Ready;
}

/// <summary>确认前不持久化建议，不创建集合，也不变更正文授权。</summary>
internal sealed record FileSmartOrganizationAnalysis
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public IReadOnlyList<FileSmartOrganizationItem> Items { get; init; } = [];
    internal FileOperationPlan? MovePreview { get; set; }
}

/// <summary>确认后才保存分类意图；磁盘步骤为空表示仅修改团团内分类。</summary>
internal sealed record FileSmartClassificationIntent
{
    public string DiskOperationId { get; init; } = "";
    /// <summary>确认时的父级快照；旧记录缺少此字段时仍按顶层分类恢复。</summary>
    public string ParentCategoryPath { get; init; } = "";
    public string CollectionName { get; init; } = "";
}

internal sealed partial class FileAssistantService
{
    #region 只读分析与移动预览

    /// <summary>按名称、类型及可选的临时正文分析；不修改文件、集合、待整理状态、授权或正文缓存。</summary>
    public Task<FileSmartOrganizationAnalysis> AnalyzeSmartOrganizationAsync(IEnumerable<string> fileIds, bool readContent, CancellationToken cancellationToken = default)
    {
        string[] idArray = fileIds.Distinct(StringComparer.Ordinal).ToArray();
        return RunBackgroundAsync("分析智能整理建议", async (task, token) =>
        {
            var itemList = new List<FileSmartOrganizationItem>();
            IReadOnlyList<FileCollection> collections = Catalog.LoadCollections();
            foreach (string id in idArray)
            {
                await task.WaitIfPausedAsync(token).ConfigureAwait(false);
                ManagedFile? file = Catalog.FindFile(id, false);
                var item = new FileSmartOrganizationItem { FileId = id, SourcePath = file?.Path ?? "",
                    SourceSize = file?.Size ?? 0, SourceModifiedUtc = file?.ModifiedUtc ?? default };
                try
                {
                    file = ValidateSmartSource(item);
                    string? content = null;
                    string contentStatus = "未读取正文，仅根据文件名和类型建议。";
                    if (readContent)
                    {
                        FileContentResult extracted = FileContentExtractor.Extract(file.Path, token);
                        if (extracted.State == FileContentState.Ready && !string.IsNullOrWhiteSpace(extracted.Text))
                        {
                            content = extracted.Text;
                            contentStatus = content.Length > FileSmartClassifier.MaximumContentCharacters
                                ? $"已临时读取本地正文，仅分析前 {FileSmartClassifier.MaximumContentCharacters} 字符；未保存正文或长期授权。"
                                : "已临时读取本地正文；未保存正文或长期授权。";
                        }
                        else contentStatus = string.IsNullOrWhiteSpace(extracted.Error) ? "正文为空，仅根据文件名和类型建议。" : extracted.Error + " 仅根据文件名和类型建议。";
                    }
                    _ = ValidateSmartSource(item);
                    FileSmartSuggestion suggestion = FileSmartClassifier.Suggest(file, content, collections);
                    item = item with { Suggestion = suggestion, ParentCategoryPath = suggestion.ParentCategoryPath,
                        CollectionName = suggestion.CategoryName, ContentStatus = contentStatus,
                        IsSelected = suggestion.Confidence != FileSmartConfidence.Low && !suggestion.HasConflictingSignals };
                }
                catch (Exception exception) when (IsExpectedSmartException(exception))
                {
                    item = item with { Status = FileOperationStatus.Skipped, Message = exception.Message, ContentStatus = "未用于分类。" };
                }
                itemList.Add(item);
                task.Report(itemList.Count, idArray.Length);
            }
            return new FileSmartOrganizationAnalysis { Items = itemList };
        }, cancellationToken);
    }

    /// <summary>为已勾选建议生成只读移动路径预览；不创建目标目录或集合，不改变分类。</summary>
    public Task<FileOperationPlan> PreviewSmartMovesAsync(FileSmartOrganizationAnalysis analysis, string targetRoot,
        FileConflictPolicy conflict = FileConflictPolicy.Skip, CancellationToken cancellationToken = default) =>
        RunBackgroundAsync("预览智能整理移动", async (task, token) =>
        {
            if (!Path.IsPathFullyQualified(targetRoot)) throw new ArgumentException("请选择完整目标目录。", nameof(targetRoot));
            string root = Path.GetFullPath(targetRoot);
            FileOperationService.RejectReparsePoints(root);
            var plan = new FileOperationPlan { Scope = "智能整理：确认后移动原文件并归入建议集合" };
            FileSmartOrganizationItem[] selectedArray = analysis.Items.Where(item => item.IsSelected && item.CanApply).ToArray();
            foreach (FileSmartOrganizationItem item in selectedArray)
            {
                await task.WaitIfPausedAsync(token).ConfigureAwait(false);
                var step = new FileOperationStep { Id = item.Id + ":move", FileId = item.FileId, SourcePath = item.SourcePath,
                    Kind = FileActionKind.Move, ConflictPolicy = conflict };
                try
                {
                    ManagedFile file = ValidateSmartSource(item);
                    string categoryPath = FileSmartCategoryPath.Combine(item.ParentCategoryPath, item.CollectionName);
                    string directory = BuildSmartTargetDirectory(root, categoryPath);
                    FileOperationPlan preview = await Operations.PreviewAsync([file], FileActionKind.Move, directory, conflict,
                        cancellationToken: token, beforeStep: task.WaitIfPausedAsync).ConfigureAwait(false);
                    step = preview.Steps.Single() with { Id = step.Id, TargetValue = categoryPath };
                }
                catch (Exception exception) when (IsExpectedSmartException(exception))
                {
                    step = step with { Status = FileOperationStatus.Skipped, Message = exception.Message };
                }
                plan.Steps.Add(step);
                task.Report(plan.Steps.Count, selectedArray.Length);
            }
            Operations.ResolvePlanConflicts(plan);
            // 保存独立快照，确认阶段只允许取消勾选；编辑分类或目标后必须重新预览。
            analysis.MovePreview = plan with { Steps = plan.Steps.Select(step => step with { }).ToList() };
            return plan;
        }, cancellationToken);

    #endregion

    #region 确认执行与分类恢复

    /// <summary>确认软件内分类；只添加集合关系并结束待整理，保留原位置、其他集合、标签与事项。</summary>
    public Task<IReadOnlyList<FileOperationRecord>> ApplySmartCollectionsAsync(FileSmartOrganizationAnalysis analysis, CancellationToken cancellationToken = default) =>
        RunBackgroundAsync<IReadOnlyList<FileOperationRecord>>("应用智能分类", async (task, token) =>
        {
            var recordList = new List<FileOperationRecord>();
            foreach (FileSmartOrganizationItem item in analysis.Items)
            {
                await task.WaitIfPausedAsync(token).ConfigureAwait(false);
                if (!item.IsSelected || !item.CanApply) continue;
                FileOperationRecord? existing = Catalog.FindOperation(item.Id + ":smart");
                if (existing is not null) { recordList.Add(existing); continue; }
                var record = new FileOperationRecord { Id = item.Id + ":smart", BatchId = analysis.Id,
                    FileId = item.FileId, SourcePath = item.SourcePath, Kind = FileActionKind.SmartClassify,
                    SourceVersion = new FileVersion(item.SourceSize, item.SourceModifiedUtc, "") };
                try
                {
                    _ = ValidateSmartSource(item);
                    string parentPath = FileSmartCategoryPath.NormalizeParent(item.ParentCategoryPath);
                    string name = FileSmartCategoryPath.NormalizeLeaf(item.CollectionName);
                    _ = FileSmartCategoryPath.Combine(parentPath, name);
                    record = record with { TargetValue = JsonSerializer.Serialize(new FileSmartClassificationIntent { ParentCategoryPath = parentPath, CollectionName = name }),
                        Status = FileOperationStatus.Running, Message = "已确认软件内分类；原文件位置不变。" };
                    Catalog.AppendOperation(record);
                    record = CompleteSmartClassification(record);
                }
                catch (Exception exception) when (IsExpectedSmartException(exception))
                {
                    record = record with { Status = FileOperationStatus.Failed, Message = exception.Message, UpdatedUtc = DateTimeOffset.UtcNow };
                    Catalog.AppendOperation(record);
                }
                recordList.Add(record);
                task.Report(recordList.Count, analysis.Items.Count(item => item.IsSelected && item.CanApply));
            }
            return recordList;
        }, cancellationToken);

    /// <summary>仅执行本次只读预览中的移动；分类意图先落盘，只有已成功的目标身份才归类。</summary>
    public Task<IReadOnlyList<FileOperationRecord>> ExecuteSmartMovesAsync(FileSmartOrganizationAnalysis analysis, FileOperationPlan plan, CancellationToken cancellationToken = default) =>
        RunBackgroundAsync<IReadOnlyList<FileOperationRecord>>("执行智能整理移动", async (task, token) =>
        {
            ValidateSmartMovePlan(analysis, plan);
            FileOperationPlan executionPlan = plan with { Steps = plan.Steps.Select(step => step with { }).ToList() };
            HashSet<string> newIntentIdSet = [];
            try
            {
                foreach (FileOperationStep step in executionPlan.Steps)
                {
                    await task.WaitIfPausedAsync(token).ConfigureAwait(false);
                    if (step.IsExcluded || step.Status != FileOperationStatus.Ready) continue;
                    string intentId = step.Id + ":smart";
                    if (Catalog.FindOperation(intentId) is not null) continue;
                    FileOperationRecord? previousDisk = Catalog.FindOperation(step.Id);
                    IReadOnlyList<string> categorySegments = FileSmartCategoryPath.GetSegments(step.TargetValue);
                    var intent = new FileSmartClassificationIntent { DiskOperationId = step.Id,
                        ParentCategoryPath = string.Join(" / ", categorySegments.Take(categorySegments.Count - 1)), CollectionName = categorySegments[^1] };
                    Catalog.AppendOperation(new FileOperationRecord { Id = intentId, BatchId = executionPlan.Id,
                        FileId = step.FileId, SourcePath = step.SourcePath, TargetPath = step.TargetPath,
                        SourceVersion = step.SourceVersion, Kind = FileActionKind.SmartClassify,
                        TargetValue = JsonSerializer.Serialize(intent),
                        Status = previousDisk is null ? FileOperationStatus.Running : FileOperationStatus.NeedsReview,
                        Message = "已保存智能分类意图，等待关联移动结果；不会提前创建集合。" });
                    if (previousDisk is null) newIntentIdSet.Add(intentId);
                }
                IReadOnlyList<FileOperationRecord> diskResults = await Operations.ExecuteAsync(executionPlan,
                    new Progress<FileOperationProgress>(progress => task.Report(progress.Completed, progress.Total)), token, task.WaitIfPausedAsync).ConfigureAwait(false);
                var results = new List<FileOperationRecord>();
                foreach (FileOperationRecord disk in diskResults)
                {
                    results.Add(disk);
                    FileOperationRecord? record = Catalog.FindOperation(disk.Id + ":smart");
                    if (record is null || record.Status == FileOperationStatus.Succeeded) continue;
                    if (disk.Status != FileOperationStatus.Succeeded)
                    {
                        Catalog.AppendOperation(record with { Status = ClassificationStatusWithoutExecution(disk.Status),
                            Message = "关联移动未成功，智能分类未执行；未创建集合。", UpdatedUtc = DateTimeOffset.UtcNow });
                        continue;
                    }
                    if (newIntentIdSet.Contains(record.Id))
                    {
                        try { record = CompleteSmartClassification(record); }
                        catch (Exception exception) when (IsExpectedSmartException(exception))
                        {
                            record = record with { Status = FileOperationStatus.Failed, ResultFileId = disk.ResultFileId,
                                Message = "原文件已移动，软件内分类尚未完成；可补齐智能分类。" + exception.Message, UpdatedUtc = DateTimeOffset.UtcNow };
                            Catalog.AppendOperation(record);
                        }
                    }
                    // 已成功磁盘动作不会因分类失败而伪装成全部完成，也不会在重试时重做移动。
                    if (record.Status != FileOperationStatus.Succeeded) results.Add(record);
                }
                return results;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                foreach (string id in newIntentIdSet)
                {
                    FileOperationRecord? intentRecord = Catalog.FindOperation(id);
                    if (intentRecord is null || intentRecord.Status != FileOperationStatus.Running) continue;
                    FileSmartClassificationIntent? intent = JsonSerializer.Deserialize<FileSmartClassificationIntent>(intentRecord.TargetValue);
                    FileOperationRecord? disk = intent is null ? null : Catalog.FindOperation(intent.DiskOperationId);
                    Catalog.AppendOperation(intentRecord with { Status = disk is null ? FileOperationStatus.Cancelled : ClassificationStatusWithoutExecution(disk.Status),
                        Message = "任务已取消；未自动继续分类。有磁盘执行结果时请核对后显式补齐。", UpdatedUtc = DateTimeOffset.UtcNow });
                }
                throw;
            }
        }, cancellationToken);

    /// <summary>显式补齐已确认的智能分类；磁盘动作必须已经核对成功，绝不重新移动文件。</summary>
    public Task<FileOperationRecord> ResumeSmartClassificationAsync(string recordId, CancellationToken cancellationToken = default) =>
        RunBackgroundAsync("补齐智能分类", async (task, token) =>
        {
            await task.WaitIfPausedAsync(token).ConfigureAwait(false);
            FileOperationRecord record = Catalog.FindOperation(recordId) ?? throw new InvalidOperationException("分类记录不存在。");
            if (record.Kind != FileActionKind.SmartClassify) throw new InvalidOperationException("请选择智能分类记录。");
            if (record.Status == FileOperationStatus.Succeeded) return record;
            FileOperationRecord result = CompleteSmartClassification(record);
            task.Report(1, 1);
            return result;
        }, cancellationToken);

    #endregion

    #region 来源复核与集合归类

    private ManagedFile ValidateSmartSource(FileSmartOrganizationItem item)
    {
        ManagedFile file = Catalog.FindFile(item.FileId, false) ?? throw new IOException("文件管理记录已不存在。");
        if (!file.IsManaged || file.Missing) throw new IOException("文件已移除收纳或已失联，未生成可执行建议。");
        if (!file.Path.Equals(item.SourcePath, StringComparison.OrdinalIgnoreCase) || file.Size != item.SourceSize || file.ModifiedUtc != item.SourceModifiedUtc)
            throw new IOException("分析后文件路径或版本已变化，请刷新后重新分析。");
        if (FilePathPolicy.HasReparsePoint(file.Path)) throw new IOException("目录链接或重解析点不会用于智能整理，请选择原始文件。");
        var source = new FileInfo(file.Path);
        source.Refresh();
        if (!source.Exists) throw new IOException("文件不存在或暂时不可访问。");
        if (source.Length != item.SourceSize || source.LastWriteTimeUtc != item.SourceModifiedUtc.UtcDateTime)
            throw new IOException("文件内容或修改时间已变化，请刷新后重新分析。");
        return file;
    }

    private FileOperationRecord CompleteSmartClassification(FileOperationRecord record)
    {
        if (record.Status == FileOperationStatus.Succeeded) return record;
        FileSmartClassificationIntent intent;
        try { intent = JsonSerializer.Deserialize<FileSmartClassificationIntent>(record.TargetValue) ?? throw new InvalidDataException("智能分类意图无效。"); }
        catch (JsonException exception) { throw new InvalidDataException("智能分类记录损坏，请重新分析。", exception); }
        string parentPath = FileSmartCategoryPath.NormalizeParent(intent.ParentCategoryPath);
        string collectionName = FileSmartCategoryPath.NormalizeLeaf(intent.CollectionName);
        string categoryPath = FileSmartCategoryPath.Combine(parentPath, collectionName);
        string resultFileId = record.FileId;
        if (intent.DiskOperationId.Length > 0)
        {
            FileOperationRecord disk = Catalog.FindOperation(intent.DiskOperationId) ?? throw new InvalidOperationException("关联移动尚无结果；不会重做移动。");
            if (disk.Status != FileOperationStatus.Succeeded || disk.Kind != FileActionKind.Move || disk.ResultFileId.Length == 0)
                throw new InvalidOperationException("请先核对关联移动并确认成功，再补齐智能分类。");
            if (!disk.SourcePath.Equals(record.SourcePath, StringComparison.OrdinalIgnoreCase) || !disk.TargetPath.Equals(record.TargetPath, StringComparison.OrdinalIgnoreCase)
                || disk.FileId != record.FileId || disk.TargetValue != categoryPath) throw new InvalidDataException("智能分类记录与关联移动不一致。");
            if (disk.TargetVersion is null) throw new InvalidDataException("关联移动缺少目标版本，请先核对移动结果。");
            resultFileId = disk.ResultFileId;
            _ = ValidateSmartSource(new FileSmartOrganizationItem { FileId = resultFileId, SourcePath = disk.TargetPath,
                SourceSize = disk.TargetVersion.Size, SourceModifiedUtc = disk.TargetVersion.ModifiedUtc });
        }
        else
        {
            if (record.SourceVersion is null) throw new InvalidDataException("智能分类记录缺少来源版本。");
            _ = ValidateSmartSource(new FileSmartOrganizationItem { FileId = record.FileId, SourcePath = record.SourcePath,
                SourceSize = record.SourceVersion.Size, SourceModifiedUtc = record.SourceVersion.ModifiedUtc });
        }
        ManagedFile file = Catalog.FindFile(resultFileId, false) ?? throw new IOException("文件管理记录已不存在。");
        if (!file.IsManaged) throw new IOException("文件已移除收纳，本次不会重新收纳或修改分类。");
        record = record with { Status = FileOperationStatus.Running, ResultFileId = file.Id, UpdatedUtc = DateTimeOffset.UtcNow };
        Catalog.AppendOperation(record);
        FileCollection collection = ResolveSmartCollectionPath(parentPath, collectionName);
        // 集合创建和日志写入会通知界面；在提交关系前再次防止已移除身份被重新分类。
        ManagedFile current = Catalog.FindFile(file.Id, false) ?? throw new IOException("文件管理记录已不存在。");
        if (!current.IsManaged) throw new IOException("文件已移除收纳，本次未继续修改分类。");
        Catalog.ConfirmCollection(file.Id, collection.Id);
        record = record with { Status = FileOperationStatus.Succeeded, Message = $"已归入“{categoryPath}”，并结束待整理；其他集合、标签及事项保留。", UpdatedUtc = DateTimeOffset.UtcNow };
        Catalog.AppendOperation(record);
        return record;
    }

    private static string BuildSmartTargetDirectory(string root, string categoryPath)
    {
        IReadOnlyList<string> segments = FileSmartCategoryPath.GetSegments(categoryPath);
        foreach (string segment in segments)
        {
            if (segment is "." or ".." || segment.EndsWith('.') || segment.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                throw new ArgumentException("移动模式的每级分类必须是有效文件夹名，请修改后重新预览。");
            string stem = segment.Split('.')[0];
            if (stem.Equals("CON", StringComparison.OrdinalIgnoreCase) || stem.Equals("PRN", StringComparison.OrdinalIgnoreCase)
                || stem.Equals("AUX", StringComparison.OrdinalIgnoreCase) || stem.Equals("NUL", StringComparison.OrdinalIgnoreCase)
                || stem.Length == 4 && (stem.StartsWith("COM", StringComparison.OrdinalIgnoreCase) || stem.StartsWith("LPT", StringComparison.OrdinalIgnoreCase)) && (char.IsDigit(stem[3]) || stem[3] is '¹' or '²' or '³'))
                throw new ArgumentException("分类路径包含系统保留的文件夹名称，请修改后重新预览。");
        }
        string path = Path.GetFullPath(Path.Combine(new[] { root }.Concat(segments).ToArray()));
        if (path.Equals(root, StringComparison.OrdinalIgnoreCase) || !FilePathPolicy.IsPathWithin(path, root)) throw new ArgumentException("目标文件夹必须位于所选目录内。");
        return path;
    }

    private static void ValidateSmartMovePlan(FileSmartOrganizationAnalysis analysis, FileOperationPlan plan)
    {
        FileOperationPlan original = analysis.MovePreview ?? throw new InvalidOperationException("请先生成移动预览。");
        if (original.Id != plan.Id || original.Steps.Count != plan.Steps.Count || plan.IsAutomatic || plan.FolderClassifications.Count > 0)
            throw new InvalidOperationException("移动计划已改变，请重新预览。");
        Dictionary<string, FileOperationStep> originals = original.Steps.ToDictionary(step => step.Id, StringComparer.Ordinal);
        foreach (FileOperationStep step in plan.Steps)
        {
            if (!originals.Remove(step.Id, out FileOperationStep? expected) || step.Kind != FileActionKind.Move || step.FileId != expected.FileId
                || step.SourcePath != expected.SourcePath || step.TargetPath != expected.TargetPath || step.TargetValue != expected.TargetValue
                || step.SourceVersion != expected.SourceVersion || step.Status != expected.Status || step.ConflictPolicy != expected.ConflictPolicy
                || step.RuleId != expected.RuleId || step.RuleFingerprint != expected.RuleFingerprint)
                throw new InvalidOperationException("移动计划已改变，请重新预览。");
            FileSmartOrganizationItem item = analysis.Items.Single(item => item.Id + ":move" == step.Id && item.FileId == step.FileId);
            if (step.IsExcluded || step.Status != FileOperationStatus.Ready) continue;
            string categoryPath;
            try { categoryPath = FileSmartCategoryPath.Combine(item.ParentCategoryPath, item.CollectionName); }
            catch (ArgumentException exception) { throw new InvalidOperationException("父级或子分类已改变，请重新生成移动预览。", exception); }
            if (!item.IsSelected || !item.CanApply || !string.Equals(categoryPath, step.TargetValue, StringComparison.Ordinal))
                throw new InvalidOperationException("建议勾选、父级或子分类已改变，请重新生成移动预览。");
        }
    }

    private static bool IsExpectedSmartException(Exception exception) => exception is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or DbException or JsonException;

    #endregion
}
