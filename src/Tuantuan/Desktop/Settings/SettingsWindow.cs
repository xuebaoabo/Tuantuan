using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using Tuantuan.AI;
using Tuantuan.Data;
using Tuantuan.Features;
using Tuantuan.Pet;

namespace Tuantuan.Desktop;

/// <summary>统一设置窗口；各编辑页保留自己的草稿与滚动位置。</summary>
internal sealed class SettingsWindow : CardWindow
{
    private readonly DataStore _store;
    private readonly Func<AppSettings> _readSettings;
    private readonly Action<AppSettings> _saveSettings;
    private readonly Func<string, Task<string>> _playSound;
    private readonly Action<string> _playAnimation;
    private readonly Action<string> _restoreBackup;
    private readonly TabControl _tabs;
    private readonly AiSettingsView _aiView;
    private readonly SpeechSettingsView _speechView;
    private readonly SkinSettingsView _skinView;
    private readonly HotkeySettingsView _hotkeyView;
    private readonly AppUpdateView _updateView;
    private readonly Dictionary<int, (string Message, bool IsError)> _editorStatusDictionary = new();

    public SettingsWindow(DataStore store, Func<AppSettings> readSettings, Action<AppSettings> saveSettings,
        Func<string, Task<string>> playSound, Action<string> playAnimation, IReadOnlyList<string> states, Action<string> restoreBackup,
        IReadOnlyList<string> symbols, Action<string> previewSymbol, AiClient aiClient, SpeechService? speech = null,
        Func<IReadOnlyList<WindowsSpeechVoice>>? getWindowsVoices = null, PetAppearanceCatalog? appearanceCatalog = null, Action<bool>? captureActive = null,
        Action<AppSettings>? saveHotkeys = null, Action<string>? installUpdate = null)
        : base("设置", "", "#F5F4EF", 600, 640)
    {
        _store = store;
        _readSettings = readSettings;
        _saveSettings = saveSettings;
        _playSound = playSound;
        _playAnimation = playAnimation;
        _restoreBackup = restoreBackup;
        MinWidth = 360;
        MinHeight = 320;
        SettingsEditor.ApplyTheme(this);
        var layout = new SettingsWindowLayout();
        _tabs = layout.Tabs;
        Body.Children.Add(layout);
        _aiView = new AiSettingsView(store, aiClient, (message, isError) => SetEditorStatus(2, message, isError), message => ShowEditorSuccess(2, message));
        _speechView = new SpeechSettingsView(store, (message, isError) => SetEditorStatus(3, message, isError), message => ShowEditorSuccess(3, message), speech, getWindowsVoices);
        ((TabItem)_tabs.Items[2]).Content = _aiView;
        ((TabItem)_tabs.Items[3]).Content = _speechView;
        _tabs.SelectedIndex = 0;
        _tabs.SelectionChanged += (_, args) =>
        {
            if (!ReferenceEquals(args.Source, _tabs)) return;
            (string message, bool isError) = _editorStatusDictionary.GetValueOrDefault(_tabs.SelectedIndex);
            SetStatus(message ?? "", isError);
        };
        AppSettings settings = readSettings();
        Slider size = layout.PetSize; TextBlock sizeLabel = layout.SizeLabel;
        size.Value = settings.PetSize; sizeLabel.Text = $"团团的大小 · {settings.PetSize:0}";
        size.ValueChanged += (_, _) => { sizeLabel.Text = $"团团的大小 · {size.Value:0}"; UpdateSettings(current => current with { PetSize = size.Value }); };
        ConnectCheck(layout.Topmost, settings.IsTopmost, value => UpdateSettings(current => current with { IsTopmost = value }));
        ConnectCheck(layout.Animation, settings.HasAnimation, value => UpdateSettings(current => current with { HasAnimation = value }));
        var stateLabelDictionary = new Dictionary<string, string>
        {
            ["idle"] = "安静陪伴", ["blink"] = "眨眨眼", ["happy"] = "开心", ["confused"] = "疑惑",
            ["surprised"] = "惊讶", ["angry"] = "生气", ["sad"] = "委屈", ["thinking"] = "想一想",
            ["drowsy"] = "困倦", ["talking"] = "说说话", ["sit"] = "坐下来", ["lying"] = "趴着发呆",
            ["sleep"] = "睡一会儿", ["jump"] = "跳跃", ["run"] = "奔跑", ["turn"] = "转身",
            ["shy"] = "害羞", ["stretch"] = "伸个懒腰", ["wave"] = "挥手招呼", ["walk"] = "轻步走动",
            ["hold-note"] = "查看备忘", ["hold-list"] = "查看清单", ["reminder"] = "提醒",
            ["hold-book"] = "阅读", ["error"] = "遇到小问题"
        };
        ComboBox actions = layout.ActionPicker;
        actions.ItemsSource = states.Select(state => new KeyValuePair<string, string>(state, stateLabelDictionary.GetValueOrDefault(state, "其他动作"))).ToArray();
        actions.SelectedIndex = 0;
        _skinView = new SkinSettingsView(readSettings, saveSettings, appearanceCatalog ?? new PetAppearanceCatalog(store.DataDirectory),
            appearance =>
            {
                string? selectedState = actions.SelectedValue as string;
                actions.ItemsSource = appearance.States.Select(state => new KeyValuePair<string, string>(state, stateLabelDictionary.GetValueOrDefault(state, state))).ToArray();
                actions.SelectedValue = appearance.States.Contains(selectedState ?? "") ? selectedState : "idle";
            }, (message, isError) => SetEditorStatus(5, message, isError), message => ShowEditorSuccess(5, message));
        ((TabItem)_tabs.Items[5]).Content = _skinView;
        _hotkeyView = new HotkeySettingsView(readSettings, saveHotkeys ?? saveSettings,
            (message, isError) => SetEditorStatus(6, message, isError), message => ShowEditorSuccess(6, message), captureActive);
        ((TabItem)_tabs.Items[6]).Content = _hotkeyView;
        layout.PreviewActionButton.Click += (_, _) => { if (actions.SelectedValue is string state) _playAnimation(state); };
        var symbolLabelDictionary = new Dictionary<string, string>
        {
            ["ellipsis"] = "省略号", ["question"] = "问号", ["exclamation"] = "感叹号", ["heart"] = "爱心",
            ["sweat"] = "汗滴", ["star"] = "星星", ["clock"] = "闹钟", ["note"] = "纸条",
            ["bubble"] = "气泡", ["translation"] = "翻译标记"
        };
        ComboBox symbolPicker = layout.SymbolPicker;
        symbolPicker.ItemsSource = symbols.Select(symbol => new KeyValuePair<string, string>(symbol, symbolLabelDictionary.GetValueOrDefault(symbol, symbol))).ToArray();
        symbolPicker.SelectedIndex = 0;
        layout.PreviewSymbolButton.Click += (_, _) => { if (symbolPicker.SelectedValue is string symbol) previewSymbol(symbol); };
        ConnectCheck(layout.Muted, settings.IsMuted, value => UpdateSettings(current => current with { IsMuted = value }));
        ConnectCheck(layout.DoNotDisturb, settings.DoNotDisturb, value => UpdateSettings(current => current with { DoNotDisturb = value }));
        Slider volume = layout.Volume; TextBlock volumeLabel = layout.VolumeLabel;
        volume.Value = settings.Volume; volumeLabel.Text = $"音量 · {settings.Volume:P0}";
        volume.ValueChanged += (_, _) => { volumeLabel.Text = $"音量 · {volume.Value:P0}"; UpdateSettings(current => current with { Volume = volume.Value }); };
        foreach ((Button button, string key) in new[] { (layout.WelcomeSoundButton, "welcome"), (layout.ReminderSoundButton, "reminder"), (layout.CompleteSoundButton, "complete") })
        {
            button.ToolTip = "未听到声音时，检查 Windows 默认输出、系统和团团音量，以及音量混合器。";
            button.Click += async (_, _) =>
            {
                button.IsEnabled = false;
                try
                {
                    string feedback = await _playSound(key);
                    if (feedback == SoundService.PlaybackCompletedMessage) ShowSuccess("试听结束");
                    else SetStatus(feedback);
                }
                catch (Exception exception) { SetStatus("试听失败：" + exception.GetType().Name, true); }
                finally { button.IsEnabled = true; }
            };
        }

        _updateView = new AppUpdateView(store, installUpdate);
        layout.UpdateHost.Content = _updateView;
        ConnectCheck(layout.Startup, IsStartupEnabled(), SetStartupEnabled);
        layout.DataDirectory.Text = store.DataDirectory;
        layout.BackupButton.Click += (_, _) => CreateBackup();
        layout.RestoreButton.Click += (_, _) => RestoreBackup();
        string version = typeof(App).Assembly.GetName().Version?.ToString(3) ?? "未知";
        layout.Version.Text = $"当前版本 · {version}";
        layout.ReleaseNotesExpander.Expanded += (_, _) =>
        {
            if (layout.ReleaseNotes.Children.Count == 0) LoadReleaseNotes(layout.ReleaseNotes);
        };
        Closed += (_, _) => { _aiView.Dispose(); _speechView.Dispose(); _skinView.Dispose(); _hotkeyView.Dispose(); _updateView.Dispose(); };
    }

