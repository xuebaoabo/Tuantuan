namespace Tuantuan.Files;

internal sealed partial class FilesWindow
{
    private async Task StartSmartOrganizationAsync()
    {
        if (!SaveNoteDraft()) return;
        string[]? selectedIds = _checkedIdSet.Count > 0 ? _checkedIdSet.ToArray() : null;
        FileQuery scope = CreateQuery();
        int count = selectedIds?.Length ?? _service.Catalog.CountFiles(scope);
        if (count == 0) { _service.Notify("当前范围没有可整理的文件，请先收纳文件或调整筛选。"); return; }
        var options = new FileSmartOrganizationOptionsView(this, count, selectedIds is null ? "当前筛选的全部结果" : "已勾选的文件");
        if (options.Form.ShowDialog() != true) return;
        string[] fileIds = selectedIds ?? await _service.RunBackgroundAsync("读取智能整理范围", (_, token) =>
            Task.FromResult(LoadAllFiles(scope, token).Select(file => file.Id).ToArray()));
        FileSmartOrganizationAnalysis analysis = await _service.AnalyzeSmartOrganizationAsync(fileIds, options.ReadContent.IsChecked == true);
        var suggestions = new FileSmartOrganizationPreviewView(this, analysis, options.MoveFiles, _service.Catalog.LoadCollections(), _service.LoadCollectionTree());
        if (suggestions.Form.ShowDialog() != true) return;
        bool completed;
        if (options.MoveFiles)
        {
            FileOperationPlan plan = await _service.PreviewSmartMovesAsync(analysis, options.TargetDirectory.Text.Trim(), (FileConflictPolicy)options.ConflictPolicy.SelectedIndex);
            completed = false;
            await ConfirmAndExecutePlanAsync(plan, executePlan: async confirmed =>
            {
                IReadOnlyList<FileOperationRecord> results = await _service.ExecuteSmartMovesAsync(analysis, confirmed);
                completed = results.Any(record => record.Status == FileOperationStatus.Succeeded);
                return results;
            });
        }
        else
        {
            IReadOnlyList<FileOperationRecord> results = await _service.ApplySmartCollectionsAsync(analysis);
            int succeeded = results.Count(record => record.Status == FileOperationStatus.Succeeded);
            int failed = results.Count(record => record.Status is FileOperationStatus.Failed or FileOperationStatus.NeedsReview);
            _service.Notify($"智能分类完成：{succeeded} 项成功，{failed} 项失败或待核对；原文件位置未改变。", failed > 0);
            completed = succeeded > 0;
        }
        if (completed) NavigateToSmartOrganizationResults(analysis);
        else RefreshWorkspace();
    }

    private void NavigateToSmartOrganizationResults(FileSmartOrganizationAnalysis analysis)
    {
        if (!SaveNoteDraft()) return;
        FileSmartOrganizationItem[] selected = analysis.Items.Where(item => item.IsSelected && item.CanApply).ToArray();
        string[] paths = selected.Select(item => FileSmartCategoryPath.Combine(item.ParentCategoryPath, item.CollectionName)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        FileCollection? collection = paths.Length == 1 ? _service.FindSmartCollectionPath(selected[0].ParentCategoryPath, selected[0].CollectionName) : null;
        NavigateTo(collection is null ? "all" : "collection:" + collection.Id, prepare: () =>
        {
            _filters = new FileQuery(); _category = "all"; _search.Text = ""; _typeFilter.SelectedIndex = 0; _typeFilter.Text = "全部类型"; _searchScope.SelectedIndex = 0;
        });
    }
}
