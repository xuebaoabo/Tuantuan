using System.Text.Json;
using Microsoft.Data.Sqlite;
using Tuantuan.Data;
using Tuantuan.Files;
using Xunit;

namespace Tuantuan.Tests;

/// <summary>桌面组件设置仅在独立临时数据库验证，不触及用户设置或显示窗口。</summary>
public sealed class FileDesktopFolderSettingsTests : IDisposable
{
    private const string SettingKey = "files.desktop-folders.v1";
    private readonly string _testDirectory = Path.Combine(Path.GetTempPath(), "TuantuanDesktopFolderTests", Guid.NewGuid().ToString("N"));
    private readonly DataStore _store;
    private readonly FileDesktopFolderSettings _settings;

    public FileDesktopFolderSettingsTests()
    {
        _store = new DataStore(_testDirectory);
        _store.Initialize();
        _settings = new FileDesktopFolderSettings(_store);
    }

    [Fact]
    public void Load_WithoutSetting_ReturnsEmptyWithoutWriting()
    {
        int changes = 0;
        _store.Changed += () => changes++;

        Assert.Empty(_settings.Load());
        _settings.SetVisibleNodes([]);
        _settings.Hide("collection:missing");

        Assert.Equal(0, changes);
        Assert.Equal(JsonValueKind.Undefined, _store.GetSetting(SettingKey, default(JsonElement)).ValueKind);
    }

