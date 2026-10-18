namespace Tuantuan.Files;

internal sealed partial class FileAssistantService
{
    /// <summary>仅移除团团管理状态；不操作磁盘文件、不删除事项，也不撤销先前复制或移动。</summary>
    public Task<IReadOnlyList<FileOperationRecord>> RemoveIntakeAsync(IEnumerable<string> fileIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(fileIds);
        string[] idArray = fileIds.ToArray();
        return RunBackgroundAsync<IReadOnlyList<FileOperationRecord>>("移除收纳", async (task, token) =>
        {
            string batchId = Guid.NewGuid().ToString("N");
            var recordList = new List<FileOperationRecord>();
            var seenIdSet = new HashSet<string>(StringComparer.Ordinal);
            int index = 0;
            try
            {
                for (; index < idArray.Length; index++)
                {
                    await task.WaitIfPausedAsync(token).ConfigureAwait(false);
                    string id = idArray[index];
                    ManagedFile? file = string.IsNullOrWhiteSpace(id) ? null : Catalog.FindFile(id, includeContent: false);
                    var record = new FileOperationRecord { BatchId = batchId, FileId = id ?? "", SourcePath = file?.Path ?? "", Kind = FileActionKind.Forget };
                    if (!seenIdSet.Add(id ?? "")) record = record with { Status = FileOperationStatus.Skipped, Message = "同一文件重复出现，已跳过重复项。" };
                    else if (file is null) record = record with { Status = FileOperationStatus.Skipped, Message = "未找到该文件的管理记录，未改动任何文件。" };
                    else if (!file.IsManaged) record = record with { Status = FileOperationStatus.Skipped, Message = "该文件已不在收纳中，未重复处理。" };
                    else
                    {
                        Catalog.ForgetFile(file.Id);
                        record = record with { Status = FileOperationStatus.Succeeded, Message = "已从团团收纳列表移除。磁盘文件及路径未修改，原事项和历史管理信息保留；先前的复制或移动不会被撤销。" };
                    }
                    // 提交后即使取消到达，也先如实记录这一项；取消只影响后续文件。
                    Catalog.AppendOperation(record);
                    recordList.Add(record);
                    task.Report(index + 1, idArray.Length);
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                foreach (string id in idArray.Skip(index))
                    Catalog.AppendOperation(new FileOperationRecord { BatchId = batchId, FileId = id ?? "", Kind = FileActionKind.Forget,
                        SourcePath = string.IsNullOrWhiteSpace(id) ? "" : Catalog.FindFile(id, includeContent: false)?.Path ?? "",
                        Status = FileOperationStatus.Cancelled, Message = "已取消，未移除此项；之前已完成的移除仍保留。" });
                throw;
            }
            int removed = recordList.Count(record => record.Status == FileOperationStatus.Succeeded);
            Notify($"已移除 {removed} 份收纳，跳过 {recordList.Count - removed} 项；磁盘文件未删除。", false);
            return recordList;
        }, cancellationToken);
    }
}
