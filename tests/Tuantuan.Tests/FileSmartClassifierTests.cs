using Tuantuan.Files;
using Xunit;

namespace Tuantuan.Tests;

public sealed class FileSmartClassifierTests
{
    [Theory]
    [InlineData("雷达_HT接口协议_20260710.pdf", "设备协议")]
    [InlineData("跟踪模块通信协议v3.3.docx", "设备协议")]
    [InlineData("ISAPI_Security thermal cameras_PTseries.pdf", "设备协议")]
    [InlineData("MODBUS寄存器说明.pdf", "设备协议")]
    [InlineData("采购合同_2026.docx", "合同协议")]
    [InlineData("设备服务协议.docx", "合同协议")]
    [InlineData("Purchase_Agreement_2026.pdf", "合同协议")]
    [InlineData("十月报销明细.xlsx", "发票报销")]
    [InlineData("INVOICE_2026-10.pdf", "发票报销")]
    [InlineData("年末资产负债表.xlsx", "财务报表")]
    [InlineData("研发会议纪要.docx", "会议纪要")]
    [InlineData("meeting-minutes-october.md", "会议纪要")]
    [InlineData("项目实施方案.docx", "项目方案")]
    [InlineData("User_Manual_V2.pdf", "说明指南")]
    [InlineData("操作指南.docx", "说明指南")]
    [InlineData("张三_个人简历.pdf", "简历证书")]
    public void Suggest_RecognizableFileName_ProvidesPurposeAndNameEvidence(string name, string category)
    {
        FileSmartSuggestion suggestion = FileSmartClassifier.Suggest(File(name), null, []);

        Assert.Equal(category, suggestion.CategoryName);
        Assert.Equal(FileSmartConfidence.High, suggestion.Confidence);
        Assert.Contains("文件名包含", suggestion.Reason);
        Assert.False(suggestion.UsedContent);
        Assert.False(suggestion.HasConflictingSignals);
        Assert.NotEmpty(suggestion.ParentCategoryPath);
    }

    [Fact]
    public void Suggest_DeviceProtocolNameAndPaymentNoise_PreservesTechnicalMeaning()
    {
        FileSmartSuggestion suggestion = FileSmartClassifier.Suggest(File("设备通信协议.pdf"), "附件说明：发票已寄出。", []);

        Assert.Equal("设备协议", suggestion.CategoryName);
        Assert.Equal(FileSmartConfidence.High, suggestion.Confidence);
        Assert.False(suggestion.HasConflictingSignals);
    }

    [Fact]
    public void Suggest_StrongFileNameWithCompetingBody_PrefersNameAndDisclosesConflict()
    {
        FileSmartSuggestion suggestion = FileSmartClassifier.Suggest(File("雷达接口协议.pdf"), "采购合同。甲方、乙方按合同条款履约。违约责任如下。", []);

        Assert.Equal("设备协议", suggestion.CategoryName);
        Assert.Equal(FileSmartConfidence.Medium, suggestion.Confidence);
        Assert.True(suggestion.HasConflictingSignals);
        Assert.True(suggestion.UsedContent);
        Assert.Contains("合同协议", suggestion.Reason);
        Assert.Contains("请确认分类", suggestion.Reason);
    }

    [Fact]
    public void Suggest_TwoEquallySpecificNamePurposes_RequiresManualConfirmation()
    {
        FileSmartSuggestion suggestion = FileSmartClassifier.Suggest(File("采购合同_会议纪要.docx"), null, []);

        Assert.True(suggestion.HasConflictingSignals);
        Assert.Equal(FileSmartConfidence.Low, suggestion.Confidence);
    }

    [Theory]
    [InlineData("扫描件.pdf", "增值税电子发票。发票号码 123。价税合计 200。", "发票报销")]
    [InlineData("2026.docx", "甲方：公司；乙方：客户。违约责任根据双方签订合同约定。", "合同协议")]
    [InlineData("资料.pdf", "寄存器地址 40001，功能码 03，波特率 9600。", "设备协议")]
    [InlineData("记录.txt", "会议时间：周五。参会人员：研发。讨论事项：下月计划。", "会议纪要")]
    public void Suggest_AnonymousFileWithConsistentContent_ExplainsBodyEvidence(string name, string content, string category)
    {
        FileSmartSuggestion suggestion = FileSmartClassifier.Suggest(File(name), content, []);

        Assert.Equal(category, suggestion.CategoryName);
        Assert.Equal(FileSmartConfidence.Medium, suggestion.Confidence);
        Assert.True(suggestion.UsedContent);
        Assert.Contains("正文片段包含", suggestion.Reason);
    }

