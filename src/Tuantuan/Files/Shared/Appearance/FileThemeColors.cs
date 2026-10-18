using System.Globalization;
using System.Windows.Media;

namespace Tuantuan.Files;

/// <summary>以原始颜色作为稳定资源标识，保留经典外观并提供极简模式的语义配色。</summary>
internal static class FileThemeColors
{
    // 此清单是界面源文件使用的色值，不在运行时枚举或读取源码。
    internal static readonly string[] SourceColors =
    [
        "00000000", "00FFFFFF", "387A655B", "BFF99B93", "FF000000", "FF1D4ED8", "FF2A5740", "FF2C221E",
        "FF366E52", "FF42332C", "FF478767", "FF5B8DEF", "FF5C3A25", "FF5C4940", "FF5E3820", "FF7A655B",
        "FF7E22CE", "FF8B654D", "FF8C786A", "FF8F3D10", "FF92400E", "FF94631E", "FF9B4614", "FF9B6EF3",
        "FF9C887E", "FF9E8A7C", "FFA16207", "FFA18D7F", "FFA28B7A", "FFA84B15", "FFA94B15", "FFAD9B8F",
        "FFB4A69A", "FFB84038", "FFBA571B", "FFBCA99F", "FFBF5B1D", "FFC45145", "FFC49B7F", "FFC9B5A3",
        "FFD5B18E", "FFD5C7B4", "FFD6574E", "FFD97230", "FFDBEAFE", "FFDDD3C4", "FFDEF0E6", "FFDFF0E5",
        "FFE08A3C", "FFE5CBB7", "FFE6DDD0", "FFE88D4F", "FFE8A57B", "FFEAE0D4", "FFEAE3D9", "FFEEE6DC",
        "FFEEE8DF", "FFF0B289", "FFF1DFD1", "FFF2F8F5", "FFF3E8FF", "FFF3ECE0", "FFF4C49F", "FFF4F0E9",
        "FFF7CBB2", "FFF8EADB", "FFF8FBF9", "FFFAD3B0", "FFFAF6EE", "FFFAF7F0", "FFFBBF24", "FFFCE4E2",
        "FFFCEBD8", "FFFCF7EF", "FFFDEBD9", "FFFDF3F2", "FFFDFBF7", "FFFEF3C7", "FFFEF9F8", "FFFFF3E8",
        "FFFFF7E8", "FFFFF7F0", "FFFFFDF9", "FFFFFFFF"
    ];

    internal static string NormalizeHex(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        string hex = value.Trim().TrimStart('#');
        if (hex.StartsWith("Files.Color.", StringComparison.Ordinal)) hex = hex[12..];
        if (hex.Length == 6) hex = "FF" + hex;
        if (hex.Length == 8 && uint.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out _))
            return hex.ToUpperInvariant();

