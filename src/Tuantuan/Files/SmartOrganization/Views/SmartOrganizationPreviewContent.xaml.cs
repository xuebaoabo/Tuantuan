using System.ComponentModel;
using System.Windows.Controls;

namespace Tuantuan.Files.Views;

/// <summary>智能整理建议的真实页面布局，设计样本完全在内存中。</summary>
public sealed partial class SmartOrganizationPreviewContent : UserControl
{
    public SmartOrganizationPreviewContent()
    {
        InitializeComponent();
        if (!DesignerProperties.GetIsInDesignMode(this)) return;
        var row = new SmartSuggestionRow();
        row.IncludeCheck.Content = "设备通信协议.pdf";
        row.ConfidenceText.Text = "依据明确";
        row.ReasonText.Text = "文件名和正文包含设备通信协议相关信息。";
        row.ParentChoice.Text = "技术资料 / 雷达项目";
        row.CategoryInput.Text = "设备协议";
        row.PathPreview.Text = "整理后：技术资料 / 雷达项目 / 设备协议";
        RowsHost.Children.Add(row);
    }
}
