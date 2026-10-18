using System.Windows;
using System.Windows.Controls;

namespace Tuantuan.Features;

/// <summary>聊天中的本地文件结果和一次确认入口，布局可独立在设计器打开。</summary>
public partial class ChatFileResultView : FeatureView
{
    /// <summary>只初始化 XAML，不查询文件或启动业务服务。</summary>
    public ChatFileResultView() => InitializeComponent();

    /// <summary>设计器使用的内存样例，不访问文件或索引。</summary>
    public static System.Collections.IEnumerable DesignResults { get; } = new[]
    {
        new { FileId = "design-contract", Name = "设备采购合同.pdf", Path = @"C:\工作\合同\设备采购合同.pdf", Membership = "合同 · #待确认" }
    };

    internal event Action<string>? OpenFileRequested;
    internal event Action<string>? LocateFileRequested;

    private void OnOpenFile(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string fileId }) OpenFileRequested?.Invoke(fileId);
    }

    private void OnLocateFile(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string fileId }) LocateFileRequested?.Invoke(fileId);
    }
}
