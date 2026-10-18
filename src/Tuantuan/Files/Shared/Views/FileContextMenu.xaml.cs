using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace Tuantuan.Files.Views;

/// <summary>列表与卡片共用的文件菜单；只绑定当前文件行的命令，不访问业务服务。</summary>
public partial class FileContextMenu : ContextMenu
{
    /// <summary>快搜只显示单文件操作，工作台保留筛选范围的批量选择入口。</summary>
    public static readonly DependencyProperty ShowSelectionActionsProperty = DependencyProperty.Register(
        nameof(ShowSelectionActions), typeof(bool), typeof(FileContextMenu),
        new PropertyMetadata(true, (source, _) => ((FileContextMenu)source).UpdateSelectionActions()));

    public FileContextMenu()
    {
        InitializeComponent();
        UpdateSelectionActions();
    }

    /// <summary>是否显示选择本页、清空选择等工作台范围操作。</summary>
    public bool ShowSelectionActions
    {
        get => (bool)GetValue(ShowSelectionActionsProperty);
        set => SetValue(ShowSelectionActionsProperty, value);
    }

    private void UpdateSelectionActions()
    {
        if (SelectPageItem is null) return;
        Visibility visibility = ShowSelectionActions ? Visibility.Visible : Visibility.Collapsed;
        SelectionActionsSeparator.Visibility = visibility;
        SelectPageItem.Visibility = visibility;
        ClearSelectionItem.Visibility = visibility;
        ShowAllFilesItem.Visibility = visibility;
        if (ShowSelectionActions)
            SelectAllResultsItem.SetBinding(VisibilityProperty, new Binding("HasMoreResults")
            { Converter = (IValueConverter)Resources["BooleanVisibility"] });
        else SelectAllResultsItem.Visibility = Visibility.Collapsed;
    }
}
