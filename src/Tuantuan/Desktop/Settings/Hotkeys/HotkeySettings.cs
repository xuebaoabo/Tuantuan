using System.Globalization;
using System.Windows.Input;

namespace Tuantuan.Desktop;

/// <summary>团团的全局快捷键；空字符串表示禁用，保存时统一修饰键顺序并检查重复。</summary>
internal sealed record HotkeySettings
{
    public string Notes { get; init; } = "Ctrl+Alt+1";
    public string Todos { get; init; } = "Ctrl+Alt+2";
    public string Reminders { get; init; } = "Ctrl+Alt+3";
    public string AiUsage { get; init; } = "Ctrl+Alt+4";
    public string FileSearch { get; init; } = "Ctrl+Alt+F";
    public string DesktopFolders { get; init; } = "Ctrl+Alt+D";

    /// <summary>检查组合格式、保留键和同一设置中的重复快捷键；不占用系统快捷键。</summary>
    internal void Validate() => _ = Normalize();

    /// <summary>返回可保存的规范形式；无效组合或重复组合抛出可显示的异常。</summary>
    internal HotkeySettings Normalize()
    {
        string notes = NormalizeShortcut(Notes, "备忘");
        string todos = NormalizeShortcut(Todos, "待办");
        string reminders = NormalizeShortcut(Reminders, "提醒");
        string aiUsage = NormalizeShortcut(AiUsage, "AI 消耗卡片");
        string fileSearch = NormalizeShortcut(FileSearch, "文件快速搜索");
        string desktopFolders = NormalizeShortcut(DesktopFolders, "桌面文件夹");
        var labelDictionaryByShortcut = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach ((string shortcut, string label) in new[]
        {
            (notes, "备忘"), (todos, "待办"), (reminders, "提醒"), (aiUsage, "AI 消耗卡片"),
            (fileSearch, "文件快速搜索"), (desktopFolders, "桌面文件夹")
        })
        {
            if (shortcut.Length == 0) continue;
            if (labelDictionaryByShortcut.TryGetValue(shortcut, out string? previousLabel))
                throw new InvalidOperationException($"{previousLabel}和{label}使用了相同快捷键 {shortcut}，请更换其中一个。");
            labelDictionaryByShortcut.Add(shortcut, label);
        }
        return this with
        {
            Notes = notes, Todos = todos, Reminders = reminders, AiUsage = aiUsage,
            FileSearch = fileSearch, DesktopFolders = desktopFolders
        };
    }

    /// <summary>将按键事件转换为支持的组合；纯修饰键、未修饰的按键和保留键返回 false。</summary>
    internal static bool TryCapture(KeyEventArgs args, out string shortcut)
    {
        Key key = args.Key switch
        {
            Key.System => args.SystemKey,
            Key.ImeProcessed => args.ImeProcessedKey,
            Key.DeadCharProcessed => args.DeadCharProcessedKey,
            _ => args.Key
        };
        return TryCapture(key, args.KeyboardDevice.Modifiers, out shortcut);
    }

    /// <summary>从键和修饰键生成组合，便于复用和不依赖真实键盘状态的验证。</summary>
    internal static bool TryCapture(Key key, ModifierKeys modifiers, out string shortcut)
    {
        shortcut = "";
        if (!HasSupportedModifiers(modifiers) || !TryGetKeyName(key, out string keyName)) return false;
        shortcut = FormatShortcut(modifiers, keyName);
        return true;
    }

    internal IReadOnlyList<HotkeyBinding> ParseBindings()
    {
        HotkeySettings normalized = Normalize();
        var bindingList = new List<HotkeyBinding>();
        foreach ((int id, string action, string label, string shortcut) in new[]
        {
            (0x5410, "notes", "备忘", normalized.Notes),
            (0x5411, "todos", "待办", normalized.Todos),
            (0x5412, "reminders", "提醒", normalized.Reminders),
            (0x5413, "ai-usage", "AI 消耗卡片", normalized.AiUsage),
            (0x5414, "file-search", "文件快速搜索", normalized.FileSearch),
            (0x5415, "desktop-folders", "桌面文件夹", normalized.DesktopFolders)
        })
        {
            if (shortcut.Length == 0) continue;
            _ = TryParseShortcut(shortcut, out ModifierKeys modifiers, out Key key);
            bindingList.Add(new HotkeyBinding(id, action, label, shortcut, (uint)modifiers,
                checked((uint)KeyInterop.VirtualKeyFromKey(key))));
        }
        return bindingList;
    }

    private static string NormalizeShortcut(string? shortcut, string label)
    {
        if (string.IsNullOrWhiteSpace(shortcut)) return "";
        if (!TryParseShortcut(shortcut, out ModifierKeys modifiers, out Key key)
            || !TryGetKeyName(key, out string keyName))
            throw new InvalidOperationException($"{label}快捷键无效。请组合 Ctrl、Alt 或 Win 与字母、数字、功能键或导航键；F12 为系统保留键。");
        return FormatShortcut(modifiers, keyName);
    }

