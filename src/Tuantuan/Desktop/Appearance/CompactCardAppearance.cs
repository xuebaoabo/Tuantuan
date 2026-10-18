namespace Tuantuan.Desktop;

/// <summary>单个桌面小卡片的背景外观；不影响正文透明度或其他功能卡片。</summary>
internal sealed record CompactCardAppearance
{
    internal const double MinimumBackgroundOpacity = 0.15;

    /// <summary>六位 RGB 颜色；空值表示跟随应用主题。</summary>
    public string? BackgroundHex { get; init; }

    /// <summary>背景不透明度，取值 0.15–1；默认保持原有不透明背景。</summary>
    public double BackgroundOpacity { get; init; } = 1;

    /// <summary>兼容缺省或无效的旧设置，规范化颜色并限制背景不透明度。</summary>
    internal CompactCardAppearance Normalize()
    {
        string? color = BackgroundHex?.Trim();
        bool hasValidColor = color is { Length: 7 } && color[0] == '#'
            && color.Skip(1).All(char.IsAsciiHexDigit);
        return this with
        {
            BackgroundHex = hasValidColor ? color!.ToUpperInvariant() : null,
            BackgroundOpacity = double.IsFinite(BackgroundOpacity)
                ? Math.Clamp(BackgroundOpacity, MinimumBackgroundOpacity, 1) : 1
        };
    }
}
