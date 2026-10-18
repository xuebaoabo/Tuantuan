using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using TactileUI.Wpf;
using Tuantuan.Files.Views;
using Xunit;

namespace Tuantuan.Tests;

/// <summary>文件夹层叠布局和动效终态均在无窗口句柄的真实 WPF 控件上验证。</summary>
[Collection("Hidden WPF draft lifecycle")]
public sealed class DesktopFolderStackTests(HiddenWpfHost host)
{
    [Fact]
    public void Expansion_FansCurrentCardsUpwardWithoutMovingFolderBaseOrChangingSize()
    {
        host.Run(() =>
        {
            var view = CreateStack();
            Layout(view);
            ContentPresenter[] closedCards = CardContainers(view);
            double[] closedTopArray = closedCards.Select(Canvas.GetTop).ToArray();
            Point folderBase = view.FrontPlate.TransformToAncestor(view).Transform(new Point(180, 380));
            Size closedSize = view.DesiredSize;
            Assert.Equal(4, closedCards.Length);
            Assert.All(closedCards, card => Assert.False(card.IsHitTestVisible));

            view.IsExpanded = true;
            Layout(view);

            ContentPresenter[] expandedCards = CardContainers(view);
            Assert.Equal(closedCards, expandedCards);
            Assert.Equal(closedSize, view.DesiredSize);
            Assert.Equal(new Size(360, 410), view.DesiredSize);
            Assert.Equal(folderBase, view.FrontPlate.TransformToAncestor(view).Transform(new Point(180, 380)));
            for (int index = 0; index < expandedCards.Length; index++)
            {
                Assert.True(Canvas.GetTop(expandedCards[index]) < closedTopArray[index] - 50);
                Assert.True(expandedCards[index].IsHitTestVisible);
                if (index > 0)
                {
                    Assert.True(Canvas.GetTop(expandedCards[index]) > Canvas.GetTop(expandedCards[index - 1]) + 24);
                    Assert.True(Canvas.GetLeft(expandedCards[index]) > Canvas.GetLeft(expandedCards[index - 1]));
                }
            }

            view.IsExpanded = false;
            Layout(view);
            Assert.Equal(closedTopArray, CardContainers(view).Select(Canvas.GetTop));
            Assert.All(CardContainers(view), card => Assert.False(card.IsHitTestVisible));
            Assert.Equal(folderBase, view.FrontPlate.TransformToAncestor(view).Transform(new Point(180, 380)));
        });
    }

    [Fact]
    public void MotionDisabled_StopsExistingClocksAndRapidTogglesSettleAtLastRequestedState()
    {
        host.Run(() =>
        {
            var view = CreateStack();
            view.AnimationsEnabled = true;
            view.IsExpanded = true;
            Layout(view);
            DependencyProperty progressProperty = (DependencyProperty)typeof(DesktopFolderStackView)
                .GetField("ExpansionProgressProperty", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
            view.BeginAnimation(progressProperty, new DoubleAnimation(0, 1, TimeSpan.FromSeconds(30)));
            view.FrontPitch.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(.9, 1, TimeSpan.FromSeconds(30)));
            view.FolderLean.BeginAnimation(SkewTransform.AngleXProperty, new DoubleAnimation(-1, 0, TimeSpan.FromSeconds(30)));

            Motion.SetIsEnabled(view, false);

            Assert.False(view.HasAnimatedProperties);
            Assert.False(view.FrontPitch.HasAnimatedProperties);
            Assert.False(view.FolderLean.HasAnimatedProperties);
            Assert.Equal(1, view.ExpansionProgress);
            Assert.Equal(1, view.FrontPitch.ScaleY);
            Assert.Equal(0, view.FolderLean.AngleX);
            for (int index = 0; index < 15; index++) view.IsExpanded = index % 2 == 0;
            view.IsExpanded = false;
            Layout(view);
            Assert.Equal(0, view.ExpansionProgress);
            Assert.All(CardContainers(view), card => Assert.False(card.IsHitTestVisible));
            view.IsExpanded = true;
            Layout(view);
            Assert.Equal(1, view.ExpansionProgress);
            Assert.False(view.HasAnimatedProperties);
            Assert.All(CardContainers(view), card => Assert.True(card.IsHitTestVisible));
        });
    }

