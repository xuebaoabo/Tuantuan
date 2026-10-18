namespace Tuantuan.Files.Views;

/// <summary>桌面文件夹快捷列表的内存设计样例，不读取服务、磁盘或数据库。</summary>
public sealed class DesktopFolderLauncherDesignData
{
    /// <summary>供独立 XAML 设计器显示的文件夹名称、逻辑路径和摘要。</summary>
    public FolderSample[] Folders { get; } =
    [
        new("设备协议", "工作文档 / 设备协议", "28 份文件 · 桌面"),
        new("项目图片", "工作文档 / 项目图片", "20 份文件 · 悬浮"),
        new("生活资料", "生活资料", "7 份文件 · 桌面")
    ];

    /// <summary>设计期只读文件夹条目。</summary>
    public sealed record FolderSample(string Name, string LogicalPath, string Summary);
}
