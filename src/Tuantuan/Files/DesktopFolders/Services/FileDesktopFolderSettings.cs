using System.Text.Json;
using Tuantuan.Data;

namespace Tuantuan.Files;

/// <summary>桌面文件夹的显示选择和窗口位置；不读取目录内容，也不改变原文件。</summary>
internal sealed class FileDesktopFolderSettings(DataStore store)
{
    private const string SettingKey = "files.desktop-folders.v1";
    private readonly DataStore _store = store ?? throw new ArgumentNullException(nameof(store));

    /// <summary>读取已启用组件。缺少设置返回空列表，损坏设置向调用方报告，不覆盖原值。</summary>
    public IReadOnlyList<FileDesktopFolderPlacement> Load()
    {
        JsonElement stored = _store.GetSetting(SettingKey, default(JsonElement));
        if (stored.ValueKind == JsonValueKind.Undefined) return [];
        FileDesktopFolderPlacement?[]? placements = stored.Deserialize<FileDesktopFolderPlacement?[]>();
        if (placements is null) throw new InvalidDataException("桌面文件夹设置损坏，请检查或恢复备份。");

        var placementList = new List<FileDesktopFolderPlacement>();
        var nodeKeySet = new HashSet<string>(StringComparer.Ordinal);
        foreach (FileDesktopFolderPlacement? placement in placements)
        {
            if (placement is null || !IsValidPlacement(placement))
                throw new InvalidDataException("桌面文件夹设置包含无效的集合、坐标或显示方式，请检查或恢复备份。");
            if (nodeKeySet.Add(placement.NodeKey)) placementList.Add(placement);
        }
        return placementList;
    }

    /// <summary>保存要显示的集合节点；保留仍选中节点的位置及置顶状态，新增节点采用默认状态。</summary>
    public void SetVisibleNodes(IReadOnlyCollection<string> nodeKeys)
    {
        ArgumentNullException.ThrowIfNull(nodeKeys);
        if (nodeKeys.Any(nodeKey => !IsValidNodeKey(nodeKey)))
            throw new ArgumentException("请选择有效的文件夹或集合。", nameof(nodeKeys));

        IReadOnlyList<FileDesktopFolderPlacement> previous = Load();
        Dictionary<string, FileDesktopFolderPlacement> placementDictionary = previous.ToDictionary(placement => placement.NodeKey, StringComparer.Ordinal);
        FileDesktopFolderPlacement[] placements = nodeKeys.Distinct(StringComparer.Ordinal)
            .Select(nodeKey => placementDictionary.TryGetValue(nodeKey, out FileDesktopFolderPlacement? placement)
                ? placement : new FileDesktopFolderPlacement { NodeKey = nodeKey }).ToArray();
        if (!previous.SequenceEqual(placements)) _store.SetSetting(SettingKey, placements);
    }

    /// <summary>一次应用显示选择和每个集合的显示方式；保留仍启用节点的最新坐标及置顶偏好。</summary>
    public void ApplySelection(IReadOnlyDictionary<string, FileDesktopFolderDisplayMode> selectedModes)
    {
        ArgumentNullException.ThrowIfNull(selectedModes);
        if (selectedModes.Any(selection => !IsValidNodeKey(selection.Key) || !Enum.IsDefined(selection.Value)))
            throw new ArgumentException("请选择有效的文件夹和显示方式。", nameof(selectedModes));

        IReadOnlyList<FileDesktopFolderPlacement> previous = Load();
        Dictionary<string, FileDesktopFolderPlacement> placementDictionary = previous.ToDictionary(placement => placement.NodeKey, StringComparer.Ordinal);
        FileDesktopFolderPlacement[] placements = selectedModes.Select(selection =>
        {
            FileDesktopFolderPlacement placement = placementDictionary.GetValueOrDefault(selection.Key)
                ?? new FileDesktopFolderPlacement { NodeKey = selection.Key };
            return placement with { DisplayMode = selection.Value };
        }).ToArray();
        if (!previous.SequenceEqual(placements)) _store.SetSetting(SettingKey, placements);
    }

    /// <summary>只切换仍启用组件的显示方式；不覆盖其位置或重新启用已移除组件。</summary>
    public void SetDisplayMode(string nodeKey, FileDesktopFolderDisplayMode displayMode)
    {
        if (!IsValidNodeKey(nodeKey)) throw new ArgumentException("请选择有效的文件夹或集合。", nameof(nodeKey));
        if (!Enum.IsDefined(displayMode)) throw new ArgumentOutOfRangeException(nameof(displayMode), "请选择有效的显示方式。");

        FileDesktopFolderPlacement[] placements = Load().ToArray();
        int index = Array.FindIndex(placements, placement => placement.NodeKey == nodeKey);
        if (index < 0 || placements[index].DisplayMode == displayMode) return;
        placements[index] = placements[index] with { DisplayMode = displayMode };
        _store.SetSetting(SettingKey, placements);
    }

