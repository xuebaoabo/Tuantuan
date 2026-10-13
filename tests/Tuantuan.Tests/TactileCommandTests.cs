using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using TactileUI.Wpf;
using Xunit;

namespace Tuantuan.Tests;

/// <summary>命令面板的宿主执行边界、搜索与输入法回归，全部在隐藏 STA 控件上运行。</summary>
[Collection("Hidden WPF draft lifecycle")]
public sealed class TactileCommandTests(HiddenWpfHost host)
{
    [Fact]
    public void Search_ChineseAndKeywords_PreservesOriginalCommandIdentity() => host.Run(() =>
    {
        var item = new CommandItem("打开备忘", "已有本地功能", new TestCommand(), keywords: "notes");
        var palette = new CommandPalette { ItemsSource = new[] { item } };
        palette.Query = "备忘";
        Assert.Same(item, Assert.Single(palette.FilteredCommands));
        palette.Query = "NOTES";
        Assert.Same(item, Assert.Single(palette.FilteredCommands));
        palette.Query = "不存在的功能";
        Assert.Empty(palette.FilteredCommands);
    });

    [Fact]
    public void ObservableItems_Change_UpdatesResultsWithoutReopening() => host.Run(() =>
    {
        var commandList = new ObservableCollection<CommandItem>();
        var palette = new CommandPalette { ItemsSource = commandList };
        commandList.Add(new CommandItem("提醒", "打开", new TestCommand()));
        Assert.Single(palette.FilteredCommands);
        commandList.Clear();
        Assert.Empty(palette.FilteredCommands);
    });

    [Fact]
    public void ExecuteSelected_CanExecuteChanges_RechecksAndClosesBeforeCallingHost() => host.Run(() =>
    {
        var command = new TestCommand { Enabled = false };
        CommandPalette palette = CreatePalette(command);
        Assert.False(palette.ExecuteSelected());
        Assert.True(palette.IsOpen);
        Assert.Equal(0, command.Count);
        command.Enabled = true;
        command.OnExecute = () => Assert.False(palette.IsOpen);
        Assert.True(palette.ExecuteSelected());
        Assert.Equal(1, command.Count);
        Assert.False(palette.ExecuteSelected());
        Assert.Equal(1, command.Count);
    });

    [Fact]
    public void ExecuteSelected_HostThrows_DoesNotReportSuccessOrExecuteTwice() => host.Run(() =>
    {
        var command = new TestCommand { OnExecute = () => throw new InvalidOperationException("isolated expected failure") };
        CommandPalette palette = CreatePalette(command);
        Assert.Throws<InvalidOperationException>(() => palette.ExecuteSelected());
        Assert.Equal(1, command.Count);
        Assert.False(palette.IsOpen);
        Assert.False(palette.ExecuteSelected());
    });

    [Fact]
    public void ExecuteSelected_ActiveImeComposition_DoesNotExecute() => host.Run(() =>
    {
        var command = new TestCommand();
        CommandPalette palette = CreatePalette(command);
        var search = (TextBox)palette.Template.FindName("PART_Search", palette);
        var composition = new TextComposition(InputManager.Current, search, "备");
        search.RaiseEvent(new TextCompositionEventArgs(Keyboard.PrimaryDevice, composition) { RoutedEvent = TextCompositionManager.PreviewTextInputStartEvent });
        Assert.False(palette.ExecuteSelected());
        search.RaiseEvent(new TextCompositionEventArgs(Keyboard.PrimaryDevice, composition) { RoutedEvent = TextCompositionManager.PreviewTextInputEvent });
        Assert.False(palette.ExecuteSelected());
        Assert.Equal(0, command.Count);
        var frame = new System.Windows.Threading.DispatcherFrame();
        palette.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, () => frame.Continue = false);
        System.Windows.Threading.Dispatcher.PushFrame(frame);
        Assert.True(palette.ExecuteSelected());
        Assert.Equal(1, command.Count);
        palette.Close();
    });

    private static CommandPalette CreatePalette(TestCommand command)
    {
        var palette = new CommandPalette { ItemsSource = new[] { new CommandItem("执行示例", "隔离命令", command) } };
        palette.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/TactileUI.Wpf;component/Themes/SoftGlass.xaml", UriKind.Relative) });
        palette.Style = (Style)palette.Resources[typeof(CommandPalette)];
        palette.Open();
        palette.Measure(new Size(600, 500));
        palette.Arrange(new Rect(0, 0, 600, 500));
        palette.UpdateLayout();
        Assert.NotNull(palette.Template);
        return palette;
    }

    private sealed class TestCommand : ICommand
    {
        public bool Enabled { get; set; } = true;
        public int Count { get; private set; }
        public Action? OnExecute { get; set; }
        public bool CanExecute(object? parameter) => Enabled;
        public void Execute(object? parameter) { Count++; OnExecute?.Invoke(); }
        public event EventHandler? CanExecuteChanged { add { } remove { } }
    }
}
