using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;

namespace Tuantuan.Files;

internal sealed partial class FilesWindow
{
    private MenuItem? _selectAllResultsMenuItem;

    private void AttachWorkspacePage(FrameworkElement page)
    {
        if (_workspace.Children.Count == 1 && ReferenceEquals(_workspace.Children[0], page)) return;
        UIElement[] previous = _workspace.Children.Cast<UIElement>().Where(child => !ReferenceEquals(child, page)).ToArray();
        if (!_workspace.Children.Contains(page)) _workspace.Children.Add(page);
        foreach (UIElement child in previous) _workspace.Children.Remove(child);
    }

    private void WireFilePageEvents()
    {
        _fileGrid = _fileListPage.FileGrid;
        _fileGrid.ItemsSource = _rowList; _fileListPage.Cards.ItemsSource = _rowList;
        _intakeAnchor = _fileListPage.IntakeButton;
        _fileListPage.SmartPreviewButton.Click += (_, _) => RunAsync(StartSmartOrganizationAsync);
        _fileListPage.IntakeButton.Click += (_, _) => PickFiles();
        _fileListPage.MoveCollectionButton.Click += (_, _) => { if (_selectedCollectionNode is not null) ShowMoveCollectionDialog(_selectedCollectionNode); };
        _fileListPage.NewSubCollectionButton.Click += (_, _) => { if (_selectedCollectionNode is not null) CreateChildCollectionForNode(_selectedCollectionNode); };
        _fileListPage.RenameCollectionButton.Click += (_, _) => { if (_selectedCollectionNode?.Collection is FileCollection current) EditCollection(current, _selectedCollectionNode.Name); };
        _fileListPage.RulePreviewButton.Click += (_, _) => RunAsync(() => PreviewRulesAsync(null));
        _fileListPage.ListButton.Click += (_, _) => { CaptureWorkspaceViewport(); _isGrid = false; UpdateFilePageChrome(); QueueWorkspaceViewportRestore(_workspaceViewport); };
        _fileListPage.GridButton.Click += (_, _) => { CaptureWorkspaceViewport(); _isGrid = true; UpdateFilePageChrome(); QueueWorkspaceViewportRestore(_workspaceViewport); };
        _fileListPage.InspectorButton.Click += (_, _) => { _inspectorRequested = !_inspectorRequested; UpdateInspectorWidth(); };
        _fileListPage.FiltersButton.Click += (_, _) => ShowFilters();
        _fileListPage.SelectionModeButton.Click += (_, _) => SetFileSelectionMode(!_isSelectingFiles);
        foreach (Button button in _fileListPage.CategoryButtons.Children.OfType<Button>())
            button.Click += (_, _) =>
            {
                _isRefreshing = true;
                try { _category = (string)button.Tag; _typeFilter.SelectedIndex = 0; _typeFilter.Text = "全部类型"; _page = 0; }
                finally { _isRefreshing = false; }
                RefreshWorkspace();
            };
        _fileListPage.PreviousButton.Click += (_, _) => { if (_page > 0) _page--; RefreshWorkspace(); };
        _fileListPage.NextButton.Click += (_, _) => { if ((_page + 1) * 200 < _resultCount) _page++; RefreshWorkspace(); };
        _fileListPage.SelectPageButton.Click += (_, _) => SelectCurrentPage();
        _fileListPage.SelectAllButton.Click += (_, _) => RunAsync(SelectAllResultsAsync);
        _fileListPage.ClearSelectionButton.Click += (_, _) => ClearCheckedFiles();
        _fileListPage.ShowAllButton.Click += (_, _) => NavigateTo("all", prepare: () => { _filters = new FileQuery(); _category = "all"; });
        _fileListPage.BatchSelectPage.Click += (_, _) => SelectCurrentPage();
        _fileListPage.BatchClear.Click += (_, _) => ClearCheckedFiles();
        _fileListPage.BatchSelectAll.Click += (_, _) => RunAsync(SelectAllResultsAsync);
        foreach (Button button in _batchBar.Children.OfType<Button>().Where(button => button.Tag is string))
            button.Click += (_, _) =>
            {
                switch ((string)button.Tag)
                {
                    case "move": RunAsync(() => StartFileOperationAsync(FileActionKind.Move)); break;
                    case "copy": RunAsync(() => StartFileOperationAsync(FileActionKind.Copy)); break;
                    case "rename": RunAsync(() => StartFileOperationAsync(FileActionKind.Rename)); break;
                    case "recycle": RunAsync(() => StartFileOperationAsync(FileActionKind.Recycle)); break;
                    case "forget": RunAsync(() => RemoveFileIntakeAsync(SelectedFiles())); break;
                    case "metadata": EditBatchMetadata(SelectedFiles()); break;
                    case "link": LinkExistingItems(SelectedFiles()); break;
                    case "processed": Run(() => { foreach (ManagedFile file in SelectedFiles()) _service.Catalog.SetInbox(file.Id, false); }); break;
                }
            };
        _fileGrid.SelectionChanged += (_, _) =>
        {
            if (_isRestoringSelection || _fileGrid.SelectedItem is not FileRow row) return;
            if (SelectCurrent(row.Id)) return;
            _isRestoringSelection = true;
            try { _fileGrid.SelectedItem = _rowList.FirstOrDefault(current => current.Id == _currentId); }
            finally { _isRestoringSelection = false; }
        };
        _fileGrid.PreviewMouseLeftButtonDown += (_, e) =>
        {
            // 已选行再次点击不会触发 SelectionChanged，也应重新展开被手动折叠的侧栏路径。
            if (FindAncestor<ButtonBase>(e.OriginalSource as DependencyObject) is null
                && FindAncestor<DataGridRow>(e.OriginalSource as DependencyObject)?.Item is FileRow clickedRow
                && clickedRow.Id == _currentId)
                Run(() => RevealCurrentCollectionFile());
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) && _fileGrid.SelectedItems.Count > 0)
            {
                long version = _selectionVersion;
                Dispatcher.BeginInvoke(() =>
                {
                    if (_isClosed || version != _selectionVersion) return;
                    foreach (FileRow row in _fileGrid.SelectedItems.OfType<FileRow>()) row.IsChecked = true;
                });
            }
        };
        _fileGrid.MouseDoubleClick += (_, e) =>
        {
            if (FindAncestor<ButtonBase>(e.OriginalSource as DependencyObject) is null && _fileGrid.SelectedItem is FileRow row) Run(() => _service.OpenFile(row.Id));
        };
        var menu = new Tuantuan.Files.Views.FileContextMenu();
        FileRow? contextRow = null;
        _fileGrid.PreviewMouseRightButtonDown += (_, e) =>
            contextRow = FindAncestor<DataGridRow>(e.OriginalSource as DependencyObject)?.Item as FileRow;
        _fileGrid.ContextMenuOpening += (_, e) =>
        {
            menu.DataContext = e.CursorLeft < 0 ? _fileGrid.SelectedItem : contextRow;
            if (menu.DataContext is not FileRow) e.Handled = true;
        };
        _selectAllResultsMenuItem = menu.SelectAllResultsItem;
        _fileGrid.ContextMenu = menu;
    }

    private void SynchronizeFileRows(IReadOnlyList<ManagedFile> files, IReadOnlyDictionary<string, FileRuleEvaluation> evaluations, IReadOnlyList<FileCollection> collections)
    {
        Dictionary<string, FileRow> existing = _rowList.ToDictionary(row => row.Id);
        // DataGrid 会在集合变更通知中查询 CurrentItem；不能在 DeferRefresh 中修改其源集合。
        // 保留未变行，并在同一个 Dispatcher 回调内完成差量更新，不先清空列表。
        {
            for (int index = 0; index < files.Count; index++)
            {
                ManagedFile file = files[index];
                if (!existing.TryGetValue(file.Id, out FileRow? row)) row = new FileRow(this, file, evaluations.GetValueOrDefault(file.Id), collections);
                else row.Update(file, evaluations.GetValueOrDefault(file.Id), collections);
                if (index < _rowList.Count && ReferenceEquals(_rowList[index], row)) continue;
                int oldIndex = _rowList.IndexOf(row);
                if (oldIndex >= 0) _rowList.Move(oldIndex, index);
                else _rowList.Insert(index, row);
            }
            while (_rowList.Count > files.Count) _rowList.RemoveAt(_rowList.Count - 1);
        }
    }

    private void UpdateFilePageChrome()
    {
        string title = _view switch { "inbox" => "待整理收件箱", "starred" => "星标收藏文件", "recent" => "最近使用", "collection" => "集合：" + _selectedCollectionNode?.Name, _ => "全部文件与关联事项" };
        _fileListPage.PageTitle.Text = title; _fileListPage.PageTitle.ToolTip = title;
        _fileListPage.EyebrowText.Text = _view switch { "inbox" => "YOUR INBOX · 待分流文件", "starred" => "STARRED · 重点关注", "recent" => "RECENT · 最近使用", "collection" => "COLLECTION · 虚拟收纳集合", _ => "ALL FILES · 全量索引库" };
        _fileListPage.TotalText.Text = $"共 {_resultCount} 个文件";
        _fileListPage.DescriptionText.Text = _view switch
        {
            "inbox" => "把零散文件先交给团团，支持一键确认归入集合或按规则批量归档。",
            "collection" => $"层级路径：{_selectedCollectionNode?.FullName ?? "未选择集合"} · 支持移入其他集合或创建子集合",
            _ => "查看已收纳文件，编辑标签，以及跟进与文件绑定的待办提醒。"
        };
        _fileListPage.CollectionActionsPanel.Visibility = _view == "collection" && _selectedCollectionNode is not null ? Visibility.Visible : Visibility.Collapsed;
        _fileListPage.RenameCollectionButton.Visibility = _selectedCollectionNode?.Collection is not null ? Visibility.Visible : Visibility.Collapsed;
        _fileListPage.SuggestionBanner.Visibility = _view == "inbox" && _rowList.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateSuggestionHint();
        foreach (Button button in _fileListPage.CategoryButtons.Children.OfType<Button>())
        {
            bool selected = (string)button.Tag == _category;
            FileUi.SetThemeBrush(button, System.Windows.Controls.Control.BackgroundProperty, selected ? FileUi.Brush("#FFFFFF") : Brushes.Transparent);
            FileUi.SetThemeBrush(button, System.Windows.Controls.Control.ForegroundProperty, selected ? FileUi.Ink : FileUi.Muted);
            button.FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal;
        }
        _fileListPage.TableSurface.Visibility = _rowList.Count > 0 && !_isGrid ? Visibility.Visible : Visibility.Collapsed;
        _fileListPage.CardScroll.Visibility = _rowList.Count > 0 && _isGrid ? Visibility.Visible : Visibility.Collapsed;
        _fileListPage.EmptySurface.Visibility = _rowList.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        _fileListPage.Pagination.Visibility = _resultCount > 200 ? Visibility.Visible : Visibility.Collapsed;
        _fileListPage.PageText.Text = $"{_page + 1} / {Math.Max(1, (_resultCount + 199) / 200)}";
        _fileListPage.PreviousButton.IsEnabled = _page > 0;
        _fileListPage.NextButton.IsEnabled = (_page + 1) * 200 < _resultCount;
        _fileListPage.SelectAllButton.Content = $"选择全部 {_resultCount} 个结果";
        _selectAllResultsMenuItem!.Visibility = _resultCount > 200 ? Visibility.Visible : Visibility.Collapsed;
        _resultSummary.Text = $"本页 {_rowList.Count} 份" + (ReadExtensionFilter() is { } extension ? " · " + extension.ToUpperInvariant() : "");
        RenderBatchBar();
    }

    private void UpdateSuggestionHint()
    {
        int suggested = _rowList.Count(row => row.SuggestedCollectionId is not null);
        string hint = "把待整理文件交给团团，先预览再确认归档。";
        if (_evaluationError.Length > 0) hint = "规则建议未完成：" + _evaluationError;
        else if (_evaluationPending) hint = "团团正在查看本页文件的整理规则…";
        else if (suggested > 0) hint = $"团团整理小助手发现 {suggested} 个文件符合你的集合规则！";
        _fileListPage.SuggestionHint.Text = hint; _fileListPage.SuggestionHint.ToolTip = hint;
    }

    private void UpdateVisibleFileSuggestions()
    {
        if (_view is "rules" or "duplicates" or "locations" or "history" or "recycle" or "desktop-folders") return;
        IReadOnlyList<FileCollection> collections = _service.Catalog.LoadCollections();
        foreach (FileRow row in _rowList) row.Update(row.File, _evaluationCache.GetValueOrDefault(row.Id), collections);
        UpdateSuggestionHint();
    }
}
