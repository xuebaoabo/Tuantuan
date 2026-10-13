using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using Tuantuan.Desktop;
using Tuantuan.Features;
using Tuantuan.Pet;
using Xunit;

namespace Tuantuan.Tests;

/// <summary>验证主题资源、旧设置迁移与系统偏好跟随；所有偏好均由参数注入，不写入 Windows 设置。</summary>
[Collection("Hidden WPF draft lifecycle")]
public sealed class SystemSkinResourceTests(HiddenWpfHost host)
{
    #region 配置迁移与资源加载

    /// <summary>旧配色迁移到浅色，未知配置跟随系统，有效模式保持用户原选择。</summary>
    [Theory]
    [InlineData("default", "light")]
    [InlineData("sakura", "light")]
    [InlineData("forest", "light")]
    [InlineData("light", "light")]
    [InlineData("dark", "dark")]
    [InlineData("system", "system")]
    [InlineData("missing", "system")]
    [InlineData(null, "system")]
    public void NormalizeId_SavedOrUnknownId_PreservesModeOrAppliesMigration(string? storedId, string expectedId)
    {
        Assert.Equal(expectedId, SystemSkin.NormalizeId(storedId));
        Assert.Equal(new[] { "light", "dark", "system" }, SystemSkin.Options.Select(option => option.Id));
    }

