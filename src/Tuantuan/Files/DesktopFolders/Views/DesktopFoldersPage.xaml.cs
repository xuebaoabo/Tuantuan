using System.ComponentModel;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;

namespace Tuantuan.Files.Views;

/// <summary>选择显示在桌面的收纳集合；此页只读取目录和文件元数据，不移动原文件。</summary>
public sealed partial class DesktopFoldersPage : UserControl
{
    private readonly FileAssistantService? _service;
    private readonly List<DesktopFolderChoice> _choiceList = [];
    private Dictionary<string, FileDesktopFolderDisplayMode> _savedModeDictionary = new(StringComparer.Ordinal);
    private string _treeSignature = "";
    private string _previewSignature = "";
    private string? _previewNodeKey;
    private bool _isSynchronizing;
    private bool _isObservingTheme;

    /// <summary>提供独立 XAML 设计入口，不读取目录或应用设置。</summary>
    public DesktopFoldersPage()
    {
        InitializeComponent();
        StackPreview.MenuButton.Visibility = Visibility.Collapsed;
        StackPreview.ContextMenuOpening += (_, arguments) => arguments.Handled = true;
        Loaded += (_, _) =>
        {
            if (_service is null || _isObservingTheme) return;
            _isObservingTheme = true;
            FileTheme.Changed += UpdatePreviewTheme;
            UpdatePreviewTheme();
        };
        Unloaded += (_, _) =>
        {
            if (!_isObservingTheme) return;
            _isObservingTheme = false;
            FileTheme.Changed -= UpdatePreviewTheme;
        };
    }

    internal DesktopFoldersPage(FileAssistantService service) : this()
    {
        _service = service;
        UpdatePreviewTheme();
    }

    /// <summary>重新读取集合层级并设置本地勾选草稿；父子集合的选择彼此独立。</summary>
    internal void ReloadChoices(IReadOnlyCollection<string> selectedNodeKeys)
    {
        ArgumentNullException.ThrowIfNull(selectedNodeKeys);
        if (_service is null) return;
        SynchronizePlacements(new FileDesktopFolderSettings(_service.Store).Load());
        var selectedKeySet = selectedNodeKeys.ToHashSet(StringComparer.Ordinal);
        _isSynchronizing = true;
        try
        {
            foreach (DesktopFolderChoice choice in _choiceList) choice.IsSelected = selectedKeySet.Contains(choice.Key);
        }
        finally { _isSynchronizing = false; }
        UpdateSelectionSummary();
        UpdatePreview(_choiceList.FirstOrDefault(choice => choice.IsSelected));
    }

    /// <summary>重新加载已保存的显示选择及每个集合的显示方式；不写入设置。</summary>
    internal void ReloadPlacements(IReadOnlyCollection<FileDesktopFolderPlacement> placements)
        => SynchronizePlacements(placements, preserveDraft: false);

    /// <summary>合并最新层级和外部显示设置；保留逐节点尚未应用的选择及模式草稿。</summary>
    internal void SynchronizePlacements(IReadOnlyCollection<FileDesktopFolderPlacement> placements,
        IReadOnlyList<FileCollectionTreeNode>? roots = null, bool preserveDraft = true, string? discardDraftNodeKey = null)
    {
        ArgumentNullException.ThrowIfNull(placements);
        if (_service is null) return;

        Dictionary<string, FileDesktopFolderDisplayMode> modeDictionary = placements.ToDictionary(placement => placement.NodeKey, placement => placement.DisplayMode, StringComparer.Ordinal);
        var draftDictionary = new Dictionary<string, ChoiceState>(StringComparer.Ordinal);
        if (preserveDraft)
        {
            foreach (DesktopFolderChoice choice in _choiceList)
            {
                if (choice.Key == discardDraftNodeKey) continue;
                var current = new ChoiceState(choice.IsSelected, choice.DisplayMode);
                var saved = new ChoiceState(_savedModeDictionary.ContainsKey(choice.Key),
                    _savedModeDictionary.GetValueOrDefault(choice.Key, FileDesktopFolderDisplayMode.Desktop));
                if (current != saved) draftDictionary[choice.Key] = current;
            }
        }
        Dictionary<string, bool> expansionDictionary = _choiceList.ToDictionary(choice => choice.Key, choice => choice.IsExpanded, StringComparer.Ordinal);
        roots ??= _service.LoadCollectionTree();
        string treeSignature = JsonSerializer.Serialize(roots);
        _isSynchronizing = true;
        try
        {
            if (_treeSignature != treeSignature)
            {
                _choiceList.Clear();
                ChoiceTree.ItemsSource = roots.Select(node => CreateChoice(node, modeDictionary, expansionDictionary)).ToArray();
                _treeSignature = treeSignature;
            }
            foreach (DesktopFolderChoice choice in _choiceList)
            {
                ChoiceState desired = draftDictionary.GetValueOrDefault(choice.Key)
                    ?? new ChoiceState(modeDictionary.ContainsKey(choice.Key), modeDictionary.GetValueOrDefault(choice.Key, FileDesktopFolderDisplayMode.Desktop));
                choice.IsSelected = desired.IsSelected;
                choice.DisplayModeIndex = (int)desired.DisplayMode;
            }
            _savedModeDictionary = modeDictionary;
        }
        finally { _isSynchronizing = false; }
        EmptyText.Visibility = _choiceList.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ChoiceTree.Visibility = _choiceList.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        UpdateSelectionSummary();
        UpdatePreview(_choiceList.FirstOrDefault(choice => choice.Key == _previewNodeKey && choice.IsSelected)
            ?? _choiceList.FirstOrDefault(choice => choice.IsSelected));
    }

