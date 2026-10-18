using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using Tuantuan.AI;
using Tuantuan.Data;
using Tuantuan.Desktop;
using Tuantuan.Features;
using Tuantuan.Pet;
using TactileUI.Wpf;

namespace Tuantuan;

/// <summary>单进程应用的生命周期：离线数据、调度、托盘、按需 AI 与窗口。</summary>
public partial class App : Application
{
    private readonly Dictionary<string, Window> _windowDictionary = new();
    private readonly AiClient _aiClient = new();
    private SingleInstance? _singleInstance;
    private DataStore _store = null!;
    private AppSettings _settings = new();
    private AppLog? _log;
    private ReminderScheduler? _scheduler;
    private TrayController? _tray;
    private SoundService? _sound;
    private SpeechService? _speech;
    private PetWindow? _pet;
    private AiUsageWindow? _aiUsageWindow;
    private AiUsageMonitor? _aiUsageMonitor;
    private GlobalHotkeyService? _hotkeys;
    private bool _isSessionLocked;
    private bool _isPowerSuspended;
    private PetAppearanceCatalog? _appearanceCatalog;
    private RadialMenuWindow? _radial;
    private NotificationWindow? _notification;
    private NotificationWindow? _welcome;
    private bool _isExiting;
    private bool _isRestoring;
    private bool _isConfirmingExit;
    private bool _isShowingBoundaryError;
    private bool _isShowingSystemError;
    private string? _lastSchedulerError;
    private int _schedulerGeneration;
    private LocalCommandWindow? _localCommandWindow;

