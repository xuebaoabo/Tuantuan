using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Path = System.Windows.Shapes.Path;

namespace Tuantuan.Desktop;

/// <summary>团团的轻量确认与消息卡；关闭和默认键盘操作不会确认危险操作。</summary>
internal sealed class CompanionDialog : Window
{
    private static bool _isShowingConfirmation;

    internal CompanionDialog(Window? owner, string title, string message, string confirmLabel, string? cancelLabel, bool isError = false)
    {
        Title = "团团 · " + title;
        Width = 380;
        MinWidth = 320;
        MinHeight = 180;
        SizeToContent = SizeToContent.Height;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        FontFamily = new FontFamily("Microsoft YaHei UI");
        FontSize = 12;
        UseLayoutRounding = true;
        SnapsToDevicePixels = true;
        if (Application.Current?.TryFindResource("CompanionControl") is null)
            Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/Tuantuan;component/Resources/Styles.xaml", UriKind.Relative) });
        SystemSkin.RegisterDialog(this);

        // 不对关闭、尚未显示或被隐藏的窗口设置 Owner，也不通过 EnsureHandle 复活它。
        if (owner is { IsLoaded: true, IsVisible: true } && PresentationSource.FromVisual(owner) is not null)
        {
            Owner = owner;
            Topmost = owner.Topmost;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }

        var layout = new Grid { Margin = new Thickness(20, 14, 20, 18) };
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 12), LastChildFill = true, Background = Brushes.Transparent };
        var closeButton = new Button
        {
            Width = 26, Height = 26, MinHeight = 0, Padding = new Thickness(6), ToolTip = "关闭",
            Background = Brushes.Transparent, BorderThickness = new Thickness(0),
            Content = new Path { Data = Geometry.Parse("M2,2 L12,12 M12,2 L2,12"), StrokeThickness = 1.35, Stretch = Stretch.Uniform }
        };
        ((Path)closeButton.Content).SetResourceReference(Path.StrokeProperty, "WindowIconBrush");
        closeButton.SetResourceReference(StyleProperty, "IconButton");
        System.Windows.Automation.AutomationProperties.SetName(closeButton, "关闭对话框");
        closeButton.Click += (_, _) => Close();
        DockPanel.SetDock(closeButton, Dock.Right);
        header.Children.Add(closeButton);
        var heading = new DockPanel { LastChildFill = true, VerticalAlignment = VerticalAlignment.Center };
        var iconSurface = new Border
        {
            Width = 24, Height = 24, CornerRadius = new CornerRadius(8), Margin = new Thickness(0, 0, 9, 0),
            Padding = new Thickness(6),
            Child = new Path
            {
                Data = Geometry.Parse(isError ? "M8,2 L15,14 L1,14 Z M8,6 L8,10 M8,12 L8,12.4" : "M2,2 L14,2 L14,12 L8,12 L4,16 L4,12 L2,12 Z M5,6 L11,6 M5,9 L9,9"),
                StrokeThickness = 1.3, Stretch = Stretch.Uniform,
                StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round
            }
        };
        iconSurface.SetResourceReference(Border.BackgroundProperty, isError ? "DialogErrorBackgroundBrush" : "DialogInfoBackgroundBrush");
        ((Path)iconSurface.Child).SetResourceReference(Path.StrokeProperty, isError ? "DialogErrorIconBrush" : "DialogInfoIconBrush");
        DockPanel.SetDock(iconSurface, Dock.Left);
        heading.Children.Add(iconSurface);
        heading.Children.Add(new TextBlock
        {
            Text = title, FontSize = 14, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = title
        });
        header.Children.Add(heading);
        header.MouseLeftButtonDown += (_, e) =>
        {
            DependencyObject? source = e.OriginalSource as DependencyObject;
            while (source is not null && source != header && source is not ButtonBase)
                source = VisualTreeHelper.GetParent(source);
            if (source is not ButtonBase && e.LeftButton == MouseButtonState.Pressed) DragMove();
        };
        layout.Children.Add(header);

        var messageText = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, LineHeight = 21, Margin = new Thickness(1, 0, 7, 0) };
        messageText.SetResourceReference(TextBlock.ForegroundProperty, "DialogForegroundBrush");
        var messageScroll = new ScrollViewer
        {
            MaxHeight = Math.Min(280, Math.Max(80, SystemParameters.WorkArea.Height - 162)), VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Margin = new Thickness(0, 0, 0, 18),
            Content = messageText
        };
        Grid.SetRow(messageScroll, 1);
        layout.Children.Add(messageScroll);
        var actionBar = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
        if (cancelLabel is not null)
        {
            var cancelButton = new Button { Content = cancelLabel, IsCancel = true, IsDefault = true, MinWidth = 88, Margin = new Thickness(0, 0, 8, 0) };
            cancelButton.Click += (_, _) => Close();
            actionBar.Children.Add(cancelButton);
            Loaded += (_, _) => cancelButton.Focus();
        }
        var confirmButton = new Button { Content = confirmLabel, MinWidth = 88, IsDefault = cancelLabel is null, IsCancel = cancelLabel is null };
        confirmButton.SetResourceReference(StyleProperty, "PrimaryButton");
        confirmButton.Click += (_, _) => { HasConfirmed = true; Close(); };
        actionBar.Children.Add(confirmButton);
        if (cancelLabel is null) Loaded += (_, _) => confirmButton.Focus();
        Grid.SetRow(actionBar, 2);
        layout.Children.Add(actionBar);
        var surface = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(16), Child = layout };
        surface.SetResourceReference(Border.BackgroundProperty, "DialogSurfaceBrush");
        surface.SetResourceReference(Border.BorderBrushProperty, "DialogLineBrush");
        Content = surface;
        CardResizeBehavior.Attach(this, () => messageScroll.MaxHeight = double.PositiveInfinity);
        Loaded += (_, _) => DesktopInterop.ConstrainWindow(this);
    }

    internal bool HasConfirmed { get; private set; }

    /// <summary>显示确认卡；只有明确点击确认按钮才返回 true，关闭、Esc 和默认 Enter 均取消。</summary>
    internal static bool Confirm(Window? owner, string title, string message, string confirmLabel = "确认", string cancelLabel = "取消")
    {
        // ShowDialog 会运行嵌套消息循环。来自托盘或自动化的重复命令不得再叠一张确认卡。
        if (_isShowingConfirmation) return false;
        _isShowingConfirmation = true;
        try
        {
            var dialog = new CompanionDialog(owner, title, message, confirmLabel, cancelLabel);
            dialog.ShowDialog();
            return dialog.HasConfirmed;
        }
        finally { _isShowingConfirmation = false; }
    }

    internal static void ShowInfo(Window? owner, string title, string message) => new CompanionDialog(owner, title, message, "知道了", null).ShowDialog();

    internal static void ShowError(Window? owner, string title, string message) => new CompanionDialog(owner, title, message, "知道了", null, true).ShowDialog();

}
