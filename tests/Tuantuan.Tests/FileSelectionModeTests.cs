using System.Collections;
using System.Diagnostics;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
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

/// <summary>离屏检查显式批量选择的布局、绑定通知与过期后台结果，不显示窗口或访问用户文件。</summary>
[Collection("Hidden WPF draft lifecycle")]
public sealed class FileSelectionModeTests(HiddenWpfHost host)
{
    [Fact]
    public void SelectionMode_ToggleAndClear_KeepFileBadgesRowsAndCurrentFile()
    {
        using var context = new SelectionContext();
        WithWorkbench(context, (window, page, canvas) =>
        {
            object[] rowArray = Rows(window);
            object firstRow = rowArray[0];
            string currentId = Field<string>(window, "_currentId");
            FileGlyph[] badgeArray = VisualDescendants(page.FileGrid).OfType<FileGlyph>()
                .Where(glyph => glyph.Name == "FileBadge").ToArray();
            Assert.Equal(rowArray.Length, badgeArray.Length);
            Assert.All(badgeArray, AssertVisibleBadge);
            Assert.False(Field<bool>(window, "_isSelectingFiles"));
            Assert.Equal(Visibility.Collapsed, page.SelectionColumn.Visibility);
            Assert.Equal("批量选择", page.SelectionModeButton.Content);
            SaveFrame(canvas, "list-normal.png");

            Click(page.SelectionModeButton);
            Layout(canvas);
            Assert.True(Field<bool>(window, "_isSelectingFiles"));
            Assert.Equal(Visibility.Visible, page.SelectionColumn.Visibility);
            Assert.Equal("退出选择", page.SelectionModeButton.Content);
            CheckBox selection = VisualDescendants(page.FileGrid).OfType<CheckBox>()
                .Single(check => check.Name == "FileSelectionCheck" && ReferenceEquals(check.DataContext, firstRow));
            Assert.Equal("选择文件", AutomationProperties.GetName(selection));
            AssertLaidOutVisible(selection);
            selection.IsChecked = true;
            Assert.Contains(Property<string>(firstRow, "Id"), Field<HashSet<string>>(window, "_checkedIdSet"));
            Assert.Equal(currentId, Field<string>(window, "_currentId"));
            Assert.All(VisualDescendants(page.FileGrid).OfType<FileGlyph>().Where(glyph => glyph.Name == "FileBadge"), AssertVisibleBadge);
            Layout(canvas);
            SaveFrame(canvas, "list-selecting.png");

            Click(page.BatchClear);
            Layout(canvas);
            Assert.Empty(Field<HashSet<string>>(window, "_checkedIdSet"));
            Assert.False(selection.IsChecked);
            Assert.True(Field<bool>(window, "_isSelectingFiles"));
            Assert.Equal(Visibility.Visible, page.SelectionColumn.Visibility);
            Assert.Equal(Visibility.Visible, page.BatchBar.Visibility);

            selection.IsChecked = true;
            Click(page.SelectionModeButton);
            Layout(canvas);
            Assert.False(Field<bool>(window, "_isSelectingFiles"));
            Assert.Empty(Field<HashSet<string>>(window, "_checkedIdSet"));
            Assert.Equal(Visibility.Collapsed, page.SelectionColumn.Visibility);
            Assert.Equal(Visibility.Collapsed, page.BatchBar.Visibility);
            Assert.All(VisualDescendants(page.FileGrid).OfType<FileGlyph>().Where(glyph => glyph.Name == "FileBadge"), AssertVisibleBadge);
            Assert.Equal(rowArray, Rows(window));
            Assert.Same(page, Assert.Single(Field<Grid>(window, "_workspace").Children.Cast<UIElement>()));
        });
    }