    static App()
    {
        // 路由键盘事件只来自当前应用窗口；这里不接触 RegisterHotKey 或系统级输入钩子。
        EventManager.RegisterClassHandler(typeof(Window), Keyboard.PreviewKeyDownEvent, new KeyEventHandler(OnWindowPreviewKeyDown));
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent, new RoutedEventHandler((sender, _) =>
        {
            if (sender is Window window && Current is App app) Motion.SetIsEnabled(window, app._settings.HasAnimation);
        }));
    }

    private static void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (sender is Files.FilesWindow) return;
        if (e.Handled || e.Key != Key.K || Keyboard.Modifiers != ModifierKeys.Control
            || sender is not Window { IsActive: true } window || Current is not App app
            || Keyboard.FocusedElement is TextBox { Tag: "HotkeyCapture" }) return;
        e.Handled = true;
        app.OpenLocalCommandPanel(window);
    }

    /// <summary>在团团已有焦点窗口中打开本地搜索；命令列表只包含已实现入口。</summary>
    internal void OpenLocalCommandPanel(Window sourceWindow)
    {
        if (_isExiting || _isRestoring) return;
        if (_localCommandWindow is { } existing) { existing.Activate(); return; }
        Window focusWindow = sourceWindow is RadialMenuWindow && _pet is not null ? _pet : sourceWindow;
        CloseRadialMenu();
        var window = new LocalCommandWindow(focusWindow, ExecuteLocalCommand, _settings.HasAnimation);
        _localCommandWindow = window;
        window.Closed += (_, _) => _localCommandWindow = null;
        window.Show();
        window.Activate();
    }

    private void ExecuteLocalCommand(string commandId)
    {
        try
        {
            switch (commandId)
            {
                case "new-note":
                    OpenFeature("notes", false);
                    if (_windowDictionary.GetValueOrDefault("notes") is NotesWindow notes) notes.OpenNewNote();
                    break;
                case "new-todo":
                    OpenFeature("todos", false);
                    if (_windowDictionary.GetValueOrDefault("todos") is TodosWindow todos) todos.OpenNewTodo();
                    break;
                case "new-reminder":
                    OpenFeature("reminders", false);
                    if (_windowDictionary.GetValueOrDefault("reminders") is RemindersWindow reminders) reminders.ShowNewReminder();
                    break;
                case "pending-reminders":
                    OpenFeature("reminders", false);
                    if (_windowDictionary.GetValueOrDefault("reminders") is RemindersWindow pending) pending.ShowPendingOccurrences();
                    break;
                case "notes" or "todos" or "reminders" or "settings" or "hotkey-settings" or "skins" or "app-update" or "files" or "file-panel" or "file-search" or "desktop-folders":
                    OpenFeature(commandId);
                    break;
                default:
                    throw new ArgumentException("未找到可执行的本地命令。", nameof(commandId));
            }
        }
        catch (Exception exception) { ShowError(exception, "打开本地功能"); }
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += ReportUnhandledException;
        try
        {
            string dataDirectory = GetArgument(e.Args, "--data-dir")
                ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Tuantuan");
            dataDirectory = Path.GetFullPath(dataDirectory);
            ValidateHomeTestArguments(e.Args, dataDirectory);
            _singleInstance = new SingleInstance(dataDirectory);
            if (!_singleInstance.IsPrimary)
            {
                _singleInstance.ActivatePrimary();
                Shutdown();
                return;
            }
            _log = new AppLog(dataDirectory);
            bool isFirstRun = !File.Exists(Path.Combine(dataDirectory, "tuantuan.db"));
            _store = new DataStore(dataDirectory);
            _store.Initialize();
            _settings = _store.GetSetting("desktop", new AppSettings());
            _appearanceCatalog = new PetAppearanceCatalog(dataDirectory);
            _settings = _settings with
            {
                SystemSkinId = SystemSkin.NormalizeId(_settings.SystemSkinId),
                PetAppearanceId = _appearanceCatalog.Resolve(_settings.PetAppearanceId).Id,
                Hotkeys = _settings.Hotkeys ?? new HotkeySettings(),
                AiUsageDisplayMode = Enum.IsDefined(_settings.AiUsageDisplayMode) ? _settings.AiUsageDisplayMode : AiUsageDisplayMode.Details
            };
            SystemSkin.Apply(this, _settings.SystemSkinId);
            _sound = new SoundService();
            _pet = new PetWindow(_settings, ToggleRadial, SavePetPosition, CreatePetMenu(), _appearanceCatalog);
            if (e.Args.Contains("--measure-startup", StringComparer.Ordinal))
            {
                bool hasRecordedStartup = false;
                _pet.ContentRendered += (_, _) =>
                {
                    if (hasRecordedStartup) return;
                    hasRecordedStartup = true;
                    Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, () => _log.WriteStartupReport(_pet, isFirstRun));
                };
            }
            MainWindow = _pet;
            _aiUsageWindow = new AiUsageWindow(_pet, RefreshAiBalance, () => OpenFeature("ai-settings"),
                () => SetAiUsageVisible(false), ChangeAiUsageDisplayMode);
            _aiUsageWindow.ApplySettings(_settings);
            _aiUsageMonitor = new AiUsageMonitor(_aiClient, Dispatcher,
                summary => _aiUsageWindow.UpdateUsage(summary),
                exception => _log?.WriteError("ai-usage", exception),
                () => _pet.IsVisible && !_isExiting && !_isSessionLocked && !_isPowerSuspended);
            _pet.Show();
            InitializeFileDrop();
            _ = FileAssistant;
            StartDesktopFolders();
            UpdateAiUsageSettings();
            _tray = new TrayController(ShowPet, OpenFeature, HidePet, RequestExit);
            RefreshInstalledStartupPath();
            if (!e.Args.Contains("--home-feature-validation", StringComparer.Ordinal)) InitializeHotkeys();
            _singleInstance.ListenForActivation(() => Dispatcher.BeginInvoke(ShowPet));
            _store.Changed += OnDataChanged;
            StartScheduler();
            SystemEvents.PowerModeChanged += OnPowerModeChanged;
            SystemEvents.TimeChanged += OnSystemTimeChanged;
            SystemEvents.DisplaySettingsChanged += OnDisplayChanged;
            SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
            SystemEvents.SessionSwitch += OnSessionSwitch;
            SessionEnding += OnSessionEnding;
            if (!_settings.HasPlayedWelcome) Dispatcher.BeginInvoke(PlayFirstWelcome);
            string? feature = GetArgument(e.Args, "--open");
            if (feature is not null) Dispatcher.BeginInvoke(() => OpenFeature(feature));
        }
        catch (Exception exception)
        {
            _log?.WriteError("startup", exception);
            ShowBoundaryError("启动失败", "团团未能启动。现有数据库未自动重建或清空。\n\n" + exception.Message + "\n\n请保留数据目录，从已验证的备份恢复或检查写入权限。");
            Shutdown(1);
        }
    }

    internal void OpenFeature(string feature) => OpenFeature(feature, null);

    private void OpenFeature(string feature, bool? compactOverride, bool show = true)
    {
        if (_isExiting) return;
        if (feature is "files" or "file-panel") { OpenFiles(feature == "files"); return; }
        if (feature == "file-search") { OpenFileSearch(); return; }
        if (feature == "desktop-folders") { OpenDesktopFolderLauncher(); return; }
        if (feature == "home") { OpenHome(); return; }
        CloseRadialMenu();
        if (feature == "ai-usage") { SetAiUsageVisible(true); return; }
        string requestedFeature = feature;
        if (feature is "ai-settings" or "speech-settings" or "skins" or "hotkey-settings" or "app-update") feature = "settings";
        feature = ResolveFeatureWindowKey(feature, _settings, compactOverride);
        if (_windowDictionary.TryGetValue(feature, out Window? existing))
        {
            if (!show) return;
            HideOtherFeatureView(requestedFeature, existing);
            if (existing is SettingsWindow settings) settings.SelectPage(requestedFeature);
            existing.Show();
            existing.WindowState = WindowState.Normal;
            existing.Activate();
            return;
        }
        Window window = feature switch
        {
            "compact-notes" or "compact-todos" or "compact-reminders" => new CompactFeatureWindow(_store, requestedFeature,
                () => ChangeFeatureView(requestedFeature, false), CelebrateCompletion),
            "notes" => new NotesWindow(_store),
            "todos" => new TodosWindow(_store, OpenReminderForTodo, CelebrateCompletion),
            "reminders" => new RemindersWindow(_store),
            "chat" => new ChatWindow(_store, _aiClient, () => OpenFeature("ai-settings"),
                _speech ??= new SpeechService(), () => OpenFeature("speech-settings"),
                fileCommands: new ChatFileCommands(FileAssistant, id => OpenFiles(true, "all", id), OpenDesktopFolderLauncher)),
            "translation" => new TranslationWindow(_store, _aiClient, () => OpenFeature("ai-settings"),
                _speech ??= new SpeechService(), () => OpenFeature("speech-settings")),
            "settings" => new SettingsWindow(_store, () => _settings, SaveSettings,
                sound => _sound!.PlayAsync(sound, _settings, true), state => _pet?.PlayState(state, 4, 5),
                _pet?.AnimationStates ?? [], RestoreBackup,
                _pet?.EmotionSymbols ?? [], symbol => _pet?.PreviewSymbol(symbol), _aiClient, _speech ??= new SpeechService(),
                appearanceCatalog: _appearanceCatalog, captureActive: SetHotkeyCaptureActive,
                saveHotkeys: settings => SaveSettingsCore(settings, true), installUpdate: RequestInstallUpdate),
            _ => throw new ArgumentException("未知的功能入口。", nameof(feature))
        };
        if (window is SettingsWindow settingsWindow) settingsWindow.SelectPage(requestedFeature);
        if (window is CardWindow fullCard && feature is "notes" or "todos" or "reminders")
            fullCard.AddCompactSwitch(() => ChangeFeatureView(requestedFeature, true));
        if (window is CardWindow card && _appearanceCatalog is not null)
            card.ApplyPetAppearance(_appearanceCatalog.Resolve(_settings.PetAppearanceId));
        _windowDictionary.Add(feature, window);
        window.Closed += (_, _) => _windowDictionary.Remove(feature);
        window.Loaded += (_, _) =>
        {
            if (_pet is { IsVisible: true }) DesktopInterop.PlaceBeside(window, _pet);
            else DesktopInterop.ConstrainWindow(window);
        };
        if (show)
        {
            HideOtherFeatureView(requestedFeature, window);
            window.Show();
            window.Activate();
            if (feature == "notes") _pet?.PlayState("hold-note", PetAnimator.PreviewPriority);
        }
    }

    internal void ShowError(Exception exception, string operation)
    {
        _log?.WriteError(operation, exception);
        _pet?.PlayState("error", PetAnimator.CompletionPriority);
        CompanionDialog.ShowError(FindDialogOwner(), operation + "未成功", exception.Message);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _isExiting = true;
        _fileQuickSearchWindow?.Close();
        StopDesktopFolders();
        _fileAssistant?.Dispose();
        StopHomeConnection();
        _schedulerGeneration++;
        _localCommandWindow?.Close();
        _hotkeys?.Dispose();
        _aiUsageMonitor?.Dispose();
        _aiUsageWindow?.Close();
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        SystemEvents.TimeChanged -= OnSystemTimeChanged;
        SystemEvents.DisplaySettingsChanged -= OnDisplayChanged;
        SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
        SystemEvents.SessionSwitch -= OnSessionSwitch;
        if (_store is not null) _store.Changed -= OnDataChanged;
        _scheduler?.Dispose();
        _tray?.Dispose();
        _sound?.Dispose();
        _speech?.Dispose();
        _aiClient.Dispose();
        _singleInstance?.Dispose();
        base.OnExit(e);
    }

    #region 桌面与设置

    private void ShowPet()
    {
        if (_homeReady) { _homeReturnRequested = true; return; }
        _pet?.Show();
        if (_pet is not null) DesktopInterop.ConstrainWindow(_pet);
    }

    private void HidePet()
    {
        CloseRadialMenu();
        _pet?.Hide();
    }

    private void ToggleRadial()
    {
        if (_radial is not null) { CloseRadialMenu(); return; }
        if (_pet is null) return;
        var radial = new RadialMenuWindow(_pet, OpenFeature, _settings.HasAnimation);
        _radial = radial;
        UpdateAiUsageVisibility();
        radial.Closed += (_, _) =>
        {
            if (ReferenceEquals(_radial, radial)) _radial = null;
            UpdateAiUsageVisibility();
        };
        radial.Show();
        if (ReferenceEquals(_radial, radial) && !radial.IsClosingOrClosed) radial.Activate();
    }

    private void CloseRadialMenu()
    {
        RadialMenuWindow? radial = _radial;
        _radial = null;
        radial?.CloseMenu();
        UpdateAiUsageVisibility();
    }

    private ContextMenu CreatePetMenu()
    {
        var menu = new ContextMenu { MinWidth = 148, Padding = new Thickness(4), FontSize = 12 };
        foreach ((string label, string key, string geometry, string color) in new[]
        {
            ("我的家", "home", "M2,11 L12,2 L22,11 M5,9 L5,22 L19,22 L19,9 M9,22 L9,14 L15,14 L15,22", "#64B8ED"),
            ("文件助手", "file-panel", "M2,6 L9,6 L11,9 L22,9 L22,21 L2,21 Z", "#BD743D"),
            ("聊天", "chat", "M5,4 L19,4 Q22,4 22,7 L22,16 Q22,19 19,19 L10,19 L5,23 L5,19 Q2,19 2,16 L2,7 Q2,4 5,4 Z M7,11 L7.1,11 M12,11 L12.1,11 M17,11 L17.1,11", "#64B8ED"),
            ("备忘", "notes", "M5,3 L17,3 Q20,3 20,6 L20,20 L4,20 L4,5 Q4,3 6,3 M8,7 L16,7 M8,11 L16,11 M8,15 L12,15 M16,16 L21,11 M15,17 L16,14", "#5AB6BC"),
            ("待办", "todos", "M8,4 L5,4 Q3,4 3,6 L3,21 L21,21 L21,6 Q21,4 18,4 M8,3 L16,3 L16,7 L8,7 Z M7,12 L10,15 L17,10 M7,18 L15,18", "#68BD96"),
            ("提醒", "reminders", "M6,10 C6,5 18,5 18,10 L18,15 L21,18 L3,18 L6,15 Z M10,21 Q12,23 14,21 M12,3 L12,5", "#EEB05B"),
            ("翻译", "translation", "M2,3 L14,3 L14,14 L10,14 L6,18 L6,14 L2,14 Z M6,6 L10,6 M8,5 L8,7 M5,8 Q8,12 11,8 M12,11 L22,11 L22,23 L12,23 Z M15,20 L17,14 L19,20 M15.7,18 L18.3,18", "#AB91D8"),
            ("AI 消耗", "ai-usage", "M3,20 L21,20 M6,16 L6,10 M12,16 L12,4 M18,16 L18,7", "#64B8ED"),
            ("快捷键设置", "hotkey-settings", "M2,5 L22,5 L22,19 L2,19 Z M6,9 L8,9 M11,9 L13,9 M16,9 L18,9 M6,14 L18,14", "#8B99A0"),
            ("设置", "settings", "M10,2 L10,5 M10,15 L10,18 M2,10 L5,10 M15,10 L18,10 M4,4 L6,6 M14,14 L16,16 M4,16 L6,14 M14,6 L16,4 M15,10 A5,5 0 1 1 5,10 A5,5 0 1 1 15,10 M12,10 A2,2 0 1 1 8,10 A2,2 0 1 1 12,10", "#8B99A0")
        })
        {
            var item = new MenuItem { Header = label, Icon = CreateMenuGlyph(geometry, color) };
            item.Click += (_, _) => OpenFeature(key);
            menu.Items.Add(item);
        }
        menu.Items.Add(new Separator());
        var hide = new MenuItem { Header = "隐藏到托盘", Icon = CreateMenuGlyph("M1,10 Q10,0 19,10 Q10,20 1,10 M4,3 L16,17", "#8B99A0") };
        hide.Click += (_, _) => HidePet();
        menu.Items.Add(hide);
        var exit = new MenuItem { Header = "退出", Icon = CreateMenuGlyph("M10,1 L10,10 M5,4 A8,8 0 1 0 15,4", "#8B99A0") };
        exit.Click += (_, _) => RequestExit();
        menu.Items.Add(exit);
        return menu;
    }

    private static System.Windows.Shapes.Path CreateMenuGlyph(string geometry, string color) => new()
    {
        Data = Geometry.Parse(geometry), Stroke = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color)),
        StrokeThickness = 1.4, Stretch = Stretch.Uniform, Width = 15, Height = 15,
        StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round
    };

    private void SavePetPosition(int x, int y)
    {
        try { SaveSettings(_settings with { PetX = x, PetY = y }); }
        catch (Exception exception) { ShowError(exception, "保存位置"); }
    }

    private void SaveSettings(AppSettings settings) => SaveSettingsCore(settings, false);

    private void SaveSettingsCore(AppSettings settings, bool applyHotkeys)
    {
        bool leaveQuietMode = _settings.DoNotDisturb && !settings.DoNotDisturb;
        bool hasChangedSkin = _settings.SystemSkinId != settings.SystemSkinId;
        bool hasChangedAppearance = _settings.PetAppearanceId != settings.PetAppearanceId;
        settings = settings with { SystemSkinId = SystemSkin.NormalizeId(settings.SystemSkinId) };
        if (hasChangedAppearance) _appearanceCatalog?.ValidateAppearance(settings.PetAppearanceId);
        PetAppearance? appearance = _appearanceCatalog?.Resolve(settings.PetAppearanceId);
        if (hasChangedAppearance && appearance?.Id != settings.PetAppearanceId)
            throw new InvalidOperationException("该宠物形象不可用，请重新导入。");
        HotkeySettings previousHotkeys = _settings.Hotkeys;
        bool hasChangedHotkeys = applyHotkeys || previousHotkeys != settings.Hotkeys;
        if (hasChangedHotkeys)
        {
            settings = settings with { Hotkeys = settings.Hotkeys.Normalize() };
            _hotkeys?.ApplySettings(settings.Hotkeys);
        }
        try { _store.SetSetting("desktop", settings); }
        catch
        {
            if (hasChangedHotkeys && _hotkeys is not null)
            {
                try { ReportHotkeyWarnings(_hotkeys.ApplyAvailableSettings(previousHotkeys)); }
                catch (Exception exception) { _log?.WriteError("hotkey-rollback", exception); }
            }
            throw;
        }
        _settings = settings;
        foreach (Window window in Windows) Motion.SetIsEnabled(window, settings.HasAnimation);
        if (hasChangedSkin) SystemSkin.Apply(this, settings.SystemSkinId);
        _pet?.ApplySettings(settings);
        _aiUsageWindow?.ApplySettings(settings);
        if (hasChangedAppearance && appearance is not null)
        {
            foreach (CardWindow card in _windowDictionary.Values.OfType<CardWindow>()) card.ApplyPetAppearance(appearance);
        }
        if (settings.DoNotDisturb) _notification?.Close();
        if (leaveQuietMode) ShowDueReminders(_store.LoadPendingOccurrences(DateTimeOffset.UtcNow));
    }

    private void OnDisplayChanged(object? sender, EventArgs e) => Dispatcher.BeginInvoke(() =>
    {
        foreach (Window window in Windows) DesktopInterop.ConstrainWindow(window);
    });

    private void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e) => Dispatcher.BeginInvoke(() =>
    {
        if (_isExiting) return;
        SystemSkin.RefreshSystemTheme(this);
        foreach (Window window in Windows) DesktopInterop.ConstrainWindow(window);
    });

    private void OnSessionSwitch(object sender, SessionSwitchEventArgs e) => Dispatcher.BeginInvoke(() =>
    {
        if (e.Reason == SessionSwitchReason.SessionLock) _isSessionLocked = true;
        else if (e.Reason == SessionSwitchReason.SessionUnlock) _isSessionLocked = false;
        UpdateAiUsageVisibility();
        _pet?.SetSuspended(e.Reason == SessionSwitchReason.SessionLock);
        if (e.Reason == SessionSwitchReason.SessionUnlock) _scheduler?.Recheck();
    });

    private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e) => Dispatcher.BeginInvoke(() =>
    {
        if (e.Mode == PowerModes.Suspend) _isPowerSuspended = true;
        else if (e.Mode == PowerModes.Resume) _isPowerSuspended = false;
        UpdateAiUsageVisibility();
        _pet?.SetSuspended(e.Mode == PowerModes.Suspend);
        if (e.Mode == PowerModes.Resume) _scheduler?.Recheck();
    });

    private void OnSystemTimeChanged(object? sender, EventArgs e)
    {
        TimeZoneInfo.ClearCachedData();
        _scheduler?.Recheck();
    }

    #endregion

    #region AI 消耗与余额

    private void SetAiUsageVisible(bool visible)
    {
        if (_isExiting) return;
        try
        {
            if (_settings.IsAiUsageVisible != visible) SaveSettings(_settings with { IsAiUsageVisible = visible });
            if (visible)
            {
                ShowPet();
                UpdateAiUsageVisibility();
                RefreshAiBalance();
            }
        }
        catch (Exception exception) { ShowError(exception, "切换 AI 消耗显示"); }
    }

    private void ChangeAiUsageDisplayMode(AiUsageDisplayMode mode)
    {
        try { SaveSettings(_settings with { AiUsageDisplayMode = mode }); }
        catch (Exception exception) { ShowError(exception, "切换 AI 消耗视图"); }
    }

    private async void UpdateAiUsageSettings()
    {
        if (_isExiting || _aiUsageMonitor is null) return;
        try { await _aiUsageMonitor.ConfigureAsync(_store.GetSetting(AiSettingsView.SettingsKey, new AiSettings())); }
        catch (Exception exception) { _log?.WriteError("ai-usage-settings", exception); }
    }

    private async void RefreshAiBalance()
    {
        if (_isExiting || _aiUsageMonitor is null) return;
        try { await _aiUsageMonitor.RefreshAsync(); }
        catch (Exception exception) { _log?.WriteError("ai-balance-refresh", exception); }
    }

    private void UpdateAiUsageVisibility() =>
        _aiUsageWindow?.SetSuppressed(_isExiting || _radial is not null || _isSessionLocked || _isPowerSuspended);

    #endregion

    #region 快捷键与简洁视图

    private void InitializeHotkeys()
    {
        if (_pet is null) return;
        try
        {
            _hotkeys ??= new GlobalHotkeyService(_pet, OpenShortcutFeature);
            ReportHotkeyWarnings(_hotkeys.ApplyAvailableSettings(_settings.Hotkeys));
        }
        catch (Exception exception)
        {
            _log?.WriteError("hotkey-startup", exception);
            _tray?.ShowMessage("快捷键未生效", "请打开设置 → 快捷键检查组合，其他功能仍可从菜单打开。");
        }
    }

    private void SetHotkeyCaptureActive(bool active)
    {
        if (_isExiting || _hotkeys is null) return;
        ReportHotkeyWarnings(_hotkeys.SetCaptureActive(active));
    }

    private void ReportHotkeyWarnings(IReadOnlyList<string> warnings)
    {
        if (warnings.Count > 0) _tray?.ShowMessage("部分快捷键未生效", string.Join("\n", warnings) + "\n请在设置 → 快捷键中修改。");
    }

    /// <summary>功能快捷键打开对应视图；文件搜索和桌面文件夹列表独立显示，AI 消耗切换收起／展开。</summary>
    internal void OpenShortcutFeature(string feature)
    {
        if (_isExiting || _isSessionLocked || _isPowerSuspended) return;
        try
        {
            if (feature == "ai-usage") { SetAiUsageVisible(!_settings.IsAiUsageVisible); return; }
            if (feature is "notes" or "todos" or "reminders") ChangeFeatureView(feature, true);
            else OpenFeature(feature);
        }
        catch (Exception exception) { ShowError(exception, "打开快捷功能"); }
    }

    internal static string ResolveFeatureWindowKey(string feature, AppSettings settings, bool? compactOverride = null) =>
        feature is "notes" or "todos" or "reminders" && (compactOverride ?? settings.UsesCompactView(feature))
            ? "compact-" + feature : feature;

    private void ChangeFeatureView(string feature, bool compact)
    {
        if (_settings.UsesCompactView(feature) != compact) SaveSettings(_settings.WithCompactView(feature, compact));
        OpenFeature(feature, compact);
    }

    private void HideOtherFeatureView(string feature, Window visibleWindow)
    {
        if (feature is not ("notes" or "todos" or "reminders")) return;
        foreach (string key in new[] { feature, "compact-" + feature })
            if (_windowDictionary.TryGetValue(key, out Window? other) && !ReferenceEquals(other, visibleWindow)) other.Hide();
    }

    #endregion

    #region 提醒与声音

    private void StartScheduler()
    {
        int generation = ++_schedulerGeneration;
        _scheduler = new ReminderScheduler(_store);
        _scheduler.Due += occurrences => Dispatcher.BeginInvoke(() =>
        {
            if (generation == _schedulerGeneration) ShowDueReminders(occurrences);
        });
        _scheduler.Error += exception => Dispatcher.BeginInvoke(() =>
        {
            if (generation == _schedulerGeneration) ReportSchedulerError(exception);
        });
        _scheduler.Start();
    }

    private void OpenReminderForTodo(string todoId)
    {
        OpenFeature("reminders", false);
        ((RemindersWindow)_windowDictionary["reminders"]).ShowNewReminder(todoId);
    }

    private void OpenPendingReminders()
    {
        OpenFeature("reminders", false);
        ((RemindersWindow)_windowDictionary["reminders"]).ShowPendingOccurrences();
    }

    private void OnDataChanged() => Dispatcher.BeginInvoke(() =>
    {
        if (_isExiting || _isRestoring) return;
        UpdateAiUsageSettings();
        try
        {
            IReadOnlyList<ReminderOccurrence> pending = _store.LoadPendingOccurrences();
            _tray?.UpdatePending(pending.Count);
            if (_notification is not null) UpdateNotification(_store.LoadPendingOccurrences(DateTimeOffset.UtcNow));
        }
        catch (Exception exception) { ReportSchedulerError(exception); }
    });

    private async void ShowDueReminders(IReadOnlyList<ReminderOccurrence> occurrences)
    {
        if (_isExiting || _isRestoring || occurrences.Count == 0) return;
        try
        {
            IReadOnlyList<ReminderOccurrence> pending = _store.LoadPendingOccurrences(DateTimeOffset.UtcNow);
            _tray?.UpdatePending(_store.LoadPendingOccurrences().Count);
            if (pending.Count == 0 || _settings.DoNotDisturb) return;
            if (!occurrences.Any(delivery => pending.Any(current => current.Id == delivery.Id
                && current.SnoozedUntilUtc == delivery.SnoozedUntilUtc && current.MissedCount == delivery.MissedCount))) return;
            bool showInHome = _homeReady && _homeFocused;
            _welcome?.Close();
            if (!showInHome && _notification is null)
            {
                _notification = new NotificationWindow();
                _notification.Closed += (_, _) => _notification = null;
                UpdateNotification(pending);
                _notification.Show();
            }
            else if (!showInHome) UpdateNotification(pending);
            foreach (ReminderOccurrence occurrence in pending) _store.MarkDisplayed(occurrence.Id);
            if (!showInHome) _pet?.PlayState("reminder", 8, 4);
            string status = await _sound!.PlayAsync("reminder", _settings);
            if (status.Contains("失败", StringComparison.Ordinal) || status.Contains("输出", StringComparison.Ordinal) && !status.Contains("结束", StringComparison.Ordinal))
                _tray?.ShowMessage("提醒音未能播放", "事项仍保留在提醒卡中。" + status);
        }
        catch (Exception exception) { ReportSchedulerError(exception); }
    }

    private void UpdateNotification(IReadOnlyList<ReminderOccurrence> pending)
    {
        _notification?.ShowOccurrences(pending, id => RunReminderAction(() => _store.Acknowledge(id)),
            id => RunReminderAction(() => _store.Snooze(id, DateTimeOffset.UtcNow.AddMinutes(10))), OpenPendingReminders);
    }

    private void RunReminderAction(Action action)
    {
        try { action(); UpdateNotification(_store.LoadPendingOccurrences(DateTimeOffset.UtcNow)); }
        catch (Exception exception) { ShowError(exception, "更新提醒"); }
    }

    private void ReportSchedulerError(Exception exception)
    {
        if (_isExiting) return;
        _log?.WriteError("reminder-check", exception);
        string code = exception.GetType().Name + exception.HResult;
        if (_lastSchedulerError != code)
        {
            _lastSchedulerError = code;
            _tray?.ShowMessage("提醒检查失败", "当前提醒投递可能延迟，数据未清空。请检查磁盘空间与数据权限，并重启重试。");
        }
    }

    private async void PlayFirstWelcome()
    {
        if (_sound is null) return;
        try
        {
            string status = await _sound.PlayAsync("welcome", _settings, true);
            if (status.Contains("播放已结束", StringComparison.Ordinal)) SaveSettings(_settings with { HasPlayedWelcome = true });
            if (_notification is not null || _isExiting) return;
            _welcome?.Close();
            _welcome = new NotificationWindow();
            _welcome.ShowWelcome(status, PlayFirstWelcome, () => { _welcome?.Close(); OpenFeature("settings"); });
            _welcome.Closed += (_, _) => _welcome = null;
            _welcome.Show();
        }
        catch (Exception exception) { ShowError(exception, "欢迎音"); }
    }

    private async void CelebrateCompletion()
    {
        _pet?.PlayState("happy", 5, 2);
        try { if (_sound is not null) await _sound.PlayAsync("complete", _settings); }
        catch (Exception exception) { _log?.WriteError("completion-sound", exception); }
    }

    #endregion

    #region 恢复与退出

    private void RefreshInstalledStartupPath()
    {
        string localDirectory = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!CanRefreshInstalledStartupPath(_store.DataDirectory, AppContext.BaseDirectory, localDirectory)) return;
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true);
            if (key?.GetValue("Tuantuan") is string && Environment.ProcessPath is { } executable)
                key.SetValue("Tuantuan", "\"" + executable + "\"");
        }
        catch (Exception exception)
        {
            _log?.WriteError("startup-path-refresh", exception);
            _tray?.ShowMessage("开机启动路径未更新", "请在设置中关闭并重新开启“登录 Windows 后启动团团”。");
        }
    }

    internal static bool CanRefreshInstalledStartupPath(string dataDirectory, string applicationDirectory, string localDirectory) =>
        string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(dataDirectory)),
            Path.GetFullPath(Path.Combine(localDirectory, "Tuantuan")), StringComparison.OrdinalIgnoreCase)
        && string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(applicationDirectory)),
            Path.GetFullPath(Path.Combine(localDirectory, "Programs", "Tuantuan")), StringComparison.OrdinalIgnoreCase);

    private void RequestInstallUpdate(string installerPath)
    {
        if (_isExiting || _isConfirmingExit || _isRestoring) return;
        try
        {
            if (_homeProcess is { HasExited: false })
                throw new InvalidOperationException("请先退出家园，再安装更新，以便保存家园内容并释放程序文件。");
            string fullPath = Path.GetFullPath(installerPath);
            string cacheDirectory = Path.Combine(_store.DataDirectory, "updates");
            if (!string.Equals(Path.GetDirectoryName(fullPath), cacheDirectory, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(Path.GetExtension(fullPath), ".exe", StringComparison.OrdinalIgnoreCase) || !File.Exists(fullPath))
                throw new InvalidOperationException("更新安装包不在已验证的下载目录中，请重新下载。");
            CloseRadialMenu();
            // Close 会触发各编辑器保存草稿；任何一个拒绝关闭时均不能启动安装器。
            if (!TryCloseFeatureWindows(_windowDictionary.Values.ToArray())) return;
            using Process? installer = Process.Start(new ProcessStartInfo(fullPath) { UseShellExecute = true });
            if (installer is null) throw new InvalidOperationException("未能启动更新安装程序，请重试。");
            Shutdown();
        }
        catch (Exception exception) { ShowError(exception, "安装更新"); }
    }

    /// <summary>逐个保存并关闭编辑器；保存失败取消关闭时，阻止退出或安装更新。</summary>
    internal static bool TryCloseFeatureWindows(IReadOnlyList<Window> windowList)
    {
        foreach (Window window in windowList)
        {
            bool hasClosed = false;
            EventHandler onClosed = (_, _) => hasClosed = true;
            window.Closed += onClosed;
            try { window.Close(); }
            finally { window.Closed -= onClosed; }
            if (!hasClosed) return false;
        }
        return true;
    }

    private void RestoreBackup(string path)
    {
        if (_fileAssistant?.Tasks.Any(task => !task.IsFinished) == true)
            throw new InvalidOperationException("文件后台任务仍在运行。请先在文件工作台暂停监控并取消任务，完成后再恢复备份。");
        // 先让所有编辑器保存/拒绝关闭，避免恢复后旧草稿再次覆盖新库。
        foreach (Window window in _windowDictionary.Where(pair => pair.Key != "settings").Select(pair => pair.Value).ToArray())
        {
            window.Close();
            if (_windowDictionary.Values.Contains(window)) throw new InvalidOperationException("某张卡片未能保存，恢复已取消。");
        }
        _isRestoring = true;
        _schedulerGeneration++;
        try
        {
            _scheduler?.Dispose();
            _notification?.Close();
            _fileQuickSearchWindow?.Close();
            StopDesktopFolders();
            _fileAssistant?.Dispose();
            _fileAssistant = null;
            string backup = _store.RestoreBackup(path);
            _settings = _store.GetSetting("desktop", new AppSettings());
            _settings = _settings with
            {
                SystemSkinId = SystemSkin.NormalizeId(_settings.SystemSkinId),
                PetAppearanceId = _appearanceCatalog?.Resolve(_settings.PetAppearanceId).Id ?? PetAppearanceCatalog.DefaultId,
                Hotkeys = _settings.Hotkeys ?? new HotkeySettings(),
                AiUsageDisplayMode = Enum.IsDefined(_settings.AiUsageDisplayMode) ? _settings.AiUsageDisplayMode : AiUsageDisplayMode.Details
            };
            SystemSkin.Apply(this, _settings.SystemSkinId);
            _pet?.ApplySettings(_settings);
            _aiUsageWindow?.ApplySettings(_settings);
            UpdateAiUsageSettings();
            if (_windowDictionary.TryGetValue("settings", out Window? settingsWindow)) settingsWindow.Close();
            InitializeHotkeys();
            CompanionDialog.ShowInfo(FindDialogOwner(), "恢复完成", "备份中的内容已恢复。\n\n恢复前的数据已另存到：\n" + backup);
        }
        finally
        {
            _isRestoring = false;
            _ = FileAssistant;
            StartDesktopFolders();
            StartScheduler();
        }
    }

    private void RequestExit()
    {
        if (_isExiting || _isConfirmingExit) return;
        int pendingCount;
        try { pendingCount = _store.LoadPendingOccurrences().Count; }
        catch (Exception exception) { ShowError(exception, "读取未确认提醒"); return; }
        bool hasConfirmed;
        _isConfirmingExit = true;
        try
        {
            CloseRadialMenu();
            hasConfirmed = CompanionDialog.Confirm(FindDialogOwner(), "退出团团", $"退出后无法准时提醒，下次启动会检查遗漏。\n\n当前有 {pendingCount} 条未确认提醒。", "退出团团", "继续陪伴");
        }
        finally { _isConfirmingExit = false; }
        if (!hasConfirmed) return;
        if (!TryCloseFeatureWindows(_windowDictionary.Values.ToArray())) return;
        Shutdown();
    }

    private void OnSessionEnding(object sender, SessionEndingCancelEventArgs e)
    {
        foreach (Window window in _windowDictionary.Values.ToArray())
        {
            window.Close();
            if (_windowDictionary.Values.Contains(window)) e.Cancel = true;
        }
    }

    private void ReportUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        _log?.WriteError("ui-boundary", e.Exception);
        e.Handled = true;
        ShowBoundaryError("操作未完成", "操作发生错误，未标记为成功。请保留当前内容并重试。\n\n" + e.Exception.Message);
    }

    private Window? FindDialogOwner() => _windowDictionary.Values.FirstOrDefault(window => window.IsActive && window.IsVisible)
        ?? _windowDictionary.Values.FirstOrDefault(window => window.IsVisible);

    private void ShowBoundaryError(string title, string message)
    {
        // 主题或对话框自身失效时保留系统提示作为最后边界，避免错误提示递归创建错误提示。
        if (_isShowingBoundaryError)
        {
            ShowSystemError(title, message);
            return;
        }
        _isShowingBoundaryError = true;
        try { CompanionDialog.ShowError(FindDialogOwner(), title, message); }
        catch (Exception exception)
        {
            _log?.WriteError("dialog-boundary", exception);
            ShowSystemError(title, message);
        }
        finally { _isShowingBoundaryError = false; }
    }

    private void ShowSystemError(string title, string message)
    {
        // 系统对话框也会启动嵌套消息循环；期间的新异常已在边界写日志，不再叠加提示框。
        if (_isShowingSystemError) return;
        _isShowingSystemError = true;
        try { MessageBox.Show(message, "团团 · " + title, MessageBoxButton.OK, MessageBoxImage.Error); }
        finally { _isShowingSystemError = false; }
    }

    private static string? GetArgument(string[] args, string key)
    {
        int index = Array.IndexOf(args, key);
        if (index < 0) return null;
        if (index + 1 >= args.Length || string.IsNullOrWhiteSpace(args[index + 1])) throw new ArgumentException(key + " 缺少值。");
        return args[index + 1];
    }

    #endregion
}
