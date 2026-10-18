using System.Text.Json;
using Tuantuan.Data;

namespace Tuantuan.Files;

/// <summary>按桌面文件夹根节点隔离保存卡片页会话；损坏设置会报告失败，不覆盖原值。</summary>
internal sealed class FileDesktopFolderBrowserSettings(DataStore store)
{
    internal const string SettingPrefix = "files.desktop-folder-browser.v1:";
    private readonly DataStore _store = store ?? throw new ArgumentNullException(nameof(store));

    internal DesktopFolderBrowserSession? Load(string nodeKey)
    {
        ValidateNodeKey(nodeKey);
        JsonElement stored = _store.GetSetting(SettingPrefix + nodeKey, default(JsonElement));
        if (stored.ValueKind == JsonValueKind.Undefined) return null;
        DesktopFolderBrowserSession? session = stored.Deserialize<DesktopFolderBrowserSession>();
        if (session is null || !IsValidSession(session))
            throw new InvalidDataException("桌面文件夹浏览记录损坏，请检查或恢复备份。");
        return session;
    }

    internal void Save(string nodeKey, DesktopFolderBrowserSession session)
    {
        ValidateNodeKey(nodeKey);
        ArgumentNullException.ThrowIfNull(session);
        if (!IsValidSession(session)) throw new ArgumentException("桌面文件夹浏览位置或窗口尺寸无效。", nameof(session));
        DesktopFolderBrowserSession? previous = Load(nodeKey);
        string serialized = JsonSerializer.Serialize(session);
        if (previous is not null && JsonSerializer.Serialize(previous) == serialized) return;
        _store.SetSetting(SettingPrefix + nodeKey, session);
    }

    private static bool IsValidSession(DesktopFolderBrowserSession session) => IsValidNodeKey(session.CurrentNodeKey)
        && IsValidCoordinate(session.Left) && IsValidCoordinate(session.Top)
        && IsValidSize(session.Width) && IsValidSize(session.Height)
        && session.AncestorKeys is { Length: <= 128 } && session.AncestorKeys.All(IsValidNodeKey)
        && session.Views is { Count: <= 4096 }
        && session.Views.All(entry => IsValidNodeKey(entry.Key) && entry.Value is not null && IsValidView(entry.Value));

    private static bool IsValidView(DesktopFolderViewSession view) => view.Page is >= 0 and <= 1_000_000
        && view.Search is { Length: <= 8192 }
        && (view.SelectedFileId is null || !string.IsNullOrWhiteSpace(view.SelectedFileId) && view.SelectedFileId.Length <= 512)
        && double.IsFinite(view.ScrollOffset) && view.ScrollOffset is >= 0 and <= 1_000_000_000;

    private static bool IsValidCoordinate(double? value) => value is null || double.IsFinite(value.Value) && Math.Abs(value.Value) <= 1_000_000;
    private static bool IsValidSize(double? value) => value is null || double.IsFinite(value.Value) && value.Value is > 0 and <= 32768;

    private static void ValidateNodeKey(string nodeKey)
    {
        if (!IsValidNodeKey(nodeKey)) throw new ArgumentException("请选择有效的文件夹或集合。", nameof(nodeKey));
    }

    private static bool IsValidNodeKey(string? nodeKey)
    {
        if (string.IsNullOrWhiteSpace(nodeKey) || nodeKey.Length > 8192 || nodeKey != nodeKey.Trim() || nodeKey.Any(char.IsControl)) return false;
        string? prefix = nodeKey.StartsWith("collection:", StringComparison.Ordinal) ? "collection:" : null;
        if (prefix is null && nodeKey.StartsWith("folder-group:", StringComparison.Ordinal)) prefix = "folder-group:";
        return prefix is not null && !string.IsNullOrWhiteSpace(nodeKey[prefix.Length..]);
    }
}

/// <summary>一个根文件夹窗口的位置、正常尺寸及各层浏览状态；坐标和尺寸单位为 WPF DIP。</summary>
internal sealed record DesktopFolderBrowserSession
{
    public string CurrentNodeKey { get; init; } = "";
    public string[] AncestorKeys { get; init; } = [];
    public double? Left { get; init; }
    public double? Top { get; init; }
    public double? Width { get; init; }
    public double? Height { get; init; }
    public bool IsMaximized { get; init; }
    public Dictionary<string, DesktopFolderViewSession> Views { get; init; } = new(StringComparer.Ordinal);
}

/// <summary>单层文件夹的过滤、分页、选中文件和卡片区垂直滚动位置。</summary>
internal sealed record DesktopFolderViewSession
{
    public string Search { get; init; } = "";
    public int Page { get; init; }
    public string? SelectedFileId { get; init; }
    public double ScrollOffset { get; init; }
}
