using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;

namespace Tuantuan.Files;

/// <summary>文件界面可独立加载的主题资源；构造时不访问设置、注册表或运行时服务。</summary>
public sealed class FileThemePalette : ResourceDictionary
{
    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;

    /// <summary>建立当前配色。独立 XAML 设计器默认使用原有暖色样式。</summary>
    public FileThemePalette() => FileTheme.RegisterPalette(this);

    internal Dispatcher OwnerDispatcher => _dispatcher;

    internal void ApplyPalette(string effectiveMode)
    {
        _dispatcher.VerifyAccess();
        bool isClassic = effectiveMode == FileTheme.ClassicMode;
        foreach (string sourceHex in FileTheme.GetSourceColors())
            ApplySourceColor(sourceHex, effectiveMode);

        // 半径保留独立资源，使设计器和运行时模板使用同一组可编辑尺寸。
        for (int radius = 0; radius <= 40; radius++)
            this["Files.Radius." + radius.ToString(CultureInfo.InvariantCulture)] =
                new CornerRadius(isClassic ? radius : Math.Min(radius, 8));

        foreach (double opacity in new[] { 0d, .025, .04, .045, .05, .06, .08, .1, .12, .13, .14, .15, .18, .2 })
            this["Files.Shadow." + opacity.ToString("0.###", CultureInfo.InvariantCulture)] = isClassic ? opacity : 0d;

        this["Files.ShadowOpacity"] = isClassic ? .14 : 0d;
        this["Files.DecorationVisibility"] = isClassic ? Visibility.Visible : Visibility.Collapsed;
        // 成功文字在深色下需变浅，但带白字的成功按钮和开关轨道必须保持深底。
        var successButton = new SolidColorBrush((Color)ColorConverter.ConvertFromString(
            effectiveMode switch { FileTheme.DarkMode => "#276346", FileTheme.LightMode => "#256247", _ => "#366E52" }));
        successButton.Freeze();
        this["Files.SuccessButtonBackground"] = successButton;
        var switchTrack = new SolidColorBrush((Color)ColorConverter.ConvertFromString(
            effectiveMode switch { FileTheme.DarkMode => "#337E61", FileTheme.LightMode => "#3F8062", _ => "#478767" }));
        switchTrack.Freeze();
        this["Files.SwitchOnBackground"] = switchTrack;
        if (isClassic)
        {
            var cardShadow = new DropShadowEffect
            {
                Color = Color.FromRgb(0x42, 0x33, 0x2C), Opacity = .045, BlurRadius = 12, ShadowDepth = 2
            };
            cardShadow.Freeze();
            this["Files.CardShadow"] = cardShadow;
        }
        else this["Files.CardShadow"] = null;
    }

    /// <summary>补充一个新颜色，不替换其它画刷，避免首次图标加载触发整页资源失效。</summary>
    internal void ApplySourceColor(string sourceHex, string effectiveMode)
    {
        _dispatcher.VerifyAccess();
        Color color = FileThemeColors.ResolveColor(sourceHex, effectiveMode);
        string colorKey = "Files.ColorValue." + sourceHex;
        if (Contains(colorKey) && this[colorKey] is Color current && current == color) return;
        this["Files.Color." + sourceHex] = FileTheme.CreateBrush(sourceHex, color);
        this[colorKey] = color;
    }
}
