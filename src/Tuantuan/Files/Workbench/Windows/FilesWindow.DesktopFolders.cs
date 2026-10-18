using System.Windows.Controls;
using Tuantuan.Files.Views;

namespace Tuantuan.Files;

internal sealed partial class FilesWindow
{
    private DesktopFoldersPage? _desktopFoldersPage;

    private void RenderDesktopFolders()
    {
        if (_desktopFoldersPage is null)
        {
            _desktopFoldersPage = new DesktopFoldersPage(_service);
            _desktopFoldersPage.ReloadButton.Click += (_, _) => Run(() =>
                _desktopFoldersPage.ReloadPlacements(new FileDesktopFolderSettings(_service.Store).Load()));
            _desktopFoldersPage.ApplyButton.Click += (_, _) => Run(() =>
            {
                IReadOnlyList<FileCollectionTreeNode> roots = _service.LoadCollectionTree();
                var settings = new FileDesktopFolderSettings(_service.Store);
                _desktopFoldersPage.SynchronizePlacements(settings.Load(), roots);
                var validKeySet = FlattenCollectionNodes(roots).Select(node => node.Key).ToHashSet(StringComparer.Ordinal);
                Dictionary<string, FileDesktopFolderDisplayMode> selectedModes = _desktopFoldersPage.GetSelectedDisplayModes()
                    .Where(selection => validKeySet.Contains(selection.Key)).ToDictionary(selection => selection.Key, selection => selection.Value, StringComparer.Ordinal);
                settings.ApplySelection(selectedModes);
                _desktopFoldersPage.ReloadPlacements(settings.Load());
                _desktopFoldersPage.StatusText.Text = selectedModes.Count == 0 ? "已隐藏全部桌面文件夹。收纳记录和原文件保留。" : $"已应用 {selectedModes.Count} 个文件夹的显示设置；桌面模式留在桌面，悬浮模式可置顶。";
            });
        }
        _desktopFoldersPage.SynchronizePlacements(new FileDesktopFolderSettings(_service.Store).Load(), _collectionTreeRoots);
        AttachWorkspacePage(_desktopFoldersPage);
    }

    private void UpdateCollectionDesktopMenu(MenuItem item, MenuItem removeItem, string nodeKey)
    {
        FileDesktopFolderPlacement? placement = new FileDesktopFolderSettings(_service.Store).Load()
            .FirstOrDefault(candidate => candidate.NodeKey == nodeKey);
        item.Header = placement?.DisplayMode switch
        {
            FileDesktopFolderDisplayMode.Desktop => "已加入桌面",
            FileDesktopFolderDisplayMode.Floating => "切换为桌面显示",
            _ => "加入桌面"
        };
        item.IsEnabled = placement?.DisplayMode != FileDesktopFolderDisplayMode.Desktop;
        removeItem.Visibility = placement is null ? System.Windows.Visibility.Collapsed : System.Windows.Visibility.Visible;
        removeItem.IsEnabled = placement is not null;
    }

    private void AddCollectionToDesktop(string nodeKey)
    {
        IReadOnlyList<FileCollectionTreeNode> roots = _service.LoadCollectionTree();
        FileCollectionTreeNode? node = FlattenCollectionNodes(roots).FirstOrDefault(candidate => candidate.Key == nodeKey);
        if (node is null) { _service.Notify("这个集合已不存在，请刷新后重试。", true); return; }
        var settings = new FileDesktopFolderSettings(_service.Store);
        Dictionary<string, FileDesktopFolderDisplayMode> selectedModeDictionary = settings.Load()
            .ToDictionary(placement => placement.NodeKey, placement => placement.DisplayMode, StringComparer.Ordinal);
        selectedModeDictionary[nodeKey] = FileDesktopFolderDisplayMode.Desktop;
        settings.ApplySelection(selectedModeDictionary);
        _desktopFoldersPage?.SynchronizePlacements(settings.Load(), roots);
        _service.Notify($"「{node.Name}」已加入桌面，原文件位置不变。");
    }

    private void RemoveCollectionFromDesktop(string nodeKey)
    {
        var settings = new FileDesktopFolderSettings(_service.Store);
        settings.Hide(nodeKey);
        // 明确移除也应清掉此节点未应用的勾选，避免稍后“应用”把组件重新加回。
        _desktopFoldersPage?.SynchronizePlacements(settings.Load(), _service.LoadCollectionTree(), discardDraftNodeKey: nodeKey);
        _service.Notify("已取消桌面显示，收纳记录和原文件保留。");
    }
}
