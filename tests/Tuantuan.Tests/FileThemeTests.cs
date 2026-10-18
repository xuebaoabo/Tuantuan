using System.Collections;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Tuantuan.Data;
using Tuantuan.Files;
using Tuantuan.Files.Views;
using Xunit;

namespace Tuantuan.Tests;

/// <summary>隔离设置与未显示的真实文件窗口；不操作桌面、注册快捷键或修改 Windows 主题。</summary>
[Collection("Hidden WPF draft lifecycle")]
public sealed class FileThemeTests(HiddenWpfHost host)
{
    [Fact]
    public void RegisterNewColor_AddsOnlyThatColorWithoutInvalidatingExistingBrushes()
    {
        using var context = new ThemeTestContext();
        host.Run(() =>
        {
            FileTheme.SetMode(context.Store, FileTheme.ClassicMode);
            var first = new FileThemePalette();
            var second = new FileThemePalette();
            object firstInk = first["Files.Color.FF2C221E"];
            object secondInk = second["Files.Color.FF2C221E"];
            object radius = first["Files.Radius.12"];
            try
            {
                FileTheme.GetBrush("#123ACE");
                Assert.Same(firstInk, first["Files.Color.FF2C221E"]);
                Assert.Same(secondInk, second["Files.Color.FF2C221E"]);
                Assert.Same(radius, first["Files.Radius.12"]);
                Assert.Equal(FileTheme.GetColor("#123ACE"), Assert.IsType<SolidColorBrush>(first["Files.Color.FF123ACE"]).Color);
                Assert.Equal(FileTheme.GetColor("#123ACE"), Assert.IsType<SolidColorBrush>(second["Files.Color.FF123ACE"]).Color);
                FileTheme.SetMode(context.Store, FileTheme.DarkMode);
                Assert.NotSame(firstInk, first["Files.Color.FF2C221E"]);
                Assert.Equal(FileTheme.GetColor("#123ACE"), Assert.IsType<SolidColorBrush>(first["Files.Color.FF123ACE"]).Color);
            }
            finally { FileTheme.SetMode(context.Store, FileTheme.ClassicMode); }
        });
    }

