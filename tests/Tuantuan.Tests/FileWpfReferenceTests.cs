using System.Diagnostics;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Tuantuan.Data;
using Tuantuan.Files;
using Xunit;

namespace Tuantuan.Tests;

/// <summary>以原稿尺寸渲染真实 WPF 控件；场景仅使用测试自行创建的文件与事项。</summary>
[Collection("Hidden WPF draft lifecycle")]
public sealed class FileWpfReferenceTests(HiddenWpfHost host)
{
    [Fact]
    public void Workbench_ReferenceSize_RendersNativeRowsInspectorAndToolCards()
    {
        string directory = Path.Combine(Path.GetTempPath(), "TuantuanWpfReferenceTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var store = new DataStore(Path.Combine(directory, "state")); store.Initialize();
        using var service = new FileAssistantService(store);
        try
        {
            string firstId = SeedReferenceFiles(service, directory);
            host.Run(() =>
            {
                var window = new FilesWindow(service);
                try
                {
                    Assert.Equal(WindowStyle.None, window.WindowStyle);
                    typeof(FilesWindow).GetField("_filters", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(window, new FileQuery { Descending = false });
                    window.NavigateTo("inbox");
                    typeof(FilesWindow).GetMethod("SelectCurrent", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, [firstId]);
                    PumpTasks(service);
                    typeof(FilesWindow).GetMethod("RefreshWorkspace", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, null);
                    PumpTasks(service);
                    string output = Path.Combine(RepositoryRoot(), "artifacts", "file-assistant-wpf", "visuals");
                    Directory.CreateDirectory(output);
                    Render(window, Path.Combine(output, "inbox.png"), 1392, 780);
                    Render(window, Path.Combine(output, "inbox-wide.png"), 1600, 900);
                    foreach (string view in new[] { "rules", "duplicates", "locations", "history" })
                    {
                        window.NavigateTo(view); PumpTasks(service);
                        typeof(FilesWindow).GetMethod("RefreshWorkspace", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, null);
                        PumpTasks(service);
                        Render(window, Path.Combine(output, view + ".png"), 1392, 780);
                    }
                    var panel = new FilePanelWindow(service, (_, _) => { });
                    try { PumpTasks(service); Render(panel, Path.Combine(output, "panel.png"), panel.Width, panel.Height); }
                    finally { panel.Close(); }
                    var form = new FileForm(window, "规则编辑 · 本地分类");
                    form.AddText("规则名称", "把报销资料归入待报销");
                    form.AddChoice("匹配范围", ["文件名或正文", "仅文件名"]);
                    form.AddText("关键词", "发票");
                    form.AddCheck("启用这条规则", true);
                    try { Render(form, Path.Combine(output, "dialog.png"), 580, 420); }
                    finally { form.Close(); }
                }
                finally { window.Close(); }
            });
        }
        finally
        {
            service.Dispose();
            Assert.True(SpinWait.SpinUntil(() => service.Tasks.All(task => task.IsFinished), TimeSpan.FromSeconds(5)));
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void TypeSegments_FilterWholeResultBeforePagination_KeepUnknownTypes()
    {
        string directory = Path.Combine(Path.GetTempPath(), "TuantuanTypeSegments", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var store = new DataStore(Path.Combine(directory, "state")); store.Initialize();
            var catalog = new FileCatalog(store);
            foreach (string name in new[] { "报告.pdf", "记录.md", "表格.xlsx", "未知.bin" })
            {
                string path = Path.Combine(directory, name); File.WriteAllText(path, "isolated fixture"); catalog.RegisterFile(path);
            }
            var query = new FileQuery { Extensions = ["PDF", ".md"], Limit = 1 };
            Assert.Equal(2, catalog.CountFiles(query));
            Assert.Single(catalog.LoadFiles(query));
            Assert.Equal("未知.bin", Assert.Single(catalog.LoadFiles(new FileQuery { ExcludeExtensions = ["pdf", "md", "xlsx"] })).Name);
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public void NativeVectorsAndTemplates_AreLocalWpfResources()
    {
        host.Run(() =>
        {
            var window = new Window();
            FileUi.ApplyWindowChrome(window);
            try
            {
                Assert.All(FileReferenceIcons.Paths.Keys, key => Assert.IsAssignableFrom<UIElement>(FileUi.Icon(key)));
                Assert.IsType<ControlTemplate>(((Style)window.Resources[typeof(ComboBox)]).Setters.OfType<Setter>().Single(setter => setter.Property == Control.TemplateProperty).Value);
                var typeface = new Typeface(FileUi.DesignFont, FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
                Assert.Contains("Resources/Files/Fonts", FileUi.DesignFont.Source, StringComparison.OrdinalIgnoreCase);
                Assert.Equal(WindowStyle.None, window.WindowStyle);
                Assert.DoesNotContain(typeof(FilesWindow).Assembly.GetReferencedAssemblies(), reference => reference.Name?.Contains("WebView", StringComparison.OrdinalIgnoreCase) == true);
                using Stream resources = typeof(FilesWindow).Assembly.GetManifestResourceStream("Tuantuan.g.resources")!;
                using var resourceReader = new System.Resources.ResourceReader(resources);
                System.Collections.IDictionaryEnumerator resourceEntries = resourceReader.GetEnumerator();
                int fontCount = 0;
                while (resourceEntries.MoveNext()) if (resourceEntries.Key is string key && key.EndsWith(".ttf", StringComparison.OrdinalIgnoreCase)) fontCount++;
                Assert.Equal(7, fontCount);
            }
            finally { window.Close(); }
        });
    }

    private static string SeedReferenceFiles(FileAssistantService service, string directory)
    {
        string downloads = Path.Combine(directory, "下载"); Directory.CreateDirectory(downloads);
        string desktop = Path.Combine(directory, "桌面"); Directory.CreateDirectory(desktop);
        var work = service.Catalog.CreateCollection("工作资料");
        var invoices = service.Catalog.CreateCollection("待报销");
        var design = service.Catalog.CreateCollection("设计参考");
        string[] names = ["设备通信协议_v1.6.pdf", "十月报销明细.xlsx", "界面参考_暖色卡片.png", "会议纪要_1014.docx", "产品素材_初稿.zip", "项目待办.md", "发票_办公用品.pdf", "设备通信协议_v1.6_副本.pdf", "周报_本周.txt"];
        long[] sizes = [2_400_000, 123_900, 3_800_000, 65_536, 18_000_000, 7_200, 320_000, 2_400_000, 8_192];
        var files = new List<ManagedFile>();
        for (int index = 0; index < names.Length; index++)
        {
            string path = Path.Combine(index == 5 ? desktop : downloads, names[index]);
            using (FileStream file = File.Create(path)) file.SetLength(sizes[index]);
            ManagedFile managed = service.Catalog.RegisterFile(path);
            FileCollection collection = index is 1 or 6 ? invoices : index is 2 or 4 ? design : work;
            service.Catalog.SetCollection(managed.Id, collection.Id, true);
            string tagName = index switch { 0 => "技术资料", 1 => "待报销", 2 => "设计参考", 3 => "待处理", 4 => "素材包", _ => "待跟进" };
            FileTag tag = service.Catalog.LoadTags().FirstOrDefault(tag => tag.Name == tagName) ?? service.Catalog.CreateTag(tagName);
            service.Catalog.SetTag(managed.Id, tag.Id, true);
            if (index < 3)
            {
                string extraTagName = index switch { 0 => "协议", 1 => "财务", _ => "UI灵感" };
                service.Catalog.SetTag(managed.Id, service.Catalog.CreateTag(extraTagName).Id, true);
            }
            if (index is 0 or 2 or 5) service.Catalog.SetStarred(managed.Id, true);
            files.Add(managed);
        }
        service.CreateLinkedItem(files[0].Id, FileLinkKind.Todo, "核对协议中的超时与重连字段");
        service.CreateLinkedItem(files[0].Id, FileLinkKind.Todo, "提交设备联调反馈");
        service.CreateLinkedItem(files[1].Id, FileLinkKind.Todo, "补齐本月报销附件");
        service.Catalog.SaveRule(new FileRule { Name = "报销资料归入待报销", SourceDirectory = downloads, Conditions = [new FileRuleCondition { Field = FileRuleConditionField.Name, Value = "发票" }], Actions = [new FileRuleAction { Kind = FileActionKind.AddCollection, TargetId = invoices.Id }] });
        service.Catalog.SaveRule(new FileRule { Name = "文档加入工作资料", SourceDirectory = downloads, Priority = 1, Conditions = [new FileRuleCondition { Field = FileRuleConditionField.Extension, Value = "pdf,docx,md,txt" }], Actions = [new FileRuleAction { Kind = FileActionKind.AddCollection, TargetId = work.Id }] });
        service.Catalog.SaveRule(new FileRule { Name = "图片加入设计参考", Priority = 2, Conditions = [new FileRuleCondition { Field = FileRuleConditionField.Extension, Value = "png,jpg,svg" }], Actions = [new FileRuleAction { Kind = FileActionKind.AddCollection, TargetId = design.Id }] });
        service.Catalog.SaveLocation(new FileLocation { Path = downloads, Status = "已完成扫描", CanReadContent = false, ExcludePatterns = ["*.tmp", "*.crdownload"] });
        service.Catalog.SaveLocation(new FileLocation { Path = desktop, Status = "已完成扫描", IncludeSubdirectories = false });
        // 仅测试夹具的同步准备边界；尚未创建 WPF 窗口，应用 UI 线程不会被阻塞。
        foreach (FileLocation location in service.Catalog.LoadLocations()) service.ScanLocationAsync(location.Id).GetAwaiter().GetResult();
        service.Duplicates.ScanAsync([service.Catalog.FindFile(files[0].Id)!, service.Catalog.FindFile(files[7].Id)!]).GetAwaiter().GetResult();
        return files[0].Id;
    }

    private static void PumpTasks(FileAssistantService service)
    {
        Stopwatch stopwatch = Stopwatch.StartNew();
        do
        {
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () => frame.Continue = false);
            Dispatcher.PushFrame(frame);
            if (service.Tasks.All(task => task.IsFinished))
            {
                var completionFrame = new DispatcherFrame();
                Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () => completionFrame.Continue = false);
                Dispatcher.PushFrame(completionFrame);
                if (service.Tasks.All(task => task.IsFinished)) return;
            }
            Thread.Sleep(5);
        } while (stopwatch.Elapsed < TimeSpan.FromSeconds(10));
        Assert.Fail("视觉场景后台计算没有及时结束。");
    }

    private static void Render(Window window, string path, double width, double height)
    {
        var root = (FrameworkElement)window.Content;
        window.Content = null;
        var canvas = new Border { Width = width, Height = height, Background = window.Background, Child = root };
        canvas.Resources.MergedDictionaries.Add(window.Resources);
        System.Windows.Documents.TextElement.SetFontFamily(canvas, window.FontFamily);
        try
        {
            canvas.Measure(new Size(width, height)); canvas.Arrange(new Rect(0, 0, width, height)); canvas.UpdateLayout();
            var frame = new DispatcherFrame(); canvas.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () => frame.Continue = false); Dispatcher.PushFrame(frame);
            canvas.UpdateLayout();
            if (window is FilesWindow)
            {
                var speech = (FrameworkElement)typeof(FilesWindow).GetField("_speech", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
                Point speechPoint = speech.TranslatePoint(new Point(), canvas);
                File.WriteAllText(path + ".layout.json", System.Text.Json.JsonSerializer.Serialize(new { width, height,
                    speech = new { x = speechPoint.X, y = speechPoint.Y, speech.ActualWidth, speech.ActualHeight, visibility = speech.Visibility.ToString(), parent = VisualTreeHelper.GetParent(speech)?.GetType().Name } }));
            }
            var bitmap = new RenderTargetBitmap((int)width, (int)height, 96, 96, PixelFormats.Pbgra32); bitmap.Render(canvas);
            var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(bitmap)); using FileStream output = File.Create(path); png.Save(output);
        }
        finally { canvas.Child = null; window.Content = root; }
    }

    private static string RepositoryRoot()
    {
        for (DirectoryInfo? directory = new(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "Tuantuan.slnx"))) return directory.FullName;
        throw new DirectoryNotFoundException();
    }
}
