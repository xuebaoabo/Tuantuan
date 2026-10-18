using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Controls.Primitives;
using Tuantuan.Data;
using Tuantuan.Files.Views;

namespace Tuantuan.Files;

internal sealed partial class FilesWindow
{
    #region 文件详情与正文预览
    private FileInspectorView? _inspectorView;
    private ManagedFile? _inspectedFile;
    private string _inspectorSignature = "";
    private string _inspectorImageSignature = "";
    private string _membershipSignature = "";
    private string _linkedItemsSignature = "";
    private string _relatedFilesSignature = "";

    private void RenderInspector()
    {
        ManagedFile? file = _currentId is null ? null : _service.Catalog.FindFile(_currentId, includeContent: false);
        if (file is { IsManaged: false }) { _currentId = null; file = null; }
        if (_inspectorView is null)
        {
            _inspectorView = CreateInspectorView();
            _inspector.Children.Add(_inspectorView);
        }
        FileInspectorView view = _inspectorView;
        IReadOnlyList<FileCollection> collections = file is null ? [] : _service.Catalog.LoadCollections();
        IReadOnlyList<ManagedFile> related = file is null ? [] : _service.Catalog.LoadRelatedFiles(file.Id).Take(20).ToArray();
        bool canReadImage = file is not null && IsSupportedImage(file) && _service.CanReadContent(file);
        object? displayFile = file is null ? null : new
        {
            file.Id, file.Path, file.Size, file.ModifiedUtc, file.Starred, file.Inbox, file.Missing,
            file.IntakeKind, file.Note, file.ContentState, file.ContentError, file.ContentReadGranted,
            Collections = file.Collections.Select(item => new { item.Id, item.Name }),
            Tags = file.Tags.Select(item => new { item.Id, item.Name }), file.Links
        };
        var relatedDisplay = related.Select(other => new
        {
            other.Id, other.Name,
            SharedItem = file is not null && other.Links.Any(link => file.Links.Any(current => current.Kind == link.Kind && current.TargetId == link.TargetId))
        }).ToArray();
        string signature = System.Text.Json.JsonSerializer.Serialize(new
        {
            File = displayFile, Collections = collections.Select(item => new { item.Id, item.Name }),
            Related = relatedDisplay, CanReadImage = canReadImage
        });
        if (_inspectorSignature == signature) return;
        bool fileChanged = file?.Id != _inspectedFile?.Id;
        if (fileChanged && !SaveNoteDraft()) return;
        bool preserveNoteDraft = !fileChanged && _noteEditor is not null && _noteEditor.Text != _inspectedFile?.Note;
        _inspectorSignature = signature;
        _inspectedFile = file;
        view.EmptyState.Visibility = file is null ? Visibility.Visible : Visibility.Collapsed;
        view.Details.Visibility = file is null ? Visibility.Collapsed : Visibility.Visible;
        view.StarButton.Visibility = view.RemoveButton.Visibility = file is null ? Visibility.Collapsed : Visibility.Visible;
        if (file is null)
        {
            view.ImagePreviewHost.Content = null; _inspectorImageSignature = "";
            _noteEditor = null; _noteDraftId = null;
            return;
        }
        view.StarButton.Content = file.Starred ? "★" : "☆";
        FileUi.SetThemeBrush(view.StarButton, System.Windows.Controls.Control.ForegroundProperty, file.Starred ? FileUi.Brush("#FBBF24") : FileUi.Muted);
        view.Extension.Text = file.Extension.TrimStart('.').ToUpperInvariant();
        view.DocumentName.Text = Path.GetFileNameWithoutExtension(file.Name);
        view.DocumentName.ToolTip = view.FileName.ToolTip = file.Name;
        view.FileName.Text = file.Name; view.FilePath.Text = file.Path; view.FilePath.ToolTip = file.Path;
        view.FileSize.Text = FileUi.Size(file.Size); view.Modified.Text = file.ModifiedUtc.ToLocalTime().ToString("MM-dd HH:mm");
        view.Intake.Text = file.IntakeKind switch { FileIntakeKind.Copy => "复制收纳", FileIntakeKind.Move => "移动归档", FileIntakeKind.Location => "授权目录索引", _ => "引用 · 原件未移动" };
        view.ContentState.Text = ContentStateText(file.ContentState);
        view.MissingCard.Visibility = file.Missing ? Visibility.Visible : Visibility.Collapsed;
        string imageSignature = System.Text.Json.JsonSerializer.Serialize(new { file.Id, file.Path, file.Size, file.ModifiedUtc, file.Missing, file.ContentReadGranted, CanReadImage = canReadImage });
        if (_inspectorImageSignature != imageSignature)
        {
            _inspectorImageSignature = imageSignature;
            UIElement? image = CreateImagePreview(file, 112);
            view.ImagePreviewHost.Content = image;
            view.ImagePreviewHost.Visibility = image is null ? Visibility.Collapsed : Visibility.Visible;
            view.DocumentPreview.Visibility = image is null ? Visibility.Visible : Visibility.Collapsed;
        }
        string membershipSignature = System.Text.Json.JsonSerializer.Serialize(new
        {
            file.Id,
            Collections = file.Collections.Select(item => new { item.Id, item.Name }),
            Tags = file.Tags.Select(item => new { item.Id, item.Name }),
            AllCollections = collections.Select(item => new { item.Id, item.Name }),
            Tree = _collectionTreeSignature
        });
        if (_membershipSignature != membershipSignature) { _membershipSignature = membershipSignature; RenderMembership(file); }
        string linkedItemsSignature = System.Text.Json.JsonSerializer.Serialize(new { file.Id, file.Links });
        if (_linkedItemsSignature != linkedItemsSignature) { _linkedItemsSignature = linkedItemsSignature; RenderLinkedItems(file); }
        _noteDraftId = file.Id; _noteEditor = view.NoteEditor;
        if (!preserveNoteDraft) _noteEditor.Text = file.Note;
        if (fileChanged)
        {
            view.NoteSection.IsExpanded = file.Note.Length > 0; view.RelatedSection.IsExpanded = false;
            view.LinkedItemEditor.Visibility = Visibility.Collapsed; view.LinkedTitle.Clear(); view.LinkedDue.Clear();
            view.TagEditor.Visibility = Visibility.Collapsed; view.TagInput.Clear();
        }
        view.ContentError.Text = file.ContentError;
        view.ContentError.Visibility = string.IsNullOrWhiteSpace(file.ContentError) ? Visibility.Collapsed : Visibility.Visible;
        view.ToggleInboxButton.Content = file.Inbox ? "标记已处理" : "重新待整理";
        string relatedSignature = System.Text.Json.JsonSerializer.Serialize(new { file.Id, Related = relatedDisplay });
        if (_relatedFilesSignature != relatedSignature)
        {
            _relatedFilesSignature = relatedSignature; view.RelatedRows.Children.Clear();
            foreach (ManagedFile other in related)
            {
                bool sharedItem = other.Links.Any(link => file.Links.Any(current => current.Kind == link.Kind && current.TargetId == link.TargetId));
                view.RelatedRows.Children.Add(FileUi.TextButton(other.Name + " · " + (sharedItem ? "共同事项" : "共同集合"), () => NavigateTo("all", other.Id)));
            }
        }
    }

