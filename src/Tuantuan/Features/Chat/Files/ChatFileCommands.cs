using System.Text.RegularExpressions;
using Tuantuan.Files;
using Tuantuan.Files.Views;

namespace Tuantuan.Features;

internal sealed record ChatFileMatch(string FileId, string Name, string Path, string Membership);

/// <summary>本地聊天回执可保存；待确认磁盘计划只保留在本次进程，重启后必须重新预览。</summary>
internal sealed record ChatFileReply
{
    public string Message { get; init; } = "";
    public IReadOnlyList<ChatFileMatch> Files { get; init; } = [];
    public string PendingId { get; init; } = "";
}

/// <summary>仅解析本轮用户的明确文件命令；不执行模型输出，不读正文，不把索引或本地路径发送给模型。</summary>
internal sealed class ChatFileCommands(FileAssistantService service, Action<string?> openFiles, Action openDesktopFolderList)
{
    internal const string Help = "可以直接说：\n查找文件 合同\n收纳文件 \"C:\\工作\\合同.pdf\"\n收纳文件夹 \"C:\\工作\"（含子文件夹，按目录归类）\n把集合 \"工作\" 加入桌面\n把集合 \"工作\" 从桌面移除\n打开文件管理 / 打开桌面文件夹列表\n移动文件 \"合同.pdf\" 到 \"D:\\归档\"\n重命名文件 \"合同.pdf\" 为 \"新合同.pdf\"\n删除文件 \"合同.pdf\"（确认后移入回收站）\n磁盘操作会先在聊天里预览，确认一次才执行。多个同名项请提供完整路径。";
    private FileOperationPlan? _pendingPlan;

    internal bool CanConfirm(string pendingId) => _pendingPlan is { } plan && plan.Id == pendingId;
    internal bool HasPending => _pendingPlan is not null;

    internal static bool IsConfirmationText(string input) => NormalizeCommand(input) is
        "确认" or "确认执行" or "确认操作" or "取消" or "取消操作" or "取消执行";

    internal void CancelPending() => _pendingPlan = null;

    internal static bool IsFileCommand(string input)
    {
        string command = NormalizeCommand(input);
        if (command is "确认" or "确认执行" or "确认操作" or "取消" or "取消操作" or "取消执行"
            or "文件帮助" or "文件操作帮助" or "文件命令" or "打开文件管理" or "打开文件管理页面"
            or "打开桌面文件夹" or "打开桌面文件夹列表" or "显示桌面文件夹") return true;
        return MatchCommand(command, @"^(?:查找(?:一下)?文件|搜索(?:一下)?文件|找(?:一下)?文件|查询文件|收纳|添加文件|添加文件夹|移动文件|移动\s|重命名文件|重命名\s|改名\s|删除文件|移入回收站|加入桌面|添加桌面文件夹|从桌面移除)").Success
            || MatchCommand(command, @"^(?:把|将)?.+?(?:加入桌面|添加到桌面|放到桌面|从桌面移除|移出桌面|添加到文件管理|添加进文件管理|收纳到文件管理)$").Success
            || MatchCommand(command, @"^(?:把|将)?(?:文件\s*)?.+?(?:移动到|移到|重命名为|改名为).+$").Success;
    }

