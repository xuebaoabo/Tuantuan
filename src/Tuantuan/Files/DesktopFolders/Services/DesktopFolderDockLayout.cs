using Tuantuan.Desktop;

namespace Tuantuan.Files;

/// <summary>在每个窗口当前停靠位置计算名称标签；不自动排列、避让或移动窗口。</summary>
internal static class DesktopFolderDockLayout
{
    private const double HandleWidth = 32;
    private const double HandleHeight = 36;

    /// <summary>
    /// 每项独立计算，输出窗口坐标保持原样；即使标签互相重叠，也不修改用户停靠位置。
    /// 标签只夹在窗口与工作区的可见交集内，无效或完全不可见的项返回在 OverflowNodeKeys 中。
    /// </summary>
    internal static DesktopFolderDockLayoutResult Arrange(DesktopInterop.PixelRect workArea,
        FileDesktopFolderDockEdge edge, IReadOnlyList<DesktopFolderDockLayoutItem> folders)
    {
        ArgumentNullException.ThrowIfNull(folders);
        var placementList = new List<DesktopFolderDockLayoutPlacement>(folders.Count);
        var overflowNodeKeyList = new List<string>();
        long workWidth = (long)workArea.Right - workArea.Left;
        long workHeight = (long)workArea.Bottom - workArea.Top;
        if (workWidth is <= 0 or > int.MaxValue || workHeight is <= 0 or > int.MaxValue
            || edge is not (FileDesktopFolderDockEdge.Left or FileDesktopFolderDockEdge.Right
                or FileDesktopFolderDockEdge.Top or FileDesktopFolderDockEdge.Bottom))
            return new(placementList, folders.Select(folder => folder.NodeKey).ToArray());

        bool isVertical = edge is FileDesktopFolderDockEdge.Left or FileDesktopFolderDockEdge.Right;
        foreach (DesktopFolderDockLayoutItem folder in folders)
        {
            if (!IsValidFolder(folder))
            {
                overflowNodeKeyList.Add(folder.NodeKey);
                continue;
            }

            long visibleLeft = Math.Max(folder.WindowLeft, workArea.Left);
            long visibleTop = Math.Max(folder.WindowTop, workArea.Top);
            long visibleRight = Math.Min((long)folder.WindowLeft + folder.WindowWidth, workArea.Right);
            long visibleBottom = Math.Min((long)folder.WindowTop + folder.WindowHeight, workArea.Bottom);
            if (visibleRight <= visibleLeft || visibleBottom <= visibleTop)
            {
                overflowNodeKeyList.Add(folder.NodeKey);
                continue;
            }

            int width = ScalePixels(HandleWidth, folder.DpiScaleX, (int)(visibleRight - visibleLeft));
            int height = ScalePixels(HandleHeight, folder.DpiScaleY, (int)(visibleBottom - visibleTop));
            double center = folder.PreferredHandleCenter ?? (isVertical
                ? folder.WindowTop + folder.WindowHeight / 2.0
                : folder.WindowLeft + folder.WindowWidth / 2.0);
            long labelLeft = visibleLeft;
            long labelTop = visibleTop;
            if (isVertical)
            {
                labelTop = (long)Math.Round(Math.Clamp(center - height / 2.0, visibleTop, visibleBottom - height));
                if (edge == FileDesktopFolderDockEdge.Right) labelLeft = visibleRight - width;
            }
            else
            {
                labelLeft = (long)Math.Round(Math.Clamp(center - width / 2.0, visibleLeft, visibleRight - width));
                if (edge == FileDesktopFolderDockEdge.Bottom) labelTop = visibleBottom - height;
            }

            placementList.Add(new(folder.NodeKey, folder.WindowLeft, folder.WindowTop,
                (int)(labelLeft - folder.WindowLeft), (int)(labelTop - folder.WindowTop), width, height));
        }

        return new(placementList, overflowNodeKeyList);
    }

    private static bool IsValidFolder(DesktopFolderDockLayoutItem folder) =>
        !string.IsNullOrWhiteSpace(folder.NodeKey) && folder.WindowWidth > 0 && folder.WindowHeight > 0
        && double.IsFinite(folder.DpiScaleX) && folder.DpiScaleX > 0
        && double.IsFinite(folder.DpiScaleY) && folder.DpiScaleY > 0
        && (folder.PreferredHandleCenter is null || double.IsFinite(folder.PreferredHandleCenter.Value));

    private static int ScalePixels(double dips, double scale, int limit) =>
        (int)Math.Min(limit, Math.Max(1, Math.Ceiling(dips * scale)));
}

/// <summary>
/// 窗口与标签坐标均为物理像素。PreferredHandleCenter 是沿边缘的屏幕坐标：左右边缘使用 Y，上下边缘使用 X。
/// 缺少中心时使用当前窗口中心；调用方负责保留用户停靠位置，不要求组件之间互相避让。
/// </summary>
internal sealed record DesktopFolderDockLayoutItem(string NodeKey, int WindowWidth, int WindowHeight,
    double DpiScaleX, double DpiScaleY, int WindowLeft = 0, int WindowTop = 0, double? PreferredHandleCenter = null);

/// <summary>标签坐标相对当前窗口左上角；WindowLeft/WindowTop 与输入完全相同。</summary>
internal sealed record DesktopFolderDockLayoutPlacement(string NodeKey, int WindowLeft, int WindowTop,
    int HandleLeft, int HandleTop, int HandleWidth, int HandleHeight);

internal sealed record DesktopFolderDockLayoutResult(IReadOnlyList<DesktopFolderDockLayoutPlacement> Placements,
    IReadOnlyList<string> OverflowNodeKeys);
