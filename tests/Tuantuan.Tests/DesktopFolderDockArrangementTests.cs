using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Tuantuan.Data;
using Tuantuan.Desktop;
using Tuantuan.Files;
using Xunit;

namespace Tuantuan.Tests;

/// <summary>使用隔离文件与模拟屏幕坐标验证停靠原位；不显示窗口、不创建 HWND、不访问 Explorer。</summary>
[Collection("Hidden WPF draft lifecycle")]
public sealed class DesktopFolderDockArrangementTests(HiddenWpfHost host)
{
    [Theory]
    [InlineData(1, .35)]
    [InlineData(1, .80)]
    [InlineData(2, .35)]
    [InlineData(2, .80)]
    [InlineData(3, .35)]
    [InlineData(3, .80)]
    [InlineData(4, .35)]
    [InlineData(4, .80)]
    public void RefreshAndRestart_MiddleOrLowerDockPoint_PreservesNativePositionsAndSettings(int edgeValue, double fraction)
    {
        using var context = new ArrangementContext(3);
        foreach (string nodeKey in context.Keys) context.WorkAreaByKey[nodeKey] = new(-1800, -300, 400, 1300);
        context.EnableFolders(context.Keys, (FileDesktopFolderDockEdge)edgeValue, fraction);
        context.Settings.SetDisplayMode(context.Keys[1], FileDesktopFolderDisplayMode.Floating);
        FileDesktopFolderPlacement[] saved = context.Settings.Load().ToArray();
        int settingWrites = 0;
        context.Store.Changed += () => settingWrites++;
        host.Run(() =>
        {
            Dictionary<string, DesktopFolderNativeBounds> labels;
            using (FileDesktopFolderManager manager = context.CreateManager())
            {
                manager.Start();
                AssertNamedLabelsRemainAtSavedWindows(manager, context, saved);
                labels = Windows(manager).ToDictionary(entry => entry.Key, entry => LabelBounds(entry.Value, context));
                for (int iteration = 0; iteration < 5; iteration++)
                {
                    manager.Refresh();
                    foreach (DesktopFolderWindow window in Windows(manager).Values)
                    {
                        HoverHandle(window);
                        Assert.Equal(labels[window.NodeKey], LabelBounds(window, context));
                    }
                    TickDesktopRecovery(manager);
                    RefreshLabels(manager);
                    AssertNamedLabelsRemainAtSavedWindows(manager, context, saved);
                    foreach ((string nodeKey, DesktopFolderWindow window) in Windows(manager))
                        Assert.Equal(labels[nodeKey], LabelBounds(window, context));
                }
                Assert.Equal(saved, context.Settings.Load());
                Assert.Equal(0, settingWrites);
            }

            using FileDesktopFolderManager reopened = context.CreateManager();
            reopened.Start();
            AssertNamedLabelsRemainAtSavedWindows(reopened, context, saved);
            foreach ((string nodeKey, DesktopFolderWindow window) in Windows(reopened))
                Assert.Equal(labels[nodeKey], LabelBounds(window, context));
            Assert.Equal(saved, context.Settings.Load());
            Assert.Equal(0, settingWrites);
            context.AssertOriginalFileRetained();
            Assert.Empty(context.ErrorList);
        });
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void Refresh_AddHideOrUndockAnotherFolder_DoesNotMoveExistingWindowsOrLabels(int edgeValue)
    {
        using var context = new ArrangementContext(3);
        FileDesktopFolderDockEdge edge = (FileDesktopFolderDockEdge)edgeValue;
        context.EnableFolders(context.Keys.Take(2).ToArray(), edge, .65);
        host.Run(() =>
        {
            using FileDesktopFolderManager manager = context.CreateManager();
            manager.Start();
            DesktopFolderWindow first = Windows(manager)[context.Keys[0]];
            DesktopFolderWindow second = Windows(manager)[context.Keys[1]];
            DesktopFolderNativeBounds secondWindow = context.NativeByKey[second.NodeKey].Bounds;
            DesktopFolderNativeBounds secondLabel = LabelBounds(second, context);
            FileDesktopFolderPlacement secondSaved = context.Settings.Load().Single(placement => placement.NodeKey == second.NodeKey);

            context.EnableFolders(context.Keys, edge, .65);
            manager.Refresh();
            Assert.Same(second, Windows(manager)[second.NodeKey]);
            Assert.Equal(secondWindow, context.NativeByKey[second.NodeKey].Bounds);
            Assert.Equal(secondLabel, LabelBounds(second, context));

            context.Settings.Hide(first.NodeKey);
            manager.Refresh();
            Assert.True(first.IsClosed);
            Assert.Equal(secondWindow, context.NativeByKey[second.NodeKey].Bounds);
            Assert.Equal(secondLabel, LabelBounds(second, context));

            DesktopFolderWindow third = Windows(manager)[context.Keys[2]];
            context.SetEdge(third.NodeKey, FileDesktopFolderDockEdge.None);
            int settingWrites = 0;
            context.Store.Changed += () => settingWrites++;
            manager.Refresh();
            TickDesktopRecovery(manager);
            RefreshLabels(manager);
            Assert.Equal(Visibility.Visible, third.RootPanel.Visibility);
            Assert.Equal(Visibility.Collapsed, third.DockHandle.Visibility);
            Assert.Equal(secondWindow, context.NativeByKey[second.NodeKey].Bounds);
            Assert.Equal(secondLabel, LabelBounds(second, context));
            Assert.Equal(secondSaved, context.Settings.Load().Single(placement => placement.NodeKey == second.NodeKey));
            Assert.All(context.NativeByKey.Values, native => Assert.Equal(0, native.MoveCount));
            Assert.Equal(0, settingWrites);
            Assert.Equal(3, context.Service.Catalog.LoadCollections().Count);
            context.AssertOriginalFileRetained();
            Assert.Empty(context.ErrorList);
        });
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void Start_IdenticalDockPoints_DoesNotSpreadWindowsOrRewriteTheChosenPosition(int edgeValue)
    {
        using var context = new ArrangementContext(2);
        context.EnableFolders(context.Keys, (FileDesktopFolderDockEdge)edgeValue, .75, spacingFraction: 0);
        FileDesktopFolderPlacement[] saved = context.Settings.Load().ToArray();
        int settingWrites = 0;
        context.Store.Changed += () => settingWrites++;
        host.Run(() =>
        {
            using FileDesktopFolderManager manager = context.CreateManager();
            manager.Start();
            DesktopFolderWindow[] windows = Windows(manager).Values.ToArray();
            Assert.Equal(context.NativeByKey[windows[0].NodeKey].Bounds, context.NativeByKey[windows[1].NodeKey].Bounds);
            Assert.Equal(LabelBounds(windows[0], context), LabelBounds(windows[1], context));
            HoverHandle(windows[0]);
            HoverHandle(windows[1]);
            manager.Refresh();
            TickDesktopRecovery(manager);
            AssertNamedLabelsRemainAtSavedWindows(manager, context, saved);
            Assert.Equal(LabelBounds(windows[0], context), LabelBounds(windows[1], context));
            Assert.Equal(saved, context.Settings.Load());
            Assert.Equal(0, settingWrites);
            context.AssertOriginalFileRetained();
            Assert.Empty(context.ErrorList);
        });
    }

    [Fact]
    public void HoverHandle_SameEdgePeerStaysAccessibleWithoutMovingEitherWindow()
    {
        using var context = new ArrangementContext(4);
        context.EnableFolders(context.Keys, FileDesktopFolderDockEdge.Left, .35, spacingFraction: .10);
        context.ConfigurePosition(context.Keys[2], FileDesktopFolderDockEdge.Right, .45);
        context.WorkAreaByKey[context.Keys[3]] = new(-1920, 0, 0, 1040);
        context.ConfigurePosition(context.Keys[3], FileDesktopFolderDockEdge.Left, .45);
        FileDesktopFolderPlacement[] saved = context.Settings.Load().ToArray();
        host.Run(() =>
        {
            using FileDesktopFolderManager manager = context.CreateManager();
            manager.Start();
            DesktopFolderWindow first = Windows(manager)[context.Keys[0]];
            DesktopFolderWindow second = Windows(manager)[context.Keys[1]];
            DesktopFolderWindow differentEdge = Windows(manager)[context.Keys[2]];
            DesktopFolderWindow differentMonitor = Windows(manager)[context.Keys[3]];
            DesktopFolderNativeBounds firstLabel = LabelBounds(first, context);
            HoverHandle(differentEdge);
            HoverHandle(differentMonitor);
            HoverHandle(first);
            Assert.Equal(firstLabel, LabelBounds(first, context));

            Geometry clip = Assert.IsAssignableFrom<Geometry>(first.RootPanel.Clip);
            DesktopFolderNativeBounds secondLabel = LabelBounds(second, context);
            DesktopFolderNativeBounds firstWindow = context.NativeByKey[first.NodeKey].Bounds;
            DpiScale dpi = VisualTreeHelper.GetDpi(first);
            var peerCenterInContent = new Point(
                (secondLabel.Left + secondLabel.Width / 2.0 - firstWindow.Left) / dpi.DpiScaleX - first.RootPanel.Margin.Left,
                (secondLabel.Top + secondLabel.Height / 2.0 - firstWindow.Top) / dpi.DpiScaleY - first.RootPanel.Margin.Top);
            Assert.InRange(peerCenterInContent.X, 1, first.Width - 21);
            Assert.InRange(peerCenterInContent.Y, 1, first.Height - 21);
            Assert.False(clip.FillContains(peerCenterInContent));
            RefreshLabels(manager);
            Assert.Same(clip, first.RootPanel.Clip);
            HoverHandle(second);

            Assert.Equal(Visibility.Collapsed, first.RootPanel.Visibility);
            Assert.Equal(Visibility.Visible, second.RootPanel.Visibility);
            Assert.Equal(Visibility.Visible, differentEdge.RootPanel.Visibility);
            Assert.Equal(Visibility.Visible, differentMonitor.RootPanel.Visibility);
            AssertNamedLabelsRemainAtSavedWindows(manager, context, saved);
            Assert.Equal(saved, context.Settings.Load());
            Assert.Empty(context.ErrorList);
        });
    }

    [Theory]
    [InlineData("executing")]
    [InlineData("dragging")]
    [InlineData("file-menu")]
    public void RefreshDockLabels_InteractionInGroup_PreservesPositionAndActiveContent(string interaction)
    {
        using var context = new ArrangementContext(2);
        context.EnableFolders(context.Keys, FileDesktopFolderDockEdge.Left, .60, spacingFraction: .10);
        FileDesktopFolderPlacement[] saved = context.Settings.Load().ToArray();
        host.Run(() =>
        {
            using FileDesktopFolderManager manager = context.CreateManager();
            manager.Start();
            DesktopFolderWindow active = Windows(manager)[context.Keys[0]];
            DesktopFolderWindow peer = Windows(manager)[context.Keys[1]];
            var menu = new ContextMenu();
            HoverHandle(active);
            SetInteraction(active, interaction, menu, enabled: true);
            try
            {
                HoverHandle(peer);
                RefreshLabels(manager);
                TickDesktopRecovery(manager);
                Assert.True(active.HasDockInteraction);
                Assert.Equal(Visibility.Visible, active.RootPanel.Visibility);
                Assert.Equal(Visibility.Visible, peer.RootPanel.Visibility);
                AssertNamedLabelsRemainAtSavedWindows(manager, context, saved);

                SetInteraction(active, interaction, menu, enabled: false);
                RefreshLabels(manager);
                HoverHandle(peer);
                Assert.False(active.HasDockInteraction);
                Assert.Equal(Visibility.Collapsed, active.RootPanel.Visibility);
                AssertNamedLabelsRemainAtSavedWindows(manager, context, saved);
                Assert.Equal(saved, context.Settings.Load());
                Assert.Empty(context.ErrorList);
            }
            finally { SetInteraction(active, interaction, menu, enabled: false); }
        });
    }

    private static void AssertNamedLabelsRemainAtSavedWindows(FileDesktopFolderManager manager, ArrangementContext context,
        IReadOnlyList<FileDesktopFolderPlacement> saved)
    {
        Assert.Equal(saved.Count, Windows(manager).Count);
        foreach (FileDesktopFolderPlacement placement in saved)
        {
            DesktopFolderWindow window = Windows(manager)[placement.NodeKey];
            FakeDockPosition native = context.NativeByKey[placement.NodeKey];
            Assert.Equal(placement.ScreenLeft, native.Bounds.Left);
            Assert.Equal(placement.ScreenTop, native.Bounds.Top);
            Assert.Equal((int)window.Width, native.Bounds.Width);
            Assert.Equal((int)window.Height, native.Bounds.Height);
            Assert.Equal(0, native.MoveCount);
            window.DockHandleName.GetBindingExpression(TextBlock.TextProperty)!.UpdateTarget();
            Assert.Equal(window.FolderStack.FolderName, window.DockHandleName.Text);
            Assert.Equal(Visibility.Visible, window.DockHandle.Visibility);
            DesktopFolderNativeBounds label = LabelBounds(window, context);
            Assert.InRange(label.Left, native.Bounds.Left, native.Bounds.Left + native.Bounds.Width - label.Width);
            Assert.InRange(label.Top, native.Bounds.Top, native.Bounds.Top + native.Bounds.Height - label.Height);
            Assert.False(window.IsVisible);
            Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window).Handle);
        }
    }

