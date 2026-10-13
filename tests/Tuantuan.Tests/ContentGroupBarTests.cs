using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using Tuantuan.Data;
using Tuantuan.Features;
using Xunit;

namespace Tuantuan.Tests;

[Collection("Hidden WPF draft lifecycle")]
public sealed class ContentGroupBarTests(HiddenWpfHost host)
{
    [Fact]
    public void Constructor_IndependentGroups_IsQuietAndFiltersAllUngroupedAndNamed()
    {
        RunWithStore(store =>
        {
            ContentGroup notes = store.CreateGroup(ContentGroupKind.Notes, "工作");
            ContentGroup todos = store.CreateGroup(ContentGroupKind.Todos, "工作");
            int changes = 0;
            using var bar = new ContentGroupBar(store, ContentGroupKind.Notes, () => changes++);
            Assert.Equal(0, changes);
            Assert.Empty(Descendants(bar).OfType<ComboBox>());
            TreeView tree = Assert.Single(Descendants(bar).OfType<TreeView>());
            Assert.Equal("备忘分组树", AutomationProperties.GetName(tree));
            Assert.True(bar.MatchesGroup(null));
            Assert.True(bar.MatchesGroup(notes.Id));
            Assert.Null(bar.NewItemGroupId);
            bar.SelectGroup(notes.Id);
            Assert.Equal(notes.Id, bar.NewItemGroupId);
            Assert.True(bar.MatchesGroup(notes.Id));
            Assert.False(bar.MatchesGroup(null));
            MenuItem move = bar.CreateMoveMenu(notes.Id, _ => { });
            Assert.Equal(2, move.Items.Count);
            Assert.DoesNotContain(move.Items.OfType<MenuItem>(), item => Equals(item.Tag, todos.Id));
            bar.SelectGroup(null);
            Assert.True(bar.MatchesGroup(null));
            Assert.False(bar.MatchesGroup(notes.Id));
            bar.SelectGroup(null, all: true);
            Assert.True(bar.MatchesGroup(notes.Id));
        });
    }

    [Fact]
    public void StoreChanges_DeleteSelectedGroup_FallsBackToUngroupedAndStopsAfterDisposal()
    {
        RunWithStore(store =>
        {
            ContentGroup group = store.CreateGroup(ContentGroupKind.Todos, "项目");
            var todo = new TodoItem { Title = "进行中记录", GroupId = group.Id, IsInProgress = true };
            store.SaveTodo(todo);
            int changes = 0;
            var bar = new ContentGroupBar(store, ContentGroupKind.Todos, () => changes++);
            try
            {
                bar.SelectGroup(group.Id);
                int before = changes;
                store.CreateGroup(ContentGroupKind.Notes, "备忘专用");
                DrainPendingRefresh();
                Assert.Equal(before, changes);
                store.DeleteGroup(group.Id);
                DrainPendingRefresh();
                Assert.True(bar.MatchesGroup(null));
                Assert.False(bar.MatchesGroup(group.Id));
                Assert.Equal(TodoStatus.InProgress, Assert.Single(store.LoadTodos()).Status);
                Assert.Null(Assert.Single(store.LoadTodos()).GroupId);
                before = changes;
                bar.Dispose();
                store.CreateGroup(ContentGroupKind.Todos, "关闭后");
                DrainPendingRefresh();
                Assert.Equal(before, changes);
            }
            finally { bar.Dispose(); }
        });
    }

    [Fact]
    public void Editor_SaveCreatesAndRenamePreservesId_ClosingWithoutSaveDoesNothing()
    {
        RunWithStore(store =>
        {
            string? savedId = null;
            var canceled = new ContentGroupEditorWindow(store, ContentGroupKind.Notes, null, _ => throw new InvalidOperationException());
            NameBox(canceled).Text = "不保存";
            canceled.Close();
            Assert.Empty(store.LoadGroups(ContentGroupKind.Notes));
            var editor = new ContentGroupEditorWindow(store, ContentGroupKind.Notes, null, id => savedId = id);
            NameBox(editor).Text = "  工作  ";
            SaveButton(editor).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            ContentGroup created = Assert.Single(store.LoadGroups(ContentGroupKind.Notes));
            Assert.Equal("工作", created.Name);
            Assert.Equal(created.Id, savedId);
            var rename = new ContentGroupEditorWindow(store, ContentGroupKind.Notes, created, id => savedId = id);
            NameBox(rename).Text = "项目资料";
            SaveButton(rename).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(created.Id, Assert.Single(store.LoadGroups(ContentGroupKind.Notes)).Id);
            Assert.Equal("项目资料", Assert.Single(store.LoadGroups(ContentGroupKind.Notes)).Name);
            Assert.Empty(store.LoadGroups(ContentGroupKind.Todos));
            Assert.Equal(IntPtr.Zero, new WindowInteropHelper(rename).Handle);
        });
    }

