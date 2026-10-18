using System.Text;

namespace Tuantuan.Files;

internal enum FileSmartConfidence { Low, Medium, High }

/// <summary>本地分类建议；只描述可解释的线索，不代表已经完成分类或移动。</summary>
internal sealed record FileSmartSuggestion
{
    /// <summary>以“ / ”分隔的父级分类；空值表示顶层分类。</summary>
    public string ParentCategoryPath { get; init; } = "";
    public string CategoryName { get; init; } = "其他文件";
    public string Reason { get; init; } = "";
    public FileSmartConfidence Confidence { get; init; }
    /// <summary>正文片段实际参与了本条建议的依据；不是全文读取或分析的声明。</summary>
    public bool UsedContent { get; init; }
    public bool HasConflictingSignals { get; init; }
}

/// <summary>以固定的本地用途线索和文件类型生成建议，不读取文件、访问数据库或执行正文指令。</summary>
internal static class FileSmartClassifier
{
    internal const int MaximumContentCharacters = 32_768;
    private const int MinimumNameScore = 20;
    private const int SpecificNameScore = 30;
    private const int MinimumContentScore = 16;
    private const int ContentKeywordScore = 8;
    private const int CloseNameScoreDifference = 4;

    private static readonly CategoryPattern[] _categoryArray =
    [
        new("设备协议",
            ["通信协议", "通讯协议", "接口协议", "设备协议", "接口文档", "通信接口", "通讯接口", "接口控制", "报文格式", "寄存器表", "communication protocol", "interface protocol", "interface control document", "api reference"],
            ["isapi", "modbus", "mqtt", "rtsp", "opc ua", "canopen", "ethercat"],
            ["寄存器地址", "功能码", "校验码", "波特率", "数据帧", "报文头", "register address", "baud rate", "function code"]),
        new("合同协议",
            ["采购合同", "销售合同", "买卖合同", "服务合同", "劳动合同", "租赁合同", "采购协议", "服务协议", "合作协议", "保密协议", "购销协议", "购销合同", "劳动协议", "sales agreement", "purchase agreement", "service agreement", "non disclosure agreement"],
            ["合同", "contract", "agreement", "nda"],
            ["甲方", "乙方", "违约责任", "合同条款", "签订合同", "payment terms", "breach of contract"]),
        new("发票报销",
            ["增值税发票", "增值税电子发票", "电子发票", "报销单", "报销明细", "费用报销", "expense claim", "tax invoice"],
            ["发票", "报销", "invoice", "receipt", "reimbursement"],
            ["发票号码", "纳税人识别号", "价税合计", "开票日期", "报销金额", "invoice number", "tax amount"]),
        new("财务报表",
            ["财务报表", "资产负债表", "利润表", "现金流量表", "收支明细", "工资表", "财务预算", "财务报告", "financial statement", "balance sheet", "income statement", "cash flow"],
            ["账单", "对账单", "财务", "财报", "预算", "budget", "payroll"],
            ["营业收入", "营业利润", "资产总计", "负债合计", "期末余额", "本期发生额", "net income", "total assets"]),
        new("会议纪要",
            ["会议纪要", "会议记录", "会议议程", "meeting minutes", "meeting notes", "meeting agenda"],
            ["纪要", "minutes of meeting"],
            ["参会人员", "会议时间", "会议地点", "会议决议", "讨论事项", "出席人员", "meeting attendees", "action items"]),
        new("项目方案",
            ["项目方案", "技术方案", "实施方案", "设计方案", "项目计划", "需求文档", "需求说明", "可行性报告", "可行性研究", "project proposal", "project plan", "technical proposal", "requirements specification"],
            ["方案", "proposal", "roadmap"],
            ["项目背景", "项目目标", "实施计划", "需求分析", "验收标准", "project scope", "project milestones"]),
        new("说明指南",
            ["使用说明", "用户手册", "操作手册", "操作指南", "安装指南", "说明书", "产品手册", "user manual", "user guide", "installation guide", "operation manual"],
            ["手册", "说明文档", "manual"],
            ["操作步骤", "安装步骤", "使用方法", "故障排除", "安全须知", "troubleshooting", "getting started"]),
        new("简历证书",
            ["个人简历", "求职简历", "资格证书", "毕业证书", "学位证书", "认证证书", "curriculum vitae", "qualification certificate"],
            ["简历", "证书", "履历", "resume", "certificate", "cv"],
            ["工作经历", "教育背景", "求职意向", "证书编号", "颁发机构", "employment history", "education background"])
    ];

