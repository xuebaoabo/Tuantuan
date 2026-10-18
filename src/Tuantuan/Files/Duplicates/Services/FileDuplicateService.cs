using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace Tuantuan.Files;

internal sealed record FileDuplicateMember
{
    public required ManagedFile File { get; init; }
    public required FileVersion Version { get; init; }
    public string DirectoryIdentity { get; init; } = "普通管理位置";
    public bool RecommendedKeep { get; init; }
    public string Recommendation { get; init; } = "没有足够依据推荐；请自行决定";
    public bool SelectedForRecycle { get; set; }
    public string Error { get; set; } = "";
}

internal sealed record FileDuplicateGroup
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public string Sha256 { get; init; } = "";
    public long FileSize { get; init; }
    public List<FileDuplicateMember> Members { get; init; } = [];
    public int SelectedCount => Members.Count(member => member.SelectedForRecycle);
    public long SelectedBytes => Members.Where(member => member.SelectedForRecycle).Sum(member => member.Version.Size);
}

/// <summary>先按实际大小筛选，再计算 SHA-256；回收时保持保留副本可读锁并重新逐字节比较。</summary>
internal sealed class FileDuplicateService(FileCatalog catalog, FileOperationService operations)
{
    private const int ComparisonBufferSize = 128 * 1024;
    private readonly SemaphoreSlim _scanSemaphore = new(1, 1);
    private TaskCompletionSource? _resumeSource;
    private readonly List<string> _errorList = [];

    public bool IsPaused => _resumeSource != null;
    public bool IsScanComplete { get; private set; }
    public IReadOnlyList<string> ScanErrors => _errorList;
    public IReadOnlyList<FileDuplicateGroup> CurrentGroups { get; private set; } = [];