    /// <summary>更新仍启用组件的位置和置顶状态；保留最新显示方式，迟到事件不会重新启用已移除组件。</summary>
    public void SavePlacement(FileDesktopFolderPlacement placement)
    {
        ArgumentNullException.ThrowIfNull(placement);
        if (!IsValidPlacement(placement))
            throw new ArgumentException("桌面文件夹的集合、坐标或显示方式无效。", nameof(placement));

        FileDesktopFolderPlacement[] placements = Load().ToArray();
        int index = Array.FindIndex(placements, current => current.NodeKey == placement.NodeKey);
        if (index < 0) return;
        FileDesktopFolderPlacement updated = placement with { DisplayMode = placements[index].DisplayMode };
        if (placements[index] == updated) return;
        placements[index] = updated;
        _store.SetSetting(SettingKey, placements);
    }

    /// <summary>从桌面隐藏一个组件；不删除集合或其中的文件。</summary>
    public void Hide(string nodeKey)
    {
        if (!IsValidNodeKey(nodeKey)) throw new ArgumentException("请选择有效的文件夹或集合。", nameof(nodeKey));
        IReadOnlyList<FileDesktopFolderPlacement> previous = Load();
        FileDesktopFolderPlacement[] placements = previous.Where(placement => placement.NodeKey != nodeKey).ToArray();
        if (placements.Length != previous.Count) _store.SetSetting(SettingKey, placements);
    }

    private static bool IsValidPlacement(FileDesktopFolderPlacement placement) => IsValidNodeKey(placement.NodeKey)
        && Enum.IsDefined(placement.DisplayMode)
        && Enum.IsDefined(placement.DockEdge)
        && (placement.Left is null || double.IsFinite(placement.Left.Value))
        && (placement.Top is null || double.IsFinite(placement.Top.Value));

    private static bool IsValidNodeKey(string? nodeKey)
    {
        if (string.IsNullOrWhiteSpace(nodeKey) || nodeKey != nodeKey.Trim() || nodeKey.Any(char.IsControl)) return false;
        string? prefix = nodeKey.StartsWith("collection:", StringComparison.Ordinal) ? "collection:" : null;
        if (prefix is null && nodeKey.StartsWith("folder-group:", StringComparison.Ordinal)) prefix = "folder-group:";
        return prefix is not null && !string.IsNullOrWhiteSpace(nodeKey[prefix.Length..]);
    }
}

/// <summary>一个已启用桌面文件夹的持久状态；屏幕像素坐标优先，旧 WPF 坐标用于兼容，空坐标表示尚未摆放。</summary>
internal sealed record FileDesktopFolderPlacement
{
    public string NodeKey { get; init; } = "";
    public double? Left { get; init; }
    public double? Top { get; init; }
    /// <summary>物理屏幕像素中的左侧位置，避免切换显示方式后使用父窗口客户区坐标。</summary>
    public int? ScreenLeft { get; init; }
    /// <summary>物理屏幕像素中的顶部位置，保留跨屏和 DPI 切换时的实际桌面位置。</summary>
    public int? ScreenTop { get; init; }
    /// <summary>保留旧版序列化字段；当前悬停展开不恢复此值，组件保存时写入 false。</summary>
    public bool IsExpanded { get; init; }
    public bool IsTopmost { get; init; }
    /// <summary>明确启用后，拖到屏幕工作区边缘时显示可悬停展开的停靠标签。</summary>
    public bool IsEdgeDockingEnabled { get; init; }
    /// <summary>最后一次拖动确定的停靠边缘；None 表示当前自由摆放。</summary>
    public FileDesktopFolderDockEdge DockEdge { get; init; }
    /// <summary>缺少此字段的旧设置采用桌面模式；置顶偏好仅在悬浮模式生效。</summary>
    public FileDesktopFolderDisplayMode DisplayMode { get; init; } = FileDesktopFolderDisplayMode.Desktop;
}

/// <summary>桌面文件夹位于桌面层，或以可置顶的悬浮组件显示。</summary>
internal enum FileDesktopFolderDisplayMode
{
    Desktop = 0,
    Floating = 1
}

/// <summary>桌面文件夹停靠的工作区边缘，数值用于兼容持久化设置。</summary>
internal enum FileDesktopFolderDockEdge
{
    None = 0,
    Left = 1,
    Right = 2,
    Top = 3,
    Bottom = 4
}