    /// <summary>来自聊天、翻译或菜单的入口复用当前设置窗口，保留其他分页草稿。</summary>
    internal void SelectPage(string feature)
    {
        if (feature == "ai-settings") _tabs.SelectedIndex = 2;
        else if (feature == "speech-settings") _tabs.SelectedIndex = 3;
        else if (feature == "skins") _tabs.SelectedIndex = 5;
        else if (feature == "hotkey-settings") _tabs.SelectedIndex = 6;
        else if (feature == "app-update")
        {
            _tabs.SelectedIndex = 4;
            if (_tabs.SelectedContent is ScrollViewer viewport) viewport.ScrollToTop();
        }
    }

    private void SetEditorStatus(int pageIndex, string message, bool isError)
    {
        _editorStatusDictionary[pageIndex] = (message, isError);
        if (_tabs.SelectedIndex == pageIndex) SetStatus(message, isError);
    }

    private void ShowEditorSuccess(int pageIndex, string message)
    {
        _editorStatusDictionary[pageIndex] = ("", false);
        ShowSuccess(message, clearStatus: _tabs.SelectedIndex == pageIndex);
    }

    private static void LoadReleaseNotes(Panel content)
    {
        string[] releaseNoteLineArray;
        try
        {
            releaseNoteLineArray = File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "CHANGELOG.md"));
        }
        catch (FileNotFoundException)
        {
            content.Children.Add(SettingsEditor.CreateLabel("此程序目录未附带版本记录，请使用完整安装包重新安装。"));
            return;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            content.Children.Add(SettingsEditor.CreateLabel("暂时无法读取版本记录，请确认程序目录可读取，或使用完整安装包重新安装。"));
            return;
        }

        foreach (string line in releaseNoteLineArray)
        {
            string text = line.Trim();
            if (text.Length == 0) continue;
            bool isHeading = text.StartsWith('#');
            if (isHeading) text = text.TrimStart('#').TrimStart();
            else if (text.StartsWith("- ", StringComparison.Ordinal)) text = "• " + text[2..];
            content.Children.Add(new TextBlock
            {
                Text = text, TextWrapping = TextWrapping.Wrap,
                FontSize = isHeading ? 13 : 12, FontWeight = isHeading ? FontWeights.SemiBold : FontWeights.Normal,
                LineHeight = 20, Margin = new Thickness(0, isHeading ? 10 : 3, 0, 3)
            });
        }
        if (content.Children.Count == 0)
            content.Children.Add(SettingsEditor.CreateLabel("此版本暂未附带更新说明。"));
    }

    private void UpdateSettings(Func<AppSettings, AppSettings> update)
    {
        RunAction(() => { _saveSettings(update(_readSettings())); ShowSuccess("设置已保存"); }, "设置未保存");
    }

    private void ConnectCheck(CheckBox check, bool value, Action<bool> changed)
    {
        check.IsChecked = value;
        check.Click += (_, _) => RunAction(() => changed(check.IsChecked == true), "操作没有成功");
    }

    private void CreateBackup()
    {
        var dialog = new SaveFileDialog { Filter = "团团备份 (*.db)|*.db", FileName = $"Tuantuan-{DateTime.Now:yyyyMMdd-HHmmss}.db" };
        if (dialog.ShowDialog(this) != true) return;
        RunAction(() => { _store.CreateBackup(dialog.FileName); ShowSuccess("备份已保存"); }, "备份失败，源数据未清空");
    }

    private void RestoreBackup()
    {
        var dialog = new OpenFileDialog { Filter = "团团备份 (*.db)|*.db|所有文件|*.*" };
        if (dialog.ShowDialog(this) != true) return;
        if (!CompanionDialog.Confirm(this, "恢复备份", "恢复将替换当前数据。团团会先验证文件，并保存当前数据的备份。\n\n选择的文件：\n" + dialog.FileName, "恢复备份", "取消")) return;
        RunAction(() => _restoreBackup(dialog.FileName), "恢复失败，当前数据库受到保护");
    }

    private static bool IsStartupEnabled()
    {
        using RegistryKey? key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
        return key?.GetValue("Tuantuan") is string;
    }

    private void SetStartupEnabled(bool enabled)
    {
        if (!string.Equals(_store.DataDirectory, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Tuantuan"), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("隔离测试目录禁止修改开机自启。");
        using RegistryKey key = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true);
        if (enabled) key.SetValue("Tuantuan", "\"" + Environment.ProcessPath + "\"");
        else key.DeleteValue("Tuantuan", false);
        ShowSuccess(enabled ? "已开启开机自启" : "已关闭开机自启");
    }
}
