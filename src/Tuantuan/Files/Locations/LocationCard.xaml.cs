using System.Windows.Controls;

namespace Tuantuan.Files.ToolPages;

/// <summary>守护目录卡片的可设计布局，不负责读取目录或授权。</summary>
public sealed partial class LocationCard : UserControl
{
    public LocationCard()
    {
        InitializeComponent();
        FolderIcon.Content = FileUi.Icon("folder", 19, FileUi.Caramel);
    }
}