    private FileInspectorView CreateInspectorView()
    {
        var view = new FileInspectorView();
        void Current(Action<ManagedFile> action) { if (_inspectedFile is ManagedFile file) Run(() => action(file)); }
        void CurrentAsync(Func<ManagedFile, Task> action) { if (_inspectedFile is ManagedFile file) RunAsync(() => action(file)); }
        view.StarButton.Click += (_, _) => Current(file => _service.Catalog.SetStarred(file.Id, !file.Starred));
        view.RemoveButton.Click += (_, _) => CurrentAsync(file => RemoveFileIntakeAsync([file]));
        view.PreviewButton.Click += (_, _) => Current(ShowPreview);
        view.DocumentPreview.MouseLeftButtonUp += (_, _) => Current(ShowPreview);
        view.RevealButton.Click += (_, _) => Current(file => _service.RevealFile(file.Id));
        view.RelocateButton.Click += (_, _) => Current(RelocateFile);
        view.NoteEditor.LostKeyboardFocus += (_, _) => SaveNoteDraft();
        view.SaveNoteButton.Click += (_, _) => SaveNoteDraft();
        view.OpenButton.Click += (_, _) => Current(file => _service.OpenFile(file.Id));
        view.CopyPathButton.Click += (_, _) => Current(file => { Clipboard.SetText(file.Path); _service.Notify("已复制完整路径。"); });
        view.RefreshContentButton.Click += (_, _) => CurrentAsync(async file =>
        {
            if (!file.ContentReadGranted && !FileUi.Confirm(this, "允许读取此文件正文", $"仅在本机提取并索引以下文件的正文：\n{file.Path}\n不会因此读取整个父目录。")) return;
            await _service.ExtractContentAsync(file.Id, true);
        });
        view.MoveButton.Click += (_, _) => CurrentAsync(file => StartFileOperationAsync(FileActionKind.Move, [file]));
        view.CopyButton.Click += (_, _) => CurrentAsync(file => StartFileOperationAsync(FileActionKind.Copy, [file]));
        view.RenameButton.Click += (_, _) => CurrentAsync(file => StartFileOperationAsync(FileActionKind.Rename, [file]));
        view.RecycleButton.Click += (_, _) => CurrentAsync(file => StartFileOperationAsync(FileActionKind.Recycle, [file]));
        view.ToggleInboxButton.Click += (_, _) => Current(file => _service.Catalog.SetInbox(file.Id, !file.Inbox));
        void AddTag() => Current(file =>
        {
            string name = view.TagInput.Text.Trim(); if (name.Length == 0) return;
            FileTag tag = _service.Catalog.LoadTags().FirstOrDefault(existing => string.Equals(existing.Name, name, StringComparison.OrdinalIgnoreCase)) ?? _service.Catalog.CreateTag(name);
            _service.Catalog.SetTag(file.Id, tag.Id, true); view.TagInput.Clear();
        });
        view.ConfirmTagButton.Click += (_, _) => AddTag();
        view.TagInput.KeyDown += (_, e) => { if (e.Key == Key.Enter) { AddTag(); e.Handled = true; } };
        view.NewLinkedItemButton.Click += (_, _) => view.LinkedItemEditor.Visibility = view.LinkedItemEditor.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        view.LinkedKind.ItemsSource = new[] { "备忘", "待办", "提醒" }; view.LinkedKind.SelectedIndex = 1;
        view.BindItemButton.Click += (_, _) => Current(file =>
        {
            if (string.IsNullOrWhiteSpace(view.LinkedTitle.Text)) throw new InvalidOperationException("请输入事项标题。");
            if (!TryDate(view.LinkedDue.Text, out DateTimeOffset? date) || (view.LinkedKind.SelectedIndex == 2 && date is null)) throw new InvalidOperationException("请填写有效的提醒日期和时间。");
            _service.CreateLinkedItem(file.Id, (FileLinkKind)view.LinkedKind.SelectedIndex, view.LinkedTitle.Text.Trim(), date);
            view.LinkedTitle.Clear(); view.LinkedDue.Clear(); view.LinkedItemEditor.Visibility = Visibility.Collapsed;
        });
        view.LinkExistingButton.Click += (_, _) => Current(file => LinkExistingItems([file]));
        return view;
    }

