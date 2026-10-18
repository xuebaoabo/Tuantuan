using System.Windows;
using System.Windows.Controls;

namespace Tuantuan.Files.ToolPages;

/// <summary>在首次测量时确定列数，避免 SizeChanged 后改列数产生可见的布局跳动。</summary>
public sealed class AdaptiveLocationPanel : Panel
{
    private const double TwoColumnMinimumWidth = 820;
    private int _columns = 1;
    private readonly List<double> _rowHeights = [];

    protected override Size MeasureOverride(Size availableSize)
    {
        _columns = double.IsFinite(availableSize.Width) && availableSize.Width >= TwoColumnMinimumWidth ? 2 : 1;
        double columnWidth = double.IsFinite(availableSize.Width) ? availableSize.Width / _columns : 640;
        _rowHeights.Clear();
        for (int index = 0; index < InternalChildren.Count; index++)
        {
            UIElement child = InternalChildren[index];
            child.Measure(new Size(columnWidth, double.PositiveInfinity));
            int row = index / _columns;
            if (row == _rowHeights.Count) _rowHeights.Add(0);
            _rowHeights[row] = Math.Max(_rowHeights[row], child.DesiredSize.Height);
        }
        return new Size(double.IsFinite(availableSize.Width) ? availableSize.Width : columnWidth, _rowHeights.Sum());
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        double columnWidth = finalSize.Width / _columns;
        double top = 0;
        for (int index = 0; index < InternalChildren.Count; index++)
        {
            int row = index / _columns;
            InternalChildren[index].Arrange(new Rect(index % _columns * columnWidth, top, columnWidth, _rowHeights[row]));
            if (index % _columns == _columns - 1) top += _rowHeights[row];
        }
        return finalSize;
    }
}
