using System.Windows;
using System.Windows.Controls;
using Tuantuan.Files.ToolPages.Editors;

namespace Tuantuan.Files;

/// <summary>工作台与快搜共用的文件操作表单；所有磁盘变更均先预览，再经用户确认执行。</summary>
internal static class FileOperationDialogs
{
    /// <summary>收集目标和命名选项后生成预览；取消任一表单时不执行文件变更。</summary>
    internal static async Task StartAsync(Window owner, FileAssistantService service, FileActionKind kind, IReadOnlyList<ManagedFile> selected,
        Func<bool>? canContinue = null, Action? onExecuted = null)
    {
        if (selected.Count == 0) { service.Notify("请先勾选需要处理的文件。"); return; }
        string? target = null;
        FileRenameOptions? rename = null;
        if (kind is FileActionKind.Copy or FileActionKind.Move)
        {
            target = FileUi.PickFolder(owner, kind == FileActionKind.Copy ? "复制到目录" : "移动到目录");
            if (target is null) return;
        }
        if (kind == FileActionKind.Rename)
        {
            rename = EditRenameOptions(owner, selected);
            if (rename is null) return;
        }
        var options = new FileForm(owner, "文件操作选项");
        var editor = new FileOperationOptionsEditor();
        options.Fields.Children.Add(editor);
        editor.ScopeDescription.Text = $"范围：明确选择的 {selected.Count} 份文件\n动作：{ActionText(kind)}" + (target is not null ? "\n目标：" + target : "");
        ComboBox conflict = editor.ConflictChoice;
        editor.RecycleNotice.Visibility = kind == FileActionKind.Recycle ? Visibility.Visible : Visibility.Collapsed;
        if (options.ShowDialog() != true) return;
        FileConflictPolicy policy = conflict.SelectedIndex == 0 ? FileConflictPolicy.Skip : FileConflictPolicy.AppendNumber;
        FileOperationPlan plan = await service.RunBackgroundAsync("生成文件变更预览", (_, token) => service.Operations.PreviewAsync(selected, kind, target, policy, rename, token));
        if (canContinue?.Invoke() == false) return;
        IReadOnlyList<FileOperationRecord>? results = await ConfirmAndExecuteAsync(owner, service, plan, canContinue: canContinue);
        if (results is not null) onExecuted?.Invoke();
    }

    /// <summary>显示逐项预览并执行勾选项目；返回执行记录，取消确认或执行前界面已失效时返回 null。</summary>
    internal static async Task<IReadOnlyList<FileOperationRecord>?> ConfirmAndExecuteAsync(
        Window owner,
        FileAssistantService service,
        FileOperationPlan plan,
        bool intake = false,
        Func<FileOperationPlan, Task<IReadOnlyList<FileOperationRecord>>>? executePlan = null,
        Func<bool>? canContinue = null)
    {
        if (canContinue?.Invoke() == false) return null;
        var form = new FileForm(owner, "变更预览 · 执行前确认") { Width = 820 };
        var editor = new OperationPreviewEditor();
        form.Fields.Children.Add(editor);
        editor.ScopeValue.Text = plan.Scope;
        foreach (FileOperationStep step in plan.Steps)
        {
            var card = new OperationPreviewStep();
            CheckBox check = card.IncludeCheck;
            check.Content = $"{ActionText(step.Kind)} · {Path.GetFileName(step.SourcePath)}";
            check.IsChecked = !step.IsExcluded && step.Status == FileOperationStatus.Ready;
            check.IsEnabled = step.Status == FileOperationStatus.Ready;
            check.Checked += (_, _) => step.IsExcluded = false;
            check.Unchecked += (_, _) => step.IsExcluded = true;
            if (step.Status != FileOperationStatus.Ready) step.IsExcluded = true;
            card.SourceValue.Text = "原位置：" + step.SourcePath;
            string target = step.Kind switch
            {
                FileActionKind.AddCollection => "集合：" + (service.Catalog.LoadCollections().FirstOrDefault(item => item.Id == step.TargetValue)?.Name ?? step.TargetValue),
                FileActionKind.AddTag => "标签：" + (service.Catalog.LoadTags().FirstOrDefault(item => item.Id == step.TargetValue)?.Name ?? step.TargetValue),
                FileActionKind.Recycle => "系统回收站",
                _ => step.TargetPath
            };
            card.TargetValue.Text = "目标：" + target;
            FileIntakeFolderClassification? classification = plan.FolderClassifications.FirstOrDefault(item => string.Equals(item.SourcePath, step.SourcePath, StringComparison.OrdinalIgnoreCase));
            if (intake && classification is not null)
            {
                card.ClassificationValue.Text = "完成后按来源文件夹归入收纳集合：" + classification.DirectoryPath;
                card.ClassificationValue.Visibility = Visibility.Visible;
            }
            card.RuleValue.Text = "规则：" + step.RuleName;
            card.RuleValue.Visibility = step.RuleName.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            card.StatusValue.Text = StatusText(step.Status) + (step.Message.Length > 0 ? " · " + step.Message : "");
            FileUi.SetThemeBrush(card.StatusValue, Control.ForegroundProperty, step.Status == FileOperationStatus.Ready ? FileUi.Muted : FileUi.Danger);
            editor.StepCards.Children.Add(card);
        }
        editor.EmptyNotice.Visibility = plan.Steps.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        form.Validate = () => plan.Steps.Any(step => !step.IsExcluded && step.Status == FileOperationStatus.Ready) ? null : "没有选中可执行项目。";
        if (form.ShowDialog() != true) return null;
        if (canContinue?.Invoke() == false) return null;
        IReadOnlyList<FileOperationRecord> results;
        if (executePlan is not null) results = await executePlan(plan);
        else if (intake) results = await service.ExecuteIntakeAsync(plan);
        else results = await service.RunBackgroundAsync("执行文件变更", async (task, token) =>
        {
            await task.WaitIfPausedAsync(token);
            return await service.Operations.ExecuteAsync(plan, new Progress<FileOperationProgress>(progress => task.Report(progress.Completed, progress.Total, "处理中")), token, task.WaitIfPausedAsync);
        });
        int succeeded = results.Count(record => record.Status == FileOperationStatus.Succeeded);
        int failed = results.Count(record => record.Status is FileOperationStatus.Failed or FileOperationStatus.NeedsReview);
        service.Notify($"变更完成：{succeeded} 项成功，{failed} 项失败或待核对，其余已跳过。详情见操作记录。", failed > 0);
        return results;
    }

