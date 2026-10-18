using System.Runtime.CompilerServices;

namespace Tuantuan.Files;

internal sealed partial class FileAssistantService
{
    #region 引用与磁盘收纳预览

    private async Task<int> IntakeSelectedPathsAsync(IReadOnlyList<string> paths, bool includeSubdirectories, bool classifyByFolder, FileBackgroundTask task, CancellationToken token)
    {
        int processed = 0, added = 0, existing = 0, registrationFailures = 0, classificationFailures = 0, skipped = 0, classified = 0;
        string batchId = Guid.NewGuid().ToString("N");
        IntakeExpansionState expansion = new();
        FolderCollectionResolver? folderCollections = null;
        try
        {
            await foreach (IntakeCandidate candidate in ExpandIntakePathsAsync(paths, includeSubdirectories, null, expansion, task, token).ConfigureAwait(false))
            {
                if (candidate.Kind != IntakeCandidateKind.File)
                {
                    FileOperationStatus status = FileOperationStatus.Skipped;
                    if (candidate.Kind == IntakeCandidateKind.Failed) { registrationFailures++; status = FileOperationStatus.Failed; }
                    else if (candidate.Kind == IntakeCandidateKind.DirectorySummary && candidate.FileCount > 0) status = FileOperationStatus.Succeeded;
                    else skipped++;
                    Catalog.AppendOperation(new FileOperationRecord { BatchId = batchId, Kind = FileActionKind.Reference,
                        SourcePath = candidate.Path, Status = status, Message = candidate.Message });
                    continue;
                }
                ManagedFile? registeredFile = null;
                bool wasManaged = false;
                try
                {
                    ValidateIntakePath(candidate.Path);
                    wasManaged = Catalog.FindByPath(candidate.Path)?.IsManaged == true;
                    registeredFile = Catalog.RegisterFile(candidate.Path);
                    if (wasManaged) existing++; else added++;
                }
                catch (Exception exception) when (IsExpectedFolderClassificationException(exception))
                {
                    registrationFailures++;
                    Catalog.AppendOperation(new FileOperationRecord { BatchId = batchId, Kind = FileActionKind.Reference,
                        SourcePath = candidate.Path, Status = FileOperationStatus.Failed, Message = exception.Message });
                }
                if (registeredFile is not null)
                {
                    FileOperationRecord reference = new()
                    {
                        BatchId = batchId, FileId = registeredFile.Id, ResultFileId = registeredFile.Id,
                        Kind = FileActionKind.Reference, SourcePath = registeredFile.Path,
                        Status = wasManaged ? FileOperationStatus.Skipped : FileOperationStatus.Succeeded,
                        Message = wasManaged ? "已存在，未重复登记文件身份。" : "新增引用收纳，原件未移动；未授予正文或目录监控权限。"
                    };
                    // 引用提交与后续归类分别记录；归类故障不能抹掉已成功登记的事实。
                    Catalog.AppendOperation(reference);
                    if (classifyByFolder && candidate.SelectedDirectory is not null)
                    {
                        string classificationMessage;
                        try
                        {
                            folderCollections ??= new FolderCollectionResolver(Store, Catalog);
                            classificationMessage = folderCollections.ConfirmFileClassification(registeredFile.Id, new FileIntakeFolderClassification
                            {
                                SourcePath = candidate.Path, SelectedDirectory = candidate.SelectedDirectory, DirectoryPath = Path.GetDirectoryName(candidate.Path)!
                            });
                            classified++;
                        }
                        catch (Exception exception) when (IsExpectedFolderClassificationException(exception))
                        {
                            classificationFailures++;
                            classificationMessage = "文件引用已收纳，但目录归类未全部完成；已完成的集合关系保留。";
                            Catalog.AppendOperation(new FileOperationRecord
                            {
                                BatchId = batchId, FileId = registeredFile.Id, ResultFileId = registeredFile.Id,
                                Kind = FileActionKind.ClassifyFolder, SourcePath = registeredFile.Path, TargetPath = Path.GetDirectoryName(candidate.Path)!,
                                Status = FileOperationStatus.Failed,
                                Message = classificationMessage + "请重新按文件夹引用收纳以重试归类。原因：" + exception.Message
                            });
                        }
                        Catalog.AppendOperation(reference with { Message = reference.Message + classificationMessage, UpdatedUtc = DateTimeOffset.UtcNow });
                    }
                }
                processed++;
                task.Report(processed, status: $"已发现 {expansion.FileCount} 份文件，已处理 {processed} 份；新增 {added}，已存在 {existing}，引用失败 {registrationFailures}，归类失败 {classificationFailures}");
            }
            Notify($"收纳完成：目录内发现 {expansion.DirectoryFileCount} 份文件，合计发现 {expansion.FileCount} 份，已处理 {processed} 份；新增 {added}，已存在 {existing}，引用失败 {registrationFailures}，按文件夹归类 {classified}，归类失败 {classificationFailures}，跳过 {skipped}；原文件位置未改变。", registrationFailures > 0 || classificationFailures > 0);
            return added;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            Catalog.AppendOperation(new FileOperationRecord { BatchId = batchId, Kind = FileActionKind.Reference,
                SourcePath = expansion.CurrentPath, Status = FileOperationStatus.Cancelled,
                Message = $"已取消后续收纳；已发现 {expansion.FileCount} 份文件，已处理 {processed} 份，新增 {added}、已存在 {existing}、引用失败 {registrationFailures}、归类失败 {classificationFailures}。未遍历部分未收纳，已完成的引用保留。" });
            throw;
        }
    }

