using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using Tuantuan.Data;
using Tuantuan.Desktop;

namespace Tuantuan.Features;

/// <summary>侧边多级分组树；父组包含子组内容，初始化不触发导航。</summary>
internal sealed class ContentGroupBar : UserControl, IDisposable
{
    private const string AllGroupsKey = "*";
    private readonly DataStore _store;
    private readonly ContentGroupKind _kind;
    private readonly Action _selectionChanged;
    private readonly TreeView _tree;
    private readonly TextBlock _error;
    private readonly Dictionary<string, TreeViewItem> _nodeDictionary = new(StringComparer.Ordinal);
    private readonly List<(TextBlock Text, int Depth)> _headerList = [];
    private readonly HashSet<string> _collapsedIdSet = new(StringComparer.Ordinal);
    private IReadOnlyList<ContentGroup> _groups = [];
    private string? _selectionKey = AllGroupsKey;
    private bool _isLoading;
    private bool _isDisposed;
    private int _isReloadQueued;

    internal ContentGroupBar(DataStore store, ContentGroupKind kind, Action selectionChanged)
    {
        _store = store;
        _kind = kind;
        _selectionChanged = selectionChanged;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;
        Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/Tuantuan;component/Resources/GroupStyles.xaml", UriKind.Relative) });
        var view = new ContentGroupView();
        _tree = view.GroupTree;
        _error = view.ErrorText;
        Content = view;
        view.AddButton.Click += (_, _) => RunGroupAction(() => OpenGroupEditor(null, null));
        var menu = new ContextMenu { PlacementTarget = view.ManageButton, Placement = PlacementMode.Bottom };
        menu.Opened += (_, _) => PopulateManagementMenu(menu, _selectionKey);
        view.ManageButton.ContextMenu = menu;
        view.ManageButton.Click += (_, _) => menu.IsOpen = true;
        AutomationProperties.SetName(_tree, kind == ContentGroupKind.Notes ? "备忘分组树" : "待办分组树");
        _tree.SelectedItemChanged += (_, _) =>
        {
            if (_isLoading || _isDisposed || _tree.SelectedItem is not TreeViewItem selected) return;
            string? key = selected.Tag as string;
            if (_selectionKey == key) return;
            _selectionKey = key;
            _selectionChanged();
        };
        _tree.SizeChanged += (_, _) => UpdateHeaderWidths();
        ReloadGroups(false);
        _store.Changed += QueueReloadGroups;
    }

    internal bool IsAllSelected => _selectionKey == AllGroupsKey;
    internal string? NewItemGroupId => IsAllSelected ? null : _selectionKey;

    /// <summary>父组筛选包含所有后代，未分组仅匹配无组记录。</summary>
    internal bool MatchesGroup(string? groupId)
    {
        if (IsAllSelected || _selectionKey == groupId) return true;
        if (_selectionKey is null || groupId is null) return false;
        var visited = new HashSet<string>(StringComparer.Ordinal);
        for (string? current = groupId; current is not null && visited.Add(current);
            current = _groups.FirstOrDefault(group => group.Id == current)?.ParentId)
            if (current == _selectionKey) return true;
        return false;
    }

    internal void SelectGroup(string? id, bool all = false)
    {
        if (_isDisposed) return;
        string? key = all ? AllGroupsKey : id;
        if (!_nodeDictionary.TryGetValue(key ?? "", out TreeViewItem? item)) item = _nodeDictionary[""];
        var visited = new HashSet<string>(StringComparer.Ordinal);
        string? parentId = _groups.FirstOrDefault(group => group.Id == item.Tag as string)?.ParentId;
        while (parentId is not null && visited.Add(parentId))
        {
            if (_nodeDictionary.TryGetValue(parentId, out TreeViewItem? parent)) parent.IsExpanded = true;
            parentId = _groups.FirstOrDefault(group => group.Id == parentId)?.ParentId;
        }
        item.IsSelected = true;
        item.BringIntoView();
    }

    internal MenuItem CreateMoveMenu(string? currentGroupId, Action<string?> move)
    {
        var menu = new MenuItem { Header = "移动到分组" };
        menu.Items.Add(CreateDestination("未分组", null, currentGroupId, move));
        AddDestinationGroups(menu, null, currentGroupId, move, new HashSet<string>(StringComparer.Ordinal), null);
        return menu;
    }

    public void Dispose()
    {
        if (_isDisposed) return;
        _isDisposed = true;
        _store.Changed -= QueueReloadGroups;
    }

    #region 树刷新与级联选择