    private static void SetInteraction(DesktopFolderWindow window, string interaction, ContextMenu menu, bool enabled)
    {
        if (interaction == "file-menu")
        {
            if (enabled) window.FolderStack.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
            Invoke(window.FolderStack, enabled ? "OnContextMenuOpened" : "OnContextMenuClosed", menu, new RoutedEventArgs());
            return;
        }
        SetField(window, interaction == "dragging" ? "_isDragging" : "_isExecuting", enabled);
    }

    private static void HoverHandle(DesktopFolderWindow window) => window.DockHandle.RaiseEvent(
        new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = Mouse.MouseEnterEvent });

    private static void TickDesktopRecovery(FileDesktopFolderManager manager) =>
        Invoke(manager, "OnDesktopRecoveryTimerTick", null!, EventArgs.Empty);

    private static void RefreshLabels(FileDesktopFolderManager manager) => Invoke(manager, "RefreshDockLabels");

    private static DesktopFolderNativeBounds LabelBounds(DesktopFolderWindow window, ArrangementContext context)
    {
        DesktopFolderNativeBounds native = context.NativeByKey[window.NodeKey].Bounds;
        DpiScale dpi = VisualTreeHelper.GetDpi(window);
        return new(native.Left + (int)Math.Round(window.DockHandle.Margin.Left * dpi.DpiScaleX),
            native.Top + (int)Math.Round(window.DockHandle.Margin.Top * dpi.DpiScaleY),
            (int)Math.Round(window.DockHandle.Width * dpi.DpiScaleX), (int)Math.Round(window.DockHandle.Height * dpi.DpiScaleY));
    }

    private static Dictionary<string, DesktopFolderWindow> Windows(FileDesktopFolderManager manager) =>
        (Dictionary<string, DesktopFolderWindow>)manager.GetType().GetField("_windowDictionary", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(manager)!;

    private static void SetField(object owner, string name, object value) => owner.GetType()
        .GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(owner, value);

    private static void Invoke(object owner, string name, params object[] arguments) => owner.GetType()
        .GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(owner, arguments);

    private sealed class FakeDockPosition(DesktopInterop.PixelRect workArea, DesktopFolderNativeBounds bounds)
    {
        internal DesktopFolderNativeBounds Bounds { get; private set; } = bounds;
        internal int MoveCount { get; private set; }

        internal DesktopFolderDockPosition CreatePosition() => new(() => Bounds, _ => workArea, (left, top) =>
        {
            MoveCount++;
            Bounds = Bounds with { Left = left, Top = top };
        });
    }

    private sealed class ArrangementContext : IDisposable
    {
        private readonly string _testDirectory = Path.Combine(Path.GetTempPath(), "TuantuanDockArrangementTests", Guid.NewGuid().ToString("N"));
        private readonly string _originalPath;
        private readonly ManagedFile _original;
        private const string OriginalContent = "停靠操作不应移动或改写这个隔离文件。";

        internal ArrangementContext(int count)
        {
            Store = new DataStore(Path.Combine(_testDirectory, "state"));
            Store.Initialize();
            Service = new FileAssistantService(Store);
            Settings = new FileDesktopFolderSettings(Store);
            Keys = Enumerable.Range(0, count).Select(index => "collection:" + Service.Catalog.CreateCollection("停靠文件夹 " + index).Id).ToArray();
            foreach (string nodeKey in Keys) WorkAreaByKey[nodeKey] = new(0, 0, 1920, 1040);
            _originalPath = Path.Combine(_testDirectory, "原文件.txt");
            File.WriteAllText(_originalPath, OriginalContent);
            _original = Service.Catalog.RegisterFile(_originalPath);
            Service.Catalog.SetCollection(_original.Id, Keys[0][11..], true);
        }

        internal DataStore Store { get; }
        internal FileAssistantService Service { get; }
        internal FileDesktopFolderSettings Settings { get; }
        internal string[] Keys { get; }
        internal Dictionary<string, DesktopInterop.PixelRect> WorkAreaByKey { get; } = new();
        internal Dictionary<string, FakeDockPosition> NativeByKey { get; } = new();
        internal List<Exception> ErrorList { get; } = new();

        internal void EnableFolders(string[] nodeKeys, FileDesktopFolderDockEdge edge, double fraction, double spacingFraction = .03)
        {
            Settings.SetVisibleNodes(nodeKeys);
            for (int index = 0; index < nodeKeys.Length; index++)
                ConfigurePosition(nodeKeys[index], edge, fraction + index * spacingFraction);
        }

        internal void ConfigurePosition(string nodeKey, FileDesktopFolderDockEdge edge, double fraction)
        {
            DesktopInterop.PixelRect work = WorkAreaByKey[nodeKey];
            int left = work.Left + (int)((work.Width - 380) * fraction);
            int top = work.Top + (int)((work.Height - 430) * fraction);
            (left, top) = edge switch
            {
                FileDesktopFolderDockEdge.Left => (work.Left, top),
                FileDesktopFolderDockEdge.Right => (work.Right - 380, top),
                FileDesktopFolderDockEdge.Top => (left, work.Top),
                FileDesktopFolderDockEdge.Bottom => (left, work.Bottom - 430),
                _ => (left, top)
            };
            Settings.SavePlacement(Settings.Load().Single(placement => placement.NodeKey == nodeKey) with
            {
                IsEdgeDockingEnabled = true, DockEdge = edge, ScreenLeft = left, ScreenTop = top
            });
        }

        internal void SetEdge(string nodeKey, FileDesktopFolderDockEdge edge) =>
            Settings.SavePlacement(Settings.Load().Single(placement => placement.NodeKey == nodeKey) with { DockEdge = edge });

        internal FileDesktopFolderManager CreateManager() => new(Service, Dispatcher.CurrentDispatcher,
            (_, _) => { }, ErrorList.Add, window =>
            {
                FileDesktopFolderPlacement placement = Settings.Load().Single(item => item.NodeKey == window.NodeKey);
                var native = new FakeDockPosition(WorkAreaByKey[window.NodeKey], new(
                    placement.ScreenLeft!.Value, placement.ScreenTop!.Value, (int)window.Width, (int)window.Height));
                NativeByKey[window.NodeKey] = native;
                SetField(window, "_dockPosition", native.CreatePosition());
                Invoke(window, "RestoreEdgeDocking");
            }, _ => { }, _ => true);

        internal void AssertOriginalFileRetained()
        {
            ManagedFile current = Assert.IsType<ManagedFile>(Service.Catalog.FindFile(_original.Id));
            Assert.True(current.IsManaged);
            Assert.Equal(_originalPath, current.Path);
            Assert.Equal(OriginalContent, File.ReadAllText(_originalPath));
            Assert.Contains(current.Collections, collection => collection.Id == Keys[0][11..]);
        }

        public void Dispose()
        {
            Service.Dispose();
            if (Directory.Exists(_testDirectory)) Directory.Delete(_testDirectory, recursive: true);
        }
    }
}