        Color namedColor = (Color)ColorConverter.ConvertFromString(value);
        return namedColor.ToString(CultureInfo.InvariantCulture)[1..];
    }

    internal static Color ResolveColor(string sourceHex, string effectiveMode)
    {
        Color source = ParseColor(sourceHex);
        if (effectiveMode == FileTheme.ClassicMode || source.A == 0) return source;
        bool isDark = effectiveMode == FileTheme.DarkMode;
        string rgb = sourceHex[2..];
        string? mappedHex = rgb switch
        {
            "FFFFFF" or "FFFDF9" => isDark ? "202A38" : "FFFFFF",
            "FDFBF7" => isDark ? "171F2B" : "F7F8FA",
            "FAF6EE" or "FAF7F0" or "FCF7EF" => isDark ? "1B2533" : "F0F2F5",
            "F4F0E9" or "F3ECE0" => isDark ? "293545" : "EBEEF2",
            "000000" or "2C221E" or "42332C" => isDark ? "E8EDF5" : "202B3C",
            "5C3A25" or "5C4940" or "5E3820" => isDark ? "D3DCE9" : "374458",
            "7A655B" or "8C786A" => isDark ? "BAC6D7" : "5C687A",
            "9C887E" or "9E8A7C" or "A18D7F" or "A28B7A" or "AD9B8F" => isDark ? "A2B0C4" : "68758A",
            "B4A69A" or "BCA99F" => isDark ? "8E9DB3" : "7C8899",
            "E6DDD0" or "EAE3D9" or "EAE0D4" or "EEE6DC" or "EEE8DF" => isDark ? "354355" : "DEE3EA",
            "DDD3C4" or "D5C7B4" or "C9B5A3" => isDark ? "495B73" : "C4CEDB",
            "BA571B" => isDark ? "2E6FC8" : "2563EB",
            "A84B15" => isDark ? "245DAE" : "1D4ED8",
            "8F3D10" => isDark ? "1E4F98" : "1E40AF",
            "D97230" or "E08A3C" => isDark ? "2E6FC8" : "2563EB",
            "BF5B1D" or "9B4614" or "A94B15" => isDark ? "8BB9FF" : "1D4ED8",
            "E88D4F" => isDark ? "6EA8F7" : "3B82F6",
            "E5CBB7" or "D5B18E" or "F4C49F" or "C49B7F" => isDark ? "456184" : "BDCEE6",
            "F1DFD1" => isDark ? "2C3A4F" : "E7ECF3",
            "8B654D" => isDark ? "A9B8CB" : "66758A",
            "FDEBD9" or "FCEBD8" or "F8EADB" or "FFF3E8" or "FFF7F0" => isDark ? "263E5E" : "EAF1FD",
            "FAD3B0" => isDark ? "355D8E" : "BDDAFE",
            "2A5740" or "366E52" => isDark ? "8ED9B5" : "256247",
            "478767" => isDark ? "8ED9B5" : "3F8062",
            "DEF0E6" or "DFF0E5" => isDark ? "24443A" : "E6F1EA",
            "F2F8F5" or "F8FBF9" => isDark ? "1F342F" : "F0F6F2",
            "B84038" or "C45145" => isDark ? "F59E98" : "AF3E37",
            "D6574E" => isDark ? "BC4C46" : "C44840",
            "FCE4E2" => isDark ? "472D32" : "F8E6E5",
            "FDF3F2" or "FEF9F8" => isDark ? "36292F" : "FBF1F0",
            "92400E" or "94631E" or "A16207" => isDark ? "E9C280" : "8A5C18",
            "FFF7E8" or "FEF3C7" => isDark ? "3D3425" : "FBF3E2",
            "FBBF24" => isDark ? "F3C552" : "B47808",
            "1D4ED8" or "5B8DEF" => isDark ? "91B7F5" : "315FC7",
            "DBEAFE" => isDark ? "293E5B" : "E8EFFB",
            "7E22CE" or "9B6EF3" => isDark ? "C6A0F4" : "8044B4",
            "F3E8FF" => isDark ? "382D49" : "F0EAF7",
            _ => null
        };

        Color mapped = mappedHex is null ? ResolveFallbackColor(source, isDark) : ParseColor("FF" + mappedHex);
        mapped.A = source.A;
        return mapped;
    }

    private static Color ParseColor(string hex) => Color.FromArgb(
        byte.Parse(hex.AsSpan(0, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture),
        byte.Parse(hex.AsSpan(2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture),
        byte.Parse(hex.AsSpan(4, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture),
        byte.Parse(hex.AsSpan(6, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture));

    private static Color ResolveFallbackColor(Color source, bool isDark)
    {
        double luminance = .2126 * source.R + .7152 * source.G + .0722 * source.B;
        if (luminance > 210) return ParseColor(isDark ? "FF2A3545" : "FFEDF0F4");
        if (!isDark) return source;
        if (luminance < 145)
        {
            // 用户集合颜色也能在深色面板上辨认，同时保持原来的色相。
            return Color.FromRgb((byte)(source.R * .55 + 255 * .45), (byte)(source.G * .55 + 255 * .45), (byte)(source.B * .55 + 255 * .45));
        }
        return source;
    }
}
