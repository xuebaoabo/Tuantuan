using System.Windows.Controls;

namespace Tuantuan.Files.Views;

/// <summary>文件助手真实窗口外壳，构造仅加载 XAML，供设计器和运行时共同使用。</summary>
public partial class FilesWorkbenchView : UserControl
{
    public FilesWorkbenchView() => InitializeComponent();
}
