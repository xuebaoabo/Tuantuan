using Tuantuan.Desktop;

namespace Tuantuan.Files;

/// <summary>只计算工作区边缘吸附和屏幕命中；不读取桌面、不移动窗口。</summary>
internal static class DesktopFolderDockGeometry
{
    internal const double SnapDistance = 24;

    internal static FileDesktopFolderDockEdge FindEdge(DesktopFolderNativeBounds bounds,
        DesktopInterop.PixelRect work, double dpiScaleX, double dpiScaleY)
    {
        if (!HasValidSize(bounds, work) || !double.IsFinite(dpiScaleX) || dpiScaleX <= 0
            || !double.IsFinite(dpiScaleY) || dpiScaleY <= 0) return FileDesktopFolderDockEdge.None;
        (FileDesktopFolderDockEdge Edge, double Distance)[] candidates =
        [
            (FileDesktopFolderDockEdge.Left, Math.Abs((double)bounds.Left - work.Left) / dpiScaleX),
            (FileDesktopFolderDockEdge.Right, bounds.Width <= work.Width
                ? Math.Abs((double)bounds.Left + bounds.Width - work.Right) / dpiScaleX : double.PositiveInfinity),
            (FileDesktopFolderDockEdge.Top, Math.Abs((double)bounds.Top - work.Top) / dpiScaleY),
            (FileDesktopFolderDockEdge.Bottom, bounds.Height <= work.Height
                ? Math.Abs((double)bounds.Top + bounds.Height - work.Bottom) / dpiScaleY : double.PositiveInfinity)
        ];
        (FileDesktopFolderDockEdge edge, double distance) = candidates.MinBy(candidate => candidate.Distance);
        return distance <= SnapDistance ? edge : FileDesktopFolderDockEdge.None;
    }

    internal static DesktopFolderNativePoint Align(DesktopFolderNativeBounds bounds,
        DesktopInterop.PixelRect work, FileDesktopFolderDockEdge edge)
    {
        if (!HasValidSize(bounds, work)) return new(bounds.Left, bounds.Top);
        int left = Math.Clamp(bounds.Left, work.Left, Math.Max(work.Left, work.Right - bounds.Width));
        int top = Math.Clamp(bounds.Top, work.Top, Math.Max(work.Top, work.Bottom - bounds.Height));
        return edge switch
        {
            FileDesktopFolderDockEdge.Left => new(work.Left, top),
            FileDesktopFolderDockEdge.Right => new(Math.Max(work.Left, work.Right - bounds.Width), top),
            FileDesktopFolderDockEdge.Top => new(left, work.Top),
            FileDesktopFolderDockEdge.Bottom => new(left, Math.Max(work.Top, work.Bottom - bounds.Height)),
            _ => new(left, top)
        };
    }

    internal static bool Contains(DesktopFolderNativeBounds bounds, DesktopFolderNativePoint pointer) =>
        bounds.Width > 0 && bounds.Height > 0 && pointer.X >= bounds.Left && pointer.Y >= bounds.Top
        && pointer.X < (long)bounds.Left + bounds.Width && pointer.Y < (long)bounds.Top + bounds.Height;

    private static bool HasValidSize(DesktopFolderNativeBounds bounds, DesktopInterop.PixelRect work) =>
        bounds.Width > 0 && bounds.Height > 0 && work.Width > 0 && work.Height > 0;
}
