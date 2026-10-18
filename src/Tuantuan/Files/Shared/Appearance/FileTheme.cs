using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using Tuantuan.Data;

namespace Tuantuan.Files;

/// <summary>文件助手的独立外观状态；窗口只借用设置，主题资源通过弱引用登记。</summary>
internal static class FileTheme
{
    internal const string SettingKey = "files.appearance.v1";
    internal const string ClassicMode = "classic";
    internal const string LightMode = "light";
    internal const string DarkMode = "dark";
    internal const string SystemMode = "system";
    private static readonly object _registrationLock = new();
    private static readonly List<WeakReference<FileThemePalette>> _paletteReferenceList = [];
    private static readonly List<WeakReference<Window>> _windowReferenceList = [];
    private static readonly ConditionalWeakTable<Brush, SourceColor> _sourceColorTable = new();
    private static readonly HashSet<string> _sourceColorSet = new(FileThemeColors.SourceColors, StringComparer.Ordinal);
    private static string _currentMode = ClassicMode;
    private static string _effectiveMode = ClassicMode;
    private static bool _isObservingSystem;

    /// <summary>主题已更新。显式切换在调用线程通知，系统通知转回已登记窗口的 UI 线程。</summary>
    internal static event Action? Changed;

    internal static string CurrentMode => Volatile.Read(ref _currentMode);
    internal static string EffectiveMode => Volatile.Read(ref _effectiveMode);

    /// <summary>系统应用颜色的只读解析器；测试可提供固定结果，无需更改 Windows 设置。</summary>
    internal static Func<bool> SystemUsesLightThemeResolver { get; set; } = ReadSystemUsesLightTheme;

    /// <summary>读入已保存选择，并在窗口存续期间观察 Windows 应用模式。</summary>
    internal static void Attach(Window window, DataStore store)
    {
        ArgumentNullException.ThrowIfNull(window);
        ArgumentNullException.ThrowIfNull(store);
        window.Dispatcher.VerifyAccess();
        if (DesignerProperties.GetIsInDesignMode(window)) return;

        string savedMode = NormalizeMode(store.GetSetting(SettingKey, ClassicMode));
        lock (_registrationLock)
        {
            PruneClosedReferences();
            bool alreadyAttached = _windowReferenceList.Any(reference => reference.TryGetTarget(out Window? target) && ReferenceEquals(target, window));
            if (!alreadyAttached)
            {
                _windowReferenceList.Add(new WeakReference<Window>(window));
                window.Closed += OnWindowClosed;
            }
            if (!_isObservingSystem)
            {
                SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
                _isObservingSystem = true;
            }
        }
        ApplyMode(savedMode);
    }

    /// <summary>验证并立即保存所选样式，再更新已打开的文件窗口与弹出内容。</summary>
    internal static void SetMode(DataStore store, string mode)
    {
        ArgumentNullException.ThrowIfNull(store);
        if (mode is not (ClassicMode or LightMode or DarkMode or SystemMode))
            throw new ArgumentOutOfRangeException(nameof(mode), mode, "不支持的文件界面样式。");
        store.SetSetting(SettingKey, mode);
        ApplyMode(mode);
    }

    /// <summary>仅在跟随系统时更新实际配色，不改变或重复写入用户选择。</summary>
    internal static void RefreshSystemTheme(bool? systemUsesLightTheme = null)
    {
        if (CurrentMode != SystemMode) return;
        string effectiveMode = (systemUsesLightTheme ?? SystemUsesLightThemeResolver()) ? LightMode : DarkMode;
        if (EffectiveMode == effectiveMode) return;
        Volatile.Write(ref _effectiveMode, effectiveMode);
        RefreshRegisteredPalettes();
        Changed?.Invoke();
    }

    /// <summary>得到当前主题色的冻结画刷。原始色值保留在弱表中，供控件转成动态资源引用。</summary>
    internal static SolidColorBrush GetBrush(string originalHex)
    {
        string sourceHex = FileThemeColors.NormalizeHex(originalHex);
        RegisterSourceColor(sourceHex);
        return CreateBrush(sourceHex, FileThemeColors.ResolveColor(sourceHex, EffectiveMode));
    }

    internal static Color GetColor(string originalHex) =>
        FileThemeColors.ResolveColor(FileThemeColors.NormalizeHex(originalHex), EffectiveMode);

    /// <summary>将原始颜色转换为稳定资源键，兼容六位、八位和 WPF 命名颜色。</summary>
    internal static string GetResourceKey(string originalHex)
    {
        string sourceHex = FileThemeColors.NormalizeHex(originalHex);
        RegisterSourceColor(sourceHex);
        return "Files.Color." + sourceHex;
    }

