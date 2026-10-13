using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Tuantuan.Data;
using Path = System.Windows.Shapes.Path;

namespace Tuantuan.Desktop;

/// <summary>不抢焦点的合并到期提示；关闭仅隐藏，确认必须经过明确按钮。</summary>
internal sealed class NotificationWindow : Window
{
    private readonly TextBlock _heading = new()
    {
        FontSize = 13, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center,
        TextTrimming = TextTrimming.CharacterEllipsis
    };
    private readonly TextBlock _body = new() { TextWrapping = TextWrapping.Wrap, FontSize = 13, LineHeight = 21 };
    private readonly WrapPanel _actions = new();

    public NotificationWindow()
    {
        Title = "团团 · 提醒到期";
        Width = 340;
        MinWidth = 320;
        MinHeight = 180;
        SizeToContent = SizeToContent.Height;
        AllowsTransparency = true;
        WindowStyle = WindowStyle.None;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowActivated = false;
        ShowInTaskbar = false;
        FontFamily = new FontFamily("Microsoft YaHei UI");
        FontSize = 12;
        UseLayoutRounding = true;
        SnapsToDevicePixels = true;
        if (Application.Current?.TryFindResource("CompanionControl") is null)
            Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/Tuantuan;component/Resources/Styles.xaml", UriKind.Relative) });
        SystemSkin.RegisterNotification(this);
        var layout = new Grid();
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var header = new DockPanel { Background = Brushes.Transparent };
        var close = new Button
        {
            Width = 25, Height = 25, MinHeight = 0, Padding = new Thickness(6), ToolTip = "收起（不会确认提醒）",
            Content = new Path { Data = Geometry.Parse("M2,2 L12,12 M12,2 L2,12"), StrokeThickness = 1.35, Stretch = Stretch.Uniform }
        };
        ((Path)close.Content).SetResourceReference(Path.StrokeProperty, "WindowIconBrush");
        close.SetResourceReference(StyleProperty, "IconButton");
        System.Windows.Automation.AutomationProperties.SetName(close, "收起提示，不确认提醒");
        close.Click += (_, _) => Close();
        DockPanel.SetDock(close, Dock.Right);
        header.Children.Add(close);
        var iconBorder = new Border
        {
            Width = 25, Height = 25, CornerRadius = new CornerRadius(8), Margin = new Thickness(0, 0, 8, 0),
            Padding = new Thickness(5),
            Child = new Path
            {
                Data = Geometry.Parse("M5,4 C5,0 13,0 13,4 L14,12 L16,14 L2,14 L4,12 Z M7,16 C7,19 11,19 11,16"),
                StrokeThickness = 1.3, Stretch = Stretch.Uniform,
                StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round
            }
        };
        iconBorder.SetResourceReference(Border.BackgroundProperty, "NotificationIconSurfaceBrush");
        ((Path)iconBorder.Child).SetResourceReference(Path.StrokeProperty, "AccentBrush");
        header.Children.Add(iconBorder);
        header.Children.Add(_heading);
        header.MouseLeftButtonDown += (_, e) =>
        {
            DependencyObject? source = e.OriginalSource as DependencyObject;
            while (source is not null && source != header && source is not ButtonBase)
                source = VisualTreeHelper.GetParent(source);
            if (source is not ButtonBase && e.LeftButton == MouseButtonState.Pressed) DragMove();
        };
        layout.Children.Add(header);
        var messageScroll = new ScrollViewer
        {
            Content = _body, MaxHeight = 120, Margin = new Thickness(0, 12, 0, 14),
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        Grid.SetRow(messageScroll, 1);
        layout.Children.Add(messageScroll);
        Grid.SetRow(_actions, 2);
        layout.Children.Add(_actions);
        var surface = new Border
        {
            CornerRadius = new CornerRadius(16), Padding = new Thickness(17, 13, 17, 15),
            BorderThickness = new Thickness(1), Child = layout
        };
        surface.SetResourceReference(Border.BackgroundProperty, "NotificationSurfaceBrush");
        surface.SetResourceReference(Border.BorderBrushProperty, "NotificationLineBrush");
        Content = surface;
        CardResizeBehavior.Attach(this, () => messageScroll.MaxHeight = double.PositiveInfinity);
        SourceInitialized += (_, _) => DesktopInterop.PreventActivation(this);
        Loaded += (_, _) => DesktopInterop.PlaceInCorner(this);
    }

    public void ShowOccurrences(IReadOnlyList<ReminderOccurrence> occurrences, Action<string> acknowledge, Action<string> snooze, Action openReminders)
    {
        if (occurrences.Count == 0) { Close(); return; }
        ReminderOccurrence first = occurrences[0];
        _heading.Text = $"有 {occurrences.Count} 条提醒待确认";
        _body.Text = first.Title + (first.MissedCount > 1 ? $"\n已合并错过的 {first.MissedCount} 次。" : "")
            + (occurrences.Count > 1 ? "\n其他事项可在提醒卡中查看。" : "");
        _actions.Children.Clear();
        AddButton("稍后 10 分钟", () => snooze(first.Id));
        AddButton("确认提醒", () => acknowledge(first.Id), "PrimaryButton");
        AddButton("查看", openReminders, "QuietButton");
    }

    public void ShowWelcome(string status, Action replay, Action settings)
    {
        Title = "团团 · 你好";
        _heading.Text = "团团来陪你了";
        _body.Text = status;
        _actions.Children.Clear();
        AddButton("再听一次", replay);
        AddButton("声音设置", settings, "QuietButton");
    }

    private void AddButton(string text, Action action, string? styleKey = null)
    {
        var button = new Button { Content = text, Padding = new Thickness(10, 6, 10, 6), Margin = new Thickness(0, 0, 6, 0), FontSize = 11 };
        if (styleKey is not null) button.SetResourceReference(StyleProperty, styleKey);
        button.Click += (_, _) => action();
        _actions.Children.Add(button);
    }
}
