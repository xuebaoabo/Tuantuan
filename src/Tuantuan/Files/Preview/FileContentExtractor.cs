using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;

namespace Tuantuan.Files;

/// <summary>只读提取本地原文，不运行宏、脚本、外部关系或 OCR；调用方负责正文授权。</summary>
internal static class FileContentExtractor
{
    internal const long MaximumFileBytes = 32 * 1024 * 1024;
    internal const int MaximumTextCharacters = 2_000_000;
    private const long MaximumXmlBytes = 16 * 1024 * 1024;
    private const int MaximumPdfPages = 1000;
    private static readonly HashSet<string> TextExtensionSet = new(StringComparer.OrdinalIgnoreCase)
        { ".txt", ".md", ".csv", ".json" };

    /// <summary>读取有限大小的文档。超限、不支持、受限和失败均不产生可供规则判断的有效正文。</summary>
    internal static FileContentResult Extract(string path, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var source = new FileInfo(path);
        source.Refresh();
        if (!source.Exists) return new(FileContentState.Failed, "", "文件不存在或暂时离线。");
        const FileAttributes recallOnOpen = (FileAttributes)0x00040000;
        const FileAttributes recallOnDataAccess = (FileAttributes)0x00400000;
        if ((source.Attributes & (FileAttributes.Offline | FileAttributes.Encrypted | recallOnOpen | recallOnDataAccess)) != 0)
            return new(FileContentState.Restricted, "", "加密或仅在线文件不自动读取，请先在原应用解密或下载。");
        if (source.Length > MaximumFileBytes)
            return new(FileContentState.Restricted, "", "文件超过 32 MiB 正文提取限制，可使用原应用打开。");
        string extension = source.Extension.ToLowerInvariant();
        if (!TextExtensionSet.Contains(extension) && extension is not ".docx" and not ".xlsx" and not ".pdf")
            return new(FileContentState.Unsupported, "", "此格式支持文件管理，但不支持正文提取。");
        try
        {
            // 不共享写入和删除；提取过程中来源不能被悄悄替换。
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            string text = extension switch
            {
                ".docx" => ExtractDocument(stream, cancellationToken),
                ".xlsx" => ExtractWorkbook(stream, cancellationToken),
                ".pdf" => ExtractPdf(stream, cancellationToken),
                _ => ExtractPlainText(stream, cancellationToken)
            };
            cancellationToken.ThrowIfCancellationRequested();
            if (text.Length > MaximumTextCharacters)
                return new(FileContentState.Restricted, "", "正文超过 200 万字符限制，未把部分内容用作完整搜索或规则依据。");
            if (extension == ".pdf" && string.IsNullOrWhiteSpace(text))
                return new(FileContentState.Unsupported, "", "PDF 未包含可提取文字，可能是扫描件；本版不执行 OCR。");
            return new(FileContentState.Ready, text, "");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or XmlException
            or InvalidOperationException or ArgumentException || exception.GetType().Namespace?.StartsWith("UglyToad", StringComparison.Ordinal) == true)
        {
            return new(FileContentState.Failed, "", "正文提取失败（文件可能被占用、加密或格式损坏）：" + exception.Message);
        }
    }

    private static string ExtractPlainText(Stream stream, CancellationToken cancellationToken)
    {
        using var reader = new StreamReader(stream, new UTF8Encoding(false, true), true, leaveOpen: true);
        var text = new StringBuilder();
        char[] buffer = new char[8192];
        int read;
        while ((read = reader.Read(buffer)) > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            text.Append(buffer, 0, read);
            CheckTextLimit(text);
        }
        if (text.ToString().Contains('\0')) throw new InvalidDataException("文件含二进制内容，不是受支持的文本。");
        return text.ToString();
    }

