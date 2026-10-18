using System.Windows.Controls;
using System.Windows.Media;

namespace Tuantuan.Files.Views;

/// <summary>仅供 d:DataContext 的内存样例；不创建数据库、文件、计时器或后台任务。</summary>
public sealed class FilePageDesignData
{
    public FileDesignRow[] Rows { get; } = [new(), new() { Name = "项目报销明细.xlsx", Extension = ".xlsx" }, new() { Name = "会议记录.md", Extension = ".md" }];
}

/// <summary>与实际行绑定名称一致的设计样例。</summary>
public sealed class FileDesignRow
{
    public string Name { get; set; } = "设备通信协议.pdf";
    public string Extension { get; set; } = ".pdf";
    public string Source => "示例项目 / 文档";
    public string SourceFolderPath => "示例项目 / 文档";
    public string SourceDirectory => "项目文档";
    public string Size => "2.3 MB";
    public string ModifiedShort => "10-16 12:00";
    public string StarGlyph => "☆";
    public string StarMenuText => "加入星标收藏";
    public Brush StarBrush => Brushes.SandyBrown;
    public bool IsChecked { get; set; }
    public bool IsSelectionMode { get; set; }
    public bool IsCurrent => false;
    public bool Inbox => true;
    public bool IsOrganized => false;
    public bool HasPendingItems => true;
    public string PendingLabel => "1 项待办";
    public string ClassifyText => "确认归入项目资料";
    public string StatusLabel => "✓ 已整理";
    public Brush StatusBrush => Brushes.SeaGreen;
    public bool HasContentMatch => false;
    public string ContentMatch => "";
    public object CardPreview => new TextBlock { Text = "本地文档预览示例", Height = 44, Foreground = Brushes.Gray };
    public FileMembershipLabel[] MembershipLabels => [new("项目资料", FileUi.PaleCaramel, FileUi.Caramel), new("#技术资料", FileUi.Sidebar, FileUi.Muted)];
}

/// <summary>列表和网格共用的可绑定集合／标签胶囊数据。</summary>
public sealed record FileMembershipLabel(string Name, Brush Background, Brush Foreground, string? FullName = null)
{
    /// <summary>简短分类胶囊的完整名称；没有层级时直接显示原名称。</summary>
    public string Tooltip => FullName ?? Name;
}
