using System.Windows;
using System.Windows.Controls;

namespace Tuantuan.Features;

/// <summary>真实功能布局的共用基类；设计时资源由各布局的 XAML 声明。</summary>
public class FeatureView : UserControl
{
    public FeatureView()
    {
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;
    }
}
