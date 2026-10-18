using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace Tuantuan.Files;

internal enum FileActionKind { Move, Copy, Rename, Recycle, AddTag, AddCollection, Reference, Forget, ClassifyFolder, SmartClassify }
internal enum FileConflictPolicy { Skip, AppendNumber }
internal enum FileOperationStatus { Ready, Running, Succeeded, Failed, Skipped, Cancelled, NeedsReview, Undone }

/// <summary>预览时记录实际内容版本，执行及撤回均重新验证。</summary>
internal sealed record FileVersion(long Size, DateTimeOffset ModifiedUtc, string Sha256);

internal sealed record FileRenameOptions
{
    public string Prefix { get; init; } = "";
    public string Suffix { get; init; } = "";
    public string ReplaceFrom { get; init; } = "";
    public string ReplaceTo { get; init; } = "";
    public string BaseName { get; init; } = "";
    public bool IncludeNumber { get; init; }
    public int NumberStart { get; init; } = 1;
    public int NumberWidth { get; init; } = 3;
    public string DatePattern { get; init; } = "";
    public string SortBy { get; init; } = "name";
    public bool Descending { get; init; }
    public bool PreserveExtension { get; init; } = true;
}

internal sealed record FileOperationStep
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public string FileId { get; init; } = "";
    public string SourcePath { get; init; } = "";
    public string TargetPath { get; init; } = "";
    public string TargetValue { get; init; } = "";
    public FileActionKind Kind { get; init; }
    public string RuleId { get; init; } = "";
    public string RuleName { get; init; } = "";
    public string RuleFingerprint { get; init; } = "";
    public FileVersion? SourceVersion { get; init; }
    public FileConflictPolicy ConflictPolicy { get; init; }
    public bool IsExcluded { get; set; }
    public FileOperationStatus Status { get; set; } = FileOperationStatus.Ready;
    public string Message { get; set; } = "";
}

internal sealed record FileOperationPlan
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public DateTimeOffset CreatedUtc { get; init; } = DateTimeOffset.UtcNow;
    public string Scope { get; init; } = "所选文件";
    public bool IsAutomatic { get; init; }
    public List<FileOperationStep> Steps { get; init; } = [];
    /// <summary>收纳预览携带原始目录归类依据；仅成功目标身份使用，旧计划默认没有目录归类。</summary>
    public IReadOnlyList<FileIntakeFolderClassification> FolderClassifications { get; init; } = [];
}

internal sealed record FileOperationProgress(int Completed, int Total, string CurrentPath);

/// <summary>先提交 Running 再操作磁盘；未完成记录重启后必须核对，不自动重放。</summary>
internal sealed record FileOperationRecord
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public string BatchId { get; init; } = "";
    public string FileId { get; init; } = "";
    public string ResultFileId { get; init; } = "";
    public string RuleId { get; init; } = "";
    public string RuleFingerprint { get; init; } = "";
    public string SourcePath { get; init; } = "";
    public string TargetPath { get; init; } = "";
    public string TargetValue { get; init; } = "";
    public FileActionKind Kind { get; init; }
    public FileOperationStatus Status { get; init; }
    public string Message { get; init; } = "";
    public DateTimeOffset UpdatedUtc { get; init; } = DateTimeOffset.UtcNow;
    public FileVersion? SourceVersion { get; init; }
    public FileVersion? TargetVersion { get; init; }
    public string? UndoOf { get; init; }
    public bool CanUndo => Status == FileOperationStatus.Succeeded && Kind is FileActionKind.Move or FileActionKind.Rename;
}

/// <summary>受预览约束的磁盘操作。任何目标冲突都不覆盖，回收失败不降级为永久删除。</summary>
internal sealed class FileOperationService(FileCatalog catalog)
{
    private const int CopyBufferSize = 128 * 1024;
    private readonly SemaphoreSlim _executionSemaphore = new(1, 1);

    #region 预览与执行

    public async Task<FileOperationPlan> PreviewAsync(IEnumerable<ManagedFile> files, FileActionKind kind, string? targetDirectory = null, FileConflictPolicy conflict = FileConflictPolicy.Skip, FileRenameOptions? rename = null, CancellationToken cancellationToken = default, bool automatic = false, Func<CancellationToken, Task>? beforeStep = null)
    {
        List<ManagedFile> fileList = files.DistinctBy(file => file.Id).ToList();
        if (rename != null) fileList = SortRenameFiles(fileList, rename);
        FileOperationPlan plan = new() { Scope = $"明确选择的 {fileList.Count} 份文件", IsAutomatic = automatic };
        HashSet<string> targetPathSet = new(StringComparer.OrdinalIgnoreCase);
        for (int index = 0; index < fileList.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (beforeStep != null) await beforeStep(cancellationToken);
            ManagedFile file = fileList[index];
            FileOperationStep step = new() { FileId = file.Id, Kind = kind, SourcePath = file.Path, ConflictPolicy = conflict };
            try
            {
                if (kind is FileActionKind.AddCollection or FileActionKind.AddTag)
                {
                    if (automatic) ValidateSourcePermission(file, true);
                    plan.Steps.Add(step);
                    continue;
                }
                ValidateSourcePermission(file, automatic);
                FileVersion version = await CaptureVersionAsync(file.Path, cancellationToken);
                if (version.Size != file.Size || version.ModifiedUtc != file.ModifiedUtc) throw new IOException("文件已变化，请先刷新目录或重新收纳，再生成预览。");
                string targetPath = "";
                if (kind is FileActionKind.Move or FileActionKind.Copy)
                {
                    if (string.IsNullOrWhiteSpace(targetDirectory) || !Path.IsPathFullyQualified(targetDirectory)) throw new IOException("请选择完整目标目录。");
                    ValidateSafePath(targetDirectory);
                    targetPath = Path.Combine(Path.GetFullPath(targetDirectory), file.Name);
                }
                else if (kind == FileActionKind.Rename)
                {
                    if (rename == null) throw new IOException("请填写命名规则。");
                    targetPath = Path.Combine(Path.GetDirectoryName(file.Path)!, BuildRename(file, rename, index));
                }
                if (targetPath.Length > 0)
                {
                    if (string.Equals(file.Path, targetPath, StringComparison.OrdinalIgnoreCase)) throw new IOException("目标与原文件相同，无需执行。");
                    targetPath = ResolveTargetPath(targetPath, conflict, targetPathSet);
                    targetPathSet.Add(targetPath);
                }
                step = step with { TargetPath = targetPath, SourceVersion = version };
            }
            catch (Exception exception) when (IsExpectedFileException(exception))
            {
                step.Status = FileOperationStatus.Skipped;
                step.Message = exception.Message;
            }
            plan.Steps.Add(step);
        }
        return plan;
    }

