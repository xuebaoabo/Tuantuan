using System.ComponentModel;
using System.Windows.Controls;

namespace Tuantuan.Files.ToolPages.Editors;

/// <summary>重复回收确认内容的真实布局，仅展示核对结果。</summary>
public sealed partial class DuplicateRecycleEditor : UserControl
{
    public DuplicateRecycleEditor()
    {
        InitializeComponent();
        if (!DesignerProperties.GetIsInDesignMode(this)) return;
        var card = new DuplicateRecycleGroup();
        card.KeptPaths.ItemsSource = new[] { "D:\\工作文档\\设备协议.pdf" };
        card.RecycledPaths.ItemsSource = new[] { "D:\\下载\\设备协议.pdf\n关联 0 个事项；事项保留，文件身份标记失联。" };
        GroupCards.Children.Add(card);
    }
}
