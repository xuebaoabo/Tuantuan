using System.Data.Common;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Tuantuan.Data;

namespace Tuantuan.Files;

/// <summary>预览时记录目录收纳范围；执行不根据目标路径猜测来源分类，不创建额外目录授权。</summary>
internal sealed record FileIntakeFolderClassification
{
    public string SourcePath { get; init; } = "";
    public string SelectedDirectory { get; init; } = "";
    public string DirectoryPath { get; init; } = "";
}

/// <summary>持久分类意图绑定一个已计划的磁盘步骤；恢复只补集合关系，不重做复制或移动。</summary>
internal sealed record FileFolderClassificationIntent
{
    public string DiskOperationId { get; init; } = "";
    public FileIntakeFolderClassification Classification { get; init; } = new();
}

internal sealed partial class FileAssistantService
{
    private const string FolderCollectionMappingSetting = "files.folder-collections.v1";
    private const int MaximumFolderCollectionNameLength = 100;

    /// <summary>只读查询目录已绑定且仍存在的集合；不会创建集合或恢复已删除集合。</summary>
    public string? FindFolderCollectionId(string directory)
    {
        string key = NormalizeFolderMappingPath(directory);
        Dictionary<string, string> mapping = Store.GetSetting(FolderCollectionMappingSetting, new Dictionary<string, string>());
        if (!mapping.TryGetValue(key, out string? collectionId)) return null;
        return Catalog.LoadCollections().Any(collection => collection.Id == collectionId) ? collectionId : null;
    }

    /// <summary>显式恢复未完成的目录归类；成功记录直接复用，不覆盖用户此后的集合或待整理修改。</summary>
    public Task<FileOperationRecord> ResumeFolderClassificationAsync(string recordId, CancellationToken cancellationToken = default) =>
        RunBackgroundAsync("补齐文件夹归类", async (task, token) =>
        {
            await task.WaitIfPausedAsync(token).ConfigureAwait(false);
            FileOperationRecord record = Catalog.FindOperation(recordId) ?? throw new InvalidOperationException("分类记录不存在。");
            if (record.Kind != FileActionKind.ClassifyFolder) throw new InvalidOperationException("请选择目录归类记录。");
            if (record.Status == FileOperationStatus.Succeeded) return record;
            FolderCollectionResolver? resolver = null;
            FileOperationRecord completed = CompleteFolderClassification(record, ref resolver, updateDiskReceipt: false);
            task.Report(1, 1);
            return completed;
        }, cancellationToken);

    private HashSet<string> PrepareFolderClassificationIntents(FileOperationPlan plan, IReadOnlyList<FileOperationStep> steps, CancellationToken token)
    {
        Dictionary<string, FileIntakeFolderClassification> classificationDictionary = BuildFolderClassificationMap(plan.FolderClassifications);
        HashSet<string> newRunningIdSet = [];
        foreach (FileOperationStep step in steps)
        {
            token.ThrowIfCancellationRequested();
            if (step.Kind is not (FileActionKind.Copy or FileActionKind.Move) || !classificationDictionary.TryGetValue(step.SourcePath, out FileIntakeFolderClassification? classification)) continue;
            string id = step.Id + ":folder";
            if (Catalog.FindOperation(id) is not null) continue;
            FileOperationRecord? disk = Catalog.FindOperation(step.Id);
            FileOperationStatus status = FileOperationStatus.Running;
            string message = "已记录目录分类意图，等待关联磁盘步骤完成；尚未修改集合。";
            if (disk is not null)
            {
                status = ClassificationStatusWithoutExecution(disk.Status);
                message = status == FileOperationStatus.NeedsReview ? "关联磁盘步骤已有结果，但没有分类完成记录；请核对后显式补齐归类。" : "关联磁盘步骤未成功，本项目录归类未执行。";
            }
            else if (step.IsExcluded || step.Status != FileOperationStatus.Ready)
            {
                status = FileOperationStatus.Skipped;
                message = "来源已排除或预览不可执行，未创建集合或修改分类。";
            }
            FileFolderClassificationIntent intent = new() { DiskOperationId = step.Id, Classification = classification };
            Catalog.AppendOperation(new FileOperationRecord
            {
                Id = id, BatchId = plan.Id, FileId = step.FileId, Kind = FileActionKind.ClassifyFolder,
                SourcePath = step.SourcePath, TargetPath = step.TargetPath, TargetValue = JsonSerializer.Serialize(intent), Status = status, Message = message
            });
            if (status == FileOperationStatus.Running) newRunningIdSet.Add(id);
        }
        return newRunningIdSet;
    }