    private string ContentSnippet(ManagedFile file)
    {
        string text = file.ContentText;
        if (text.Length == 0) return "没有可提取的文字。";
        int index = _searchScope.SelectedIndex == 1 && _search.Text.Length > 0 ? text.IndexOf(_search.Text, StringComparison.OrdinalIgnoreCase) : 0;
        int start = Math.Max(0, index - 60); int length = Math.Min(300, text.Length - start);
        return (start > 0 ? "…" : "") + text.Substring(start, length) + (start + length < text.Length ? "…" : "");
    }

    private void ShowPreview(ManagedFile file)
    {
        file = _service.Catalog.FindFile(file.Id) ?? file;
        foreach (var key in _imageFailures.Keys.Where(key => key.FileId == file.Id).ToArray()) _imageFailures.Remove(key);
        if (file.Extension is ".png" or ".jpg" or ".jpeg" or ".gif" or ".bmp" or ".tif" or ".tiff")
        {
            if (!_service.CanReadContent(file))
            {
                if (!file.IsManaged || file.Missing) { _service.Notify("文件已取消收纳或失联，请先重新收纳或定位。", true); return; }
                if (!FileUi.Confirm(this, "允许本地图片预览", "将读取这一张图片以显示只读预览，不上传内容，也不授权扫描父目录。\n" + file.Path)) return;
                _service.Catalog.SetContentReadGranted(file.Id, true);
                file = _service.Catalog.FindFile(file.Id) ?? file;
            }
        }
        var dialog = new FileForm(this, "只读预览 · " + file.Name) { Width = 800 };
        var view = new FilePreviewView();
        view.FilePath.Text = file.Path;
        UIElement? image = CreateImagePreview(file, 430);
        view.ImageHost.Content = image;
        view.TextPreview.Visibility = image is null ? Visibility.Visible : Visibility.Collapsed;
        view.ContentText.Text = file.ContentState == FileContentState.Ready ? file.ContentText : ContentStateText(file.ContentState) + "\n" + file.ContentError + "\n可在文件详情授权刷新正文，或使用系统默认程序打开。";
        view.OpenButton.Click += (_, _) => Run(() => _service.OpenFile(file.Id));
        dialog.Fields.Children.Add(view);
        dialog.ShowDialog();
    }

    private static string ContentStateText(FileContentState state) => state switch
    {
        FileContentState.NotExtracted => "未提取", FileContentState.Queued => "排队中", FileContentState.Extracting => "提取中",
        FileContentState.Ready => "正文已就绪", FileContentState.Stale => "内容变化待更新", FileContentState.Failed => "提取失败",
        FileContentState.Unsupported => "格式不支持", FileContentState.Restricted => "未授权读取", _ => state.ToString()
    };

    private static string IntakeText(FileIntakeKind kind) => kind switch { FileIntakeKind.Copy => "复制收纳", FileIntakeKind.Move => "移动归档", FileIntakeKind.Location => "授权目录索引", _ => "引用收纳 · 原件未移动" };

    private bool SaveNoteDraft()
    {
        if (_noteDraftId is null || _noteEditor is null) return true;
        string id = _noteDraftId; string note = _noteEditor.Text;
        try
        {
            ManagedFile? current = _service.Catalog.FindFile(id);
            if (current is null) throw new InvalidOperationException("原文件管理记录不可用，请保留并复制当前备注后重试。");
            if (current.Note != note) { _service.Catalog.SetNote(id, note); _service.Notify("备注已保存。"); }
            return true;
        }
        catch (Exception exception)
        {
            NotifyFailure("备注保存失败，当前草稿仍保留", exception);
            return false;
        }
    }

