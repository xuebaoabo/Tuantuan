namespace Tuantuan.Desktop;

internal enum AiUsageDisplayMode { Details, Flow }

/// <summary>用户可见的离线设置；桌宠位置保存为物理屏幕像素。</summary>
internal sealed record AppSettings
{
    /// <summary>浅色、深色或跟随系统的模式标识，与宠物形象独立保存。</summary>
    public string SystemSkinId { get; init; } = SystemSkin.DefaultId;

    /// <summary>已导入的宠物形象标识；旧设置继续使用默认团团。</summary>
    public string PetAppearanceId { get; init; } = "default";

    public double PetSize { get; init; } = 140;
    public int? PetX { get; init; }
    public int? PetY { get; init; }
    public bool IsTopmost { get; init; } = true;
    public bool HasAnimation { get; init; } = true;
    public bool IsMuted { get; init; }
    public double Volume { get; init; } = 0.35;
    public bool DoNotDisturb { get; init; }
    public bool HasPlayedWelcome { get; init; }

    /// <summary>记住消耗卡片的展开状态；临时轮盘避让不改变此设置。</summary>
    public bool IsAiUsageVisible { get; init; } = true;

    /// <summary>AI 消耗可显示普通卡片或类似流量监视器的紧凑悬浮窗；保留既有模式值。</summary>
    public AiUsageDisplayMode AiUsageDisplayMode { get; init; } = AiUsageDisplayMode.Details;

    /// <summary>全局快捷键配置，空字符串表示停用对应动作。</summary>
    public HotkeySettings Hotkeys { get; init; } = new();

    public bool UseCompactNotes { get; init; }
    public bool UseCompactTodos { get; init; }
    public bool UseCompactReminders { get; init; }

    internal bool UsesCompactView(string feature) => feature switch
    {
        "notes" => UseCompactNotes,
        "todos" => UseCompactTodos,
        "reminders" => UseCompactReminders,
        _ => false
    };

    internal AppSettings WithCompactView(string feature, bool compact) => feature switch
    {
        "notes" => this with { UseCompactNotes = compact },
        "todos" => this with { UseCompactTodos = compact },
        "reminders" => this with { UseCompactReminders = compact },
        _ => throw new ArgumentException("此功能不支持简洁视图。", nameof(feature))
    };
}
