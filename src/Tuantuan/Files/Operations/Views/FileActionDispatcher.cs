using System.Windows;

namespace Tuantuan.Files;

/// <summary>快搜和桌面文件夹共用的单文件操作入口；以最新收纳身份执行，不使用卡片缓存中的路径或状态。</summary>
internal static class FileActionDispatcher
{
    /// <summary>执行指定操作；窗口已失效、文件已移除或用户取消时返回 false，失败异常交由界面边界报告。</summary>
    internal static async Task<bool> ExecuteAsync(Window owner, FileAssistantService service, string action, string fileId,
        Func<bool>? canContinue = null)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(service);
        if (action is not ("open" or "reveal" or "copy-path" or "star" or "move" or "rename" or "forget"))
            throw new ArgumentOutOfRangeException(nameof(action), action, "未知的文件操作。");
        if (canContinue?.Invoke() == false) return false;
        ManagedFile? file = FindManagedFile(service, fileId);
        if (file is null) return false;

        switch (action)
        {
            case "open": service.OpenFile(file.Id); break;
            case "reveal": service.RevealFile(file.Id); break;
            case "copy-path": Clipboard.SetText(file.Path); break;
            case "star": service.Catalog.SetStarred(file.Id, !file.Starred); break;
            case "move":
            case "rename":
                bool completed = false;
                await FileOperationDialogs.StartAsync(owner, service, action == "move" ? FileActionKind.Move : FileActionKind.Rename,
                    [file], canContinue, onExecuted: () => completed = true);
                return completed;
            case "forget":
                if (!FileUi.Confirm(owner, "移除收纳", "确定移除这 1 份收纳吗？原文件会保留。")) return false;
                if (canContinue?.Invoke() == false || FindManagedFile(service, fileId) is null) return false;
                await service.RemoveIntakeAsync([fileId]);
                break;
        }
        return true;
    }

    private static ManagedFile? FindManagedFile(FileAssistantService service, string fileId)
    {
        ManagedFile? file = string.IsNullOrWhiteSpace(fileId) ? null : service.Catalog.FindFile(fileId, includeContent: false);
        if (file is { IsManaged: true }) return file;
        service.Notify("这份文件已移除收纳，请刷新后重试。", true);
        return null;
    }
}
