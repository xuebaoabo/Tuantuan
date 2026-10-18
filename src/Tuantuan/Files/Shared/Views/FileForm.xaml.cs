using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using Tuantuan.Files.Views;

namespace Tuantuan.Files;

/// <summary>带内联校验的文件管理表单，布局由同名 XAML 提供，只有校验通过才返回确认。</summary>
public sealed partial class FileForm : Window
{
    /// <summary>供设计器加载实际窗口壳；仅显示内存字段，不访问文件服务。</summary>
    public FileForm()
    {
        InitializeComponent();
        if (DesignerProperties.GetIsInDesignMode(this))
        {
            Heading.Text = "文件管理表单";
            AddText("字段标签", "在设计器中调整窗口、按钮与字段区域");
            return;
        }
        FileUi.ApplyWindowChrome(this);
        ResizeMode = ResizeMode.NoResize;
        CloseButton.Click += (_, _) => DialogResult = false;
        CancelButton.Click += (_, _) => DialogResult = false;
        ConfirmButton.Click += (_, _) => ConfirmForm();
        Heading.MouseLeftButtonDown += (_, e) => { if (e.LeftButton == MouseButtonState.Pressed) DragMove(); };
    }

    internal FileForm(Window owner, string title, string confirmText = "确认") : this()
    {
        // 桌面组件的原生父级属于 Explorer，确认窗口必须保持应用自己的顶层窗口身份。
        if (owner is not DesktopFolderWindow { IsDesktopAttached: true } && new WindowInteropHelper(owner).Handle != IntPtr.Zero) Owner = owner;
        Title = title;
        Heading.Text = title;
        ConfirmButton.Content = confirmText;
    }

    internal Func<string?>? Validate { get; set; }
    internal Panel Fields => _fields;

    internal TextBox AddText(string label, string value = "", bool multiline = false)
    {
        var field = new FileFormTextField();
        field.LabelText.Text = label; field.LabelText.ToolTip = label;
        TextBox control = field.Input;
        control.Text = value;
        control.AcceptsReturn = multiline;
        control.TextWrapping = multiline ? TextWrapping.Wrap : TextWrapping.NoWrap;
        control.VerticalScrollBarVisibility = multiline ? ScrollBarVisibility.Auto : ScrollBarVisibility.Hidden;
        if (multiline) control.Height = 80;
        _fields.Children.Add(field);
        return control;
    }

    internal CheckBox AddCheck(string text, bool value = false)
    {
        var field = new FileFormCheckField();
        field.Check.Content = text; field.Check.IsChecked = value;
        _fields.Children.Add(field);
        return field.Check;
    }

    internal ComboBox AddChoice(string label, IEnumerable<string> choices, int selected = 0)
    {
        var field = new FileFormChoiceField();
        field.LabelText.Text = label; field.LabelText.ToolTip = label;
        field.Choice.ItemsSource = choices.ToArray(); field.Choice.SelectedIndex = selected;
        _fields.Children.Add(field);
        return field.Choice;
    }

    private void ConfirmForm()
    {
        try
        {
            string? error = Validate?.Invoke();
            if (error is not null) { _error.Text = error; return; }
            DialogResult = true;
        }
        catch (Exception exception) { _error.Text = exception.Message; }
    }
}