    /// <summary>合并规则计划后复查批次内部目标，不能产生两次覆盖或循环移动。</summary>
    public void ResolvePlanConflicts(FileOperationPlan plan)
    {
        HashSet<string> targetPathSet = new(StringComparer.OrdinalIgnoreCase);
        HashSet<string> diskSourceIdSet = [];
        for (int index = 0; index < plan.Steps.Count; index++)
        {
            FileOperationStep step = plan.Steps[index];
            if (step.Status != FileOperationStatus.Ready || step.TargetPath.Length == 0) continue;
            try
            {
                if (!diskSourceIdSet.Add(step.FileId)) throw new IOException("同一文件已有磁盘动作；请重新计算规则优先级。");
                string target = ResolveTargetPath(step.TargetPath, step.ConflictPolicy, targetPathSet);
                targetPathSet.Add(target);
                plan.Steps[index] = step with { TargetPath = target };
            }
            catch (IOException exception)
            {
                step.Status = FileOperationStatus.Skipped;
                step.Message = exception.Message;
            }
        }
    }

    /// <summary>逐步骤执行并立即持久记录；取消只停止后续步骤，不撤销已完成动作。</summary>
    public async Task<IReadOnlyList<FileOperationRecord>> ExecuteAsync(FileOperationPlan plan, IProgress<FileOperationProgress>? progress = null, CancellationToken cancellationToken = default, Func<CancellationToken, Task>? beforeStep = null)
    {
        await _executionSemaphore.WaitAsync(cancellationToken);
        try
        {
            List<FileOperationRecord> recordList = [];
            HashSet<string> blockedFileIdSet = [];
            Dictionary<string, string> effectiveFileIdDictionary = [];
            foreach (FileOperationStep step in plan.Steps)
            {
                if (beforeStep != null && !cancellationToken.IsCancellationRequested)
                {
                    try { await beforeStep(cancellationToken); }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { /* 后续项目将记录为取消。 */ }
                }
                FileOperationRecord record = new() { Id = step.Id, BatchId = plan.Id, FileId = step.FileId, SourcePath = step.SourcePath, TargetPath = step.TargetPath, Kind = step.Kind, SourceVersion = step.SourceVersion, RuleId = step.RuleId, RuleFingerprint = step.RuleFingerprint, TargetValue = step.TargetValue };
                FileOperationRecord? existing = FindOperation(step.Id);
                if (existing != null)
                {
                    recordList.Add(existing);
                    if (existing.Status != FileOperationStatus.Succeeded) blockedFileIdSet.Add(step.FileId);
                    if (!string.IsNullOrEmpty(existing.ResultFileId)) effectiveFileIdDictionary[step.FileId] = existing.ResultFileId;
                    continue;
                }
                if (step.IsExcluded || step.Status != FileOperationStatus.Ready || blockedFileIdSet.Contains(step.FileId))
                {
                    string message = step.Message;
                    if (step.IsExcluded) message = "已从本次计划排除";
                    else if (blockedFileIdSet.Contains(step.FileId)) message = "该文件前一步未完成，后续动作未执行";
                    record = record with { Status = FileOperationStatus.Skipped, Message = message };
                }
                else if (cancellationToken.IsCancellationRequested)
                    record = record with { Status = FileOperationStatus.Cancelled, Message = "已取消，未执行此步骤" };
                else
                {
                    bool diskMutationStarted = false;
                    try
                    {
                        string effectiveFileId = effectiveFileIdDictionary.GetValueOrDefault(step.FileId, step.FileId);
                        ManagedFile file = catalog.FindFile(effectiveFileId) ?? throw new IOException("文件管理记录已不存在。");
                        bool isMetadata = step.Kind is FileActionKind.AddCollection or FileActionKind.AddTag;
                        if (!isMetadata || plan.IsAutomatic) ValidateSourcePermission(file, plan.IsAutomatic);
                        ValidateRuleAuthorization(step, plan.IsAutomatic, file, !effectiveFileIdDictionary.ContainsKey(step.FileId));
                        if (!isMetadata && !file.Path.Equals(step.SourcePath, StringComparison.OrdinalIgnoreCase)) throw new IOException("预览后文件路径已改变，请重新预览。");
                        if ((!isMetadata || step.RuleId.Length > 0) && (step.SourceVersion == null || !VersionsEqual(await CaptureVersionAsync(file.Path, cancellationToken), step.SourceVersion))) throw new IOException("预览后文件内容或时间已改变，请重新预览。");
                        record = record with { Status = FileOperationStatus.Running, SourcePath = file.Path, FileId = file.Id };
                        catalog.AppendOperation(record);
                        switch (step.Kind)
                        {
                            case FileActionKind.Move:
                            case FileActionKind.Rename:
                            case FileActionKind.Copy:
                                ValidateSafePath(step.TargetPath);
                                if (plan.IsAutomatic && FilePathPolicy.IsProtectedForAutomatic(step.TargetPath, catalog.DataDirectory)) throw new IOException("目标位于受保护的自动整理范围，已停止此项。");
                                if (File.Exists(step.TargetPath) || Directory.Exists(step.TargetPath)) throw new IOException("预览后目标出现同名文件，本次已停止；不会覆盖。");
                                Directory.CreateDirectory(Path.GetDirectoryName(step.TargetPath)!);
                                if (step.Kind == FileActionKind.Copy || !string.Equals(Path.GetPathRoot(file.Path), Path.GetPathRoot(step.TargetPath), StringComparison.OrdinalIgnoreCase))
                                    EnsureAvailableSpace(step.TargetPath, step.SourceVersion!.Size);
                                diskMutationStarted = true;
                                await CopyVerifiedAsync(file.Path, step.TargetPath, step.SourceVersion!, step.Kind != FileActionKind.Copy, cancellationToken);
                                string resultFileId = file.Id;
                                if (step.Kind == FileActionKind.Copy)
                                {
                                    catalog.RegisterFile(step.TargetPath, inbox: file.Inbox, intakeKind: FileIntakeKind.Copy, locationId: FindTargetLocationId(step.TargetPath));
                                    resultFileId = catalog.FindByPath(step.TargetPath)?.Id ?? throw new IOException("副本已完成，但管理身份写入未完成。");
                                }
                                else catalog.UpdateFileLocation(file.Id, step.TargetPath);
                                effectiveFileIdDictionary[step.FileId] = resultFileId;
                                record = record with { ResultFileId = resultFileId, TargetVersion = await CaptureVersionAsync(step.TargetPath, CancellationToken.None) };
                                break;
                            case FileActionKind.Recycle:
                                diskMutationStarted = true;
                                await RecycleFileAsync(file.Path, step.SourceVersion!);
                                catalog.SetMissing(file.Id, true);
                                break;
                            case FileActionKind.AddCollection:
                                catalog.SetCollection(file.Id, step.TargetValue, true);
                                break;
                            case FileActionKind.AddTag:
                                catalog.SetTag(file.Id, step.TargetValue, true);
                                break;
                            default:
                                throw new IOException("不支持的文件动作。");
                        }
                        record = record with { Status = FileOperationStatus.Succeeded, Message = step.Kind == FileActionKind.Recycle ? "已移入系统回收站；可在回收站查看和恢复" : "已完成", UpdatedUtc = DateTimeOffset.UtcNow };
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        record = record with { Status = diskMutationStarted ? FileOperationStatus.NeedsReview : FileOperationStatus.Cancelled, Message = diskMutationStarted ? "取消发生在写入过程中；原件保留，请核对目标副本" : "已取消，未执行此步骤" };
                    }
                    catch (Exception exception) when (IsExpectedFileException(exception) || exception is COMException)
                    {
                        record = record with { Status = diskMutationStarted ? FileOperationStatus.NeedsReview : FileOperationStatus.Failed, Message = exception.Message, UpdatedUtc = DateTimeOffset.UtcNow };
                    }
                }
                catalog.AppendOperation(record);
                step.Status = record.Status;
                step.Message = record.Message;
                recordList.Add(record);
                if (record.Status != FileOperationStatus.Succeeded) blockedFileIdSet.Add(step.FileId);
                progress?.Report(new FileOperationProgress(recordList.Count, plan.Steps.Count, record.SourcePath));
            }
            return recordList;
        }
        finally { _executionSemaphore.Release(); }
    }