    [Fact]
    public void PageReplacement_KeepsExpandedPoseAndUsesOnlyNewCards()
    {
        host.Run(() =>
        {
            var view = CreateStack();
            view.IsExpanded = true;
            Layout(view);
            StackTestCard[] replacementArray = [new("下一页.png", "PNG"), new("最后一份.pdf", "PDF")];

            view.Cards = replacementArray;
            Layout(view);

            ContentPresenter[] cards = CardContainers(view);
            Assert.Equal(2, cards.Length);
            Assert.Equal(replacementArray, view.FileCards.Items.Cast<StackTestCard>());
            Assert.All(cards, card => Assert.True(card.IsHitTestVisible));
            Assert.Equal(25, Canvas.GetTop(cards[0]));
            Assert.Equal(57, Canvas.GetTop(cards[1]));
            Assert.Equal(1, view.ExpansionProgress);
        });
    }

    [Fact]
    public void FrontSingleClickDoesNotToggle_AndOnlyLeftDoubleClickRequestsFolderOpen()
    {
        host.Run(() =>
        {
            var view = CreateStack();
            view.IsExpanded = true;
            int openCount = 0;
            view.OpenRequested += (_, _) => openCount++;
            Layout(view);
            Button[] fileButtons = CardContainers(view).Select(card => VisualDescendants(card).OfType<Button>().Single()).ToArray();
            StackTestCard[] files = view.Cards!.Cast<StackTestCard>().ToArray();

            InvokeClick(fileButtons[2]);
            InvokeClick(view.MenuButton);

            Assert.Equal(1, files[2].OpenCount);
            Assert.All(files.Where((_, index) => index != 2), file => Assert.Equal(0, file.OpenCount));
            Assert.Equal(0, openCount);
            Assert.True(view.IsExpanded);

            InvokeClick(view.FrontButton);

            Assert.Equal(0, openCount);
            Assert.True(view.IsExpanded);

            var leftDoubleClick = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
                { RoutedEvent = Control.PreviewMouseDoubleClickEvent };
            view.FrontButton.RaiseEvent(leftDoubleClick);
            Assert.True(leftDoubleClick.Handled);
            Assert.Equal(1, openCount);

            var rightDoubleClick = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Right)
                { RoutedEvent = Control.PreviewMouseDoubleClickEvent };
            view.FrontButton.RaiseEvent(rightDoubleClick);
            Assert.False(rightDoubleClick.Handled);
            Assert.Equal(1, openCount);
            Assert.True(view.IsExpanded);

            Assert.True(view.BackPlate.IsHitTestVisible);
            var tabDoubleClick = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
                { RoutedEvent = Mouse.MouseDownEvent };
            typeof(MouseButtonEventArgs).GetProperty(nameof(MouseButtonEventArgs.ClickCount))!.SetValue(tabDoubleClick, 2);
            view.BackPlate.RaiseEvent(tabDoubleClick);
            Assert.True(tabDoubleClick.Handled);
            Assert.Equal(2, openCount);

            fileButtons[0].RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
                { RoutedEvent = Control.PreviewMouseDoubleClickEvent });
            Assert.Equal(2, openCount);

            var keyArguments = new KeyEventArgs(Keyboard.PrimaryDevice, new FolderPresentationSource(), 0, Key.Enter)
                { RoutedEvent = Keyboard.PreviewKeyDownEvent };
            view.FrontButton.RaiseEvent(keyArguments);
            Assert.True(keyArguments.Handled);
            Assert.Equal(3, openCount);
        });
    }

    [Fact]
    public void Hover_ExpandsImmediately_ReentryCancelsDelayedCollapse_AndLeavingCloses()
    {
        host.Run(() =>
        {
            var view = CreateStack();
            Layout(view);
            Assert.False(view.IsExpanded);
            Assert.Null(view.FolderCanvas.Background);

            RaisePointerEvent(view, Mouse.MouseEnterEvent);

            Assert.True(view.IsExpanded);
            Assert.Equal(1, view.ExpansionProgress);
            Assert.NotNull(view.FolderCanvas.Background);
            RaisePointerEvent(view, Mouse.MouseLeaveEvent);
            Assert.True(view.IsExpanded);
            RaisePointerEvent(view, Mouse.MouseEnterEvent);
            AdvanceDispatcher();
            Assert.True(view.IsExpanded);

            RaisePointerEvent(view, Mouse.MouseLeaveEvent);
            AdvanceDispatcher();

            Assert.False(view.IsExpanded);
            Assert.Equal(0, view.ExpansionProgress);
            Assert.Null(view.FolderCanvas.Background);
            Assert.All(CardContainers(view), card => Assert.False(card.IsHitTestVisible));
        });
    }

    [Fact]
    public void CardMenuAndOwnerMenu_KeepExpandedUntilBothClose()
    {
        host.Run(() =>
        {
            var view = CreateStack();
            Layout(view);
            RaisePointerEvent(view, Mouse.MouseEnterEvent);
            Button fileButton = VisualDescendants(CardContainers(view)[0]).OfType<Button>().Single();
            var cardMenu = Assert.IsType<FileContextMenu>(fileButton.ContextMenu);
            var folderMenu = new ContextMenu();
            view.ObserveContextMenu(folderMenu);
            view.ObserveContextMenu(folderMenu);

            cardMenu.RaiseEvent(new RoutedEventArgs(ContextMenu.OpenedEvent));
            folderMenu.RaiseEvent(new RoutedEventArgs(ContextMenu.OpenedEvent));
            RaisePointerEvent(view, Mouse.MouseLeaveEvent);
            AdvanceDispatcher();
            Assert.True(view.IsExpanded);

            cardMenu.RaiseEvent(new RoutedEventArgs(ContextMenu.ClosedEvent));
            AdvanceDispatcher();
            Assert.True(view.IsExpanded);

            folderMenu.RaiseEvent(new RoutedEventArgs(ContextMenu.ClosedEvent));
            AdvanceDispatcher();
            Assert.False(view.IsExpanded);
        });
    }

    [Fact]
    public void KeepExpanded_HoldsDuringOperation_AndReleaseRestoresPointerState()
    {
        host.Run(() =>
        {
            var view = CreateStack();
            Layout(view);
            RaisePointerEvent(view, Mouse.MouseEnterEvent);
            view.KeepExpanded = true;
            RaisePointerEvent(view, Mouse.MouseLeaveEvent);
            AdvanceDispatcher();
            Assert.True(view.IsExpanded);

            view.KeepExpanded = false;
            AdvanceDispatcher();
            Assert.False(view.IsExpanded);
        });
    }

    [Fact]
    public void Unloaded_CancelsPendingCollapseAndIgnoresLatePointerAndMenuEvents()
    {
        host.Run(() =>
        {
            var view = CreateStack();
            Layout(view);
            var menu = new ContextMenu();
            view.ObserveContextMenu(menu);
            RaisePointerEvent(view, Mouse.MouseEnterEvent);
            RaisePointerEvent(view, Mouse.MouseLeaveEvent);
            view.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
            int changeCount = 0;
            view.ExpansionChanged += (_, _) => changeCount++;

            RaisePointerEvent(view, Mouse.MouseEnterEvent);
            menu.RaiseEvent(new RoutedEventArgs(ContextMenu.OpenedEvent));
            menu.RaiseEvent(new RoutedEventArgs(ContextMenu.ClosedEvent));
            AdvanceDispatcher();

            Assert.False(view.IsExpanded);
            Assert.False(view.HasAnimatedProperties);
            Assert.False(view.FrontPitch.HasAnimatedProperties);
            Assert.False(view.FolderLean.HasAnimatedProperties);
            Assert.Equal(0, changeCount);
        });
    }

    [Fact]
    public void DisabledHover_PreservesExplicitStaticPose_AndSelectionPageStartsCollapsed()
    {
        host.Run(() =>
        {
            var view = CreateStack();
            view.HoverExpansionEnabled = false;
            view.IsExpanded = true;
            RaisePointerEvent(view, Mouse.MouseEnterEvent);
            RaisePointerEvent(view, Mouse.MouseLeaveEvent);
            AdvanceDispatcher();
            Assert.True(view.IsExpanded);

            var page = new DesktopFoldersPage();
            Assert.False(page.StackPreview.IsExpanded);
            RaisePointerEvent(page.StackPreview, Mouse.MouseEnterEvent);
            Assert.True(page.StackPreview.IsExpanded);
            InvokeClick(page.StackPreview.FrontButton);
            Assert.True(page.StackPreview.IsExpanded);
            RaisePointerEvent(page.StackPreview, Mouse.MouseLeaveEvent);
            AdvanceDispatcher();
            Assert.False(page.StackPreview.IsExpanded);
        });
    }

    [Fact]
    public void LightClosedLightExpandedAndDarkExpanded_RenderAsThreeStableFolderStates()
    {
        host.Run(() =>
        {
            var closed = CreateStack();
            closed.FolderName = "工作文档";
            var expanded = CreateStack();
            expanded.FolderName = "项目资料";
            expanded.IsExpanded = true;
            var dark = CreateStack();
            dark.FolderName = "设计归档";
            dark.IsExpanded = true;
            dark.IsDark = true;
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(24, 12, 24, 28) };
            row.Children.Add(closed);
            row.Children.Add(expanded);
            row.Children.Add(dark);
            var surface = new Border
            {
                Width = 1128,
                Height = 450,
                Background = new SolidColorBrush(Color.FromRgb(24, 28, 36)),
                Child = row
            };
            Layout(surface, 1128, 450);

            Assert.Equal(new Size(360, 410), closed.DesiredSize);
            Assert.Equal(closed.DesiredSize, expanded.DesiredSize);
            Assert.Equal(expanded.DesiredSize, dark.DesiredSize);
            Assert.False(closed.IsDark);
            Assert.True(dark.IsDark);
            var lightBrush = Assert.IsType<LinearGradientBrush>(expanded.FrontPlate.Fill);
            var darkBrush = Assert.IsType<LinearGradientBrush>(dark.FrontPlate.Fill);
            Assert.NotEqual(lightBrush.GradientStops[0].Color, darkBrush.GradientStops[0].Color);
            SaveOffscreen(surface, 1128, 450, "folder-states-comparison.png");
        });
    }

    private static DesktopFolderStackView CreateStack() => new()
    {
        AnimationsEnabled = false,
        FolderName = "工作文档",
        Summary = "4 个文件 · 悬停展开",
        Cards = new StackTestCard[]
        {
            new("项目说明.docx", "DOCX"), new("设计参考.png", "PNG"),
            new("项目计划.xlsx", "XLSX"), new("设备接口协议.pdf", "PDF")
        }
    };

    private static ContentPresenter[] CardContainers(DesktopFolderStackView view) => Enumerable.Range(0, view.FileCards.Items.Count)
        .Select(index => Assert.IsType<ContentPresenter>(view.FileCards.ItemContainerGenerator.ContainerFromIndex(index))).ToArray();

    private static void InvokeClick(Button button) => typeof(Button).GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(button, null);

    private static void RaisePointerEvent(DesktopFolderStackView view, RoutedEvent routedEvent) =>
        view.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount) { RoutedEvent = routedEvent });

    private static void AdvanceDispatcher()
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(230)
        };
        timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
        timer.Start();
        try { Dispatcher.PushFrame(frame); }
        finally { timer.Stop(); }
    }

    private static void Layout(FrameworkElement surface, double width = 360, double height = 410)
    {
        surface.Measure(new Size(width, height));
        surface.Arrange(new Rect(0, 0, width, height));
        surface.UpdateLayout();
        Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.DataBind, new Action(() => { }));
        surface.UpdateLayout();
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

    private static void SaveOffscreen(FrameworkElement surface, int width, int height, string filename)
    {
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(surface);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        DirectoryInfo? workspace = new(AppContext.BaseDirectory);
        while (workspace is not null && !File.Exists(Path.Combine(workspace.FullName, "Tuantuan.slnx"))) workspace = workspace.Parent;
        Assert.NotNull(workspace);
        string directory = Path.Combine(workspace.FullName, "artifacts", "desktop-folders-preview");
        Directory.CreateDirectory(directory);
        string output = Path.Combine(directory, filename);
        string pending = output + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (FileStream stream = File.Create(pending)) encoder.Save(stream);
            File.Move(pending, output, overwrite: true);
        }
        finally { if (File.Exists(pending)) File.Delete(pending); }
    }

    private sealed class StackTestCard
    {
        internal StackTestCard(string name, string extension)
        {
            Name = name;
            Extension = extension;
            OpenCommand = new CallbackCommand(() => OpenCount++);
        }

        public string Name { get; }
        public string Extension { get; }
        public string KindLabel => Extension;
        public string Path => Name;
        public string Detail => "本地文件";
        public string BodyLines => "";
        public Brush CoverBrush => new LinearGradientBrush(Color.FromRgb(73, 91, 109), Color.FromRgb(22, 28, 34), 90);
        public Brush HeaderBrush => Brushes.White;
        public ImageSource? Thumbnail => null;
        public bool HasThumbnail => false;
        public int OpenCount { get; private set; }
        public ICommand OpenCommand { get; }
    }

    private sealed class CallbackCommand(Action callback) : ICommand
    {
        public bool CanExecute(object? parameter) => true;
        public void Execute(object? parameter) => callback();
        public event EventHandler? CanExecuteChanged { add { } remove { } }
    }

    private sealed class FolderPresentationSource : PresentationSource
    {
        public override Visual RootVisual { get; set; } = new DrawingVisual();
        public override bool IsDisposed => false;
        protected override CompositionTarget GetCompositionTargetCore() => null!;
    }
}
