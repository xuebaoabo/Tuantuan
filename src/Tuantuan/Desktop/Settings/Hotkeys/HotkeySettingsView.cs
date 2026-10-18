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
        var layout = new HotkeySettingsLayout();
        Body.Children.Add(layout);
        layout.SaveButton.Click += (_, _) => RunAction(SaveSettings, "快捷键未保存");
        layout.CancelButton.Click += (_, _) => { LoadSettings(_readSettings().Hotkeys); SetStatus(""); };
        layout.RestoreButton.Click += (_, _) => { LoadSettings(new HotkeySettings()); SetStatus("已填入默认快捷键，保存后生效。"); };
        ConnectShortcut("Notes", layout.NotesEditor, layout.NotesClear);
        ConnectShortcut("Todos", layout.TodosEditor, layout.TodosClear);
        ConnectShortcut("Reminders", layout.RemindersEditor, layout.RemindersClear);
        ConnectShortcut("AiUsage", layout.AiUsageEditor, layout.AiUsageClear);
        ConnectShortcut("FileSearch", layout.FileSearchEditor, layout.FileSearchClear);
        ConnectShortcut("DesktopFolders", layout.DesktopFoldersEditor, layout.DesktopFoldersClear);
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

    private void ConnectShortcut(string name, TextBox editor, Button clear)
    {
        _editorDictionary.Add(name, editor);
        clear.Click += (_, _) => { editor.Clear(); SetStatus("已停用此快捷键，保存后生效。"); };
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
        _editorDictionary["FileSearch"].Text = settings.FileSearch;
        _editorDictionary["DesktopFolders"].Text = settings.DesktopFolders;
    }

    private void SaveSettings()
    {
        var draft = new HotkeySettings
        {
            Notes = _editorDictionary["Notes"].Text,
            Todos = _editorDictionary["Todos"].Text,
            Reminders = _editorDictionary["Reminders"].Text,
            AiUsage = _editorDictionary["AiUsage"].Text,
            FileSearch = _editorDictionary["FileSearch"].Text,
            DesktopFolders = _editorDictionary["DesktopFolders"].Text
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
