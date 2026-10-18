using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Tuantuan.Files.Views;

/// <summary>使文件卡片紧接在同网格的子文件夹卡片之后继续流式换行，消除独立分区的断行留白。</summary>
public sealed class FolderContinuationWrapPanel : Panel
{
    protected override Size MeasureOverride(Size availableSize)
    {
        int leading = GetLeadingFolderCount();
        double itemWidth = 242, itemHeight = 198;
        foreach (UIElement child in InternalChildren)
        {
            child.Measure(availableSize);
            if (child.DesiredSize.Width > 0) itemWidth = child.DesiredSize.Width;
            if (child.DesiredSize.Height > 0) itemHeight = child.DesiredSize.Height;
        }
        int columns = double.IsFinite(availableSize.Width) && itemWidth > 0
            ? Math.Max(1, (int)Math.Floor((availableSize.Width + 0.5) / itemWidth)) : 4;
        int totalSlots = leading + InternalChildren.Count;
        int totalRows = totalSlots == 0 ? 0 : (totalSlots + columns - 1) / columns;
        double width = double.IsFinite(availableSize.Width) ? availableSize.Width : Math.Min(Math.Max(1, totalSlots), columns) * itemWidth;
        return new Size(width, totalRows * itemHeight);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        int leading = GetLeadingFolderCount();
        double itemWidth = 242, itemHeight = 198;
        if (InternalChildren.Count > 0)
        {
            if (InternalChildren[0].DesiredSize.Width > 0) itemWidth = InternalChildren[0].DesiredSize.Width;
            if (InternalChildren[0].DesiredSize.Height > 0) itemHeight = InternalChildren[0].DesiredSize.Height;
        }
        int columns = itemWidth > 0 ? Math.Max(1, (int)Math.Floor((finalSize.Width + 0.5) / itemWidth)) : 4;
        for (int index = 0; index < InternalChildren.Count; index++)
        {
            UIElement child = InternalChildren[index];
            int slot = leading + index;
            int column = slot % columns;
            int row = slot / columns;
            child.Arrange(new Rect(column * itemWidth, row * itemHeight, child.DesiredSize.Width, child.DesiredSize.Height));
        }
        return finalSize;
    }

    private int GetLeadingFolderCount()
    {
        for (DependencyObject? current = this; current is not null; current = VisualTreeHelper.GetParent(current))
        {
            if (current is not Grid grid) continue;
            foreach (UIElement element in grid.Children)
            {
                if (element is not Panel { Visibility: Visibility.Visible } section) continue;
                foreach (UIElement sectionChild in section.Children)
                    if (sectionChild is ItemsControl folderList) return folderList.Items.Count;
            }
        }
        return 0;
    }
}

/// <summary>文件夹卡片页的设计期内存样例；不访问文件、数据库或桌面窗口。</summary>
public sealed class DesktopFolderFilesDesignData
{
    /// <summary>用于预览逐层导航的路径。</summary>
    public BreadcrumbSample[] Breadcrumbs { get; } =
        [new("work", "工作文档", false), new("protocol", "安防产品项目组", true)];

    /// <summary>当前层的两个子文件夹。</summary>
    public FolderSample[] Folders { get; } =
    [
        new("backpack", "文档中文版合集", "14 份文件", "工作文档 / 安防产品项目组 / 文档中文版合集", "14 项"),
        new("radar", "产品宣发与实拍图库", "8 份文件", "工作文档 / 安防产品项目组 / 产品宣发与实拍图库", "8 项")
    ];

    /// <summary>与运行时卡片绑定名称相同的示例文件。</summary>
    public FileSample[] Files { get; } =
    [
        new("Access Control Event Types.pdf", ".pdf", "PDF", "1.25 MB", "ISAPI_SECURITY", "10-18 14:30", "★"),
        new("系统接入技术规范_中文版.docx", ".docx", "DOCX", "420.5 KB", "文档中文版合集", "10-16 16:08"),
        new("Field Dictionary_中文版.xlsx", ".xlsx", "XLSX", "95.8 KB", "文档中文版合集", "10-17 09:20"),
        new("2026 智能安防产品路线图.pptx", ".pptx", "PPTX", "8.40 MB", "方案汇报", "10-15 11:45"),
        new("双光谱热成像摄像机_渲染图.png", ".png", "PNG", "3.62 MB", "2560×1440", "10-15 11:45"),
        new("智慧园区门禁布防实景图.jpg", ".jpg", "JPG", "1.85 MB", "1920×1080", "10-15 11:45")
    ];

    /// <summary>设计期路径片段；命令为空，不执行导航。</summary>
    public sealed record BreadcrumbSample(string Key, string Name, bool IsCurrent)
    {
        /// <summary>设计期不执行实际导航。</summary>
        public ICommand? OpenCommand => null;
    }

    /// <summary>设计期子文件夹名称及摘要。</summary>
    public sealed record FolderSample(string Key, string Name, string Summary, string FullName, string BadgeText = "");

    /// <summary>设计期文件的显示信息与分类摘要。</summary>
    public sealed class FileSample(string name, string extension, string kindLabel, string detail, string membershipSummary, string modifiedText, string starGlyph = "")
    {
        /// <summary>复用运行时卡片的 Visual 绑定结构。</summary>
        public FileVisualSample Visual { get; } = new(name, extension, kindLabel, detail, starGlyph);

        /// <summary>当前集合和标签的简短显示。</summary>
        public string MembershipSummary { get; } = membershipSummary;

        /// <summary>示例修改时间。</summary>
        public string ModifiedText { get; } = modifiedText;
    }

    /// <summary>仅提供卡片外观数据，不读取原文件缩略图。</summary>
    public sealed record FileVisualSample(string Name, string Extension, string KindLabel, string Detail, string StarGlyph)
    {
        /// <summary>用于设计器提示的虚构本地路径。</summary>
        public string Path => @"C:\示例项目\设备协议\" + Name;

        /// <summary>样例不读取文件缩略图。</summary>
        public ImageSource? Thumbnail => null;

        /// <summary>显示轻量文件类型占位图。</summary>
        public bool HasThumbnail => false;

        /// <summary>与运行时一致的文件视觉分类。</summary>
        public string VisualKind { get; } = DesktopFolderWindow.DesktopFileRow.ClassifyVisualKind(Extension);

        /// <summary>文件类型对应的顶部环境柔光。</summary>
        public Brush GlowBrush { get; } = DesktopFolderWindow.DesktopFileRow.CreateGlow(DesktopFolderWindow.DesktopFileRow.ClassifyVisualKind(Extension));

        /// <summary>文件类型对应的徽章背景色。</summary>
        public Brush BadgeBackground { get; } = DesktopFolderWindow.DesktopFileRow.CreateBadgeBackground(DesktopFolderWindow.DesktopFileRow.ClassifyVisualKind(Extension));

        /// <summary>微缩纸页顶部装饰线配色。</summary>
        public Brush AccentLineBrush { get; } = DesktopFolderWindow.DesktopFileRow.CreateAccentLine(DesktopFolderWindow.DesktopFileRow.ClassifyVisualKind(Extension));

        /// <summary>右上角轻量角标（如“中”或图片格式）。</summary>
        public string CornerTag { get; } = Name.Contains("中文", StringComparison.OrdinalIgnoreCase) ? "中"
            : DesktopFolderWindow.DesktopFileRow.ClassifyVisualKind(Extension) == "Image" ? KindLabel : "";

        /// <summary>是否显示右上角轻量角标。</summary>
        public bool HasCornerTag => CornerTag.Length > 0;
    }
}
