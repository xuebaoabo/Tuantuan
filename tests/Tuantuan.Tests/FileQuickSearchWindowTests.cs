using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Tuantuan.Data;
using Tuantuan.Files;
using Tuantuan.Files.Views;
using Xunit;

namespace Tuantuan.Tests;

/// <summary>快搜使用隔离数据与未显示的 WPF 窗口，验证真实查询、过期结果和关闭边界。</summary>
[Collection("Hidden WPF draft lifecycle")]
public sealed class FileQuickSearchWindowTests(HiddenWpfHost host)
{
    [Fact]
    public void ParameterlessConstructor_LoadsDesignerLayoutWithoutShowingWindow()
    {
        host.Run(() =>
        {
            var window = new FileQuickSearchWindow();
            try
            {
                Assert.False(window.IsVisible);
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window).Handle);
                Assert.NotNull(window.SearchBox.Template);
                Assert.Empty(window.SearchResults.Items);
                Assert.False(window.TryOpenSelection(false));
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public async Task RepresentativeResults_RenderOffscreenWithoutOpeningDesktopWindow()
    {
        ManagedFile[] fileArray =
        [
            new() { Path = "C:\\工作文档\\项目资料\\设备协议\\ISAPI_Security thermal cameras_PT series.pdf", Collections = [new() { Name = "设备协议" }], Tags = [new() { Name = "待确认" }] },
            new() { Path = "C:\\工作文档\\项目资料\\十月项目报销明细.xlsx", Collections = [new() { Name = "项目报销" }], Tags = [new() { Name = "十月" }] },
            new() { Path = "C:\\工作文档\\项目资料\\会议记录与后续安排.md", Missing = true }
        ];
        FileQuickSearchWindow? window = null;
        host.Run(() => window = new FileQuickSearchWindow(
            (_, _) => Task.FromResult<IReadOnlyList<ManagedFile>>(fileArray), _ => { }, _ => { }));
        try
        {
            await SearchAsync(window!, "项目资料");
            host.Run(() =>
            {
                FrameworkElement surface = Assert.IsAssignableFrom<FrameworkElement>(window!.Content);
                surface.Measure(new Size(window.Width, window.Height));
                surface.Arrange(new Rect(0, 0, window.Width, window.Height));
                surface.UpdateLayout();
                Assert.Equal(3, window.SearchResults.Items.Count);
                Assert.True(window.SearchResults.ActualHeight > 200);
                Assert.False(window.IsVisible);
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window).Handle);
                WritePreview(surface, window.Width, window.Height);
            });
        }
        finally { host.Run(() => window!.Close()); }
    }

    [Fact]
    public async Task SearchCatalog_UsesMetadataAndCapsResults_WithoutScanningUnmanagedFiles()
    {
        using var context = new SearchTestContext();
        FileQuickSearchWindow? window = null;
        host.Run(() => window = new FileQuickSearchWindow(context.Service, _ => throw new InvalidOperationException("测试不得打开工作台")));
        try
        {
            await SearchAsync(window!, "");
            host.Run(() =>
            {
                Assert.Equal(30, window!.SearchResults.Items.Count);
                Assert.Contains("仅显示前 30 个", window.StatusText.Text);
                Assert.False(window.IsVisible);
            });

            foreach (string keyword in new[] { "唯一协议", "独立集合", "指定标签", "专属备注", context.Target.Path })
            {
                await SearchAsync(window!, keyword);
                host.Run(() =>
                {
                    FileQuickSearchWindow.SearchResultRow row = Assert.IsType<FileQuickSearchWindow.SearchResultRow>(Assert.Single(window!.SearchResults.Items.Cast<object>()));
                    Assert.Equal(context.Target.Id, row.File.Id);
                    Assert.Equal("独立集合 · #指定标签", row.MembershipSummary);
                });
            }

            await SearchAsync(window!, "正文专有词");
            host.Run(() => Assert.Empty(window!.SearchResults.Items));
            await SearchAsync(window!, "未收纳文件");
            host.Run(() => Assert.Empty(window!.SearchResults.Items));
            context.Service.Catalog.ForgetFile(context.Target.Id);
            await SearchAsync(window!, "唯一协议");
            host.Run(() => Assert.Empty(window!.SearchResults.Items));
        }
        finally { host.Run(() => window!.Close()); }
    }