    /// <summary>返回 null 表示普通聊天；命令缺参数时返回本地提示，不能转交模型猜测执行目标。</summary>
    internal async Task<ChatFileReply?> TryExecuteAsync(string input, CancellationToken cancellationToken = default)
    {
        string command = NormalizeCommand(input);
        if (command is "确认" or "确认执行" or "确认操作")
            return await ConfirmAsync(_pendingPlan?.Id ?? "", cancellationToken);
        if (command is "取消" or "取消操作" or "取消执行")
        {
            bool hadPending = _pendingPlan is not null;
            CancelPending();
            return Reply(hadPending ? "已取消，原文件和收纳记录没有改变。" : "当前没有待确认的文件操作。");
        }
        // 新命令即使缺参数或只是查看帮助，也不能使旧的磁盘预览继续可执行。
        CancelPending();
        if (command is "文件帮助" or "文件操作帮助" or "文件命令") return Reply(Help);
        if (command is "打开文件管理" or "打开文件管理页面") { CancelPending(); openFiles(null); return Reply("已打开文件管理。"); }
        if (command is "打开桌面文件夹" or "打开桌面文件夹列表" or "显示桌面文件夹")
        { CancelPending(); openDesktopFolderList(); return Reply("已打开桌面文件夹列表，点击文件夹可进入卡片页。"); }

        Match match = MatchCommand(command, @"^(?:查找(?:一下)?文件|搜索(?:一下)?文件|找(?:一下)?文件|查询文件)\s*(.*)$");
        if (match.Success)
        {
            CancelPending();
            string query = Unquote(match.Groups[1].Value);
            return query.Length == 0 ? Reply("请输入查找关键词，例如：查找文件 合同。只搜索已收纳文件。") : Search(query);
        }
        match = MatchCommand(command, @"^(?:添加|收纳)(?:文件夹|文件)?\s*(.+?)\s*(?:到|进)文件管理$");
        if (!match.Success) match = MatchCommand(command, @"^(?:收纳文件夹|收纳文件|收纳|添加文件夹|添加文件)\s*(.*)$");
        if (!match.Success) match = MatchCommand(command, @"^(?:把|将)\s*(.+?)\s*(?:添加到文件管理|添加进文件管理|收纳到文件管理)$");
        if (match.Success)
        {
            CancelPending();
            string path = Unquote(match.Groups[1].Value);
            if (!IsLocalAbsolutePath(path)) return Reply("请提供要收纳的完整本地文件或文件夹路径，例如：收纳文件夹 \"C:\\工作\"。原文件位置不变。");
            if (!File.Exists(path) && !Directory.Exists(path)) return Reply("指定的文件或文件夹不存在，未收纳。请检查完整路径。");
            string receipt = "";
            void OnReceipt(FileReceipt value) { if (value.Message.StartsWith("收纳完成：", StringComparison.Ordinal)) receipt = value.Message; }
            service.Receipt += OnReceipt;
            try { await service.IntakeAsync([path], cancellationToken); }
            finally { service.Receipt -= OnReceipt; }
            return Reply(receipt.Length > 0 ? receipt : "收纳处理已结束，请在文件管理历史中查看逐项结果。原文件位置不变。");
        }
        match = MatchCommand(command, @"^(加入桌面|添加桌面文件夹|从桌面移除)\s*(.+)$");
        if (match.Success)
            return ChangeDesktopMembership(Unquote(match.Groups[2].Value), match.Groups[1].Value == "从桌面移除");
        match = MatchCommand(command, @"^(?:把|将)?(?:集合|文件夹)?\s*(.+?)\s*(加入桌面|添加到桌面|放到桌面|从桌面移除|移出桌面)$");
        if (match.Success)
        {
            CancelPending();
            return ChangeDesktopMembership(Unquote(match.Groups[1].Value), match.Groups[2].Value is "从桌面移除" or "移出桌面");
        }
        match = MatchCommand(command, @"^(?:把|将)?(?:文件\s*)?(.+?)\s*(?:移动到|移到)\s*(.+)$");
        if (!match.Success) match = MatchCommand(command, @"^移动(?:文件)?\s*(.+?)\s+到\s+(.+)$");
        if (match.Success)
            return await PreviewMutationAsync(Unquote(match.Groups[1].Value), FileActionKind.Move, Unquote(match.Groups[2].Value), cancellationToken);
        match = MatchCommand(command, @"^(?:把|将)?(?:文件\s*)?(.+?)\s*(?:重命名为|改名为)\s*(.+)$");
        if (!match.Success) match = MatchCommand(command, @"^(?:重命名|重命名文件|改名)(?:文件)?\s*(.+?)\s+为\s+(.+)$");
        if (match.Success)
            return await PreviewMutationAsync(Unquote(match.Groups[1].Value), FileActionKind.Rename, Unquote(match.Groups[2].Value), cancellationToken);
        match = MatchCommand(command, @"^(?:删除文件|移入回收站)\s*(.*)$");
        if (match.Success) return await PreviewMutationAsync(Unquote(match.Groups[1].Value), FileActionKind.Recycle, "", cancellationToken);

        // 文件动作词已明确但参数不完整时留在本地，避免模型给出伪执行回执。
        if (Regex.IsMatch(command, @"^(?:移动文件|重命名文件|删除文件|加入桌面|添加桌面文件夹|从桌面移除|添加文件进文件管理|添加文件到文件管理)(?:\s|$)", RegexOptions.CultureInvariant))
        { CancelPending(); return Reply("请补充明确的文件、集合或目标路径。\n" + Help); }
        return null;
    }

    #region 搜索与集合显示