    #endregion

    #region 重试、恢复与撤回

    public async Task<IReadOnlyList<FileOperationRecord>> RetryAsync(IEnumerable<string> operationIds, CancellationToken cancellationToken = default)
    {
        FileOperationPlan plan = new() { Scope = "仅重试失败且尚未发生磁盘写入的步骤" };
        foreach (string id in operationIds.Distinct())
        {
            FileOperationRecord? record = FindOperation(id);
            if (record?.Status is not (FileOperationStatus.Failed or FileOperationStatus.Cancelled)) continue;
            if (record.Kind is FileActionKind.Reference or FileActionKind.Forget or FileActionKind.ClassifyFolder or FileActionKind.SmartClassify ||
                record.Kind is FileActionKind.AddCollection or FileActionKind.AddTag && string.IsNullOrEmpty(record.TargetValue)) continue;
            plan.Steps.Add(new FileOperationStep { FileId = record.FileId, Kind = record.Kind, SourcePath = record.SourcePath, TargetPath = record.TargetPath, SourceVersion = record.SourceVersion, RuleId = record.RuleId, RuleFingerprint = record.RuleFingerprint, TargetValue = record.TargetValue });
        }
        return await ExecuteAsync(plan, cancellationToken: cancellationToken);
    }

    /// <summary>仅应用启动时调用；崩溃前 Running 项不重新执行，先交用户核对磁盘。</summary>
    public int RecoverInterruptedOperations()
    {
        int count = 0;
        foreach (FileOperationRecord record in LoadAllOperations().Where(record => record.Status == FileOperationStatus.Running))
        {
            string message = record.Kind switch
            {
                FileActionKind.ClassifyFolder => "上次目录分类中断，磁盘操作与分类需要分别核对；确认关联磁盘操作成功后，可显式补齐归类，尚未自动重放。",
                FileActionKind.SmartClassify => "上次智能分类中断，请核对后显式补齐；若有关联移动，须先确认移动成功。尚未自动重放。",
                _ => "上次执行中断。请核对来源、目标和管理路径；尚未自动重放。"
            };
            catalog.AppendOperation(record with { Status = FileOperationStatus.NeedsReview, Message = message, UpdatedUtc = DateTimeOffset.UtcNow });
            count++;
        }
        return count;
    }