    private static bool TryParseShortcut(string shortcut, out ModifierKeys modifiers, out Key key)
    {
        modifiers = ModifierKeys.None;
        key = Key.None;
        if (shortcut.Length > 100) return false;
        string[] partArray = shortcut.Split('+', StringSplitOptions.TrimEntries);
        if (partArray.Length is < 2 or > 5) return false;
        foreach (string part in partArray[..^1])
        {
            ModifierKeys modifier = part.ToUpperInvariant() switch
            {
                "CTRL" or "CONTROL" => ModifierKeys.Control,
                "ALT" => ModifierKeys.Alt,
                "SHIFT" => ModifierKeys.Shift,
                "WIN" or "WINDOWS" => ModifierKeys.Windows,
                _ => ModifierKeys.None
            };
            if (modifier == ModifierKeys.None || (modifiers & modifier) != 0) return false;
            modifiers |= modifier;
        }
        return HasSupportedModifiers(modifiers) && TryParseKeyName(partArray[^1], out key);
    }

    private static bool HasSupportedModifiers(ModifierKeys modifiers) =>
        (modifiers & ~(ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Shift | ModifierKeys.Windows)) == 0
        && (modifiers & (ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Windows)) != 0;

    private static string FormatShortcut(ModifierKeys modifiers, string keyName)
    {
        var partList = new List<string>();
        if ((modifiers & ModifierKeys.Control) != 0) partList.Add("Ctrl");
        if ((modifiers & ModifierKeys.Alt) != 0) partList.Add("Alt");
        if ((modifiers & ModifierKeys.Shift) != 0) partList.Add("Shift");
        if ((modifiers & ModifierKeys.Windows) != 0) partList.Add("Win");
        partList.Add(keyName);
        return string.Join('+', partList);
    }

    private static bool TryParseKeyName(string keyName, out Key key)
    {
        string normalized = keyName.ToUpperInvariant();
        if (normalized.Length == 1 && normalized[0] is >= 'A' and <= 'Z')
            key = Key.A + (normalized[0] - 'A');
        else if (normalized.Length == 1 && normalized[0] is >= '0' and <= '9')
            key = Key.D0 + (normalized[0] - '0');
        else if (normalized.StartsWith('F') && int.TryParse(normalized.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out int function)
            && function is >= 1 and <= 24 && function != 12)
            key = Key.F1 + function - 1;
        else if (normalized.Length == 7 && normalized.StartsWith("NUMPAD", StringComparison.Ordinal) && normalized[6] is >= '0' and <= '9')
            key = Key.NumPad0 + (normalized[6] - '0');
        else
            key = normalized switch
            {
                "SPACE" => Key.Space, "TAB" => Key.Tab, "ENTER" or "RETURN" => Key.Enter,
                "ESCAPE" or "ESC" => Key.Escape, "BACKSPACE" => Key.Back, "DELETE" => Key.Delete,
                "INSERT" => Key.Insert, "HOME" => Key.Home, "END" => Key.End, "PAGEUP" => Key.PageUp,
                "PAGEDOWN" => Key.PageDown, "UP" => Key.Up, "DOWN" => Key.Down, "LEFT" => Key.Left,
                "RIGHT" => Key.Right, _ => Key.None
            };
        return TryGetKeyName(key, out _);
    }

    private static bool TryGetKeyName(Key key, out string keyName)
    {
        if (key is >= Key.A and <= Key.Z) keyName = ((char)('A' + key - Key.A)).ToString();
        else if (key is >= Key.D0 and <= Key.D9) keyName = ((char)('0' + key - Key.D0)).ToString();
        else if (key is >= Key.NumPad0 and <= Key.NumPad9) keyName = "NumPad" + (key - Key.NumPad0);
        else if (key is >= Key.F1 and <= Key.F24 && key != Key.F12) keyName = "F" + (key - Key.F1 + 1);
        else
            keyName = key switch
            {
                Key.Space => "Space", Key.Tab => "Tab", Key.Enter => "Enter", Key.Escape => "Escape",
                Key.Back => "Backspace", Key.Delete => "Delete", Key.Insert => "Insert", Key.Home => "Home",
                Key.End => "End", Key.PageUp => "PageUp", Key.PageDown => "PageDown", Key.Up => "Up",
                Key.Down => "Down", Key.Left => "Left", Key.Right => "Right", _ => ""
            };
        return keyName.Length != 0;
    }
}

/// <summary>已验证的组合与固定动作标识；修饰位与 Windows MOD_* 位一致，不含 MOD_NOREPEAT。</summary>
internal sealed record HotkeyBinding(int Id, string Action, string Label, string Shortcut, uint Modifiers, uint VirtualKey);