    private ChatFileReply Search(string text)
    {
        var query = new FileQuery { Search = text, SearchContent = false, IncludeContent = false, Limit = 20 };
        IReadOnlyList<ManagedFile> files = service.Catalog.LoadFiles(query);
        int total = service.Catalog.CountFiles(query);
        IReadOnlyList<FileCollectionTreeNode> tree = service.LoadCollectionTree();
        ChatFileMatch[] matches = files.Select(file => new ChatFileMatch(file.Id, file.Name, file.Path,
            string.Join(" · ", FileMembershipLabels.CreateCollectionEntries(file, tree).Select(entry => entry.DisplayName)
                .Concat(file.Tags.Take(2).Select(tag => "#" + tag.Name))))).ToArray();
        string summary = total == 0 ? "没有找到已收纳的文件。可以换个文件名、集合或标签关键词。"
            : $"找到 {total} 份已收纳文件" + (total > matches.Length ? $"，先显示 {matches.Length} 份，请缩小关键词查看其余结果。" : "。");
        // 家园共用文本回复，因此文本也包含简短结果；原聊天卡片额外提供打开/定位按钮。
        return new ChatFileReply { Message = summary + string.Concat(matches.Select(file => $"\n{file.Name} · {file.Membership}\n{file.Path}")), Files = matches };
    }

    private ChatFileReply ChangeDesktopMembership(string target, bool remove)
    {
        (FileCollectionTreeNode Node, string Path)[] nodes = Flatten(service.LoadCollectionTree(), "").ToArray();
        var matches = nodes.Where(entry => target.Equals(entry.Node.Key, StringComparison.Ordinal)
            || target.Equals(entry.Node.FullName, StringComparison.OrdinalIgnoreCase)
            || target.Equals(entry.Path, StringComparison.OrdinalIgnoreCase)
            || target.Equals(entry.Node.Name, StringComparison.OrdinalIgnoreCase)).DistinctBy(entry => entry.Node.Key).ToArray();
        if (matches.Length == 0) return Reply("没有找到这个已收纳集合。请提供左侧栏中的集合名称或完整分类路径；新目录请先用“收纳文件夹 完整路径”。");
        if (matches.Length != 1) return Reply("存在多个同名集合，请使用以下完整分类路径：\n" + string.Join("\n", matches.Take(10).Select(entry => entry.Path + "（" + entry.Node.Key + "）")));
        var settings = new FileDesktopFolderSettings(service.Store);
        string key = matches[0].Node.Key;
        if (remove) settings.Hide(key);
        else
        {
            Dictionary<string, FileDesktopFolderDisplayMode> selectedModes = settings.Load()
                .ToDictionary(placement => placement.NodeKey, placement => placement.DisplayMode, StringComparer.Ordinal);
            selectedModes[key] = FileDesktopFolderDisplayMode.Desktop;
            settings.ApplySelection(selectedModes);
        }
        return Reply(remove ? $"已从桌面移除“{matches[0].Path}”的显示；集合、收纳记录和原文件全部保留。" : $"已将“{matches[0].Path}”加入桌面；原文件位置不变。");
    }

    private static IEnumerable<(FileCollectionTreeNode Node, string Path)> Flatten(IReadOnlyList<FileCollectionTreeNode> nodes, string parent)
    {
        foreach (FileCollectionTreeNode node in nodes)
        {
            string path = parent.Length == 0 ? node.Name : parent + " / " + node.Name;
            yield return (node, path);
            foreach (var child in Flatten(node.Children, path)) yield return child;
        }
    }

    internal void OpenResult(string fileId, bool locate)
    {
        if (service.Catalog.FindFile(fileId, includeContent: false) is not { IsManaged: true })
            throw new InvalidOperationException("这份文件已移除收纳，请重新查找。");
        if (locate) openFiles(fileId);
        else service.OpenFile(fileId);
    }

    #endregion

    #region 磁盘操作预览与一次确认

