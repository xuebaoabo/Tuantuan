using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Tuantuan.Desktop;

/// <summary>设置页共用的表单布局与反馈；页签切换保留编辑器，窗口关闭才释放资源。</summary>
internal abstract class SettingsEditor : UserControl, IDisposable
{
    private readonly Action<string, bool> _reportStatus;
    private readonly Action<string> _showSuccess;
    private bool _isDisposed;

    protected SettingsEditor(Action<string, bool> reportStatus, Action<string> showSuccess)
    {
        _reportStatus = reportStatus;
        _showSuccess = showSuccess;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;
        Content = Body;
    }

    protected Grid Body { get; } = new();

    internal static void ApplyTheme(Window window)
    {
        window.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("/Tuantuan;component/Resources/SettingsStyles.xaml", UriKind.Relative)
        });
        SystemSkin.RegisterSettings(window);
        window.SetResourceReference(ForegroundProperty, "InkBrush");
    }

    protected void SetStatus(string message, bool isError = false)
    {
        if (!_isDisposed) _reportStatus(message, isError);
    }

    protected void ShowSuccess(string message)
    {
        if (!_isDisposed) _showSuccess(message);
    }

    protected void RunAction(Action action, string failureMessage)
    {
        try { action(); }
        catch (Exception exception) { SetStatus($"{failureMessage}。{exception.Message}", true); }
    }

    internal static SolidColorBrush BrushFromHex(string value) => new((Color)ColorConverter.ConvertFromString(value));

    internal static Button CreateButton(string caption, Action action, bool primary = false)
    {
        var button = new Button { Content = caption, Margin = new Thickness(0, 0, 8, 0) };
        button.SetResourceReference(StyleProperty, primary ? "SettingsPrimaryButton" : "SettingsSecondaryButton");
        button.Click += (_, _) => action();
        return button;
    }

    internal static TextBlock CreateLabel(string text)
    {
        var label = new TextBlock
        {
            Text = text, FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 11, 0, 6)
        };
        label.SetResourceReference(TextBlock.ForegroundProperty, "LabelBrush");
        return label;
    }

    internal static TextBox CreateTextBox(string label, bool multiline = false)
    {
        var textBox = new TextBox
        {
            ToolTip = label, AcceptsReturn = multiline,
            TextWrapping = multiline ? TextWrapping.Wrap : TextWrapping.NoWrap,
            VerticalContentAlignment = multiline ? VerticalAlignment.Top : VerticalAlignment.Center,
            VerticalScrollBarVisibility = multiline ? ScrollBarVisibility.Auto : ScrollBarVisibility.Hidden
        };
        System.Windows.Automation.AutomationProperties.SetName(textBox, label);
        InputMethod.SetIsInputMethodEnabled(textBox, true);
        return textBox;
    }

    internal static void AddPageHeader(Panel page, string title, string? badge = null)
    {
        var row = new DockPanel { Margin = new Thickness(0, 2, 0, 18) };
        if (!string.IsNullOrEmpty(badge))
        {
            var badgeText = new TextBlock { Text = badge, FontSize = 10 };
            badgeText.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
            var tag = new Border
            {
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(8, 4, 8, 4), VerticalAlignment = VerticalAlignment.Center,
                Child = badgeText
            };
            tag.SetResourceReference(Border.BackgroundProperty, "AccentSoftBrush");
            DockPanel.SetDock(tag, Dock.Right);
            row.Children.Add(tag);
        }
        row.Children.Add(new TextBlock { Text = title, FontSize = 18, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        page.Children.Add(row);
    }

    internal static StackPanel CreateSection(Panel page, string? title = null)
    {
        var content = new StackPanel();
        if (!string.IsNullOrEmpty(title))
            content.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, FontSize = 12, Margin = new Thickness(0, 0, 0, 8) });
        var sectionBorder = new Border
        {
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10), Padding = new Thickness(16, 10, 16, 14),
            Margin = new Thickness(0, 0, 0, 12), Child = content
        };
        sectionBorder.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
        page.Children.Add(sectionBorder);
        return content;
    }

    internal static StackPanel CreateAdvanced(Panel page)
    {
        var content = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };
        var expander = new Expander { Header = "高级设置", Content = content, IsExpanded = false, Margin = new Thickness(0, 6, 0, 0) };
        expander.SetResourceReference(StyleProperty, "SettingsExpander");
        page.Children.Add(expander);
        return content;
    }

    public void Dispose()
    {
        if (_isDisposed) return;
        _isDisposed = true;
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    protected virtual void Dispose(bool disposing) { }
}
