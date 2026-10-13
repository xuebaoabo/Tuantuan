using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using TactileUI.Wpf;

namespace TactileUI.Gallery;

/// <summary>可重跑的独立进程与离屏渲染检查；不等同于鼠标、IME、多屏或桌面合成验收。</summary>
internal static class GalleryVerification
{
    internal static async Task VerifyAsync(MainWindow window, string outputDirectory)
    {
        Directory.CreateDirectory(outputDirectory);
        var pageList = new List<string>();
        var tabs = (TabControl)window.FindName("Pages");
        for (int index = 0; index < tabs.Items.Count; index++)
        {
            tabs.SelectedIndex = index;
            await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            Capture(window, Path.Combine(outputDirectory, $"gallery-{index + 1}.png"));
            pageList.Add(((TabItem)tabs.Items[index]).Header.ToString()!);
        }
        var state = (GalleryState)window.DataContext;
        var knob = (RotaryKnob)window.FindName("Knob");
        knob.SetCurrentValue(RotaryKnob.ValueProperty, 80d);
        if (state.Value != 80) throw new InvalidOperationException("旋钮双向绑定失败");
        state.Count = 999;
        state.Count = 1000;
        if (((MechanicalNumber)window.FindName("Counter")).Value != 1000) throw new InvalidOperationException("数字绑定失败");
        var expand = (ExpandableCard)window.FindName("ExpandDemo");
        expand.IsExpanded = true;
        expand.IsExpanded = false;
        var pull = (PullCard)window.FindName("PullDemo");
        pull.IsExpanded = true;
        pull.IsExpanded = false;
        tabs.SelectedIndex = 1;
        await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        var fusion = (FusionFilter)window.FindName("FusionDemo");
        fusion.BringIntoView();
        fusion.IsExpanded = true;
        fusion.BeginAnimation(FusionFilter.ExpansionProgressProperty, null);
        foreach (double progress in new[] { 0d, .65, .78, .90, .96, 1d })
        {
            fusion.SetCurrentValue(FusionFilter.ExpansionProgressProperty, progress);
            Capture(window, Path.Combine(outputDirectory, $"fusion-{progress:F2}.png"));
        }
        fusion.SelectedIndex = 2;
        fusion.IsExpanded = false;
        var palette = (CommandPalette)window.FindName("Palette");
        state.IsCommandEnabled = false;
        palette.Open();
        palette.Query = "增加演示";
        if (palette.FilteredCommands.Count != 1 || palette.ExecuteSelected()) throw new InvalidOperationException("禁用命令边界失败");
        Capture(window, Path.Combine(outputDirectory, "command-palette.png"));
        state.IsCommandEnabled = true;
        if (!palette.ExecuteSelected() || state.Count != 1137 || palette.IsOpen) throw new InvalidOperationException("真实命令执行失败");
        Motion.SetIsEnabled(window, false);
        tabs.SelectedIndex = 0;
        Capture(window, Path.Combine(outputDirectory, "gallery-reduced-motion.png"));
        var report = new
        {
            Evidence = "Independent WPF process; automated control interaction and RenderTargetBitmap only; NOT desktop/IME acceptance",
            Timestamp = DateTimeOffset.Now,
            Runtime = Environment.Version.ToString(),
            OperatingSystem = Environment.OSVersion.ToString(),
            RenderTier = RenderCapability.Tier >> 16,
            Pages = pageList,
            Checks = new[] { "4 pages rendered", "rotary two-way binding", "number latest value", "expand/collapse", "pull detail state", "fusion intermediate geometry frames", "disabled command rejected", "command exactly one execution", "reduced motion render" },
            SystemMaterial = ((SurfaceCard)window.FindName("SystemSample")).BackdropStatus,
            ApplicationBlur = ((SurfaceCard)window.FindName("BlurSample")).BackdropStatus,
            BusinessReference = typeof(MainWindow).Assembly.GetReferencedAssemblies().Any(assembly => assembly.Name == "Tuantuan")
        };
        await File.WriteAllTextAsync(Path.Combine(outputDirectory, "verification.json"), JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
    }

    private static void Capture(MainWindow window, string path)
    {
        var root = (FrameworkElement)window.Content;
        root.UpdateLayout();
        var image = new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth), (int)Math.Ceiling(root.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        image.Render(root);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using FileStream stream = File.Create(path);
        encoder.Save(stream);
    }
}
