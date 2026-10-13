using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using Tuantuan.Features;

namespace Tuantuan.Desktop;

/// <summary>编辑全局快捷键草稿；明确保存时校验并合并最新设置，录入期间暂停已有快捷键。</summary>
internal sealed class HotkeySettingsView : SettingsEditor
{
    internal const string CaptureTag = "HotkeyCapture";

    private readonly Func<AppSettings> _readSettings;
    private readonly Action<AppSettings> _saveSettings;
    private readonly Action<bool>? _captureActive;
    private readonly Dictionary<string, TextBox> _editorDictionary = new(StringComparer.Ordinal);
    private bool _isCapturing;
    private bool _isClosed;
    private string _originalCaptureText = "";

    internal HotkeySettingsView(Func<AppSettings> readSettings, Action<AppSettings> saveSettings,
        Action<string, bool> reportStatus, Action<string> showSuccess, Action<bool>? captureActive = null)
        : base(reportStatus, showSuccess)
    {
        _readSettings = readSettings;
        _saveSettings = saveSettings;
        _captureActive = captureActive;
        var layout = new DockPanel();
        var actions = new WrapPanel { Margin = new Thickness(0, 16, 0, 0) };
        actions.Children.Add(CreateButton("保存设置", () => RunAction(SaveSettings, "快捷键未保存"), true));
        actions.Children.Add(CreateButton("取消更改", () => { LoadSettings(_readSettings().Hotkeys); SetStatus(""); }));
        var restore = CreateButton("恢复默认", () =>
        {
            LoadSettings(new HotkeySettings());
            SetStatus("已填入默认快捷键，保存后生效。");
        });
        restore.Margin = new Thickness(0);
        actions.Children.Add(restore);
        DockPanel.SetDock(actions, Dock.Bottom);
        layout.Children.Add(actions);
        var form = new StackPanel { HorizontalAlignment = HorizontalAlignment.Left };
        var scroll = new ScrollViewer
        {
            Content = form, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        form.SetBinding(WidthProperty, new Binding(nameof(ScrollViewer.ViewportWidth)) { Source = scroll });
        layout.Children.Add(scroll);
        Body.Children.Add(layout);
        AddPageHeader(form, "全局快捷键");
        var help = new TextBlock
        {
            Text = "点击输入框后按组合键。清除即停用，保存后生效。",
            TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(0, 0, 0, 12)
        };
        help.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
        form.Children.Add(help);
        StackPanel shortcuts = CreateSection(form);
        AddShortcut(shortcuts, "Notes", "备忘简洁视图");
        AddShortcut(shortcuts, "Todos", "待办简洁视图");
        AddShortcut(shortcuts, "Reminders", "提醒简洁视图");
        AddShortcut(shortcuts, "AiUsage", "显示／隐藏 AI 用量");
        LoadSettings(readSettings().Hotkeys);
        Unloaded += (_, _) => SetCaptureActive(false);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_isClosed)
        {
            SetCaptureActive(false);
            _isClosed = true;
        }
        base.Dispose(disposing);
    }

    private void AddShortcut(Panel section, string name, string caption)
    {
        section.Children.Add(CreateLabel(caption));
        var row = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 0, 0, 7) };
        TextBox editor = CreateTextBox(caption + "快捷键");
        editor.Tag = CaptureTag;
        editor.IsReadOnly = true;
        editor.IsReadOnlyCaretVisible = false;
        editor.ToolTip = "点击后按含 Ctrl、Alt 或 Win 的组合键；Tab 切换输入框，Esc 撤销本次录入。";
        InputMethod.SetIsInputMethodEnabled(editor, false);
        _editorDictionary.Add(name, editor);
        var clear = CreateButton("清除", () => { editor.Clear(); SetStatus("已停用此快捷键，保存后生效。"); });
        clear.Margin = new Thickness(8, 0, 0, 0);
        System.Windows.Automation.AutomationProperties.SetName(clear, "清除" + caption + "快捷键");
        DockPanel.SetDock(clear, Dock.Right);
        row.Children.Add(clear);
        row.Children.Add(editor);
        section.Children.Add(row);
        editor.GotKeyboardFocus += (_, _) =>
        {
            _originalCaptureText = editor.Text;
            SetCaptureActive(true);
        };
        editor.LostKeyboardFocus += (_, args) =>
        {
            if (args.NewFocus is TextBox next && _editorDictionary.ContainsValue(next)) return;
            SetCaptureActive(false);
        };
        editor.PreviewKeyDown += (_, args) => CaptureShortcut(editor, args);
    }

    private void CaptureShortcut(TextBox editor, KeyEventArgs args)
    {
        if (_isClosed) return;
        Key key = args.Key == Key.System ? args.SystemKey : args.Key;
        ModifierKeys modifiers = args.KeyboardDevice.Modifiers;
        if (key == Key.Tab && (modifiers & ~ModifierKeys.Shift) == ModifierKeys.None) return;
        args.Handled = true;
        if (key == Key.Escape && modifiers == ModifierKeys.None)
        {
            editor.Text = _originalCaptureText;
            editor.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
            return;
        }
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt
            or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin) return;
        if (HotkeySettings.TryCapture(args, out string shortcut))
        {
            editor.Text = shortcut;
            SetStatus("快捷键已录入，保存后生效。");
        }
        else SetStatus("请使用含 Ctrl、Alt 或 Win 的有效组合键。", true);
    }

    private void LoadSettings(HotkeySettings settings)
    {
        _editorDictionary["Notes"].Text = settings.Notes;
        _editorDictionary["Todos"].Text = settings.Todos;
        _editorDictionary["Reminders"].Text = settings.Reminders;
        _editorDictionary["AiUsage"].Text = settings.AiUsage;
    }

    private void SaveSettings()
    {
        var draft = new HotkeySettings
        {
            Notes = _editorDictionary["Notes"].Text,
            Todos = _editorDictionary["Todos"].Text,
            Reminders = _editorDictionary["Reminders"].Text,
            AiUsage = _editorDictionary["AiUsage"].Text
        };
        HotkeySettings normalized = draft.Normalize();
        _saveSettings(_readSettings() with { Hotkeys = normalized });
        LoadSettings(normalized);
        SetStatus("");
        ShowSuccess("快捷键已保存");
    }

    private void SetCaptureActive(bool isActive)
    {
        if (_isClosed || _isCapturing == isActive) return;
        _isCapturing = isActive;
        _captureActive?.Invoke(isActive);
    }
}
