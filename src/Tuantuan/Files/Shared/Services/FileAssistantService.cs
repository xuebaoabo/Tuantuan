using System.Diagnostics;
using Tuantuan.Data;

namespace Tuantuan.Files;

/// <summary>文件助手共用的应用生命周期、正文授权、受限任务和原事项联动。</summary>
internal sealed partial class FileAssistantService : IDisposable
{
    private readonly CancellationTokenSource _lifetimeCancellation = new();
    private readonly SemaphoreSlim _backgroundGate = new(1, 1);
    private readonly object _taskLock = new();
    private readonly List<FileBackgroundTask> _taskList = [];
    private bool _isDisposed;

    public FileAssistantService(DataStore store)
    {
        Store = store;
        Catalog = new FileCatalog(store);
        Operations = new FileOperationService(Catalog);
        Rules = new FileRuleEngine(Catalog);
        Duplicates = new FileDuplicateService(Catalog, Operations);
        store.Changed += OnStoreChanged;
    }

    public DataStore Store { get; }
    public FileCatalog Catalog { get; }
    public FileOperationService Operations { get; }
    public FileRuleEngine Rules { get; }
    public FileDuplicateService Duplicates { get; }
    public event Action? Changed;
    public event Action<FileReceipt>? Receipt;
    public event Action<FileLinkKind, string>? ItemOpenRequested;
    public IReadOnlyList<FileBackgroundTask> Tasks { get { lock (_taskLock) return _taskList.ToArray(); } }

