using System.Windows.Controls;

namespace Tuantuan.Files.Views;

/// <summary>收纳选项的真实 XAML 表单；设计器构造不访问磁盘或服务。</summary>
public sealed partial class FolderIntakeOptionsView : UserControl
{
    public FolderIntakeOptionsView() => InitializeComponent();
}