    [Fact]
    public void CardSelection_ModeUsesSeparateRow_AndSurvivesListSwitch()
    {
        using var context = new SelectionContext();
        WithWorkbench(context, (window, page, canvas) =>
        {
            object firstRow = Rows(window)[0];
            Click(page.GridButton);
            Layout(canvas);
            FileCardView card = VisualDescendants(page.Cards).OfType<FileCardView>()
                .Single(view => ReferenceEquals(view.DataContext, firstRow));
            Assert.Equal(Visibility.Collapsed, card.SelectionRow.Visibility);
            AssertVisibleBadge(card.FileBadge);
            SaveFrame(canvas, "cards-normal.png");

            Click(page.SelectionModeButton);
            Layout(canvas);
            Assert.Equal(Visibility.Visible, card.SelectionRow.Visibility);
            AssertLaidOutVisible(card.SelectionCheck);
            double selectionBottom = card.SelectionRow.TranslatePoint(new Point(0, card.SelectionRow.ActualHeight), card).Y;
            double badgeTop = card.FileBadge.TranslatePoint(new Point(), card).Y;
            Assert.True(badgeTop >= selectionBottom, "卡片选择框必须占独立一行，不能覆盖文件图标。");
            card.SelectionCheck.IsChecked = true;
            Layout(canvas);
            SaveFrame(canvas, "cards-selecting.png");

            Click(page.ListButton);
            Layout(canvas);
            Assert.True(Field<bool>(window, "_isSelectingFiles"));
            Assert.Equal(Visibility.Visible, page.SelectionColumn.Visibility);
            Click(page.GridButton);
            Layout(canvas);
            Assert.Same(card, VisualDescendants(page.Cards).OfType<FileCardView>()
                .Single(view => ReferenceEquals(view.DataContext, firstRow)));
            Assert.True(card.SelectionCheck.IsChecked);
            AssertVisibleBadge(card.FileBadge);

            Invoke(window, "ClearCheckedFiles");
            Layout(canvas);
            Assert.False(card.SelectionCheck.IsChecked);
            Assert.Equal(Visibility.Visible, card.SelectionRow.Visibility);
            Click(page.SelectionModeButton);
            Layout(canvas);
            Assert.Equal(Visibility.Collapsed, card.SelectionRow.Visibility);
            AssertVisibleBadge(card.FileBadge);
        });
    }

    [Fact]
    public void StarContextMenus_TargetTheirOwnFile_AndRefreshLabelsWithoutStartingSelection()
    {
        using var context = new SelectionContext();
        WithWorkbench(context, (window, page, canvas) =>
        {
            string currentId = Field<string>(window, "_currentId");
            object targetRow = Rows(window).Single(row => Property<string>(row, "Id") != currentId);
            string targetId = Property<string>(targetRow, "Id");
            ContextMenu listMenu = Assert.IsType<FileContextMenu>(page.FileGrid.ContextMenu);
            listMenu.DataContext = targetRow;
            Layout(canvas);
            MenuItem listStar = Assert.Single(listMenu.Items.OfType<MenuItem>(), item => Equals(item.Tag, "star"));
            Assert.Equal("加入星标收藏", listStar.Header);
            Assert.IsAssignableFrom<ICommand>(listStar.Command).Execute(null);
            Assert.True(context.Service.Catalog.FindFile(targetId)!.Starred);
            Assert.False(context.Service.Catalog.FindFile(currentId)!.Starred);
            Invoke(window, "RefreshWorkspace");
            Layout(canvas);
            Assert.Equal("取消星标收藏", listStar.Header);
            Assert.IsAssignableFrom<ICommand>(listStar.Command).Execute(null);
            Invoke(window, "RefreshWorkspace");
            Layout(canvas);
            Assert.False(context.Service.Catalog.FindFile(targetId)!.Starred);
            Assert.Equal("加入星标收藏", listStar.Header);

            Click(page.GridButton);
            Layout(canvas);
            FileCardView card = VisualDescendants(page.Cards).OfType<FileCardView>()
                .Single(view => ReferenceEquals(view.DataContext, targetRow));
            ContextMenu cardMenu = Assert.IsType<FileContextMenu>(card.ContextMenu);
            cardMenu.PlacementTarget = card;
            Layout(canvas);
            Assert.Same(targetRow, cardMenu.DataContext);
            MenuItem cardStar = Assert.Single(cardMenu.Items.OfType<MenuItem>(), item => Equals(item.Tag, "star"));
            Assert.Equal("加入星标收藏", cardStar.Header);
            string[] expectedActions = ["open", "reveal", "copy-path", "star", "move", "rename", "forget", "select-page", "clear-selection", "select-results", "show-all"];
            Assert.Equal(expectedActions, listMenu.Items.OfType<MenuItem>().Select(item => item.Tag));
            Assert.Equal(expectedActions, cardMenu.Items.OfType<MenuItem>().Select(item => item.Tag));
            foreach (MenuItem cardAction in cardMenu.Items.OfType<MenuItem>())
            {
                MenuItem listAction = listMenu.Items.OfType<MenuItem>().Single(item => Equals(item.Tag, cardAction.Tag));
                Assert.NotNull(cardAction.Command);
                Assert.Same(listAction.Command, cardAction.Command);
                Assert.Equal(listAction.Header, cardAction.Header);
            }
            listMenu.Measure(new Size(260, double.PositiveInfinity));
            listMenu.Arrange(new Rect(0, 0, 260, listMenu.DesiredSize.Height));
            listMenu.UpdateLayout();
            Assert.False(listMenu.IsOpen);
            Assert.Contains(VisualDescendants(listMenu).OfType<Border>(), border => border.CornerRadius.TopLeft == 14);
            SaveFrame(listMenu, "file-menu.png");
            Assert.IsAssignableFrom<ICommand>(cardStar.Command).Execute(null);
            Invoke(window, "RefreshWorkspace");
            Layout(canvas);
            Assert.Equal("取消星标收藏", cardStar.Header);
            Assert.True(context.Service.Catalog.FindFile(targetId)!.Starred);
            Assert.False(context.Service.Catalog.FindFile(currentId)!.Starred);
            Assert.Equal(currentId, Field<string>(window, "_currentId"));
            Assert.False(Field<bool>(window, "_isSelectingFiles"));
            Assert.Empty(Field<HashSet<string>>(window, "_checkedIdSet"));
            Assert.Equal(Visibility.Collapsed, card.SelectionRow.Visibility);
        });
    }

