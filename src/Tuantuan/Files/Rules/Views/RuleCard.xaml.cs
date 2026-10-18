using System.Windows.Controls;

namespace Tuantuan.Files.ToolPages;

/// <summary>规则卡片的实际布局；设计时仅加载本地 XAML。</summary>
public sealed partial class RuleCard : UserControl
{
    public RuleCard()
    {
        InitializeComponent();
        RuleIcon.Content = FileUi.Icon("rules", 19, FileUi.Caramel);
    }
}