    [Fact]
    public void SetVisibleNodes_ReorderAndDeduplicate_PreservesRetainedPlacementAndDefaultsNewNodes()
    {
        _settings.SetVisibleNodes(["collection:work", "collection:remove"]);
        var existing = new FileDesktopFolderPlacement
        {
            NodeKey = "collection:work", Left = -280.5, Top = 174, IsExpanded = true, IsTopmost = true
        };
        _settings.SavePlacement(existing);

        _settings.SetVisibleNodes(["folder-group:C:\\work\\projects", "collection:work", "collection:work"]);

        IReadOnlyList<FileDesktopFolderPlacement> placements = _settings.Load();
        Assert.Equal(2, placements.Count);
        Assert.Equal(new FileDesktopFolderPlacement { NodeKey = "folder-group:C:\\work\\projects" }, placements[0]);
        Assert.Equal(existing, placements[1]);
        Assert.DoesNotContain(placements, placement => placement.NodeKey == "collection:remove");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SavePlacement_AfterRemoval_DoesNotReviveHiddenNode(bool removeThroughSelection)
    {
        _settings.SetVisibleNodes(["collection:keep", "collection:hide"]);
        var otherSettingsInstance = new FileDesktopFolderSettings(_store);
        FileDesktopFolderPlacement hidden = otherSettingsInstance.Load().Single(placement => placement.NodeKey == "collection:hide");
        if (removeThroughSelection) _settings.SetVisibleNodes(["collection:keep"]);
        else _settings.Hide(hidden.NodeKey);
        int changes = 0;
        _store.Changed += () => changes++;

        otherSettingsInstance.SavePlacement(hidden with { Left = 100, Top = 200, IsExpanded = true });

        Assert.Equal("collection:keep", Assert.Single(_settings.Load()).NodeKey);
        Assert.Equal(0, changes);
    }

    [Fact]
    public void Load_AfterRestart_PreservesVisibleNodesAndCompletePlacement()
    {
        _settings.SetVisibleNodes(["collection:work", "collection:home"]);
        var expected = new FileDesktopFolderPlacement
        {
            NodeKey = "collection:work", Left = 132.5, Top = -44.25, IsExpanded = true, IsTopmost = true
        };
        _settings.SavePlacement(expected);
        _settings.Hide("collection:home");

        var reopenedStore = new DataStore(_testDirectory);
        reopenedStore.Initialize();
        var reopenedSettings = new FileDesktopFolderSettings(reopenedStore);

        Assert.Equal(expected, Assert.Single(reopenedSettings.Load()));
    }

    [Fact]
    public void SavePlacement_UnchangedState_DoesNotEmitAnotherSettingsChange()
    {
        _settings.SetVisibleNodes(["collection:work"]);
        FileDesktopFolderPlacement placement = Assert.Single(_settings.Load());
        int changes = 0;
        _store.Changed += () => changes++;

        _settings.SavePlacement(placement);
        _settings.SetVisibleNodes([placement.NodeKey, placement.NodeKey]);

        Assert.Equal(0, changes);
    }

    [Fact]
    public void ApplySelection_IndependentModes_PreservesLatestCoordinatesAndRestoresAfterRestart()
    {
        _settings.SetVisibleNodes(["collection:work", "collection:remove"]);
        FileDesktopFolderPlacement retained = _settings.Load()[0] with
        {
            Left = -280.5, Top = 174, ScreenLeft = -421, ScreenTop = 261, IsTopmost = true
        };
        _settings.SavePlacement(retained);
        int changes = 0;
        _store.Changed += () => changes++;

        _settings.ApplySelection(new Dictionary<string, FileDesktopFolderDisplayMode>
        {
            ["collection:work"] = FileDesktopFolderDisplayMode.Floating,
            ["collection:home"] = FileDesktopFolderDisplayMode.Desktop
        });

        Assert.Equal(1, changes);
        var reopenedStore = new DataStore(_testDirectory);
        reopenedStore.Initialize();
        IReadOnlyList<FileDesktopFolderPlacement> reopened = new FileDesktopFolderSettings(reopenedStore).Load();
        Assert.Equal(retained with { DisplayMode = FileDesktopFolderDisplayMode.Floating }, reopened[0]);
        Assert.Equal(new FileDesktopFolderPlacement { NodeKey = "collection:home" }, reopened[1]);
        Assert.DoesNotContain(reopened, placement => placement.NodeKey == "collection:remove");
    }

    [Fact]
    public void Load_LegacyPlacementWithoutModeOrPhysicalPosition_UsesDesktopWithoutRewriting()
    {
        const string legacy = "[{\"NodeKey\":\"collection:work\",\"Left\":-125,\"Top\":40,\"IsTopmost\":true}]";
        WriteSettingJson(legacy);

        FileDesktopFolderPlacement placement = Assert.Single(_settings.Load());

        Assert.Equal(FileDesktopFolderDisplayMode.Desktop, placement.DisplayMode);
        Assert.Null(placement.ScreenLeft);
        Assert.Null(placement.ScreenTop);
        Assert.Equal(-125, placement.Left);
        Assert.Equal(40, placement.Top);
        Assert.True(placement.IsTopmost);
        Assert.False(placement.IsEdgeDockingEnabled);
        Assert.Equal(FileDesktopFolderDockEdge.None, placement.DockEdge);
        Assert.Equal(legacy, ReadSettingJson());
    }

    [Fact]
    public void EdgeDocking_SaveAndRestart_PreservesPerFolderPreferenceAcrossDisplayModeChanges()
    {
        _settings.SetVisibleNodes(["collection:docked", "collection:free"]);
        FileDesktopFolderPlacement placement = _settings.Load()[0] with
        {
            IsEdgeDockingEnabled = true, DockEdge = FileDesktopFolderDockEdge.Right,
            ScreenLeft = -380, ScreenTop = 100, Left = -380, Top = 100, IsTopmost = true
        };
        _settings.SavePlacement(placement);
        _settings.SetDisplayMode(placement.NodeKey, FileDesktopFolderDisplayMode.Floating);
        _settings.ApplySelection(new Dictionary<string, FileDesktopFolderDisplayMode>
        {
            [placement.NodeKey] = FileDesktopFolderDisplayMode.Floating,
            ["collection:free"] = FileDesktopFolderDisplayMode.Desktop
        });
        var reopenedStore = new DataStore(_testDirectory);
        reopenedStore.Initialize();

        IReadOnlyList<FileDesktopFolderPlacement> restored = new FileDesktopFolderSettings(reopenedStore).Load();

        Assert.Equal(placement with { DisplayMode = FileDesktopFolderDisplayMode.Floating }, restored[0]);
        Assert.False(restored[1].IsEdgeDockingEnabled);
        Assert.Equal(FileDesktopFolderDockEdge.None, restored[1].DockEdge);
        Assert.Throws<ArgumentException>(() => _settings.SavePlacement(placement with { DockEdge = (FileDesktopFolderDockEdge)42 }));
        Assert.Equal(restored, _settings.Load());
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 0)]
    public void SavePlacement_AfterModeChange_KeepsNewModeAndWritesLatestPosition(int previousModeValue, int nextModeValue)
    {
        var previousMode = (FileDesktopFolderDisplayMode)previousModeValue;
        var nextMode = (FileDesktopFolderDisplayMode)nextModeValue;
        _settings.ApplySelection(new Dictionary<string, FileDesktopFolderDisplayMode> { ["collection:work"] = previousMode });
        FileDesktopFolderPlacement stale = Assert.Single(_settings.Load());
        var otherSettings = new FileDesktopFolderSettings(_store);
        otherSettings.SetDisplayMode(stale.NodeKey, nextMode);

        _settings.SavePlacement(stale with { Left = 210, Top = 340, ScreenLeft = 315, ScreenTop = 510 });

        Assert.Equal(stale with { DisplayMode = nextMode, Left = 210, Top = 340, ScreenLeft = 315, ScreenTop = 510 }, Assert.Single(_settings.Load()));
    }

