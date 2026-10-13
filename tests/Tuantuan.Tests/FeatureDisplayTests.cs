using Tuantuan.Data;
using Tuantuan.Desktop;
using Xunit;

namespace Tuantuan.Tests;

public sealed class FeatureDisplayTests
{
    [Theory]
    [InlineData("notes")]
    [InlineData("todos")]
    [InlineData("reminders")]
    public void ResolveFeatureWindowKey_CompactPreferenceOrShortcut_UsesCompactAndAllowsExplicitFullView(string feature)
    {
        var settings = new AppSettings();
        Assert.Equal(feature, App.ResolveFeatureWindowKey(feature, settings));
        Assert.Equal("compact-" + feature, App.ResolveFeatureWindowKey(feature, settings, true));
        settings = settings.WithCompactView(feature, true);
        Assert.Equal("compact-" + feature, App.ResolveFeatureWindowKey(feature, settings));
        Assert.Equal(feature, App.ResolveFeatureWindowKey(feature, settings, false));
        Assert.False(settings.WithCompactView(feature, false).UsesCompactView(feature));
    }

    [Theory]
    [InlineData("chat")]
    [InlineData("translation")]
    [InlineData("settings")]
    [InlineData("ai-usage")]
    public void ResolveFeatureWindowKey_UnsupportedFeature_DoesNotInventCompactRoute(string feature)
    {
        Assert.Equal(feature, App.ResolveFeatureWindowKey(feature, new AppSettings(), true));
    }

    [Fact]
    public void SetSetting_DisplayPreferencesAndHotkeys_RoundTripWithoutChangingOtherDesktopSettings()
    {
        string directory = Path.Combine(Path.GetTempPath(), "TuantuanFeatureDisplayTests", Guid.NewGuid().ToString("N"));
        try
        {
            var store = new DataStore(directory);
            store.Initialize();
            var original = new AppSettings { PetSize = 160, Volume = 0.17, IsTopmost = false };
            AppSettings changed = original.WithCompactView("notes", true).WithCompactView("reminders", true) with
            {
                IsAiUsageVisible = false,
                AiUsageDisplayMode = AiUsageDisplayMode.Flow,
                Hotkeys = new HotkeySettings { Notes = "Ctrl+Shift+N", AiUsage = "" }
            };
            store.SetSetting("desktop", changed);
            AppSettings restored = new DataStore(directory).GetSetting("desktop", new AppSettings());
            Assert.Equal(changed, restored);
            Assert.True(restored.UseCompactNotes);
            Assert.False(restored.UseCompactTodos);
            Assert.True(restored.UseCompactReminders);
            Assert.Equal(original.PetSize, restored.PetSize);
            Assert.Equal(original.Volume, restored.Volume);
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(directory, true); }
    }

    [Fact]
    public void GetSetting_OldDesktopSettings_KeepLegacyValuesAndDefaultNewPreferences()
    {
        string directory = Path.Combine(Path.GetTempPath(), "TuantuanLegacyDisplayTests", Guid.NewGuid().ToString("N"));
        try
        {
            var store = new DataStore(directory);
            store.Initialize();
            store.SetSetting("desktop", new { PetSize = 170, HasAnimation = false });
            AppSettings restored = store.GetSetting("desktop", new AppSettings());
            Assert.Equal(170, restored.PetSize);
            Assert.False(restored.HasAnimation);
            Assert.True(restored.IsAiUsageVisible);
            Assert.Equal(AiUsageDisplayMode.Details, restored.AiUsageDisplayMode);
            Assert.Equal("Ctrl+Alt+1", restored.Hotkeys.Notes);
            Assert.False(restored.UseCompactNotes);
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(directory, true); }
    }
}