    private IReadOnlyList<FileOperationRecord> ClassifyCompletedIntakeFiles(FileOperationPlan plan, IReadOnlyList<FileOperationRecord> records, IReadOnlySet<string> newRunningIdSet)
    {
        if (plan.FolderClassifications.Count == 0) return records;
        FolderCollectionResolver? resolver = null;
        List<FileOperationRecord> resultList = [];
        int classificationFailures = 0;
        foreach (FileOperationRecord disk in records)
        {
            FileOperationRecord? classificationRecord = Catalog.FindOperation(disk.Id + ":folder");
            if (classificationRecord?.Kind != FileActionKind.ClassifyFolder || classificationRecord.Status == FileOperationStatus.Succeeded)
            {
                resultList.Add(disk);
                continue;
            }
            if (disk.Status != FileOperationStatus.Succeeded)
            {
                Catalog.AppendOperation(classificationRecord with { Status = ClassificationStatusWithoutExecution(disk.Status),
                    Message = disk.Status == FileOperationStatus.NeedsReview || disk.Status == FileOperationStatus.Running ? "磁盘结果尚待核对；确认磁盘步骤成功后才能补齐目录归类。" : "关联磁盘步骤未成功，目录归类未执行。", UpdatedUtc = DateTimeOffset.UtcNow });
                resultList.Add(disk);
                continue;
            }
            if (classificationRecord.Status == FileOperationStatus.Running && newRunningIdSet.Contains(classificationRecord.Id))
            {
                try { classificationRecord = CompleteFolderClassification(classificationRecord, ref resolver); }
                catch (Exception exception) when (IsExpectedFolderClassificationException(exception))
                {
                    classificationRecord = classificationRecord with { Status = FileOperationStatus.Failed, FileId = disk.ResultFileId,
                        ResultFileId = disk.ResultFileId, Message = "目录归类失败；磁盘步骤已完成，可从本记录补齐归类。原因：" + exception.Message, UpdatedUtc = DateTimeOffset.UtcNow };
                    Catalog.AppendOperation(classificationRecord);
                }
            }
            else if (classificationRecord.Status != FileOperationStatus.Failed && classificationRecord.Status != FileOperationStatus.NeedsReview)
            {
                classificationRecord = classificationRecord with { Status = FileOperationStatus.NeedsReview, Message = "磁盘步骤已完成，目录分类尚未确认；请显式补齐归类，不会重做磁盘操作。", UpdatedUtc = DateTimeOffset.UtcNow };
                Catalog.AppendOperation(classificationRecord);
            }
            FileOperationRecord currentDisk = Catalog.FindOperation(disk.Id) ?? disk;
            resultList.Add(currentDisk);
            if (classificationRecord.Status == FileOperationStatus.Succeeded) continue;
            resultList.Add(classificationRecord);
            classificationFailures++;
        }
        if (classificationFailures > 0) Notify($"磁盘操作已完成，但 {classificationFailures} 份文件的目录归类未完成；原文件与已完成的集合关系保留，请查看操作记录。", true);
        return resultList;
    }

