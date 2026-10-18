using Tuantuan.Desktop;

namespace Tuantuan.Files;

/// <summary>通过可注入的原生坐标边界恢复停靠；重新读取并核验位置后才返回成功。</summary>
internal sealed class DesktopFolderDockPosition(
    Func<DesktopFolderNativeBounds?> readBounds,
    Func<DesktopFolderNativeBounds, DesktopInterop.PixelRect?> readWorkingArea,
    Action<int, int> moveWindow)
{
    internal bool TryReadGeometry(out DesktopFolderNativeBounds bounds, out DesktopInterop.PixelRect work)
    {
        bounds = default;
        work = default;
        if (readBounds() is not { Width: > 0, Height: > 0 } current
            || readWorkingArea(current) is not { Width: > 0, Height: > 0 } area) return false;
        bounds = current;
        work = area;
        return true;
    }

    internal bool TryRestore(FileDesktopFolderDockEdge requestedEdge, out FileDesktopFolderDockEdge confirmedEdge)
    {
        confirmedEdge = FileDesktopFolderDockEdge.None;
        if (requestedEdge == FileDesktopFolderDockEdge.None || !Enum.IsDefined(requestedEdge)
            || readBounds() is not { Width: > 0, Height: > 0 } bounds
            || readWorkingArea(bounds) is not { Width: > 0, Height: > 0 } work) return false;

        FileDesktopFolderDockEdge edge = requestedEdge;
        if (edge == FileDesktopFolderDockEdge.Right && bounds.Width > work.Width) edge = FileDesktopFolderDockEdge.Left;
        if (edge == FileDesktopFolderDockEdge.Bottom && bounds.Height > work.Height) edge = FileDesktopFolderDockEdge.Top;
        DesktopFolderNativePoint point = DesktopFolderDockGeometry.Align(bounds, work, edge);
        if (bounds.Left != point.X || bounds.Top != point.Y) moveWindow(point.X, point.Y);
        if (readBounds() is not { } actual || actual.Left != point.X || actual.Top != point.Y
            || actual.Width != bounds.Width || actual.Height != bounds.Height) return false;

        confirmedEdge = edge;
        return true;
    }
}