    internal static string ActionText(FileActionKind kind) => kind switch
    {
        FileActionKind.Move => "移动",
        FileActionKind.Copy => "复制",
        FileActionKind.Rename => "重命名",
        FileActionKind.Recycle => "移入回收站",
        FileActionKind.AddTag => "添加标签",
        FileActionKind.AddCollection => "加入集合",
        FileActionKind.Reference => "引用收纳",
        FileActionKind.Forget => "移除收纳（保留原文件）",
        FileActionKind.ClassifyFolder => "按文件夹归类",
        FileActionKind.SmartClassify => "智能分类",
        _ => kind.ToString()
    };

    internal static string StatusText(FileOperationStatus status) => status switch
    {
        FileOperationStatus.Ready => "可执行（执行前复核）",
        FileOperationStatus.Running => "处理中",
        FileOperationStatus.Succeeded => "成功",
        FileOperationStatus.Failed => "失败",
        FileOperationStatus.Skipped => "已跳过",
        FileOperationStatus.Cancelled => "已取消",
        FileOperationStatus.NeedsReview => "待核对",
        FileOperationStatus.Undone => "已撤回",
        _ => status.ToString()
    };

    private static FileRenameOptions? EditRenameOptions(Window owner, IReadOnlyList<ManagedFile> files)
    {
        var form = new FileForm(owner, $"批量命名规则 · {files.Count} 份文件");
        var editor = new RenameOptionsEditor();
        form.Fields.Children.Add(editor);
        TextBox baseName = editor.BaseNameInput, prefix = editor.PrefixInput, suffix = editor.SuffixInput;
        TextBox replaceFrom = editor.ReplaceFromInput, replaceTo = editor.ReplaceToInput;
        CheckBox number = editor.IncludeNumberCheck, descending = editor.DescendingCheck, extension = editor.PreserveExtensionCheck;
        TextBox start = editor.NumberStartInput, width = editor.NumberWidthInput, date = editor.DatePatternInput;
        ComboBox sort = editor.SortChoice;
        form.Validate = () => !int.TryParse(start.Text, out int from) || from < 0 || !int.TryParse(width.Text, out int digits) || digits < 1 || digits > 12 ? "编号起点须为非负整数，位数须为 1–12。" : null;
        if (form.ShowDialog() != true) return null;
        return new FileRenameOptions
        {
            BaseName = baseName.Text, Prefix = prefix.Text, Suffix = suffix.Text, ReplaceFrom = replaceFrom.Text, ReplaceTo = replaceTo.Text,
            IncludeNumber = number.IsChecked == true, NumberStart = int.Parse(start.Text), NumberWidth = int.Parse(width.Text), DatePattern = date.Text,
            SortBy = new[] { "name", "size", "modified" }[sort.SelectedIndex], Descending = descending.IsChecked == true, PreserveExtension = extension.IsChecked == true
        };
    }
}