    [Fact]
    public void Editor_InvalidOrDuplicateName_KeepsInputAndDoesNotClaimSuccess()
    {
        RunWithStore(store =>
        {
            store.CreateGroup(ContentGroupKind.Todos, "工作");
            int successes = 0;
            var editor = new ContentGroupEditorWindow(store, ContentGroupKind.Todos, null, _ => successes++);
            bool closed = false;
            editor.Closed += (_, _) => closed = true;
            try
            {
                foreach (string name in new[] { "   ", "工作" })
                {
                    NameBox(editor).Text = name;
                    SaveButton(editor).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Assert.Equal(name, NameBox(editor).Text);
                    Assert.Equal(0, successes);
                    Assert.False(closed);
                    Assert.Single(store.LoadGroups(ContentGroupKind.Todos));
                    Assert.Contains(Descendants(editor).OfType<TextBlock>(), text => text.Text.Contains("分组未保存", StringComparison.Ordinal));
                }
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(editor).Handle);
            }
            finally { editor.Close(); }
        });
    }

    [Fact]
    public void Hierarchy_ParentSelection_MatchesDescendantsWithoutOtherBranches()
    {
        RunWithStore(store =>
        {
            ContentGroup parent = store.CreateGroup(ContentGroupKind.Notes, "项目");
            ContentGroup child = store.CreateGroup(ContentGroupKind.Notes, "研发", parent.Id);
            ContentGroup leaf = store.CreateGroup(ContentGroupKind.Notes, "资料", child.Id);
            ContentGroup other = store.CreateGroup(ContentGroupKind.Notes, "生活");
            using var bar = new ContentGroupBar(store, ContentGroupKind.Notes, () => { });
            bar.SelectGroup(parent.Id);
            Assert.True(bar.MatchesGroup(parent.Id));
            Assert.True(bar.MatchesGroup(child.Id));
            Assert.True(bar.MatchesGroup(leaf.Id));
            Assert.False(bar.MatchesGroup(other.Id));
            Assert.False(bar.MatchesGroup(null));
            Assert.Equal(parent.Id, bar.NewItemGroupId);
            bar.SelectGroup(child.Id);
            Assert.False(bar.MatchesGroup(parent.Id));
            Assert.True(bar.MatchesGroup(child.Id));
            Assert.True(bar.MatchesGroup(leaf.Id));
            TreeViewItem parentNode = FindNode(bar, parent.Id);
            Assert.Same(parentNode, FindNode(bar, child.Id).Parent);
            Assert.Same(FindNode(bar, child.Id), FindNode(bar, leaf.Id).Parent);
        });
    }

    [Fact]
    public void RenameGroup_RebuildsLabelsWithoutResettingExpansionOrSelection()
    {
        RunWithStore(store =>
        {
            ContentGroup collapsed = store.CreateGroup(ContentGroupKind.Todos, "收起的项目");
            ContentGroup collapsedChild = store.CreateGroup(ContentGroupKind.Todos, "旧子组名", collapsed.Id);
            ContentGroup expanded = store.CreateGroup(ContentGroupKind.Todos, "展开的项目");
            store.CreateGroup(ContentGroupKind.Todos, "下属资料", expanded.Id);
            int changes = 0;
            using var bar = new ContentGroupBar(store, ContentGroupKind.Todos, () => changes++);
            FindNode(bar, collapsed.Id).IsExpanded = false;
            FindNode(bar, expanded.Id).IsExpanded = true;
            bar.SelectGroup(expanded.Id);
            int beforeRename = changes;
            store.RenameGroup(collapsedChild.Id, "新的子组名称");
            DrainPendingRefresh();
            Assert.False(FindNode(bar, collapsed.Id).IsExpanded);
            Assert.True(FindNode(bar, expanded.Id).IsExpanded);
            Assert.True(FindNode(bar, expanded.Id).IsSelected);
            Assert.Equal("新的子组名称", AutomationProperties.GetName(FindNode(bar, collapsedChild.Id)));
            Assert.Equal(expanded.Id, bar.NewItemGroupId);
            Assert.Equal(beforeRename, changes);
        });
    }

    [Fact]
    public void SelectGroup_Descendant_ExpandsBothAncestors()
    {
        RunWithStore(store =>
        {
            ContentGroup parent = store.CreateGroup(ContentGroupKind.Notes, "项目");
            ContentGroup child = store.CreateGroup(ContentGroupKind.Notes, "研发", parent.Id);
            ContentGroup leaf = store.CreateGroup(ContentGroupKind.Notes, "第一阶段", child.Id);
            using var bar = new ContentGroupBar(store, ContentGroupKind.Notes, () => { });
            FindNode(bar, child.Id).IsExpanded = false;
            FindNode(bar, parent.Id).IsExpanded = false;
            bar.SelectGroup(leaf.Id);
            Assert.True(FindNode(bar, parent.Id).IsExpanded);
            Assert.True(FindNode(bar, child.Id).IsExpanded);
            Assert.True(FindNode(bar, leaf.Id).IsSelected);
            Assert.Equal(leaf.Id, bar.NewItemGroupId);
            Assert.False(bar.IsAllSelected);
        });
    }

    [Fact]
    public void MoveMenu_Hierarchy_ProvidesActionableParentAndChildDestinations()
    {
        RunWithStore(store =>
        {
            ContentGroup parent = store.CreateGroup(ContentGroupKind.Notes, "项目");
            ContentGroup child = store.CreateGroup(ContentGroupKind.Notes, "研发", parent.Id);
            ContentGroup leaf = store.CreateGroup(ContentGroupKind.Notes, "资料", child.Id);
            ContentGroup unrelated = store.CreateGroup(ContentGroupKind.Todos, "其他类型");
            var selectedList = new List<string?>();
            using var bar = new ContentGroupBar(store, ContentGroupKind.Notes, () => { });
            MenuItem menu = bar.CreateMoveMenu(null, selectedList.Add);
            MenuItem parentBranch = Assert.Single(menu.Items.OfType<MenuItem>(), item => Equals(item.Header, parent.Name));
            MenuItem parentChoice = Assert.Single(parentBranch.Items.OfType<MenuItem>(), item => Equals(item.Tag, parent.Id));
            Assert.Equal("放入此分组", parentChoice.Header);
            parentChoice.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            MenuItem childChoice = Assert.Single(MenuItems(menu), item => item.IsCheckable && Equals(item.Tag, child.Id));
            childChoice.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            MenuItem leafChoice = Assert.Single(MenuItems(menu), item => item.IsCheckable && Equals(item.Tag, leaf.Id));
            leafChoice.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Assert.Equal(new[] { parent.Id, child.Id, leaf.Id }, selectedList);
            Assert.DoesNotContain(MenuItems(menu), item => Equals(item.Tag, unrelated.Id));
            MenuItem currentMenu = bar.CreateMoveMenu(child.Id, _ => throw new InvalidOperationException());
            MenuItem current = Assert.Single(MenuItems(currentMenu), item => item.IsCheckable && Equals(item.Tag, child.Id));
            Assert.True(current.IsChecked);
            Assert.False(current.IsEnabled);
        });
    }

    [Fact]
    public void Editor_NewSubgroup_AssignsParentAndKeepsItWhenRenamed()
    {
        RunWithStore(store =>
        {
            ContentGroup parent = store.CreateGroup(ContentGroupKind.Notes, "项目");
            string? savedId = null;
            var editor = new ContentGroupEditorWindow(store, ContentGroupKind.Notes, null, id => savedId = id, parent.Id);
            NameBox(editor).Text = "子项目";
            SaveButton(editor).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            ContentGroup child = Assert.Single(store.LoadGroups(ContentGroupKind.Notes), group => group.Id != parent.Id);
            Assert.Equal(parent.Id, child.ParentId);
            Assert.Equal(child.Id, savedId);
            var rename = new ContentGroupEditorWindow(store, ContentGroupKind.Notes, child, _ => { });
            NameBox(rename).Text = "子项目改名";
            SaveButton(rename).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            ContentGroup renamed = store.LoadGroups(ContentGroupKind.Notes).Single(group => group.Id == child.Id);
            Assert.Equal(parent.Id, renamed.ParentId);
            Assert.Equal("子项目改名", renamed.Name);
            Assert.Equal(IntPtr.Zero, new WindowInteropHelper(rename).Handle);
        });
    }

    private static TextBox NameBox(Window window) => Assert.Single(Descendants(window).OfType<TextBox>(),
        box => AutomationProperties.GetName(box) == "分组名称");

    private static Button SaveButton(Window window) => Assert.Single(Descendants(window).OfType<Button>(), button => Equals(button.Content, "保存分组"));

    private static TreeViewItem FindNode(ContentGroupBar bar, string id) =>
        Assert.Single(Descendants(bar).OfType<TreeViewItem>(), item => Equals(item.Tag, id));

    private static IEnumerable<MenuItem> MenuItems(MenuItem parent)
    {
        foreach (MenuItem item in parent.Items.OfType<MenuItem>())
        {
            yield return item;
            foreach (MenuItem descendant in MenuItems(item)) yield return descendant;
        }
    }

    private void RunWithStore(Action<DataStore> action)
    {
        string directory = Path.Combine(Path.GetTempPath(), "TuantuanGroupBarTests", Guid.NewGuid().ToString("N"));
        try
        {
            host.Run(() =>
            {
                var store = new DataStore(directory);
                store.Initialize();
                action(store);
                DrainPendingRefresh();
            });
        }
        finally { Directory.Delete(directory, true); }
    }

    private static void DrainPendingRefresh()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ContextIdle, () => frame.Continue = false);
        Dispatcher.PushFrame(frame);
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        foreach (object child in LogicalTreeHelper.GetChildren(root))
        {
            if (child is not DependencyObject node) continue;
            yield return node;
            foreach (DependencyObject descendant in Descendants(node)) yield return descendant;
        }
    }
}