    private async Task<FileOperationPlan> PreviewSelectedPathsAsync(IReadOnlyList<string> paths, FileIntakeKind kind, string targetDirectory,
        FileConflictPolicy conflict, bool includeSubdirectories, bool classifyByFolder, FileBackgroundTask task, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(targetDirectory) || !Path.IsPathFullyQualified(targetDirectory)) throw new ArgumentException("请选择完整目标目录。", nameof(targetDirectory));
        string targetRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(targetDirectory));
        FileActionKind action = kind == FileIntakeKind.Copy ? FileActionKind.Copy : FileActionKind.Move;
        IntakeExpansionState expansion = new();
        FileOperationPlan plan = new();
        List<FileIntakeFolderClassification> classificationList = [];
        Dictionary<string, List<ManagedFile>> fileListDictionaryByTarget = new(StringComparer.OrdinalIgnoreCase);
        await foreach (IntakeCandidate candidate in ExpandIntakePathsAsync(paths, includeSubdirectories, targetRoot, expansion, task, token).ConfigureAwait(false))
        {
            if (candidate.Kind != IntakeCandidateKind.File)
            {
                if (candidate.Kind == IntakeCandidateKind.DirectorySummary && candidate.FileCount > 0) continue;
                plan.Steps.Add(new FileOperationStep { SourcePath = candidate.Path, Kind = action,
                    Status = FileOperationStatus.Skipped, Message = candidate.Message });
                continue;
            }
            try
            {
                ValidateIntakePath(candidate.Path);
                FileInfo disk = new(candidate.Path);
                if (!disk.Exists) throw new FileNotFoundException("收纳文件不可访问。", candidate.Path);
                ManagedFile? existing = Catalog.FindByPath(candidate.Path);
                // 预览只保留属性与已有身份，不把分页之外的完整正文积存在大型计划中。
                ManagedFile file = existing is null
                    ? new ManagedFile { Path = disk.FullName, Size = disk.Length, ModifiedUtc = new DateTimeOffset(disk.LastWriteTimeUtc, TimeSpan.Zero), IntakeKind = kind }
                    : existing with { IsManaged = true, ContentText = "", ContentIsPartial = existing.ContentText.Length > 0 };
                string destination = targetRoot;
                if (candidate.SelectedDirectory is not null)
                {
                    string relativeParent = Path.GetRelativePath(candidate.SelectedDirectory, Path.GetDirectoryName(candidate.Path)!);
                    destination = Path.GetFullPath(Path.Combine(targetRoot, GetIntakeDirectoryName(candidate.SelectedDirectory), relativeParent));
                    if (!FilePathPolicy.IsPathWithin(destination, targetRoot)) throw new IOException("目标相对路径超出指定范围，已跳过。");
                }
                if (!fileListDictionaryByTarget.TryGetValue(destination, out List<ManagedFile>? files))
                {
                    files = [];
                    fileListDictionaryByTarget.Add(destination, files);
                }
                files.Add(file);
                if (classifyByFolder && candidate.SelectedDirectory is not null)
                    classificationList.Add(new FileIntakeFolderClassification { SourcePath = candidate.Path, SelectedDirectory = candidate.SelectedDirectory, DirectoryPath = Path.GetDirectoryName(candidate.Path)! });
            }
            catch (Exception exception) when (IsExpectedIntakeException(exception))
            {
                plan.Steps.Add(new FileOperationStep { SourcePath = candidate.Path, Kind = action, Status = FileOperationStatus.Skipped, Message = exception.Message });
            }
            task.Report(expansion.FileCount, status: $"已发现 {expansion.FileCount} 份文件，正在准备层级预览");
        }
        int previewed = 0;
        foreach (KeyValuePair<string, List<ManagedFile>> targetGroup in fileListDictionaryByTarget)
        {
            await task.WaitIfPausedAsync(token).ConfigureAwait(false);
            FileOperationPlan groupPlan = await Operations.PreviewAsync(targetGroup.Value, action, targetGroup.Key, conflict, cancellationToken: token, beforeStep: task.WaitIfPausedAsync).ConfigureAwait(false);
            plan.Steps.AddRange(groupPlan.Steps);
            previewed += targetGroup.Value.Count;
            task.Report(previewed, expansion.FileCount, $"已校验 {previewed} 份文件；保留所选目录层级");
        }
        string mode = kind == FileIntakeKind.Copy ? "复制收纳（保留原件）" : "移动收纳（改变原位置）";
        string depth = includeSubdirectories ? "包含子文件夹" : "仅所选文件夹本层";
        string classificationScope = classificationList.Count > 0 ? "成功文件按原目录归入集合并结束待整理。" : "未开启目录归类，保留原有分类状态。";
        return plan with { FolderClassifications = classificationList,
            Scope = $"{mode}：{expansion.DirectoryCount} 个所选目录（{depth}），目录内发现 {expansion.DirectoryFileCount} 份文件，合计 {expansion.FileCount} 份；跳过 {plan.Steps.Count(step => step.Status != FileOperationStatus.Ready)} 项。目录保留根名称与相对路径，空目录不创建。{classificationScope}" };
    }

    #endregion

    #region 有界目录遍历

    /// <summary>只枚举所选范围，逐层惰性读取；目录与祖先链接均拒绝，不创建持久目录授权。</summary>
    private async IAsyncEnumerable<IntakeCandidate> ExpandIntakePathsAsync(IReadOnlyList<string> paths, bool includeSubdirectories,
        string? targetRoot, IntakeExpansionState state, FileBackgroundTask task, [EnumeratorCancellation] CancellationToken token)
    {
        List<IntakeSelection> selectionList = [];
        HashSet<string> selectedPathSet = new(StringComparer.OrdinalIgnoreCase);
        foreach (string path in paths)
        {
            state.CurrentPath = path;
            await task.WaitIfPausedAsync(token).ConfigureAwait(false);
            IntakeSelection selection = ReadIntakeSelection(path);
            if (selectedPathSet.Add(selection.Path)) selectionList.Add(selection);
        }
        List<IntakeSelection> directoryList = [];
        foreach (IntakeSelection directory in selectionList.Where(selection => selection.IsDirectory).OrderBy(selection => selection.Path.Length).ThenBy(selection => selection.Path, StringComparer.OrdinalIgnoreCase))
        {
            if (includeSubdirectories && directoryList.Any(parent => parent.Error.Length == 0 && FilePathPolicy.IsPathWithin(directory.Path, parent.Path))) continue;
            directoryList.Add(directory);
        }
        List<IntakeSelection> effectiveSelectionList = [.. directoryList];
        effectiveSelectionList.AddRange(selectionList.Where(selection => !selection.IsDirectory && (selection.Error.Length > 0 || !directoryList.Any(directory => directory.Error.Length == 0 &&
            (includeSubdirectories ? FilePathPolicy.IsPathWithin(selection.Path, directory.Path) : string.Equals(Path.GetDirectoryName(selection.Path), directory.Path, StringComparison.OrdinalIgnoreCase))))));
        state.DirectoryCount = directoryList.Count;
        HashSet<string> emittedFilePathSet = new(StringComparer.OrdinalIgnoreCase);
        foreach (IntakeSelection selection in effectiveSelectionList)
        {
            state.CurrentPath = selection.Path;
            await task.WaitIfPausedAsync(token).ConfigureAwait(false);
            if (selection.Error.Length > 0)
            {
                yield return new IntakeCandidate(selection.Path, IntakeCandidateKind.Failed, Message: selection.Error);
                continue;
            }
            if (!selection.IsDirectory)
            {
                if (emittedFilePathSet.Add(selection.Path))
                {
                    state.FileCount++;
                    yield return new IntakeCandidate(selection.Path, IntakeCandidateKind.File);
                }
                continue;
            }
            if (targetRoot is not null && (FilePathPolicy.IsPathWithin(targetRoot, selection.Path) ||
                FilePathPolicy.IsPathWithin(Path.Combine(targetRoot, GetIntakeDirectoryName(selection.Path)), selection.Path)))
            {
                yield return new IntakeCandidate(selection.Path, IntakeCandidateKind.Skipped, Message: "目标与来源目录相同或位于来源内部，已跳过整个目录，避免自我收纳。");
                continue;
            }
            int rootFileCount = 0, rootErrorCount = 0;
            Stack<string> directoryStack = new();
            directoryStack.Push(selection.Path);
            while (directoryStack.TryPop(out string? directory))
            {
                state.CurrentPath = directory;
                await task.WaitIfPausedAsync(token).ConfigureAwait(false);
                string directoryError = ReadIntakePathError(directory);
                if (directoryError.Length > 0)
                {
                    rootErrorCount++;
                    yield return new IntakeCandidate(directory, IntakeCandidateKind.Failed, Message: directoryError);
                    continue;
                }
                using IEnumerator<string>? enumerator = OpenIntakeDirectory(directory, out string openError);
                if (enumerator is null)
                {
                    rootErrorCount++;
                    yield return new IntakeCandidate(directory, IntakeCandidateKind.Failed, Message: openError);
                    continue;
                }
                while (true)
                {
                    await task.WaitIfPausedAsync(token).ConfigureAwait(false);
                    string? entry = MoveNextIntakeEntry(enumerator, out string enumerationError);
                    if (enumerationError.Length > 0)
                    {
                        rootErrorCount++;
                        yield return new IntakeCandidate(directory, IntakeCandidateKind.Failed, Message: enumerationError);
                        break;
                    }
                    if (entry is null) break;
                    state.CurrentPath = entry;
                    IntakeSelection candidate = ReadIntakeSelection(entry);
                    if (candidate.Error.Length > 0)
                    {
                        rootErrorCount++;
                        yield return new IntakeCandidate(candidate.Path, IntakeCandidateKind.Failed, Message: candidate.Error);
                        continue;
                    }
                    if (!FilePathPolicy.IsPathWithin(candidate.Path, selection.Path))
                    {
                        rootErrorCount++;
                        yield return new IntakeCandidate(candidate.Path, IntakeCandidateKind.Failed, Message: "条目超出所选目录范围，未收纳。");
                        continue;
                    }
                    if (candidate.IsDirectory)
                    {
                        if (includeSubdirectories) directoryStack.Push(candidate.Path);
                        continue;
                    }
                    if (!emittedFilePathSet.Add(candidate.Path)) continue;
                    rootFileCount++;
                    state.DirectoryFileCount++;
                    state.FileCount++;
                    yield return new IntakeCandidate(candidate.Path, IntakeCandidateKind.File, selection.Path);
                }
            }
            string summary = $"目录内发现 {rootFileCount} 份文件，遍历异常 {rootErrorCount} 项；未创建管理位置，未开启监控或正文权限。";
            if (rootFileCount == 0) summary += "本次未发现可收纳文件，不创建空目录或虚报新增。";
            yield return new IntakeCandidate(selection.Path, IntakeCandidateKind.DirectorySummary, Message: summary, FileCount: rootFileCount);
        }
    }

    private static IntakeSelection ReadIntakeSelection(string path)
    {
        string fullPath = path;
        bool isDirectory = false;
        try
        {
            fullPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            FileAttributes attributes = File.GetAttributes(fullPath);
            isDirectory = (attributes & FileAttributes.Directory) != 0;
            ValidateIntakePath(fullPath, attributes);
            return new IntakeSelection(fullPath, isDirectory, "");
        }
        catch (Exception exception) when (IsExpectedIntakeException(exception)) { return new IntakeSelection(fullPath, isDirectory, exception.Message); }
    }

    private static string ReadIntakePathError(string path)
    {
        try { ValidateIntakePath(path); return ""; }
        catch (Exception exception) when (IsExpectedIntakeException(exception)) { return exception.Message; }
    }

    private static void ValidateIntakePath(string path, FileAttributes? attributes = null)
    {
        FileAttributes current = attributes ?? File.GetAttributes(path);
        if ((current & FileAttributes.ReparsePoint) != 0 || FilePathPolicy.HasReparsePoint(path)) throw new IOException("目录或文件包含链接／重解析点，未沿链接收纳。请选择其实际位置。");
        const FileAttributes recallOnOpen = (FileAttributes)0x00040000;
        const FileAttributes recallOnDataAccess = (FileAttributes)0x00400000;
        if ((current & (FileAttributes.Offline | recallOnOpen | recallOnDataAccess)) != 0) throw new IOException("文件或目录离线／仅在线，未自动下载；请先在系统中设为本地可用。");
    }

    private static IEnumerator<string>? OpenIntakeDirectory(string directory, out string error)
    {
        try
        {
            error = "";
            return Directory.EnumerateFileSystemEntries(directory, "*", new EnumerationOptions { RecurseSubdirectories = false, IgnoreInaccessible = false, AttributesToSkip = 0 }).GetEnumerator();
        }
        catch (Exception exception) when (IsExpectedIntakeException(exception)) { error = exception.Message; return null; }
    }

    private static string? MoveNextIntakeEntry(IEnumerator<string> enumerator, out string error)
    {
        try { error = ""; return enumerator.MoveNext() ? enumerator.Current : null; }
        catch (Exception exception) when (IsExpectedIntakeException(exception)) { error = exception.Message; return null; }
    }

    private static string GetIntakeDirectoryName(string directory)
    {
        string name = Path.GetFileName(directory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if (name.Length == 0 || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            name = (Path.GetPathRoot(directory) ?? "根目录").Trim(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar, ':');
            foreach (char invalid in Path.GetInvalidFileNameChars()) name = name.Replace(invalid, '_');
        }
        return name.Length == 0 ? "根目录" : name;
    }

    private static bool IsExpectedIntakeException(Exception exception) => exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException;

    private enum IntakeCandidateKind { File, Skipped, Failed, DirectorySummary }
    private sealed record IntakeCandidate(string Path, IntakeCandidateKind Kind, string? SelectedDirectory = null, string Message = "", int FileCount = 0);
    private sealed record IntakeSelection(string Path, bool IsDirectory, string Error);
    private sealed class IntakeExpansionState
    {
        public string CurrentPath { get; set; } = "";
        public int DirectoryCount { get; set; }
        public int DirectoryFileCount { get; set; }
        public int FileCount { get; set; }
    }

    #endregion
}
