using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using Tuantuan.Files.Views;

namespace Tuantuan.Files;

/// <summary>智能整理的分析范围和整理方式；关闭表单不会触发文件操作。</summary>
internal sealed class FileSmartOrganizationOptionsView
{
    internal FileSmartOrganizationOptionsView(Window owner, int fileCount, string scopeDescription)
    {
        Form = new FileForm(owner, "智能整理", "生成分类建议") { Width = 650 };
        var content = new SmartOrganizationOptionsContent();
        Form.Fields.Children.Add(content);
        content.ScopeText.Text = $"{scopeDescription} · {fileCount} 份文件";
        Mode = content.ModeChoice;
        ReadContent = content.ReadContentCheck;
        TargetDirectory = content.TargetDirectoryInput;
        ConflictPolicy = content.ConflictChoice;
        content.BrowseTargetButton.Click += (_, _) =>
        {
            string? path = FileUi.PickFolder(Form, "选择智能整理的目标目录");
            if (path is not null) TargetDirectory.Text = path;
        };
        Mode.SelectionChanged += (_, _) => content.MoveTargetArea.Visibility = MoveFiles ? Visibility.Visible : Visibility.Collapsed;
        Form.Validate = () => MoveFiles && !Path.IsPathFullyQualified(TargetDirectory.Text.Trim()) ? "请选择完整的目标目录。" : null;
    }

    internal FileForm Form { get; }
    internal ComboBox Mode { get; }
    internal CheckBox ReadContent { get; }
    internal TextBox TargetDirectory { get; }
    internal ComboBox ConflictPolicy { get; }
    internal bool MoveFiles => Mode.SelectedIndex == 1;
}

/// <summary>可修改、可排除的本地分类建议；所有编辑仅修改待确认方案。</summary>
internal sealed class FileSmartOrganizationPreviewView
{
    private const int PageSize = 20;
    private readonly FileSmartOrganizationAnalysis _analysis;
    private readonly bool _moveFiles;
    private readonly SmartOrganizationPreviewContent _content;
    private readonly StackPanel _rows;
    private readonly TextBlock _summary;
    private readonly IReadOnlyList<FileCollection> _collections;
    private string[] _parentPathArray;
    private readonly List<Action> _parentEditorCleanupList = [];
    private readonly ComboBox _batchParent;
    private readonly Button _applyBatchParent;
    private readonly TextBlock _batchParentMessage;
    private int _page;