    private static string ExtractDocument(Stream stream, CancellationToken cancellationToken)
    {
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read, true);
        var text = new StringBuilder();
        ZipArchiveEntry main = archive.GetEntry("word/document.xml") ?? throw new InvalidDataException("DOCX 缺少正文。");
        XNamespace word = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
        foreach (ZipArchiveEntry entry in archive.Entries.Where(entry => entry == main ||
            entry.FullName.StartsWith("word/header", StringComparison.Ordinal) ||
            entry.FullName.StartsWith("word/footer", StringComparison.Ordinal) ||
            entry.FullName is "word/footnotes.xml" or "word/endnotes.xml"))
        {
            cancellationToken.ThrowIfCancellationRequested();
            XDocument document = LoadXml(entry);
            int paragraph = 0;
            foreach (XElement line in document.Descendants(word + "p"))
            {
                cancellationToken.ThrowIfCancellationRequested();
                string value = string.Concat(line.Descendants(word + "t").Select(element => element.Value));
                if (value.Length == 0) continue;
                text.Append('[').Append(entry.FullName).Append(" 段 ").Append(++paragraph).Append("] ").AppendLine(value);
                CheckTextLimit(text);
            }
        }
        return text.ToString();
    }

    private static string ExtractWorkbook(Stream stream, CancellationToken cancellationToken)
    {
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read, true);
        XNamespace sheet = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        string[] sharedStringArray = archive.GetEntry("xl/sharedStrings.xml") is { } strings
            ? LoadXml(strings).Descendants(sheet + "si").Select(item => string.Concat(item.Descendants(sheet + "t").Select(part => part.Value))).ToArray()
            : [];
        var text = new StringBuilder();
        foreach (ZipArchiveEntry entry in archive.Entries.Where(entry => entry.FullName.StartsWith("xl/worksheets/sheet", StringComparison.Ordinal)
                     && entry.FullName.EndsWith(".xml", StringComparison.Ordinal)))
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (XElement cell in LoadXml(entry).Descendants(sheet + "c"))
            {
                cancellationToken.ThrowIfCancellationRequested();
                string value = cell.Element(sheet + "v")?.Value ?? string.Concat(cell.Descendants(sheet + "t").Select(item => item.Value));
                if ((string?)cell.Attribute("t") == "s" && int.TryParse(value, out int index))
                    value = index >= 0 && index < sharedStringArray.Length ? sharedStringArray[index] : "";
                if (value.Length == 0) continue;
                text.Append('[').Append(entry.FullName).Append(' ').Append((string?)cell.Attribute("r")).Append("] ").AppendLine(value);
                CheckTextLimit(text);
            }
        }
        return text.ToString();
    }

    private static XDocument LoadXml(ZipArchiveEntry entry)
    {
        if (entry.Length > MaximumXmlBytes) throw new InvalidDataException("文档解压后的 XML 超过 16 MiB 限制。");
        using Stream stream = entry.Open();
        using XmlReader reader = XmlReader.Create(stream, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = MaximumXmlBytes,
            MaxCharactersFromEntities = 0, IgnoreComments = true
        });
        return XDocument.Load(reader);
    }

    private static string ExtractPdf(Stream stream, CancellationToken cancellationToken)
    {
        using PdfDocument document = PdfDocument.Open(stream);
        if (document.IsEncrypted) throw new InvalidDataException("加密 PDF 不提取正文，请在原应用解密后重新收纳。");
        if (document.NumberOfPages > MaximumPdfPages) throw new InvalidDataException("PDF 超过 1000 页提取限制。");
        var text = new StringBuilder();
        foreach (var page in document.GetPages())
        {
            cancellationToken.ThrowIfCancellationRequested();
            string pageText = ContentOrderTextExtractor.GetText(page);
            if (string.IsNullOrWhiteSpace(pageText)) continue;
            text.Append("[第 ").Append(page.Number).AppendLine(" 页]").AppendLine(pageText);
            CheckTextLimit(text);
        }
        return text.ToString();
    }

    private static void CheckTextLimit(StringBuilder text)
    {
        if (text.Length > MaximumTextCharacters) throw new InvalidDataException("正文超过 200 万字符限制，未保存部分索引。");
    }
}

internal sealed record FileContentResult(FileContentState State, string Text, string Error);