    private FileOperationRecord CompleteFolderClassification(FileOperationRecord classificationRecord, ref FolderCollectionResolver? resolver, bool updateDiskReceipt = true)
    {
        if (classificationRecord.Status == FileOperationStatus.Succeeded) return classificationRecord;
        if (string.IsNullOrWhiteSpace(classificationRecord.TargetValue)) throw new InvalidOperationException("此引用收纳分类没有磁盘恢复意图，请重新按文件夹引用收纳以完成归类。");
        FileFolderClassificationIntent intent;
        try { intent = JsonSerializer.Deserialize<FileFolderClassificationIntent>(classificationRecord.TargetValue) ?? throw new InvalidDataException("目录分类意图无效。"); }
        catch (JsonException exception) { throw new InvalidDataException("目录分类意图内容损坏，不能自动恢复。", exception); }
        ValidateFolderClassification(intent.Classification);
        FileOperationRecord disk = Catalog.FindOperation(intent.DiskOperationId) ?? throw new InvalidOperationException("关联磁盘操作尚未执行，不能补齐分类。");
        if (disk.Kind is not (FileActionKind.Copy or FileActionKind.Move) || disk.Status != FileOperationStatus.Succeeded)
            throw new InvalidOperationException("请先核对关联磁盘操作并确认成功；本次不会重做复制或移动。");
        if (NormalizeFolderMappingPath(disk.SourcePath) != NormalizeFolderMappingPath(intent.Classification.SourcePath)) throw new InvalidDataException("分类意图与关联磁盘来源不一致，不能恢复。");
        if (disk.ResultFileId.Length == 0) throw new InvalidOperationException("关联磁盘操作缺少目标文件身份，请先核对磁盘结果。");
        ManagedFile? file = Catalog.FindFile(disk.ResultFileId);
        if (file is null || !file.IsManaged) throw new InvalidOperationException("目标文件身份不存在或已移除收纳，未恢复分类，也不会重新收纳。");
        FileOperationRecord result = classificationRecord with { FileId = file.Id, ResultFileId = file.Id, Status = FileOperationStatus.Running, UpdatedUtc = DateTimeOffset.UtcNow };
        Catalog.AppendOperation(result);
        try
        {
            resolver ??= new FolderCollectionResolver(Store, Catalog);
            string description = resolver.ConfirmFileClassification(file.Id, intent.Classification);
            result = result with { Status = FileOperationStatus.Succeeded, Message = description, UpdatedUtc = DateTimeOffset.UtcNow };
        }
        catch (Exception exception) when (IsExpectedFolderClassificationException(exception))
        {
            result = result with { Status = FileOperationStatus.Failed, Message = "目录归类失败；磁盘操作已完成，已完成的集合关系保留。可从本记录补齐归类。原因：" + exception.Message, UpdatedUtc = DateTimeOffset.UtcNow };
        }
        Catalog.AppendOperation(result);
        if (updateDiskReceipt)
            Catalog.AppendOperation(disk with { Message = result.Status == FileOperationStatus.Succeeded ? "磁盘操作已完成；" + result.Message : "磁盘操作已完成，按文件夹归类未完成：" + result.Message, UpdatedUtc = DateTimeOffset.UtcNow });
        return result;
    }

    private void CancelPendingFolderClassificationIntents(FileOperationPlan plan)
    {
        foreach (FileOperationStep step in plan.Steps)
        {
            FileOperationRecord? classification = Catalog.FindOperation(step.Id + ":folder");
            if (classification?.Kind != FileActionKind.ClassifyFolder || classification.Status != FileOperationStatus.Running) continue;
            FileOperationRecord? disk = Catalog.FindOperation(step.Id);
            FileOperationStatus status = disk is null ? FileOperationStatus.Cancelled : ClassificationStatusWithoutExecution(disk.Status);
            Catalog.AppendOperation(classification with { Status = status,
                Message = status == FileOperationStatus.NeedsReview ? "任务已取消，但磁盘已有执行记录；请先核对磁盘，再显式补齐目录归类。" : "任务已取消，未执行本项目录归类。", UpdatedUtc = DateTimeOffset.UtcNow });
        }
    }

    private static FileOperationStatus ClassificationStatusWithoutExecution(FileOperationStatus diskStatus) => diskStatus switch
    {
        FileOperationStatus.Cancelled => FileOperationStatus.Cancelled,
        FileOperationStatus.Failed or FileOperationStatus.Skipped or FileOperationStatus.Undone => FileOperationStatus.Skipped,
        _ => FileOperationStatus.NeedsReview
    };

    private static Dictionary<string, FileIntakeFolderClassification> BuildFolderClassificationMap(IEnumerable<FileIntakeFolderClassification> classifications)
    {
        Dictionary<string, FileIntakeFolderClassification> classificationDictionary = new(StringComparer.OrdinalIgnoreCase);
        foreach (FileIntakeFolderClassification classification in classifications)
        {
            ValidateFolderClassification(classification);
            string key = NormalizeFolderMappingPath(classification.SourcePath);
            if (!classificationDictionary.TryAdd(key, classification)) throw new InvalidDataException("目录归类预览包含重复来源，请重新生成预览。");
        }
        return classificationDictionary;
    }

    private static void ValidateFolderClassification(FileIntakeFolderClassification classification)
    {
        if (!Path.IsPathFullyQualified(classification.SourcePath) || !Path.IsPathFullyQualified(classification.SelectedDirectory) || !Path.IsPathFullyQualified(classification.DirectoryPath))
            throw new InvalidDataException("目录归类依据必须包含完整来源路径，请重新预览。");
        if (!FilePathPolicy.IsPathWithin(classification.DirectoryPath, classification.SelectedDirectory) ||
            !string.Equals(NormalizeFolderMappingPath(Path.GetDirectoryName(classification.SourcePath)!), NormalizeFolderMappingPath(classification.DirectoryPath), StringComparison.Ordinal))
            throw new InvalidDataException("文件不在预览说明的目录范围内，请重新预览。");
    }