    private async Task<ChatFileReply> PreviewMutationAsync(string source, FileActionKind kind, string target, CancellationToken token)
    {
        CancelPending();
        ManagedFile? file;
        if (IsLocalAbsolutePath(source)) file = service.Catalog.FindByPath(source);
        else
        {
            if (string.IsNullOrWhiteSpace(source)) return Reply("请给出需要操作的已收纳文件完整路径或准确文件名。");
            var query = new FileQuery { Search = source, IncludeContent = false, Limit = 2000 };
            if (service.Catalog.CountFiles(query) > 2000) return Reply("匹配范围太大，请提供要操作的完整文件路径。");
            ManagedFile[] candidates = service.Catalog.LoadFiles(query).Where(item => item.Name.Equals(source, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (candidates.Length > 1) return Reply("存在多个同名文件，请指定完整路径：\n" + string.Join("\n", candidates.Take(10).Select(item => item.Path)));
            file = candidates.SingleOrDefault();
        }
        if (file is not { IsManaged: true }) return Reply("没有找到这个已收纳文件。请先收纳或提供准确的完整路径，未执行磁盘操作。");
        if (kind == FileActionKind.Move && !IsLocalAbsolutePath(target)) return Reply("请给出完整的目标文件夹路径，例如：移动文件 \"合同.pdf\" 到 \"D:\\归档\"。");
        if (kind == FileActionKind.Rename && (string.IsNullOrWhiteSpace(target) || target.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || target is "." or ".."))
            return Reply("请提供有效的新文件名（包含扩展名），不要包含文件夹路径。");
        FileRenameOptions? rename = kind == FileActionKind.Rename ? new FileRenameOptions { BaseName = target, PreserveExtension = false } : null;
        FileOperationPlan plan = await service.RunBackgroundAsync("聊天文件操作预览", (_, cancellation) =>
            service.Operations.PreviewAsync([file], kind, kind == FileActionKind.Move ? target : null, rename: rename, cancellationToken: cancellation), token);
        FileOperationStep step = plan.Steps.Single();
        if (step.Status != FileOperationStatus.Ready) return Reply("无法执行：" + step.Message + "\n原文件未改变，请调整后重新发送命令。");
        token.ThrowIfCancellationRequested();
        _pendingPlan = plan;
        string action = kind switch { FileActionKind.Move => "移动真实文件", FileActionKind.Rename => "重命名真实文件", _ => "删除文件（移入系统回收站，可从回收站恢复）" };
        string destination = kind == FileActionKind.Recycle ? "系统回收站" : step.TargetPath;
        return new ChatFileReply { PendingId = plan.Id, Message = $"待确认 · {action} · 1 份文件\n来源：{step.SourcePath}\n目标：{destination}\n请点击“确认执行”或回复“确认执行”；回复“取消”不会修改原文件。执行前会再次校验文件版本，目标同名时不覆盖。" };
    }

    /// <summary>执行当前预览原计划一次；失效、取消、重启均不重新生成或自动重放磁盘动作。</summary>
    internal async Task<ChatFileReply> ConfirmAsync(string pendingId, CancellationToken token = default)
    {
        FileOperationPlan? plan = _pendingPlan;
        if (plan is null || plan.Id != pendingId) return Reply("当前没有有效的待确认操作。请重新发送文件命令生成预览。");
        _pendingPlan = null;
        if (DateTimeOffset.UtcNow - plan.CreatedUtc > TimeSpan.FromMinutes(10)) return Reply("预览已过期，原文件未改变。请重新发送命令并确认新的预览。");
        IReadOnlyList<FileOperationRecord> results = await service.RunBackgroundAsync("聊天确认文件操作", (task, cancellation) =>
            service.Operations.ExecuteAsync(plan, cancellationToken: cancellation, beforeStep: task.WaitIfPausedAsync), token);
        int succeeded = results.Count(record => record.Status == FileOperationStatus.Succeeded);
        return Reply(succeeded == results.Count ? $"已完成 {succeeded} 份文件的操作。\n" + string.Join("\n", results.Select(record => record.TargetPath.Length > 0 ? record.TargetPath : "文件已移入回收站。"))
            : $"成功 {succeeded} 份，未完成 {results.Count - succeeded} 份。\n" + string.Join("\n", results.Where(record => record.Status != FileOperationStatus.Succeeded).Select(record => record.Message)) + "\n请检查原因后重新预览，不会自动更换计划或再次执行。");
    }

    #endregion

    private static ChatFileReply Reply(string message) => new() { Message = message };
    private static Match MatchCommand(string text, string pattern) => Regex.Match(text, pattern, RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200));
    private static string NormalizeCommand(string input) => Regex.Replace(input.Trim().TrimEnd('。', '！', '!'), @"^(?:请|麻烦)?(?:帮我|给我)?\s*", "", RegexOptions.CultureInvariant);
    private static string Unquote(string value) => value.Trim().Trim('"', '“', '”', '「', '」', '『', '』').Trim();
    private static bool IsLocalAbsolutePath(string path) => path.Length >= 3 && char.IsAsciiLetter(path[0]) && path[1] == ':'
        && (path[2] == '\\' || path[2] == '/') && Path.IsPathFullyQualified(path);
}
