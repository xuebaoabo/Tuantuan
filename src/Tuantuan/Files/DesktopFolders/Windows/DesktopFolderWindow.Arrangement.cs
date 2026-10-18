using System.Windows;
using System.Windows.Media;
using Tuantuan.Desktop;

namespace Tuantuan.Files;

public partial class DesktopFolderWindow
{
    private DesktopFolderDockLayoutPlacement? _dockLayoutPlacement;
    private FileDesktopFolderDockEdge _dockLayoutEdge;
    private Rect[] _dockPeerExclusionArray = [];

    internal event Action? DockLayoutChanged;
    internal event Action<DesktopFolderWindow>? DockRevealed;

    internal bool HasDockInteraction => _isExecuting || _isDragging || FolderMenu.IsOpen || FolderStack.HasOpenContextMenu;

    internal bool TryGetDockLayoutContext(out DesktopFolderDockLayoutItem item, out DesktopInterop.PixelRect work,
        out FileDesktopFolderDockEdge edge)
    {
        item = default!;
        work = default;
        edge = FileDesktopFolderDockEdge.None;
        if (IsClosed || _closingPlacement || !HasConfirmedEdgeDock
            || _dockPosition?.TryReadGeometry(out DesktopFolderNativeBounds bounds, out work) != true) return false;
        DpiScale dpi = VisualTreeHelper.GetDpi(this);
        edge = _placement!.DockEdge;
        bool vertical = edge is FileDesktopFolderDockEdge.Left or FileDesktopFolderDockEdge.Right;
        double center = vertical ? bounds.Top + bounds.Height / 2d : bounds.Left + bounds.Width / 2d;
        if (FolderStack.TryFindResource("FolderFrontGeometry") is Geometry front && !front.Bounds.IsEmpty)
        {
            // 使用文件夹前盖的固定几何中心，避免收起后布局无效或悬停动画让标签沿边缘跳动。
            center = vertical
                ? bounds.Top + (RootPanel.Margin.Top + front.Bounds.Y + front.Bounds.Height / 2) * dpi.DpiScaleY
                : bounds.Left + (RootPanel.Margin.Left + front.Bounds.X + front.Bounds.Width / 2) * dpi.DpiScaleX;
        }
        item = new(NodeKey, bounds.Width, bounds.Height, dpi.DpiScaleX, dpi.DpiScaleY, bounds.Left, bounds.Top, center);
        return true;
    }

    internal bool ApplyDockLayout(DesktopFolderDockLayoutPlacement placement)
    {
        if (HasDockInteraction || !TryGetDockLayoutContext(out DesktopFolderDockLayoutItem item, out _, out var edge)
            || placement.NodeKey != NodeKey || placement.WindowLeft != item.WindowLeft || placement.WindowTop != item.WindowTop) return false;
        _dockLayoutPlacement = placement;
        _dockLayoutEdge = edge;
        DockHandle.Visibility = Visibility.Visible;
        ApplyDockHandleLayout();
        return true;
    }

    private void ApplyDockHandleLayout()
    {
        if (_dockLayoutPlacement is not { } placement || _dockLayoutEdge != _visibleDockEdge) return;
        DpiScale dpi = VisualTreeHelper.GetDpi(this);
        DockHandle.HorizontalAlignment = HorizontalAlignment.Left;
        DockHandle.VerticalAlignment = VerticalAlignment.Top;
        DockHandle.Margin = new Thickness(placement.HandleLeft / dpi.DpiScaleX, placement.HandleTop / dpi.DpiScaleY, 0, 0);
        DockHandle.Width = placement.HandleWidth / dpi.DpiScaleX;
        DockHandle.Height = placement.HandleHeight / dpi.DpiScaleY;
    }

    internal void ApplyDockPeerExclusions(IReadOnlyList<DesktopFolderDockLayoutPlacement> placements)
    {
        if (_dockLayoutPlacement is not { } own) return;
        DpiScale dpi = VisualTreeHelper.GetDpi(this);
        var content = new Rect(0, 0, Math.Max(0, Width - RootPanel.Margin.Left - RootPanel.Margin.Right),
            Math.Max(0, Height - RootPanel.Margin.Top - RootPanel.Margin.Bottom));
        Rect[] exclusions = placements.Where(peer => peer.NodeKey != NodeKey).Select(peer => new Rect(
            (peer.WindowLeft + peer.HandleLeft - own.WindowLeft) / dpi.DpiScaleX - RootPanel.Margin.Left - 2,
            (peer.WindowTop + peer.HandleTop - own.WindowTop) / dpi.DpiScaleY - RootPanel.Margin.Top - 2,
            peer.HandleWidth / dpi.DpiScaleX + 4, peer.HandleHeight / dpi.DpiScaleY + 4))
            .Where(rect => rect.IntersectsWith(content)).ToArray();
        if (_dockPeerExclusionArray.SequenceEqual(exclusions)) return;
        _dockPeerExclusionArray = exclusions;
        if (exclusions.Length == 0) { RootPanel.Clip = null; return; }
        // 为同侧的其他标签留出透明命中区域，展开内容不会挡住其名称或鼠标入口。
        Geometry clip = new RectangleGeometry(content);
        foreach (Rect exclusion in exclusions)
            clip = new CombinedGeometry(GeometryCombineMode.Exclude, clip, new RectangleGeometry(exclusion));
        clip.Freeze();
        RootPanel.Clip = clip;
    }

    internal void CollapseForDockPeer()
    {
        if (!IsClosed && HasConfirmedEdgeDock && !HasDockInteraction && !_isDockCollapsed)
            UpdateDockingVisuals(collapsed: true);
    }
}