    private void RelocateFile(ManagedFile file)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Title = "重新定位「" + file.Name + "」", CheckFileExists = true };
        if (dialog.ShowDialog(this) != true) return;
        if (FileUi.Confirm(this, "重新关联文件身份", $"保留原文件的集合、备注与事项，将它重新指向：\n{dialog.FileName}\n请确认这是你要重新关联的文件。"))
            Run(() => _service.Catalog.UpdateFileLocation(file.Id, dialog.FileName));
    }
    #endregion

    #region 集合、标签与筛选
    private void RenderMembership(ManagedFile file)
    {
        FileInspectorView view = _inspectorView!;
        WrapPanel collections = view.CollectionChips; collections.Children.Clear();
        IReadOnlyList<FileCollectionMembershipEntry> activeEntries = FileMembershipLabels.CreateCollectionEntries(file, _collectionTreeRoots);
        if (activeEntries.Count == 0)
        {
            collections.Children.Add(FileUi.Pill("暂未归入集合", FileUi.Sidebar, FileUi.Muted));
        }
        else
        {
            foreach (FileCollectionMembershipEntry entry in activeEntries)
            {
                string displayPath = entry.FullPath.Replace(" / ", " ▸ ", StringComparison.Ordinal);
                Button chip = FileUi.Button("📁 " + displayPath + "  ×", () => Run(() =>
                {
                    foreach (string collectionId in entry.BranchCollectionIds)
                        _service.Catalog.SetCollection(file.Id, collectionId, false);
                }));
                chip.ToolTip = $"所属集合：{entry.FullPath}\n点击将文件移出此集合";
                FileUi.SetThemeBrush(chip, System.Windows.Controls.Control.BackgroundProperty, FileUi.Brush("#FFF7F0"));
                FileUi.SetThemeBrush(chip, System.Windows.Controls.Control.ForegroundProperty, FileUi.Caramel);
                FileUi.SetThemeBrush(chip, System.Windows.Controls.Control.BorderBrushProperty, FileUi.Brush("#FAD3B0"));
                chip.Padding = new Thickness(9, 4, 9, 4); chip.Margin = new Thickness(0, 0, 5, 5); chip.MinHeight = 0; chip.FontSize = 11.5;
                collections.Children.Add(chip);
            }
        }
        if (activeEntries.Count > 0)
        {
            Button moveButton = FileUi.Button("⇄ 移入其他集合…", () => ShowMoveFileToCollectionDialog(file, activeEntries, moveMode: true));
            FileUi.SetThemeBrush(moveButton, System.Windows.Controls.Control.BackgroundProperty, FileUi.Sidebar);
            FileUi.SetThemeBrush(moveButton, System.Windows.Controls.Control.ForegroundProperty, FileUi.Ink);
            FileUi.SetThemeBrush(moveButton, System.Windows.Controls.Control.BorderBrushProperty, FileUi.Line);
            moveButton.Padding = new Thickness(9, 4, 9, 4); moveButton.Margin = new Thickness(0, 0, 5, 5); moveButton.MinHeight = 0; moveButton.FontSize = 11.5;
            moveButton.ToolTip = "只调整团团内的集合归属，原文件位置不变";
            collections.Children.Add(moveButton);
        }
        Button assignButton = FileUi.TextButton("+ 归入集合", () => ShowMoveFileToCollectionDialog(file, activeEntries, moveMode: false), FileUi.Caramel);
        assignButton.ToolTip = "将此文件加入已有收纳集合或新建集合";
        assignButton.Margin = new Thickness(0, 0, 4, 5);
        collections.Children.Add(assignButton);

        WrapPanel tags = view.TagChips; tags.Children.Clear();
        foreach (FileTag tag in file.Tags)
        {
            Button tagButton = FileUi.Button("#" + tag.Name + "  ×", () => Run(() => _service.Catalog.SetTag(file.Id, tag.Id, false)));
            FileUi.SetThemeBrush(tagButton, System.Windows.Controls.Control.BackgroundProperty, FileUi.Sidebar); tagButton.FontSize = 12; tagButton.Padding = new Thickness(8, 4, 8, 4); tagButton.MinHeight = 0; tagButton.Margin = new Thickness(0, 0, 5, 5); tags.Children.Add(tagButton);
        }
        tags.Children.Add(FileUi.TextButton("+ 添加标签", () => { view.TagEditor.Visibility = Visibility.Visible; view.TagInput.Focus(); }, FileUi.Caramel));
    }

    private void ShowMoveFileToCollectionDialog(ManagedFile file, IReadOnlyList<FileCollectionMembershipEntry> activeEntries, bool moveMode)
    {
        IReadOnlyList<FileCollection> allCollections = _service.Catalog.LoadCollections();
        if (allCollections.Count == 0)
        {
            string? createdName = FileUi.Prompt(this, "新建并归入集合", "集合名称", "");
            if (createdName is null) return;
            Run(() =>
            {
                FileCollection created = _service.Catalog.CreateCollection(createdName);
                _service.Catalog.ConfirmCollection(file.Id, created.Id);
                _service.Notify($"已将「{file.Name}」归入新集合「{created.Name}」。");
            });
            return;
        }

        IReadOnlyList<(FileCollection Collection, string DisplayPath)> orderedTargets = GetOrderedRealCollections();
        var form = new FileForm(this, (moveMode ? "调整集合归属 · " : "归入收纳集合 · ") + file.Name, "确认归类");
        form.Fields.Children.Add(FileUi.Text("仅调整团团内分类，原文件位置不变。", 12, FileUi.Muted));
        ComboBox? sourceBox = null;
        if (moveMode && activeEntries.Count > 1)
        {
            sourceBox = FileUi.Choice(["从当前全部所属集合移出", .. activeEntries.Select(entry => "仅移出：" + entry.FullPath)]);
            FileUi.Field(form.Fields, "移出范围", sourceBox);
        }
        ComboBox targetBox = FileUi.Choice([.. orderedTargets.Select(item => "📁 " + item.DisplayPath), "＋ 新建收纳集合…"]);
        FileUi.Field(form.Fields, moveMode ? "目标收纳集合" : "选择要归入的收纳集合", targetBox);
        TextBox newNameInput = FileUi.Input();
        var newNamePanel = new StackPanel { Visibility = Visibility.Collapsed };
        FileUi.Field(newNamePanel, "新集合名称", newNameInput);
        form.Fields.Children.Add(newNamePanel);
        targetBox.SelectionChanged += (_, _) =>
            newNamePanel.Visibility = targetBox.SelectedIndex == orderedTargets.Count ? Visibility.Visible : Visibility.Collapsed;
        form.Validate = () => targetBox.SelectedIndex == orderedTargets.Count && string.IsNullOrWhiteSpace(newNameInput.Text)
            ? "请输入新集合名称。"
            : null;
        if (form.ShowDialog() != true) return;

        Run(() =>
        {
            FileCollection targetCollection = targetBox.SelectedIndex == orderedTargets.Count
                ? _service.Catalog.CreateCollection(newNameInput.Text.Trim())
                : orderedTargets[targetBox.SelectedIndex].Collection;
            if (moveMode)
            {
                IEnumerable<FileCollectionMembershipEntry> removedEntries = sourceBox is null || sourceBox.SelectedIndex <= 0
                    ? activeEntries
                    : [activeEntries[sourceBox.SelectedIndex - 1]];
                foreach (string oldId in removedEntries.SelectMany(entry => entry.BranchCollectionIds).Distinct(StringComparer.Ordinal))
                {
                    if (oldId != targetCollection.Id)
                        _service.Catalog.SetCollection(file.Id, oldId, false);
                }
            }
            _service.Catalog.ConfirmCollection(file.Id, targetCollection.Id);
            _service.Notify(moveMode
                ? $"已将「{file.Name}」移入集合「{targetCollection.Name}」，原文件位置不变。"
                : $"已将「{file.Name}」归入集合「{targetCollection.Name}」，原文件位置不变。");
        });
    }

    private IReadOnlyList<(FileCollection Collection, string DisplayPath)> GetOrderedRealCollections()
    {
        var list = new List<(FileCollection, string)>();
        var visited = new HashSet<string>(StringComparer.Ordinal);
        Visit(_collectionTreeRoots, "");
        foreach (FileCollection remaining in _service.Catalog.LoadCollections())
        {
            if (visited.Add(remaining.Id))
                list.Add((remaining, remaining.Name));
        }
        return list;

        void Visit(IEnumerable<FileCollectionTreeNode> nodes, string parentPath)
        {
            foreach (FileCollectionTreeNode node in nodes)
            {
                string path = parentPath.Length == 0 ? node.Name : parentPath + " / " + node.Name;
                if (node.Collection is not null && visited.Add(node.Collection.Id))
                    list.Add((node.Collection, path));
                Visit(node.Children, path);
            }
        }
    }

    private void ShowMoveCollectionDialog(FileCollectionTreeNode sourceNode)
    {
        IReadOnlyList<FileCollectionTreeNode> candidateNodes = _service.GetMovableCollectionTargets(sourceNode.Key);
        Dictionary<string, string> displayPathDictionary = CreateCollectionDisplayPaths(_service.LoadCollectionTree());
        var form = new FileForm(this, "调整集合归属 · " + sourceNode.Name, "确认调整");
        form.Fields.Children.Add(FileUi.Text("仅调整团团内分类，原文件和文件夹位置不变。", 12, FileUi.Muted));
        form.Fields.Children.Add(FileUi.Text($"当前分类：{displayPathDictionary.GetValueOrDefault(sourceNode.Key, sourceNode.Name)}", 12, FileUi.Muted));

        ComboBox modeBox = FileUi.Choice([
            "作为子集合归入目标集合（保留自身及下级层级）",
            "设为顶层集合（移出当前父级集合）",
            "将文件归属合并到目标集合（移除原集合分类）"
        ]);
        FileUi.Field(form.Fields, "调整方式", modeBox);

        var targetPanel = new StackPanel();
        ComboBox targetBox = FileUi.Choice(candidateNodes.Count == 0
            ? ["（暂无可选的其他收纳集合）"]
            : candidateNodes.Select(node => "📁 " + displayPathDictionary.GetValueOrDefault(node.Key, node.Name)).ToArray());
        FileUi.Field(targetPanel, "目标收纳集合", targetBox);
        form.Fields.Children.Add(targetPanel);

        modeBox.SelectionChanged += (_, _) =>
            targetPanel.Visibility = modeBox.SelectedIndex == 1 ? Visibility.Collapsed : Visibility.Visible;

        form.Validate = () =>
        {
            if (modeBox.SelectedIndex != 1 && candidateNodes.Count == 0)
                return "当前没有可移入的其他收纳集合，请先创建目标集合或选择“设为顶层集合”。";
            return null;
        };

        if (form.ShowDialog() != true) return;
        int selectedMode = modeBox.SelectedIndex;
        string? targetKey = selectedMode == 1 ? "" : candidateNodes[Math.Max(0, targetBox.SelectedIndex)].Key;
        FileCollectionTreeNode? selectedTarget = selectedMode == 1 ? null : candidateNodes[Math.Max(0, targetBox.SelectedIndex)];
        string? targetName = selectedTarget is null ? null : displayPathDictionary.GetValueOrDefault(selectedTarget.Key, selectedTarget.Name);
        Run(() =>
        {
            string resultKey = _service.MoveCollectionNode(sourceNode.Key, targetKey, mergeIntoTarget: selectedMode == 2);
            NavigateTo(resultKey);
            _service.Notify((selectedMode switch
            {
                1 => $"已将「{sourceNode.Name}」设为顶层集合",
                2 => $"已将「{sourceNode.Name}」内的文件归属并入「{targetName}」",
                _ => $"已将「{sourceNode.Name}」归入「{targetName}」下"
            }) + "，原文件位置不变。");
        });
    }

    private static Dictionary<string, string> CreateCollectionDisplayPaths(IReadOnlyList<FileCollectionTreeNode> roots)
    {
        var pathDictionary = new Dictionary<string, string>(StringComparer.Ordinal);
        Visit(roots, "");
        return pathDictionary;

        void Visit(IEnumerable<FileCollectionTreeNode> nodes, string parentPath)
        {
            foreach (FileCollectionTreeNode node in nodes)
            {
                // FullName 对导入文件夹是磁盘来源路径；分类调整只展示软件内的层级名称。
                string displayPath = parentPath.Length == 0 ? node.Name : parentPath + " / " + node.Name;
                pathDictionary[node.Key] = displayPath;
                Visit(node.Children, displayPath);
            }
        }
    }

    private void PromoteCollectionToRoot(FileCollectionTreeNode sourceNode) => Run(() =>
    {
        string resultKey = _service.MoveCollectionNode(sourceNode.Key, "", mergeIntoTarget: false);
        NavigateTo(resultKey);
        _service.Notify($"已将「{sourceNode.Name}」设为顶层集合，原文件位置不变。");
    });

    private void CreateChildCollectionForNode(FileCollectionTreeNode parentNode)
    {
        string? childName = FileUi.Prompt(this, $"在「{parentNode.Name}」下新建子集合", "子集合名称", "");
        if (childName is null) return;
        Run(() =>
        {
            FileCollection created = _service.CreateChildCollection(parentNode.Key, childName);
            NavigateTo("collection:" + created.Id);
            _service.Notify($"已在「{parentNode.Name}」下创建子集合「{childName.Trim()}」。");
        });
    }

    private void ConfirmFileCollection(ManagedFile file, string? suggestion)
    {
        IReadOnlyList<FileCollection> collections = _service.Catalog.LoadCollections();
        if (suggestion is not null)
        {
            Run(() => { _service.Catalog.ConfirmCollection(file.Id, suggestion); _service.Notify("已确认归入集合，原位置不变。"); }); return;
        }
        var form = new FileForm(this, "确认归类 · " + file.Name);
        var view = new FileCollectionChoiceView();
        ComboBox choice = view.Collection;
        choice.ItemsSource = new[] { "仅标记已处理" }.Concat(collections.Select(collection => collection.Name)); choice.SelectedIndex = 0;
        form.Fields.Children.Add(view);
        if (form.ShowDialog() == true) Run(() => _service.Catalog.ConfirmCollection(file.Id, choice.SelectedIndex == 0 ? null : collections[choice.SelectedIndex - 1].Id));
    }

    private void EditCollection(FileCollection? collection, string? currentDisplayName = null)
    {
        string? name = FileUi.Prompt(this, collection is null ? "新建收纳集合" : "重命名集合", "集合名称", currentDisplayName ?? collection?.Name ?? "");
        if (name is null) return;
        Run(() => { if (collection is null) _service.Catalog.CreateCollection(name); else _service.Catalog.RenameCollection(collection.Id, name); });
    }

    private void DeleteCollection(FileCollection collection)
    {
        if (!FileUi.Confirm(this, "删除集合", $"删除「{collection.Name}」仅解除这个集合的文件归属，不删除磁盘文件、其他集合或事项。")) return;
        Run(() => _service.Catalog.DeleteCollection(collection.Id));
    }

    private void EditBatchMetadata(IReadOnlyList<ManagedFile> files)
    {
        if (files.Count == 0) return;
        var form = new FileForm(this, $"批量管理 {files.Count} 份文件");
        var view = new FileBatchMetadataView();
        ComboBox mode = view.Mode; mode.ItemsSource = new[] { "追加标签", "移除标签", "追加集合", "移除集合" }; mode.SelectedIndex = 0;
        TextBox value = view.Value; form.Fields.Children.Add(view);
        form.Validate = () => string.IsNullOrWhiteSpace(value.Text) ? "请输入名称。" : null;
        if (form.ShowDialog() != true) return;
        Run(() =>
        {
            if (mode.SelectedIndex < 2)
            {
                FileTag? tag = _service.Catalog.LoadTags().FirstOrDefault(item => string.Equals(item.Name, value.Text.Trim(), StringComparison.OrdinalIgnoreCase));
                if (tag is null && mode.SelectedIndex == 0) tag = _service.Catalog.CreateTag(value.Text.Trim());
                if (tag is null) throw new InvalidOperationException("没有找到这个标签。");
                foreach (ManagedFile file in files) _service.Catalog.SetTag(file.Id, tag.Id, mode.SelectedIndex == 0);
            }
            else
            {
                FileCollection? collection = _service.Catalog.LoadCollections().FirstOrDefault(item => string.Equals(item.Name, value.Text.Trim(), StringComparison.OrdinalIgnoreCase));
                if (collection is null && mode.SelectedIndex == 2) collection = _service.Catalog.CreateCollection(value.Text.Trim());
                if (collection is null) throw new InvalidOperationException("没有找到这个集合。");
                foreach (ManagedFile file in files) _service.Catalog.SetCollection(file.Id, collection.Id, mode.SelectedIndex == 2);
            }
            _service.Notify($"已更新 {files.Count} 份文件的管理信息。");
        });
    }

    private void ShowFilters()
    {
        var form = new FileForm(this, "组合筛选 · 当前视图范围");
        IReadOnlyList<FileLocation> locations = _service.Catalog.LoadLocations();
        IReadOnlyList<FileCollection> collections = _service.Catalog.LoadCollections();
        IReadOnlyList<FileTag> tags = _service.Catalog.LoadTags();
        var view = new FileFiltersView(); form.Fields.Children.Add(view);
        ComboBox location = view.Location;
        location.ItemsSource = new[] { "不限" }.Concat(locations.Select(item => item.Path)); location.SelectedIndex = Math.Max(0, locations.ToList().FindIndex(item => item.Id == _filters.LocationId) + 1);
        ComboBox collection = view.Collection;
        collection.ItemsSource = new[] { "不限" }.Concat(collections.Select(item => item.Name)); collection.SelectedIndex = Math.Max(0, collections.ToList().FindIndex(item => item.Id == _filters.CollectionId) + 1);
        ComboBox tag = view.TagFilter;
        tag.ItemsSource = new[] { "不限" }.Concat(tags.Select(item => item.Name)); tag.SelectedIndex = Math.Max(0, tags.ToList().FindIndex(item => item.Id == _filters.TagId) + 1);
        ComboBox pending = view.Pending; pending.ItemsSource = new[] { "不限", "有未完成事项", "无未完成事项" }; pending.SelectedIndex = _filters.HasPendingItems switch { true => 1, false => 2, null => 0 };
        TextBox extension = view.Extension; extension.Text = ReadExtensionFilter() ?? "";
        TextBox minimum = view.Minimum; minimum.Text = _filters.MinimumSize.HasValue ? (_filters.MinimumSize / 1024).ToString() ?? "" : "";
        TextBox maximum = view.Maximum; maximum.Text = _filters.MaximumSize.HasValue ? (_filters.MaximumSize / 1024).ToString() ?? "" : "";
        TextBox modified = view.Modified; modified.Text = _filters.ModifiedAfterUtc?.ToLocalTime().ToString("yyyy-MM-dd") ?? "";
        TextBox added = view.Added; added.Text = _filters.AddedAfterUtc?.ToLocalTime().ToString("yyyy-MM-dd") ?? "";
        ComboBox sort = view.Sort; sort.ItemsSource = new[] { "收纳时间", "名称", "类型", "大小", "修改时间" };
        sort.SelectedIndex = Math.Max(0, Array.IndexOf(new[] { "added", "name", "extension", "size", "modified" }, _filters.SortBy));
        CheckBox descending = view.Descending; descending.IsChecked = _filters.Descending;
        CheckBox missing = view.Missing; missing.IsChecked = _filters.Missing == true;
        form.Validate = () =>
        {
            if (!TryLong(minimum.Text, out _) || !TryLong(maximum.Text, out _)) return "大小须为非负整数。";
            if (!TryDate(modified.Text, out _) || !TryDate(added.Text, out _)) return "日期格式无效。";
            return null;
        };
        if (form.ShowDialog() != true) return;
        _isRefreshing = true;
        try
        {
            _typeFilter.SelectedIndex = extension.Text.Trim().Length == 0 ? 0 : -1;
            _typeFilter.Text = extension.Text.Trim().Length == 0 ? "全部类型" : extension.Text.Trim();
            if (extension.Text.Trim().Length > 0) _category = "all";
        }
        finally { _isRefreshing = false; }
        TryLong(minimum.Text, out long? min); TryLong(maximum.Text, out long? max); TryDate(modified.Text, out DateTimeOffset? modifiedDate); TryDate(added.Text, out DateTimeOffset? addedDate);
        _filters = new FileQuery { LocationId = location.SelectedIndex > 0 ? locations[location.SelectedIndex - 1].Id : null,
            CollectionId = collection.SelectedIndex > 0 ? collections[collection.SelectedIndex - 1].Id : null,
            TagId = tag.SelectedIndex > 0 ? tags[tag.SelectedIndex - 1].Id : null,
            HasPendingItems = pending.SelectedIndex == 0 ? null : pending.SelectedIndex == 1,
            MinimumSize = min * 1024, MaximumSize = max * 1024, ModifiedAfterUtc = modifiedDate, AddedAfterUtc = addedDate,
            Missing = missing.IsChecked == true ? true : null, SortBy = new[] { "added", "name", "extension", "size", "modified" }[sort.SelectedIndex], Descending = descending.IsChecked == true };
        _page = 0; RefreshWorkspace();
    }

    private static bool TryLong(string text, out long? value)
    {
        value = null; if (string.IsNullOrWhiteSpace(text)) return true;
        if (!long.TryParse(text, out long parsed) || parsed < 0 || parsed > long.MaxValue / 1024) return false;
        value = parsed; return true;
    }

    private static bool TryDate(string text, out DateTimeOffset? value)
    {
        value = null; if (string.IsNullOrWhiteSpace(text)) return true;
        if (!DateTimeOffset.TryParse(text, CultureInfo.CurrentCulture, DateTimeStyles.AssumeLocal, out DateTimeOffset parsed)) return false;
        value = parsed; return true;
    }

    private void ShowMoreMenu()
    {
        var form = new FileForm(this, "文件管理 · 更多");
        var view = new FileMoreMenuView(); form.Fields.Children.Add(view);
        view.HistoryButton.Click += (_, _) => { form.Close(); NavigateTo("history"); };
        view.TasksButton.Click += (_, _) => { form.Close(); ShowTasks(); };
        view.CompactButton.Click += (_, _) => { form.Close(); CompactRequested?.Invoke(); };
        view.RefreshButton.Click += (_, _) => { _requestedEvaluationKey = ""; _evaluationCacheKey = ""; form.Close(); RefreshWorkspace(); };
        view.SelectPageButton.Click += (_, _) => { form.Close(); SelectCurrentPage(); };
        view.ClearSelectionButton.Click += (_, _) => { form.Close(); ClearCheckedFiles(); };
        view.AllFilesButton.Click += (_, _) => { form.Close(); NavigateTo("all", prepare: () => { _filters = new FileQuery(); _category = "all"; _typeFilter.SelectedIndex = 0; }); };
        view.TagsButton.Click += (_, _) => { form.Close(); ManageTags(); };
        view.RecycleButton.Click += (_, _) => { form.Close(); NavigateTo("recycle"); };
        view.ClearContentButton.Click += (_, _) => Run(() =>
        {
            if (FileUi.Confirm(form, "清除可重建缓存", "清除正文索引，不删除备注、标签、集合、事项或原文件。需要重新提取后才能正文检索。")) { _service.Catalog.ClearContentCache(); _service.Notify("已清除正文缓存，管理信息仍保留。"); }
        });
        view.CreateFolderButton.Click += (_, _) => Run(() =>
        {
            string? parent = FileUi.PickFolder(form, "选择新文件夹的父目录"); if (parent is null) return;
            string? name = FileUi.Prompt(form, "新建文件夹", "文件夹名称"); if (name is null) return;
            if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name is "." or "..") throw new InvalidOperationException("文件夹名称无效。");
            string path = Path.Combine(parent, name); if (Directory.Exists(path)) throw new InvalidOperationException("该文件夹已存在。");
            Directory.CreateDirectory(path); _service.Notify("已新建文件夹：" + path);
        });
        form.ShowDialog();
    }

    private void ManageTags()
    {
        var form = new FileForm(this, "全局标签管理");
        foreach (FileTag tag in _service.Catalog.LoadTags())
        {
            var row = new WrapPanel(); row.Children.Add(FileUi.Text($"#{tag.Name} · {tag.FileCount} 份文件"));
            row.Children.Add(FileUi.Button("重命名", () => { string? name = FileUi.Prompt(form, "重命名标签", "新名称", tag.Name); if (name is not null) Run(() => { _service.Catalog.RenameTag(tag.Id, name); form.Close(); ManageTags(); }); }));
            row.Children.Add(FileUi.Button("删除关系", () => Run(() => { if (FileUi.Confirm(form, "删除标签", "从所有文件解除此标签，不删除文件。")) { _service.Catalog.DeleteTag(tag.Id); form.Close(); ManageTags(); } })));
            form.Fields.Children.Add(row);
        }
        form.ShowDialog();
    }
    #endregion

    #region 既有事项联动
    private void RenderLinkedItems(ManagedFile file)
    {
        FileInspectorView view = _inspectorView!;
        view.LinkCount.Text = file.Links.Count + " 项";
        StackPanel section = view.LinkedItemRows; section.Children.Clear();
        foreach (FileItemLink link in file.Links)
        {
            var item = new DockPanel { LastChildFill = true };
            var check = new CheckBox { IsChecked = link.IsCompleted, IsEnabled = link.IsAvailable && link.Kind != FileLinkKind.Note, Margin = new Thickness(0, 2, 10, 0), VerticalAlignment = VerticalAlignment.Top };
            check.Click += (_, _) => Run(() =>
            {
                if (link.Kind == FileLinkKind.Todo) _service.CompleteLinkedTodo(link.TargetId, check.IsChecked == true);
                else if (link.Kind == FileLinkKind.Reminder) _service.AcknowledgeReminder(link.TargetId, false);
            });
            DockPanel.SetDock(check, Dock.Left); item.Children.Add(check);
            var text = new StackPanel();
            Button open = FileUi.TextButton(link.Title, () => Run(() => _service.OpenLinkedItem(link.Kind, link.TargetId)), link.IsCompleted ? FileUi.Brush("#BCA99F") : FileUi.Ink);
            open.HorizontalContentAlignment = HorizontalAlignment.Left; open.Padding = new Thickness(0); open.Margin = new Thickness(0); open.FontWeight = FontWeights.SemiBold; open.FontSize = 12; open.MinHeight = 0;
            text.Children.Add(open);
            var status = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) }; status.Children.Add(FileUi.Pill(LinkKindText(link.Kind), Brushes.White, FileUi.Muted));
            string itemStatus = (link.IsAvailable, link.IsCompleted) switch { (false, _) => "原事项不可用", (_, true) => "已完成", _ => "未设定时间" };
            if (link.IsAvailable && link.DueUtc.HasValue) itemStatus = link.DueUtc.Value.ToLocalTime().ToString("MM-dd HH:mm");
            TextBlock time = FileUi.Text(itemStatus, 10, FileUi.Muted); time.Margin = new Thickness(7, 1, 0, 0); status.Children.Add(time); text.Children.Add(status);
            var menu = new ContextMenu(); var unlink = new MenuItem { Header = "解除关联（保留原事项）" }; unlink.Click += (_, _) => Run(() => _service.Catalog.UnlinkItem(file.Id, link.Kind, link.TargetId)); menu.Items.Add(unlink);
            if (link.Kind == FileLinkKind.Reminder && link.IsAvailable)
            {
                var snooze = new MenuItem { Header = "稍后提醒" }; snooze.Click += (_, _) => Run(() => _service.AcknowledgeReminder(link.TargetId, true)); menu.Items.Insert(0, snooze);
            }
            item.Children.Add(text); Border itemCard = FileUi.Card(item, FileUi.Cream); itemCard.Padding = new Thickness(12); itemCard.CornerRadius = new CornerRadius(12); itemCard.Margin = new Thickness(0, 0, 0, 8); itemCard.ContextMenu = menu;
            if (link.IsCompleted) itemCard.Opacity = .65; section.Children.Add(itemCard);
        }
        if (file.Links.Count == 0)
        {
            TextBlock empty = FileUi.Text("暂无关联待办，点击「+ 新建待办」\n让团团提醒你处理这份文件。", 11, FileUi.Brush("#BCA99F")); empty.TextAlignment = TextAlignment.Center;
            Border emptyCard = FileUi.Card(empty, FileUi.Cream); emptyCard.Padding = new Thickness(14); emptyCard.Margin = new Thickness(0, 0, 0, 5); section.Children.Add(emptyCard);
        }
    }

    private static string LinkKindText(FileLinkKind kind) => kind switch { FileLinkKind.Note => "备忘", FileLinkKind.Todo => "待办", _ => "提醒" };

    private void LinkExistingItems(IReadOnlyList<ManagedFile> files)
    {
        var form = new FileForm(this, $"关联已有事项 · {files.Count} 份文件");
        var links = new List<(FileLinkKind Kind, string Id, string Title)>();
        links.AddRange(_service.Store.LoadNotes().Select(note => (FileLinkKind.Note, note.Id, "备忘 · " + note.Title)));
        links.AddRange(_service.Store.LoadTodos().Select(todo => (FileLinkKind.Todo, todo.Id, "待办 · " + todo.Title)));
        links.AddRange(_service.Store.LoadReminders().Select(reminder => (FileLinkKind.Reminder, reminder.Id, "提醒 · " + reminder.Title)));
        var selected = new List<(CheckBox Check, FileLinkKind Kind, string Id)>();
        foreach (var link in links) selected.Add((form.AddCheck(link.Title), link.Kind, link.Id));
        if (links.Count == 0) form.Fields.Children.Add(FileUi.Text("暂无已有事项。可以先在右侧新建备忘、待办或提醒。"));
        if (form.ShowDialog() != true) return;
        Run(() => { foreach (var link in selected.Where(item => item.Check.IsChecked == true)) foreach (ManagedFile file in files) _service.Catalog.LinkItem(file.Id, link.Kind, link.Id); _service.Notify("事项关联已保存。"); });
    }
    #endregion
}