    private void QueueReloadGroups()
    {
        if (_isDisposed || Dispatcher.HasShutdownStarted || Interlocked.Exchange(ref _isReloadQueued, 1) != 0) return;
        try
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
            {
                Interlocked.Exchange(ref _isReloadQueued, 0);
                if (!_isDisposed) RunGroupAction(() => ReloadGroups(true));
            });
        }
        catch (InvalidOperationException) when (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
        {
            Interlocked.Exchange(ref _isReloadQueued, 0);
        }
    }

    private void ReloadGroups(bool notify)
    {
        IReadOnlyList<ContentGroup> groups = _store.LoadGroups(_kind);
        if (notify && _groups.SequenceEqual(groups)) return;
        string? previous = _selectionKey;
        _groups = groups;
        _isLoading = true;
        try
        {
            _tree.Items.Clear();
            _nodeDictionary.Clear();
            _headerList.Clear();
            _tree.Items.Add(CreateNode(AllGroupsKey, "全部内容", 0));
            _tree.Items.Add(CreateNode(null, "未分组", 0));
            var visited = new HashSet<string>(StringComparer.Ordinal);
            foreach (ContentGroup group in groups.Where(group => group.ParentId is null))
                AddGroupNode(_tree.Items, group, 0, visited);
            // 非正常备份中的孤立或成环节点也保留入口，避免递归不终止或内容无法访问。
            foreach (ContentGroup group in groups.Where(group => !visited.Contains(group.Id)))
                AddGroupNode(_tree.Items, group, 0, visited);
            if (!_nodeDictionary.ContainsKey(_selectionKey ?? "")) _selectionKey = null;
            SelectGroup(_selectionKey, IsAllSelected);
        }
        finally { _isLoading = false; }
        UpdateHeaderWidths();
        if (notify && previous != _selectionKey) _selectionChanged();
    }

    private void AddGroupNode(ItemCollection target, ContentGroup group, int depth, HashSet<string> visited)
    {
        if (!visited.Add(group.Id)) return;
        TreeViewItem item = CreateNode(group.Id, group.Name, depth);
        var menu = new ContextMenu();
        item.ContextMenu = menu;
        menu.Opened += (_, _) => PopulateManagementMenu(menu, group.Id);
        foreach (ContentGroup child in _groups.Where(child => child.ParentId == group.Id))
            AddGroupNode(item.Items, child, depth + 1, visited);
        item.IsExpanded = !_collapsedIdSet.Contains(group.Id);
        target.Add(item);
    }

    private TreeViewItem CreateNode(string? id, string title, int depth)
    {
        var text = new TextBlock { Text = title, FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        _headerList.Add((text, depth));
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        var folder = new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse("M1,3 L6,3 L8,5 L15,5 L15,13 L1,13 Z"), Width = 12, Height = 11,
            Stretch = Stretch.Uniform, StrokeThickness = 1.1, Margin = new Thickness(0, 0, 5, 0), VerticalAlignment = VerticalAlignment.Center
        };
        folder.SetResourceReference(System.Windows.Shapes.Path.StrokeProperty, "MutedBrush");
        row.Children.Add(folder);
        row.Children.Add(text);
        var item = new TreeViewItem { Header = row, Tag = id, ToolTip = title };
        item.SetResourceReference(StyleProperty, "ContentGroupTreeItem");
        AutomationProperties.SetName(item, title);
        item.Expanded += (_, args) => { if (ReferenceEquals(args.OriginalSource, item) && !_isLoading && id is not null) _collapsedIdSet.Remove(id); };
        item.Collapsed += (_, args) => { if (ReferenceEquals(args.OriginalSource, item) && !_isLoading && id is not null) _collapsedIdSet.Add(id); };
        _nodeDictionary[id ?? ""] = item;
        return item;
    }

    private void UpdateHeaderWidths()
    {
        double width = _tree.ActualWidth > 0 ? _tree.ActualWidth : 132;
        foreach ((TextBlock text, int depth) in _headerList) text.MaxWidth = Math.Max(24, width - 43 - depth * 14);
    }

    #endregion

    #region 分组操作

    private void PopulateManagementMenu(ContextMenu menu, string? id)
    {
        menu.Items.Clear();
        ContentGroup? group = _groups.FirstOrDefault(value => value.Id == id);
        var root = new MenuItem { Header = "新建顶层分组" };
        root.Click += (_, _) => RunGroupAction(() => OpenGroupEditor(null, null));
        menu.Items.Add(root);
        var child = new MenuItem { Header = "新建子分组", IsEnabled = group is not null };
        child.Click += (_, _) => RunGroupAction(() => OpenGroupEditor(null, group!.Id));
        menu.Items.Add(child);
        var rename = new MenuItem { Header = "重命名分组", IsEnabled = group is not null };
        rename.Click += (_, _) => RunGroupAction(() => OpenGroupEditor(group, group?.ParentId));
        menu.Items.Add(rename);
        var move = new MenuItem { Header = "移动分组", IsEnabled = group is not null };
        if (group is not null)
        {
            Action<string?> moveGroup = parentId => RunGroupAction(() => { _store.MoveGroup(group.Id, parentId); ReloadGroups(true); });
            move.Items.Add(CreateDestination("顶层", null, group.ParentId, moveGroup));
            AddDestinationGroups(move, null, group.ParentId, moveGroup, new HashSet<string>(StringComparer.Ordinal), group.Id);
        }
        menu.Items.Add(move);
        var delete = new MenuItem { Header = "删除分组及子分组", IsEnabled = group is not null };
        delete.Click += (_, _) => RunGroupAction(() => DeleteGroup(group!));
        menu.Items.Add(delete);
    }

    private void AddDestinationGroups(MenuItem parent, string? parentId, string? current, Action<string?> move,
        HashSet<string> visited, string? excludedRoot)
    {
        foreach (ContentGroup group in _groups.Where(group => group.ParentId == parentId))
        {
            if (group.Id == excludedRoot || !visited.Add(group.Id)) continue;
            if (!_groups.Any(child => child.ParentId == group.Id && child.Id != excludedRoot))
                parent.Items.Add(CreateDestination(group.Name, group.Id, current, move));
            else
            {
                var branch = new MenuItem { Header = group.Name };
                branch.Items.Add(CreateDestination("放入此分组", group.Id, current, move));
                branch.Items.Add(new Separator());
                AddDestinationGroups(branch, group.Id, current, move, visited, excludedRoot);
                parent.Items.Add(branch);
            }
        }
    }

    private static MenuItem CreateDestination(string title, string? id, string? current, Action<string?> move)
    {
        var item = new MenuItem { Header = title, Tag = id, IsCheckable = true, IsChecked = id == current, IsEnabled = id != current };
        item.Click += (_, _) => move(id);
        return item;
    }

    private void OpenGroupEditor(ContentGroup? group, string? parentId)
    {
        var editor = new ContentGroupEditorWindow(_store, _kind, group, id => { ReloadGroups(false); SelectGroup(id); }, parentId);
        Window? owner = Window.GetWindow(this);
        if (owner is not null) editor.Owner = owner;
        editor.ShowDialog();
    }

    private void DeleteGroup(ContentGroup group)
    {
        if (!CompanionDialog.Confirm(Window.GetWindow(this), "删除分组",
            $"删除“{group.Name}”及其所有子分组？\n其中的内容都会移回“未分组”，不会删除内容。", "删除分组", "保留分组")) return;
        _store.DeleteGroup(group.Id);
        ReloadGroups(true);
    }

    private void RunGroupAction(Action action)
    {
        try { action(); _error.Visibility = Visibility.Collapsed; }
        catch (Exception exception)
        {
            _error.Text = "分组操作未成功。" + exception.Message;
            _error.ToolTip = _error.Text;
            _error.Visibility = Visibility.Visible;
        }
    }

    #endregion
}

/// <summary>分组名称编辑器；新建时保留父节点，取消不写入。</summary>
internal sealed class ContentGroupEditorWindow : CardWindow
{
    internal ContentGroupEditorWindow(DataStore store, ContentGroupKind kind, ContentGroup? group, Action<string> saved, string? parentId = null)
        : base(group is null ? "新建分组" : "重命名分组", "", "#EBF8F6", 330, 260)
    {
        MinWidth = 300;
        MinHeight = 240;
        var view = new ContentGroupEditorView();
        TextBox name = view.NameBox;
        name.Text = group?.Name ?? "";
        view.SaveButton.Click += (_, _) => RunAction(() =>
        {
            string id;
            if (group is null) id = store.CreateGroup(kind, name.Text, parentId).Id;
            else { store.RenameGroup(group.Id, name.Text); id = group.Id; }
            saved(id);
            Close();
        }, "分组未保存");
        view.CancelButton.Click += (_, _) => Close();
        Body.Children.Add(view);
        Loaded += (_, _) => { name.Focus(); name.SelectAll(); };
    }
}
