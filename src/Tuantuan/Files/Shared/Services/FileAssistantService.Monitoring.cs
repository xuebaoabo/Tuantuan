using System.IO.Enumeration;

namespace Tuantuan.Files;

internal sealed partial class FileAssistantService
{
    private readonly object _monitorLock = new();
    private readonly Dictionary<string, FileSystemWatcher> _watcherDictionary = [];
    private readonly HashSet<string> _pendingLocationIdSet = [];
    private Timer? _monitorTimer;
    private Task? _monitorTask;
    private DateTimeOffset _lastReferenceCheckUtc;

    /// <summary>按当前授权安装监控。暂停、移除或撤销目录会释放 watcher，并在执行检查点停止派发。</summary>
    public void RefreshMonitoring()
    {
        ObjectDisposedException.ThrowIf(_isDisposed, this);
        lock (_monitorLock)
        {
            foreach (FileSystemWatcher watcher in _watcherDictionary.Values) watcher.Dispose();
            _watcherDictionary.Clear();
            _pendingLocationIdSet.Clear();
            foreach (FileLocation location in Catalog.LoadLocations().Where(item => item.CanIndexMetadata && item.IsMonitoring))
            {
                _pendingLocationIdSet.Add(location.Id);
                if (!Directory.Exists(location.Path) || HasDirectoryLink(location.Path)) continue;
                try
                {
                    var watcher = new FileSystemWatcher(location.Path)
                    {
                        IncludeSubdirectories = location.IncludeSubdirectories,
                        NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size
                    };
                    watcher.Created += (_, _) => QueueLocationScan(location.Id);
                    watcher.Changed += (_, _) => QueueLocationScan(location.Id);
                    watcher.Deleted += (_, _) => QueueLocationScan(location.Id);
                    watcher.Renamed += (_, _) => QueueLocationScan(location.Id);
                    watcher.Error += (_, _) => QueueLocationScan(location.Id);
                    watcher.EnableRaisingEvents = true;
                    _watcherDictionary[location.Id] = watcher;
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
                {
                    Notify("目录监控未启动：" + exception.Message, true);
                }
            }
            _monitorTimer ??= new Timer(_ => StartMonitorTick(), null, TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(3));
        }
        RaiseChanged();
    }

    private void QueueLocationScan(string id)
    {
        lock (_monitorLock) { if (!_isDisposed) _pendingLocationIdSet.Add(id); }
    }

    private void StartMonitorTick()
    {
        try
        {
            lock (_monitorLock)
            {
                if (_isDisposed || _monitorTask is { IsCompleted: false }) return;
                // watcher 丢失/盘符恢复时仍周期补扫；已知文件变化由同一个增量核对入口处理。
                foreach (FileLocation location in Catalog.LoadLocations().Where(item => item.CanIndexMetadata && item.IsMonitoring
                             && (item.LastScannedUtc is null || DateTimeOffset.UtcNow - item.LastScannedUtc > TimeSpan.FromMinutes(2))))
                    _pendingLocationIdSet.Add(location.Id);
                string[] locationIdArray = _pendingLocationIdSet.ToArray();
                _pendingLocationIdSet.Clear();
                _monitorTask = MonitorLocationsAsync(locationIdArray);
            }
        }
        catch (Exception exception) { Notify("目录监控检查失败：" + exception.Message, true); }
    }

    private async Task MonitorLocationsAsync(IEnumerable<string> locationIds)
    {
        if (DateTimeOffset.UtcNow - _lastReferenceCheckUtc > TimeSpan.FromMinutes(2))
        {
            try { await RefreshFileStatesAsync(_lifetimeCancellation.Token).ConfigureAwait(false); _lastReferenceCheckUtc = DateTimeOffset.UtcNow; }
            catch (OperationCanceledException) { if (_isDisposed) return; }
            catch (Exception exception) { Notify("文件状态检查未完成：" + exception.Message, true); }
        }
        foreach (string id in locationIds)
        {
            if (_isDisposed) return;
            try { await ScanLocationCoreAsync(id, true, _lifetimeCancellation.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { if (_isDisposed) return; }
            catch (Exception exception) { Notify("后台目录核对未完成：" + exception.Message, true); }
        }
    }

    /// <summary>补扫不会开启监控，不处理历史文件的自动规则；首次扫描也不把历史文件加入收件箱。</summary>
    public Task ScanLocationAsync(string locationId, CancellationToken cancellationToken = default) => ScanLocationCoreAsync(locationId, false, cancellationToken);

    private Task ScanLocationCoreAsync(string locationId, bool fromMonitor, CancellationToken cancellationToken) =>
        RunBackgroundAsync("扫描目录", async (task, token) =>
        {
            FileLocation initial = RequireLocation(locationId, fromMonitor);
            bool isFirstScan = initial.LastScannedUtc is null;
            if (HasDirectoryLink(initial.Path)) throw new IOException("管理位置包含目录链接，未沿链接扫描。");
            if (!Directory.Exists(initial.Path))
            {
                Catalog.SaveLocation(initial with { Status = "离线或目录不存在", LastError = "未访问磁盘，已保留现有记录与事项。" });
                throw new DirectoryNotFoundException("管理目录离线或不存在：" + initial.Path);
            }
            Catalog.SaveLocation(initial with { Status = "扫描中", LastError = "" });
            var seenPathSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var directoryStack = new Stack<string>();
            directoryStack.Push(initial.Path);
            int processed = 0, errors = 0;
            while (directoryStack.TryPop(out string? directory))
            {
                await task.WaitIfPausedAsync(token).ConfigureAwait(false);
                FileLocation current = RequireLocation(locationId, fromMonitor);
                if (!IsWithinLocation(directory, current, isDirectory: true)) continue;
                if (HasDirectoryLink(directory)) { errors++; continue; }
                string[] entryArray;
                try { entryArray = Directory.GetFileSystemEntries(directory); }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    errors++;
                    Notify(directory + "：" + exception.Message, true);
                    continue;
                }
                foreach (string path in entryArray)
                {
                    await task.WaitIfPausedAsync(token).ConfigureAwait(false);
                    current = RequireLocation(locationId, fromMonitor);
                    try
                    {
                        if (!IsWithinLocation(path, current, isDirectory: Directory.Exists(path))) continue;
                        FileAttributes attributes = File.GetAttributes(path);
                        if ((attributes & FileAttributes.ReparsePoint) != 0) continue;
                        if ((attributes & FileAttributes.Directory) != 0)
                        {
                            if (current.IncludeSubdirectories) directoryStack.Push(path);
                            continue;
                        }
                        if (FilePathPolicy.HasReparsePoint(path)) continue;
                        seenPathSet.Add(path);
                        ManagedFile? previous = Catalog.FindByPath(path);
                        var disk = new FileInfo(path);
                        bool hasChanged = previous is null || previous.Missing || previous.Size != disk.Length || previous.ModifiedUtc.UtcDateTime != disk.LastWriteTimeUtc;
                        ManagedFile file = Catalog.RegisterFile(path, !isFirstScan && current.InboxForNewFiles,
                            FileIntakeKind.Location, current.Id);
                        if (file.IsManaged && current.CanReadContent && (hasChanged || file.ContentState is FileContentState.NotExtracted or FileContentState.Stale))
                            ExtractCurrentContent(file.Id, token);
                        if (fromMonitor && !isFirstScan && hasChanged && file.IsManaged && current.CanAutoOrganize)
                            errors += await RunAutomaticRulesAsync(file.Id, current, task, token).ConfigureAwait(false);
                        task.Report(++processed, status: $"已检查 {processed} 个文件；错误 {errors}");
                    }
                    catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
                    {
                        errors++;
                        Notify(Path.GetFileName(path) + "：" + exception.Message, true);
                    }
                }
            }
            // 仅对可确认不存在的条目标记失联；不可读子目录不等于文件已删除。
            foreach (ManagedFile file in LoadLocationFiles(locationId))
            {
                await task.WaitIfPausedAsync(token).ConfigureAwait(false);
                if (!seenPathSet.Contains(file.Path))
                {
                    try { File.GetAttributes(file.Path); }
                    catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException) { Catalog.SetMissing(file.Id, true); }
                    catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { errors++; }
                }
            }
            FileLocation final = RequireLocation(locationId, fromMonitor);
            Catalog.SaveLocation(final with { Status = errors == 0 ? "已完成扫描" : "部分目录或文件未完成",
                LastScannedUtc = errors == 0 ? DateTimeOffset.UtcNow : initial.LastScannedUtc,
                LastError = errors == 0 ? "" : $"{errors} 项失败，请查看消息后补扫。" });
            if (!fromMonitor) Notify($"目录核对完成：检查 {processed} 个文件，失败 {errors} 项。", errors > 0);
            return processed;
        }, cancellationToken);

    private async Task<int> RunAutomaticRulesAsync(string fileId, FileLocation location, FileBackgroundTask task, CancellationToken token)
    {
        ManagedFile file = RequireFile(fileId);
        if (!IsAutomaticCandidate(file.Path, location)) return 0;
        long size = file.Size;
        DateTimeOffset modified = file.ModifiedUtc;
        double waitMilliseconds = Math.Clamp(5500 - (DateTimeOffset.UtcNow - modified).TotalMilliseconds, 1200, 6500);
        await Task.Delay(TimeSpan.FromMilliseconds(waitMilliseconds), token).ConfigureAwait(false);
        await task.WaitIfPausedAsync(token).ConfigureAwait(false);
        FileLocation current = RequireLocation(location.Id, true);
        if (!current.CanAutoOrganize || !IsAutomaticCandidate(file.Path, current)) return 0;
        var source = new FileInfo(file.Path);
        if (!source.Exists || source.Length != size || source.LastWriteTimeUtc != modified.UtcDateTime) return 0;
        FileRuleEvaluation? evaluation = Rules.EvaluateRules([RequireFile(fileId)]).FirstOrDefault();
        if (evaluation?.Rule is not { } rule || evaluation.State != FileRuleMatchState.Match || !FileRuleEngine.HasCurrentAuthorization(rule)) return 0;
        FileOperationPlan plan = await Rules.PreviewRulesAsync([RequireFile(fileId)], rule.Id, token, automatic: true).ConfigureAwait(false);
        IReadOnlyList<FileOperationRecord> results = await Operations.ExecuteAsync(plan with { IsAutomatic = true }, cancellationToken: token, beforeStep: task.WaitIfPausedAsync).ConfigureAwait(false);
        int failed = results.Count(record => record.Status is FileOperationStatus.Failed or FileOperationStatus.NeedsReview);
        if (results.Count > 0) Notify($"自动规则「{rule.Name}」：{results.Count(record => record.Status == FileOperationStatus.Succeeded)} 项成功，{failed} 项失败或待核对，{results.Count(record => record.Status is FileOperationStatus.Skipped or FileOperationStatus.Cancelled)} 项跳过或取消；详情见操作记录。", failed > 0);
        return failed;
    }

    private bool IsAutomaticCandidate(string path, FileLocation location)
    {
        string extension = Path.GetExtension(path).ToLowerInvariant();
        if (extension is ".tmp" or ".part" or ".crdownload" or ".download") return false;
        if (IsProtectedForAutomation(path) || MatchesPatterns(Path.GetRelativePath(location.Path, path), location.AutoExcludePatterns)) return false;
        // 所有规则归档目标都排除，避免归档后再次被来源规则接走。
        return !Catalog.LoadRules().SelectMany(rule => rule.Actions).Any(action =>
            !string.IsNullOrWhiteSpace(action.TargetDirectory) && IsPathWithin(path, action.TargetDirectory));
    }

    private bool IsProtectedForAutomation(string path) => FilePathPolicy.IsProtectedForAutomatic(path, Store.DataDirectory);

    private IEnumerable<ManagedFile> LoadLocationFiles(string locationId)
    {
        for (int offset = 0; ; offset += 200)
        {
            IReadOnlyList<ManagedFile> files = Catalog.LoadFiles(new FileQuery { LocationId = locationId, IncludeUnmanaged = true, Offset = offset, Limit = 200 });
            foreach (ManagedFile file in files) yield return file;
            if (files.Count < 200) yield break;
        }
    }

    private FileLocation RequireLocation(string id, bool requireMonitoring)
    {
        FileLocation? location = Catalog.LoadLocations().FirstOrDefault(item => item.Id == id);
        if (location is null || !location.CanIndexMetadata || requireMonitoring && !location.IsMonitoring)
            throw new OperationCanceledException("目录已移除、暂停或撤销授权，停止派发新操作。");
        return location;
    }

    internal static bool IsWithinLocation(string path, FileLocation location, bool isDirectory = false) => FilePathPolicy.IsWithinLocation(path, location, isDirectory);
    internal static bool IsPathWithin(string path, string root) => FilePathPolicy.IsPathWithin(path, root);
    internal static bool MatchesPatterns(string path, IEnumerable<string> patterns) => FilePathPolicy.MatchesPatterns(path, patterns);
    private static bool HasDirectoryLink(string path) => FilePathPolicy.HasReparsePoint(path);
    private void StopMonitoring()
    {
        lock (_monitorLock)
        {
            _monitorTimer?.Dispose();
            _monitorTimer = null;
            foreach (FileSystemWatcher watcher in _watcherDictionary.Values) watcher.Dispose();
            _watcherDictionary.Clear();
            _pendingLocationIdSet.Clear();
        }
    }
}

