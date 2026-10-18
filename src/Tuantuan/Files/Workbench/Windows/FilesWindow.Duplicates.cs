using System.Windows;
using System.Windows.Controls;
using System.Text.Json;
using Tuantuan.Files.ToolPages;
using Tuantuan.Files.ToolPages.Editors;

namespace Tuantuan.Files;

internal sealed partial class FilesWindow
{
    private DuplicatesPage? _duplicatesPage;
    private string _renderedDuplicateGroupsKey = "";
    private readonly Dictionary<string, DuplicateMemberRow> _duplicateRowDictionary = new();

    private void RenderDuplicates()
    {
        if (_duplicatesPage is null)
        {
            _duplicatesPage = new DuplicatesPage();
            _duplicatesPage.ScanButton.Click += (_, _) => StartDuplicateScan();
            _duplicatesPage.RecycleSelectedButton.Click += (_, _) => RunAsync(RecycleDuplicateSelectionAsync);
            _duplicatesPage.RecommendButton.Click += (_, _) =>
            {
                _service.Duplicates.ApplyRecommendations(_service.Duplicates.CurrentGroups);
                _service.Notify("已对有唯一建议的组生成可修改选择；星标与有关联事项的副本仍保留。");
                RefreshDuplicateSelectionView();
            };
            _duplicatesPage.KeepAllButton.Click += (_, _) =>
            {
                foreach (FileDuplicateMember member in _service.Duplicates.CurrentGroups.SelectMany(group => group.Members)) member.SelectedForRecycle = false;
                RefreshDuplicateSelectionView();
            };
            _duplicatesPage.ScanErrorsButton.Click += (_, _) => FileUi.ShowText(this, "查重读取结果", string.Join("\n\n", _service.Duplicates.ScanErrors));
        }
        IReadOnlyList<FileDuplicateGroup> groups = _service.Duplicates.CurrentGroups;
        // 选择状态不参与结构缓存键：选择副本时只更新现有行和汇总。
        string key = JsonSerializer.Serialize(groups.Select(group => new
        {
            group.Sha256, group.FileSize,
            Members = group.Members.Select(member => new
            {
                member.File.Id, member.File.Path, member.File.ModifiedUtc, member.File.Starred,
                LinkCount = member.File.Links.Count, member.RecommendedKeep, member.DirectoryIdentity, member.Error, member.Recommendation
            })
        }));
        if (_renderedDuplicateGroupsKey != key)
        {
            var cardList = new List<UIElement>();
            _duplicateRowDictionary.Clear();
            foreach (FileDuplicateGroup group in groups.Where(group => group.Members.Count > 1))
            {
                var card = new DuplicateGroupCard();
                string hash = group.Sha256.Length > 14 ? group.Sha256[..14] + "…" : group.Sha256;
                card.HashValue.Text = "SHA-256 " + hash; card.HashValue.ToolTip = group.Sha256;
                card.CountValue.Text = $"{group.Members.Count} 份内容一致";
                card.SizeValue.Text = $"每份 {FileUi.Size(group.FileSize)}";
                foreach (FileDuplicateMember member in group.Members)
                {
                    var row = new DuplicateMemberRow();
                    row.FileBadge.Content = FileUi.FileBadge(member.File.Extension, 40);
                    row.FileName.Text = member.File.Name; row.FileName.ToolTip = member.File.Name;
                    row.FilePath.Text = member.File.Path; row.FilePath.ToolTip = member.File.Path;
                    row.FileDetails.Text = $"{member.DirectoryIdentity} · {member.File.ModifiedUtc.ToLocalTime():yyyy-MM-dd HH:mm} · {member.File.Links.Count} 个关联事项";
                    row.RecommendationReason.Text = member.Error.Length > 0 ? member.Error : member.Recommendation;
                    row.RecommendationReason.ToolTip = row.RecommendationReason.Text;
                    FileUi.SetThemeBrush(row.RecommendationReason, System.Windows.Controls.Control.ForegroundProperty, member.Error.Length > 0 ? FileUi.Danger : FileUi.Muted);
                    row.RecommendationBadge.Visibility = member.RecommendedKeep || member.File.Starred ? Visibility.Visible : Visibility.Collapsed;
                    row.RecommendationLabel.Text = member.File.Starred ? "已星标" : "建议保留";
                    string fileId = member.File.Id;
                    row.KeepButton.Click += (_, _) => SetDuplicateSelection(fileId, false);
                    row.RecycleButton.Click += (_, _) => SetDuplicateSelection(fileId, true);
                    row.ViewButton.Click += (_, _) => NavigateTo("all", fileId);
                    row.UpdateSelection(member.SelectedForRecycle);
                    card.MemberRows.Children.Add(row);
                    _duplicateRowDictionary[fileId] = row;
                }
                cardList.Add(card);
            }
            if (cardList.Count == 0) cardList.Add(ToolsEmptyState("shield", "每份文件，都值得妥善保留", "选择一个已管理范围，团团会帮你核对重复的内容。"));
            ReplaceToolCards(_duplicatesPage.GroupCards, cardList);
            _renderedDuplicateGroupsKey = key;
        }
        _duplicatesPage.GroupsValue.Text = $"{groups.Count(group => group.Members.Count > 1)} 组 · {groups.Sum(group => group.Members.Count)} 份";
        _duplicatesPage.ScanState.Text = _service.Duplicates.IsScanComplete ? "所选范围已校验完成 · 回收前再次核对内容与保留副本" : "尚未完成扫描或存在未检查文件，当前仅展示已校验的部分。";
        _duplicatesPage.ScanErrorsButton.Content = $"查看 {_service.Duplicates.ScanErrors.Count} 项未检查原因";
        _duplicatesPage.ScanErrorsButton.Visibility = _service.Duplicates.ScanErrors.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        RefreshDuplicateSelectionView();
        AttachWorkspacePage(_duplicatesPage);
    }

