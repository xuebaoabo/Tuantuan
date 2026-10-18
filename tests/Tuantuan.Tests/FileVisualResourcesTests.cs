using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Tuantuan.Data;
using Tuantuan.Files;
using Tuantuan.Files.Views;
using Xunit;

namespace Tuantuan.Tests;

/// <summary>验证高频文件控件共享线程内样式，而菜单、文件命令和设计时加载仍各自独立。</summary>
[Collection("Hidden WPF draft lifecycle")]
public sealed class FileVisualResourcesTests(HiddenWpfHost host)
{
    [Fact]
    public void RepeatedFileControls_ShareStylesAndPalettes_KeepIndependentMenusAndCommands()
    {
        host.Run(() =>
        {
            ResourceDictionary previousResources = Application.Current.Resources;
            Application.Current.Resources = new ResourceDictionary();
            try
            {
                var first = new CollectionFileView();
                var second = new CollectionFileView();
                var node = new CollectionNodeView();
                var card = new FileCardView();
                FileContextMenu firstMenu = first.EnsureFileMenu();
                FileContextMenu secondMenu = second.EnsureFileMenu();
                FileContextMenu cardMenu = Assert.IsType<FileContextMenu>(card.ContextMenu);
                FrameworkElement[] controls = [first, second, node, card, firstMenu, secondMenu, cardMenu];
                ResourceDictionary sharedVisuals = SharedVisuals(first);
                FileThemePalette sharedPalette = Assert.IsType<FileThemePalette>(Assert.Single(sharedVisuals.MergedDictionaries));
                foreach (FrameworkElement control in controls)
                {
                    Assert.Same(sharedVisuals, SharedVisuals(control));
                    Assert.Same(sharedPalette, Assert.Single(SharedVisuals(control).MergedDictionaries));
                    Assert.Same(first.FindResource("Files.Button.Quiet"), control.FindResource("Files.Button.Quiet"));
                }
                Assert.Same(firstMenu.FindResource("Files.FileMenu"), secondMenu.FindResource("Files.FileMenu"));
                Assert.Same(firstMenu.FindResource("Files.FileMenu"), cardMenu.FindResource("Files.FileMenu"));
                Assert.NotSame(firstMenu, secondMenu);
                Assert.NotSame(firstMenu.Items[0], secondMenu.Items[0]);

                first.DataContext = new { OpenCommand = ApplicationCommands.Open };
                second.DataContext = new { OpenCommand = ApplicationCommands.Save };
                firstMenu.PlacementTarget = first.SelectButton;
                secondMenu.PlacementTarget = second.SelectButton;
                LayoutMenu(firstMenu);
                LayoutMenu(secondMenu);
                Assert.Same(first.DataContext, firstMenu.DataContext);
                Assert.Same(second.DataContext, secondMenu.DataContext);
                Assert.Same(ApplicationCommands.Open, Assert.IsType<MenuItem>(firstMenu.Items[0]).Command);
                Assert.Same(ApplicationCommands.Save, Assert.IsType<MenuItem>(secondMenu.Items[0]).Command);
                Assert.Empty(Application.Current.Resources);
            }
            finally { Application.Current.Resources = previousResources; }
        });
    }

    [Fact]
    public void SharedResources_AllFourThemeModes_UpdateExistingIndependentControls()
    {
        string directory = Path.Combine(Path.GetTempPath(), "TuantuanSharedVisualResources", Guid.NewGuid().ToString("N"));
        try
        {
            var store = new DataStore(directory);
            store.Initialize();
            host.Run(() =>
            {
                Func<bool> previousResolver = FileTheme.SystemUsesLightThemeResolver;
                FileTheme.SystemUsesLightThemeResolver = () => false;
                try
                {
                    Control[] controls = [new CollectionNodeView(), new CollectionFileView(), new FileCardView(), new FileContextMenu()];
                    const string sourceColor = "#FDFBF7";
                    string colorKey = FileTheme.GetResourceKey(sourceColor);
                    foreach (Control control in controls) control.SetResourceReference(Control.BackgroundProperty, colorKey);
                    object style = controls[0].FindResource("Files.Button.Quiet");
                    foreach (string mode in new[] { "classic", "light", "dark", "system" })
                    {
                        FileTheme.SetMode(store, mode);
                        PumpDataBindings();
                        foreach (Control control in controls)
                        {
                            Assert.Same(style, control.FindResource("Files.Button.Quiet"));
                            Assert.Equal(FileTheme.GetColor(sourceColor), Assert.IsType<SolidColorBrush>(control.Background).Color);
                            Assert.Equal(new CornerRadius(mode == "classic" ? 22 : 8), control.FindResource("Files.Radius.22"));
                        }
                    }
                    FileTheme.RefreshSystemTheme(true);
                    PumpDataBindings();
                    Assert.Equal("light", FileTheme.EffectiveMode);
                    Assert.All(controls, control => Assert.Equal(FileTheme.GetColor(sourceColor), Assert.IsType<SolidColorBrush>(control.Background).Color));
                }
                finally
                {
                    FileTheme.SystemUsesLightThemeResolver = previousResolver;
                    FileTheme.SetMode(store, "classic");
                }
            });
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public async Task Resources_OnAnotherStaDispatcher_DoNotShareWpfObjects()
    {
        ResourceDictionary? first = null;
        host.Run(() => first = new FileVisualResources().MergedDictionaries[0]);
        var created = new TaskCompletionSource<ResourceDictionary>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { created.SetResult(new FileVisualResources().MergedDictionaries[0]); }
            catch (Exception exception) { created.SetException(exception); }
            finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        }) { IsBackground = true, Name = "Tuantuan isolated resource STA" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        ResourceDictionary second = await created.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(thread.Join(TimeSpan.FromSeconds(10)));
        Assert.NotSame(first, second);
    }

    private static ResourceDictionary SharedVisuals(FrameworkElement control) =>
        Assert.IsType<FileVisualResources>(Assert.Single(control.Resources.MergedDictionaries)).MergedDictionaries[0];

    private static void LayoutMenu(ContextMenu menu)
    {
        PumpDataBindings();
        menu.Measure(new Size(300, 600));
        menu.Arrange(new Rect(0, 0, 300, 600));
        menu.UpdateLayout();
        PumpDataBindings();
    }

    private static void PumpDataBindings()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.DataBind, new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
    }
}
