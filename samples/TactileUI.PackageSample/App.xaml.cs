using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using TactileUI.Wpf;

namespace TactileUI.PackageSample;

/// <summary>只通过本地 NuGet 引用验证 BAML 主题、控件默认模板及宿主命令。</summary>
public partial class App : Application
{
    /// <inheritdoc />
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var slider = new Slider { Minimum = 0, Maximum = 100, Value = 35 };
        var knob = new RotaryKnob { Width = 140, Height = 140, Maximum = 100, Step = 5 };
        knob.SetBinding(RotaryKnob.ValueProperty, new Binding(nameof(Slider.Value)) { Source = slider, Mode = BindingMode.TwoWay });
        var button = new Button { Content = "打开包内命令面板", Style = (Style)FindResource("Tactile.Button"), Margin = new Thickness(0, 12, 0, 12) };
        var panel = new StackPanel();
        panel.Children.Add(new TextBlock { Text = "独立 NuGet 包消费示例", FontSize = 22, Margin = new Thickness(0, 0, 0, 16) });
        panel.Children.Add(knob);
        panel.Children.Add(slider);
        panel.Children.Add(button);
        var command = new SampleCommand();
        var palette = new CommandPalette { ItemsSource = new[] { new CommandItem("执行包引用验证", "只改变内存计数", command) } };
        panel.Children.Add(palette);
        button.Click += (_, _) => palette.Open();
        var card = new SurfaceCard { Content = panel, Padding = new Thickness(24), HoverGlowEnabled = true };
        var window = new Window { Title = "TactileUI NuGet 消费示例", Width = 640, Height = 650, Content = card };
        if (e.Args.Length == 2 && e.Args[0] == "--verify")
        {
            window.Left = -30000;
            window.Top = -30000;
            window.ShowActivated = false;
            window.ShowInTaskbar = false;
            window.Loaded += (_, _) =>
            {
                try
                {
                    palette.Open();
                    palette.Query = "包引用";
                    window.UpdateLayout();
                    if (!palette.ExecuteSelected() || command.Count != 1) throw new InvalidOperationException("包内命令执行失败");
                    knob.SetCurrentValue(RotaryKnob.ValueProperty, 70d);
                    if (slider.Value != 70 || card.Template is null || button.Template is null || knob.ActualWidth <= 0) throw new InvalidOperationException("包内模板/绑定未加载");
                    Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(e.Args[1]))!);
                    File.WriteAllText(e.Args[1], $"Verified package-only consumer: WPF process, SoftGlass BAML, Generic templates, two-way binding, ICommand.\nAssembly: {typeof(SurfaceCard).Assembly.Location}\nNo project reference or Tuantuan dependency.\n");
                    Shutdown(0);
                }
                catch (Exception exception)
                {
                    File.WriteAllText(e.Args[1], exception.ToString());
                    Shutdown(1);
                }
            };
        }
        window.Show();
    }

    private sealed class SampleCommand : ICommand
    {
        public int Count { get; private set; }
        public bool CanExecute(object? parameter) => true;
        public void Execute(object? parameter) => Count++;
        public event EventHandler? CanExecuteChanged { add { } remove { } }
    }
}
