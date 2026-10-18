using System.Collections;
using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Tuantuan.Data;
using Tuantuan.Files;
using Tuantuan.Files.Views;
using Xunit;

namespace Tuantuan.Tests;

/// <summary>显式运行的离屏启动诊断；只读写随机临时数据，并输出可比较的分段耗时。</summary>
[Collection("Hidden WPF draft lifecycle")]
[Trait("Category", "PerformanceDiagnostic")]
public sealed class FileWorkbenchOpenDiagnosticsTests(HiddenWpfHost host)
{
    [Fact]
    public void WorkbenchOpening_IsolatedCatalog_RecordsConstructionAndFirstLayoutCosts()
    {
        bool measureSections = Environment.GetEnvironmentVariable("TUANTUAN_PROFILE_SECTIONS") == "1";
        var measurementList = new List<object>();
        host.Run(() =>
        {
            // 先让字体和 BAML 编译缓存就绪，后续目录规模之间比较同一进程的热启动。
            _ = new CollectionFileView();
            _ = new CollectionNodeView();
            _ = new FileContextMenu();
            measurementList.Add(new
            {
                Scenario = "twenty-control-constructions",
                CollectionFileViewMs = MeasureRepeated(() => new CollectionFileView(), 20),
                CollectionNodeViewMs = MeasureRepeated(() => new CollectionNodeView(), 20),
                FileContextMenuMs = MeasureRepeated(() => new FileContextMenu(), 20)
            });
        });

        foreach (int fileCount in measureSections ? new[] { 100 } : new[] { 100, 1000 })
        {
            using var context = new DiagnosticContext(fileCount, 30);
            foreach (bool expanded in measureSections ? new[] { false } : new[] { false, true })
            {
                context.RestoreStartupSettings(expanded);
                host.Run(() => measurementList.Add(MeasureWorkbench(context, fileCount, expanded, measureSections)));
            }
        }

        string outputPath = Path.Combine(RepositoryRoot(), "artifacts", "folder-intake-build",
            measureSections ? "workbench-open-sections.json" : "workbench-open-metrics.json");
        Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
        File.WriteAllText(outputPath, JsonSerializer.Serialize(measurementList, new JsonSerializerOptions { WriteIndented = true }));
    }

    private static object MeasureWorkbench(DiagnosticContext context, int fileCount, bool expanded, bool measureSections)
    {
        var constructionTimer = Stopwatch.StartNew();
        var window = new FilesWindow(context.Service);
        double constructorMs = constructionTimer.Elapsed.TotalMilliseconds;
        FrameworkElement shell = Assert.IsAssignableFrom<FrameworkElement>(window.Content);
        window.Content = null;
        var surface = new Border { Width = 1392, Height = 780, Background = window.Background, Child = shell };
        surface.Resources.MergedDictionaries.Add(window.Resources);
        try
        {
            int sidebarFileCount = Field<IDictionary>(window, "_collectionNodeViewDictionary").Values.Cast<object>()
                .Sum(state => ((IDictionary)state.GetType().GetProperty("FileViewDictionary", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(state)!).Count);
            Dictionary<string, double>? sectionMeasureDictionary = null;
            if (measureSections)
            {
                // 定位首轮 Measure 的子树成本；此模式会预先布局子树，不能与默认总耗时口径混用。
                var workbench = (FilesWorkbenchView)shell;
                FilesListPage filePage = workbench.StartPage;
                sectionMeasureDictionary = new Dictionary<string, double>
                {
                    ["TitlebarMs"] = Measure(() => workbench.Titlebar.Measure(new Size(1356, 56))),
                    ["NavigationScrollMs"] = Measure(() => workbench.NavigationScroll.Measure(new Size(211, 550))),
                    ["SearchBoxMs"] = Measure(() => filePage.SearchBox.Measure(new Size(280, 38))),
                    ["SearchScopeMs"] = Measure(() => filePage.SearchScope.Measure(new Size(65, 38))),
                    ["HeaderPanelMs"] = Measure(() => filePage.HeaderPanel.Measure(new Size(812, 240))),
                    ["EmptyFileGridMs"] = Measure(() =>
                    {
                        filePage.FileGrid.ItemsSource = null;
                        filePage.FileGrid.Measure(new Size(812, 450));
                    }),
                    ["FileGridMs"] = Measure(() => filePage.FileGrid.Measure(new Size(812, 450))),
                    ["WorkspaceMs"] = Measure(() => workbench.Workspace.Measure(new Size(812, 724))),
                    ["InspectorPanelMs"] = Measure(() => workbench.InspectorPanel.Measure(new Size(299, double.PositiveInfinity)))
                };
                DataGridColumn[] originalColumns = filePage.FileGrid.Columns.ToArray();
                filePage.FileGrid.Columns.Clear();
                filePage.FileGrid.Columns.Add(originalColumns[^1]);
                filePage.FileGrid.ItemsSource = Field<IEnumerable>(window, "_rowList");
                sectionMeasureDictionary["SizeDateCellsMs"] = Measure(() => filePage.FileGrid.Measure(new Size(812, 450)));
                for (int columnIndex = 1; columnIndex < originalColumns.Length - 1; columnIndex++)
                {
                    filePage.FileGrid.Columns.Add(originalColumns[columnIndex]);
                    sectionMeasureDictionary["AddedColumn" + columnIndex + "Ms"] = Measure(() => filePage.FileGrid.Measure(new Size(812, 450)));
                }
                filePage.FileGrid.Columns.Clear();
                foreach (DataGridColumn column in originalColumns) filePage.FileGrid.Columns.Add(column);
            }
            double firstMeasureMs = Measure(() => surface.Measure(new Size(1392, 780)));
            double firstArrangeMs = Measure(() => surface.Arrange(new Rect(0, 0, 1392, 780)));
            double firstUpdateLayoutMs = Measure(() => surface.UpdateLayout());
            double firstRenderMs = Measure(() =>
            {
                var bitmap = new RenderTargetBitmap(1392, 780, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(surface);
            });
            double firstLayoutMs = firstMeasureMs + firstArrangeMs + firstUpdateLayoutMs + firstRenderMs;
            double refreshMs = Measure(() => Invoke(window, "RefreshWorkspace"));
            double restoreSessionMs = Measure(() => Invoke(window, "RestoreWorkspaceSession"));
            double refreshTreeMs = Measure(() => Invoke(window, "RefreshCollectionTree"));
            double renderFilesMs = Measure(() => Invoke(window, "RenderFiles"));
            double renderInspectorMs = Measure(() => Invoke(window, "RenderInspector"));

            // 冷建侧栏与构造器采用相同入口；移除诊断窗口自己的控件，不触及用户会话。
            Field<IDictionary>(window, "_collectionNodeViewDictionary").Clear();
            ((FilesWorkbenchView)shell).CollectionNodes.Children.Clear();
            double rebuildNavigationMs = Measure(() => Invoke(window, "RenderNavigation"));
            Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window).Handle);
            Assert.Empty(Field<List<string>>(window, "_receiptList"));
            return new
            {
                Scenario = $"{fileCount}-files-30-collections-{(expanded ? "expanded" : "collapsed")}",
                FileCount = fileCount,
                SidebarFileCount = sidebarFileCount,
                ConstructorMs = constructorMs,
                FirstSectionMeasureMs = sectionMeasureDictionary,
                FirstLayoutMs = firstLayoutMs,
                FirstMeasureMs = firstMeasureMs,
                FirstArrangeMs = firstArrangeMs,
                FirstUpdateLayoutMs = firstUpdateLayoutMs,
                FirstRenderMs = firstRenderMs,
                RefreshMs = refreshMs,
                RestoreSessionMs = restoreSessionMs,
                RefreshTreeMs = refreshTreeMs,
                RenderFilesMs = renderFilesMs,
                RenderInspectorMs = renderInspectorMs,
                RebuildNavigationMs = rebuildNavigationMs
            };
        }
        finally
        {
            surface.Child = null;
            window.Content = shell;
            window.Close();
        }
    }