    private static string NormalizeFolderMappingPath(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)).ToUpperInvariant();

    private static bool IsExpectedFolderClassificationException(Exception exception) => IsExpectedIntakeException(exception) || exception is DbException or JsonException or InvalidOperationException;

    /// <summary>一次收纳共用目录映射，集合只按目录身份复用，不按同名手工集合猜测。</summary>
    private sealed class FolderCollectionResolver
    {
        private readonly DataStore _store;
        private readonly FileCatalog _catalog;
        private readonly Dictionary<string, string> _collectionIdDictionaryByDirectory;
        private readonly Dictionary<string, FileCollection> _collectionDictionaryById;

        public FolderCollectionResolver(DataStore store, FileCatalog catalog)
        {
            _store = store;
            _catalog = catalog;
            _collectionIdDictionaryByDirectory = new Dictionary<string, string>(store.GetSetting(FolderCollectionMappingSetting, new Dictionary<string, string>()), StringComparer.OrdinalIgnoreCase);
            _collectionDictionaryById = catalog.LoadCollections().ToDictionary(collection => collection.Id);
        }

        public string ConfirmFileClassification(string fileId, FileIntakeFolderClassification classification)
        {
            ValidateFolderClassification(classification);
            ManagedFile file = _catalog.FindFile(fileId) ?? throw new InvalidDataException("待归类的文件身份不存在。");
            if (!file.IsManaged) throw new InvalidOperationException("文件已取消收纳，未继续修改归类。");
            FileCollection root = ResolveDirectoryCollection(classification.SelectedDirectory, GetIntakeDirectoryName(classification.SelectedDirectory));
            if (NormalizeFolderMappingPath(classification.DirectoryPath) == NormalizeFolderMappingPath(classification.SelectedDirectory))
            {
                _catalog.ConfirmCollection(fileId, root.Id);
                return $"已归入“{root.Name}”并结束待整理，关联事项状态保持不变。";
            }
            string relative = Path.GetRelativePath(classification.SelectedDirectory, classification.DirectoryPath);
            string relativeName = string.Join(" / ", relative.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries));
            FileCollection child = ResolveDirectoryCollection(classification.DirectoryPath, root.Name + " / " + relativeName);
            _catalog.SetCollection(fileId, root.Id, true);
            _catalog.ConfirmCollection(fileId, child.Id);
            return $"已归入“{root.Name}”及“{child.Name}”并结束待整理，关联事项状态保持不变。";
        }

        private FileCollection ResolveDirectoryCollection(string directory, string displayName)
        {
            string key = NormalizeFolderMappingPath(directory);
            if (_collectionIdDictionaryByDirectory.TryGetValue(key, out string? collectionId) && _collectionDictionaryById.TryGetValue(collectionId, out FileCollection? collection)) return collection;
            IReadOnlyList<FileCollection> currentCollections = _catalog.LoadCollections();
            HashSet<string> occupiedNameSet = new(currentCollections.Select(item => item.Name), StringComparer.OrdinalIgnoreCase);
            for (int number = 1; number < 100000; number++)
            {
                string suffix = number == 1 ? "" : $" ({number})";
                string name = BuildFolderCollectionName(displayName, key, suffix);
                if (occupiedNameSet.Contains(name)) continue;
                try { collection = _catalog.CreateCollection(name); }
                catch (ArgumentException) when (_catalog.LoadCollections().Any(item => string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase)))
                {
                    occupiedNameSet.Add(name);
                    continue;
                }
                _collectionIdDictionaryByDirectory[key] = collection.Id;
                _store.SetSetting(FolderCollectionMappingSetting, _collectionIdDictionaryByDirectory);
                _collectionDictionaryById[collection.Id] = collection;
                return collection;
            }
            throw new InvalidOperationException("无法为目录生成未占用的集合名称。");
        }

        private static string BuildFolderCollectionName(string displayName, string directoryKey, string suffix)
        {
            string name = new(displayName.Select(character => char.IsControl(character) ? ' ' : character).ToArray());
            name = name.Trim();
            if (name.Length == 0) name = "文件夹";
            int available = MaximumFolderCollectionNameLength - suffix.Length;
            if (name.Length > available)
            {
                string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(directoryKey)))[..8];
                string ending = "… [" + hash + "]";
                int prefixLength = available - ending.Length;
                if (prefixLength > 0 && char.IsHighSurrogate(name[prefixLength - 1])) prefixLength--;
                name = name[..prefixLength].TrimEnd() + ending;
            }
            return name + suffix;
        }
    }
}