    /// <summary>
    /// 生成父级与子分类建议。contentText 仅接受调用方已获准使用的有效正文；最多分析前 32768 个字符，
    /// 不读取 ManagedFile.ContentText，也不把文件夹路径当作用途证据。现有同名集合只用于复用名称。
    /// </summary>
    public static FileSmartSuggestion Suggest(ManagedFile file, string? contentText, IReadOnlyList<FileCollection> existingCollections)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(existingCollections);
        string name = NormalizeSeparators(Path.GetFileNameWithoutExtension(file.Name));
        string content = "";
        if (!string.IsNullOrEmpty(contentText))
            content = NormalizeSeparators(contentText[..Math.Min(contentText.Length, MaximumContentCharacters)]);

        Candidate[] candidateArray = _categoryArray.Select(category => EvaluateCategory(category, name, content)).ToArray();
        Candidate? named = candidateArray.Where(candidate => candidate.NameScore >= MinimumNameScore)
            .OrderByDescending(candidate => candidate.NameScore)
            .ThenByDescending(candidate => candidate.ContentScore)
            .FirstOrDefault();
        Candidate? winner = named ?? candidateArray.Where(candidate => candidate.ContentScore >= MinimumContentScore)
            .OrderByDescending(candidate => candidate.ContentScore).FirstOrDefault();
        if (winner is null) return CreateTypeSuggestion(file, existingCollections);

        Candidate? competing = candidateArray.Where(candidate => candidate != winner &&
                (candidate.NameScore >= MinimumNameScore || candidate.ContentScore >= MinimumContentScore))
            .OrderByDescending(candidate => candidate.NameScore)
            .ThenByDescending(candidate => candidate.ContentScore).FirstOrDefault();
        bool hasConflict = competing is not null;
        bool hasSupportingContent = winner.ContentScore >= MinimumContentScore;
        bool hasConflictingContent = competing is not null && competing.NameScore < MinimumNameScore;
        bool usedContent = named is null || hasSupportingContent || hasConflictingContent;
        FileSmartConfidence confidence = named is null ? FileSmartConfidence.Medium : FileSmartConfidence.High;
        if (hasConflict)
        {
            bool hasCloseEvidence = named is null || competing!.NameScore >= winner.NameScore - CloseNameScoreDifference;
            confidence = hasCloseEvidence ? FileSmartConfidence.Low : FileSmartConfidence.Medium;
        }

        string reason = named is null
            ? $"正文片段包含{FormatEvidence(winner.ContentEvidence)}，建议归入“{winner.Category.Name}”"
            : $"文件名包含{FormatEvidence(winner.NameEvidence)}";
        if (named is not null && hasSupportingContent) reason += $"；正文片段包含{FormatEvidence(winner.ContentEvidence)}，提供相同用途线索";
        if (hasConflict)
        {
            string competingSource = hasConflictingContent ? "正文片段" : "文件名";
            reason += $"；{competingSource}另有“{competing!.Category.Name}”线索，请确认分类";
        }

