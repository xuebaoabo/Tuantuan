using System.IO.Compression;
using System.Text;
using Tuantuan.Data;
using Tuantuan.Files;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;
using Xunit;

namespace Tuantuan.Tests;

public sealed class FileAssistantServiceTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "TuantuanFileAssistantTests", Guid.NewGuid().ToString("N"));
    private readonly DataStore _store;
    private readonly FileAssistantService _service;

    public FileAssistantServiceTests()
    {
        Directory.CreateDirectory(_directory);
        _store = new DataStore(Path.Combine(_directory, "state"));
        _store.Initialize();
        _service = new FileAssistantService(_store);
    }

    [Fact]
    public async Task Intake_OnlyReferencesExplicitFiles_RequiresSeparateContentConsent()
    {
        string path = WriteFile("发票.txt", "本地发票 invoice 2026");
        WriteFile("未选择.txt", "不应读取");
        await _service.IntakeAsync([path, path]);
        ManagedFile file = Assert.Single(_service.Catalog.LoadFiles());
        Assert.Equal(path, file.Path);
        Assert.True(file.Inbox);
        Assert.Empty(_service.Catalog.LoadLocations());
        await _service.ExtractContentAsync(file.Id);
        Assert.Equal(FileContentState.Restricted, _service.Catalog.FindFile(file.Id)!.ContentState);
        await _service.ExtractContentAsync(file.Id, true);
        Assert.Equal(FileContentState.Ready, _service.Catalog.FindFile(file.Id)!.ContentState);
        Assert.Single(_service.Catalog.LoadFiles(new FileQuery { SearchContent = true, Search = "发票" }));
    }

    [Fact]
    public async Task CopyIntake_PreviewHasNoSideEffects_ExecutionManagesOnlyNewCopy()
    {
        string source = WriteFile("original.txt", "独立副本");
        string destination = Path.Combine(_directory, "copies");
        Directory.CreateDirectory(destination);
        FileOperationPlan plan = await _service.PreviewIntakeAsync([source], FileIntakeKind.Copy, destination);
        Assert.Empty(_service.Catalog.LoadFiles());
        Assert.Empty(Directory.GetFiles(destination));
        Assert.Equal(FileOperationStatus.Ready, Assert.Single(plan.Steps).Status);
        IReadOnlyList<FileOperationRecord> results = await _service.ExecuteIntakeAsync(plan);
        Assert.Equal(FileOperationStatus.Succeeded, Assert.Single(results).Status);
        Assert.True(File.Exists(source));
        ManagedFile copy = Assert.Single(_service.Catalog.LoadFiles());
        Assert.Equal(Path.Combine(destination, "original.txt"), copy.Path);
        Assert.Equal(FileIntakeKind.Copy, copy.IntakeKind);
        Assert.False(_service.Catalog.FindByPath(source)!.IsManaged);
    }

    [Fact]
    public async Task ReferenceIntake_RecordsPerFileOutcomes_WithoutAuthorizingParentDirectory()
    {
        string source = WriteFile("managed.txt", "data");
        await _service.IntakeAsync([source, Path.Combine(_directory, "absent.txt")]);
        await _service.IntakeAsync([source]);
        IReadOnlyList<FileOperationRecord> records = _service.Catalog.LoadOperations();
        Assert.Equal(3, records.Count);
        Assert.Contains(records, item => item.Status == FileOperationStatus.Succeeded);
        Assert.Contains(records, item => item.Status == FileOperationStatus.Skipped);
        Assert.Contains(records, item => item.Status == FileOperationStatus.Failed);
        Assert.Empty(_service.Catalog.LoadLocations());
    }

    [Fact]
    public async Task QueuedContentExtraction_ForgetBeforeStarting_DoesNotRecreateManagedIdentity()
    {
        string source = WriteFile("forgotten.txt", "不能再索引");
        ManagedFile file = _service.Catalog.RegisterFile(source);
        _service.Catalog.SaveLocation(new FileLocation { Path = _directory, CanReadContent = true });
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<int> blocker = _service.RunBackgroundAsync("block", async (_, token) => { entered.SetResult(); await release.Task.WaitAsync(token); return 1; });
        await entered.Task;
        Task extraction = _service.ExtractContentAsync(file.Id, true);
        _service.Catalog.ForgetFile(file.Id);
        release.SetResult();
        await blocker;
        await extraction;
        Assert.False(_service.Catalog.FindFile(file.Id)!.IsManaged);
        Assert.Empty(_service.Catalog.FindFile(file.Id)!.ContentText);
    }

    [Fact]
    public async Task CopyIntake_MissingMemberDoesNotStopOtherFiles()
    {
        string first = WriteFile("first.txt", "first");
        string second = WriteFile("second.txt", "second");
        string target = Path.Combine(_directory, "target");
        Directory.CreateDirectory(target);
        FileOperationPlan preview = await _service.PreviewIntakeAsync([first, second, Path.Combine(_directory, "never-existed.txt")], FileIntakeKind.Copy, target);
        Assert.Equal(3, preview.Steps.Count);
        File.Delete(first);
        IReadOnlyList<FileOperationRecord> result = await _service.ExecuteIntakeAsync(preview);
        Assert.Contains(result, record => record.Status == FileOperationStatus.Failed);
        Assert.Contains(result, record => record.Status == FileOperationStatus.Skipped);
        Assert.Contains(result, record => record.Status == FileOperationStatus.Succeeded && record.SourcePath == second);
        Assert.True(File.Exists(Path.Combine(target, "second.txt")));
    }

    [Fact]
    public async Task Scan_FirstScanSkipsHistoricalInbox_LaterFilesEnterAndExcludedPathsStayOut()
    {
        string watched = Path.Combine(_directory, "source");
        Directory.CreateDirectory(watched);
        File.WriteAllText(Path.Combine(watched, "old.txt"), "history");
        Directory.CreateDirectory(Path.Combine(watched, "private"));
        File.WriteAllText(Path.Combine(watched, "private", "secret.txt"), "secret");
        var location = new FileLocation { Path = watched, InboxForNewFiles = true, ExcludePatterns = ["private"] };
        _service.Catalog.SaveLocation(location);
        await _service.ScanLocationAsync(location.Id);
        ManagedFile old = Assert.Single(_service.Catalog.LoadFiles());
        Assert.False(old.Inbox);
        Assert.False(_service.Catalog.LoadLocations().Single().IsMonitoring);
        File.WriteAllText(Path.Combine(watched, "new.txt"), "new");
        await _service.ScanLocationAsync(location.Id);
        Assert.Equal(2, _service.Catalog.CountFiles());
        Assert.Single(_service.Catalog.LoadFiles(new FileQuery { Inbox = true }));
        _service.Catalog.ForgetFile(old.Id);
        await _service.ScanLocationAsync(location.Id);
        Assert.False(_service.Catalog.FindFile(old.Id)!.IsManaged);
    }

    [Fact]
    public async Task Scan_ChangedAndMissingFilesInvalidateContent_KeepLinkedItem()
    {
        string source = Path.Combine(_directory, "source");
        Directory.CreateDirectory(source);
        string path = Path.Combine(source, "document.txt");
        File.WriteAllText(path, "old invoice");
        var location = new FileLocation { Path = source, CanReadContent = true };
        _service.Catalog.SaveLocation(location);
        await _service.ScanLocationAsync(location.Id);
        ManagedFile file = Assert.Single(_service.Catalog.LoadFiles());
        _service.CreateLinkedItem(file.Id, FileLinkKind.Todo, "处理这个文件");
        File.WriteAllText(path, "new updated invoice");
        await _service.ScanLocationAsync(location.Id);
        Assert.Empty(_service.Catalog.LoadFiles(new FileQuery { SearchContent = true, Search = "old" }));
        Assert.Single(_service.Catalog.LoadFiles(new FileQuery { SearchContent = true, Search = "updated" }));
        File.Delete(path);
        await _service.ScanLocationAsync(location.Id);
        ManagedFile missing = _service.Catalog.FindFile(file.Id)!;
        Assert.True(missing.Missing);
        Assert.Single(missing.Links);
        Assert.Single(_store.LoadTodos());
    }

    [Fact]
    public void LinkedReminder_UsesOriginalSchedulerAndSnoozeThenAcknowledge()
    {
        ManagedFile file = _service.Catalog.RegisterFile(WriteFile("reminder.txt", ""));
        DateTimeOffset due = DateTimeOffset.FromUnixTimeMilliseconds(DateTimeOffset.UtcNow.AddMinutes(1).ToUnixTimeMilliseconds());
        _service.CreateLinkedItem(file.Id, FileLinkKind.Reminder, "交材料", due);
        Reminder reminder = Assert.Single(_store.LoadReminders());
        Assert.Equal(due, reminder.DueUtc);
        ReminderOccurrence occurrence = Assert.Single(_store.CheckDue(due.AddSeconds(1)));
        _service.AcknowledgeReminder(reminder.Id, true);
        Assert.NotNull(Assert.Single(_store.LoadCurrentReminderOccurrences()).SnoozedUntilUtc);
        _service.AcknowledgeReminder(reminder.Id, false);
        Assert.Empty(_store.LoadPendingOccurrences(due.AddHours(1)));
    }

    [Fact]
    public void ExtractDocxAndXlsx_ReadsActualParagraphAndCellContent()
    {
        string docx = Path.Combine(_directory, "report.docx");
        WriteZip(docx, [("word/document.xml", "<w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"><w:body><w:p><w:r><w:t>中文发票 invoice</w:t></w:r></w:p></w:body></w:document>")]);
        FileContentResult doc = FileContentExtractor.Extract(docx);
        Assert.Equal(FileContentState.Ready, doc.State);
        Assert.Contains("段 1", doc.Text);
        Assert.Contains("中文发票 invoice", doc.Text);
        string xlsx = Path.Combine(_directory, "report.xlsx");
        WriteZip(xlsx, [
            ("xl/sharedStrings.xml", "<sst xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><si><t>报销 receipt</t></si></sst>"),
            ("xl/worksheets/sheet1.xml", "<worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><sheetData><row><c r=\"A1\" t=\"s\"><v>0</v></c><c r=\"B1\"><v>123.5</v></c></row></sheetData></worksheet>")]);
        FileContentResult workbook = FileContentExtractor.Extract(xlsx);
        Assert.Equal(FileContentState.Ready, workbook.State);
        Assert.Contains("A1", workbook.Text);
        Assert.Contains("报销 receipt", workbook.Text);
        Assert.Contains("123.5", workbook.Text);
    }

    [Fact]
    public void ExtractPdf_ReadsTextAndPageLocation_RejectsScannedBlankPdf()
    {
        var builder = new PdfDocumentBuilder();
        PdfPageBuilder page = builder.AddPage(PageSize.A4);
        PdfDocumentBuilder.AddedFont font = builder.AddStandard14Font(Standard14Font.Helvetica);
        page.AddText("Invoice number 2026", 12, new PdfPoint(30, 700), font);
        string path = Path.Combine(_directory, "invoice.pdf");
        File.WriteAllBytes(path, builder.Build());
        FileContentResult content = FileContentExtractor.Extract(path);
        Assert.Equal(FileContentState.Ready, content.State);
        Assert.Contains("Invoice number 2026", content.Text);
        Assert.Contains("第 1 页", content.Text);
        var blank = new PdfDocumentBuilder();
        blank.AddPage(PageSize.A4);
        File.WriteAllBytes(path, blank.Build());
        Assert.Equal(FileContentState.Unsupported, FileContentExtractor.Extract(path).State);
    }

    [Fact]
    public void ExtractUntrustedXml_RejectsExternalEntities_AndUnsupportedFormats()
    {
        string path = Path.Combine(_directory, "hostile.docx");
        WriteZip(path, [("word/document.xml", "<!DOCTYPE document [<!ENTITY external SYSTEM 'file:///C:/Windows/win.ini'>]><document>&external;</document>")]);
        Assert.Equal(FileContentState.Failed, FileContentExtractor.Extract(path).State);
        string svg = WriteFile("image.svg", "<svg><script>alert(1)</script></svg>");
        Assert.Equal(FileContentState.Unsupported, FileContentExtractor.Extract(svg).State);
    }

    [Fact]
    public async Task BackgroundTasks_AreBoundedAndCancellationDoesNotStartQueuedWork()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<int> first = _service.RunBackgroundAsync("first", async (_, token) => { entered.SetResult(); await release.Task.WaitAsync(token); return 1; });
        await entered.Task;
        using var cancellation = new CancellationTokenSource();
        bool secondStarted = false;
        Task<int> second = _service.RunBackgroundAsync("second", (_, _) => { secondStarted = true; return Task.FromResult(2); }, cancellation.Token);
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => second);
        Assert.False(secondStarted);
        release.SetResult();
        Assert.Equal(1, await first);
        Assert.All(_service.Tasks, task => Assert.True(task.IsFinished));
    }

    [Theory]
    [InlineData("C:\\data\\allowed\\a.txt", true)]
    [InlineData("C:\\data\\allowed-more\\a.txt", false)]
    [InlineData("C:\\data\\allowed\\private\\a.txt", false)]
    public void LocationScope_UsesDirectoryBoundaryAndExclusions(string path, bool expected)
    {
        var location = new FileLocation { Path = "C:\\data\\allowed", ExcludePatterns = ["private"] };
        Assert.Equal(expected, FilePathPolicy.IsWithinLocation(path, location));
    }

    private string WriteFile(string name, string contents)
    {
        string path = Path.Combine(_directory, name);
        File.WriteAllText(path, contents, new UTF8Encoding(false));
        return path;
    }

    private static void WriteZip(string path, IEnumerable<(string Name, string Content)> entries)
    {
        using ZipArchive archive = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach ((string name, string content) in entries)
        {
            using var writer = new StreamWriter(archive.CreateEntry(name).Open(), new UTF8Encoding(false));
            writer.Write(content);
        }
    }

    public void Dispose()
    {
        _service.Dispose();
        Directory.Delete(_directory, true);
    }
}