    /// <summary>返回当前独立勾选的集合节点身份；持久化与桌面应用由调用方负责。</summary>
    internal string[] GetSelectedNodeKeys() => _choiceList.Where(choice => choice.IsSelected).Select(choice => choice.Key).ToArray();

    /// <summary>返回勾选集合及其显示方式；调用方可一次应用，保留设置中的最新位置。</summary>
    internal IReadOnlyDictionary<string, FileDesktopFolderDisplayMode> GetSelectedDisplayModes() => _choiceList
        .Where(choice => choice.IsSelected).ToDictionary(choice => choice.Key, choice => choice.DisplayMode, StringComparer.Ordinal);

    private DesktopFolderChoice CreateChoice(FileCollectionTreeNode node, IReadOnlyDictionary<string, FileDesktopFolderDisplayMode> selectedModes, IReadOnlyDictionary<string, bool> expansionDictionary)
    {
        int fileCount = node.CollectionIds.Count == 1 && node.Collection is not null
            ? node.Collection.FileCount : _service!.Catalog.CountFiles(new FileQuery { CollectionIds = node.CollectionIds });
        var choice = new DesktopFolderChoice(node, fileCount, selectedModes.ContainsKey(node.Key), expansionDictionary.GetValueOrDefault(node.Key, true),
            selectedModes.GetValueOrDefault(node.Key, FileDesktopFolderDisplayMode.Desktop));
        _choiceList.Add(choice);
        choice.Children = node.Children.Select(child => CreateChoice(child, selectedModes, expansionDictionary)).ToArray();
        choice.PropertyChanged += (_, arguments) =>
        {
            if (_isSynchronizing) return;
            if (arguments.PropertyName == nameof(DesktopFolderChoice.DisplayModeIndex)) UpdateSelectionSummary();
            if (arguments.PropertyName != nameof(DesktopFolderChoice.IsSelected)) return;
            UpdateSelectionSummary();
            UpdatePreview(choice.IsSelected ? choice : _choiceList.FirstOrDefault(candidate => candidate.IsSelected));
        };
        return choice;
    }

    private void UpdateSelectionSummary()
    {
        int desktopCount = _choiceList.Count(choice => choice.IsSelected && choice.DisplayMode == FileDesktopFolderDisplayMode.Desktop);
        int floatingCount = _choiceList.Count(choice => choice.IsSelected && choice.DisplayMode == FileDesktopFolderDisplayMode.Floating);
        SelectionCountText.Text = $"已选择 {desktopCount + floatingCount} 个文件夹 · 桌面 {desktopCount} · 悬浮 {floatingCount}";
    }

    private void UpdatePreview(DesktopFolderChoice? choice)
    {
        _previewNodeKey = choice?.Key;
        StackPreview.FolderName = choice?.Name ?? "选择一个文件夹";
        StackPreview.Summary = choice is null ? "勾选左侧集合后查看预览" : $"{choice.FileCount} 个文件";
        IReadOnlyList<ManagedFile> files = choice is null ? [] : _service!.Catalog.LoadFiles(new FileQuery
        {
            CollectionIds = choice.Node.CollectionIds,
            SortBy = "name",
            Descending = false,
            Limit = 4
        });
        string signature = choice?.Key + "|" + JsonSerializer.Serialize(files);
        if (_previewSignature == signature) return;
        _previewSignature = signature;
        StackPreview.Cards = files.Select(file => new DesktopFolderWindow.DesktopFileRow(null, file)).ToArray();
    }

    private void UpdatePreviewTheme()
    {
        if (Dispatcher.CheckAccess()) StackPreview.IsDark = FileTheme.EffectiveMode == FileTheme.DarkMode;
        else Dispatcher.InvokeAsync(() =>
        {
            if (_isObservingTheme) StackPreview.IsDark = FileTheme.EffectiveMode == FileTheme.DarkMode;
        });
    }

    private sealed record ChoiceState(bool IsSelected, FileDesktopFolderDisplayMode DisplayMode);

    private sealed class DesktopFolderChoice(FileCollectionTreeNode node, int fileCount, bool isSelected, bool isExpanded, FileDesktopFolderDisplayMode displayMode) : INotifyPropertyChanged
    {
        private bool _isSelected = isSelected;
        private bool _isExpanded = isExpanded;
        private FileDesktopFolderDisplayMode _displayMode = displayMode;

        internal FileCollectionTreeNode Node { get; } = node;
        public string Key => Node.Key;
        public string Name => Node.Name;
        public string FullName => Node.FullName;
        public int FileCount { get; } = fileCount;
        public IReadOnlyList<DesktopFolderChoice> Children { get; internal set; } = [];
        internal FileDesktopFolderDisplayMode DisplayMode => _displayMode;
        public int DisplayModeIndex
        {
            get => (int)_displayMode;
            set
            {
                var updatedMode = (FileDesktopFolderDisplayMode)value;
                if (!Enum.IsDefined(updatedMode) || updatedMode == _displayMode) return;
                _displayMode = updatedMode;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DisplayModeIndex)));
            }
        }
        public bool IsSelected
        {
            get => _isSelected;
            set
            {
                if (_isSelected == value) return;
                _isSelected = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
            }
        }
        public bool IsExpanded
        {
            get => _isExpanded;
            set
            {
                if (_isExpanded == value) return;
                _isExpanded = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsExpanded)));
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
    }
}
