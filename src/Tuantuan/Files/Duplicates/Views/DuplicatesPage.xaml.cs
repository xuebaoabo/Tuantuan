using System.ComponentModel;
using System.Windows.Controls;

namespace Tuantuan.Files.ToolPages;

/// <summary>运行时使用的工具页面；设计器仅显示内存中的演示数据。</summary>
public sealed partial class DuplicatesPage : UserControl
{
    public DuplicatesPage()
    {
        InitializeComponent();
        GroupsIcon.Content = FileUi.Icon("duplicates", 19, FileUi.Caramel);
        BytesIcon.Content = FileUi.Icon("trash", 19, FileUi.Caramel);
        SafetyIcon.Content = FileUi.Icon("shield", 19, FileUi.Caramel);
        if (DesignerProperties.GetIsInDesignMode(this)) GroupCards.Children.Add(ToolPageDesignData.CreateDuplicateGroup());
    }
}
