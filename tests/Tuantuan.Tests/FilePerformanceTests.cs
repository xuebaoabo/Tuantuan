using System.Diagnostics;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Tuantuan.Data;
using Tuantuan.Files;
using Xunit;

namespace Tuantuan.Tests;

/// <summary>隔离真实扫描与数据库分页规模，保存本机实测指标，不把数据库种子当作文件扫描。</summary>
public sealed class FilePerformanceTests
{
    [Fact]
    public async Task CatalogAndScan_TenThousandMetadataAndThousandRealFiles_RecordMeasuredResources()
    {
        string testDirectory = Path.Combine(Path.GetTempPath(), "TuantuanFilePerformanceTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(testDirectory);
        var measurementList = new List<Measurement>();
        try
        {
            var store = new DataStore(Path.Combine(testDirectory, "database"));
            store.Initialize();
            var catalog = new FileCatalog(store);
            measurementList.Add(Measure("事务写入 10000 条元数据（数据库种子，不是扫描）", () => SeedMetadata(store, testDirectory)));
            measurementList.Add(Measure("10000 条库：读取第 1 页 200 条及其关系", () =>
            {
                IReadOnlyList<ManagedFile> files = catalog.LoadFiles(new FileQuery { Limit = 200 });
                Assert.Equal(200, files.Count);
            }));
            measurementList.Add(Measure("10000 条库：读取末页 200 条及其关系", () =>
            {
                IReadOnlyList<ManagedFile> files = catalog.LoadFiles(new FileQuery { Offset = 9800, Limit = 200 });
                Assert.Equal(200, files.Count);
                Assert.Equal(200, files.Select(file => file.Id).Distinct().Count());
            }));
            measurementList.Add(Measure("10000 条库：中文文件信息子串搜索与计数", () =>
            {
                var query = new FileQuery { Search = "资料-009", Limit = 200 };
                Assert.Equal(100, catalog.CountFiles(query));
                Assert.Equal(100, catalog.LoadFiles(query).Count);
            }));

            string scanDirectory = Path.Combine(testDirectory, "real-files");
            Directory.CreateDirectory(scanDirectory);
            for (int index = 0; index < 1000; index++) File.WriteAllText(Path.Combine(scanDirectory, $"实测-{index:0000}.txt"), $"真实文件 {index}：正文扫描未授权，仅登记元数据。");
            var scanStore = new DataStore(Path.Combine(testDirectory, "scan-database"));
            scanStore.Initialize();
            using var service = new FileAssistantService(scanStore);
            var location = new FileLocation { Path = scanDirectory, CanIndexMetadata = true, CanReadContent = false };
            service.Catalog.SaveLocation(location);
            measurementList.Add(await MeasureAsync("首次扫描 1000 个真实 TXT 文件（元数据，单后台任务）", () => service.ScanLocationAsync(location.Id)));
            Assert.Equal(1000, service.Catalog.CountFiles());
            measurementList.Add(await MeasureAsync("无变化补扫 1000 个真实 TXT 文件（单后台任务）", () => service.ScanLocationAsync(location.Id)));
            Assert.Equal(1000, service.Catalog.CountFiles());
            Assert.All(service.Catalog.LoadFiles(), file => Assert.Empty(file.ContentText));

            string artifactDirectory = Path.Combine(FindWorkspaceRoot(), "artifacts", "file-assistant");
            Directory.CreateDirectory(artifactDirectory);
            File.WriteAllText(Path.Combine(artifactDirectory, "performance.json"), JsonSerializer.Serialize(new
            {
                MeasuredUtc = DateTimeOffset.UtcNow,
                Environment = new { Runtime = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription, OS = System.Runtime.InteropServices.RuntimeInformation.OSDescription, ProcessorCount = Environment.ProcessorCount },
                Scope = "隔离临时库。10000 条为单事务元数据种子；扫描为另外 1000 个真实小文本文件。工作集/CPU 属于测试宿主进程，不代表发布应用空闲资源。没有正文提取/图片预览/哈希扫描。",
                Measurements = measurementList
            }, new JsonSerializerOptions { WriteIndented = true }));
        }
        finally
        {
            if (Directory.Exists(testDirectory)) Directory.Delete(testDirectory, true);
        }
    }

    private static void SeedMetadata(DataStore store, string directory)
    {
        using var connection = new SqliteConnection($"Data Source={store.DatabasePath};Pooling=False");
        connection.Open();
        using SqliteTransaction transaction = connection.BeginTransaction();
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            WITH RECURSIVE numbers(n) AS (SELECT 0 UNION ALL SELECT n+1 FROM numbers WHERE n<9999)
            INSERT INTO ManagedFiles(Id,Path,PathKey,Name,Extension,Size,ModifiedUtc,AddedUtc,Inbox,IntakeKind)
            SELECT printf('fixture-%05d',n),@root||printf('资料-%05d.txt',n),upper(@root)||printf('资料-%05d.TXT',n),
            printf('资料-%05d.txt',n),'.txt',100+n,@now,@now,1,0 FROM numbers;
            """;
        command.Parameters.AddWithValue("@root", directory + Path.DirectorySeparatorChar);
        command.Parameters.AddWithValue("@now", DateTimeOffset.UtcNow.UtcTicks);
        command.ExecuteNonQuery();
        transaction.Commit();
    }

    private static Measurement Measure(string name, Action operation) => MeasureAsync(name, () =>
    {
        operation();
        return Task.CompletedTask;
    }).GetAwaiter().GetResult();

    private static async Task<Measurement> MeasureAsync(string name, Func<Task> operation)
    {
        using Process process = Process.GetCurrentProcess();
        TimeSpan initialCpu = process.TotalProcessorTime;
        long initialAllocated = GC.GetTotalAllocatedBytes();
        var stopwatch = Stopwatch.StartNew();
        await operation();
        stopwatch.Stop();
        process.Refresh();
        return new Measurement(name, stopwatch.Elapsed.TotalMilliseconds, (process.TotalProcessorTime - initialCpu).TotalMilliseconds,
            process.WorkingSet64, process.PeakWorkingSet64, GC.GetTotalAllocatedBytes() - initialAllocated);
    }

    private static string FindWorkspaceRoot()
    {
        for (DirectoryInfo? directory = new(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "Tuantuan.slnx"))) return directory.FullName;
        throw new DirectoryNotFoundException("找不到本次测试工作区。");
    }

    private sealed record Measurement(string Name, double WallMilliseconds, double CpuMilliseconds, long WorkingSetBytes, long PeakWorkingSetBytes, long AllocatedBytes);
}
