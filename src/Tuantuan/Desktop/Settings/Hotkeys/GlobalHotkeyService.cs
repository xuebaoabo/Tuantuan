using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace Tuantuan.Desktop;

/// <summary>在桌宠所属 UI 线程注册全局快捷键；保存失败恢复原绑定，录入期间暂时释放系统注册。</summary>
internal sealed class GlobalHotkeyService : IDisposable
{
    internal const uint NoRepeatModifier = 0x4000;
    private const int HotkeyMessage = 0x0312;
    private readonly IHotkeyRegistration _registration;
    private readonly Action<string> _dispatch;
    private readonly Action<Exception>? _reportError;
    private readonly HwndSource? _source;
    private readonly int _ownerThreadId = Environment.CurrentManagedThreadId;
    private readonly Dictionary<int, HotkeyBinding> _registeredDictionaryById = new();
    private IReadOnlyList<HotkeyBinding> _desiredBindings = Array.Empty<HotkeyBinding>();
    private bool _isCaptureActive;
    private bool _isDisposed;

    /// <summary>借用已显示桌宠的 HWND；本实例仅移除自己的消息钩子，不释放窗口。</summary>
    internal GlobalHotkeyService(Window window, Action<string> dispatch, Action<Exception>? reportError = null)
    {
        window.Dispatcher.VerifyAccess();
        nint handle = new WindowInteropHelper(window).Handle;
        if (handle == 0 || HwndSource.FromHwnd(handle) is not HwndSource source)
            throw new InvalidOperationException("请先显示团团，再启用全局快捷键。");
        _registration = new NativeHotkeyRegistration(handle);
        _dispatch = dispatch;
        _reportError = reportError;
        _source = source;
        _source.AddHook(ReceiveWindowMessage);
    }

    /// <summary>隔离注册边界供测试使用，不建立窗口或占用真实系统快捷键。</summary>
    internal GlobalHotkeyService(IHotkeyRegistration registration, Action<string> dispatch, Action<Exception>? reportError = null)
    {
        _registration = registration;
        _dispatch = dispatch;
        _reportError = reportError;
    }

    /// <summary>先校验并尝试新绑定；任一注册失败时恢复原有效绑定并抛出可显示的异常。</summary>
    internal void ApplySettings(HotkeySettings settings)
    {
        VerifyAccess();
        ObjectDisposedException.ThrowIf(_isDisposed, this);
        IReadOnlyList<HotkeyBinding> bindings = settings.ParseBindings();
        if (!_isCaptureActive && bindings.SequenceEqual(_desiredBindings)
            && _registeredDictionaryById.Count == bindings.Count) return;
        HotkeyBinding[] previousBindingArray = _registeredDictionaryById.Values.ToArray();
        UnregisterAll();
        IReadOnlyList<string> errors = RegisterAvailable(bindings);
        if (errors.Count != 0)
        {
            UnregisterAll();
            IReadOnlyList<string> restorationErrors = _isCaptureActive ? Array.Empty<string>() : RegisterAvailable(previousBindingArray);
            string message = string.Join("\n", errors);
            if (restorationErrors.Count != 0)
                message += "\n原快捷键也被占用，请重新设置：\n" + string.Join("\n", restorationErrors);
            throw new InvalidOperationException(message);
        }
        _desiredBindings = bindings;
        // 录入控件尚未失去焦点时也探测冲突，但成功后继续保持暂停状态。
        if (_isCaptureActive) UnregisterAll();
    }

    /// <summary>启动或恢复配置时启用所有可用组合，保留有冲突组合的配置并返回提示。</summary>
    internal IReadOnlyList<string> ApplyAvailableSettings(HotkeySettings settings)
    {
        VerifyAccess();
        ObjectDisposedException.ThrowIf(_isDisposed, this);
        IReadOnlyList<HotkeyBinding> bindings;
        var warningList = new List<string>();
        var defaults = new HotkeySettings();
        try { bindings = settings.ParseBindings(); }
        catch (InvalidOperationException) when (settings.FileSearch == defaults.FileSearch || settings.DesktopFolders == defaults.DesktopFolders)
        {
            // 旧配置可能同时占用新默认组合；只暂缓冲突的新默认，不改写原配置或用户自定义组合。
            bool hasDefaultSearch = settings.FileSearch == defaults.FileSearch;
            bool hasDefaultFolders = settings.DesktopFolders == defaults.DesktopFolders;
            HotkeySettings existingSettings = settings with
            {
                FileSearch = hasDefaultSearch ? "" : settings.FileSearch,
                DesktopFolders = hasDefaultFolders ? "" : settings.DesktopFolders
            };
            List<HotkeyBinding> bindingList = existingSettings.ParseBindings().ToList();
            foreach (HotkeyBinding binding in defaults.ParseBindings().Where(binding =>
                (binding.Action == "file-search" && hasDefaultSearch) || (binding.Action == "desktop-folders" && hasDefaultFolders)))
            {
                HotkeyBinding? conflict = bindingList.FirstOrDefault(existing => existing.Shortcut == binding.Shortcut);
                if (conflict is null) bindingList.Add(binding);
                else warningList.Add($"{binding.Label}的默认快捷键 {binding.Shortcut} 已用于{conflict.Label}，该默认快捷键暂未启用，原快捷键保留。请在设置 → 快捷键中更换组合。");
            }
            bindings = bindingList.OrderBy(binding => binding.Id).ToArray();
        }
        UnregisterAll();
        _desiredBindings = bindings;
        if (!_isCaptureActive) warningList.AddRange(RegisterAvailable(bindings));
        return warningList;
    }