    /// <summary>仅核对中断步骤；确认已完成后补齐管理身份，不重新执行磁盘动作。</summary>
    public async Task<FileOperationRecord> ReconcileOperationAsync(string operationId, CancellationToken cancellationToken = default)
    {
        FileOperationRecord record = FindOperation(operationId) ?? throw new IOException("操作记录不存在。");
        if (record.Kind == FileActionKind.ClassifyFolder) throw new InvalidOperationException("目录归类记录不能按磁盘操作核对；请使用“补齐文件夹归类”。");
        if (record.Kind == FileActionKind.SmartClassify) throw new InvalidOperationException("智能分类记录不能按磁盘操作核对；请使用“补齐智能分类”。");
        if (record.Status != FileOperationStatus.NeedsReview || record.SourceVersion == null) return record;
        bool sourceExists = File.Exists(record.SourcePath);
        bool targetExists = record.TargetPath.Length > 0 && File.Exists(record.TargetPath);
        if (targetExists && record.Kind is FileActionKind.Move or FileActionKind.Copy or FileActionKind.Rename)
        {
            FileVersion targetVersion = await CaptureVersionAsync(record.TargetPath, cancellationToken);
            if (targetVersion.Size == record.SourceVersion.Size && targetVersion.Sha256 == record.SourceVersion.Sha256)
            {
                if (record.Kind == FileActionKind.Copy)
                {
                    ManagedFile copy = catalog.RegisterFile(record.TargetPath, intakeKind: FileIntakeKind.Copy, locationId: FindTargetLocationId(record.TargetPath));
                    record = record with { Status = FileOperationStatus.Succeeded, ResultFileId = copy.Id, TargetVersion = targetVersion, Message = "已核对完整目标副本，并补齐管理记录；未重复复制。" };
                }
                else if (!sourceExists)
                {
                    catalog.UpdateFileLocation(record.FileId, record.TargetPath);
                    record = record with { Status = FileOperationStatus.Succeeded, ResultFileId = record.FileId, TargetVersion = targetVersion, Message = "已核对移动结果，并补齐原文件身份；未重复移动。" };
                }
                else record = record with { Message = "来源和完整目标均存在；保留两份文件，请确认应保留的位置。" };
            }
            else record = record with { Message = "目标内容未通过原版本校验；未删除或覆盖任何文件，请核对不完整目标。" };
        }
        else if (sourceExists)
        {
            FileVersion sourceVersion = await CaptureVersionAsync(record.SourcePath, cancellationToken);
            if (VersionsEqual(sourceVersion, record.SourceVersion) && !targetExists)
                record = record with { Status = FileOperationStatus.Failed, Message = "已核对原文件完整、目标未创建；可以重试未完成步骤。" };
        }
        else record = record with { Message = "原位置不可访问；无法确认动作完成。回收操作请到系统回收站核对。" };
        record = record with { UpdatedUtc = DateTimeOffset.UtcNow };
        catalog.AppendOperation(record);
        return record;
    }

    /// <summary>撤回仅适用于无后续路径变化且内容仍一致的移动／改名，不覆盖原位置的新文件。</summary>
    public async Task<FileOperationRecord> UndoAsync(string operationId, CancellationToken cancellationToken = default)
    {
        FileOperationRecord original = FindOperation(operationId) ?? throw new IOException("操作记录不存在。");
        if (!original.CanUndo || original.TargetVersion == null) throw new IOException("此操作不能直接撤回；回收文件请在系统回收站恢复。");
        ManagedFile file = catalog.FindFile(original.FileId) ?? throw new IOException("文件管理记录不存在。");
        if (!file.Path.Equals(original.TargetPath, StringComparison.OrdinalIgnoreCase)) throw new IOException("文件已有后续移动或改名，请先核对后续操作。");
        if (File.Exists(original.SourcePath) || Directory.Exists(original.SourcePath)) throw new IOException("原位置已存在其他文件，无法安全撤回。");
        if (!VersionsEqual(await CaptureVersionAsync(original.TargetPath, cancellationToken), original.TargetVersion)) throw new IOException("目标文件已经变化，无法安全撤回。");
        FileOperationPlan plan = new() { Scope = "撤回指定移动／改名", Steps = [new FileOperationStep { FileId = file.Id, Kind = FileActionKind.Move, SourcePath = original.TargetPath, TargetPath = original.SourcePath, SourceVersion = original.TargetVersion }] };
        FileOperationRecord undo = (await ExecuteAsync(plan, cancellationToken: cancellationToken)).Single() with { UndoOf = operationId };
        catalog.AppendOperation(undo);
        if (undo.Status == FileOperationStatus.Succeeded) catalog.AppendOperation(original with { Status = FileOperationStatus.Undone, Message = "已安全撤回", UpdatedUtc = DateTimeOffset.UtcNow });
        return undo;
    }

    private FileOperationRecord? FindOperation(string id) => catalog.FindOperation(id);

    private string? FindTargetLocationId(string path) => catalog.LoadLocations().Where(location => FilePathPolicy.IsWithinLocation(path, location)).OrderByDescending(location => location.Path.Length).FirstOrDefault()?.Id;

    private IEnumerable<FileOperationRecord> LoadAllOperations()
    {
        const int pageSize = 200;
        for (int offset = 0; ; offset += pageSize)
        {
            IReadOnlyList<FileOperationRecord> page = catalog.LoadOperations(offset, pageSize);
            foreach (FileOperationRecord record in page) yield return record;
            if (page.Count < pageSize) yield break;
        }
    }

    #endregion

    #region 内容校验、命名及权限

