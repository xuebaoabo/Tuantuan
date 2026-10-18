using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Tuantuan.Files.ToolPages;

/// <summary>重复副本行；保留同一个控件实例，仅更新选择外观。</summary>
public sealed partial class DuplicateMemberRow : UserControl
{
    private bool? _selectedForRecycle;

    public DuplicateMemberRow()
    {
        InitializeComponent();
        UpdateSelection(false);
    }

    internal void UpdateSelection(bool selectedForRecycle)
    {
        if (_selectedForRecycle == selectedForRecycle) return;
        _selectedForRecycle = selectedForRecycle;
        FileUi.SetThemeBrush(FileName, System.Windows.Controls.Control.ForegroundProperty, selectedForRecycle ? FileUi.Muted : FileUi.Ink);
        FileName.TextDecorations = selectedForRecycle ? TextDecorations.Strikethrough : null;
        FileUi.SetThemeBrush(RowSurface, System.Windows.Controls.Control.BackgroundProperty, FileUi.Brush(selectedForRecycle ? "#FEF9F8" : "#F8FBF9"));
        if (selectedForRecycle) KeepButton.Background = Brushes.Transparent;
        else KeepButton.SetResourceReference(System.Windows.Controls.Control.BackgroundProperty, "Files.SuccessButtonBackground");
        FileUi.SetThemeBrush(KeepButton, System.Windows.Controls.Control.ForegroundProperty, selectedForRecycle ? FileUi.Muted : Brushes.White);
        FileUi.SetThemeBrush(RecycleButton, System.Windows.Controls.Control.BackgroundProperty, selectedForRecycle ? FileUi.Brush("#D6574E") : Brushes.Transparent);
        FileUi.SetThemeBrush(RecycleButton, System.Windows.Controls.Control.ForegroundProperty, selectedForRecycle ? Brushes.White : FileUi.Muted);
        KeepIcon.Content = FileUi.Icon("shield", 13, KeepButton.Foreground);
        RecycleIcon.Content = FileUi.Icon("trash", 13, RecycleButton.Foreground);
    }
}
