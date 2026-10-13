using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Data.Sqlite;
using Tuantuan.Data;
using Tuantuan.Desktop;
using Tuantuan.Features;
using Xunit;

namespace Tuantuan.Tests;

/// <summary>备忘分组使用隔离数据和隐藏控件，验证筛选、移动与自动保存，不显示真实弹窗。</summary>
[Collection("Hidden WPF draft lifecycle")]
public sealed class NoteGroupWindowTests(HiddenWpfHost host)
{
    [Fact]
    public void GroupSelection_CombinedWithSearch_FiltersOnlyMatchingNotes()
    {
        RunWithStore(store =>
        {
            ContentGroup work = store.CreateGroup(ContentGroupKind.Notes, "工作");
            ContentGroup life = store.CreateGroup(ContentGroupKind.Notes, "生活");
            store.CreateGroup(ContentGroupKind.Todos, "待办专属");
            store.SaveNote(new Note { Title = "项目目标", Body = "工作正文", GroupId = work.Id });
            store.SaveNote(new Note { Title = "工作日志", Body = "日志正文", GroupId = work.Id });
            store.SaveNote(new Note { Title = "生活目标", GroupId = life.Id });
            store.SaveNote(new Note { Title = "随手记录" });
            var window = new NotesWindow(store);
            try
            {
                ContentGroupBar groups = Field<ContentGroupBar>(window, "_groupBar");
                groups.SelectGroup(work.Id);
                Assert.Equal(new[] { "工作日志", "项目目标" }, NoteTitles(window).OrderBy(title => title, StringComparer.Ordinal));
                Field<TextBox>(window, "_searchBox").Text = "目标";
                Assert.Equal("项目目标", Assert.Single(NoteTitles(window)));
                groups.SelectGroup(life.Id);
                Assert.Equal("生活目标", Assert.Single(NoteTitles(window)));
                Field<TextBox>(window, "_searchBox").Clear();
                groups.SelectGroup(null);
                Assert.Equal("随手记录", Assert.Single(NoteTitles(window)));
                groups.SelectGroup(null, all: true);
                Assert.Equal(4, NoteTitles(window).Count);
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window).Handle);
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void GroupTree_ParentAndChildSelection_IncludesDescendantsAndCombinesWithSearch()
    {
        RunWithStore(store =>
        {
            ContentGroup rootGroup = store.CreateGroup(ContentGroupKind.Notes, "项目");
            ContentGroup child = store.CreateGroup(ContentGroupKind.Notes, "研发", rootGroup.Id);
            ContentGroup leaf = store.CreateGroup(ContentGroupKind.Notes, "第一阶段", child.Id);
            ContentGroup unrelated = store.CreateGroup(ContentGroupKind.Notes, "个人");
            store.SaveNote(new Note { Title = "项目共同约定", GroupId = rootGroup.Id });
            store.SaveNote(new Note { Title = "研发共同约定", GroupId = child.Id });
            store.SaveNote(new Note { Title = "阶段记录", GroupId = leaf.Id });
            store.SaveNote(new Note { Title = "个人记录", GroupId = unrelated.Id });
            var window = new NotesWindow(store);
            try
            {
                ContentGroupBar groups = Field<ContentGroupBar>(window, "_groupBar");
                groups.SelectGroup(rootGroup.Id);
                Assert.Equal(3, NoteTitles(window).Count);
                Assert.DoesNotContain("个人记录", NoteTitles(window));
                Field<TextBox>(window, "_searchBox").Text = "共同";
                Assert.Equal(2, NoteTitles(window).Count);
                groups.SelectGroup(child.Id);
                Assert.Equal("研发共同约定", Assert.Single(NoteTitles(window)));
                Field<TextBox>(window, "_searchBox").Clear();
                Assert.Equal(2, NoteTitles(window).Count);
                groups.SelectGroup(leaf.Id);
                Assert.Equal("阶段记录", Assert.Single(NoteTitles(window)));
                Assert.Single(Descendants(groups).OfType<TreeView>());
                groups.SelectGroup(rootGroup.Id);
                store.MoveGroup(child.Id, unrelated.Id);
                DrainPendingRefresh();
                Assert.Equal("项目共同约定", Assert.Single(NoteTitles(window)));
                groups.SelectGroup(unrelated.Id);
                Assert.Equal(3, NoteTitles(window).Count);
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void SelectSidebarGroup_WhileEditing_SavesBodyBeforeReturningToSelectedList()
    {
        RunWithStore(store =>
        {
            ContentGroup first = store.CreateGroup(ContentGroupKind.Notes, "正在编辑的分组");
            ContentGroup second = store.CreateGroup(ContentGroupKind.Notes, "切换目标");
            var note = new Note { Title = "待保存正文", Body = "原文", GroupId = first.Id };
            store.SaveNote(note);
            store.SaveNote(new Note { Title = "目标分组记录", GroupId = second.Id });
            var window = new NotesWindow(store);
            try
            {
                ContentGroupBar groups = Field<ContentGroupBar>(window, "_groupBar");
                groups.SelectGroup(first.Id);
                FindNamedButton(window, "编辑备忘：" + note.Title).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Field<TextBox>(window, "_bodyBox").Text = "切换前应保存的新正文";
                Assert.Equal(Visibility.Visible, groups.Visibility);
                Assert.Same(Field<Grid>(window, "_editorView").Parent, groups.Parent);
                groups.SelectGroup(second.Id);
                Note saved = store.LoadNotes().Single(item => item.Id == note.Id);
                Assert.Equal("切换前应保存的新正文", saved.Body);
                Assert.Equal(first.Id, saved.GroupId);
                Assert.Equal(Visibility.Collapsed, Field<Grid>(window, "_editorView").Visibility);
                Assert.Equal(Visibility.Visible, Field<Grid>(window, "_listView").Visibility);
                Assert.Equal("目标分组记录", Assert.Single(NoteTitles(window)));
            }
            finally { window.Close(); }
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SelectSidebarGroup_SaveFailure_RetainsBodyAndRestoresPreviousTreeSelection(bool wasAllSelected)
    {
        RunWithStore(store =>
        {
            ContentGroup first = store.CreateGroup(ContentGroupKind.Notes, "原分组");
            ContentGroup second = store.CreateGroup(ContentGroupKind.Notes, "目标分组");
            var note = new Note { Title = "不能丢失的正文", Body = "原文", GroupId = first.Id };
            store.SaveNote(note);
            var window = new NotesWindow(store);
            try
            {
                ContentGroupBar groups = Field<ContentGroupBar>(window, "_groupBar");
                groups.SelectGroup(first.Id, all: wasAllSelected);
                FindNamedButton(window, "编辑备忘：" + note.Title).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Field<TextBox>(window, "_bodyBox").Text = "失败后仍保留的输入";
                ExecuteSql(store, "CREATE TRIGGER reject_note_save BEFORE UPDATE ON Notes BEGIN SELECT RAISE(ABORT,'isolated note save failure'); END;");
                groups.SelectGroup(second.Id);
                Assert.Equal("失败后仍保留的输入", Field<TextBox>(window, "_bodyBox").Text);
                Assert.Equal("原文", Assert.Single(store.LoadNotes()).Body);
                Assert.Equal(Visibility.Visible, Field<Grid>(window, "_editorView").Visibility);
                Assert.Equal(Visibility.Collapsed, Field<Grid>(window, "_listView").Visibility);
                Assert.Equal(wasAllSelected, groups.IsAllSelected);
                Assert.Equal(wasAllSelected ? null : first.Id, groups.NewItemGroupId);
                Assert.Contains(Descendants(window).OfType<TextBlock>(), text => text.Text.Contains("保存失败", StringComparison.Ordinal));
                ExecuteSql(store, "DROP TRIGGER reject_note_save;");
                Assert.True(SaveCurrentNote(window));
                Assert.Equal("失败后仍保留的输入", Assert.Single(store.LoadNotes()).Body);
            }
            finally
            {
                ExecuteSql(store, "DROP TRIGGER IF EXISTS reject_note_save;");
                window.Close();
            }
        });
    }

    [Fact]
    public void RenameGroup_WhileEditing_DoesNotLeaveEditorOrChangeDraft()
    {
        RunWithStore(store =>
        {
            ContentGroup group = store.CreateGroup(ContentGroupKind.Notes, "原名称");
            var note = new Note { Title = "继续编辑", Body = "原文", GroupId = group.Id };
            store.SaveNote(note);
            var window = new NotesWindow(store);
            try
            {
                Field<ContentGroupBar>(window, "_groupBar").SelectGroup(group.Id);
                FindNamedButton(window, "编辑备忘：" + note.Title).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Field<TextBox>(window, "_bodyBox").Text = "改名期间保留草稿";
                store.RenameGroup(group.Id, "新名称");
                DrainPendingRefresh();
                Assert.Equal(Visibility.Visible, Field<Grid>(window, "_editorView").Visibility);
                Assert.Equal("改名期间保留草稿", Field<TextBox>(window, "_bodyBox").Text);
                Assert.True(Field<bool>(window, "_isDirty"));
                Assert.True(SaveCurrentNote(window));
            }
            finally { window.Close(); }
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CreateNote_Selection_CapturesGroupAtCreation(bool showAll)
    {
        RunWithStore(store =>
        {
            ContentGroup rootGroup = store.CreateGroup(ContentGroupKind.Notes, "灵感库");
            ContentGroup group = store.CreateGroup(ContentGroupKind.Notes, "想法", rootGroup.Id);
            var window = new NotesWindow(store);
            try
            {
                Field<ContentGroupBar>(window, "_groupBar").SelectGroup(group.Id, all: showAll);
                Click(window, "＋ 新建");
                Field<TextBox>(window, "_titleBox").Text = "新的分组备忘";
                Field<TextBox>(window, "_bodyBox").Text = "保留正文";
                Assert.True(SaveCurrentNote(window));
                Note saved = Assert.Single(store.LoadNotes());
                Assert.Equal(showAll ? null : group.Id, saved.GroupId);
                Assert.Equal("保留正文", saved.Body);
                Click(window, "返回");
                Assert.Equal("新的分组备忘", Assert.Single(NoteTitles(window)));
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void MoveFromRowContextMenu_ChangesGroupAndRefreshesSelectedList()
    {
        RunWithStore(store =>
        {
            ContentGroup source = store.CreateGroup(ContentGroupKind.Notes, "收集");
            ContentGroup destination = store.CreateGroup(ContentGroupKind.Notes, "整理");
            var note = new Note { Title = "移动这条备忘", Body = "完整内容", IsPinned = true, GroupId = source.Id };
            store.SaveNote(note);
            var window = new NotesWindow(store);
            try
            {
                ContentGroupBar groups = Field<ContentGroupBar>(window, "_groupBar");
                groups.SelectGroup(source.Id);
                Button row = FindNamedButton(window, "编辑备忘：" + note.Title);
                MenuItem moveMenu = Assert.Single(row.ContextMenu.Items.Cast<MenuItem>());
                MenuItem target = Assert.Single(moveMenu.Items.Cast<MenuItem>(), item => Equals(item.Tag, destination.Id));
                target.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                DrainPendingRefresh();
                Assert.Empty(NoteTitles(window));
                Note saved = Assert.Single(store.LoadNotes());
                Assert.Equal(destination.Id, saved.GroupId);
                Assert.Equal(note.Body, saved.Body);
                Assert.True(saved.IsPinned);
                groups.SelectGroup(destination.Id);
                Assert.Equal(note.Title, Assert.Single(NoteTitles(window)));
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window).Handle);
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void PinDeleteAndUndo_KeepOriginalGroup()
    {
        RunWithStore(store =>
        {
            ContentGroup group = store.CreateGroup(ContentGroupKind.Notes, "保留分类");
            var note = new Note { Title = "可恢复的备忘", GroupId = group.Id };
            store.SaveNote(note);
            var window = new NotesWindow(store);
            try
            {
                Field<ContentGroupBar>(window, "_groupBar").SelectGroup(group.Id);
                FindNamedButton(window, "置顶备忘：" + note.Title).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Note pinned = Assert.Single(store.LoadNotes());
                Assert.True(pinned.IsPinned);
                Assert.Equal(group.Id, pinned.GroupId);
                FindNamedButton(window, "编辑备忘：" + note.Title).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Click(window, "删除");
                Assert.Empty(store.LoadNotes());
                Note deleted = Assert.Single(store.LoadNotes(includeDeleted: true));
                Assert.True(deleted.IsDeleted);
                Assert.Equal(group.Id, deleted.GroupId);
                Click(window, "撤销删除");
                Note restored = Assert.Single(store.LoadNotes());
                Assert.Equal(group.Id, restored.GroupId);
                Assert.True(restored.IsPinned);
                Assert.Equal(note.Title, Assert.Single(NoteTitles(window)));
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void SaveCurrentNote_ExternalMove_PreservesNewestGroupAndUnsavedBody()
    {
        RunWithStore(store =>
        {
            ContentGroup first = store.CreateGroup(ContentGroupKind.Notes, "原分组");
            ContentGroup second = store.CreateGroup(ContentGroupKind.Notes, "新分组");
            var note = new Note { Title = "正在编辑", Body = "已保存正文", GroupId = first.Id };
            store.SaveNote(note);
            var window = new NotesWindow(store);
            try
            {
                FindNamedButton(window, "编辑备忘：" + note.Title).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Field<TextBox>(window, "_bodyBox").Text = "尚未保存的新正文";
                store.MoveNoteToGroup(note.Id, second.Id);
                DrainPendingRefresh();
                Assert.Equal("尚未保存的新正文", Field<TextBox>(window, "_bodyBox").Text);
                Assert.Equal(Visibility.Visible, Field<Grid>(window, "_editorView").Visibility);
                Assert.True(SaveCurrentNote(window));
                Note saved = Assert.Single(store.LoadNotes());
                Assert.Equal(second.Id, saved.GroupId);
                Assert.Equal("尚未保存的新正文", saved.Body);
            }
            finally { window.Close(); }
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SaveCurrentNote_GroupDeletedDuringEditing_SavesToUngrouped(bool existingNote)
    {
        RunWithStore(store =>
        {
            ContentGroup group = store.CreateGroup(ContentGroupKind.Notes, "即将删除的分组");
            var note = new Note { Title = "分组删除后仍可保存", GroupId = group.Id };
            if (existingNote) store.SaveNote(note);
            var window = new NotesWindow(store);
            try
            {
                Field<ContentGroupBar>(window, "_groupBar").SelectGroup(group.Id);
                if (existingNote) FindNamedButton(window, "编辑备忘：" + note.Title).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                else Click(window, "＋ 新建");
                Field<TextBox>(window, "_titleBox").Text = note.Title;
                Field<TextBox>(window, "_bodyBox").Text = "分组删除不丢失草稿";
                store.DeleteGroup(group.Id);
                Assert.True(SaveCurrentNote(window));
                Note saved = Assert.Single(store.LoadNotes());
                Assert.Null(saved.GroupId);
                Assert.Equal("分组删除不丢失草稿", saved.Body);
                DrainPendingRefresh();
                Assert.Equal("分组删除不丢失草稿", Field<TextBox>(window, "_bodyBox").Text);
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void Close_WithQueuedGroupRefresh_StopsUpdatesAfterDisposal()
    {
        RunWithStore(store =>
        {
            ContentGroup group = store.CreateGroup(ContentGroupKind.Notes, "当前分组");
            var note = new Note { Title = "关闭时保留的视图", GroupId = group.Id };
            store.SaveNote(note);
            var window = new NotesWindow(store);
            Field<ContentGroupBar>(window, "_groupBar").SelectGroup(group.Id);
            store.MoveNoteToGroup(note.Id, null);
            window.Close();
            store.DeleteGroup(group.Id);
            DrainPendingRefresh();
            Assert.Equal(note.Title, Assert.Single(NoteTitles(window)));
            Assert.Null(Assert.Single(store.LoadNotes()).GroupId);
        });
    }

    [Theory]
    [InlineData("light")]
    [InlineData("dark")]
    public void GroupedList_MinimumSize_RendersLeftTreeAndRightContent(string skinId)
    {
        RunWithStore(store =>
        {
            ContentGroup parent = store.CreateGroup(ContentGroupKind.Notes, "工作与日常灵感");
            ContentGroup group = store.CreateGroup(ContentGroupKind.Notes, "本周计划", parent.Id);
            store.CreateGroup(ContentGroupKind.Notes, "阶段资料", group.Id);
            store.CreateGroup(ContentGroupKind.Notes, "生活随记");
            for (int index = 1; index <= 8; index++)
                store.SaveNote(new Note { Title = $"备忘 {index} · 分组中保留的工作记录", Body = "正文和置顶操作保持原有行为。", GroupId = group.Id });
            SystemSkin.Apply(Application.Current, skinId);
            var window = new NotesWindow(store);
            try
            {
                Field<ContentGroupBar>(window, "_groupBar").SelectGroup(group.Id);
                Assert.Equal(520, window.Width);
                Assert.Equal(460, window.MinWidth);
                foreach (TreeViewItem item in Descendants(Field<ContentGroupBar>(window, "_groupBar")).OfType<TreeViewItem>()) item.IsExpanded = true;
                RenderMinimumPreview(window, skinId);
                FindNamedButton(window, "编辑备忘：" + NoteTitles(window)[0]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                RenderMinimumPreview(window, skinId, isEditor: true);
                Assert.False(window.IsVisible);
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window).Handle);
            }
            finally { window.Close(); SystemSkin.Apply(Application.Current, "light"); }
        });
    }

    private static void ExecuteSql(DataStore store, string sql)
    {
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = store.DatabasePath, Mode = SqliteOpenMode.ReadWrite, Pooling = false
        }.ToString());
        connection.Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static bool SaveCurrentNote(NotesWindow window) =>
        (bool)typeof(NotesWindow).GetMethod("SaveCurrentNote", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, null)!;

    private static T Field<T>(object owner, string name) =>
        (T)owner.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(owner)!;

    private static IReadOnlyList<string> NoteTitles(NotesWindow window) => Descendants(Field<Panel>(window, "_noteList"))
        .OfType<Button>().Select(AutomationProperties.GetName).Where(name => name.StartsWith("编辑备忘：", StringComparison.Ordinal))
        .Select(name => name[5..]).ToArray();

    private static Button FindNamedButton(DependencyObject parent, string name) =>
        Assert.Single(Descendants(parent).OfType<Button>(), button => AutomationProperties.GetName(button) == name);

    private static void Click(DependencyObject parent, string caption) =>
        Assert.Single(Descendants(parent).OfType<Button>(), button => Equals(button.Content, caption)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
    {
        foreach (object child in LogicalTreeHelper.GetChildren(parent))
        {
            if (child is not DependencyObject dependency) continue;
            yield return dependency;
            foreach (DependencyObject descendant in Descendants(dependency)) yield return descendant;
        }
    }

    private static void DrainPendingRefresh()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () => frame.Continue = false);
        Dispatcher.PushFrame(frame);
    }

    private void RunWithStore(Action<DataStore> verify)
    {
        string directory = Directory.CreateTempSubdirectory("Tuantuan.NoteGroups.Tests-").FullName;
        try
        {
            var store = new DataStore(directory);
            store.Initialize();
            host.Run(() => verify(store));
        }
        finally
        {
            string absoluteDirectory = Path.GetFullPath(directory);
            string tempRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath())) + Path.DirectorySeparatorChar;
            if (!absoluteDirectory.StartsWith(tempRoot, StringComparison.OrdinalIgnoreCase)
                || !Path.GetFileName(absoluteDirectory).StartsWith("Tuantuan.NoteGroups.Tests-", StringComparison.Ordinal))
                throw new InvalidOperationException("测试目录不在允许的临时目录内，未清理。");
            Directory.Delete(absoluteDirectory, true);
        }
    }

    private static void RenderMinimumPreview(NotesWindow window, string skinId, bool isEditor = false)
    {
        FrameworkElement content = Assert.IsAssignableFrom<FrameworkElement>(window.Content);
        window.Content = null;
        var frame = new Border
        {
            Width = window.MinWidth, Height = window.MinHeight, Child = content, Resources = window.Resources,
            Background = window.Background, UseLayoutRounding = true, SnapsToDevicePixels = true
        };
        frame.SetValue(TextElement.FontFamilyProperty, window.FontFamily);
        frame.SetValue(TextElement.FontSizeProperty, window.FontSize);
        try
        {
            frame.Measure(new Size(frame.Width, frame.Height));
            frame.Arrange(new Rect(0, 0, frame.Width, frame.Height));
            frame.UpdateLayout();
            ContentGroupBar groupBar = Field<ContentGroupBar>(window, "_groupBar");
            Grid rightContent = Field<Grid>(window, isEditor ? "_editorView" : "_listView");
            Rect groupBounds = groupBar.TransformToAncestor(frame).TransformBounds(new Rect(groupBar.RenderSize));
            Rect rightBounds = rightContent.TransformToAncestor(frame).TransformBounds(new Rect(rightContent.RenderSize));
            Assert.Equal(140, groupBounds.Width);
            Assert.True(groupBounds.Height > 0);
            Assert.InRange(rightBounds.Left - groupBounds.Right, 7.5, 8.5);
            Assert.InRange(Math.Abs(groupBounds.Top - rightBounds.Top), 0, 0.5);
            Assert.InRange(Math.Abs(groupBounds.Bottom - rightBounds.Bottom), 0, 0.5);
            Assert.True(rightBounds.Width >= 240);
            TreeView tree = Assert.Single(Descendants(groupBar).OfType<TreeView>());
            Assert.True(tree.ActualWidth > 0 && tree.ActualWidth <= groupBounds.Width + 0.5);
            Assert.True(tree.ActualHeight > 0);
            if (!isEditor)
            {
                ScrollViewer viewport = Assert.Single(Descendants(rightContent).OfType<ScrollViewer>());
                Assert.True(viewport.ViewportWidth > 0 && viewport.ViewportHeight > 0);
                Assert.True(viewport.ExtentHeight > viewport.ViewportHeight);
                Assert.True(viewport.ExtentWidth <= viewport.ViewportWidth + 1);
            }
            string directory = Path.Combine(FindWorkspaceRoot(), "artifacts", "note-group-previews");
            Directory.CreateDirectory(directory);
            var bitmap = new RenderTargetBitmap((int)frame.Width, (int)frame.Height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(frame);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using FileStream stream = File.Create(Path.Combine(directory, $"notes-groups-{skinId}{(isEditor ? "-editor" : "")}-minimum.png"));
            encoder.Save(stream);
        }
        finally { frame.Child = null; window.Content = content; }
    }

    private static string FindWorkspaceRoot()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Tuantuan.slnx"))) return directory.FullName;
            directory = directory.Parent;
        }
        throw new DirectoryNotFoundException("找不到工作区，未写入预览。");
    }
}