    internal FileSmartOrganizationPreviewView(Window owner, FileSmartOrganizationAnalysis analysis, bool moveFiles, IReadOnlyList<FileCollection> collections,
        IReadOnlyList<FileCollectionTreeNode>? collectionTree = null)
    {
        _analysis = analysis; _moveFiles = moveFiles; _collections = collections;
        IEnumerable<string> existingPaths = collectionTree is null ? collections.Select(collection => collection.Name) : EnumerateParentPaths(collectionTree, "");
        _parentPathArray = existingPaths.Concat(analysis.Items.Select(item => item.ParentCategoryPath))
            .Where(path => !string.IsNullOrWhiteSpace(path)).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.CurrentCultureIgnoreCase).ToArray();
        Form = new FileForm(owner, "智能整理 · 分类建议", moveFiles ? "预览移动路径" : "确认分类") { Width = 840 };
        _content = new SmartOrganizationPreviewContent();
        Form.Fields.Children.Add(_content);
        _content.ModeText.Text = moveFiles ? "整理方式：移动原文件，并同步团团内分类" : "整理方式：仅调整团团内分类 · 原文件位置不变";
        FileUi.SetThemeBrush(_content.ModeText, System.Windows.Controls.Control.ForegroundProperty, moveFiles ? FileUi.Caramel : FileUi.Ink);
        _rows = _content.RowsHost;
        _summary = _content.SummaryText;
        _batchParent = _content.BatchParentEditor.ParentChoice;
        _batchParent.ItemsSource = _parentPathArray;
        _batchParent.SelectedIndex = -1;
        _applyBatchParent = _content.BatchParentEditor.ApplyButton;
        _batchParentMessage = _content.BatchParentEditor.MessageText;
        _content.RecommendedButton.Click += (_, _) =>
        {
            foreach (FileSmartOrganizationItem item in _analysis.Items) item.IsSelected = item.CanApply && item.Suggestion.Confidence != FileSmartConfidence.Low && !item.Suggestion.HasConflictingSignals;
            RenderPage();
        };
        _content.ClearSelectionButton.Click += (_, _) =>
        {
            foreach (FileSmartOrganizationItem item in _analysis.Items) item.IsSelected = false;
            RenderPage();
        };
        _content.PreviousButton.Click += (_, _) => { _page--; RenderPage(); };
        _content.NextButton.Click += (_, _) => { _page++; RenderPage(); };
        _applyBatchParent.Click += (_, _) => ApplyBatchParent();
        Form.Validate = ValidateSelection;
        Form.Closed += (_, _) => ClearParentEditors();
        RenderPage();
    }

    internal FileForm Form { get; }

    private void UpdateSummary()
    {
        int selectedCount = _analysis.Items.Count(item => item.CanApply && item.IsSelected);
        _summary.Text = $"共 {_analysis.Items.Count} 份 · 已选 {selectedCount} 份 · 需要核对 {_analysis.Items.Count(item => item.CanApply && (item.Suggestion.Confidence == FileSmartConfidence.Low || item.Suggestion.HasConflictingSignals))} 份 · 暂不可处理 {_analysis.Items.Count(item => !item.CanApply)} 份";
        _applyBatchParent.Content = $"应用到已勾选 {selectedCount} 份";
        _applyBatchParent.IsEnabled = selectedCount > 0;
    }

    private void ApplyBatchParent()
    {
        FileSmartOrganizationItem[] selected = _analysis.Items.Where(item => item.IsSelected && item.CanApply).ToArray();
        string parentPath;
        try
        {
            if (selected.Length == 0) throw new ArgumentException("请先勾选需要调整父级的文件。");
            parentPath = FileSmartCategoryPath.NormalizeParent(_batchParent.Text);
            string? error = _moveFiles ? ValidateMoveFolderNames(FileSmartCategoryPath.GetSegments(parentPath)) : null;
            if (error is not null) throw new ArgumentException(error);
        }
        catch (ArgumentException exception)
        {
            _batchParentMessage.Text = exception.Message; FileUi.SetThemeBrush(_batchParentMessage, System.Windows.Controls.Control.ForegroundProperty, FileUi.Danger);
            return;
        }

        // 校验通过后一次修改全部勾选项；只改预览父级，不触及子分类、勾选状态或实际文件。
        foreach (FileSmartOrganizationItem item in selected) item.ParentCategoryPath = parentPath;
        if (parentPath.Length > 0 && !_parentPathArray.Contains(parentPath, StringComparer.OrdinalIgnoreCase))
        {
            _parentPathArray = _parentPathArray.Append(parentPath).Order(StringComparer.CurrentCultureIgnoreCase).ToArray();
            _batchParent.ItemsSource = _parentPathArray;
        }
        _batchParent.Text = parentPath;
        RenderPage();
        string destination = parentPath.Length == 0 ? "顶级分类" : parentPath;
        _batchParentMessage.Text = $"已调整 {selected.Length} 份预览的父级为“{destination}”，确认后生效。";
        FileUi.SetThemeBrush(_batchParentMessage, System.Windows.Controls.Control.ForegroundProperty, FileUi.Caramel);
    }

    private void RenderPage()
    {
        ClearParentEditors();
        UpdateSummary();
        int pageCount = Math.Max(1, (_analysis.Items.Count + PageSize - 1) / PageSize);
        _content.PreviousButton.IsEnabled = _page > 0;
        _content.PageLabel.Text = $"第 {_page + 1} / {pageCount} 页";
        _content.NextButton.IsEnabled = _page + 1 < pageCount;
        var rowList = new List<SmartSuggestionRow>();
        foreach (FileSmartOrganizationItem item in _analysis.Items.Skip(_page * PageSize).Take(PageSize))
        {
            var row = new SmartSuggestionRow();
            string confidence = item.Suggestion.Confidence switch { FileSmartConfidence.High => "依据明确", FileSmartConfidence.Medium => "建议核对", _ => "需要确认" };
            row.ConfidenceText.Text = item.CanApply ? confidence : "暂不可处理";
            CheckBox include = row.IncludeCheck;
            include.Content = Path.GetFileName(item.SourcePath); include.ToolTip = item.SourcePath;
            include.IsChecked = item.IsSelected && item.CanApply; include.IsEnabled = item.CanApply;
            include.Tag = "SmartSuggestionInclude:" + item.Id;
            include.Checked += (_, _) => { item.IsSelected = true; UpdateSummary(); };
            include.Unchecked += (_, _) => { item.IsSelected = false; UpdateSummary(); };
            row.ReasonText.Text = item.Suggestion.Reason;
            row.ContentStatusText.Text = item.ContentStatus;
            row.ContentStatusText.Visibility = item.ContentStatus.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            TextBlock pathPreview = row.PathPreview;
            pathPreview.Tag = "SmartSuggestionPath:" + item.Id;
            void UpdatePathPreview() => pathPreview.Text = "整理后：" + string.Join(" / ", new[] { item.ParentCategoryPath.Trim(), item.CollectionName.Trim() }.Where(part => part.Length > 0));
            ComboBox parent = row.ParentChoice;
            parent.ItemsSource = _parentPathArray; parent.SelectedIndex = -1;
            parent.Tag = "SmartSuggestionParent:" + item.Id; parent.IsEnabled = item.CanApply;
            parent.Text = item.ParentCategoryPath;
            DependencyPropertyDescriptor textDescriptor = DependencyPropertyDescriptor.FromProperty(ComboBox.TextProperty, typeof(ComboBox));
            EventHandler parentChanged = (_, _) => { item.ParentCategoryPath = parent.Text; UpdatePathPreview(); };
            textDescriptor.AddValueChanged(parent, parentChanged);
            // 分页和关窗时解除属性观察，避免已移出的编辑控件被保留。
            _parentEditorCleanupList.Add(() => textDescriptor.RemoveValueChanged(parent, parentChanged));
            TextBox category = row.CategoryInput;
            category.Text = item.CollectionName;
            category.Tag = "SmartSuggestionCategory:" + item.Id; category.IsEnabled = item.CanApply;
            category.ToolTip = _collections.Count == 0 ? "输入分类名称，确认后创建集合" : "已有集合：" + string.Join("、", _collections.Take(15).Select(collection => collection.Name));
            category.TextChanged += (_, _) => { item.CollectionName = category.Text; UpdatePathPreview(); };
            UpdatePathPreview();
            row.MessageText.Text = item.Message;
            FileUi.SetThemeBrush(row.MessageText, System.Windows.Controls.Control.ForegroundProperty, item.CanApply ? FileUi.Muted : FileUi.Danger);
            row.MessageText.Visibility = item.Message.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            rowList.Add(row);
        }
        // 先生成完整页面再同步替换内容，分页工具条和滚动宿主保留。
        _rows.Children.Clear();
        foreach (SmartSuggestionRow row in rowList) _rows.Children.Add(row);
        _content.EmptyNotice.Visibility = _analysis.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private string? ValidateSelection()
    {
        FileSmartOrganizationItem[] selected = _analysis.Items.Where(item => item.IsSelected && item.CanApply).ToArray();
        if (selected.Length == 0) return "请至少选择一份需要整理的文件。";
        foreach (FileSmartOrganizationItem item in selected)
        {
            string parent;
            string name;
            string[] segments;
            try
            {
                parent = FileSmartCategoryPath.NormalizeParent(item.ParentCategoryPath);
                name = FileSmartCategoryPath.NormalizeLeaf(item.CollectionName);
                segments = FileSmartCategoryPath.GetSegments(FileSmartCategoryPath.Combine(parent, name)).ToArray();
            }
            catch (ArgumentException exception) { return exception.Message; }
            string? error = _moveFiles ? ValidateMoveFolderNames(segments) : null;
            if (error is not null) return error;
            item.ParentCategoryPath = parent; item.CollectionName = name;
        }
        return null;
    }

    private static string? ValidateMoveFolderNames(IEnumerable<string> segments)
    {
        foreach (string segment in segments)
        {
            if (segment.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || segment is "." or ".." || segment.EndsWith('.') || segment.EndsWith(' '))
                return "移动文件时，每一级分类都必须是有效的文件夹名称。";
            string stem = segment.Split('.')[0];
            bool isReserved = stem.Equals("CON", StringComparison.OrdinalIgnoreCase) || stem.Equals("PRN", StringComparison.OrdinalIgnoreCase)
                || stem.Equals("AUX", StringComparison.OrdinalIgnoreCase) || stem.Equals("NUL", StringComparison.OrdinalIgnoreCase)
                || stem.Length == 4 && (stem.StartsWith("COM", StringComparison.OrdinalIgnoreCase) || stem.StartsWith("LPT", StringComparison.OrdinalIgnoreCase)) && (char.IsDigit(stem[3]) || stem[3] is '¹' or '²' or '³');
            if (isReserved) return "分类名称属于系统保留的文件夹名称，请修改。";
        }
        return null;
    }

    private void ClearParentEditors()
    {
        foreach (Action cleanup in _parentEditorCleanupList) cleanup();
        _parentEditorCleanupList.Clear();
    }

    private static IEnumerable<string> EnumerateParentPaths(IEnumerable<FileCollectionTreeNode> nodes, string parentPath)
    {
        foreach (FileCollectionTreeNode node in nodes)
        {
            // 旧的手工集合名可能含分隔符，不把这种字面名称误当成新的分类路径。
            if (node.Name.Contains('/') || node.Name.Contains('\\')) continue;
            string path = parentPath.Length == 0 ? node.Name : parentPath + " / " + node.Name;
            yield return path;
            foreach (string descendant in EnumerateParentPaths(node.Children, path)) yield return descendant;
        }
    }
}
