using System.Collections;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using Microsoft.Data.Sqlite;
using Tuantuan.Data;
using Tuantuan.Files;
using Xunit;

namespace Tuantuan.Tests;

/// <summary>从智能分类确认到原生侧栏导航的隔离集成验证；只使用临时测试文件和数据库。</summary>
[Collection("Hidden WPF draft lifecycle")]
public sealed class SmartHierarchyNavigationTests(HiddenWpfHost host)
{
    [Fact]
    public async Task ApplyCollections_ThreeLevelCategories_RenderNestedSidebarAndFilterDescendants()
    {
        string directory = Path.Combine(Path.GetTempPath(), "TuantuanSmartHierarchyUi", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var store = new DataStore(Path.Combine(directory, "state"));
            store.Initialize();
            using var service = new FileAssistantService(store);
            ManagedFile protocol = RegisterFile(service, directory, "设备通信协议.txt");
            ManagedFile invoice = RegisterFile(service, directory, "十月报销发票.txt");
            FileSmartOrganizationAnalysis analysis = await service.AnalyzeSmartOrganizationAsync([protocol.Id, invoice.Id], false);
            FileSmartOrganizationItem protocolItem = Assert.Single(analysis.Items, item => item.FileId == protocol.Id);
            FileSmartOrganizationItem invoiceItem = Assert.Single(analysis.Items, item => item.FileId == invoice.Id);
            protocolItem.ParentCategoryPath = "技术资料 / 雷达项目";
            protocolItem.CollectionName = "设备协议";
            protocolItem.IsSelected = true;
            invoiceItem.ParentCategoryPath = "技术资料 / 雷达项目";
            invoiceItem.CollectionName = "项目报销";
            invoiceItem.IsSelected = true;
            Assert.Empty(service.LoadCollectionTree());

            IReadOnlyList<FileOperationRecord> records = await service.ApplySmartCollectionsAsync(analysis);

            Assert.Equal(2, records.Count);
            Assert.All(records, record => Assert.Equal(FileOperationStatus.Succeeded, record.Status));
            FileCollectionTreeNode root = Assert.Single(service.LoadCollectionTree());
            Assert.Equal("技术资料", root.Name);
            FileCollectionTreeNode project = Assert.Single(root.Children);
            Assert.Equal("雷达项目", project.Name);
            Assert.Equal(2, project.Children.Count);
            FileCollectionTreeNode leaf = Assert.Single(project.Children, node => node.Name == "设备协议");
            Assert.All(project.Children, node => Assert.Empty(node.Children));
            Assert.Equal(2, service.Catalog.CountFiles(new FileQuery { CollectionIds = root.CollectionIds }));
            host.Run(() =>
            {
                var window = new FilesWindow(service);
                try
                {
                    window.NavigateTo(root.Key);
                    Assert.Equal(new[] { invoice.Id, protocol.Id }.Order(), VisibleFileIds(window).Order());
                    Button rootSelect = Tagged<Button>(window, "CollectionTreeSelect:" + root.Key);
                    Button projectSelect = Tagged<Button>(window, "CollectionTreeSelect:" + project.Key);
                    Button leafSelect = Tagged<Button>(window, "CollectionTreeSelect:" + leaf.Key);
                    Assert.Equal("技术资料，2 个文件", AutomationProperties.GetName(rootSelect));
                    Assert.Equal("雷达项目，2 个文件", AutomationProperties.GetName(projectSelect));
                    Assert.Equal("设备协议，1 个文件", AutomationProperties.GetName(leafSelect));
                    Assert.True(rootSelect.Padding.Left < projectSelect.Padding.Left);
                    Assert.True(projectSelect.Padding.Left < leafSelect.Padding.Left);
                    Assert.NotNull(Tagged<Button>(window, "CollectionTreeToggle:" + root.Key));
                    Assert.NotNull(Tagged<Button>(window, "CollectionTreeToggle:" + project.Key));

                    leafSelect.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

                    Assert.Equal(protocol.Id, Assert.Single(VisibleFileIds(window)));
                    window.NavigateTo(project.Key);
                    Assert.Equal(2, VisibleFileIds(window).Count);
                    Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window).Handle);
                }
                finally { window.Close(); }
            });
            Assert.Equal(protocol.Name, File.ReadAllText(protocol.Path));
            Assert.Equal(invoice.Name, File.ReadAllText(invoice.Path));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task ApplyCollections_RestartPreservesHierarchyAndSidebarCollapseState()
    {
        string directory = Path.Combine(Path.GetTempPath(), "TuantuanSmartHierarchyUi", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            string stateDirectory = Path.Combine(directory, "state");
            var store = new DataStore(stateDirectory);
            store.Initialize();
            string rootKey;
            string parentKey;
            string leafKey;
            using (var service = new FileAssistantService(store))
            {
                ManagedFile file = RegisterFile(service, directory, "设备通信协议.txt");
                FileSmartOrganizationAnalysis analysis = await service.AnalyzeSmartOrganizationAsync([file.Id], false);
                FileSmartOrganizationItem item = Assert.Single(analysis.Items);
                item.ParentCategoryPath = "技术资料 / 雷达项目";
                item.CollectionName = "设备协议";
                item.IsSelected = true;
                Assert.Equal(FileOperationStatus.Succeeded, Assert.Single(await service.ApplySmartCollectionsAsync(analysis)).Status);
                FileCollectionTreeNode root = Assert.Single(service.LoadCollectionTree());
                FileCollectionTreeNode parent = Assert.Single(root.Children);
                FileCollectionTreeNode leaf = Assert.Single(parent.Children);
                rootKey = root.Key;
                parentKey = parent.Key;
                leafKey = leaf.Key;
                host.Run(() =>
                {
                    var window = new FilesWindow(service);
                    try
                    {
                        Tagged<Button>(window, "CollectionTreeToggle:" + parentKey).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        Tagged<Button>(window, "CollectionTreeToggle:" + rootKey).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    }
                    finally { window.Close(); }
                });
            }
            var restartedStore = new DataStore(stateDirectory);
            restartedStore.Initialize();
            using var restarted = new FileAssistantService(restartedStore);
            FileCollectionTreeNode restoredRoot = Assert.Single(restarted.LoadCollectionTree());
            Assert.Equal(rootKey, restoredRoot.Key);
            Assert.Equal(parentKey, Assert.Single(restoredRoot.Children).Key);
            Assert.Equal(leafKey, Assert.Single(Assert.Single(restoredRoot.Children).Children).Key);
            host.Run(() =>
            {
                var window = new FilesWindow(restarted);
                try
                {
                    Button rootToggle = Tagged<Button>(window, "CollectionTreeToggle:" + rootKey);
                    Button parentToggle = Tagged<Button>(window, "CollectionTreeToggle:" + parentKey);
                    Assert.Contains("展开", rootToggle.ToolTip.ToString(), StringComparison.Ordinal);
                    Assert.Contains("展开", parentToggle.ToolTip.ToString(), StringComparison.Ordinal);
                    Assert.True(HasCollapsedAncestor(Tagged<Button>(window, "CollectionTreeSelect:" + leafKey)));

                    rootToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

                    Assert.True(HasCollapsedAncestor(Tagged<Button>(window, "CollectionTreeSelect:" + leafKey)));
                    parentToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Assert.False(HasCollapsedAncestor(Tagged<Button>(window, "CollectionTreeSelect:" + leafKey)));
                    Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window).Handle);
                }
                finally { window.Close(); }
            });
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(directory, true);
        }
    }

    private static ManagedFile RegisterFile(FileAssistantService service, string directory, string name)
    {
        string path = Path.Combine(directory, name);
        File.WriteAllText(path, name);
        return service.Catalog.RegisterFile(path);
    }

    private static IReadOnlyList<string> VisibleFileIds(FilesWindow window)
    {
        var rows = (IEnumerable)typeof(FilesWindow).GetField("_rowList", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
        return rows.Cast<object>().Select(row => (string)row.GetType().GetProperty("Id")!.GetValue(row)!).ToArray();
    }

    private static T Tagged<T>(DependencyObject root, string tag) where T : FrameworkElement =>
        Assert.Single(Descendants(root).OfType<T>(), element => Equals(element.Tag, tag));

    private static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
    {
        foreach (DependencyObject child in LogicalTreeHelper.GetChildren(parent).OfType<DependencyObject>())
        {
            yield return child;
            foreach (DependencyObject descendant in Descendants(child)) yield return descendant;
        }
    }

    private static bool HasCollapsedAncestor(FrameworkElement element)
    {
        for (DependencyObject? parent = element; parent is not null; parent = LogicalTreeHelper.GetParent(parent))
        {
            if (parent is Window) break;
            if (parent is UIElement { Visibility: Visibility.Collapsed }) return true;
        }
        return false;
    }
}
