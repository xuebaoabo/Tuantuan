namespace Tuantuan.Files;

internal sealed partial class FilesWindow
{
    private async Task RemoveFileIntakeAsync(IReadOnlyList<ManagedFile> selected)
    {
        ManagedFile[] files = selected.Where(file => file.IsManaged).DistinctBy(file => file.Id).ToArray();
        if (files.Length == 0) { _service.Notify("没有需要移除的收纳文件。"); return; }
        if (!SaveNoteDraft()) return;
        if (!FileUi.Confirm(this, "移除收纳", $"确定移除这 {files.Length} 份收纳吗？原文件会保留。")) return;
        try { await _service.RemoveIntakeAsync(files.Select(file => file.Id)); }
        finally
        {
            // 已取消的后续项也清除本次勾选；它们仍留在列表，不让旧选择指向已移除身份。
            _checkedIdSet.ExceptWith(files.Select(file => file.Id));
            if (_currentId is not null && _service.Catalog.FindFile(_currentId, includeContent: false)?.IsManaged != true) _currentId = null;
            RefreshWorkspace();
        }
    }

    private void NavigateToFolderCollections(IEnumerable<string> directories)
    {
        if (!SaveNoteDraft()) return;
        string[] directoryArray = directories.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        string? collectionId = directoryArray.Length == 1 ? _service.FindFolderCollectionId(directoryArray[0]) : null;
        NavigateTo(collectionId is null ? "all" : "collection:" + collectionId, prepare: () =>
        {
            _filters = new FileQuery();
            _category = "all";
            _search.Text = "";
            _typeFilter.SelectedIndex = 0;
            _typeFilter.Text = "全部类型";
            _searchScope.SelectedIndex = 0;
        });
    }
}