    /// <summary>全应用最多一个本模块后台作业；同步文档库和 SQLite 在受控工作线程运行。</summary>
    public async Task<T> RunBackgroundAsync<T>(string name, Func<FileBackgroundTask, CancellationToken, Task<T>> operation, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_isDisposed, this);
        using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(_lifetimeCancellation.Token, cancellationToken);
        var task = new FileBackgroundTask(name, RaiseChanged, linked);
        lock (_taskLock)
        {
            _taskList.RemoveAll(item => item.IsFinished && _taskList.Count > 30);
            _taskList.Add(task);
        }
        RaiseChanged();
        bool entered = false;
        try
        {
            await _backgroundGate.WaitAsync(linked.Token).ConfigureAwait(false);
            entered = true;
            await task.WaitIfPausedAsync(linked.Token).ConfigureAwait(false);
            task.Report(0, status: "处理中");
            T value = await Task.Run(() => operation(task, linked.Token), linked.Token).ConfigureAwait(false);
            task.Finish(linked.IsCancellationRequested ? "已取消后续项目；已完成操作仍保留" : "已完成");
            return value;
        }
        catch (OperationCanceledException) when (linked.IsCancellationRequested)
        {
            task.Finish("已取消后续项目；已完成操作仍保留");
            throw;
        }
        catch (Exception exception)
        {
            task.Finish("失败", exception.Message);
            Notify(name + "未完成：" + exception.Message, true);
            throw;
        }
        finally { if (entered) _backgroundGate.Release(); }
    }

    /// <summary>引用收纳所选文件；目录默认按原层级归入集合并结束待整理，递归及目录归类可独立关闭，不新增目录授权。</summary>
    public Task IntakeAsync(IEnumerable<string> paths, CancellationToken cancellationToken = default, bool includeSubdirectories = true, bool classifyByFolder = true)
    {
        string[] pathArray = paths.ToArray();
        return RunBackgroundAsync("收纳文件", (task, token) => IntakeSelectedPathsAsync(pathArray, includeSubdirectories, classifyByFolder, task, token), cancellationToken);
    }

    /// <summary>复制/移动收纳只读预览；目录保留根名及层级，归类依据随计划保存，确认前不登记原件、创建集合或目标。</summary>
    public Task<FileOperationPlan> PreviewIntakeAsync(IEnumerable<string> paths, FileIntakeKind kind, string targetDirectory,
        FileConflictPolicy conflict = FileConflictPolicy.Skip, CancellationToken cancellationToken = default, bool includeSubdirectories = true, bool classifyByFolder = true)
    {
        if (kind is not FileIntakeKind.Copy and not FileIntakeKind.Move) throw new ArgumentException("请选择复制或移动收纳。", nameof(kind));
        string[] pathArray = paths.ToArray();
        return RunBackgroundAsync("收纳变更预览", (task, token) => PreviewSelectedPathsAsync(pathArray, kind, targetDirectory,
            conflict, includeSubdirectories, classifyByFolder, task, token), cancellationToken);
    }

    /// <summary>只供已确认的收纳预览执行；复制副本获得新身份，已有原件的分类和事项不转移。</summary>
    public Task<IReadOnlyList<FileOperationRecord>> ExecuteIntakeAsync(FileOperationPlan preview, CancellationToken cancellationToken = default) =>
        RunBackgroundAsync("执行收纳变更", async (task, token) =>
        {
            _ = BuildFolderClassificationMap(preview.FolderClassifications);
            var temporaryReferenceIdSet = new HashSet<string>();
            var steps = new List<FileOperationStep>();
            try
            {
                foreach (FileOperationStep step in preview.Steps)
                {
                    await task.WaitIfPausedAsync(token).ConfigureAwait(false);
                    if (step.IsExcluded || step.Status != FileOperationStatus.Ready) { steps.Add(step); continue; }
                    if (step.Kind is not FileActionKind.Copy and not FileActionKind.Move) throw new InvalidOperationException("收纳计划包含非收纳动作。");
                    if (Catalog.FindOperation(step.Id) is not null) { steps.Add(step); continue; }
                    try
                    {
                        ManagedFile? previous = Catalog.FindByPath(step.SourcePath);
                        bool hadManagedSource = previous?.IsManaged == true;
                        ManagedFile source = Catalog.RegisterFile(step.SourcePath, true, step.Kind == FileActionKind.Move ? FileIntakeKind.Move : FileIntakeKind.Reference);
                        if (!hadManagedSource && step.Kind == FileActionKind.Copy) temporaryReferenceIdSet.Add(source.Id);
                        steps.Add(step with { FileId = source.Id });
                    }
                    catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
                    {
                        Catalog.AppendOperation(new FileOperationRecord { Id = step.Id, BatchId = preview.Id, Kind = step.Kind,
                            SourcePath = step.SourcePath, TargetPath = step.TargetPath, SourceVersion = step.SourceVersion,
                            Status = FileOperationStatus.Failed, Message = exception.Message });
                        steps.Add(step with { Status = FileOperationStatus.Failed, Message = exception.Message });
                    }
                }
                HashSet<string> newClassificationIdSet = PrepareFolderClassificationIntents(preview, steps, token);
                IReadOnlyList<FileOperationRecord> results = await Operations.ExecuteAsync(preview with { Steps = steps },
                    new Progress<FileOperationProgress>(progress => task.Report(progress.Completed, progress.Total)), token, task.WaitIfPausedAsync).ConfigureAwait(false);
                // 只补齐已完成磁盘步骤的归类；取消不会派发新磁盘动作，也不丢下成功副本的分类。
                return ClassifyCompletedIntakeFiles(preview, results, newClassificationIdSet);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                CancelPendingFolderClassificationIntents(preview);
                throw;
            }
            finally
            {
                foreach (string id in temporaryReferenceIdSet) Catalog.ForgetFile(id);
            }
        }, cancellationToken);

    /// <summary>仅授权文件或范围可提取正文；缓存保存前再次核对来源版本与权限。</summary>
    public Task ExtractContentAsync(string fileId, bool grantPermission = false, CancellationToken cancellationToken = default)
    {
        if (!RequireFile(fileId).IsManaged) throw new InvalidOperationException("文件已经取消收纳，请先明确重新收纳。");
        if (grantPermission) Catalog.SetContentReadGranted(fileId, true);
        return RunBackgroundAsync("提取正文", async (task, token) =>
        {
            await task.WaitIfPausedAsync(token).ConfigureAwait(false);
            FileContentResult result = ExtractCurrentContent(fileId, token);
            task.Report(1, 1);
            Notify(result.State == FileContentState.Ready ? "正文索引已更新。" : result.Error, result.State != FileContentState.Ready);
            return result;
        }, cancellationToken);
    }

    private FileContentResult ExtractCurrentContent(string fileId, CancellationToken cancellationToken)
    {
        ManagedFile file = RequireFile(fileId);
        if (!CanReadContent(file))
        {
            Catalog.SaveContent(fileId, FileContentState.Restricted, error: "尚未授权读取正文。");
            return new(FileContentState.Restricted, "", "尚未授权读取正文。");
        }
        Catalog.SaveContent(fileId, FileContentState.Extracting);
        try
        {
            var source = new FileInfo(file.Path);
            source.Refresh();
            long size = source.Length;
            DateTimeOffset modified = new(source.LastWriteTimeUtc, TimeSpan.Zero);
            // 只更新当前身份，绝不以刷新正文之名重新收纳已经取消的文件。
            if (!CanReadContent(RequireFile(fileId))) return new(FileContentState.Restricted, "", "正文授权已撤销或文件已取消收纳。");
            Catalog.UpdateFileMetadata(fileId, size, modified);
            FileContentResult content = FileContentExtractor.Extract(file.Path, cancellationToken);
            source.Refresh();
            if (!source.Exists || source.Length != size || source.LastWriteTimeUtc != modified.UtcDateTime || !CanReadContent(RequireFile(fileId)))
            {
                Catalog.SaveContent(fileId, FileContentState.Stale, error: "提取期间文件或权限改变，请重新提取。");
                return new(FileContentState.Stale, "", "提取期间文件或权限改变，请重新提取。");
            }
            if (!Catalog.SaveContent(fileId, content.State, content.Text, content.Error, size, modified))
                return new(FileContentState.Stale, "", "文件版本或授权已变化，正文没有保存。");
            return content;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            Catalog.SaveContent(fileId, FileContentState.NotExtracted, error: "提取已取消。");
            throw;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Catalog.SaveContent(fileId, FileContentState.Failed, error: exception.Message);
            return new(FileContentState.Failed, "", exception.Message);
        }
    }

    internal bool CanReadContent(ManagedFile file) => file.IsManaged && !file.Missing && !FilePathPolicy.HasReparsePoint(file.Path) && (file.ContentReadGranted || Catalog.LoadLocations().Any(location =>
        location.CanIndexMetadata && location.CanReadContent && IsWithinLocation(file.Path, location)));

    public void OpenFile(string id)
    {
        ManagedFile file = RequireFile(id);
        if (!File.Exists(file.Path)) { Catalog.SetMissing(id, true); throw new FileNotFoundException("文件失联，请重新定位。", file.Path); }
        Process.Start(new ProcessStartInfo(file.Path) { UseShellExecute = true });
        Catalog.MarkOpened(id);
    }

    public void RevealFile(string id)
    {
        ManagedFile file = RequireFile(id);
        if (!File.Exists(file.Path)) throw new FileNotFoundException("文件失联，请重新定位。", file.Path);
        var start = new ProcessStartInfo("explorer.exe") { UseShellExecute = false };
        start.ArgumentList.Add("/select," + file.Path);
        Process.Start(start);
    }

    /// <summary>只核对已管理身份，不枚举其父目录；授权目录暂停时不为该目录派发任务。</summary>
    public Task RefreshFileStatesAsync(CancellationToken cancellationToken = default) => RunBackgroundAsync("核对已收纳文件", async (task, token) =>
    {
        int completed = 0;
        for (int offset = 0; ; offset += 200)
        {
            IReadOnlyList<ManagedFile> files = Catalog.LoadFiles(new FileQuery { Offset = offset, Limit = 200 });
            foreach (ManagedFile file in files)
            {
                await task.WaitIfPausedAsync(token).ConfigureAwait(false);
                if (file.LocationId is not null || file.IntakeKind == FileIntakeKind.Location) continue;
                try
                {
                    if (FilePathPolicy.HasReparsePoint(file.Path)) continue;
                    File.GetAttributes(file.Path);
                    var disk = new FileInfo(file.Path);
                    bool changed = disk.Length != file.Size || disk.LastWriteTimeUtc != file.ModifiedUtc.UtcDateTime || file.Missing;
                    if (changed)
                    {
                        Catalog.UpdateFileMetadata(file.Id, disk.Length, new DateTimeOffset(disk.LastWriteTimeUtc, TimeSpan.Zero));
                        if (CanReadContent(RequireFile(file.Id))) ExtractCurrentContent(file.Id, token);
                    }
                }
                catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException) { if (!file.Missing) Catalog.SetMissing(file.Id, true); }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { Notify(file.Name + "：" + exception.Message, true); }
                completed++;
            }
            task.Report(completed);
            if (files.Count < 200) break;
        }
        return completed;
    }, cancellationToken);

    /// <summary>新事项写入原团团数据表，再关联稳定文件身份；提醒使用原调度器。</summary>
    public void CreateLinkedItem(string fileId, FileLinkKind kind, string title, DateTimeOffset? due = null)
    {
        RequireFile(fileId);
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        string id = Guid.NewGuid().ToString("N");
        switch (kind)
        {
            case FileLinkKind.Note: Store.SaveNote(new Note { Id = id, Title = title.Trim() }); break;
            case FileLinkKind.Todo:
                DateTime? local = due?.LocalDateTime;
                Store.SaveTodo(new TodoItem { Id = id, Title = title.Trim(), DueDate = local.HasValue ? DateOnly.FromDateTime(local.Value) : null,
                    DueTime = local.HasValue ? new TimeOnly(local.Value.Hour, local.Value.Minute, local.Value.Second) : null });
                break;
            case FileLinkKind.Reminder:
                if (due is null) throw new ArgumentException("请填写提醒日期和时间。", nameof(due));
                Store.SaveReminder(new Reminder { Id = id, Title = title.Trim(), DueUtc = due.Value.ToUniversalTime(),
                    LocalTime = TimeOnly.FromDateTime(due.Value.LocalDateTime), TimeZoneId = TimeZoneInfo.Local.Id });
                break;
            default: throw new ArgumentOutOfRangeException(nameof(kind));
        }
        Catalog.LinkItem(fileId, kind, id);
        Notify("事项已保存并关联，原事项窗口同步可见。");
    }

    public void OpenLinkedItem(FileLinkKind kind, string itemId) => ItemOpenRequested?.Invoke(kind, itemId);
    public void CompleteLinkedTodo(string itemId, bool completed) => Store.SetTodoCompleted(itemId, completed);

    public void AcknowledgeReminder(string reminderId, bool snooze)
    {
        ReminderOccurrence[] occurrenceArray = Store.LoadCurrentReminderOccurrences().Where(item => item.ReminderId == reminderId
            && item.AcknowledgedUtc is null && !item.IsCancelled).ToArray();
        if (occurrenceArray.Length == 0) throw new InvalidOperationException("该提醒目前没有待确认的到期记录。");
        foreach (ReminderOccurrence occurrence in occurrenceArray)
        {
            if (snooze) Store.Snooze(occurrence.Id, DateTimeOffset.UtcNow.AddMinutes(10));
            else Store.Acknowledge(occurrence.Id);
        }
    }

    public void Notify(string message, bool isError = false) => Receipt?.Invoke(new FileReceipt(message, isError, DateTimeOffset.Now));
    private ManagedFile RequireFile(string id) => Catalog.FindFile(id) ?? throw new InvalidOperationException("文件记录不存在。");
    private void OnStoreChanged() => RaiseChanged();
    private void RaiseChanged() { if (!_isDisposed) Changed?.Invoke(); }

    public void Dispose()
    {
        if (_isDisposed) return;
        _isDisposed = true;
        StopMonitoring();
        _lifetimeCancellation.Cancel();
        Store.Changed -= OnStoreChanged;
        // 活跃任务仍在使用令牌和门闩；不在同步退出边界提前 Dispose 它们。
    }
}