    private void SetDuplicateSelection(string fileId, bool selectedForRecycle)
    {
        FileDuplicateGroup? group = _service.Duplicates.CurrentGroups.FirstOrDefault(item => item.Members.Any(member => member.File.Id == fileId));
        FileDuplicateMember? member = group?.Members.FirstOrDefault(item => item.File.Id == fileId);
        if (group is null || member is null) return;
        if (selectedForRecycle && !member.SelectedForRecycle && group.Members.Count(item => !item.SelectedForRecycle) <= 1)
        {
            _service.Notify("同一组至少保留一份副本。", true);
            return;
        }
        member.SelectedForRecycle = selectedForRecycle;
        RefreshDuplicateSelectionView();
    }

    private void RefreshDuplicateSelectionView()
    {
        if (_duplicatesPage is null) return;
        IReadOnlyList<FileDuplicateGroup> groups = _service.Duplicates.CurrentGroups;
        foreach (FileDuplicateMember member in groups.SelectMany(group => group.Members))
        {
            if (_duplicateRowDictionary.TryGetValue(member.File.Id, out DuplicateMemberRow? row)) row.UpdateSelection(member.SelectedForRecycle);
        }
        int selected = groups.Sum(group => group.SelectedCount);
        _duplicatesPage.RecycleSelectedButton.Content = selected > 0 ? $"预览回收 {selected} 份副本" : "请先标记待回收副本";
        _duplicatesPage.RecycleSelectedButton.IsEnabled = selected > 0;
        _duplicatesPage.SelectedBytesValue.Text = FileUi.Size(groups.Sum(group => group.SelectedBytes));
    }

    private void StartDuplicateScan()
    {
        var form = new FileForm(this, "明确查重范围");
        IReadOnlyList<FileLocation> locations = _service.Catalog.LoadLocations();
        var editor = new DuplicateScanEditor(); form.Fields.Children.Add(editor);
        ComboBox scope = editor.ScopeChoice;
        scope.ItemsSource = new[] { "全部已管理文件", "当前勾选文件" }.Concat(locations.Select(location => location.Path)).ToArray();
        scope.SelectedIndex = 0;
        form.Validate = () => scope.SelectedIndex == 1 && _checkedIdSet.Count == 0 ? "当前没有勾选文件。请先在文件列表选择。" : null;
        if (form.ShowDialog() != true) return;
        IReadOnlyList<ManagedFile>? selectedFiles = scope.SelectedIndex == 1 ? SelectedFiles() : null;
        var query = new FileQuery { LocationId = scope.SelectedIndex >= 2 ? locations[scope.SelectedIndex - 2].Id : null };
        RunAsync(async () =>
        {
            await _service.RunBackgroundAsync("内容查重", (task, token) => _service.Duplicates.ScanAsync(selectedFiles ?? LoadAllFiles(query, token),
                new Progress<FileOperationProgress>(progress => task.Report(progress.Completed, progress.Total, "正在校验内容")), token, task.WaitIfPausedAsync));
            _service.Notify(_service.Duplicates.IsScanComplete ? "所选范围的重复检查已完成。" : "查重已停止或部分文件未检查，请查看范围与原因。", !_service.Duplicates.IsScanComplete);
            RefreshWorkspace();
        });
    }

    private async Task RecycleDuplicateSelectionAsync()
    {
        IReadOnlyList<FileDuplicateGroup> groups = _service.Duplicates.CurrentGroups;
        if (groups.Sum(group => group.SelectedCount) == 0) { _service.Notify("没有标记待回收的副本。"); return; }
        var form = new FileForm(this, "重复回收预览 · 核对保留与回收") { Width = 800 };
        var editor = new DuplicateRecycleEditor(); form.Fields.Children.Add(editor);
        foreach (FileDuplicateGroup group in groups.Where(group => group.SelectedCount > 0))
        {
            var card = new DuplicateRecycleGroup();
            card.KeptPaths.ItemsSource = group.Members.Where(member => !member.SelectedForRecycle).Select(member => member.File.Path).ToArray();
            card.RecycledPaths.ItemsSource = group.Members.Where(member => member.SelectedForRecycle)
                .Select(member => member.File.Path + $"\n关联 {member.File.Links.Count} 个事项；事项保留，文件身份标记失联。").ToArray();
            editor.GroupCards.Children.Add(card);
        }
        form.Validate = () => groups.Any(group => group.SelectedCount == group.Members.Count && group.SelectedCount > 0) ? "存在整组全部回收的选择，请先保留至少一份。" : null;
        if (form.ShowDialog() != true) return;
        IReadOnlyList<FileOperationRecord> records = await _service.RunBackgroundAsync("核对并回收重复副本", async (task, token) =>
        {
            await task.WaitIfPausedAsync(token); return await _service.Duplicates.RecycleSelectedAsync(groups, token, task.WaitIfPausedAsync);
        });
        int succeeded = records.Count(record => record.Status == FileOperationStatus.Succeeded);
        _service.Notify($"已移入回收站 {succeeded} 份副本，{records.Count - succeeded} 份未回收；实际磁盘空间由系统回收站决定。", succeeded != records.Count);
        RefreshWorkspace();
    }
}