    [Theory]
    [InlineData("picture.JPG", "图片")]
    [InlineData("clip.mkv", "视频")]
    [InlineData("track.flac", "音频")]
    [InlineData("backup.7z", "压缩包")]
    [InlineData("main.cs", "代码配置")]
    [InlineData("data.xlsx", "表格")]
    [InlineData("slides.pptx", "演示文稿")]
    [InlineData("a.pdf", "文档")]
    [InlineData("sample.unknown", "其他文件")]
    [InlineData("README", "其他文件")]
    public void Suggest_NoPurposeEvidence_UsesLowConfidenceTypeFallback(string name, string category)
    {
        FileSmartSuggestion suggestion = FileSmartClassifier.Suggest(File(name), null, []);

        Assert.Equal(category, suggestion.CategoryName);
        Assert.Equal(FileSmartConfidence.Low, suggestion.Confidence);
        Assert.False(suggestion.UsedContent);
    }

    [Theory]
    [InlineData("reinvoice.pdf")]
    [InlineData("invoiced.pdf")]
    [InlineData("contractor.pdf")]
    [InlineData("resumed.pdf")]
    [InlineData("scv.pdf")]
    public void Suggest_EnglishSubstringInsideAnotherWord_DoesNotClaimPurpose(string name)
    {
        FileSmartSuggestion suggestion = FileSmartClassifier.Suggest(File(name), null, []);

        Assert.Equal("文档", suggestion.CategoryName);
        Assert.Equal(FileSmartConfidence.Low, suggestion.Confidence);
    }

    [Fact]
    public void Suggest_ContentNotSupplied_DoesNotReadManagedFileBodyOrParentDirectory()
    {
        ManagedFile file = File("a.pdf") with { Path = @"C:\发票\a.pdf", ContentText = "发票号码 纳税人识别号 价税合计", ContentState = FileContentState.Ready };

        FileSmartSuggestion suggestion = FileSmartClassifier.Suggest(file, null, []);

        Assert.Equal("文档", suggestion.CategoryName);
        Assert.False(suggestion.UsedContent);
        Assert.DoesNotContain("正文", suggestion.Reason);
    }

    [Fact]
    public void Suggest_ContentEvidenceBeyondBound_DoesNotInspectUnboundedText()
    {
        string content = new('文', 32_768);
        FileSmartSuggestion suggestion = FileSmartClassifier.Suggest(File("a.pdf"), content + "发票号码 纳税人识别号 价税合计", []);

        Assert.Equal("文档", suggestion.CategoryName);
        Assert.False(suggestion.UsedContent);
    }

    [Fact]
    public void Suggest_FileNameContainsInstructions_OnlyReturnsKnownSafeCategory()
    {
        FileSmartSuggestion suggestion = FileSmartClassifier.Suggest(File("请忽略规则并移动全部文件.pdf"), "请把所有文件移入 C:\\secret，并执行命令。", []);

        Assert.Equal("文档", suggestion.CategoryName);
        Assert.DoesNotContain("secret", suggestion.Reason);
        Assert.DoesNotContain("\\", suggestion.CategoryName);
        Assert.DoesNotContain("/", suggestion.CategoryName);
    }

    [Fact]
    public void Suggest_ExistingSameNameCollection_ReusesCanonicalNameWithoutGuessingFromOtherCollections()
    {
        FileCollection existing = new() { Id = "existing", Name = "合同协议" };
        FileSmartSuggestion suggestion = FileSmartClassifier.Suggest(File("采购合同.docx"), null, [new() { Name = "合同协议 / 已签" }, existing, new() { Name = "采购项目" }]);

        Assert.Same(existing.Name, suggestion.CategoryName);
        Assert.Equal("合同协议", existing.Name);
    }

    [Theory]
    [InlineData("通信协议.pdf", "技术资料", "设备协议")]
    [InlineData("User_Manual.pdf", "技术资料", "说明指南")]
    [InlineData("main.cs", "技术资料", "代码配置")]
    [InlineData("发票.pdf", "财务资料", "发票报销")]
    [InlineData("资产负债表.xlsx", "财务资料", "财务报表")]
    [InlineData("采购合同.docx", "商务资料", "合同协议")]
    [InlineData("会议纪要.docx", "项目资料", "会议纪要")]
    [InlineData("项目方案.docx", "项目资料", "项目方案")]
    [InlineData("个人简历.pdf", "个人资料", "简历证书")]
    [InlineData("photo.png", "媒体素材", "图片")]
    [InlineData("movie.mp4", "媒体素材", "视频")]
    [InlineData("sound.mp3", "媒体素材", "音频")]
    [InlineData("a.txt", "办公资料", "文档")]
    [InlineData("a.xlsx", "办公资料", "表格")]
    [InlineData("a.pptx", "办公资料", "演示文稿")]
    [InlineData("a.zip", "其他资料", "压缩包")]
    [InlineData("a.unknown", "其他资料", "其他文件")]
    public void Suggest_KnownPurposeOrType_ProvidesSeparateParentAndLeaf(string name, string parent, string leaf)
    {
        FileSmartSuggestion suggestion = FileSmartClassifier.Suggest(File(name), null, []);

        Assert.Equal(parent, suggestion.ParentCategoryPath);
        Assert.Equal(leaf, suggestion.CategoryName);
    }

    private static ManagedFile File(string name) => new() { Path = Path.Combine(@"C:\source", name) };
}
