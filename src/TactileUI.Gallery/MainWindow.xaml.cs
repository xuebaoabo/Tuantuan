using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using TactileUI.Wpf;

namespace TactileUI.Gallery;

/// <summary>十一种可操作组件的独立入口，所有示例操作仅改变内存状态。</summary>
public partial class MainWindow : Window
{
    private readonly GalleryState _state = new();
    private int _pressCount;
    /// <summary>用于展示不同宽度的过滤项。</summary>
    public string[] FilterOptions { get; } = ["全部", "进行中", "已经完成"];
    /// <summary>纯演示 Dock 标签。</summary>
    public DockEntry[] DockOptions { get; } = [new("✎", "备忘"), new("✓", "待办"), new("◷", "提醒"), new("⚙", "设置")];

    /// <summary>初始化独立 Gallery，无团团业务引用。</summary>
    public MainWindow()
    {
        InitializeComponent();
        DataContext = _state;
        Palette.ItemsSource = new[]
        {
            new CommandItem("打开触感与数值", "显示按键、旋钮、数字和卡片演示", new DemoCommand(() => Pages.SelectedIndex = 0), keywords: "按键 旋钮 机械 数字"),
            new CommandItem("打开液态与展开", "显示共享高亮、跟随光和融合筛选", new DemoCommand(() => Pages.SelectedIndex = 1), keywords: "水滴 融合"),
            new CommandItem("打开命令与 Dock", "显示命令说明和玻璃停靠栏", new DemoCommand(() => Pages.SelectedIndex = 2)),
            new CommandItem("增加演示计数", "只给 Gallery 的内存数字增加 137", new DemoCommand(() => { _state.Count += 137; _state.Status = $"命令已执行，演示计数：{_state.Count:N0}"; }, () => _state.IsCommandEnabled)),
            new CommandItem("切换动效", "打开或关闭本窗口组件动画", new DemoCommand(() => _state.IsMotionEnabled = !_state.IsMotionEnabled)),
            new CommandItem("查看材质与降级", "查看应用内背景模糊和系统材质降级说明", new DemoCommand(() => Pages.SelectedIndex = 3))
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.K && Keyboard.Modifiers == ModifierKeys.Control && !e.IsRepeat)
            {
                Palette.Open();
                e.Handled = true;
            }
        };
    }

    private void OpenPalette(object sender, RoutedEventArgs e) => Palette.Open();
    private void PressDemo(object sender, RoutedEventArgs e) { PressCount.Text = $"点击次数：{++_pressCount}"; _state.Status = "实体按钮完成一次真实 Click；按压动画不追加操作"; }
    private void ChangeCount(object sender, RoutedEventArgs e) => _state.Count += double.Parse((string)((Button)sender).Tag, System.Globalization.CultureInfo.InvariantCulture);
    private void TestCarry(object sender, RoutedEventArgs e) => _state.Count = _state.Count == 999 ? 1000 : 999;
    private void GoToCommands(object sender, RoutedEventArgs e) => Pages.SelectedIndex = 2;
    private void ToggleFusion(object sender, RoutedEventArgs e) => FusionDemo.IsExpanded = !FusionDemo.IsExpanded;
    private void InspectFusionProgress(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (FusionDemo is null) return;
        FusionDemo.BeginAnimation(FusionFilter.ExpansionProgressProperty, null);
        FusionDemo.SetCurrentValue(FusionFilter.ExpansionProgressProperty, e.NewValue);
    }
    private void OnLiquidSelection(object sender, SelectionChangedEventArgs e)
    {
        if (IsInitialized) _state.Status = $"共享指示器真实选择：{LiquidDemo.SelectedItem}";
    }
    private void OnFusionSelection(object sender, SelectionChangedEventArgs e)
    {
        if (FusionStatus is not null) FusionStatus.Text = $"已筛选：{FusionDemo.SelectedItem}";
    }
    private void OnDockSelection(object sender, SelectionChangedEventArgs e)
    {
        if (DockStatus is not null && DockDemo.SelectedItem is DockEntry selected) DockStatus.Text = $"当前演示模块：{selected.Title} · 此项已选中";
    }
}