    /// <summary>先加载颜色资源不会阻止公共模板进入随后创建的功能窗口。</summary>
    [Theory]
    [InlineData("light", true)]
    [InlineData("dark", false)]
    [InlineData("system", false)]
    public void CreateWindow_ThemeLoadedBeforeCommonStyles_LoadsControlTemplates(string skinId, bool systemUsesLightTheme)
    {
        host.Run(() =>
        {
            Application application = Application.Current;
            ResourceDictionary previousResources = application.Resources;
            application.Resources = new ResourceDictionary();
            var windowList = new List<Window>();
            try
            {
                SystemSkin.Apply(application, skinId, systemUsesLightTheme);
                if (SystemSkin.GetEffectiveId(application) == "dark") Assert.NotNull(application.TryFindResource("InkBrush"));
                Assert.Null(application.TryFindResource("CompanionControl"));
                windowList.Add(new CardWindow("备忘", "", "#EBF8F6"));
                windowList.Add(new NotificationWindow());
                windowList.Add(new CompanionDialog(null, "确认", "测试", "确定", null));
                foreach (Window window in windowList)
                {
                    Assert.IsType<Style>(window.FindResource("CompanionControl"));
                    Assert.IsType<Style>(window.FindResource("PrimaryButton"));
                    Assert.IsType<Style>(window.FindResource("IconButton"));
                    Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window).Handle);
                }
            }
            finally
            {
                foreach (Window window in windowList) window.Close();
                application.Resources = previousResources;
            }
        });
    }

    #endregion

    #region 系统偏好与即时切换

    /// <summary>跟随模式只改变实际颜色，保留 system 选择；新窗口沿用缓存偏好而不重新读取操作系统。</summary>
    [Fact]
    public void RefreshSystemTheme_FollowSystem_UpdatesExistingAndNewWindowsWithoutChangingSelection()
    {
        host.Run(() =>
        {
            Application application = Application.Current;
            SystemSkin.Apply(application, "system", systemUsesLightTheme: true);
            var card = new CardWindow("备忘", "", "#EBF8F6");
            try
            {
                Brush originalBackground = card.Background;
                Assert.Equal("system", SystemSkin.GetSelectedId(application));
                Assert.Equal("light", SystemSkin.GetEffectiveId(application));

                SystemSkin.RefreshSystemTheme(application, systemUsesLightTheme: false);

                Assert.Equal("system", SystemSkin.GetSelectedId(application));
                Assert.Equal("dark", SystemSkin.GetEffectiveId(application));
                Assert.NotSame(originalBackground, card.Background);
                Assert.Same(card.FindResource("WindowBackgroundBrush"), card.Background);
                using (var newDarkCard = new WindowScope(new CardWindow("备忘", "", "#EBF8F6")))
                {
                    Assert.Equal(ReadBackgroundColors(card), ReadBackgroundColors(newDarkCard.Window));
                    Assert.Equal(ReadAccent(card), ReadAccent(newDarkCard.Window));
                    Assert.Equal(IntPtr.Zero, new WindowInteropHelper(newDarkCard.Window).Handle);
                }
                Brush darkBackground = card.Background;
                SystemSkin.RefreshSystemTheme(application, systemUsesLightTheme: false);
                Assert.Same(darkBackground, card.Background);

                SystemSkin.RefreshSystemTheme(application, systemUsesLightTheme: true);

                Assert.Equal("system", SystemSkin.GetSelectedId(application));
                Assert.Equal("light", SystemSkin.GetEffectiveId(application));
                Assert.Same(originalBackground, card.Background);
                using (var newCard = new WindowScope(new CardWindow("备忘", "", "#EBF8F6")))
                    Assert.Equal(ReadBackgroundColors(card), ReadBackgroundColors(newCard.Window));
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(card).Handle);
            }
            finally
            {
                card.Close();
                SystemSkin.Apply(application, "light");
            }
        });
    }

    /// <summary>用户手动指定浅色或深色时，系统偏好变化不得替换当前配色。</summary>
    [Theory]
    [InlineData("light")]
    [InlineData("dark")]
    public void RefreshSystemTheme_ManualMode_IgnoresOppositeSystemPreference(string skinId)
    {
        host.Run(() =>
        {
            Application application = Application.Current;
            SystemSkin.Apply(application, skinId, systemUsesLightTheme: skinId == "dark");
            var card = new CardWindow("备忘", "", "#EBF8F6");
            try
            {
                Brush selectedBackground = card.Background;
                Color selectedAccent = ReadAccent(card);
                foreach (bool systemUsesLightTheme in new[] { false, true })
                {
                    SystemSkin.RefreshSystemTheme(application, systemUsesLightTheme);
                    Assert.Equal(skinId, SystemSkin.GetSelectedId(application));
                    Assert.Equal(skinId, SystemSkin.GetEffectiveId(application));
                    Assert.Same(selectedBackground, card.Background);
                    Assert.Equal(selectedAccent, ReadAccent(card));
                }
                using var newCard = new WindowScope(new CardWindow("备忘", "", "#EBF8F6"));
                Assert.Equal(ReadBackgroundColors(card), ReadBackgroundColors(newCard.Window));
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(newCard.Window).Handle);
            }
            finally
            {
                card.Close();
                SystemSkin.Apply(application, "light");
            }
        });
    }

    /// <summary>轮盘深色覆盖全部入口，恢复浅色时找回六种功能配色。</summary>
    [Fact]
    public void ApplySystemSkin_RadialMenus_UpdateExistingAndNewEntriesAndRestoreLightFeatureColors()
    {
        host.Run(() =>
        {
            SystemSkin.Apply(Application.Current, "light");
            var pet = new Window { Width = 140, Height = 140 };
            var radial = new RadialMenuWindow(pet, _ => { }, false);
            try
            {
                Button[] entryArray = Assert.IsType<Canvas>(radial.Content).Children.OfType<Button>().ToArray();
                Brush[] originalBackgroundArray = entryArray.Select(entry => entry.Background).ToArray();
                Assert.Equal(6, originalBackgroundArray.Distinct().Count());
                SystemSkin.Apply(Application.Current, "dark");
                foreach (Button entry in entryArray)
                {
                    Assert.Same(radial.FindResource("RadialBackgroundBrush"), entry.Background);
                    TextBlock caption = Assert.IsType<StackPanel>(entry.Content).Children.OfType<TextBlock>().Single();
                    Assert.Same(radial.FindResource("AccentBrush"), caption.Foreground);
                }
                var newRadial = new RadialMenuWindow(pet, _ => { }, false);
                try
                {
                    foreach (Button entry in Assert.IsType<Canvas>(newRadial.Content).Children.OfType<Button>())
                        Assert.Same(newRadial.FindResource("RadialBackgroundBrush"), entry.Background);
                }
                finally { newRadial.Close(); }
                SystemSkin.Apply(Application.Current, "light");
                for (int index = 0; index < entryArray.Length; index++)
                    Assert.Same(originalBackgroundArray[index], entryArray[index].Background);
            }
            finally
            {
                radial.Close();
                pet.Close();
                SystemSkin.Apply(Application.Current, "light");
            }
        });
    }

    #endregion

    private static Color ReadAccent(Window window) => Assert.IsType<SolidColorBrush>(window.FindResource("AccentBrush")).Color;

    private static Color[] ReadBackgroundColors(Window window) => window.Background switch
    {
        SolidColorBrush brush => [brush.Color],
        GradientBrush brush => brush.GradientStops.Select(stop => stop.Color).ToArray(),
        _ => throw new InvalidOperationException("主题背景应为纯色或渐变画刷。")
    };

    private sealed class WindowScope(Window window) : IDisposable
    {
        internal Window Window { get; } = window;
        public void Dispose() => Window.Close();
    }
}
