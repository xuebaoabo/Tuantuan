using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace Tuantuan.Desktop;

/// <summary>替换应用及窗口的动态颜色资源；当前选择与窗口默认配色由各自资源字典持有。</summary>
internal static class SystemSkin
{
    internal const string LightId = "light";
    internal const string DarkId = "dark";
    internal const string SystemId = "system";
    internal const string DefaultId = SystemId;
    private const string CurrentIdKey = "Tuantuan.SystemSkin.Id";
    private const string EffectiveIdKey = "Tuantuan.SystemSkin.EffectiveId";
    private const string CurrentResourcesKey = "Tuantuan.SystemSkin.Resources";
    private const string WindowResourcesKey = "Tuantuan.SystemSkin.WindowResources";

    internal static IReadOnlyList<SystemSkinOption> Options { get; } = Array.AsReadOnly<SystemSkinOption>(
    [
        new(LightId, "浅色", "明亮面板与柔和配色", "#EAF1F5"),
        new(DarkId, "深色", "深色面板与清晰文字", "#292F36"),
        new(SystemId, "跟随系统", "随 Windows 的应用模式自动切换浅色或深色", "#82909D")
    ]);

    /// <summary>旧的三套浅色皮肤迁移为浅色；没有有效设置时跟随系统。</summary>
    internal static string NormalizeId(string? id) => id switch
    {
        LightId or DarkId or SystemId => id,
        "default" or "sakura" or "forest" => LightId,
        _ => DefaultId
    };

    /// <summary>用户选择的模式；跟随系统时仍返回 system，不写成某次解析出的颜色模式。</summary>
    internal static string GetSelectedId(Application application) => NormalizeId(application.Resources[CurrentIdKey] as string);

    /// <summary>当前已应用的浅色或深色；新窗口复用它以避免与已有窗口出现配色差异。</summary>
    internal static string GetEffectiveId(Application application) => application.Resources[EffectiveIdKey] as string ?? LightId;

    /// <summary>在应用的 UI 线程切换皮肤；已打开窗口和此后创建的窗口保持一致。</summary>
    internal static void Apply(Application application, string? id, bool? systemUsesLightTheme = null)
    {
        application.Dispatcher.VerifyAccess();
        string skinId = NormalizeId(id);
        application.Resources[CurrentIdKey] = skinId;
        string effectiveId = ResolveEffectiveId(skinId, systemUsesLightTheme);
        ApplyResources(application, effectiveId);
    }

    /// <summary>系统偏好变化时只更新跟随模式的实际配色，不改用户选择或持久化设置。</summary>
    internal static void RefreshSystemTheme(Application application, bool? systemUsesLightTheme = null)
    {
        application.Dispatcher.VerifyAccess();
        if (GetSelectedId(application) != SystemId) return;
        string effectiveId = ResolveEffectiveId(SystemId, systemUsesLightTheme);
        if (effectiveId != GetEffectiveId(application)) ApplyResources(application, effectiveId);
    }

    private static string ResolveEffectiveId(string skinId, bool? systemUsesLightTheme)
    {
        if (skinId != SystemId) return skinId;
        return (systemUsesLightTheme ?? ReadSystemUsesLightTheme()) ? LightId : DarkId;
    }

    private static bool ReadSystemUsesLightTheme()
    {
        try
        {
            // AppsUseLightTheme 对应 Windows 的“选择默认应用模式”，与任务栏模式独立。
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is not int value || value != 0;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            Trace.TraceWarning("Tuantuan system theme could not be read: {0}", exception.GetType().Name);
            return true;
        }
    }

    private static void ApplyResources(Application application, string effectiveId)
    {
        application.Resources[EffectiveIdKey] = effectiveId;
        if (application.Resources[CurrentResourcesKey] is ResourceDictionary previousResources)
            application.Resources.MergedDictionaries.Remove(previousResources);
        ResourceDictionary skinResources = CreateSkinResources(effectiveId);
        application.Resources[CurrentResourcesKey] = skinResources;
        application.Resources.MergedDictionaries.Add(skinResources);

        foreach (Window window in application.Windows)
        {
            if (window.Resources[WindowResourcesKey] is ResourceDictionary windowResources)
            {
                ReplaceSkinResources(windowResources, effectiveId);
                ApplyTactileResources(window);
            }
        }
    }

    internal static void RegisterCard(Window window, string title, string accentHex)
    {
        (string tint, string end, string accent, string line) = title switch
        {
            "备忘" => ("#EBF8F6", "#F1FAF7", "#5AB6BC", "#D4ECEA"),
            "待办" => ("#EDF8EF", "#F4FAF6", "#68BD96", "#DCEFE2"),
            "提醒" => ("#FFF4E0", "#FFFAF1", "#EEB05B", "#F4E6CD"),
            "聊天" => ("#ECF7FF", "#F3FAFD", "#64B8ED", "#DBEDFA"),
            "翻译" => ("#F1EDFC", "#F8F6FD", "#AB91D8", "#E5DEF4"),
            _ => (accentHex, "#FAF8F3", "#99866C", "#E7DFD3")
        };
        var defaultResources = new ResourceDictionary
        {
            ["WindowBackgroundBrush"] = new LinearGradientBrush(ParseColor(tint), ParseColor(end), new Point(0, 0), new Point(1, 1)),
            ["AccentBrush"] = new SolidColorBrush(ParseColor(accent)),
            ["AccentSoftBrush"] = new SolidColorBrush(ParseColor(tint)),
            ["AccentLineBrush"] = new SolidColorBrush(ParseColor(line))
        };
        RegisterWindow(window, defaultResources);
        window.SetResourceReference(Window.BackgroundProperty, "WindowBackgroundBrush");
    }

