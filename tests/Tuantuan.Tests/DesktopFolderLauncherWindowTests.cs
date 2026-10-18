using System.Diagnostics;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using Tuantuan.Data;
using Tuantuan.Files;
using Xunit;

namespace Tuantuan.Tests;

/// <summary>快捷列表只使用隔离索引与离屏 WPF；不显示窗口、不操作桌面或打开原文件。</summary>
[Collection("Hidden WPF draft lifecycle")]
public sealed class DesktopFolderLauncherWindowTests(HiddenWpfHost host)
{
    [Fact]
    public void ParameterlessConstructor_HasDesignerLayoutWithoutRuntimeOrNativeWindow()
    {
        host.Run(() =>
        {
            var window = new DesktopFolderLauncherWindow();
            try
            {
                Assert.Null(Field(window, "_service"));
                Assert.Null(Field(window, "_refreshTimer"));
                Assert.Empty(window.FolderList.Items);
                Assert.False(window.ShowInTaskbar);
                Assert.True(window.Topmost);
                Assert.True(window.ShowActivated);
                Assert.NotNull(window.SettingsButton.Style);
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window).Handle);
                Assert.False(window.IsVisible);
            }
            finally { window.Close(); Assert.True(window.IsClosed); }
        });
    }

    [Fact]
    public void RefreshFolders_ListsOnlyEnabledExistingNodesWithLogicalPathsAndCounts()
    {
        using var context = new LauncherContext();
        context.Settings.ApplySelection(new Dictionary<string, FileDesktopFolderDisplayMode>
        {
            [context.RootKey] = FileDesktopFolderDisplayMode.Desktop,
            [context.VirtualKey] = FileDesktopFolderDisplayMode.Floating,
            ["collection:missing"] = FileDesktopFolderDisplayMode.Desktop
        });
        int changedCount = 0;
        context.Store.Changed += () => changedCount++;
        host.Run(() =>
        {
            var window = context.CreateWindow();
            try
            {
                Assert.Equal(2, Rows(window).Length);
                DesktopFolderLauncherWindow.FolderRow virtualRow = Assert.Single(Rows(window), row => row.NodeKey == context.VirtualKey);
                Assert.Equal("工作文档 / 设备协议", virtualRow.LogicalPath);
                Assert.Equal("1 份文件 · 悬浮", virtualRow.Summary);
                Assert.DoesNotContain(context.DirectoryPath, virtualRow.LogicalPath, StringComparison.OrdinalIgnoreCase);
                Assert.Equal(1, Rows(window).Single(row => row.NodeKey == context.RootKey).FileCount);
                Assert.Equal(0, changedCount);
                Assert.Equal(3, context.Settings.Load().Count);
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window).Handle);
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void SearchAndCatalogRefresh_PreserveQueryAndSelectedFolderWhileUpdatingMetadata()
    {
        using var context = new LauncherContext();
        context.Settings.SetVisibleNodes([context.RootKey, context.VirtualKey, context.LeafKey]);
        host.Run(() =>
        {
            var window = context.CreateWindow();
            try
            {
                window.SearchBox.Text = "工作文档";
                window.FolderList.SelectedItem = Rows(window).Single(row => row.NodeKey == context.LeafKey);
                context.Service.Catalog.RenameCollection(context.Leaf.Id, "待确认协议");
                PumpUntil(() => Rows(window).Any(row => row.Name == "待确认协议"));

                Assert.Equal("工作文档", window.SearchBox.Text);
                Assert.Equal(context.LeafKey, Assert.IsType<DesktopFolderLauncherWindow.FolderRow>(window.FolderList.SelectedItem).NodeKey);
                window.SearchBox.Text = "设备协议";
                Assert.Equal(2, Rows(window).Length);
                window.SearchBox.Text = "不存在的名称";
                Assert.Empty(Rows(window));
                Assert.Equal(Visibility.Visible, window.EmptyPanel.Visibility);
                Assert.Contains("没有匹配", window.EmptyText.Text);
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void SingleClickFolderRow_OpensItsCardPageOnceAndClosesLauncher()
    {
        using var context = new LauncherContext();
        context.Settings.SetVisibleNodes([context.VirtualKey]);
        host.Run(() =>
        {
            var openedKeyList = new List<string>();
            var window = context.CreateWindow(openedKeyList.Add);
            FrameworkElement surface = Assert.IsAssignableFrom<FrameworkElement>(window.Content);
            window.Content = null;
            var canvas = new Border { Child = surface };
            canvas.Resources.MergedDictionaries.Add(window.Resources);
            try
            {
                canvas.Measure(new Size(window.Width, window.Height));
                canvas.Arrange(new Rect(0, 0, window.Width, window.Height));
                canvas.UpdateLayout();
                ListBoxItem row = Assert.IsType<ListBoxItem>(window.FolderList.ItemContainerGenerator.ContainerFromIndex(0));
                row.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Right)
                {
                    RoutedEvent = Mouse.PreviewMouseUpEvent
                });
                Assert.Empty(openedKeyList);
                Assert.False(window.IsClosed);

                // WPF 由通用隧道事件沿路径重新引发左键专用事件；直接 Raise 专用事件只会命中当前行。
                var click = new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
                {
                    RoutedEvent = Mouse.PreviewMouseUpEvent
                };
                row.RaiseEvent(click);

                Assert.True(click.Handled);
                Assert.Equal([context.VirtualKey], openedKeyList);
                Assert.True(window.IsClosed);
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window).Handle);
                Assert.False(window.IsVisible);
                Assert.Single(context.Settings.Load());
            }
            finally { window.Close(); canvas.Child = null; window.Content = surface; }
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OpenFolder_StaleHiddenOrDeletedNodeCannotOpen(bool deleteCollection)
    {
        using var context = new LauncherContext();
        context.Settings.SetVisibleNodes([context.LeafKey]);
        host.Run(() =>
        {
            var openedKeyList = new List<string>();
            var window = context.CreateWindow(openedKeyList.Add);
            try
            {
                if (deleteCollection) context.Service.Catalog.DeleteCollection(context.Leaf.Id);
                else context.Settings.Hide(context.LeafKey);

                Invoke(window, "OpenFolder", context.LeafKey);

                Assert.Empty(openedKeyList);
                Assert.False(window.IsClosed);
                Assert.Empty(Rows(window));
                Assert.Contains("已从桌面移除", window.StatusText.Text);
                Assert.True(File.Exists(context.TestFilePath));
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void EmptySettingsButton_OpensSettingsAndClosesWithoutChangingDesktopSelection()
    {
        using var context = new LauncherContext();
        host.Run(() =>
        {
            int settingsOpenCount = 0;
            var window = new DesktopFolderLauncherWindow(context.Service, _ => { }, () => settingsOpenCount++);
            Assert.Equal(Visibility.Visible, window.EmptyPanel.Visibility);
            window.EmptySettingsButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Assert.Equal(1, settingsOpenCount);
            Assert.True(window.IsClosed);
            Assert.Empty(context.Settings.Load());
        });
    }

    [Fact]
    public void OpenFolder_CallbackFailureRemainsAvailableForRetry()
    {
        using var context = new LauncherContext();
        context.Settings.SetVisibleNodes([context.LeafKey]);
        host.Run(() =>
        {
            int openCount = 0;
            var window = context.CreateWindow(_ => { if (++openCount == 1) throw new InvalidOperationException("isolated failure"); });
            try
            {
                Invoke(window, "OpenFolder", context.LeafKey);
                Assert.False(window.IsClosed);
                Assert.Contains("暂时无法", window.StatusText.Text);
                Invoke(window, "OpenFolder", context.LeafKey);
                Assert.True(window.IsClosed);
                Assert.Equal(2, openCount);
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void Close_WithPendingCatalogRefreshStopsTimerAndIgnoresLaterUpdates()
    {
        using var context = new LauncherContext();
        context.Settings.SetVisibleNodes([context.LeafKey]);
        host.Run(() =>
        {
            var window = context.CreateWindow();
            context.Service.Catalog.RenameCollection(context.Leaf.Id, "第一次更新");
            DispatcherTimer timer = Assert.IsType<DispatcherTimer>(Field(window, "_refreshTimer"));
            Assert.True(timer.IsEnabled);
            window.Close();
            Assert.False(timer.IsEnabled);
            context.Settings.Hide(context.LeafKey);
            context.Service.Catalog.RenameCollection(context.Leaf.Id, "关闭后的更新");
            window.RefreshFolders();
            Assert.False(timer.IsEnabled);
            Assert.Equal("印尼", Assert.Single(Rows(window)).Name);
            Assert.True(window.IsClosed);
        });
    }

    private static DesktopFolderLauncherWindow.FolderRow[] Rows(DesktopFolderLauncherWindow window) => window.FolderList.Items.Cast<DesktopFolderLauncherWindow.FolderRow>().ToArray();
    private static object? Field(object target, string name) => target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(target);
    private static void Invoke(object target, string method, params object[] arguments) => target.GetType().GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(target, arguments);

    private static void PumpUntil(Func<bool> predicate)
    {
        var stopwatch = Stopwatch.StartNew();
        while (!predicate() && stopwatch.Elapsed < TimeSpan.FromSeconds(3))
        {
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () => frame.Continue = false);
            Dispatcher.PushFrame(frame);
            Thread.Sleep(5);
        }
        Assert.True(predicate());
    }

    private sealed class LauncherContext : IDisposable
    {
        internal string DirectoryPath { get; } = Path.Combine(Path.GetTempPath(), "TuantuanFolderLauncherTests", Guid.NewGuid().ToString("N"));
        internal DataStore Store { get; }
        internal FileAssistantService Service { get; }
        internal FileDesktopFolderSettings Settings { get; }
        internal FileCollection Root { get; }
        internal FileCollection Leaf { get; }
        internal string RootKey => "collection:" + Root.Id;
        internal string LeafKey => "collection:" + Leaf.Id;
        internal string VirtualKey { get; }
        internal string TestFilePath { get; }

        internal LauncherContext()
        {
            Store = new DataStore(Path.Combine(DirectoryPath, "state")); Store.Initialize();
            Service = new FileAssistantService(Store);
            Settings = new FileDesktopFolderSettings(Store);
            Root = Service.Catalog.CreateCollection("工作文档");
            Leaf = Service.Catalog.CreateCollection("工作文档 / 设备协议 / 印尼");
            string rootPath = Path.Combine(DirectoryPath, "工作文档");
            string intermediatePath = Path.Combine(rootPath, "设备协议");
            Store.SetSetting("files.folder-collections.v1", new Dictionary<string, string>
            {
                [rootPath] = Root.Id,
                [Path.Combine(intermediatePath, "印尼")] = Leaf.Id
            });
            VirtualKey = "folder-group:" + Path.TrimEndingDirectorySeparator(Path.GetFullPath(intermediatePath)).ToUpperInvariant();
            TestFilePath = Path.Combine(DirectoryPath, "协议.txt");
            File.WriteAllText(TestFilePath, "isolated fixture");
            ManagedFile file = Service.Catalog.RegisterFile(TestFilePath);
            Service.Catalog.SetCollection(file.Id, Root.Id, true);
            Service.Catalog.SetCollection(file.Id, Leaf.Id, true);
        }

        internal DesktopFolderLauncherWindow CreateWindow(Action<string>? openFolder = null) => new(Service, openFolder ?? (_ => { }), () => { });

        public void Dispose()
        {
            Service.Dispose();
            if (Directory.Exists(DirectoryPath)) Directory.Delete(DirectoryPath, recursive: true);
        }
    }
}