    [Fact]
    public void AppearanceChoice_ChangesAllFourModes_WithoutRecreatingPageSelectionOrNoteDraft()
    {
        using var context = new ThemeTestContext();
        host.Run(() =>
        {
            Func<bool> previousResolver = FileTheme.SystemUsesLightThemeResolver;
            FileTheme.SystemUsesLightThemeResolver = () => false;
            FileTheme.SetMode(context.Store, "classic");
            int previousListenerCount = ThemeListenerCount();
            var window = new FilesWindow(context.Service);
            try
            {
                window.NavigateTo("all", context.First.Id);
                FilesWorkbenchView shell = Field<FilesWorkbenchView>(window, "_shell");
                FilesListPage page = Field<FilesListPage>(window, "_fileListPage");
                var choice = Assert.IsType<ComboBox>(shell.FindName("AppearanceChoice"));
                Assert.Equal(["classic", "light", "dark", "system"], choice.Items.Cast<ComboBoxItem>().Select(item => item.Tag));
                object row = Assert.Single(Field<IEnumerable>(window, "_rowList").Cast<object>());
                page.SelectionModeButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                row.GetType().GetProperty("IsChecked")!.SetValue(row, true);
                TextBox editor = Field<TextBox>(window, "_noteEditor");
                editor.Text = "切换样式时仍保留的未保存备注";
                string savedNote = context.Service.Catalog.FindFile(context.First.Id)!.Note;

                foreach (ComboBoxItem option in choice.Items)
                {
                    choice.SelectedItem = option;
                    string mode = (string)option.Tag;
                    Assert.Equal(mode, FileTheme.CurrentMode);
                    Assert.Equal(mode, context.Store.GetSetting(FileTheme.SettingKey, ""));
                    Assert.Same(shell, window.Content);
                    Assert.Same(page, Field<FilesListPage>(window, "_fileListPage"));
                    Assert.Same(row, Assert.Single(Field<IEnumerable>(window, "_rowList").Cast<object>()));
                    Assert.Same(row, page.FileGrid.SelectedItem);
                    Assert.Same(editor, Field<TextBox>(window, "_noteEditor"));
                    Assert.Equal("切换样式时仍保留的未保存备注", editor.Text);
                    Assert.Equal(savedNote, context.Service.Catalog.FindFile(context.First.Id)!.Note);
                    Assert.Contains(context.First.Id, Field<HashSet<string>>(window, "_checkedIdSet"));
                    Assert.Equal(Visibility.Visible, page.SelectionColumn.Visibility);
                    Assert.False(window.IsVisible);
                    Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window).Handle);
                }

                page.SelectionModeButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(Visibility.Collapsed, page.SelectionColumn.Visibility);
            }
            finally
            {
                window.Close();
                FileTheme.SystemUsesLightThemeResolver = previousResolver;
                FileTheme.SetMode(context.Store, "classic");
            }
            Assert.Equal(previousListenerCount, ThemeListenerCount());
        });
    }

    [Fact]
    public void Attach_RestoresPersistedChoice_AndClosingLastWindowReleasesSystemSubscription()
    {
        using var context = new ThemeTestContext();
        using var otherContext = new ThemeTestContext();
        host.Run(() =>
        {
            FileTheme.SetMode(context.Store, "dark");
            FileTheme.SetMode(otherContext.Store, "classic");
            int initialWindowCount = Field<ICollection>(typeof(FileTheme), "_windowReferenceList").Count;
            bool initiallyObserving = Field<bool>(typeof(FileTheme), "_isObservingSystem");
            var first = new Window();
            var second = new Window();
            try
            {
                FileTheme.Attach(first, context.Store);
                FileTheme.Attach(first, context.Store);
                FileTheme.Attach(second, context.Store);
                Assert.Equal("dark", FileTheme.CurrentMode);
                Assert.Equal("dark", FileTheme.EffectiveMode);
                Assert.Equal(initialWindowCount + 2, Field<ICollection>(typeof(FileTheme), "_windowReferenceList").Count);
                Assert.True(Field<bool>(typeof(FileTheme), "_isObservingSystem"));
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(first).Handle);
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(second).Handle);
                first.Close();
                Assert.Equal(initialWindowCount + 1, Field<ICollection>(typeof(FileTheme), "_windowReferenceList").Count);
                Assert.True(Field<bool>(typeof(FileTheme), "_isObservingSystem"));
                second.Close();
                Assert.Equal(initialWindowCount, Field<ICollection>(typeof(FileTheme), "_windowReferenceList").Count);
                Assert.Equal(initiallyObserving, Field<bool>(typeof(FileTheme), "_isObservingSystem"));
            }
            finally
            {
                first.Close();
                second.Close();
                FileTheme.SetMode(context.Store, "classic");
            }
        });
    }

    [Fact]
    public void ExistingStandaloneViewsAndDialogs_RefreshTheirOwnResourcesInEveryPalette()
    {
        using var context = new ThemeTestContext();
        host.Run(() =>
        {
            FileTheme.SetMode(context.Store, "classic");
            var firstPage = new FilesListPage();
            var secondPage = new FilesListPage();
            var form = new FileForm();
            var search = new FileQuickSearchWindow();
            var duplicate = new Tuantuan.Files.ToolPages.DuplicateMemberRow();
            duplicate.UpdateSelection(false);
            TextBox field = form.AddText("文件名", "设备协议.pdf");
            try
            {
                foreach (string mode in new[] { "dark", "light", "classic" })
                {
                    FileTheme.SetMode(context.Store, mode);
                    foreach (FrameworkElement element in new FrameworkElement[] { firstPage, secondPage, form, search, field })
                    {
                        Assert.Equal(FileTheme.GetColor("#FDFBF7"), ColorOf((Brush)element.FindResource(FileTheme.GetResourceKey("#FDFBF7"))));
                        Assert.Equal(FileTheme.GetColor("#2C221E"), ColorOf((Brush)element.FindResource(FileTheme.GetResourceKey("#2C221E"))));
                    }
                    Assert.Equal(FileTheme.GetColor("#FDFBF7"), ColorOf(firstPage.Background));
                    Assert.Equal(FileTheme.GetColor("#FDFBF7"), ColorOf(secondPage.Background));
                    ValueSource formBackgroundSource = DependencyPropertyHelper.GetValueSource(form, Window.BackgroundProperty);
                    object formBackgroundLocalValue = form.ReadLocalValue(Window.BackgroundProperty);
                    Assert.True(FileTheme.GetColor("#FDFBF7") == ColorOf(form.Background),
                        $"Form background in {mode}: {form.Background}; local={formBackgroundLocalValue.GetType().FullName}; source={formBackgroundSource.BaseValueSource}; expression={formBackgroundSource.IsExpression}; current={formBackgroundSource.IsCurrent}; coerced={formBackgroundSource.IsCoerced}; animated={formBackgroundSource.IsAnimated}; sameDP={ReferenceEquals(Window.BackgroundProperty, Control.BackgroundProperty)}");
                    Assert.Equal(FileTheme.GetColor("#FDFBF7"), ColorOf(Assert.IsType<Border>(search.Content).Background));
                    Assert.Equal(FileTheme.GetColor("#BA571B"), ColorOf(firstPage.IntakeButton.Background));
                    Assert.Equal(FileTheme.GetColor("#BA571B"), ColorOf(form.ConfirmButton.Background));
                    Assert.Equal("设备协议.pdf", field.Text);
                    AssertContrast(FileTheme.GetColor("#2C221E"), FileTheme.GetColor("#FDFBF7"));
                    AssertContrast(FileTheme.GetColor("#7A655B"), FileTheme.GetColor("#FFFFFF"));
                    AssertContrast(FileTheme.GetColor("#2C221E"), FileTheme.GetColor("#FFF7F0"));
                    AssertContrast(ColorOf(firstPage.IntakeButton.Foreground), ColorOf(firstPage.IntakeButton.Background));
                    AssertContrast(ColorOf(duplicate.KeepButton.Foreground), ColorOf(duplicate.KeepButton.Background));
                    Assert.Equal(new CornerRadius(mode == "classic" ? 22 : 8), firstPage.FindResource("Files.Radius.22"));
                    Assert.Equal(mode == "classic" ? Visibility.Visible : Visibility.Collapsed, firstPage.FindResource("Files.DecorationVisibility"));
                }
            }
            finally
            {
                form.Close();
                search.Close();
                FileTheme.SetMode(context.Store, "classic");
            }
        });
    }

    [Fact]
    public void FollowSystem_ChangesOnlyEffectivePalette_AndManualModesIgnoreSystemEvents()
    {
        using var context = new ThemeTestContext();
        host.Run(() =>
        {
            Func<bool> previousResolver = FileTheme.SystemUsesLightThemeResolver;
            FileTheme.SystemUsesLightThemeResolver = () => true;
            try
            {
                foreach (string mode in new[] { "classic", "light", "dark" })
                {
                    FileTheme.SetMode(context.Store, mode);
                    FileTheme.RefreshSystemTheme(true);
                    FileTheme.RefreshSystemTheme(false);
                    Assert.Equal(mode, FileTheme.CurrentMode);
                    Assert.Equal(mode, FileTheme.EffectiveMode);
                }

                var palette = new FileThemePalette();
                FileTheme.SetMode(context.Store, "system");
                Assert.Equal("light", FileTheme.EffectiveMode);
                FileTheme.RefreshSystemTheme(false);
                Assert.Equal("system", FileTheme.CurrentMode);
                Assert.Equal("dark", FileTheme.EffectiveMode);
                Assert.Equal("system", context.Store.GetSetting(FileTheme.SettingKey, ""));
                Assert.Equal(FileTheme.GetColor("#FDFBF7"), ColorOf((Brush)palette[FileTheme.GetResourceKey("#FDFBF7")]));
                FileTheme.RefreshSystemTheme(true);
                Assert.Equal("light", FileTheme.EffectiveMode);
                Assert.Equal("system", context.Store.GetSetting(FileTheme.SettingKey, ""));
            }
            finally
            {
                FileTheme.SystemUsesLightThemeResolver = previousResolver;
                FileTheme.SetMode(context.Store, "classic");
            }
        });
    }

    [Fact]
    public async Task RepresentativePalettes_RenderWorkbenchAndDarkQuickSearchOffscreen()
    {
        using var context = new ThemeTestContext();
        FileQuickSearchWindow? search = null;
        try
        {
            host.Run(() =>
            {
                FileTheme.SetMode(context.Store, "classic");
                var window = new FilesWindow(context.Service);
                try
                {
                    window.NavigateTo("all");
                    foreach (string mode in new[] { "classic", "light", "dark" })
                    {
                        FileTheme.SetMode(context.Store, mode);
                        WritePreview(window, "workbench-" + mode + ".png", 1392, 820);
                    }
                    Assert.False(window.IsVisible);
                    Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window).Handle);
                }
                finally { window.Close(); }
                search = new FileQuickSearchWindow(context.Service, _ => { });
                search.SearchBox.Text = "项目";
            });
            Task? pendingSearch = null;
            host.Run(() => pendingSearch = search!.RefreshResultsAsync());
            await pendingSearch!.WaitAsync(TimeSpan.FromSeconds(10));
            host.Run(() =>
            {
                Assert.NotEmpty(search!.SearchResults.Items);
                Assert.Equal("dark", FileTheme.EffectiveMode);
                WritePreview(search, "quick-search-dark.png", search.Width, search.Height);
                Assert.False(search.IsVisible);
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(search).Handle);
            });
        }
        finally
        {
            host.Run(() =>
            {
                search?.Close();
                FileTheme.SetMode(context.Store, "classic");
            });
        }
    }

    private static Color ColorOf(Brush brush) => Assert.IsType<SolidColorBrush>(brush).Color;

    private static void AssertContrast(Color foreground, Color background)
    {
        static double Linear(byte value)
        {
            double channel = value / 255d;
            return channel <= .04045 ? channel / 12.92 : Math.Pow((channel + .055) / 1.055, 2.4);
        }
        static double Luminance(Color color) => .2126 * Linear(color.R) + .7152 * Linear(color.G) + .0722 * Linear(color.B);
        double first = Luminance(foreground), second = Luminance(background);
        double ratio = (Math.Max(first, second) + .05) / (Math.Min(first, second) + .05);
        Assert.True(ratio >= 4.5, $"文字 {foreground} 与背景 {background} 对比度为 {ratio:F2}，应至少 4.5。");
    }

    private static int ThemeListenerCount() =>
        (typeof(FileTheme).GetField("Changed", BindingFlags.Static | BindingFlags.NonPublic)?.GetValue(null) as Delegate)?.GetInvocationList().Length ?? 0;

    private static T Field<T>(object target, string name)
    {
        Type type = target as Type ?? target.GetType();
        object? instance = target is Type ? null : target;
        return (T)type.GetField(name, BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static)!.GetValue(instance)!;
    }

    private static void WritePreview(Window window, string name, double width, double height)
    {
        FrameworkElement root = Assert.IsAssignableFrom<FrameworkElement>(window.Content);
        window.Content = null;
        var canvas = new Border { Width = width, Height = height, Background = window.Background, Child = root };
        canvas.Resources.MergedDictionaries.Add(window.Resources);
        System.Windows.Documents.TextElement.SetFontFamily(canvas, window.FontFamily);
        try
        {
            canvas.Measure(new Size(width, height));
            canvas.Arrange(new Rect(0, 0, width, height));
            canvas.UpdateLayout();
            var frame = new DispatcherFrame();
            canvas.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () => frame.Continue = false);
            Dispatcher.PushFrame(frame);
            canvas.UpdateLayout();
            var bitmap = new RenderTargetBitmap((int)Math.Ceiling(width), (int)Math.Ceiling(height), 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(canvas);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            DirectoryInfo? directory = new(AppContext.BaseDirectory);
            while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Tuantuan.slnx"))) directory = directory.Parent;
            Assert.NotNull(directory);
            string outputDirectory = Path.Combine(directory.FullName, "artifacts", "file-theme-preview");
            Directory.CreateDirectory(outputDirectory);
            string output = Path.Combine(outputDirectory, name);
            string pending = output + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (FileStream stream = File.Create(pending)) encoder.Save(stream);
                File.Move(pending, output, overwrite: true);
            }
            finally { if (File.Exists(pending)) File.Delete(pending); }
        }
        finally { canvas.Child = null; window.Content = root; }
    }

    private sealed class ThemeTestContext : IDisposable
    {
        private readonly string _directory = Path.Combine(Path.GetTempPath(), "TuantuanFileThemeTests", Guid.NewGuid().ToString("N"));
        internal DataStore Store { get; }
        internal FileAssistantService Service { get; }
        internal ManagedFile First { get; }

        internal ThemeTestContext()
        {
            Directory.CreateDirectory(_directory);
            Store = new DataStore(Path.Combine(_directory, "state"));
            Store.Initialize();
            Service = new FileAssistantService(Store);
            string path = Path.Combine(_directory, "十月项目报销说明.txt");
            File.WriteAllText(path, "请核对项目报销资料和付款记录。");
            First = Service.Catalog.RegisterFile(path);
            foreach (string name in new[] { "项目设备通信协议.pdf", "项目评审会议记录.md", "项目支出明细.csv" })
            {
                string otherPath = Path.Combine(_directory, name);
                File.WriteAllText(otherPath, "离屏样式样本");
                Service.Catalog.RegisterFile(otherPath);
            }
            FileCollection collection = Service.Catalog.CreateCollection("项目资料");
            FileTag tag = Service.Catalog.CreateTag("待跟进");
            Service.Catalog.SetCollection(First.Id, collection.Id, true);
            Service.Catalog.SetTag(First.Id, tag.Id, true);
            Service.CreateLinkedItem(First.Id, FileLinkKind.Todo, "核对十月项目报销材料");
        }

        public void Dispose()
        {
            Service.Dispose();
            Assert.True(SpinWait.SpinUntil(() => Service.Tasks.All(task => task.IsFinished), TimeSpan.FromSeconds(5)), "主题测试的后台查询未及时结束。");
            Directory.Delete(_directory, recursive: true);
        }
    }
}