    internal static void RegisterSettings(Window window)
    {
        var defaultResources = new ResourceDictionary
        {
            ["WindowBackgroundBrush"] = new SolidColorBrush(ParseColor("#F5F4EF")),
            ["AccentBrush"] = new SolidColorBrush(ParseColor("#587C65")),
            ["AccentSoftBrush"] = new SolidColorBrush(ParseColor("#EAF1E9")),
            ["AccentLineBrush"] = new SolidColorBrush(ParseColor("#D8E4D8")),
            ["LabelBrush"] = new SolidColorBrush(ParseColor("#728077"))
        };
        RegisterWindow(window, defaultResources);
        window.SetResourceReference(Window.BackgroundProperty, "WindowBackgroundBrush");
    }

    internal static void RegisterNotification(Window window)
    {
        var defaultResources = new ResourceDictionary
        {
            ["AccentBrush"] = new SolidColorBrush(ParseColor("#BE8E48")),
            ["AccentSoftBrush"] = new SolidColorBrush(ParseColor("#FFF6E5")),
            ["AccentLineBrush"] = new SolidColorBrush(ParseColor("#EAD2AB"))
        };
        RegisterWindow(window, defaultResources);
    }

    internal static void RegisterDialog(Window window) => RegisterWindow(window, new ResourceDictionary());

    internal static void RegisterRadialMenu(Window window)
    {
        var defaultResources = new ResourceDictionary();
        foreach ((string key, string start, string end, string ink) in new[]
        {
            ("chat", "#ADE0FF", "#72C5FA", "#3E7392"),
            ("notes", "#FFEEC8", "#FFD58C", "#917338"),
            ("todos", "#D3F7DF", "#91DCB2", "#4E805E"),
            ("reminders", "#FFD3D3", "#FF9CA6", "#A2595F"),
            ("translation", "#EDDFFF", "#CDAAF4", "#806294"),
            ("ai-usage", "#CFF3F2", "#91D7D3", "#437C7D")
        })
        {
            defaultResources[$"Radial.{key}.Background"] = new LinearGradientBrush(ParseColor(start), ParseColor(end), new Point(0, 0), new Point(1, 1));
            defaultResources[$"Radial.{key}.Ink"] = new SolidColorBrush(ParseColor(ink));
        }
        RegisterWindow(window, defaultResources);
    }

    private static void RegisterWindow(Window window, ResourceDictionary defaultResources)
    {
        if (window.Resources[WindowResourcesKey] is ResourceDictionary previousResources)
            window.Resources.MergedDictionaries.Remove(previousResources);

        // 浅色配色单独保留；深色层位于其后，避免局部资源遮蔽。
        var windowResources = new ResourceDictionary();
        windowResources.MergedDictionaries.Add(defaultResources);
        ReplaceSkinResources(windowResources, Application.Current is Application application ? GetEffectiveId(application) : LightId);
        window.Resources[WindowResourcesKey] = windowResources;
        window.Resources.MergedDictionaries.Add(windowResources);
        ApplyTactileResources(window);
    }

    private static void ApplyTactileResources(Window window)
    {
        // 库只提供显式主题；宿主把现有语义色映射进去，并在真实皮肤切换后同步刷新。
        foreach ((string tactileKey, string hostKey) in new[]
        {
            ("Tactile.SurfaceBrush", "SurfaceBrush"), ("Tactile.InputBrush", "InputSurfaceBrush"),
            ("Tactile.ForegroundBrush", "InkBrush"), ("Tactile.MutedBrush", "MutedBrush"),
            ("Tactile.AccentBrush", "AccentBrush"), ("Tactile.BorderBrush", "InputBorderBrush"),
            ("Tactile.SelectionBrush", "AccentSoftBrush")
        })
        {
            if (window.TryFindResource(hostKey) is Brush brush) window.Resources[tactileKey] = brush;
        }
    }

    private static void ReplaceSkinResources(ResourceDictionary windowResources, string skinId)
    {
        if (windowResources.MergedDictionaries.Count > 1)
            windowResources.MergedDictionaries.RemoveAt(1);
        windowResources.MergedDictionaries.Add(CreateSkinResources(skinId));
    }

    private static ResourceDictionary CreateSkinResources(string skinId)
    {
        if (skinId != DarkId) return new ResourceDictionary();
        var skinResources = new ResourceDictionary
        {
            Source = new Uri("/Tuantuan;component/Resources/Skins/Dark.xaml", UriKind.Relative)
        };
        foreach (string key in new[] { "chat", "notes", "todos", "reminders", "translation", "ai-usage" })
        {
            skinResources[$"Radial.{key}.Background"] = skinResources["RadialBackgroundBrush"];
            skinResources[$"Radial.{key}.Ink"] = skinResources["AccentBrush"];
        }
        return skinResources;
    }

    private static Color ParseColor(string value) => (Color)ColorConverter.ConvertFromString(value);
}

internal sealed record SystemSkinOption(string Id, string Name, string Description, string PreviewHex);
