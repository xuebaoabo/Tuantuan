using System.Text.Json;
using Microsoft.Data.Sqlite;
using Tuantuan.Data;
using Tuantuan.Files;
using Xunit;

namespace Tuantuan.Tests;

/// <summary>独立卡片页会话在临时数据库验证，覆盖逐根隔离、重启和损坏数据保护。</summary>
public sealed class FileDesktopFolderBrowserSettingsTests : IDisposable
{
    private readonly string _testDirectory = Path.Combine(Path.GetTempPath(), "TuantuanFolderBrowserSettingsTests", Guid.NewGuid().ToString("N"));
    private readonly DataStore _store;
    private readonly FileDesktopFolderBrowserSettings _settings;

    public FileDesktopFolderBrowserSettingsTests()
    {
        _store = new DataStore(_testDirectory);
        _store.Initialize();
        _settings = new FileDesktopFolderBrowserSettings(_store);
    }

    [Fact]
    public void Load_NoPreviousSession_ReturnsNullWithoutWriting()
    {
        int changes = 0;
        _store.Changed += () => changes++;

        Assert.Null(_settings.Load("collection:work"));
        Assert.Equal(0, changes);
    }

    [Fact]
    public void Save_AfterRestart_PreservesGeometryCurrentFolderAndIndependentLayerViews()
    {
        DesktopFolderBrowserSession expected = CreateSession() with
        {
            CurrentNodeKey = "collection:child",
            AncestorKeys = ["collection:work", "collection:child"],
            Left = -181.5, Top = 164.25, Width = 1040, Height = 760, IsMaximized = true,
            Views = new Dictionary<string, DesktopFolderViewSession>
            {
                ["collection:work"] = new() { Search = "合同", Page = 3, SelectedFileId = "root-file", ScrollOffset = 286.5 },
                ["collection:child"] = new() { Search = "报告", Page = 1, SelectedFileId = "child-file", ScrollOffset = 712 }
            }
        };
        _settings.Save("collection:work", expected);

        var reopenedStore = new DataStore(_testDirectory);
        reopenedStore.Initialize();
        var reopenedSettings = new FileDesktopFolderBrowserSettings(reopenedStore);

        Assert.Equal(JsonSerializer.Serialize(expected), JsonSerializer.Serialize(reopenedSettings.Load("collection:work")));
    }

    [Fact]
    public void Save_InterleavedRootWindows_PreservesEachRootWithoutOverwritingOtherSession()
    {
        DesktopFolderBrowserSession first = CreateSession();
        DesktopFolderBrowserSession second = CreateSession() with { CurrentNodeKey = "collection:home", Width = 1300 };
        var otherSettings = new FileDesktopFolderBrowserSettings(_store);
        _settings.Save("collection:work", first);
        otherSettings.Save("collection:home", second);

        first = first with { Left = 201, Views = new Dictionary<string, DesktopFolderViewSession>
        {
            ["collection:work"] = new() { SelectedFileId = "file-2", ScrollOffset = 70 }
        } };
        _settings.Save("collection:work", first);

        Assert.Equal(JsonSerializer.Serialize(first), JsonSerializer.Serialize(otherSettings.Load("collection:work")));
        Assert.Equal(JsonSerializer.Serialize(second), JsonSerializer.Serialize(_settings.Load("collection:home")));
    }

