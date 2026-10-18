using System.ComponentModel;
using System.Windows.Controls;

namespace Tuantuan.Files.ToolPages;

/// <summary>运行时使用的工具页面；设计器仅显示内存中的演示数据。</summary>
public sealed partial class RulesPage : UserControl
{
    public RulesPage()
    {
        InitializeComponent();
        if (DesignerProperties.GetIsInDesignMode(this)) RuleCards.Children.Add(ToolPageDesignData.CreateRuleCard());
    }
}
