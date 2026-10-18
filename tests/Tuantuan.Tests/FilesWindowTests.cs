using System.Collections;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Tuantuan.Data;
using Tuantuan.Files;
using Xunit;

namespace Tuantuan.Tests;

/// <summary>隔离数据、离屏布局与真实控件行为；不创建用户窗口或操作真实文件。</summary>
[Collection("Hidden WPF draft lifecycle")]
public sealed class FilesWindowTests(HiddenWpfHost host)
{
    [Fact]
    public void Workbench_TitlebarBlankSpaceAcceptsMouseHit_AndControlsDoNotStartDragging()
    {
        host.Run(() =>
        {
            var view = new Tuantuan.Files.Views.FilesWorkbenchView();
            view.Measure(new Size(1392, 780));
            view.Arrange(new Rect(0, 0, 1392, 780));
            view.UpdateLayout();

            // 离屏树没有 PresentationSource，InputHitTest 会因 IsVisible=false 返回空；直接检查渲染后的几何命中。
            var bitmap = new RenderTargetBitmap(1392, 780, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(view);
            DependencyObject? hit = VisualTreeHelper.HitTest(view.Titlebar, new Point(view.Titlebar.ActualWidth / 2, 1))?.VisualHit;
            Assert.Same(view.Titlebar, hit);
            Assert.True(FilesWindow.IsTitlebarDragSource(view.Titlebar));
            Assert.False(FilesWindow.IsTitlebarDragSource(view.MascotButton));
            Assert.False(FilesWindow.IsTitlebarDragSource(view.MaximizeButton));
            Assert.False(FilesWindow.IsTitlebarDragSource(new TextBox()));
            Assert.False(FilesWindow.IsTitlebarDragSource(new ComboBox()));
            Assert.False(FilesWindow.IsTitlebarDragSource(new ContextMenu()));
        });
    }

    [Fact]
    public void IntakeSourceMenu_DispatchesFileAndFolderChoicesIndependently()
    {
        host.Run(() =>
        {
            int fileSelections = 0, folderSelections = 0;
            ContextMenu menu = FileUi.CreateIntakeSourceMenu(() => fileSelections++, () => folderSelections++);
            MenuItem fileItem = Assert.IsType<MenuItem>(menu.Items[0]);
            MenuItem folderItem = Assert.IsType<MenuItem>(menu.Items[1]);
            Assert.Equal("选择文件…", fileItem.Header);
            Assert.Equal("选择文件夹…", folderItem.Header);
            folderItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Assert.Equal(0, fileSelections);
            Assert.Equal(1, folderSelections);
            fileItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Assert.Equal(1, fileSelections);
            Assert.Equal(1, folderSelections);
        });
    }

    [Fact]
    public void Workbench_CurrentAndCheckedSelectionAreIndependent_NotesStayWithOriginalFile()
    {
        using var context = new FileUiContext();
        host.Run(() =>
        {
            var window = new FilesWindow(context.Service);
            try
            {
                Assert.False(window.ShowInTaskbar);
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window).Handle);
                window.NavigateTo("all", context.First.Id);
                object[] rows = Field<IEnumerable>(window, "_rowList").Cast<object>().ToArray();
                object row = rows.Single(item => Property<string>(item, "Id") == context.First.Id);
                row.GetType().GetProperty("IsChecked")!.SetValue(row, true);
                Assert.Equal(context.First.Id, Field<string>(window, "_currentId"));
                var note = Field<TextBox>(window, "_noteEditor");
                note.Text = "只属于第一份文件的备注";
                Invoke(window, "SelectCurrent", context.Second.Id);
                Assert.Equal("只属于第一份文件的备注", context.Service.Catalog.FindFile(context.First.Id)!.Note);
                Assert.Equal("", context.Service.Catalog.FindFile(context.Second.Id)!.Note);
                Assert.Equal(context.Second.Id, Field<string>(window, "_currentId"));
                Assert.Contains(context.First.Id, Field<HashSet<string>>(window, "_checkedIdSet"));
                Assert.DoesNotContain(context.Second.Id, Field<HashSet<string>>(window, "_checkedIdSet"));
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window).Handle);
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void Workbench_EmptySearchClearsInspector_InlineStarDoesNotOpenFile()
    {
        using var context = new FileUiContext();
        host.Run(() =>
        {
            var window = new FilesWindow(context.Service);
            try
            {
                window.NavigateTo("all", context.First.Id);
                object row = Field<IEnumerable>(window, "_rowList").Cast<object>().Single(item => Property<string>(item, "Id") == context.First.Id);
                Property<ICommand>(row, "StarCommand").Execute(null);
                Assert.True(context.Service.Catalog.FindFile(context.First.Id)!.Starred);
                Assert.Null(context.Service.Catalog.FindFile(context.First.Id)!.LastOpenedUtc);
                Field<TextBox>(window, "_search").Text = "不存在的文件-no-match";
                Invoke(window, "RefreshWorkspace");
                Assert.Null(Field<string?>(window, "_currentId"));
                Assert.Empty(Field<IEnumerable>(window, "_rowList").Cast<object>());
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void Workbench_RemovalIsVisibleInDetails_AndRemovedFilesCannotRemainInActionSelection()
    {
        using var context = new FileUiContext();
        host.Run(() =>
        {
            var window = new FilesWindow(context.Service);
            try
            {
                window.NavigateTo("all", context.First.Id);
                StackPanel inspector = Field<StackPanel>(window, "_inspector");
                DockPanel header = Assert.IsType<Tuantuan.Files.Views.FileInspectorView>(inspector.Children[0]).Header;
                Button remove = Assert.Single(header.Children.OfType<Button>(), button => Equals(button.Content, "移除收纳"));
                Assert.Contains("保留磁盘原文件", remove.ToolTip.ToString());
                Field<HashSet<string>>(window, "_checkedIdSet").Add(context.First.Id);

                context.Service.Catalog.ForgetFile(context.First.Id);

                MethodInfo selectedFiles = typeof(FilesWindow).GetMethod("SelectedFiles", BindingFlags.Instance | BindingFlags.NonPublic)!;
                Assert.Empty(Assert.IsAssignableFrom<IEnumerable<ManagedFile>>(selectedFiles.Invoke(window, null)));
                Invoke(window, "RenderInspector");
                Assert.Null(Field<string?>(window, "_currentId"));
                Assert.True(File.Exists(context.First.Path));
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public async Task Workbench_AfterFolderClassification_ShowsImportedCollectionWithoutOldSearchFilters()
    {
        using var context = new FileUiContext();
        string directory = Path.Combine(Path.GetDirectoryName(context.First.Path)!, "新收纳项目");
        Directory.CreateDirectory(directory);
        string source = Path.Combine(directory, "资料.txt");
        File.WriteAllText(source, "新收纳的文件应能直接看到");
        await context.Service.IntakeAsync([directory]);
        host.Run(() =>
        {
            var window = new FilesWindow(context.Service);
            try
            {
                window.NavigateTo("inbox");
                Field<TextBox>(window, "_search").Text = "不存在的旧搜索";
                typeof(FilesWindow).GetField("_filters", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(window, new FileQuery { Missing = true });
                Invoke(window, "NavigateToFolderCollections", (object)new[] { directory });
                Assert.Equal(context.Service.FindFolderCollectionId(directory), Field<string>(window, "_collectionId"));
                Assert.Empty(Field<TextBox>(window, "_search").Text);
                object row = Assert.Single(Field<IEnumerable>(window, "_rowList").Cast<object>());
                Assert.Equal(context.Service.Catalog.FindByPath(source)!.Id, Property<string>(row, "Id"));
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void Workbench_UnfinishedFolderClassification_OffersMetadataRecoveryWithoutDiskRetry()
    {
        using var context = new FileUiContext();
        context.Service.Catalog.AppendOperation(new FileOperationRecord { Kind = FileActionKind.ClassifyFolder,
            Status = FileOperationStatus.NeedsReview, TargetValue = "{}", SourcePath = context.First.Path });
        context.Service.Catalog.AppendOperation(new FileOperationRecord { Kind = FileActionKind.ClassifyFolder,
            Status = FileOperationStatus.Failed, SourcePath = context.Second.Path });
        host.Run(() =>
        {
            var window = new FilesWindow(context.Service);
            try
            {
                window.NavigateTo("history");
                string[] actions = LogicalDescendants(Field<Panel>(window, "_workspace")).OfType<Button>()
                    .Select(button => button.Content?.ToString() ?? "").ToArray();
                Assert.Single(actions, action => action == "补齐文件夹归类");
                Assert.DoesNotContain("只重试此失败项", actions);
                Assert.DoesNotContain("核对磁盘结果", actions);
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void Workbench_OffscreenLayoutsAndPanelRender_WithAllToolViews()
    {
        using var context = new FileUiContext();
        host.Run(() =>
        {
            string outputDirectory = Path.Combine(FindRepositoryRoot(), "artifacts", "file-assistant", "visuals");
            Directory.CreateDirectory(outputDirectory);
            var window = new FilesWindow(context.Service);
            try
            {
                window.NavigateTo("all", context.First.Id);
                RenderContent(window, Path.Combine(outputDirectory, "workbench.png"), 1380, 850);
                RenderContent(window, Path.Combine(outputDirectory, "workbench-minimum.png"), 1000, 620);
                foreach (string view in new[] { "inbox", "rules", "duplicates", "locations", "history" })
                {
                    window.NavigateTo(view);
                    RenderContent(window, Path.Combine(outputDirectory, view + ".png"), 1380, 850);
                }
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window).Handle);
            }
            finally { window.Close(); }
            var panel = new FilePanelWindow(context.Service, (_, _) => { });
            try
            {
                RenderContent(panel, Path.Combine(outputDirectory, "panel.png"), panel.Width, panel.Height);
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(panel).Handle);
            }
            finally { panel.Close(); }
        });
    }

    private static void RenderContent(Window window, string path, double width, double height)
    {
        FrameworkElement root = Assert.IsAssignableFrom<FrameworkElement>(window.Content);
        // 脱离未显示 Window 的布局请求，避免它在 UpdateLayout 时恢复原窗口宽度，再被 VisualBrush 缩小。
        window.Content = null;
        var canvas = new Border { Width = width, Height = height, Background = window.Background, Child = root };
        canvas.Resources.MergedDictionaries.Add(window.Resources);
        System.Windows.Documents.TextElement.SetFontFamily(canvas, window.FontFamily);
        try
        {
            canvas.Measure(new Size(width, height));
            canvas.Arrange(new Rect(0, 0, width, height));
            canvas.UpdateLayout();
            var frame = new System.Windows.Threading.DispatcherFrame();
            canvas.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, () => frame.Continue = false);
            System.Windows.Threading.Dispatcher.PushFrame(frame);
            canvas.UpdateLayout();
            var bitmap = new RenderTargetBitmap((int)Math.Ceiling(width), (int)Math.Ceiling(height), 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(canvas);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using FileStream stream = File.Create(path);
            encoder.Save(stream);
        }
        finally { canvas.Child = null; window.Content = root; }
    }

    private static IEnumerable<DependencyObject> LogicalDescendants(DependencyObject parent)
    {
        foreach (DependencyObject child in LogicalTreeHelper.GetChildren(parent).OfType<DependencyObject>())
        {
            yield return child;
            foreach (DependencyObject descendant in LogicalDescendants(child)) yield return descendant;
        }
    }

    private static T Field<T>(object target, string name) => (T)target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(target)!;
    private static T Property<T>(object target, string name) => (T)target.GetType().GetProperty(name)!.GetValue(target)!;
    private static void Invoke(object target, string name, params object[] args) => target.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(target, args);

    private static string FindRepositoryRoot()
    {
        for (DirectoryInfo? directory = new(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "Tuantuan.slnx"))) return directory.FullName;
        throw new DirectoryNotFoundException("无法找到测试产物目录。");
    }

    private sealed class FileUiContext : IDisposable
    {
        private readonly string _directory = Path.Combine(Path.GetTempPath(), "TuantuanFilesUiTests", Guid.NewGuid().ToString("N"));
        internal FileAssistantService Service { get; }
        internal ManagedFile First { get; }
        internal ManagedFile Second { get; }

        internal FileUiContext()
        {
            Directory.CreateDirectory(_directory);
            var store = new DataStore(Path.Combine(_directory, "state"));
            store.Initialize();
            Service = new FileAssistantService(store);
            string firstPath = Path.Combine(_directory, "十月项目报销说明.txt");
            string secondPath = Path.Combine(_directory, "项目评审会议记录.md");
            File.WriteAllText(firstPath, "项目报销资料：请保留发票原件和付款记录。");
            File.WriteAllText(secondPath, "会议记录与项目材料");
            First = Service.Catalog.RegisterFile(firstPath);
            Second = Service.Catalog.RegisterFile(secondPath);
            FileCollection collection = Service.Catalog.CreateCollection("项目资料");
            FileTag tag = Service.Catalog.CreateTag("待跟进");
            Service.Catalog.SetCollection(First.Id, collection.Id, true);
            Service.Catalog.SetTag(First.Id, tag.Id, true);
            Service.CreateLinkedItem(First.Id, FileLinkKind.Todo, "核对十月报销材料");
            Service.Catalog.SaveRule(new FileRule { Name = "报销资料", Conditions = [new FileRuleCondition { Field = FileRuleConditionField.Name, Value = "报销" }],
                Actions = [new FileRuleAction { Kind = FileActionKind.AddCollection, TargetId = collection.Id }] });
            Service.Catalog.SaveLocation(new FileLocation { Path = _directory, IncludeSubdirectories = false });
        }

        public void Dispose()
        {
            Service.Dispose();
            // 测试线程不是 WPF Dispatcher；等待已取消的短后台查询释放临时 SQLite 连接。
            Assert.True(SpinWait.SpinUntil(() => Service.Tasks.All(task => task.IsFinished), TimeSpan.FromSeconds(5)), "后台查询未及时结束。");
            Directory.Delete(_directory, true);
        }
    }
}
