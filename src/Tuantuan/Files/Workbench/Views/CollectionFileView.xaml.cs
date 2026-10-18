using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;

namespace Tuantuan.Files.Views;

/// <summary>集合侧栏的文件入口；单击定位、双击请求打开，不在展开时访问磁盘。</summary>
public partial class CollectionFileView : UserControl
{
    public CollectionFileView() => InitializeComponent();

    internal event EventHandler? OpenRequested;

    /// <summary>文件身份校验成功后才创建完整菜单，后续打开复用该文件行自己的实例。</summary>
    internal FileContextMenu EnsureFileMenu()
    {
        if (SelectButton.ContextMenu is FileContextMenu existingMenu) return existingMenu;
        var menu = new FileContextMenu { ShowSelectionActions = false };
        menu.SetBinding(DataContextProperty, new Binding("PlacementTarget.DataContext")
        {
            RelativeSource = new RelativeSource(RelativeSourceMode.Self)
        });
        SelectButton.ContextMenu = menu;
        return menu;
    }

    private void OpenFileOnDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        // 在第二次按下前消费事件，避免 Button 再产生一次 Click 并重复定位。
        e.Handled = true;
        OpenRequested?.Invoke(this, EventArgs.Empty);
    }
}
