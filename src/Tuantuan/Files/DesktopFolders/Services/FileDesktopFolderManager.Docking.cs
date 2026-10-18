using System.Windows.Threading;
using Tuantuan.Desktop;

namespace Tuantuan.Files;

internal sealed partial class FileDesktopFolderManager
{
    private bool _dockLayoutPending;
    private bool _isArrangingDock;

    private void ScheduleDockLayout()
    {
        if (_isDisposed || _dockLayoutPending || _isArrangingDock || _dispatcher.HasShutdownStarted) return;
        _dockLayoutPending = true;
        _dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            _dockLayoutPending = false;
            if (_isDisposed) return;
            try { RefreshDockLabels(); }
            catch (Exception exception) { _reportError(exception); }
        });
    }

    /// <summary>仅更新原位置上的标签和透明命中区域；绝不自动移动、排序或保存窗口坐标。</summary>
    private void RefreshDockLabels()
    {
        if (_isDisposed || _isArrangingDock) return;
        _isArrangingDock = true;
        try
        {
            var entryList = new List<DockEntry>();
            foreach (FileDesktopFolderPlacement placement in _settings.Load())
            {
                if (_windowDictionary.TryGetValue(placement.NodeKey, out DesktopFolderWindow? window)
                    && window.TryGetDockLayoutContext(out DesktopFolderDockLayoutItem item, out DesktopInterop.PixelRect work, out var edge))
                    entryList.Add(new DockEntry(window, item, work, edge));
            }
            foreach (IGrouping<(int, int, int, int, FileDesktopFolderDockEdge), DockEntry> group in entryList.GroupBy(entry => entry.Group))
            {
                if (group.Any(entry => entry.Window.HasDockInteraction)) continue;
                DockEntry first = group.First();
                DesktopFolderDockLayoutResult layout = DesktopFolderDockLayout.Arrange(first.Work, first.Edge, group.Select(entry => entry.Item).ToArray());
                Dictionary<string, DesktopFolderWindow> windows = group.ToDictionary(entry => entry.Item.NodeKey, entry => entry.Window, StringComparer.Ordinal);
                var appliedList = new List<DesktopFolderDockLayoutPlacement>();
                foreach (DesktopFolderDockLayoutPlacement placement in layout.Placements)
                    if (windows[placement.NodeKey].ApplyDockLayout(placement)) appliedList.Add(placement);
                foreach (DesktopFolderDockLayoutPlacement placement in appliedList)
                    windows[placement.NodeKey].ApplyDockPeerExclusions(appliedList);
            }
        }
        finally { _isArrangingDock = false; }
    }

    private void OnDockRevealed(DesktopFolderWindow revealed)
    {
        if (_isDisposed || !revealed.TryGetDockLayoutContext(out _, out DesktopInterop.PixelRect work, out var edge)) return;
        foreach (DesktopFolderWindow other in _windowDictionary.Values)
        {
            if (ReferenceEquals(revealed, other)
                || !other.TryGetDockLayoutContext(out _, out DesktopInterop.PixelRect otherWork, out var otherEdge)) continue;
            if (edge == otherEdge && work.Left == otherWork.Left && work.Top == otherWork.Top
                && work.Right == otherWork.Right && work.Bottom == otherWork.Bottom)
                other.CollapseForDockPeer();
        }
    }

    private sealed record DockEntry(DesktopFolderWindow Window, DesktopFolderDockLayoutItem Item,
        DesktopInterop.PixelRect Work, FileDesktopFolderDockEdge Edge)
    {
        internal (int, int, int, int, FileDesktopFolderDockEdge) Group => (Work.Left, Work.Top, Work.Right, Work.Bottom, Edge);
    }
}
