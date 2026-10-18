using System.ComponentModel;
using System.Windows.Controls;

namespace Tuantuan.Files.ToolPages.Editors;

/// <summary>执行前预览的真实内容布局，设计样本不执行任何磁盘操作。</summary>
public sealed partial class OperationPreviewEditor : UserControl
{
    public OperationPreviewEditor()
    {
        InitializeComponent();
        if (!DesignerProperties.GetIsInDesignMode(this)) return;
        var step = new OperationPreviewStep();
        step.IncludeCheck.Content = "移动 · 设备协议.pdf";
        step.SourceValue.Text = "原位置：D:\\下载\\设备协议.pdf";
        step.TargetValue.Text = "目标：D:\\工作文档\\设备协议.pdf";
        step.StatusValue.Text = "可执行（执行前复核）";
        StepCards.Children.Add(step);
    }
}