    [Fact]
    public void DisplayMode_UnchangedOrRemoved_DoesNotWriteOrReviveSelection()
    {
        var selectedModes = new Dictionary<string, FileDesktopFolderDisplayMode> { ["collection:work"] = FileDesktopFolderDisplayMode.Floating };
        _settings.ApplySelection(selectedModes);
        int changes = 0;
        _store.Changed += () => changes++;

        _settings.ApplySelection(selectedModes);
        _settings.SetDisplayMode("collection:work", FileDesktopFolderDisplayMode.Floating);
        _settings.SetDisplayMode("collection:removed", FileDesktopFolderDisplayMode.Floating);
        _settings.SetVisibleNodes(["collection:work"]);
        _settings.SavePlacement(Assert.Single(_settings.Load()) with { DisplayMode = FileDesktopFolderDisplayMode.Desktop });

        Assert.Equal(0, changes);
        Assert.Equal(FileDesktopFolderDisplayMode.Floating, Assert.Single(_settings.Load()).DisplayMode);
    }

    [Fact]
    public void SetDisplayMode_PreservesWindowPlacementAndTopmostPreference()
    {
        _settings.SetVisibleNodes(["collection:work"]);
        FileDesktopFolderPlacement previous = Assert.Single(_settings.Load()) with
        {
            Left = -65, Top = 34, ScreenLeft = -97, ScreenTop = 51, IsTopmost = true
        };
        _settings.SavePlacement(previous);

        _settings.SetDisplayMode(previous.NodeKey, FileDesktopFolderDisplayMode.Floating);

        Assert.Equal(previous with { DisplayMode = FileDesktopFolderDisplayMode.Floating }, Assert.Single(_settings.Load()));
    }

