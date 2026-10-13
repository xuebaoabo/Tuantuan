using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using TactileUI.Wpf;

namespace Tuantuan.Desktop;

/// <summary>本地命令面板的窗口承载；命令执行、窗口定位和焦点归还仍由团团负责。</summary>
internal sealed class LocalCommandWindow : Window
{
    private readonly CommandPalette _palette;
    private readonly Window _sourceWindow;
    private readonly IInputElement? _previousFocus;
    private bool _isClosing;

    internal LocalCommandWindow(Window sourceWindow, Action<string> executeCommand, bool hasAnimation)
    {
        _sourceWindow = sourceWindow;
        _previousFocus = Keyboard.FocusedElement;
        Title = "团团 · 搜索功能与操作";
        Width = 470;
        Height = 410;
        MinWidth = 340;
        MinHeight = 340;
        ShowInTaskbar = false;
        Topmost = sourceWindow.Topmost;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.CanResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        UseLayoutRounding = true;
        Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("/Tuantuan;component/Resources/Styles.xaml", UriKind.Relative)
        });
        SystemSkin.RegisterCard(this, "命令面板", "#EBF8F6");
        Motion.SetIsEnabled(this, hasAnimation);

        var shell = new Grid { Margin = new Thickness(12) };
        shell.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        shell.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var heading = new DockPanel { Margin = new Thickness(0, 0, 0, 8), Background = System.Windows.Media.Brushes.Transparent };
        var closeButton = new Button { Content = "关闭", Padding = new Thickness(10, 4, 10, 4) };
        closeButton.Click += (_, _) => Close();
        DockPanel.SetDock(closeButton, Dock.Right);
        heading.Children.Add(closeButton);
        var title = new TextBlock
        {
            Text = "搜索已有功能与操作", VerticalAlignment = VerticalAlignment.Center,
            FontSize = 14, FontWeight = FontWeights.SemiBold
        };
        heading.Children.Add(title);
        title.MouseLeftButtonDown += (_, e) => { if (e.LeftButton == MouseButtonState.Pressed) DragMove(); };
        shell.Children.Add(heading);
        _palette = new CommandPalette { ItemsSource = CreateCommandItems(executeCommand) };
        _palette.Closed += (_, _) => { if (!_isClosing) Close(); };
        Grid.SetRow(_palette, 1);
        shell.Children.Add(_palette);
        Content = shell;
        CardResizeBehavior.Attach(this, cornerRadius: 18);
        Loaded += (_, _) =>
        {
            DesktopInterop.ConstrainWindow(this);
            _palette.Open();
        };
        Closing += (_, _) => _isClosing = true;
        Closed += (_, _) =>
        {
            if (!_sourceWindow.IsVisible) return;
            _sourceWindow.Activate();
            if (_previousFocus is UIElement { IsVisible: true, IsEnabled: true } element)
                element.Focus();
        };
    }

    /// <summary>只列出宿主已有的真实入口；不会注册快捷键或创建演示记录。</summary>
    internal static IReadOnlyList<CommandItem> CreateCommandItems(Action<string> executeCommand)
    {
        CommandItem Create(string title, string description, string commandId, string keywords) =>
            new(title, description, new LocalCommand(() => executeCommand(commandId)), keywords: keywords);
        return
        [
            Create("打开备忘", "查看和编辑本机备忘", "notes", "笔记 便签 notes memo"),
            Create("新建备忘", "打开真实备忘编辑器；保留当前草稿", "new-note", "记录 便签 create note"),
            Create("打开待办", "查看分组、筛选和三态待办", "todos", "任务 清单 todo tasks"),
            Create("新建待办", "打开真实待办编辑器", "new-todo", "新任务 create task"),
            Create("打开提醒", "查看已有提醒计划", "reminders", "闹钟 reminder"),
            Create("新建提醒", "打开提醒编辑器；保存后才创建计划", "new-reminder", "定时 提醒 create reminder"),
            Create("查看未确认提醒", "筛选真实未确认事项；不自动确认", "pending-reminders", "待确认 稍后 pending"),
            Create("打开设置", "查看桌宠、提示音、皮肤和系统选项", "settings", "偏好 preferences settings"),
            Create("快捷键设置", "查看现有应用与全局快捷键配置", "hotkey-settings", "hotkey 快捷键"),
            Create("皮肤设置", "查看已有角色和系统主题", "skins", "外观 主题 theme")
        ];
    }

    private sealed class LocalCommand(Action execute) : ICommand
    {
        public event EventHandler? CanExecuteChanged { add { } remove { } }
        public bool CanExecute(object? parameter) => true;
        public void Execute(object? parameter) => execute();
    }
}