    [Fact]
    public async Task SearchCatalog_FolderMembershipUsesCurrentHierarchyInsteadOfFullCollectionName()
    {
        using var context = new SearchTestContext();
        string rootDirectory = Path.Combine(Path.GetDirectoryName(context.Target.Path)!, "项目库");
        string leafDirectory = Path.Combine(rootDirectory, "设备协议", "印尼");
        Directory.CreateDirectory(leafDirectory);
        string path = Path.Combine(leafDirectory, "设备通信协议.txt");
        File.WriteAllText(path, "仅供隔离查询测试");
        await context.Service.IntakeAsync([rootDirectory]);
        FileQuickSearchWindow? window = null;
        host.Run(() => window = new FileQuickSearchWindow(context.Service, _ => { }));
        try
        {
            await SearchAsync(window!, "设备通信协议");
            host.Run(() =>
            {
                FileQuickSearchWindow.SearchResultRow row = Assert.IsType<FileQuickSearchWindow.SearchResultRow>(Assert.Single(window!.SearchResults.Items.Cast<object>()));
                Assert.Equal("印尼", row.MembershipSummary);
                Assert.Equal("项目库 / 设备协议 / 印尼", row.MembershipTooltip);
                Assert.Equal(path, row.File.Path);
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window).Handle);
            });
        }
        finally { host.Run(() => window!.Close()); }
    }

    [Fact]
    public async Task SearchInput_RejectsOldSelectionAndOutOfOrderResults()
    {
        var firstCompletion = new TaskCompletionSource<IReadOnlyList<ManagedFile>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondCompletion = new TaskCompletionSource<IReadOnlyList<ManagedFile>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstFile = new ManagedFile { Path = "C:\\test\\旧结果.txt" };
        var secondFile = new ManagedFile { Path = "C:\\test\\新结果.txt" };
        CancellationToken firstToken = default;
        int openedCount = 0;
        FileQuickSearchWindow? window = null;
        Task? firstSearch = null;
        Task? secondSearch = null;
        host.Run(() =>
        {
            window = new FileQuickSearchWindow((query, token) =>
            {
                Assert.Equal(31, query.Limit);
                Assert.False(query.SearchContent);
                Assert.False(query.IncludeUnmanaged);
                if (query.Search == "旧") { firstToken = token; return firstCompletion.Task; }
                return secondCompletion.Task;
            }, _ => openedCount++, _ => openedCount++);
            window.SearchBox.Text = "旧";
            firstSearch = window.RefreshResultsAsync();
            window.SearchBox.Text = "新";
            Assert.False(window.TryOpenSelection(false));
            secondSearch = window.RefreshResultsAsync();
        });
        try
        {
            secondCompletion.SetResult([secondFile]);
            await secondSearch!.WaitAsync(TimeSpan.FromSeconds(10));
            firstCompletion.SetResult([firstFile]);
            await firstSearch!.WaitAsync(TimeSpan.FromSeconds(10));
            host.Run(() =>
            {
                Assert.True(firstToken.IsCancellationRequested);
                Assert.Equal(secondFile.Id, Assert.IsType<FileQuickSearchWindow.SearchResultRow>(window!.SearchResults.SelectedItem).File.Id);
                Assert.Equal(0, openedCount);
                window.SearchBox.Text = "还在输入";
                Assert.False(window.TryOpenSelection(false));
            });
        }
        finally { host.Run(() => window!.Close()); }
    }

    [Fact]
    public async Task ClosedWindow_CancelsSearchAndIgnoresLateCompletion()
    {
        var completion = new TaskCompletionSource<IReadOnlyList<ManagedFile>>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken queryToken = default;
        FileQuickSearchWindow? window = null;
        Task? pendingSearch = null;
        host.Run(() =>
        {
            window = new FileQuickSearchWindow((_, token) => { queryToken = token; return completion.Task; }, _ => { }, _ => { });
            window.SearchBox.Text = "关闭前输入";
            pendingSearch = window.RefreshResultsAsync();
            window.Close();
        });
        completion.SetResult([new ManagedFile { Path = "C:\\test\\迟到结果.txt" }]);
        await pendingSearch!.WaitAsync(TimeSpan.FromSeconds(10));
        host.Run(() =>
        {
            Assert.True(queryToken.IsCancellationRequested);
            Assert.Empty(window!.SearchResults.Items);
            Assert.False(window.TryOpenSelection(true));
        });
    }

    [Fact]
    public async Task OpenSelection_FailureStaysVisibleInStatus_AndWorkbenchUsesSameIdentity()
    {
        var file = new ManagedFile { Path = "C:\\test\\缺失文件.pdf", Missing = true };
        string? workbenchId = null;
        FileQuickSearchWindow? window = null;
        host.Run(() => window = new FileQuickSearchWindow(
            (_, _) => Task.FromResult<IReadOnlyList<ManagedFile>>([file]),
            _ => throw new FileNotFoundException("文件失联，请重新定位。"),
            id => workbenchId = id));
        try
        {
            await SearchAsync(window!, "缺失");
            host.Run(() =>
            {
                Assert.False(window!.TryOpenSelection(false));
                Assert.Contains("文件失联", window.StatusText.Text);
                Assert.Equal(file.Id, Assert.IsType<FileQuickSearchWindow.SearchResultRow>(window.SearchResults.SelectedItem).File.Id);
                Assert.True(window.TryOpenSelection(true));
                Assert.Equal(file.Id, workbenchId);
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window).Handle);
            });
        }
        finally { host.Run(() => window!.Close()); }
    }

    [Fact]
    public void SearchResultRow_UsesDirectCollectionAndShortTags_AndKeepsCompleteTooltip()
    {
        var root = new FileCollection { Id = "root", Name = "工作文档" };
        var leaf = new FileCollection { Id = "leaf", Name = "工作文档 / 设备协议 / 印尼" };
        var file = new ManagedFile
        {
            Path = @"C:\sample\通信协议.pdf",
            Collections = [root, leaf],
            Tags = [new() { Name = "待确认" }, new() { Name = "客户" }, new() { Name = "十月" }]
        };
        FileCollectionTreeNode[] tree =
        [
            new()
            {
                Key = "collection:root", Name = root.Name, Collection = root,
                Children = [new()
                {
                    Key = "folder-group:protocols", Name = "设备协议",
                    Children = [new() { Key = "collection:leaf", Name = "印尼", Collection = leaf }]
                }]
            }
        ];

        var row = new FileQuickSearchWindow.SearchResultRow(file, tree);

        Assert.Equal("印尼 · #待确认 · #客户", row.MembershipSummary);
        Assert.Equal("工作文档 / 设备协议 / 印尼" + Environment.NewLine + "#待确认" + Environment.NewLine + "#客户" + Environment.NewLine + "#十月", row.MembershipTooltip);
        Assert.Same(file, row.File);
        Assert.Equal(@"C:\sample\通信协议.pdf", row.Path);
    }

    [Fact]
    public async Task ResultContextMenu_UsesSharedActionsAndTheme_AndTargetsClickedRowInsteadOfSelection()
    {
        using var context = new SearchTestContext();
        ManagedFile first = context.Service.Catalog.LoadFiles(new FileQuery { Search = "资料-00" }).Single();
        string? actionTargetId = null;
        string? dispatchedPath = null;
        FileQuickSearchWindow? window = null;
        host.Run(() => window = new FileQuickSearchWindow(
            (_, _) => Task.FromResult<IReadOnlyList<ManagedFile>>([first, context.Target]), _ => { }, _ => { },
            id => context.Service.Catalog.FindFile(id), (action, file) =>
            {
                Assert.Equal("copy-path", action);
                actionTargetId = file.Id;
                dispatchedPath = file.Path;
                return Task.FromResult(true);
            }));
        try
        {
            await SearchAsync(window!, "");
            host.Run(() =>
            {
                LayoutSearch(window!);
                Assert.Equal(first.Id, ((FileQuickSearchWindow.SearchResultRow)window!.SearchResults.SelectedItem).File.Id);
                var container = Assert.IsType<ListBoxItem>(window.SearchResults.ItemContainerGenerator.ContainerFromIndex(1));
                var menu = Assert.IsType<FileContextMenu>(container.ContextMenu);
                menu.PlacementTarget = container;
                LayoutSearch(window);
                Assert.Same(container.DataContext, menu.DataContext);
                Assert.False(menu.ShowSelectionActions);
                string[] actionArray = ["open", "reveal", "copy-path", "star", "move", "rename", "forget"];
                Assert.Equal(actionArray, menu.Items.OfType<MenuItem>().Where(item => item.Visibility == Visibility.Visible).Select(item => item.Tag));
                var workbenchMenu = new FileContextMenu { DataContext = container.DataContext };
                Assert.NotNull(((FileQuickSearchWindow.SearchResultRow)container.DataContext).OpenCommand);
                foreach (FileContextMenu popup in new[] { menu, workbenchMenu })
                {
                    popup.Measure(new Size(260, 600));
                    popup.Arrange(new Rect(new Point(), popup.DesiredSize));
                    popup.UpdateLayout();
                }
                Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.DataBind, new Action(() => { }));
                foreach (string action in actionArray)
                {
                    MenuItem menuItem = menu.Items.OfType<MenuItem>().Single(item => Equals(item.Tag, action));
                    MenuItem referenceItem = workbenchMenu.Items.OfType<MenuItem>().Single(item => Equals(item.Tag, action));
                    Assert.Equal(referenceItem.Header, menuItem.Header);
                    Assert.Same(referenceItem.Command, menuItem.Command);
                    Assert.True(menuItem.Command is not null, $"{action}: menu={menu.DataContext?.GetType().Name}, item={menuItem.DataContext?.GetType().Name}, binding={menuItem.GetBindingExpression(MenuItem.CommandProperty)?.Status}");
                }
                foreach (string mode in new[] { "classic", "light", "dark" })
                {
                    FileTheme.SetMode(context.Service.Store, mode);
                    Assert.Same(menu.Style, menu.FindResource("Files.FileMenu"));
                    Assert.Same(menu.ItemContainerStyle, menu.FindResource("Files.FileMenuItem"));
                    Assert.Equal(FileTheme.GetColor("#FDFBF7"), ((SolidColorBrush)menu.FindResource(FileTheme.GetResourceKey("#FDFBF7"))).Color);
                }
                MenuItem copy = menu.Items.OfType<MenuItem>().Single(item => Equals(item.Tag, "copy-path"));
                copy.Command!.Execute(null);
                Assert.Equal(context.Target.Id, actionTargetId);
                Assert.Equal(context.Target.Path, dispatchedPath);
                Assert.False(window.IsVisible);
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window).Handle);
            });
        }
        finally
        {
            host.Run(() => { window!.Close(); FileTheme.SetMode(context.Service.Store, "classic"); });
        }
    }

    [Fact]
    public async Task ContextActions_RefreshStarAndRemoval_AndKeepOriginalFile()
    {
        using var context = new SearchTestContext();
        FileQuickSearchWindow? window = null;
        host.Run(() => window = new FileQuickSearchWindow(
            (query, _) => Task.FromResult(context.Service.Catalog.LoadFiles(query)), _ => { }, _ => { },
            id => context.Service.Catalog.FindFile(id), async (action, file) =>
            {
                if (action == "star") context.Service.Catalog.SetStarred(file.Id, !file.Starred);
                else if (action == "forget") await context.Service.RemoveIntakeAsync([file.Id]);
                else throw new InvalidOperationException("测试不得调用系统操作。");
                return true;
            }));
        try
        {
            await SearchAsync(window!, "唯一协议");
            await ExecuteActionAsync(window!, "star");
            host.Run(() =>
            {
                var row = Assert.IsType<FileQuickSearchWindow.SearchResultRow>(window!.SearchResults.SelectedItem);
                Assert.Equal(context.Target.Id, row.File.Id);
                Assert.True(row.File.Starred);
                Assert.Equal("取消星标收藏", row.StarMenuText);
            });
            await ExecuteActionAsync(window!, "forget");
            host.Run(() => Assert.Empty(window!.SearchResults.Items));
            Assert.False(context.Service.Catalog.FindFile(context.Target.Id)!.IsManaged);
            Assert.True(File.Exists(context.Target.Path));
        }
        finally { host.Run(() => window!.Close()); }
    }

    [Fact]
    public async Task ContextAction_RechecksCurrentFile_AndRejectsRemovedTarget()
    {
        var snapshot = new ManagedFile { Path = @"C:\sample\旧文件名.txt" };
        ManagedFile? current = snapshot with { Path = @"C:\sample\新文件名.txt", Starred = true };
        ManagedFile? dispatchedFile = null;
        int operationCount = 0;
        FileQuickSearchWindow? window = null;
        host.Run(() => window = new FileQuickSearchWindow(
            (_, _) => Task.FromResult<IReadOnlyList<ManagedFile>>(current?.IsManaged == true ? [snapshot] : []),
            _ => { }, _ => { }, _ => current, (_, file) =>
            {
                operationCount++;
                dispatchedFile = file;
                return Task.FromResult(true);
            }));
        try
        {
            await SearchAsync(window!, "");
            await ExecuteActionAsync(window!, "copy-path");
            Assert.Same(current, dispatchedFile);
            current = snapshot with { IsManaged = false };
            await ExecuteActionAsync(window!, "forget");
            Assert.Equal(1, operationCount);
            host.Run(() =>
            {
                Assert.Empty(window!.SearchResults.Items);
                Assert.Contains("已移除收纳", window.StatusText.Text);
            });
        }
        finally { host.Run(() => window!.Close()); }
    }

    [Fact]
    public async Task ContextActions_RejectBusyStaleAndClosedRows_AndIgnoreLateCompletion()
    {
        var file = new ManagedFile { Path = @"C:\sample\设备协议.txt" };
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        int operationCount = 0;
        FileQuickSearchWindow? window = null;
        Task? action = null;
        host.Run(() => window = new FileQuickSearchWindow(
            (_, _) => Task.FromResult<IReadOnlyList<ManagedFile>>([file]), _ => { }, _ => { }, _ => file,
            (_, _) => { operationCount++; return completion.Task; }));
        try
        {
            await SearchAsync(window!, "");
            host.Run(() =>
            {
                var row = Assert.IsType<FileQuickSearchWindow.SearchResultRow>(window!.SearchResults.SelectedItem);
                action = window.ExecuteRowActionAsync(row, "move");
                Assert.False(window.Topmost);
                Assert.False(window.SearchBox.IsEnabled);
                Assert.False(row.StarCommand!.CanExecute(null));
                row.StarCommand.Execute(null);
                Assert.False(window.TryOpenSelection(false));
                window.Close();
                row.ForgetCommand!.Execute(null);
            });
            completion.SetResult(true);
            await action!.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(1, operationCount);
            host.Run(() => Assert.False(window!.IsVisible));
        }
        finally { host.Run(() => window!.Close()); }

        host.Run(() => window = new FileQuickSearchWindow(
            (_, _) => Task.FromResult<IReadOnlyList<ManagedFile>>([file]), _ => { }, _ => { }, _ => file,
            (_, _) => { operationCount++; return Task.FromResult(true); }));
        try
        {
            await SearchAsync(window!, "");
            FileQuickSearchWindow.SearchResultRow? oldRow = null;
            host.Run(() =>
            {
                oldRow = Assert.IsType<FileQuickSearchWindow.SearchResultRow>(window!.SearchResults.SelectedItem);
                window.SearchBox.Text = "新查询";
                oldRow.StarCommand!.Execute(null);
                Assert.False(oldRow.StarCommand.CanExecute(null));
            });
            await SearchAsync(window!, "新查询");
            host.Run(() => oldRow!.ForgetCommand!.Execute(null));
            Assert.Equal(1, operationCount);
        }
        finally { host.Run(() => window!.Close()); }
    }

    [Fact]
    public async Task CancelledContextAction_KeepsQueryRowsAndSelectionUnchanged()
    {
        var first = new ManagedFile { Path = @"C:\sample\第一份.txt" };
        var second = new ManagedFile { Path = @"C:\sample\第二份.txt" };
        int queryCount = 0;
        FileQuickSearchWindow? window = null;
        host.Run(() => window = new FileQuickSearchWindow(
            (_, _) => { queryCount++; return Task.FromResult<IReadOnlyList<ManagedFile>>([first, second]); }, _ => { }, _ => { },
            id => id == first.Id ? first : second, (_, _) => Task.FromResult(false)));
        try
        {
            await SearchAsync(window!, "");
            object? selection = null;
            Task? operation = null;
            host.Run(() =>
            {
                selection = window!.SearchResults.SelectedItem;
                operation = window.ExecuteRowActionAsync((FileQuickSearchWindow.SearchResultRow)window.SearchResults.Items[1], "rename");
            });
            await operation!.WaitAsync(TimeSpan.FromSeconds(10));
            host.Run(() =>
            {
                Assert.Same(selection, window!.SearchResults.SelectedItem);
                Assert.Equal(1, queryCount);
                Assert.True(window.Topmost);
                Assert.True(window.SearchBox.IsEnabled);
                Assert.True(window.SearchResults.IsEnabled);
            });
        }
        finally { host.Run(() => window!.Close()); }
    }

    [Fact]
    public async Task ContextMenuKeyboard_DoesNotOpenFileOrCloseSearch()
    {
        var file = new ManagedFile { Path = @"C:\sample\设备协议.txt" };
        int openCount = 0;
        FileQuickSearchWindow? window = null;
        host.Run(() => window = new FileQuickSearchWindow(
            (_, _) => Task.FromResult<IReadOnlyList<ManagedFile>>([file]), _ => openCount++, _ => openCount++));
        try
        {
            await SearchAsync(window!, "");
            host.Run(() =>
            {
                var menuItem = new MenuItem { Header = "打开文件" };
                using var source = new SearchPresentationSource();
                foreach (Key key in new[] { Key.Up, Key.Down, Key.Enter, Key.Escape })
                {
                    var args = new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, key)
                    {
                        RoutedEvent = Keyboard.PreviewKeyDownEvent,
                        Source = menuItem
                    };
                    typeof(FileQuickSearchWindow).GetMethod("OnSearchKeyDown", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                        .Invoke(window, [window, args]);
                    Assert.False(args.Handled);
                }
                Assert.Equal(0, openCount);
                Assert.True(((FileQuickSearchWindow.SearchResultRow)window!.SearchResults.SelectedItem).OpenCommand!.CanExecute(null));
            });
        }
        finally { host.Run(() => window!.Close()); }
    }

    private async Task ExecuteActionAsync(FileQuickSearchWindow window, string action)
    {
        Task? pending = null;
        host.Run(() => pending = window.ExecuteRowActionAsync((FileQuickSearchWindow.SearchResultRow)window.SearchResults.SelectedItem, action));
        await pending!.WaitAsync(TimeSpan.FromSeconds(10));
    }

    private static void LayoutSearch(FileQuickSearchWindow window)
    {
        var content = (FrameworkElement)window.Content;
        content.Measure(new Size(window.Width, window.Height));
        content.Arrange(new Rect(0, 0, window.Width, window.Height));
        content.UpdateLayout();
        Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.DataBind, new Action(() => { }));
    }

    private sealed class SearchPresentationSource : PresentationSource, IDisposable
    {
        public override Visual RootVisual { get; set; } = new DrawingVisual();
        public override bool IsDisposed { get; } = false;
        protected override CompositionTarget GetCompositionTargetCore() => null!;
        public void Dispose() { }
    }

    private async Task SearchAsync(FileQuickSearchWindow window, string keyword)
    {
        Task? search = null;
        host.Run(() =>
        {
            window.SearchBox.Text = keyword;
            search = window.RefreshResultsAsync();
        });
        await search!.WaitAsync(TimeSpan.FromSeconds(10));
    }

    private static void WritePreview(FrameworkElement surface, double width, double height)
    {
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(width), (int)Math.Ceiling(height), 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(surface);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        DirectoryInfo? workspace = new(AppContext.BaseDirectory);
        while (workspace is not null && !File.Exists(Path.Combine(workspace.FullName, "Tuantuan.slnx"))) workspace = workspace.Parent;
        Assert.NotNull(workspace);
        string outputDirectory = Path.Combine(workspace.FullName, "artifacts", "quick-search-preview");
        Directory.CreateDirectory(outputDirectory);
        string outputPath = Path.Combine(outputDirectory, "search.png");
        string pendingPath = outputPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (FileStream stream = File.Create(pendingPath)) encoder.Save(stream);
            File.Move(pendingPath, outputPath, overwrite: true);
        }
        finally { if (File.Exists(pendingPath)) File.Delete(pendingPath); }
    }

    private sealed class SearchTestContext : IDisposable
    {
        private readonly string _directory = Path.Combine(Path.GetTempPath(), "TuantuanQuickSearchTests", Guid.NewGuid().ToString("N"));
        internal FileAssistantService Service { get; }
        internal ManagedFile Target { get; }

        internal SearchTestContext()
        {
            Directory.CreateDirectory(_directory);
            var store = new DataStore(Path.Combine(_directory, "state"));
            store.Initialize();
            Service = new FileAssistantService(store);
            for (int index = 0; index < 32; index++)
            {
                string path = Path.Combine(_directory, $"资料-{index:D2}.txt");
                File.WriteAllText(path, "普通文档");
                Service.Catalog.RegisterFile(path);
            }
            string targetPath = Path.Combine(_directory, "唯一协议.txt");
            File.WriteAllText(targetPath, "正文专有词");
            Target = Service.Catalog.RegisterFile(targetPath);
            FileCollection collection = Service.Catalog.CreateCollection("独立集合");
            FileTag tag = Service.Catalog.CreateTag("指定标签");
            Service.Catalog.SetCollection(Target.Id, collection.Id, true);
            Service.Catalog.SetTag(Target.Id, tag.Id, true);
            Service.Catalog.SetNote(Target.Id, "专属备注");
            File.WriteAllText(Path.Combine(_directory, "未收纳文件.txt"), "不会扫描到此文件");
        }

        public void Dispose()
        {
            Service.Dispose();
            Directory.Delete(_directory, recursive: true);
        }
    }
}
