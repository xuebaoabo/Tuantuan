using Microsoft.Data.Sqlite;
using Tuantuan.Data;
using Tuantuan.Files;
using Xunit;

namespace Tuantuan.Tests;

public sealed class FileDuplicateServiceTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "TuantuanDuplicateTests", Guid.NewGuid().ToString("N"));
    private readonly FileCatalog _catalog;
    private readonly FileDuplicateService _duplicates;

    public FileDuplicateServiceTests()
    {
        DataStore store = new(Path.Combine(_directory, "database"));
        store.Initialize();
        _catalog = new FileCatalog(store);
        _duplicates = new FileDuplicateService(_catalog, new FileOperationService(_catalog));
    }

    [Fact]
    public async Task ScanAsync_ThreeIdenticalAndSameSizeDifferent_GroupsActualHashesAndDefaultsToKeep()
    {
        ManagedFile one = AddFile("one.txt", "abcd");
        ManagedFile two = AddFile("two.txt", "abcd");
        ManagedFile three = AddFile("three.txt", "abcd");
        ManagedFile different = AddFile("different.txt", "dcba");
        FileDuplicateGroup group = Assert.Single(await _duplicates.ScanAsync([one, two, three, different]));
        Assert.Equal(3, group.Members.Count);
        Assert.All(group.Members, member => Assert.False(member.SelectedForRecycle));
        Assert.True(_duplicates.IsScanComplete);
    }

    [Fact]
    public async Task ApplyRecommendations_StarredMember_KeepsStarredAndOnlyChangesSelection()
    {
        ManagedFile one = AddFile("one.txt", "same");
        ManagedFile two = AddFile("two.txt", "same");
        _catalog.SetStarred(one.Id, true);
        FileDuplicateGroup group = Assert.Single(await _duplicates.ScanAsync([_catalog.FindFile(one.Id)!, two]));
        _duplicates.ApplyRecommendations([group]);
        Assert.False(group.Members.Single(member => member.File.Id == one.Id).SelectedForRecycle);
        Assert.True(group.Members.Single(member => member.File.Id == two.Id).SelectedForRecycle);
        Assert.True(File.Exists(one.Path));
        Assert.True(File.Exists(two.Path));
    }

    [Fact]
    public async Task RecycleSelectedAsync_AllMembersSelected_RejectsEntireGroupWithoutDiskChanges()
    {
        ManagedFile one = AddFile("one.txt", "same");
        ManagedFile two = AddFile("two.txt", "same");
        FileDuplicateGroup group = Assert.Single(await _duplicates.ScanAsync([one, two]));
        group.Members.ForEach(member => member.SelectedForRecycle = true);
        IReadOnlyList<FileOperationRecord> records = await _duplicates.RecycleSelectedAsync([group]);
        Assert.Equal(2, records.Count);
        Assert.All(records, record => Assert.Equal(FileOperationStatus.Skipped, record.Status));
        Assert.True(File.Exists(one.Path));
        Assert.True(File.Exists(two.Path));
    }

    [Fact]
    public async Task RecycleSelectedAsync_KeptMemberOffline_LeavesSelectedCopy()
    {
        ManagedFile one = AddFile("one.txt", "same");
        ManagedFile two = AddFile("two.txt", "same");
        FileDuplicateGroup group = Assert.Single(await _duplicates.ScanAsync([one, two]));
        group.Members.Single(member => member.File.Id == two.Id).SelectedForRecycle = true;
        File.Move(one.Path, one.Path + ".offline");
        FileOperationRecord record = Assert.Single(await _duplicates.RecycleSelectedAsync([group]));
        Assert.Equal(FileOperationStatus.Skipped, record.Status);
        Assert.True(File.Exists(two.Path));
        Assert.Equal(2, group.Members.Count);
    }

    [Fact]
    public async Task RecycleSelectedAsync_KeptContentChangedWithSameLengthAndTime_LeavesSelectedCopy()
    {
        ManagedFile one = AddFile("one.txt", "same");
        ManagedFile two = AddFile("two.txt", "same");
        FileDuplicateGroup group = Assert.Single(await _duplicates.ScanAsync([one, two]));
        group.Members.Single(member => member.File.Id == two.Id).SelectedForRecycle = true;
        File.WriteAllText(one.Path, "diff");
        File.SetLastWriteTimeUtc(one.Path, one.ModifiedUtc.UtcDateTime);
        Assert.Equal(FileOperationStatus.Skipped, Assert.Single(await _duplicates.RecycleSelectedAsync([group])).Status);
        Assert.Equal("same", File.ReadAllText(two.Path));
    }

    private ManagedFile AddFile(string name, string text)
    {
        string path = Path.Combine(_directory, "files", name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return _catalog.RegisterFile(path);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_directory)) Directory.Delete(_directory, true);
    }
}
