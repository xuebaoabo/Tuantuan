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
    private readonly TabControl _tabs = new();
    private readonly AiSettingsView _aiView;
    private readonly SpeechSettingsView _speechView;
    private readonly SkinSettingsView _skinView;
    private readonly HotkeySettingsView _hotkeyView;
    private readonly Dictionary<int, (string Message, bool IsError)> _editorStatusDictionary = new();

    public SettingsWindow(DataStore store, Func<AppSettings> readSettings, Action<AppSettings> saveSettings,
        Func<string, Task<string>> playSound, Action<string> playAnimation, IReadOnlyList<string> states, Action<string> restoreBackup,
        IReadOnlyList<string> symbols, Action<string> previewSymbol, AiClient aiClient, SpeechService? speech = null,
        Func<IReadOnlyList<WindowsSpeechVoice>>? getWindowsVoices = null, PetAppearanceCatalog? appearanceCatalog = null, Action<bool>? captureActive = null,
        Action<AppSettings>? saveHotkeys = null)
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
        _tabs.SetResourceReference(StyleProperty, "SettingsTabs");
        Body.Children.Add(_tabs);
        StackPanel petPage = AddTab("桌宠");
        StackPanel soundPage = AddTab("提示音");
        _aiView = new AiSettingsView(store, aiClient, (message, isError) => SetEditorStatus(2, message, isError), message => ShowEditorSuccess(2, message));
        _speechView = new SpeechSettingsView(store, (message, isError) => SetEditorStatus(3, message, isError), message => ShowEditorSuccess(3, message), speech, getWindowsVoices);
        AddEditorTab("AI 模型", _aiView);
        AddEditorTab("语音", _speechView);
        StackPanel systemPage = AddTab("系统");
        _tabs.SelectedIndex = 0;
        _tabs.SelectionChanged += (_, args) =>
        {
            if (!ReferenceEquals(args.Source, _tabs)) return;
            (string message, bool isError) = _editorStatusDictionary.GetValueOrDefault(_tabs.SelectedIndex);
            SetStatus(message ?? "", isError);
        };
        AppSettings settings = readSettings();
        SettingsEditor.AddPageHeader(petPage, "桌宠与陪伴");
        StackPanel appearance = SettingsEditor.CreateSection(petPage, "外观与窗口");
        var size = new Slider { Minimum = 80, Maximum = 200, Value = settings.PetSize, TickFrequency = 10, IsSnapToTickEnabled = true, Margin = new Thickness(0, 8, 0, 12) };
        var sizeLabel = new TextBlock { Text = $"团团的大小 · {settings.PetSize:0}", FontSize = 12 };
        appearance.Children.Add(sizeLabel);
        appearance.Children.Add(size);
        size.ValueChanged += (_, _) => { sizeLabel.Text = $"团团的大小 · {size.Value:0}"; UpdateSettings(current => current with { PetSize = size.Value }); };
        AddCheck(appearance, "桌宠置顶", settings.IsTopmost, value => UpdateSettings(current => current with { IsTopmost = value }));
        AddCheck(appearance, "播放短动作", settings.HasAnimation, value => UpdateSettings(current => current with { HasAnimation = value }), "同时控制卡片切换、按压与液态选择动效；关闭后直接显示最终状态。");
        StackPanel expressions = SettingsEditor.CreateSection(petPage, "表情与动作");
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
        var actions = new ComboBox
        {
            ItemsSource = states.Select(state => new KeyValuePair<string, string>(state, stateLabelDictionary.GetValueOrDefault(state, "其他动作"))).ToArray(),
            DisplayMemberPath = "Value", SelectedValuePath = "Key", SelectedIndex = 0, MinWidth = 160
        };
        _skinView = new SkinSettingsView(readSettings, saveSettings, appearanceCatalog ?? new PetAppearanceCatalog(store.DataDirectory),
            appearance =>
            {
                string? selectedState = actions.SelectedValue as string;
                actions.ItemsSource = appearance.States.Select(state => new KeyValuePair<string, string>(state, stateLabelDictionary.GetValueOrDefault(state, state))).ToArray();
                actions.SelectedValue = appearance.States.Contains(selectedState ?? "") ? selectedState : "idle";
            }, (message, isError) => SetEditorStatus(5, message, isError), message => ShowEditorSuccess(5, message));
        AddEditorTab("皮肤", _skinView);
        _hotkeyView = new HotkeySettingsView(readSettings, saveHotkeys ?? saveSettings,
            (message, isError) => SetEditorStatus(6, message, isError), message => ShowEditorSuccess(6, message), captureActive);
        AddEditorTab("快捷键", _hotkeyView);
        Closed += (_, _) => { _aiView.Dispose(); _speechView.Dispose(); _skinView.Dispose(); _hotkeyView.Dispose(); };
        expressions.Children.Add(SettingsEditor.CreateLabel("动作"));
        AddPreviewRow(expressions, actions, () => { if (actions.SelectedValue is string state) _playAnimation(state); });
        var symbolLabelDictionary = new Dictionary<string, string>
        {
            ["ellipsis"] = "省略号", ["question"] = "问号", ["exclamation"] = "感叹号", ["heart"] = "爱心",
            ["sweat"] = "汗滴", ["star"] = "星星", ["clock"] = "闹钟", ["note"] = "纸条",
            ["bubble"] = "气泡", ["translation"] = "翻译标记"
        };
        var symbolPicker = new ComboBox
        {
            ItemsSource = symbols.Select(symbol => new KeyValuePair<string, string>(symbol, symbolLabelDictionary.GetValueOrDefault(symbol, symbol))).ToArray(),
            DisplayMemberPath = "Value", SelectedValuePath = "Key", SelectedIndex = 0, MinWidth = 160
        };
        expressions.Children.Add(SettingsEditor.CreateLabel("情绪符号"));
        AddPreviewRow(expressions, symbolPicker, () => { if (symbolPicker.SelectedValue is string symbol) previewSymbol(symbol); });
        SettingsEditor.AddPageHeader(soundPage, "提示音与免打扰");
        StackPanel soundOptions = SettingsEditor.CreateSection(soundPage);
        AddCheck(soundOptions, "静音", settings.IsMuted, value => UpdateSettings(current => current with { IsMuted = value }));
        AddCheck(soundOptions, "免打扰", settings.DoNotDisturb, value => UpdateSettings(current => current with { DoNotDisturb = value }), "保留未确认提醒，暂停弹卡与提示音");
        StackPanel soundPreview = SettingsEditor.CreateSection(soundPage, "提示音量");
        var volume = new Slider { Minimum = 0, Maximum = 1, Value = settings.Volume, Margin = new Thickness(0, 8, 0, 8) };
        var volumeLabel = SettingsEditor.CreateLabel($"音量 · {settings.Volume:P0}");
        soundPreview.Children.Add(volumeLabel);
        soundPreview.Children.Add(volume);
        volume.ValueChanged += (_, _) => { volumeLabel.Text = $"音量 · {volume.Value:P0}"; UpdateSettings(current => current with { Volume = volume.Value }); };
        var sounds = new WrapPanel();
        foreach ((string label, string key) in new[] { ("欢迎音试听", "welcome"), ("提醒音", "reminder"), ("完成音", "complete") })
        {
            var button = SettingsEditor.CreateButton(label, () => { });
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
            sounds.Children.Add(button);
        }
        soundPreview.Children.Add(sounds);

        SettingsEditor.AddPageHeader(systemPage, "系统与数据");
        StackPanel startup = SettingsEditor.CreateSection(systemPage, "启动");
        AddCheck(startup, "登录 Windows 后启动团团", IsStartupEnabled(), SetStartupEnabled, "登录后将启动当前路径的团团；移动程序后需重新设置。");
        StackPanel data = SettingsEditor.CreateSection(systemPage, "数据与备份");
        data.Children.Add(SettingsEditor.CreateLabel("本机数据目录"));
        data.Children.Add(BindBrush(new TextBlock { Text = store.DataDirectory, TextWrapping = TextWrapping.Wrap, FontSize = 11, LineHeight = 18, Margin = new Thickness(0, 0, 0, 14), ToolTip = "卸载程序不会删除数据。" }, TextBlock.ForegroundProperty, "SettingsDataPathBrush"));
        var backupActions = new WrapPanel();
        var backupButton = SettingsEditor.CreateButton("备份到文件…", CreateBackup);
        backupButton.ToolTip = "备份含私密文本，未加密。";
        backupActions.Children.Add(backupButton);
        var restoreButton = SettingsEditor.CreateButton("从备份恢复…", RestoreBackup);
        restoreButton.ToolTip = "恢复前会验证备份，并另存当前数据。";
        backupActions.Children.Add(restoreButton);
        data.Children.Add(backupActions);
        string version = typeof(App).Assembly.GetName().Version?.ToString(3) ?? "未知";
        systemPage.Children.Add(BindBrush(new TextBlock { Text = $"Tuantuan {version}", FontSize = 11, Margin = new Thickness(0, 12, 0, 0) }, TextBlock.ForegroundProperty, "SettingsVersionBrush"));
    }

    /// <summary>来自聊天、翻译或菜单的入口复用当前设置窗口，保留其他分页草稿。</summary>
    internal void SelectPage(string feature)
    {
        if (feature == "ai-settings") _tabs.SelectedIndex = 2;
        else if (feature == "speech-settings") _tabs.SelectedIndex = 3;
        else if (feature == "skins") _tabs.SelectedIndex = 5;
        else if (feature == "hotkey-settings") _tabs.SelectedIndex = 6;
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

    private void UpdateSettings(Func<AppSettings, AppSettings> update)
    {
        RunAction(() => { _saveSettings(update(_readSettings())); ShowSuccess("设置已保存"); }, "设置未保存");
    }

    private StackPanel AddTab(string title)
    {
        var form = new StackPanel { Margin = new Thickness(2, 3, 7, 8) };
        var tab = new TabItem
        {
            Header = title,
            Content = new ScrollViewer
            {
                Content = form, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            }
        };
        System.Windows.Automation.AutomationProperties.SetName(tab, title + "设置");
        _tabs.Items.Add(tab);
        return form;
    }

    private void AddEditorTab(string title, SettingsEditor editor)
    {
        var tab = new TabItem { Header = title, Content = editor };
        System.Windows.Automation.AutomationProperties.SetName(tab, title + "设置");
        _tabs.Items.Add(tab);
    }

    private void AddCheck(Panel page, string caption, bool value, Action<bool> changed, string? description = null)
    {
        var label = new StackPanel();
        label.Children.Add(new TextBlock { Text = caption, TextWrapping = TextWrapping.Wrap });
        var check = new CheckBox { Content = label, IsChecked = value, MinHeight = 36, Margin = new Thickness(0, 1, 0, 1), HorizontalContentAlignment = HorizontalAlignment.Stretch, ToolTip = description };
        check.SetResourceReference(StyleProperty, "SettingsSwitch");
        System.Windows.Automation.AutomationProperties.SetName(check, caption);
        check.Click += (_, _) => RunAction(() => changed(check.IsChecked == true), "操作没有成功");
        page.Children.Add(check);
    }

    private void AddPreviewRow(Panel page, ComboBox picker, Action preview)
    {
        var row = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 0, 0, 3) };
        var button = SettingsEditor.CreateButton("预览", preview);
        button.Margin = new Thickness(7, 0, 0, 0);
        DockPanel.SetDock(button, Dock.Right);
        row.Children.Add(button);
        row.Children.Add(picker);
        page.Children.Add(row);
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