    [Fact]
    public void DisplayMode_InvalidValue_RejectsWithoutChangingExistingSettings()
    {
        _settings.SetVisibleNodes(["collection:keep"]);
        string previousJson = ReadSettingJson();
        var invalidMode = (FileDesktopFolderDisplayMode)42;

        Assert.Throws<ArgumentException>(() => _settings.ApplySelection(new Dictionary<string, FileDesktopFolderDisplayMode>
        {
            ["collection:new"] = FileDesktopFolderDisplayMode.Desktop,
            ["collection:keep"] = invalidMode
        }));
        Assert.Throws<ArgumentOutOfRangeException>(() => _settings.SetDisplayMode("collection:keep", invalidMode));
        Assert.Throws<ArgumentException>(() => _settings.SavePlacement(Assert.Single(_settings.Load()) with { DisplayMode = invalidMode }));
        Assert.Throws<ArgumentException>(() => _settings.ApplySelection(new Dictionary<string, FileDesktopFolderDisplayMode> { ["unknown:bad"] = FileDesktopFolderDisplayMode.Desktop }));

        Assert.Equal(previousJson, ReadSettingJson());
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("collection:")]
    [InlineData("folder-group: ")]
    [InlineData("unknown:value")]
    [InlineData(" collection:work")]
    public void SetVisibleNodes_InvalidKey_RejectsWithoutChangingExistingSelection(string nodeKey)
    {
        _settings.SetVisibleNodes(["collection:keep"]);

        Assert.Throws<ArgumentException>(() => _settings.SetVisibleNodes(["collection:other", nodeKey]));

        Assert.Equal("collection:keep", Assert.Single(_settings.Load()).NodeKey);
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void SavePlacement_NonFiniteCoordinates_RejectsWithoutChangingStoredPlacement(double coordinate)
    {
        _settings.SetVisibleNodes(["collection:keep"]);
        FileDesktopFolderPlacement previous = Assert.Single(_settings.Load());

        Assert.Throws<ArgumentException>(() => _settings.SavePlacement(previous with { Left = coordinate }));
        Assert.Throws<ArgumentException>(() => _settings.SavePlacement(previous with { Top = coordinate }));

        Assert.Equal(previous, Assert.Single(_settings.Load()));
    }

    [Theory]
    [InlineData("null")]
    [InlineData("[null]")]
    [InlineData("[{\"NodeKey\":\"\"}]")]
    [InlineData("[{\"NodeKey\":\"unknown:work\"}]")]
    [InlineData("[{\"NodeKey\":\"collection:work\",\"Left\":1e309}]")]
    [InlineData("[{\"NodeKey\":\"collection:work\",\"DisplayMode\":-1}]")]
    [InlineData("[{\"NodeKey\":\"collection:work\",\"DisplayMode\":2}]")]
    [InlineData("[{\"NodeKey\":\"collection:work\",\"DockEdge\":5}]")]
    [InlineData("[{\"NodeKey\":\"collection:work\",\"DockEdge\":-1}]")]
    public void Load_InvalidSavedState_ReportsFailureWithoutOverwriting(string json)
    {
        WriteSettingJson(json);

        Assert.Throws<InvalidDataException>(() => _settings.Load());
        Assert.Throws<InvalidDataException>(() => _settings.SetVisibleNodes(["collection:new"]));
        Assert.Throws<InvalidDataException>(() => _settings.ApplySelection(new Dictionary<string, FileDesktopFolderDisplayMode> { ["collection:new"] = FileDesktopFolderDisplayMode.Desktop }));
        Assert.Throws<InvalidDataException>(() => _settings.SetDisplayMode("collection:work", FileDesktopFolderDisplayMode.Floating));

        Assert.Equal(json, ReadSettingJson());
    }

    [Theory]
    [InlineData("{")]
    [InlineData("{\"NodeKey\":\"collection:work\"}")]
    [InlineData("[{\"NodeKey\":\"collection:work\",\"IsExpanded\":\"yes\"}]")]
    public void Load_MalformedJson_PropagatesFailureWithoutOverwriting(string json)
    {
        WriteSettingJson(json);

        Assert.Throws<JsonException>(() => _settings.Load());

        Assert.Equal(json, ReadSettingJson());
    }

    [Fact]
    public void Load_DuplicateSavedNodes_KeepsFirstPlacementWithoutWriting()
    {
        var first = new FileDesktopFolderPlacement { NodeKey = "collection:work", Left = 30, Top = 40 };
        _store.SetSetting(SettingKey, new[] { first, first with { Left = 50 } });
        int changes = 0;
        _store.Changed += () => changes++;

        Assert.Equal(first, Assert.Single(_settings.Load()));
        Assert.Equal(0, changes);
    }

    private void WriteSettingJson(string json)
    {
        using var connection = new SqliteConnection($"Data Source={_store.DatabasePath};Pooling=False");
        connection.Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "INSERT INTO Settings(Key,Value) VALUES(@key,@value) ON CONFLICT(Key) DO UPDATE SET Value=excluded.Value;";
        command.Parameters.AddWithValue("@key", SettingKey);
        command.Parameters.AddWithValue("@value", json);
        command.ExecuteNonQuery();
    }

    private string ReadSettingJson()
    {
        using var connection = new SqliteConnection($"Data Source={_store.DatabasePath};Pooling=False");
        connection.Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT Value FROM Settings WHERE Key=@key;";
        command.Parameters.AddWithValue("@key", SettingKey);
        return (string)command.ExecuteScalar()!;
    }

    public void Dispose()
    {
        if (Directory.Exists(_testDirectory)) Directory.Delete(_testDirectory, recursive: true);
    }
}