    [Fact]
    public void Save_EquivalentSession_DoesNotEmitCatalogChangeLoop()
    {
        DesktopFolderBrowserSession expected = CreateSession();
        _settings.Save("collection:work", expected);
        int changes = 0;
        _store.Changed += () => changes++;

        _settings.Save("collection:work", expected with { Views = new Dictionary<string, DesktopFolderViewSession>(expected.Views) });
        new FileDesktopFolderBrowserSettings(_store).Save("collection:work", expected);

        Assert.Equal(0, changes);
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    [InlineData(1e20)]
    public void Save_InvalidGeometryOrScroll_RejectsAndKeepsExistingSession(double value)
    {
        DesktopFolderBrowserSession expected = CreateSession();
        _settings.Save("collection:work", expected);

        Assert.Throws<ArgumentException>(() => _settings.Save("collection:work", expected with { Left = value }));
        Assert.Throws<ArgumentException>(() => _settings.Save("collection:work", expected with { Width = value }));
        Assert.Throws<ArgumentException>(() => _settings.Save("collection:work", expected with
        {
            Views = new Dictionary<string, DesktopFolderViewSession> { ["collection:work"] = new() { ScrollOffset = value } }
        }));

        Assert.Equal(JsonSerializer.Serialize(expected), JsonSerializer.Serialize(_settings.Load("collection:work")));
    }

    [Theory]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("{\"CurrentNodeKey\":\"collection:work\",\"Width\":-1}")]
    [InlineData("{\"CurrentNodeKey\":\"collection:work\",\"Top\":1e309}")]
    [InlineData("{\"CurrentNodeKey\":\"collection:work\",\"Views\":null}")]
    [InlineData("{\"CurrentNodeKey\":\"collection:work\",\"AncestorKeys\":[null]}")]
    [InlineData("{\"CurrentNodeKey\":\"collection:work\",\"Views\":{\"collection:work\":null}}")]
    [InlineData("{\"CurrentNodeKey\":\"collection:work\",\"Views\":{\"collection:work\":{\"Page\":-1}}}")]
    [InlineData("{\"CurrentNodeKey\":\"collection:work\",\"Views\":{\"collection:work\":{\"ScrollOffset\":-1}}}")]
    public void Load_InvalidStoredSession_ReportsWithoutReplacingWithDefaults(string json)
    {
        WriteRawSetting(json);

        Assert.Throws<InvalidDataException>(() => _settings.Load("collection:work"));
        Assert.Throws<InvalidDataException>(() => _settings.Save("collection:work", CreateSession()));

        Assert.Equal(json, ReadRawSetting());
    }

    [Theory]
    [InlineData("{")]
    [InlineData("[]")]
    [InlineData("{\"CurrentNodeKey\":\"collection:work\",\"IsMaximized\":\"yes\"}")]
    public void Load_MalformedJson_ReportsWithoutOverwriting(string json)
    {
        WriteRawSetting(json);

        Assert.Throws<JsonException>(() => _settings.Load("collection:work"));
        Assert.Throws<JsonException>(() => _settings.Save("collection:work", CreateSession()));

        Assert.Equal(json, ReadRawSetting());
    }

    [Theory]
    [InlineData("")]
    [InlineData("collection:")]
    [InlineData("unknown:folder")]
    [InlineData(" collection:work")]
    public void Save_InvalidRootNodeKey_RejectsWithoutCreatingSetting(string nodeKey)
    {
        Assert.Throws<ArgumentException>(() => _settings.Save(nodeKey, CreateSession()));
        Assert.Throws<ArgumentException>(() => _settings.Load(nodeKey));
    }

    private static DesktopFolderBrowserSession CreateSession() => new()
    {
        CurrentNodeKey = "collection:work", AncestorKeys = ["collection:work"],
        Width = 980, Height = 720,
        Views = new Dictionary<string, DesktopFolderViewSession> { ["collection:work"] = new() { SelectedFileId = "file-1" } }
    };

    private void WriteRawSetting(string json)
    {
        using var connection = new SqliteConnection($"Data Source={_store.DatabasePath};Pooling=False");
        connection.Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "INSERT INTO Settings(Key,Value) VALUES(@key,@value) ON CONFLICT(Key) DO UPDATE SET Value=excluded.Value;";
        command.Parameters.AddWithValue("@key", FileDesktopFolderBrowserSettings.SettingPrefix + "collection:work");
        command.Parameters.AddWithValue("@value", json);
        command.ExecuteNonQuery();
    }

    private string ReadRawSetting()
    {
        using var connection = new SqliteConnection($"Data Source={_store.DatabasePath};Pooling=False");
        connection.Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT Value FROM Settings WHERE Key=@key;";
        command.Parameters.AddWithValue("@key", FileDesktopFolderBrowserSettings.SettingPrefix + "collection:work");
        return (string)command.ExecuteScalar()!;
    }

    public void Dispose()
    {
        if (Directory.Exists(_testDirectory)) Directory.Delete(_testDirectory, recursive: true);
    }
}
