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
    private readonly TextBlock _heading;
    private readonly TextBlock _body;
    private readonly WrapPanel _actions;
    private readonly Button[] _actionButtons;
    private int _nextAction;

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
        var layout = new NotificationLayout();
        _heading = layout.Heading; _body = layout.Message; _actions = layout.Actions;
        _actionButtons = [layout.FirstAction, layout.SecondAction, layout.ThirdAction];
        foreach (Button button in _actionButtons) button.Click += (_, _) => (button.Tag as Action)?.Invoke();
        layout.CloseButton.Click += (_, _) => Close();
        layout.Header.MouseLeftButtonDown += (_, e) =>
        {
            DependencyObject? source = e.OriginalSource as DependencyObject;
            while (source is not null && source != layout.Header && source is not ButtonBase)
                source = VisualTreeHelper.GetParent(source);
            if (source is not ButtonBase && e.LeftButton == MouseButtonState.Pressed) DragMove();
        };
        Content = layout;
        CardResizeBehavior.Attach(this, () => layout.MessageScroll.MaxHeight = double.PositiveInfinity);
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
        ResetActions();
        AddButton("稍后 10 分钟", () => snooze(first.Id));
        AddButton("确认提醒", () => acknowledge(first.Id), "PrimaryButton");
        AddButton("查看", openReminders, "QuietButton");
    }

    public void ShowWelcome(string status, Action replay, Action settings)
    {
        Title = "团团 · 你好";
        _heading.Text = "团团来陪你了";
        _body.Text = status;
        ResetActions();
        AddButton("再听一次", replay);
        AddButton("声音设置", settings, "QuietButton");
    }

    private void ResetActions()
    {
        _nextAction = 0;
        foreach (Button button in _actionButtons) { button.Tag = null; button.Visibility = Visibility.Collapsed; }
    }

    private void AddButton(string text, Action action, string? styleKey = null)
    {
        Button button = _actionButtons[_nextAction++];
        button.Content = text; button.Tag = action; button.Visibility = Visibility.Visible;
        if (styleKey is not null) button.SetResourceReference(StyleProperty, styleKey);
        else button.ClearValue(StyleProperty);
    }
}