    /// <summary>录入时释放注册；结束录入后恢复可用绑定并返回冲突提示，不丢弃原配置。</summary>
    internal IReadOnlyList<string> SetCaptureActive(bool active)
    {
        VerifyAccess();
        if (_isDisposed || _isCaptureActive == active) return Array.Empty<string>();
        _isCaptureActive = active;
        if (active)
        {
            UnregisterAll();
            return Array.Empty<string>();
        }
        return RegisterAvailable(_desiredBindings);
    }

    /// <summary>释放本实例注册的组合与消息钩子；可重复调用。</summary>
    public void Dispose()
    {
        VerifyAccess();
        if (_isDisposed) return;
        _isDisposed = true;
        UnregisterAll();
        if (_source is { IsDisposed: false }) _source.RemoveHook(ReceiveWindowMessage);
    }

    /// <summary>只分派当前注册且键值一致的消息，避免旧配置排队消息触发更换后的动作。</summary>
    internal bool DispatchHotkey(int id, nint keyData)
    {
        VerifyAccess();
        if (_isDisposed || _isCaptureActive || !_registeredDictionaryById.TryGetValue(id, out HotkeyBinding? binding)) return false;
        uint packedKeys = unchecked((uint)(long)keyData);
        uint modifiers = packedKeys & 0x000F;
        uint virtualKey = (packedKeys >> 16) & 0xFFFF;
        if (binding.Modifiers != modifiers || binding.VirtualKey != virtualKey) return false;
        try { _dispatch(binding.Action); }
        catch (Exception exception)
        {
            if (_reportError is not null) _reportError(exception);
            else Debug.WriteLine("Global hotkey action failed.");
        }
        return true;
    }

    private IReadOnlyList<string> RegisterAvailable(IReadOnlyList<HotkeyBinding> bindings)
    {
        var errorList = new List<string>();
        foreach (HotkeyBinding binding in bindings)
        {
            if (_registration.Register(binding.Id, binding.Modifiers | NoRepeatModifier, binding.VirtualKey))
                _registeredDictionaryById.Add(binding.Id, binding);
            else errorList.Add($"无法注册{binding.Label}快捷键 {binding.Shortcut}，可能已被其他程序或系统占用。");
        }
        return errorList;
    }

    private void UnregisterAll()
    {
        foreach (int id in _registeredDictionaryById.Keys) _registration.Unregister(id);
        _registeredDictionaryById.Clear();
    }

    private nint ReceiveWindowMessage(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == HotkeyMessage && DispatchHotkey(unchecked((int)(long)wParam), lParam)) handled = true;
        return 0;
    }

    private void VerifyAccess()
    {
        if (Environment.CurrentManagedThreadId != _ownerThreadId)
            throw new InvalidOperationException("全局快捷键必须在团团所属的 UI 线程操作。");
    }

    private sealed class NativeHotkeyRegistration(nint handle) : IHotkeyRegistration
    {
        public bool Register(int id, uint modifiers, uint virtualKey) => RegisterHotKey(handle, id, modifiers, virtualKey);
        public void Unregister(int id)
        {
            if (!UnregisterHotKey(handle, id)) Debug.WriteLine("Global hotkey registration was already unavailable during cleanup.");
        }

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool RegisterHotKey(nint hwnd, int id, uint modifiers, uint virtualKey);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool UnregisterHotKey(nint hwnd, int id);
    }
}

/// <summary>系统注册边界；由服务控制调用线程和注册生命周期。</summary>
internal interface IHotkeyRegistration
{
    bool Register(int id, uint modifiers, uint virtualKey);
    void Unregister(int id);
}