        return new FileSmartSuggestion
        {
            ParentCategoryPath = GetParentCategory(winner.Category.Name),
            CategoryName = FindReusableName(winner.Category.Name, existingCollections),
            Reason = reason,
            Confidence = confidence,
            UsedContent = usedContent,
            HasConflictingSignals = hasConflict
        };
    }

    private static Candidate EvaluateCategory(CategoryPattern category, string name, string content)
    {
        string[] nameTitleArray = category.Titles.Where(term => ContainsTerm(name, term)).ToArray();
        string[] nameKeywordArray = category.Keywords.Where(term => ContainsTerm(name, term)).ToArray();
        string[] nameEvidenceArray = nameTitleArray.Concat(nameKeywordArray).Distinct(StringComparer.OrdinalIgnoreCase).Take(2).ToArray();
        int nameScore = 0;
        if (nameTitleArray.Length != 0) nameScore = SpecificNameScore + Math.Min(nameTitleArray.Length - 1, 2);
        else if (nameKeywordArray.Length != 0) nameScore = MinimumNameScore + Math.Min(nameKeywordArray.Length - 1, 2);

        string[] contentTitleArray = category.Titles.Where(term => ContainsTerm(content, term)).ToArray();
        string[] contentKeywordArray = category.Keywords.Concat(category.ContentKeywords)
            .Where(term => ContainsTerm(content, term)).Distinct(StringComparer.OrdinalIgnoreCase).Take(3).ToArray();
        int contentScore = Math.Min(contentTitleArray.Length, 2) * MinimumContentScore + contentKeywordArray.Length * ContentKeywordScore;
        string[] contentEvidenceArray = contentTitleArray.Concat(contentKeywordArray).Distinct(StringComparer.OrdinalIgnoreCase).Take(2).ToArray();
        return new Candidate(category, nameScore, contentScore, nameEvidenceArray, contentEvidenceArray);
    }

    private static FileSmartSuggestion CreateTypeSuggestion(ManagedFile file, IReadOnlyList<FileCollection> existingCollections)
    {
        string category = file.Extension switch
        {
            ".png" or ".jpg" or ".jpeg" or ".gif" or ".bmp" or ".webp" or ".svg" or ".tif" or ".tiff" or ".heic" or ".ico" or ".raw" => "图片",
            ".mp4" or ".avi" or ".mkv" or ".mov" or ".wmv" or ".webm" or ".m4v" or ".flv" => "视频",
            ".mp3" or ".wav" or ".flac" or ".aac" or ".ogg" or ".m4a" or ".wma" => "音频",
            ".zip" or ".rar" or ".7z" or ".tar" or ".gz" or ".bz2" or ".xz" => "压缩包",
            ".cs" or ".js" or ".ts" or ".jsx" or ".tsx" or ".py" or ".java" or ".c" or ".cpp" or ".h" or ".hpp" or ".go" or ".rs" or ".vue" or ".html" or ".css" or ".sql" or ".sh" or ".ps1" or ".json" or ".xml" or ".yaml" or ".yml" => "代码配置",
            ".xls" or ".xlsx" or ".csv" or ".tsv" or ".ods" => "表格",
            ".ppt" or ".pptx" or ".odp" => "演示文稿",
            ".doc" or ".docx" or ".pdf" or ".txt" or ".md" or ".rtf" or ".odt" => "文档",
            _ => "其他文件"
        };
        string reason = string.IsNullOrEmpty(file.Extension)
            ? "没有明确用途线索，也没有可识别的扩展名，请确认分类"
            : $"仅按 {file.Extension} 文件类型建议，尚无明确用途线索，请确认分类";
        return new FileSmartSuggestion { ParentCategoryPath = GetParentCategory(category),
            CategoryName = FindReusableName(category, existingCollections), Reason = reason, Confidence = FileSmartConfidence.Low };
    }

    private static string GetParentCategory(string category) => category switch
    {
        "设备协议" or "说明指南" or "代码配置" => "技术资料",
        "发票报销" or "财务报表" => "财务资料",
        "合同协议" => "商务资料",
        "会议纪要" or "项目方案" => "项目资料",
        "简历证书" => "个人资料",
        "图片" or "视频" or "音频" => "媒体素材",
        "文档" or "表格" or "演示文稿" => "办公资料",
        _ => "其他资料"
    };

    private static bool ContainsTerm(string text, string term)
    {
        int offset = 0;
        while (offset < text.Length)
        {
            int index = text.IndexOf(term, offset, StringComparison.OrdinalIgnoreCase);
            if (index < 0) return false;
            int end = index + term.Length;
            bool hasLeftBoundary = !char.IsAsciiLetterOrDigit(term[0]) || index == 0 || !char.IsAsciiLetterOrDigit(text[index - 1]);
            bool hasRightBoundary = !char.IsAsciiLetterOrDigit(term[^1]) || end == text.Length || !char.IsAsciiLetterOrDigit(text[end]);
            if (hasLeftBoundary && hasRightBoundary) return true;
            offset = index + 1;
        }
        return false;
    }

    private static string NormalizeSeparators(string text)
    {
        var builder = new StringBuilder(text.Length);
        foreach (char character in text)
        {
            if (character is '_' or '-' or '.' || char.IsWhiteSpace(character))
            {
                if (builder.Length > 0 && builder[^1] != ' ') builder.Append(' ');
            }
            else builder.Append(character);
        }
        return builder.ToString();
    }

    private static string FormatEvidence(IReadOnlyList<string> evidence) => string.Join("、", evidence.Select(term => $"“{term}”"));

    private static string FindReusableName(string categoryName, IReadOnlyList<FileCollection> existingCollections) =>
        existingCollections.FirstOrDefault(collection => string.Equals(collection.Name, categoryName, StringComparison.OrdinalIgnoreCase))?.Name ?? categoryName;

    private sealed record CategoryPattern(string Name, string[] Titles, string[] Keywords, string[] ContentKeywords);
    private sealed record Candidate(CategoryPattern Category, int NameScore, int ContentScore, IReadOnlyList<string> NameEvidence, IReadOnlyList<string> ContentEvidence);
}