    public static async Task<FileVersion> CaptureVersionAsync(string path, CancellationToken cancellationToken = default)
    {
        RejectReparsePoints(path);
        FileInfo before = new(path);
        if (!before.Exists) throw new FileNotFoundException("原文件不可访问或已失联。", path);
        if ((before.Attributes & FileAttributes.Offline) != 0) throw new IOException("仅在线文件尚未下载；请先在系统中设为本地可用。");
        long length = before.Length;
        DateTimeOffset modified = before.LastWriteTimeUtc;
        await using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.Read, CopyBufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan);
        string hash = Convert.ToHexString(await SHA256.HashDataAsync(stream, cancellationToken));
        before.Refresh();
        if (!before.Exists || before.Length != length || before.LastWriteTimeUtc != modified.UtcDateTime) throw new IOException("文件正在变化，请稍后重新预览。");
        return new FileVersion(length, modified, hash);
    }

    public static bool VersionsEqual(FileVersion left, FileVersion right) => left.Size == right.Size && left.ModifiedUtc == right.ModifiedUtc && left.Sha256 == right.Sha256;

    public static bool IsPathWithin(string path, string directory)
    {
        return FilePathPolicy.IsPathWithin(path, directory);
    }

    internal static void RejectReparsePoints(string path)
    {
        if (FilePathPolicy.HasReparsePoint(path)) throw new IOException("为避免超出授权范围，文件操作不经过目录链接或重解析点。");
    }

    private void ValidateSafePath(string path)
    {
        RejectReparsePoints(path);
        string[] protectedRoots = [Environment.GetFolderPath(Environment.SpecialFolder.Windows), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), AppContext.BaseDirectory, catalog.DataDirectory];
        if (protectedRoots.Any(root => !string.IsNullOrWhiteSpace(root) && IsPathWithin(path, root))) throw new IOException("系统、应用及团团数据目录受保护，不能执行整理操作。");
    }

    private void ValidateSourcePermission(ManagedFile file, bool automatic)
    {
        if (file.Missing || !file.IsManaged) throw new IOException("文件已失联或已取消收纳。");
        ValidateSafePath(file.Path);
        if (file.LocationId == null)
        {
            if (automatic) throw new IOException("自动整理仅允许已授权管理目录中的文件。");
            return;
        }
        FileLocation? location = catalog.LoadLocations().FirstOrDefault(location => location.Id == file.LocationId);
        if (location == null || !location.CanIndexMetadata || !FilePathPolicy.IsWithinLocation(file.Path, location)) throw new IOException("来源目录未授权或已排除此文件。");
        if (!automatic && !location.CanOrganizeManually) throw new IOException("来源目录未授权手动整理。");
        if (automatic && (!location.IsMonitoring || !location.CanAutoOrganize || DateTimeOffset.UtcNow - file.ModifiedUtc < TimeSpan.FromSeconds(5))) throw new IOException("等待稳定的新文件及有效目录自动整理授权。");
        if (automatic && (FilePathPolicy.IsProtectedForAutomatic(file.Path, catalog.DataDirectory) || FilePathPolicy.MatchesPatterns(Path.GetRelativePath(location.Path, file.Path), location.AutoExcludePatterns))) throw new IOException("文件属于受保护或排除的自动整理范围。");
        if (automatic && Path.GetExtension(file.Path).ToLowerInvariant() is ".tmp" or ".part" or ".crdownload" or ".download") throw new IOException("下载或写入尚未完成。");
    }

    private void ValidateRuleAuthorization(FileOperationStep step, bool automatic, ManagedFile file, bool checkConditions)
    {
        if (step.RuleId.Length == 0)
        {
            if (automatic) throw new IOException("自动动作缺少规则授权。");
            return;
        }
        FileRule? rule = catalog.LoadRules().FirstOrDefault(rule => rule.Id == step.RuleId);
        if (rule == null || !rule.Enabled || FileRuleEngine.ComputeAuthorizationFingerprint(rule) != step.RuleFingerprint) throw new IOException("预览后规则已修改或停用，请重新预览。");
        if (automatic && !FileRuleEngine.HasCurrentAuthorization(rule)) throw new IOException("自动规则授权已关闭或范围已改变。");
        if (checkConditions && FileRuleEngine.EvaluateRule(file, rule) != FileRuleMatchState.Match) throw new IOException("规则条件已不满足或正文已过期，请重新预览。");
    }

    private static string ResolveTargetPath(string targetPath, FileConflictPolicy policy, HashSet<string> reservedPaths)
    {
        bool IsOccupied(string path) => File.Exists(path) || Directory.Exists(path) || reservedPaths.Contains(path);
        if (!IsOccupied(targetPath)) return targetPath;
        if (policy == FileConflictPolicy.Skip) throw new IOException("目标存在同名文件或本批目标重复，已跳过；可选择追加序号。");
        string directory = Path.GetDirectoryName(targetPath)!;
        string name = Path.GetFileNameWithoutExtension(targetPath);
        string extension = Path.GetExtension(targetPath);
        for (int number = 1; number < 100000; number++)
        {
            string candidate = Path.Combine(directory, $"{name} ({number}){extension}");
            if (!IsOccupied(candidate)) return candidate;
        }
        throw new IOException("无法生成空闲目标名称。");
    }

    private static List<ManagedFile> SortRenameFiles(List<ManagedFile> fileList, FileRenameOptions options)
    {
        IEnumerable<ManagedFile> ordered = options.SortBy.ToLowerInvariant() switch
        {
            "size" => fileList.OrderBy(file => file.Size).ThenBy(file => file.Path, StringComparer.OrdinalIgnoreCase),
            "modified" or "modifiedutc" => fileList.OrderBy(file => file.ModifiedUtc).ThenBy(file => file.Path, StringComparer.OrdinalIgnoreCase),
            _ => fileList.OrderBy(file => file.Name, StringComparer.OrdinalIgnoreCase).ThenBy(file => file.Path, StringComparer.OrdinalIgnoreCase)
        };
        return (options.Descending ? ordered.Reverse() : ordered).ToList();
    }

    private static string BuildRename(ManagedFile file, FileRenameOptions options, int index)
    {
        if (options.NumberStart < 0 || options.NumberWidth is < 1 or > 12) throw new ArgumentException("编号起点应非负，位数应为 1–12。");
        string extension = options.PreserveExtension ? Path.GetExtension(file.Path) : "";
        string stem = options.PreserveExtension ? Path.GetFileNameWithoutExtension(file.Path) : file.Name;
        if (options.BaseName.Length > 0) stem = options.BaseName;
        if (options.ReplaceFrom.Length > 0) stem = stem.Replace(options.ReplaceFrom, options.ReplaceTo, StringComparison.Ordinal);
        if (options.IncludeNumber) stem += (options.NumberStart + index).ToString("D" + options.NumberWidth, CultureInfo.InvariantCulture);
        if (options.DatePattern.Length > 0) stem += file.ModifiedUtc.ToLocalTime().ToString(options.DatePattern, CultureInfo.InvariantCulture);
        string name = options.Prefix + stem + options.Suffix + extension;
        if (string.IsNullOrWhiteSpace(name) || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.EndsWith(' ') || name.EndsWith('.') || name is "." or "..") throw new ArgumentException("新名称包含 Windows 不允许的字符或空名称。");
        string deviceName = Path.GetFileNameWithoutExtension(name).ToUpperInvariant();
        if (deviceName is "CON" or "PRN" or "AUX" or "NUL" || (deviceName.Length == 4 && (deviceName.StartsWith("COM") || deviceName.StartsWith("LPT")) && char.IsDigit(deviceName[3]))) throw new ArgumentException("新名称不能使用 Windows 保留设备名。");
        return name;
    }

    private static bool IsExpectedFileException(Exception exception) => exception is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or NotSupportedException or System.Security.SecurityException or System.Data.Common.DbException;

    private static void EnsureAvailableSpace(string targetPath, long size)
    {
        string? root = Path.GetPathRoot(targetPath);
        if (string.IsNullOrEmpty(root) || root.StartsWith("\\\\", StringComparison.Ordinal)) return;
        DriveInfo drive = new(root);
        if (!drive.IsReady) throw new IOException("目标磁盘当前不可用。");
        if (drive.AvailableFreeSpace < size) throw new IOException("目标磁盘空间不足。");
    }

    /// <summary>目标保持独占写锁直至验证完成。移动通过源句柄删除，避免跨盘写入失败后丢失原件。</summary>
    private static async Task CopyVerifiedAsync(string sourcePath, string targetPath, FileVersion expectedVersion, bool removeSource, CancellationToken cancellationToken)
    {
        using SafeFileHandle sourceHandle = NativeFileOperations.OpenSourceHandle(sourcePath, removeSource);
        await using FileStream source = new(sourceHandle, FileAccess.Read, CopyBufferSize, isAsync: false);
        string sourceHash = Convert.ToHexString(await SHA256.HashDataAsync(source, cancellationToken));
        if (source.Length != expectedVersion.Size || sourceHash != expectedVersion.Sha256 || File.GetLastWriteTimeUtc(sourcePath) != expectedVersion.ModifiedUtc.UtcDateTime) throw new IOException("执行前源文件版本已改变。");
        source.Position = 0;
        if (removeSource && string.Equals(Path.GetPathRoot(sourcePath), Path.GetPathRoot(targetPath), StringComparison.OrdinalIgnoreCase))
        {
            cancellationToken.ThrowIfCancellationRequested();
            NativeFileOperations.RenameSourceHandle(sourceHandle, targetPath);
            return;
        }
        if ((File.GetAttributes(sourcePath) & FileAttributes.Encrypted) != 0 || NativeFileOperations.HasAdditionalStreams(sourcePath))
            throw new IOException("此文件包含加密属性或额外数据流。为保留全部内容，本次复制或跨盘移动已停止；请使用系统资源管理器处理。");
        await using FileStream target = new(targetPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read, CopyBufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan);
        await source.CopyToAsync(target, CopyBufferSize, cancellationToken);
        await target.FlushAsync(cancellationToken);
        target.Flush(flushToDisk: true);
        target.Position = 0;
        string targetHash = Convert.ToHexString(await SHA256.HashDataAsync(target, cancellationToken));
        if (target.Length != expectedVersion.Size || targetHash != expectedVersion.Sha256) throw new IOException("目标内容校验失败，原文件已保留；目标需人工核对。");
        cancellationToken.ThrowIfCancellationRequested();
        File.SetLastWriteTimeUtc(target.SafeFileHandle, expectedVersion.ModifiedUtc.UtcDateTime);
        if (removeSource) NativeFileOperations.DeleteSourceOnClose(sourceHandle);
    }

    #endregion

    #region 系统回收站

    /// <summary>只请求系统回收站语义。系统不支持回收时返回错误，不使用永久删除后备路径。</summary>
    internal static Task RecycleFileAsync(string path, FileVersion expectedVersion)
    {
        TaskCompletionSource completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Thread thread = new(() =>
        {
            try { NativeFileOperations.Recycle(path, expectedVersion); completion.SetResult(); }
            catch (Exception exception) { completion.SetException(exception); }
        }) { IsBackground = true, Name = "Tuantuan.Recycle" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completion.Task;
    }

    private static class NativeFileOperations
    {
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeFileHandle CreateFile(string path, uint access, uint share, IntPtr security, uint creation, uint attributes, IntPtr template);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetFileInformationByHandle(SafeFileHandle handle, int informationClass, ref FileDisposition information, uint size);

        [DllImport("kernel32.dll", EntryPoint = "SetFileInformationByHandle", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetRenameInformation(SafeFileHandle handle, int informationClass, IntPtr information, uint size);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr FindFirstStreamW(string path, int level, out StreamData stream, uint flags);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool FindNextStreamW(IntPtr handle, out StreamData stream);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool FindClose(IntPtr handle);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
        private static extern int SHCreateItemFromParsingName(string path, IntPtr context, ref Guid itemId, [MarshalAs(UnmanagedType.Interface)] out IShellItem item);

        [StructLayout(LayoutKind.Sequential)]
        private struct FileDisposition { [MarshalAs(UnmanagedType.Bool)] public bool DeleteFile; }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct StreamData { public long StreamSize; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 296)] public string StreamName; }

        public static bool HasAdditionalStreams(string path)
        {
            IntPtr handle = FindFirstStreamW(path, 0, out StreamData stream, 0);
            if (handle == new IntPtr(-1))
            {
                int error = Marshal.GetLastWin32Error();
                if (error is 38 or 1 or 50) return false;
                throw new IOException("无法确认文件额外数据流，已停止复制。", new System.ComponentModel.Win32Exception(error));
            }
            try
            {
                do { if (stream.StreamName != "::$DATA") return true; }
                while (FindNextStreamW(handle, out stream));
                int error = Marshal.GetLastWin32Error();
                if (error != 38) throw new IOException("读取文件额外数据流状态失败。", new System.ComponentModel.Win32Exception(error));
                return false;
            }
            finally { FindClose(handle); }
        }

        public static void RenameSourceHandle(SafeFileHandle handle, string targetPath)
        {
            byte[] name = System.Text.Encoding.Unicode.GetBytes(Path.GetFullPath(targetPath));
            int rootOffset = IntPtr.Size;
            int lengthOffset = rootOffset + IntPtr.Size;
            int nameOffset = lengthOffset + sizeof(uint);
            int bufferSize = nameOffset + name.Length + sizeof(char);
            IntPtr buffer = Marshal.AllocHGlobal(bufferSize);
            try
            {
                // Win32 路径转换会读取 UTF-16 终止符；长度字段仍不包含终止符。
                for (int index = 0; index < bufferSize; index++) Marshal.WriteByte(buffer, index, 0);
                Marshal.WriteInt32(buffer, lengthOffset, name.Length);
                Marshal.Copy(name, 0, IntPtr.Add(buffer, nameOffset), name.Length);
                if (!SetRenameInformation(handle, 3, buffer, (uint)bufferSize)) throw new IOException("移动或改名未完成；目标冲突或源文件被占用。", new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error()));
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }

        public static SafeFileHandle OpenSourceHandle(string path, bool deleteAccess)
        {
            SafeFileHandle handle = CreateFile(path, 0x80000000u | (deleteAccess ? 0x00010000u : 0), 1, IntPtr.Zero, 3, 0x08000000, IntPtr.Zero);
            if (handle.IsInvalid)
            {
                int error = Marshal.GetLastWin32Error();
                handle.Dispose();
                throw new IOException("文件被占用、只读或没有所需权限。", new System.ComponentModel.Win32Exception(error));
            }
            return handle;
        }

        public static void DeleteSourceOnClose(SafeFileHandle handle)
        {
            FileDisposition disposition = new() { DeleteFile = true };
            if (!SetFileInformationByHandle(handle, 4, ref disposition, (uint)Marshal.SizeOf<FileDisposition>())) throw new IOException("目标已完成校验，但无法移除源文件；两份文件均保留，请核对。", new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error()));
        }

        public static void Recycle(string path, FileVersion expectedVersion)
        {
            // 除回收标志外，在 PreDeleteItem 拒绝无回收能力的 shell 动作，绝不默许永久删除后备路径。
            const uint flags = 0x00000004 | 0x00000010 | 0x00000400 | 0x00080000 | 0x00100000;
            Type operationType = Type.GetTypeFromCLSID(new Guid("3AD05575-8857-4850-9277-11B85BDB8E09"), throwOnError: true)!;
            object instance = Activator.CreateInstance(operationType)!;
            IShellItem? shellItem = null;
            try
            {
                IFileOperation operation = (IFileOperation)instance;
                Marshal.ThrowExceptionForHR(operation.SetOperationFlags(flags));
                Guid shellItemId = new("43826D1E-E718-42EE-BC55-A1E261C37BFE");
                Marshal.ThrowExceptionForHR(SHCreateItemFromParsingName(path, IntPtr.Zero, ref shellItemId, out shellItem));
                RecycleProgressSink sink = new(path, expectedVersion);
                Marshal.ThrowExceptionForHR(operation.DeleteItem(shellItem, sink));
                Marshal.ThrowExceptionForHR(operation.PerformOperations());
                Marshal.ThrowExceptionForHR(operation.GetAnyOperationsAborted(out bool aborted));
                if (sink.Error.Length > 0) throw new IOException(sink.Error);
                if (aborted || !sink.Completed || File.Exists(path)) throw new IOException("系统未完成回收；文件保留。请检查回收站支持、权限或占用。");
            }
            finally
            {
                if (shellItem != null) Marshal.ReleaseComObject(shellItem);
                Marshal.ReleaseComObject(instance);
            }
        }

        [ComImport, Guid("947AAB5F-0A5C-4C13-B4D6-4BF7836FC9F8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IFileOperation
        {
            [PreserveSig] int Advise(IntPtr sink, out uint cookie);
            [PreserveSig] int Unadvise(uint cookie);
            [PreserveSig] int SetOperationFlags(uint flags);
            [PreserveSig] int SetProgressMessage([MarshalAs(UnmanagedType.LPWStr)] string message);
            [PreserveSig] int SetProgressDialog(IntPtr dialog);
            [PreserveSig] int SetProperties(IntPtr properties);
            [PreserveSig] int SetOwnerWindow(uint owner);
            [PreserveSig] int ApplyPropertiesToItem(IntPtr item);
            [PreserveSig] int ApplyPropertiesToItems(IntPtr items);
            [PreserveSig] int RenameItem(IntPtr item, [MarshalAs(UnmanagedType.LPWStr)] string name, IntPtr sink);
            [PreserveSig] int RenameItems(IntPtr items, [MarshalAs(UnmanagedType.LPWStr)] string name);
            [PreserveSig] int MoveItem(IntPtr item, IntPtr folder, [MarshalAs(UnmanagedType.LPWStr)] string name, IntPtr sink);
            [PreserveSig] int MoveItems(IntPtr items, IntPtr folder);
            [PreserveSig] int CopyItem(IntPtr item, IntPtr folder, [MarshalAs(UnmanagedType.LPWStr)] string name, IntPtr sink);
            [PreserveSig] int CopyItems(IntPtr items, IntPtr folder);
            [PreserveSig] int DeleteItem([MarshalAs(UnmanagedType.Interface)] IShellItem item, [MarshalAs(UnmanagedType.Interface)] IFileOperationProgressSink sink);
            [PreserveSig] int DeleteItems(IntPtr items);
            [PreserveSig] int NewItem(IntPtr folder, uint attributes, [MarshalAs(UnmanagedType.LPWStr)] string name, [MarshalAs(UnmanagedType.LPWStr)] string template, IntPtr sink);
            [PreserveSig] int PerformOperations();
            [PreserveSig] int GetAnyOperationsAborted([MarshalAs(UnmanagedType.Bool)] out bool aborted);
        }

        [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellItem
        {
            [PreserveSig] int BindToHandler(IntPtr context, ref Guid handler, ref Guid interfaceId, out IntPtr result);
            [PreserveSig] int GetParent([MarshalAs(UnmanagedType.Interface)] out IShellItem parent);
            [PreserveSig] int GetDisplayName(uint nameKind, out IntPtr name);
            [PreserveSig] int GetAttributes(uint mask, out uint attributes);
            [PreserveSig] int Compare([MarshalAs(UnmanagedType.Interface)] IShellItem other, uint hint, out int order);
        }

        [ComVisible(true), Guid("04B0F1A7-9490-44BC-96E1-4296A31252E2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IFileOperationProgressSink
        {
            [PreserveSig] int StartOperations();
            [PreserveSig] int FinishOperations(int result);
            [PreserveSig] int PreRenameItem(uint flags, IntPtr item, [MarshalAs(UnmanagedType.LPWStr)] string name);
            [PreserveSig] int PostRenameItem(uint flags, IntPtr item, [MarshalAs(UnmanagedType.LPWStr)] string name, int result, IntPtr created);
            [PreserveSig] int PreMoveItem(uint flags, IntPtr item, IntPtr folder, [MarshalAs(UnmanagedType.LPWStr)] string name);
            [PreserveSig] int PostMoveItem(uint flags, IntPtr item, IntPtr folder, [MarshalAs(UnmanagedType.LPWStr)] string name, int result, IntPtr created);
            [PreserveSig] int PreCopyItem(uint flags, IntPtr item, IntPtr folder, [MarshalAs(UnmanagedType.LPWStr)] string name);
            [PreserveSig] int PostCopyItem(uint flags, IntPtr item, IntPtr folder, [MarshalAs(UnmanagedType.LPWStr)] string name, int result, IntPtr created);
            [PreserveSig] int PreDeleteItem(uint flags, IntPtr item);
            [PreserveSig] int PostDeleteItem(uint flags, IntPtr item, int result, IntPtr created);
            [PreserveSig] int PreNewItem(uint flags, IntPtr folder, [MarshalAs(UnmanagedType.LPWStr)] string name);
            [PreserveSig] int PostNewItem(uint flags, IntPtr folder, [MarshalAs(UnmanagedType.LPWStr)] string name, [MarshalAs(UnmanagedType.LPWStr)] string template, uint attributes, int result, IntPtr created);
            [PreserveSig] int UpdateProgress(uint total, uint completed);
            [PreserveSig] int ResetTimer();
            [PreserveSig] int PauseTimer();
            [PreserveSig] int ResumeTimer();
        }

        [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
        private sealed class RecycleProgressSink(string path, FileVersion expectedVersion) : IFileOperationProgressSink
        {
            private const int AbortOperation = unchecked((int)0x80004004);
            public string Error { get; private set; } = "";
            public bool Completed { get; private set; }
            public int PreDeleteItem(uint flags, IntPtr item)
            {
                if ((flags & 0x80) == 0)
                {
                    Error = "系统回收站不支持此文件；已阻止永久删除，原文件保留。";
                    return AbortOperation;
                }
                try
                {
                    RejectReparsePoints(path);
                    using FileStream source = new(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                    string hash = Convert.ToHexString(SHA256.HashData(source));
                    if (source.Length != expectedVersion.Size || hash != expectedVersion.Sha256 || File.GetLastWriteTimeUtc(path) != expectedVersion.ModifiedUtc.UtcDateTime)
                    {
                        Error = "回收前文件版本已改变，已停止本份回收。";
                        return AbortOperation;
                    }
                    return 0;
                }
                catch (Exception exception) when (IsExpectedFileException(exception)) { Error = exception.Message; return AbortOperation; }
            }
            public int PostDeleteItem(uint flags, IntPtr item, int result, IntPtr created)
            {
                Completed = result >= 0;
                if (result < 0) Error = "系统回收未完成（0x" + result.ToString("X8", CultureInfo.InvariantCulture) + "），请核对原文件。";
                return 0;
            }
            public int StartOperations() => 0;
            public int FinishOperations(int result) => 0;
            public int PreRenameItem(uint flags, IntPtr item, string name) => AbortOperation;
            public int PostRenameItem(uint flags, IntPtr item, string name, int result, IntPtr created) => 0;
            public int PreMoveItem(uint flags, IntPtr item, IntPtr folder, string name) => 0;
            public int PostMoveItem(uint flags, IntPtr item, IntPtr folder, string name, int result, IntPtr created) => 0;
            public int PreCopyItem(uint flags, IntPtr item, IntPtr folder, string name) => AbortOperation;
            public int PostCopyItem(uint flags, IntPtr item, IntPtr folder, string name, int result, IntPtr created) => 0;
            public int PreNewItem(uint flags, IntPtr folder, string name) => AbortOperation;
            public int PostNewItem(uint flags, IntPtr folder, string name, string template, uint attributes, int result, IntPtr created) => 0;
            public int UpdateProgress(uint total, uint completed) => 0;
            public int ResetTimer() => 0;
            public int PauseTimer() => 0;
            public int ResumeTimer() => 0;
        }
    }

    #endregion
}