    private static double Measure(Action action)
    {
        var timer = Stopwatch.StartNew();
        action();
        return timer.Elapsed.TotalMilliseconds;
    }

    private static double MeasureRepeated(Func<object> create, int count) => Measure(() =>
    {
        var controlList = new List<object>(count);
        for (int index = 0; index < count; index++) controlList.Add(create());
        GC.KeepAlive(controlList);
    });

    private static T Field<T>(object owner, string name) =>
        (T)owner.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(owner)!;

    private static void Invoke(object owner, string name) =>
        owner.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(owner, null);

    private static string RepositoryRoot()
    {
        for (DirectoryInfo? directory = new(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "Tuantuan.slnx"))) return directory.FullName;
        throw new DirectoryNotFoundException("未找到项目根目录。");
    }

    private sealed class DiagnosticContext : IDisposable
    {
        private readonly string _directory = Path.Combine(Path.GetTempPath(), "TuantuanWorkbenchOpenDiagnostics", Guid.NewGuid().ToString("N"));
        private readonly FileCollection[] _collectionArray;
        private readonly ManagedFile _currentFile;
        internal FileAssistantService Service { get; }

        internal DiagnosticContext(int fileCount, int collectionCount)
        {
            Directory.CreateDirectory(_directory);
            var store = new DataStore(Path.Combine(_directory, "state"));
            store.Initialize();
            Service = new FileAssistantService(store);
            _collectionArray = Enumerable.Range(0, collectionCount)
                .Select(index => Service.Catalog.CreateCollection($"诊断集合-{index:00}")).ToArray();
            for (int index = 0; index < fileCount; index++)
            {
                string path = Path.Combine(_directory, $"文件-{index:0000}.txt");
                File.WriteAllText(path, "isolated performance fixture");
                ManagedFile file = Service.Catalog.RegisterFile(path, inbox: false);
                Service.Catalog.SetCollection(file.Id, _collectionArray[index % collectionCount].Id, true);
            }
            _currentFile = Service.Catalog.LoadFiles(new FileQuery { Limit = 1 })[0];
        }

        internal void RestoreStartupSettings(bool expanded)
        {
            string[] nodeKeyArray = _collectionArray.Select(collection => "collection:" + collection.Id).ToArray();
            Service.Store.SetSetting("files.collection-tree.known-nodes.v1", nodeKeyArray);
            Service.Store.SetSetting("files.collection-tree.collapsed.v1", expanded ? Array.Empty<string>() : nodeKeyArray);
            Service.Store.SetSetting("files.workbench.session.v1", new FileWorkspaceSession
            {
                View = "all", CurrentFileId = _currentFile.Id, CurrentFilePath = _currentFile.Path,
                RevealedFileCollectionNodeKey = "collection:" + _currentFile.Collections[0].Id
            });
        }

        public void Dispose()
        {
            Service.Dispose();
            Assert.True(SpinWait.SpinUntil(() => Service.Tasks.All(task => task.IsFinished), TimeSpan.FromSeconds(5)));
            Directory.Delete(_directory, recursive: true);
        }
    }
}