    /// <summary>还原主题画刷的源键；非纯色或透明画刷不参与主题替换。</summary>
    internal static string? GetResourceKey(Brush brush)
    {
        ArgumentNullException.ThrowIfNull(brush);
        if (_sourceColorTable.TryGetValue(brush, out SourceColor? sourceColor))
            return GetResourceKey(sourceColor.Hex);
        if (brush is not SolidColorBrush solidBrush || solidBrush.Color.A == 0) return null;
        return GetResourceKey(solidBrush.Color.ToString());
    }

    internal static SolidColorBrush CreateBrush(string sourceHex, Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        _sourceColorTable.Add(brush, new SourceColor(sourceHex));
        return brush;
    }

    internal static void RegisterPalette(FileThemePalette palette)
    {
        lock (_registrationLock)
        {
            _paletteReferenceList.RemoveAll(reference => !reference.TryGetTarget(out _));
            _paletteReferenceList.Add(new WeakReference<FileThemePalette>(palette));
        }
        palette.ApplyPalette(EffectiveMode);
    }

    internal static string[] GetSourceColors()
    {
        lock (_registrationLock) return _sourceColorSet.ToArray();
    }

    private static string NormalizeMode(string? mode) => mode is ClassicMode or LightMode or DarkMode or SystemMode ? mode : ClassicMode;

    private static void ApplyMode(string mode)
    {
        string effectiveMode = mode;
        if (mode == SystemMode) effectiveMode = SystemUsesLightThemeResolver() ? LightMode : DarkMode;
        if (CurrentMode == mode && EffectiveMode == effectiveMode) return;
        Volatile.Write(ref _currentMode, mode);
        Volatile.Write(ref _effectiveMode, effectiveMode);
        RefreshRegisteredPalettes();
        Changed?.Invoke();
    }

    private static void RegisterSourceColor(string sourceHex)
    {
        bool isNew;
        lock (_registrationLock) isNew = _sourceColorSet.Add(sourceHex);
        if (isNew) RefreshRegisteredPalettes(sourceHex);
    }

    private static void RefreshRegisteredPalettes(string? addedSourceColor = null)
    {
        FileThemePalette[] paletteArray;
        lock (_registrationLock)
        {
            _paletteReferenceList.RemoveAll(reference => !reference.TryGetTarget(out _));
            paletteArray = _paletteReferenceList.Select(reference => reference.TryGetTarget(out FileThemePalette? palette) ? palette : null)
                .OfType<FileThemePalette>().ToArray();
        }
        foreach (FileThemePalette palette in paletteArray)
        {
            Dispatcher dispatcher = palette.OwnerDispatcher;
            if (dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished) continue;
            void ApplyResources()
            {
                if (addedSourceColor is null) palette.ApplyPalette(EffectiveMode);
                else palette.ApplySourceColor(addedSourceColor, EffectiveMode);
            }
            if (dispatcher.CheckAccess()) ApplyResources();
            else dispatcher.InvokeAsync(ApplyResources, DispatcherPriority.DataBind);
        }
    }

    private static void OnWindowClosed(object? sender, EventArgs eventArgs)
    {
        if (sender is not Window closedWindow) return;
        closedWindow.Closed -= OnWindowClosed;
        lock (_registrationLock)
        {
            _windowReferenceList.RemoveAll(reference => !reference.TryGetTarget(out Window? window) || ReferenceEquals(window, closedWindow));
            StopObservingWhenUnused();
        }
    }

    private static void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs eventArgs)
    {
        Window? window;
        lock (_registrationLock)
        {
            PruneClosedReferences();
            StopObservingWhenUnused();
            window = _windowReferenceList.Select(reference => reference.TryGetTarget(out Window? target) ? target : null).FirstOrDefault(target => target is not null);
        }
        if (window is null || CurrentMode != SystemMode) return;
        Dispatcher dispatcher = window.Dispatcher;
        if (dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished) return;
        dispatcher.InvokeAsync(() => RefreshSystemTheme(), DispatcherPriority.DataBind);
    }

    private static void PruneClosedReferences() =>
        _windowReferenceList.RemoveAll(reference => !reference.TryGetTarget(out Window? window) || window.Dispatcher.HasShutdownStarted);

    private static void StopObservingWhenUnused()
    {
        if (_windowReferenceList.Count != 0 || !_isObservingSystem) return;
        SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
        _isObservingSystem = false;
    }

    private static bool ReadSystemUsesLightTheme()
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is not int value || value != 0;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            Trace.TraceWarning("读取文件界面的系统主题失败，暂用极简浅色：{0}", exception.GetType().Name);
            return true;
        }
    }

    private sealed record SourceColor(string Hex);
}
