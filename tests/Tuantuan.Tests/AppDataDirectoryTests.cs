using Tuantuan.AI;
using Tuantuan.Data;
using Tuantuan.Desktop;
using Xunit;

namespace Tuantuan.Tests;

public sealed class AppDataDirectoryTests
{
    private const string LocalDirectory = @"C:\Users\test\AppData\Local";

    [Fact]
    public void Resolve_DefaultDirectories_SeparatesDevelopmentFromProduction()
    {
        Assert.Equal(Path.Combine(LocalDirectory, "Tuantuan.Development"), AppDataDirectory.Resolve(null, LocalDirectory, true));
        Assert.Equal(Path.Combine(LocalDirectory, "Tuantuan"), AppDataDirectory.Resolve(null, LocalDirectory, false));
    }

    [Theory]
    [InlineData(@"C:\Users\test\AppData\Local\Tuantuan")]
    [InlineData(@"c:\users\TEST\appdata\local\TUANTUAN\")]
    [InlineData(@"C:/Users/test/AppData/Local/Tuantuan/backups")]
    [InlineData(@"C:\Users\test\AppData\Local\Tuantuan.Development\..\Tuantuan\.")]
    public void Resolve_DevelopmentTargetsProductionDirectory_RejectsBeforeAccess(string directory)
    {
        Assert.Throws<InvalidOperationException>(() => AppDataDirectory.Resolve(directory, LocalDirectory, true));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Resolve_ExplicitIsolatedDirectory_PreservesOverride(bool isDevelopment)
    {
        Assert.Equal(@"C:\isolated-data", AppDataDirectory.Resolve(@"C:\isolated-data\", LocalDirectory, isDevelopment));
        Assert.Equal(Path.Combine(LocalDirectory, "Tuantuan.Other"),
            AppDataDirectory.Resolve(Path.Combine(LocalDirectory, "Tuantuan.Other"), LocalDirectory, isDevelopment));
    }

    [Fact]
    public void Resolve_ProductionExplicitDirectory_PreservesExistingBehavior()
    {
        Assert.Equal(Path.Combine(LocalDirectory, "Tuantuan"),
            AppDataDirectory.Resolve(Path.Combine(LocalDirectory, "Tuantuan"), LocalDirectory, false));
    }

    [Fact]
    public void IsDevelopment_SourceBuild_UsesIsolatedDataEvenInRelease()
    {
        Assert.True(File.Exists(Path.Combine(AppContext.BaseDirectory, AppDataDirectory.DevelopmentMarkerFileName)));
        Assert.True(AppDataDirectory.IsDevelopment);
        Assert.Equal(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Tuantuan.Development"),
            AppDataDirectory.Resolve(null));
    }

    [Fact]
    public void Initialize_DevelopmentDatabase_DoesNotMigrateOrCopyProductionData()
    {
        string testDirectory = Path.Combine(Path.GetTempPath(), "TuantuanDataIsolationTests", Guid.NewGuid().ToString("N"));
        try
        {
            string productionDirectory = AppDataDirectory.Resolve(null, testDirectory, false);
            var production = new DataStore(productionDirectory);
            production.Initialize();
            production.SaveNote(new Note { Title = "正式内容保留" });
            production.SetSetting("ai", new AiSettings { Cloud = new AiEndpoint { ProtectedApiKey = "test-secret-placeholder" } });
            byte[] originalBytes = File.ReadAllBytes(production.DatabasePath);

            string developmentDirectory = AppDataDirectory.Resolve(null, testDirectory, true);
            var development = new DataStore(developmentDirectory);
            development.Initialize();
            Assert.Empty(development.LoadNotes());
            Assert.Empty(development.GetSetting("ai", new AiSettings()).Cloud.ProtectedApiKey);
            development.SaveNote(new Note { Title = "独立调试内容" });
            Assert.Equal(originalBytes, File.ReadAllBytes(production.DatabasePath));

            using var productionInstance = new SingleInstance(productionDirectory);
            using var developmentInstance = new SingleInstance(developmentDirectory);
            Assert.True(productionInstance.IsPrimary);
            Assert.True(developmentInstance.IsPrimary);
        }
        finally
        {
            if (Directory.Exists(testDirectory)) Directory.Delete(testDirectory, true);
        }
    }
}