    [Fact]
    public void SelectCurrentPage_PagingPreservesMode_AndNavigationClearsIt()
    {
        using var context = new SelectionContext(fileCount: 201);
        WithWorkbench(context, (window, page, canvas) =>
        {
            Invoke(window, "SelectCurrentPage");
            Assert.True(Field<bool>(window, "_isSelectingFiles"));
            Assert.Equal(200, Field<HashSet<string>>(window, "_checkedIdSet").Count);
            Click(page.NextButton);
            Layout(canvas);
            Assert.Single(Rows(window));
            Assert.True(Field<bool>(window, "_isSelectingFiles"));
            Assert.Equal(200, Field<HashSet<string>>(window, "_checkedIdSet").Count);
            Invoke(window, "SelectCurrentPage");
            Assert.Equal(201, Field<HashSet<string>>(window, "_checkedIdSet").Count);
            Click(page.PreviousButton);
            Layout(canvas);
            Assert.All(Rows(window), row => Assert.True(Property<bool>(row, "IsChecked")));

            window.NavigateTo("collection:" + context.Collection.Id);
            Layout(canvas);
            Assert.False(Field<bool>(window, "_isSelectingFiles"));
            Assert.Empty(Field<HashSet<string>>(window, "_checkedIdSet"));
            Assert.Equal(Visibility.Collapsed, page.SelectionColumn.Visibility);
            Invoke(window, "SelectCurrentPage");
            Assert.True(Field<bool>(window, "_isSelectingFiles"));
            window.NavigateTo("all");
            Assert.False(Field<bool>(window, "_isSelectingFiles"));
            Assert.Empty(Field<HashSet<string>>(window, "_checkedIdSet"));
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SelectAllResults_ExitOrNavigateWhileQueued_DoesNotRestoreOldSelection(bool shouldNavigate)
    {
        using var context = new SelectionContext();
        WithWorkbench(context, (window, page, canvas) =>
        {
            SemaphoreSlim backgroundGate = Field<SemaphoreSlim>(context.Service, "_backgroundGate");
            bool isGateHeld = backgroundGate.Wait(0);
            Assert.True(isGateHeld);
            try
            {
                Task selection = Assert.IsAssignableFrom<Task>(Invoke(window, "SelectAllResultsAsync"));
                Assert.False(selection.IsCompleted);
                if (shouldNavigate) window.NavigateTo("collection:" + context.Collection.Id);
                else Invoke(window, "SetFileSelectionMode", false);

                backgroundGate.Release();
                isGateHeld = false;
                PumpUntil(() => selection.IsCompleted);
                selection.GetAwaiter().GetResult();
                Layout(canvas);
                Assert.False(Field<bool>(window, "_isSelectingFiles"));
                Assert.Empty(Field<HashSet<string>>(window, "_checkedIdSet"));
                Assert.Equal(Visibility.Collapsed, page.SelectionColumn.Visibility);
            }
            finally { if (isGateHeld) backgroundGate.Release(); }
        });
    }

    private void WithWorkbench(SelectionContext context, Action<FilesWindow, FilesListPage, Border> verify)
    {
        host.Run(() =>
        {
            var window = new FilesWindow(context.Service);
            FrameworkElement shell = Assert.IsAssignableFrom<FrameworkElement>(window.Content);
            window.Content = null;
            var canvas = new Border { Width = 1392, Height = 780, Child = shell, Background = window.Background };
            canvas.Resources.MergedDictionaries.Add(window.Resources);
            TextElement.SetFontFamily(canvas, window.FontFamily);
            try
            {
                window.NavigateTo("all");
                Layout(canvas);
                verify(window, Field<FilesListPage>(window, "_fileListPage"), canvas);
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window).Handle);
            }
            finally { canvas.Child = null; window.Content = shell; window.Close(); }
        });
    }

    private static void AssertVisibleBadge(FileGlyph badge)
    {
        AssertLaidOutVisible(badge);
        Assert.Equal(1d, badge.Opacity);
    }

    private static void AssertLaidOutVisible(FrameworkElement element)
    {
        // 离屏树没有 PresentationSource，IsVisible 不代表控件是否会被绘制；检查布局与祖先的可见性。
        Assert.True(element.ActualWidth > 0 && element.ActualHeight > 0);
        for (DependencyObject? current = element; current is not null; current = VisualTreeHelper.GetParent(current))
            if (current is UIElement visual) Assert.Equal(Visibility.Visible, visual.Visibility);
    }

    private static void Layout(FrameworkElement canvas)
    {
        canvas.Measure(new Size(1392, 780));
        canvas.Arrange(new Rect(0, 0, 1392, 780));
        canvas.UpdateLayout();
        var frame = new DispatcherFrame();
        canvas.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () => frame.Continue = false);
        Dispatcher.PushFrame(frame);
        canvas.UpdateLayout();
    }

