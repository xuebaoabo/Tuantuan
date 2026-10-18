using System.Windows;
using System.Windows.Controls;

namespace Tuantuan.Files.Views;

/// <summary>在 Measure 阶段确定筛选栏的单双行布局，避免先绘制一行再由 SizeChanged 改成两行。</summary>
public sealed class FileFilterPanel : Panel
{
    protected override Size MeasureOverride(Size availableSize)
    {
        if (Children.Count != 3) return new Size();
        double width = double.IsFinite(availableSize.Width) ? availableSize.Width : 800;
        Children[1].Measure(new Size(width, double.PositiveInfinity));
        Children[2].Measure(new Size(width, double.PositiveInfinity));
        bool compact = width < 650;
        double remaining = width - Children[2].DesiredSize.Width - 10 - (compact ? 0 : Children[1].DesiredSize.Width + 8);
        Children[0].Measure(new Size(Math.Max(0, remaining), double.PositiveInfinity));
        double top = Math.Max(Children[0].DesiredSize.Height, Children[2].DesiredSize.Height);
        return new Size(width, compact ? top + 8 + Children[1].DesiredSize.Height : Math.Max(top, Children[1].DesiredSize.Height));
    }
    protected override Size ArrangeOverride(Size finalSize)
    {
        if (Children.Count != 3) return finalSize;
        bool compact = finalSize.Width < 650;
        double actions = Children[2].DesiredSize.Width;
        double categories = Children[1].DesiredSize.Width;
        double search = Math.Max(0, finalSize.Width - actions - 10 - (compact ? 0 : categories + 8));
        double top = compact ? Math.Max(Children[0].DesiredSize.Height, Children[2].DesiredSize.Height) : finalSize.Height;
        Children[0].Arrange(new Rect(0, 0, search, top));
        Children[2].Arrange(new Rect(Math.Max(0, finalSize.Width - actions), 0, actions, top));
        Children[1].Arrange(compact ? new Rect(0, top + 8, categories, Children[1].DesiredSize.Height) : new Rect(search + 10, 0, categories, top));
        return finalSize;
    }
}
