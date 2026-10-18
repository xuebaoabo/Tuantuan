using System.Collections;
using System.Diagnostics;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Tuantuan.Data;
using Tuantuan.Files;
using Tuantuan.Files.Views;
using Xunit;

namespace Tuantuan.Tests;

/// <summary>离屏验证真实工作台在导航、无关设置和迟到后台结果下保持布局与控件身份。</summary>
[Collection("Hidden WPF draft lifecycle")]
public sealed class FileWorkspaceStabilityTests(HiddenWpfHost host)
{
    [Theory]
    [InlineData(1392, 780)]
    [InlineData(1000, 620)]
    public void CollectionSwitch_LongAndShortNames_KeepFileGridTopAndNativePage(double width, double height)
    {
        using var context = new WorkspaceContext();
        host.Run(() =>
        {
            var window = new FilesWindow(context.Service);
            FrameworkElement shell = Assert.IsAssignableFrom<FrameworkElement>(window.Content);
            window.Content = null;
            var canvas = new Border { Width = width, Height = height, Child = shell, Background = window.Background };
            canvas.Resources.MergedDictionaries.Add(window.Resources);
            TextElement.SetFontFamily(canvas, window.FontFamily);
            try
            {
                DataGrid? grid = null;
                FilesListPage? page = null;
                double? gridTop = null;
                for (int index = 0; index < context.Collections.Length; index++)
                {
                    window.NavigateTo("collection:" + context.Collections[index].Id);
                    Layout(canvas, width, height);
                    FilesListPage currentPage = Field<FilesListPage>(window, "_fileListPage");
                    DataGrid currentGrid = Field<DataGrid>(window, "_fileGrid");
                    Assert.Same(currentPage, Assert.Single(Field<Grid>(window, "_workspace").Children.Cast<UIElement>()));
                    if (page is not null) Assert.Same(page, currentPage);
                    if (grid is not null) Assert.Same(grid, currentGrid);
                    double currentTop = currentGrid.TranslatePoint(new Point(), shell).Y;
                    if (gridTop.HasValue) Assert.InRange(Math.Abs(gridTop.Value - currentTop), 0, .1);
                    Assert.Equal(TextWrapping.NoWrap, currentPage.PageTitle.TextWrapping);
                    Assert.Equal(TextTrimming.CharacterEllipsis, currentPage.PageTitle.TextTrimming);
                    Assert.InRange(currentPage.PageTitle.ActualHeight, 31.9, 32.1);
                    SaveFrame(canvas, $"collection-{(int)width}-{index}.png", width, height);
                    page = currentPage; grid = currentGrid; gridTop = currentTop;
                }
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window).Handle);
            }
            finally { canvas.Child = null; window.Content = shell; window.Close(); }
        });
    }

    [Fact]
    public void RefreshAndUnrelatedSetting_KeepRowsNavigationAndInspectorInstances()
    {
        using var context = new WorkspaceContext();
        host.Run(() =>
        {
            var window = new FilesWindow(context.Service);
            try
            {
                window.NavigateTo("all");
                PumpFor(TimeSpan.FromMilliseconds(650));
                DataGrid grid = Field<DataGrid>(window, "_fileGrid");
                object? source = grid.ItemsSource;
                object[] rows = Field<IEnumerable>(window, "_rowList").Cast<object>().ToArray();
                Assert.True(rows.Length == 3, string.Join("\n", Field<List<string>>(window, "_receiptList")));
                UIElement[] navigation = Field<StackPanel>(window, "_navigation").Children.Cast<UIElement>().ToArray();
                UIElement inspector = Assert.Single(Field<StackPanel>(window, "_inspector").Children.Cast<UIElement>());
                Invoke(window, "RefreshWorkspace");
                context.Store.SetSetting("files.test.unrelated-designer-setting", "changed");
                PumpFor(TimeSpan.FromMilliseconds(650));
                Assert.Same(grid, Field<DataGrid>(window, "_fileGrid"));
                Assert.Same(source, grid.ItemsSource);
                Assert.Equal(rows, Field<IEnumerable>(window, "_rowList").Cast<object>().ToArray());
                Assert.Equal(navigation, Field<StackPanel>(window, "_navigation").Children.Cast<UIElement>().ToArray());
                Assert.Same(inspector, Assert.Single(Field<StackPanel>(window, "_inspector").Children.Cast<UIElement>()));
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void AllNavigationPages_ReuseSingleAttachedPage_AndPreserveHistorySearch()
    {
        using var context = new WorkspaceContext();
        host.Run(() =>
        {
            var window = new FilesWindow(context.Service);
            try
            {
                string[] routes = ["all", "starred", "recent", "inbox", "collection:" + context.Collections[0].Id, "rules", "duplicates", "locations", "history", "recycle"];
                var pageByRoute = new Dictionary<string, UIElement>();
                foreach (string route in routes)
                {
                    window.NavigateTo(route);
                    pageByRoute[route] = Assert.Single(Field<Grid>(window, "_workspace").Children.Cast<UIElement>());
                }
                foreach (string route in routes.Reverse())
                {
                    window.NavigateTo(route);
                    Assert.Same(pageByRoute[route], Assert.Single(Field<Grid>(window, "_workspace").Children.Cast<UIElement>()));
                }
                window.NavigateTo("history");
                FrameworkElement history = Assert.IsAssignableFrom<FrameworkElement>(pageByRoute["history"]);
                TextBox search = Assert.IsType<TextBox>(history.FindName("SearchInput"));
                search.Text = "keep-history-query";
                window.NavigateTo("locations"); window.NavigateTo("history");
                Assert.Same(history, Assert.Single(Field<Grid>(window, "_workspace").Children.Cast<UIElement>()));
                Assert.Equal("keep-history-query", search.Text);
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public async Task EvaluationCompletesAfterLeavingFiles_DoesNotReplaceHistoryOrClearSearch()
    {
        using var context = new WorkspaceContext();
        context.Service.Catalog.SaveRule(new FileRule
        {
            Name = "isolated classification rule",
            Conditions = [new FileRuleCondition { Field = FileRuleConditionField.Extension, Value = ".txt" }],
            Actions = [new FileRuleAction { Kind = FileActionKind.AddCollection, TargetId = context.Collections[0].Id }]
        });
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<int> blocker = context.Service.RunBackgroundAsync("隔离后台门", async (_, token) =>
        {
            entered.SetResult(); await release.Task.WaitAsync(token); return 0;
        });
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        FilesWindow? window = null;
        Task? evaluation = null;
        FrameworkElement? history = null;
        TextBox? search = null;
        try
        {
            host.Run(() =>
            {
                window = new FilesWindow(context.Service);
                window.NavigateTo("all");
                evaluation = Field<Task>(window, "_evaluationTask");
                Assert.False(evaluation.IsCompleted);
                window.NavigateTo("history");
                history = Assert.IsAssignableFrom<FrameworkElement>(Assert.Single(Field<Grid>(window, "_workspace").Children.Cast<UIElement>()));
                search = Assert.IsType<TextBox>(history.FindName("SearchInput"));
                search.Text = "query entered after leaving the file page";
            });
            release.SetResult();
            await blocker.WaitAsync(TimeSpan.FromSeconds(5));
            host.Run(() =>
            {
                PumpUntil(() => evaluation!.IsCompleted);
                PumpFor(TimeSpan.FromMilliseconds(650));
                Assert.Equal("history", Field<string>(window!, "_view"));
                Assert.Same(history, Assert.Single(Field<Grid>(window!, "_workspace").Children.Cast<UIElement>()));
                Assert.Equal("query entered after leaving the file page", search!.Text);
            });
        }
        finally
        {
            release.TrySetResult();
            if (window is not null) host.Run(window.Close);
        }
    }

    [Fact]
    public void ObsoleteEvaluationFailure_DoesNotReplaceCurrentErrorOrVisiblePage()
    {
        using var context = new WorkspaceContext();
        host.Run(() =>
        {
            var window = new FilesWindow(context.Service);
            try
            {
                window.NavigateTo("history");
                UIElement page = Assert.Single(Field<Grid>(window, "_workspace").Children.Cast<UIElement>());
                typeof(FilesWindow).GetField("_requestedEvaluationKey", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(window, "current-request");
                typeof(FilesWindow).GetField("_evaluationError", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(window, "current request message");
                ManagedFile file = context.Service.Catalog.LoadFiles().First();
                // 模拟旧请求读取到了损坏的规则快照；不会保存这条数据或执行任何文件操作。
                FileRule invalidSnapshot = new() { Name = "obsolete malformed rule", Conditions = null! };
                MethodInfo compute = typeof(FilesWindow).GetMethod("ComputeEvaluationsAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
                Task obsolete = Assert.IsAssignableFrom<Task>(compute.Invoke(window, new object[] { new[] { file }, new[] { invalidSnapshot }, "obsolete-request", CancellationToken.None }));
                PumpUntil(() => obsolete.IsCompleted);
                Assert.True(obsolete.IsCompletedSuccessfully);
                Assert.Equal("current request message", Field<string>(window, "_evaluationError"));
                Assert.Same(page, Assert.Single(Field<Grid>(window, "_workspace").Children.Cast<UIElement>()));
            }
            finally { window.Close(); }
        });
    }

    private static T Field<T>(object target, string name) => (T)target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(target)!;
    private static object? Invoke(object target, string name) => target.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(target, null);

    private static void Layout(FrameworkElement canvas, double width, double height)
    {
        canvas.Measure(new Size(width, height)); canvas.Arrange(new Rect(0, 0, width, height)); canvas.UpdateLayout();
        var frame = new DispatcherFrame();
        canvas.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () => frame.Continue = false);
        Dispatcher.PushFrame(frame); canvas.UpdateLayout();
    }

    private static void PumpFor(TimeSpan duration)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = duration };
        timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
        timer.Start(); Dispatcher.PushFrame(frame);
    }

    private static void PumpUntil(Func<bool> completed)
    {
        var deadline = Stopwatch.StartNew();
        while (!completed() && deadline.Elapsed < TimeSpan.FromSeconds(8)) PumpFor(TimeSpan.FromMilliseconds(10));
        Assert.True(completed(), "后台验证未在时限内完成。");
    }

    private static void SaveFrame(FrameworkElement element, string filename, double width, double height)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "Tuantuan.slnx")) && !File.Exists(Path.Combine(root.FullName, "Tuantuan.sln"))) root = root.Parent;
        if (root is null) throw new DirectoryNotFoundException("未找到项目根目录。");
        string output = Path.Combine(root.FullName, "artifacts", "file-assistant-wpf", "stability");
        Directory.CreateDirectory(output);
        var bitmap = new RenderTargetBitmap((int)width, (int)height, 96, 96, PixelFormats.Pbgra32); bitmap.Render(element);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using FileStream stream = File.Create(Path.Combine(output, filename)); encoder.Save(stream);
    }

    private sealed class WorkspaceContext : IDisposable
    {
        private readonly string _directory = Path.Combine(Path.GetTempPath(), "TuantuanWorkspaceStability", Guid.NewGuid().ToString("N"));
        internal DataStore Store { get; }
        internal FileAssistantService Service { get; }
        internal FileCollection[] Collections { get; }

        internal WorkspaceContext()
        {
            Directory.CreateDirectory(_directory);
            Store = new DataStore(Path.Combine(_directory, "state")); Store.Initialize();
            Service = new FileAssistantService(Store);
            Collections = [Service.Catalog.CreateCollection("短分类"), Service.Catalog.CreateCollection("ISAPI_Security thermal cameras_PT series and extended documentation"), Service.Catalog.CreateCollection("文档中文版合集")];
            foreach ((string name, int index) in new[] { ("first.txt", 0), ("second.txt", 1), ("third.txt", 2) })
            {
                string path = Path.Combine(_directory, name); File.WriteAllText(path, "isolated layout fixture");
                ManagedFile file = Service.Catalog.RegisterFile(path);
                Service.Catalog.ConfirmCollection(file.Id, Collections[index].Id);
                Service.Catalog.SetStarred(file.Id, true);
            }
        }

        public void Dispose()
        {
            Service.Dispose();
            Assert.True(SpinWait.SpinUntil(() => Service.Tasks.All(task => task.IsFinished), TimeSpan.FromSeconds(5)));
            Directory.Delete(_directory, recursive: true);
        }
    }
}