    private static void SaveFrame(FrameworkElement canvas, string filename)
    {
        DirectoryInfo? repository = new(AppContext.BaseDirectory);
        while (repository is not null && !File.Exists(Path.Combine(repository.FullName, "Tuantuan.slnx"))) repository = repository.Parent;
        Assert.NotNull(repository);
        string outputDirectory = Path.Combine(repository.FullName, "artifacts", "selection-preview");
        Directory.CreateDirectory(outputDirectory);
        var bitmap = new RenderTargetBitmap((int)canvas.ActualWidth, (int)canvas.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(canvas);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        string temporaryPath = Path.Combine(outputDirectory, Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (FileStream stream = File.Create(temporaryPath)) encoder.Save(stream);
            File.Move(temporaryPath, Path.Combine(outputDirectory, filename), overwrite: true);
        }
        finally { if (File.Exists(temporaryPath)) File.Delete(temporaryPath); }
    }

    private static void PumpUntil(Func<bool> completed)
    {
        var elapsed = Stopwatch.StartNew();
        while (!completed() && elapsed.Elapsed < TimeSpan.FromSeconds(8))
        {
            var frame = new DispatcherFrame();
            var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(10) };
            timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
            timer.Start();
            Dispatcher.PushFrame(frame);
        }
        Assert.True(completed(), "后台全选没有在时限内结束。");
    }

    private static IEnumerable<DependencyObject> VisualDescendants(DependencyObject parent)
    {
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(parent, index);
            yield return child;
            foreach (DependencyObject descendant in VisualDescendants(child)) yield return descendant;
        }
    }

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private static object[] Rows(FilesWindow window) => Field<IEnumerable>(window, "_rowList").Cast<object>().ToArray();
    private static T Field<T>(object target, string name) => (T)target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(target)!;
    private static T Property<T>(object target, string name) => (T)target.GetType().GetProperty(name)!.GetValue(target)!;
    private static object? Invoke(object target, string name, params object[] args) => target.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(target, args);

    private sealed class SelectionContext : IDisposable
    {
        private readonly string _directory = Path.Combine(Path.GetTempPath(), "TuantuanFileSelectionTests", Guid.NewGuid().ToString("N"));
        internal FileAssistantService Service { get; }
        internal FileCollection Collection { get; }

        internal SelectionContext(int fileCount = 2)
        {
            Directory.CreateDirectory(_directory);
            var store = new DataStore(Path.Combine(_directory, "state"));
            store.Initialize();
            Service = new FileAssistantService(store);
            Collection = Service.Catalog.CreateCollection("选择模式验证");
            for (int index = 0; index < fileCount; index++)
            {
                string path = Path.Combine(_directory, $"file-{index:D3}.txt");
                File.WriteAllText(path, "isolated selection fixture");
                ManagedFile file = Service.Catalog.RegisterFile(path);
                if (index == 0) Service.Catalog.SetCollection(file.Id, Collection.Id, true);
            }
        }

        public void Dispose()
        {
            Service.Dispose();
            Assert.True(SpinWait.SpinUntil(() => Service.Tasks.All(task => task.IsFinished), TimeSpan.FromSeconds(5)), "选择测试的后台作业没有结束。");
            Directory.Delete(_directory, recursive: true);
        }
    }
}
