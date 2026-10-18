using System.ComponentModel;
using System.Windows.Controls;

namespace Tuantuan.Files.ToolPages;

/// <summary>运行时使用的工具页面；设计器仅显示内存中的演示数据。</summary>
public sealed partial class LocationsPage : UserControl
{
    public LocationsPage()
    {
        InitializeComponent();
        if (DesignerProperties.GetIsInDesignMode(this)) LocationCards.Children.Add(ToolPageDesignData.CreateLocationCard());
    }
}
