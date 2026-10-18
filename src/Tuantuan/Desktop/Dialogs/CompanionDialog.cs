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

        var layout = new CompanionDialogLayout();
        layout.Heading.Text = title; layout.Heading.ToolTip = title;
        layout.Message.Text = message;
        layout.MessageScroll.MaxHeight = Math.Min(280, Math.Max(80, SystemParameters.WorkArea.Height - 162));
        layout.IconSurface.SetResourceReference(Border.BackgroundProperty, isError ? "DialogErrorBackgroundBrush" : "DialogInfoBackgroundBrush");
        layout.MessageIcon.SetResourceReference(Path.StrokeProperty, isError ? "DialogErrorIconBrush" : "DialogInfoIconBrush");
        if (isError) layout.MessageIcon.Data = Geometry.Parse("M8,2 L15,14 L1,14 Z M8,6 L8,10 M8,12 L8,12.4");
        layout.CloseButton.Click += (_, _) => Close();
        layout.CancelButton.Content = cancelLabel;
        layout.CancelButton.IsDefault = layout.CancelButton.IsCancel = cancelLabel is not null;
        layout.CancelButton.Visibility = cancelLabel is null ? Visibility.Collapsed : Visibility.Visible;
        layout.CancelButton.Click += (_, _) => Close();
        layout.ConfirmButton.Content = confirmLabel;
        layout.ConfirmButton.IsDefault = layout.ConfirmButton.IsCancel = cancelLabel is null;
        layout.ConfirmButton.Click += (_, _) => { HasConfirmed = true; Close(); };
        layout.Header.MouseLeftButtonDown += (_, e) =>
        {
            DependencyObject? source = e.OriginalSource as DependencyObject;
            while (source is not null && source != layout.Header && source is not ButtonBase)
                source = VisualTreeHelper.GetParent(source);
            if (source is not ButtonBase && e.LeftButton == MouseButtonState.Pressed) DragMove();
        };
        Loaded += (_, _) => { if (cancelLabel is null) layout.ConfirmButton.Focus(); else layout.CancelButton.Focus(); };
        Content = layout;
        CardResizeBehavior.Attach(this, () => layout.MessageScroll.MaxHeight = double.PositiveInfinity);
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