    /// <summary>暂停发生在下一份文件读取前；已在读取的文件允许完成当前读取。</summary>
    public void Pause() => Interlocked.CompareExchange(ref _resumeSource, new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously), null);
    public void Resume() => Interlocked.Exchange(ref _resumeSource, null)?.TrySetResult();

    /// <summary>仅检查调用方明确给定范围。取消后返回已检查部分并将 IsScanComplete 保持 false。</summary>
    public async Task<IReadOnlyList<FileDuplicateGroup>> ScanAsync(IEnumerable<ManagedFile> files, IProgress<FileOperationProgress>? progress = null, CancellationToken cancellationToken = default, Func<CancellationToken, Task>? beforeStep = null)
    {
        await _scanSemaphore.WaitAsync(cancellationToken);
        try
        {
            IsScanComplete = false;
            _errorList.Clear();
            List<FileDuplicateGroup> groupList = [];
            CurrentGroups = groupList;
            List<(ManagedFile File, long Size)> candidateList = [];
            foreach (ManagedFile file in files.Where(file => file.IsManaged && !file.Missing).DistinctBy(file => file.Id))
            {
                try
                {
                    FileOperationService.RejectReparsePoints(file.Path);
                    FileInfo diskFile = new(file.Path);
                    if (diskFile.Exists && (diskFile.Attributes & FileAttributes.Offline) == 0) candidateList.Add((file, diskFile.Length));
                    else _errorList.Add($"{file.Path}：失联或仅在线，未读取正文");
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { _errorList.Add($"{file.Path}：{exception.Message}"); }
            }
            List<IGrouping<long, (ManagedFile File, long Size)>> sizeGroupList = candidateList.GroupBy(candidate => candidate.Size).Where(group => group.Count() > 1).ToList();
            int total = sizeGroupList.Sum(group => group.Count());
            int completed = 0;
            foreach (IGrouping<long, (ManagedFile File, long Size)> sizeGroup in sizeGroupList)
            {
                Dictionary<string, List<(ManagedFile File, FileVersion Version)>> hashDictionary = [];
                foreach ((ManagedFile file, _) in sizeGroup)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (beforeStep != null) await beforeStep(cancellationToken);
                    TaskCompletionSource? resumeSource = _resumeSource;
                    if (resumeSource != null) await resumeSource.Task.WaitAsync(cancellationToken);
                    try
                    {
                        FileVersion version = await FileOperationService.CaptureVersionAsync(file.Path, cancellationToken);
                        if (!hashDictionary.TryGetValue(version.Sha256, out List<(ManagedFile, FileVersion)>? matchingFiles))
                        {
                            matchingFiles = [];
                            hashDictionary.Add(version.Sha256, matchingFiles);
                        }
                        matchingFiles.Add((file, version));
                    }
                    catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { _errorList.Add($"{file.Path}：{exception.Message}"); }
                    progress?.Report(new FileOperationProgress(++completed, total, file.Path));
                }
                foreach (KeyValuePair<string, List<(ManagedFile File, FileVersion Version)>> hashGroup in hashDictionary.Where(group => group.Value.Count > 1))
                    groupList.Add(BuildGroup(hashGroup.Key, hashGroup.Value));
            }
            IsScanComplete = _errorList.Count == 0;
            return groupList;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return CurrentGroups;
        }
        finally { _scanSemaphore.Release(); }
    }

    /// <summary>仅当存在唯一可解释建议时选择其他无星标、无事项副本；不执行回收。</summary>
    public void ApplyRecommendations(IEnumerable<FileDuplicateGroup> groups)
    {
        foreach (FileDuplicateGroup group in groups)
        {
            if (group.Members.Count(member => member.RecommendedKeep) != 1) continue;
            foreach (FileDuplicateMember member in group.Members)
                member.SelectedForRecycle = !member.RecommendedKeep && !member.File.Starred && member.File.Links.Count == 0;
        }
    }

    /// <summary>用户已确认所选范围后调用。每组至少留一份可访问且未变化的副本，失败项留在原结果中。</summary>
    public async Task<IReadOnlyList<FileOperationRecord>> RecycleSelectedAsync(IEnumerable<FileDuplicateGroup> groups, CancellationToken cancellationToken = default, Func<CancellationToken, Task>? beforeStep = null)
    {
        List<FileOperationRecord> resultList = [];
        foreach (FileDuplicateGroup group in groups)
        {
            List<FileDuplicateMember> selectedList = group.Members.Where(member => member.SelectedForRecycle).ToList();
            if (selectedList.Count == 0) continue;
            if (selectedList.Count == group.Members.Count)
            {
                foreach (FileDuplicateMember member in selectedList) resultList.Add(RecordRejectedMember(member, "同组不能全部回收；请至少保留一份副本。"));
                continue;
            }
            FileStream? keptStream = null;
            try
            {
                foreach (FileDuplicateMember kept in group.Members.Where(member => !member.SelectedForRecycle))
                {
                    try
                    {
                        FileOperationService.RejectReparsePoints(kept.File.Path);
                        keptStream = new FileStream(kept.File.Path, FileMode.Open, FileAccess.Read, FileShare.Read, ComparisonBufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan);
                        string hash = Convert.ToHexString(await SHA256.HashDataAsync(keptStream, cancellationToken));
                        if (keptStream.Length != kept.Version.Size || hash != kept.Version.Sha256 || File.GetLastWriteTimeUtc(kept.File.Path) != kept.Version.ModifiedUtc.UtcDateTime) throw new IOException("保留副本已变化，请重新扫描。");
                        break;
                    }
                    catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                    {
                        kept.Error = exception.Message;
                        if (keptStream != null) await keptStream.DisposeAsync();
                        keptStream = null;
                    }
                }
                if (keptStream == null)
                {
                    foreach (FileDuplicateMember member in selectedList) resultList.Add(RecordRejectedMember(member, "没有可访问且内容未变化的保留副本，本组未回收。"));
                    continue;
                }
                foreach (FileDuplicateMember member in selectedList)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (beforeStep != null) await beforeStep(cancellationToken);
                    try
                    {
                        FileVersion current = await FileOperationService.CaptureVersionAsync(member.File.Path, cancellationToken);
                        if (!FileOperationService.VersionsEqual(current, member.Version)) throw new IOException("待回收副本已变化，请重新扫描。");
                        if (!await CompareBytesAsync(keptStream, member.File.Path, cancellationToken)) throw new IOException("逐字节复核不一致，本份未回收。");
                        FileOperationPlan plan = await operations.PreviewAsync([member.File], FileActionKind.Recycle, cancellationToken: cancellationToken);
                        plan.Steps[0] = plan.Steps[0] with { SourceVersion = member.Version };
                        FileOperationRecord record = (await operations.ExecuteAsync(plan, cancellationToken: cancellationToken)).Single();
                        resultList.Add(record);
                        if (record.Status == FileOperationStatus.Succeeded) group.Members.Remove(member);
                        else member.Error = record.Message;
                    }
                    catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { resultList.Add(RecordRejectedMember(member, exception.Message)); }
                }
            }
            finally { if (keptStream != null) await keptStream.DisposeAsync(); }
        }
        return resultList;
    }

    private FileDuplicateGroup BuildGroup(string hash, List<(ManagedFile File, FileVersion Version)> candidates)
    {
        List<string> archiveDirectoryList = catalog.LoadRules().SelectMany(rule => rule.Actions).Where(action => action.Kind == FileActionKind.Move && !string.IsNullOrWhiteSpace(action.TargetDirectory)).Select(action => action.TargetDirectory).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        List<(ManagedFile File, FileVersion Version, int Score, string Reason, string Identity)> scoredList = [];
        foreach ((ManagedFile file, FileVersion version) in candidates)
        {
            List<string> reasonList = [];
            int score = 0;
            if (file.Links.Count > 0) { score += 4; reasonList.Add($"关联 {file.Links.Count} 个事项"); }
            if (file.Starred) { score += 2; reasonList.Add("已星标收藏"); }
            bool inArchive = archiveDirectoryList.Any(directory => FileOperationService.IsPathWithin(file.Path, directory));
            if (inArchive) { score++; reasonList.Add("位于用户配置的规则归档目标"); }
            string identity = inArchive ? "规则归档目标" : "普通管理位置";
            scoredList.Add((file, version, score, reasonList.Count == 0 ? "没有足够依据推荐；请自行决定" : string.Join("；", reasonList), identity));
        }
        int highestScore = scoredList.Max(candidate => candidate.Score);
        bool unique = highestScore > 0 && scoredList.Count(candidate => candidate.Score == highestScore) == 1;
        return new FileDuplicateGroup
        {
            Sha256 = hash,
            FileSize = candidates[0].Version.Size,
            Members = scoredList.Select(candidate => new FileDuplicateMember { File = candidate.File, Version = candidate.Version, DirectoryIdentity = candidate.Identity, RecommendedKeep = unique && candidate.Score == highestScore, Recommendation = candidate.Reason + (unique ? "" : "；依据不足或存在分歧，默认全部保留") }).ToList()
        };
    }

    private FileOperationRecord RecordRejectedMember(FileDuplicateMember member, string message)
    {
        member.Error = message;
        FileOperationRecord record = new() { FileId = member.File.Id, Kind = FileActionKind.Recycle, SourcePath = member.File.Path, SourceVersion = member.Version, Status = FileOperationStatus.Skipped, Message = message };
        catalog.AppendOperation(record);
        return record;
    }

    private static async Task<bool> CompareBytesAsync(FileStream keptStream, string candidatePath, CancellationToken cancellationToken)
    {
        keptStream.Position = 0;
        await using FileStream candidate = new(candidatePath, FileMode.Open, FileAccess.Read, FileShare.Read, ComparisonBufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (candidate.Length != keptStream.Length) return false;
        byte[] keptBuffer = new byte[ComparisonBufferSize];
        byte[] candidateBuffer = new byte[ComparisonBufferSize];
        while (true)
        {
            int keptCount = await keptStream.ReadAsync(keptBuffer, cancellationToken);
            if (keptCount == 0) return candidate.Position == candidate.Length;
            await candidate.ReadExactlyAsync(candidateBuffer.AsMemory(0, keptCount), cancellationToken);
            if (!keptBuffer.AsSpan(0, keptCount).SequenceEqual(candidateBuffer.AsSpan(0, keptCount))) return false;
        }
    }
}
