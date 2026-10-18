using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Tuantuan.Data;
using Tuantuan.Files;
using Xunit;

namespace Tuantuan.Tests;

/// <summary>使用离屏 WPF 控件验证建议确认边界，所有文件与数据库均为独立测试数据。</summary>
[Collection("Hidden WPF draft lifecycle")]
public sealed class FileSmartOrganizationUiTests(HiddenWpfHost host)
{
    [Fact]
    public void Options_DefaultsToSoftwareClassification_WithoutRequiringMoveDestination()
    {
        host.Run(() =>
        {
            var owner = new Window();
            var view = new FileSmartOrganizationOptionsView(owner, 3, "当前勾选的 3 份文件");
            try
            {
                Assert.Equal(0, view.Mode.SelectedIndex);
                Assert.False(view.MoveFiles);
                Assert.True(view.ReadContent.IsChecked);
                Assert.Equal(0, view.ConflictPolicy.SelectedIndex);
                Assert.True(HasCollapsedAncestor(view.TargetDirectory));
                Assert.Null(view.Form.Validate!());
                Assert.Contains(Descendants(view.Form).OfType<Button>(), button => Equals(button.Content, "生成分类建议"));
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(view.Form).Handle);
            }
            finally { view.Form.Close(); owner.Close(); }
        });
    }

    [Fact]
    public void Options_MoveModeRequiresAbsoluteDestination_AndCanSwitchBackWithoutOne()
    {
        host.Run(() =>
        {
            var owner = new Window();
            var view = new FileSmartOrganizationOptionsView(owner, 1, "当前文件");
            try
            {
                view.Mode.SelectedIndex = 1;
                Assert.True(view.MoveFiles);
                Assert.False(HasCollapsedAncestor(view.TargetDirectory));
                Assert.NotNull(view.Form.Validate!());
                view.TargetDirectory.Text = "relative-folder";
                Assert.NotNull(view.Form.Validate!());
                view.TargetDirectory.Text = Path.Combine(Path.GetTempPath(), "TuantuanSmartDestination", Guid.NewGuid().ToString("N"));
                Assert.Null(view.Form.Validate!());
                view.TargetDirectory.Clear();
                view.Mode.SelectedIndex = 0;
                Assert.False(view.MoveFiles);
                Assert.Null(view.Form.Validate!());
            }
            finally { view.Form.Close(); owner.Close(); }
        });
    }

    [Fact]
    public void Preview_EditingAndExcludingSuggestion_DoesNotApplyItToDatabaseOrSource()
    {
        string directory = Path.Combine(Path.GetTempPath(), "TuantuanSmartUi", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            string path = Path.Combine(directory, "设备通信协议.txt");
            const string originalText = "通信协议：校验码、寄存器地址与功能码。";
            File.WriteAllText(path, originalText);
            DateTime originalModified = File.GetLastWriteTimeUtc(path);
            var store = new DataStore(Path.Combine(directory, "state"));
            store.Initialize();
            var catalog = new FileCatalog(store);
            ManagedFile file = catalog.RegisterFile(path);
            FileSmartOrganizationItem item = CreateItem("设备通信协议.txt", "设备协议") with
            {
                FileId = file.Id,
                SourcePath = file.Path,
                SourceSize = file.Size,
                SourceModifiedUtc = file.ModifiedUtc
            };
            var analysis = new FileSmartOrganizationAnalysis { Items = [item] };
            host.Run(() =>
            {
                var owner = new Window();
                var view = new FileSmartOrganizationPreviewView(owner, analysis, false, []);
                try
                {
                    TextBox category = Tagged<TextBox>(view.Form, "SmartSuggestionCategory:" + item.Id);
                    ComboBox parent = Tagged<ComboBox>(view.Form, "SmartSuggestionParent:" + item.Id);
                    CheckBox include = Tagged<CheckBox>(view.Form, "SmartSuggestionInclude:" + item.Id);
                    Assert.Contains(Descendants(view.Form).OfType<TextBlock>(), block => block.Text.Contains(item.Suggestion.Reason, StringComparison.Ordinal));
                    Assert.Contains(Descendants(view.Form).OfType<TextBlock>(), block => block.Text.Contains(item.ContentStatus, StringComparison.Ordinal));
                    Assert.Contains(Descendants(view.Form).OfType<FrameworkElement>(), element => Equals(element.ToolTip, item.SourcePath));
                    category.Text = "我的设备资料";
                    parent.Text = "技术资料 / 雷达项目";
                    Assert.Equal("我的设备资料", item.CollectionName);
                    Assert.Equal("技术资料 / 雷达项目", item.ParentCategoryPath);
                    Assert.Contains("技术资料 / 雷达项目 / 我的设备资料", Tagged<TextBlock>(view.Form, "SmartSuggestionPath:" + item.Id).Text, StringComparison.Ordinal);
                    include.IsChecked = false;
                    Assert.False(item.IsSelected);
                    Assert.NotNull(view.Form.Validate!());
                    include.IsChecked = true;
                    Assert.True(item.IsSelected);
                    Assert.Null(view.Form.Validate!());
                    Assert.Contains(Descendants(view.Form).OfType<Button>(), button => Equals(button.Content, "确认分类"));
                    Assert.Equal(IntPtr.Zero, new WindowInteropHelper(view.Form).Handle);
                }
                finally { view.Form.Close(); owner.Close(); }
            });
            ManagedFile unchanged = catalog.FindFile(file.Id)!;
            Assert.True(unchanged.Inbox);
            Assert.Empty(unchanged.Collections);
            Assert.Empty(catalog.LoadCollections());
            Assert.Empty(catalog.LoadOperations());
            Assert.Equal(path, unchanged.Path);
            Assert.Equal(originalText, File.ReadAllText(path));
            Assert.Equal(originalModified, File.GetLastWriteTimeUtc(path));
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public void Preview_LowConfidenceAndUnavailableItems_AreExcludedFromRecommendedSelection()
    {
        host.Run(() =>
        {
            FileSmartOrganizationItem clear = CreateItem("发票.pdf", "发票报销");
            FileSmartOrganizationItem uncertain = CreateItem("未命名.bin", "其他文件", FileSmartConfidence.Low, false);
            FileSmartOrganizationItem conflicting = CreateItem("合同与发票.pdf", "合同协议", FileSmartConfidence.Medium, false) with
            {
                Suggestion = new FileSmartSuggestion { CategoryName = "合同协议", Confidence = FileSmartConfidence.Medium,
                    HasConflictingSignals = true, Reason = "同时发现合同与发票线索，请确认分类。" }
            };
            FileSmartOrganizationItem unavailable = CreateItem("失联文件.docx", "文档", FileSmartConfidence.Medium, false) with
            {
                Status = FileOperationStatus.Skipped,
                Message = "文件不存在或暂时不可访问。"
            };
            var analysis = new FileSmartOrganizationAnalysis { Items = [clear, uncertain, conflicting, unavailable] };
            var owner = new Window();
            var view = new FileSmartOrganizationPreviewView(owner, analysis, false, []);
            try
            {
                Assert.True(Tagged<CheckBox>(view.Form, "SmartSuggestionInclude:" + clear.Id).IsChecked);
                Assert.False(Tagged<CheckBox>(view.Form, "SmartSuggestionInclude:" + uncertain.Id).IsChecked);
                Assert.False(Tagged<CheckBox>(view.Form, "SmartSuggestionInclude:" + unavailable.Id).IsEnabled);
                ClickTagged(view.Form, "SmartClearSelection");
                Assert.All(analysis.Items, item => Assert.False(item.IsSelected));
                Assert.NotNull(view.Form.Validate!());
                ClickTagged(view.Form, "SmartSelectRecommended");
                Assert.True(clear.IsSelected);
                Assert.False(uncertain.IsSelected);
                Assert.False(conflicting.IsSelected);
                Assert.False(unavailable.IsSelected);
                Assert.Null(view.Form.Validate!());
            }
            finally { view.Form.Close(); owner.Close(); }
        });
    }

    [Fact]
    public void Preview_PagingPreservesEditedCategoriesAndExcludedRows()
    {
        host.Run(() =>
        {
            FileSmartOrganizationItem[] itemArray = Enumerable.Range(1, 23)
                .Select(index => CreateItem($"会议纪要_{index:00}.docx", "会议纪要")).ToArray();
            var analysis = new FileSmartOrganizationAnalysis { Items = itemArray };
            var owner = new Window();
            var view = new FileSmartOrganizationPreviewView(owner, analysis, false, []);
            try
            {
                Assert.Equal(20, SuggestionCheckboxes(view.Form).Count());
                Tagged<TextBox>(view.Form, "SmartSuggestionCategory:" + itemArray[0].Id).Text = "项目会议";
                Tagged<ComboBox>(view.Form, "SmartSuggestionParent:" + itemArray[0].Id).Text = "工作资料 / 雷达项目";
                Tagged<CheckBox>(view.Form, "SmartSuggestionInclude:" + itemArray[1].Id).IsChecked = false;
                ClickTagged(view.Form, "SmartNextPage");
                Assert.Equal(3, SuggestionCheckboxes(view.Form).Count());
                Tagged<TextBox>(view.Form, "SmartSuggestionCategory:" + itemArray[22].Id).Text = "历史会议";
                Tagged<ComboBox>(view.Form, "SmartSuggestionParent:" + itemArray[22].Id).Text = "归档 / 已交付项目";
                ClickTagged(view.Form, "SmartPreviousPage");
                Assert.Equal("项目会议", Tagged<TextBox>(view.Form, "SmartSuggestionCategory:" + itemArray[0].Id).Text);
                Assert.Equal("工作资料 / 雷达项目", Tagged<ComboBox>(view.Form, "SmartSuggestionParent:" + itemArray[0].Id).Text);
                Assert.Contains("工作资料 / 雷达项目 / 项目会议", Tagged<TextBlock>(view.Form, "SmartSuggestionPath:" + itemArray[0].Id).Text, StringComparison.Ordinal);
                Assert.False(Tagged<CheckBox>(view.Form, "SmartSuggestionInclude:" + itemArray[1].Id).IsChecked);
                Assert.Equal("历史会议", itemArray[22].CollectionName);
                Assert.Equal("归档 / 已交付项目", itemArray[22].ParentCategoryPath);
                Assert.Null(view.Form.Validate!());
                ClickTagged(view.Form, "SmartClearSelection");
                Assert.All(itemArray, item => Assert.False(item.IsSelected));
                ClickTagged(view.Form, "SmartSelectRecommended");
                Assert.All(itemArray, item => Assert.True(item.IsSelected));
                Assert.Equal("项目会议", itemArray[0].CollectionName);
                Assert.Equal("历史会议", itemArray[22].CollectionName);
                Assert.Equal("归档 / 已交付项目", itemArray[22].ParentCategoryPath);
            }
            finally { view.Form.Close(); owner.Close(); }
        });
    }

    [Fact]
    public void Preview_ParentCanUseExistingHierarchyOrBeClearedForTopLevelCategory()
    {
        host.Run(() =>
        {
            FileSmartOrganizationItem item = CreateItem("设备协议.pdf", "设备协议") with
            {
                ParentCategoryPath = "技术资料 / 雷达项目"
            };
            var existingRoot = new FileCollection { Id = "technical", Name = "技术资料" };
            var existingChild = new FileCollection { Id = "radar", Name = "雷达项目" };
            FileCollectionTreeNode[] collectionTree =
            [
                new()
                {
                    Key = "collection:technical", Name = "技术资料", FullName = "技术资料", Collection = existingRoot,
                    CollectionIds = [existingRoot.Id, existingChild.Id],
                    Children =
                    [
                        new() { Key = "collection:radar", Name = "雷达项目", FullName = "技术资料 / 雷达项目", Collection = existingChild, CollectionIds = [existingChild.Id] }
                    ]
                }
            ];
            var owner = new Window();
            var view = new FileSmartOrganizationPreviewView(owner, new FileSmartOrganizationAnalysis { Items = [item] }, false,
                [existingRoot, existingChild], collectionTree);
            try
            {
                ComboBox parent = Tagged<ComboBox>(view.Form, "SmartSuggestionParent:" + item.Id);
                Assert.True(parent.IsEditable);
                Assert.Equal("技术资料 / 雷达项目", parent.Text);
                Assert.Contains(parent.Items.Cast<object>(), option => string.Equals(option.ToString(), "技术资料 / 雷达项目", StringComparison.Ordinal));
                Assert.Contains(Descendants(view.Form).OfType<TextBlock>(), block => block.Text.Contains("父级分类", StringComparison.Ordinal));
                Assert.Contains(Descendants(view.Form).OfType<TextBlock>(), block => block.Text.Contains("当前分类", StringComparison.Ordinal));
                Assert.Contains("技术资料 / 雷达项目 / 设备协议", Tagged<TextBlock>(view.Form, "SmartSuggestionPath:" + item.Id).Text, StringComparison.Ordinal);

                parent.Text = "";

                Assert.Equal("", item.ParentCategoryPath);
                Assert.DoesNotContain("雷达项目", Tagged<TextBlock>(view.Form, "SmartSuggestionPath:" + item.Id).Text, StringComparison.Ordinal);
                Assert.Contains("设备协议", Tagged<TextBlock>(view.Form, "SmartSuggestionPath:" + item.Id).Text, StringComparison.Ordinal);
                Assert.Null(view.Form.Validate!());

                parent.Text = "资料归档 / 技术 / 已交付";
                Tagged<TextBox>(view.Form, "SmartSuggestionCategory:" + item.Id).Text = "接口协议";

                Assert.Equal("资料归档 / 技术 / 已交付", item.ParentCategoryPath);
                Assert.Contains("资料归档 / 技术 / 已交付 / 接口协议", Tagged<TextBlock>(view.Form, "SmartSuggestionPath:" + item.Id).Text, StringComparison.Ordinal);
                Assert.Null(view.Form.Validate!());
            }
            finally { view.Form.Close(); owner.Close(); }
        });
    }

    [Theory]
    [InlineData("..")]
    [InlineData("技术资料 / .. / 外部")]
    [InlineData("技术资料 // 雷达项目")]
    [InlineData("/ 技术资料")]
    [InlineData("技术资料 /")]
    public void Preview_ValidationRejectsInvalidParentSegmentsAcrossPages(string parentPath)
    {
        host.Run(() =>
        {
            FileSmartOrganizationItem[] itemArray = Enumerable.Range(1, 21)
                .Select(index => CreateItem($"协议_{index:00}.pdf", "设备协议")).ToArray();
            itemArray[20].ParentCategoryPath = parentPath;
            var owner = new Window();
            var view = new FileSmartOrganizationPreviewView(owner, new FileSmartOrganizationAnalysis { Items = itemArray }, false, []);
            try
            {
                Assert.NotNull(view.Form.Validate!());
                itemArray[20].IsSelected = false;
                Assert.Null(view.Form.Validate!());
                itemArray[20].IsSelected = true;
                itemArray[20].ParentCategoryPath = "技术资料 / 雷达项目";
                Assert.Null(view.Form.Validate!());
            }
            finally { view.Form.Close(); owner.Close(); }
        });
    }

    [Fact]
    public void Preview_ValidationRejectsExcessiveHierarchyDepthAndOversizedParentSegment()
    {
        host.Run(() =>
        {
            FileSmartOrganizationItem item = CreateItem("设备协议.pdf", "设备协议");
            var owner = new Window();
            var view = new FileSmartOrganizationPreviewView(owner, new FileSmartOrganizationAnalysis { Items = [item] }, false, []);
            try
            {
                item.ParentCategoryPath = string.Join(" / ", Enumerable.Range(1, 17).Select(index => $"分类{index}"));
                Assert.NotNull(view.Form.Validate!());
                item.ParentCategoryPath = "技术资料 / " + new string('类', 101);
                Assert.NotNull(view.Form.Validate!());
                item.ParentCategoryPath = "技术资料 / 雷达项目";
                Assert.Null(view.Form.Validate!());
            }
            finally { view.Form.Close(); owner.Close(); }
        });
    }

    [Theory]
    [InlineData("CON / 项目")]
    [InlineData("技术资料 / 合同:待审核")]
    [InlineData("技术资料 / NUL.txt")]
    [InlineData("技术资料 / 项目.")]
    public void Preview_MoveModeRejectsInvalidParentFolderNamesButAcceptsValidHierarchy(string parentPath)
    {
        host.Run(() =>
        {
            FileSmartOrganizationItem item = CreateItem("设备协议.pdf", "设备协议") with { ParentCategoryPath = parentPath };
            var owner = new Window();
            var view = new FileSmartOrganizationPreviewView(owner, new FileSmartOrganizationAnalysis { Items = [item] }, true, []);
            try
            {
                Assert.NotNull(view.Form.Validate!());
                Tagged<ComboBox>(view.Form, "SmartSuggestionParent:" + item.Id).Text = "技术资料 / 雷达项目";
                Assert.Null(view.Form.Validate!());
                Assert.Contains("技术资料 / 雷达项目 / 设备协议", Tagged<TextBlock>(view.Form, "SmartSuggestionPath:" + item.Id).Text, StringComparison.Ordinal);
            }
            finally { view.Form.Close(); owner.Close(); }
        });
    }

    [Fact]
    public void Preview_ValidationRejectsInvalidSelectedCategories_IncludingOtherPages()
    {
        host.Run(() =>
        {
            FileSmartOrganizationItem[] itemArray = Enumerable.Range(1, 21)
                .Select(index => CreateItem($"文档_{index:00}.pdf", "文档")).ToArray();
            var owner = new Window();
            var view = new FileSmartOrganizationPreviewView(owner, new FileSmartOrganizationAnalysis { Items = itemArray }, false, []);
            try
            {
                itemArray[20].CollectionName = " ";
                Assert.NotNull(view.Form.Validate!());
                itemArray[20].CollectionName = new string('类', 101);
                Assert.NotNull(view.Form.Validate!());
                itemArray[20].CollectionName = "合同:待审核";
                Assert.Null(view.Form.Validate!());
                itemArray[20].CollectionName = " ";
                itemArray[20].IsSelected = false;
                Assert.Null(view.Form.Validate!());
            }
            finally { view.Form.Close(); owner.Close(); }
        });
    }

    [Theory]
    [InlineData("技术资料 / 设备协议")]
    [InlineData("技术资料\\设备协议")]
    public void Preview_SoftwareModeRequiresLeafNameAndKeepsHierarchyInParentField(string categoryName)
    {
        host.Run(() =>
        {
            FileSmartOrganizationItem item = CreateItem("设备协议.pdf", categoryName);
            var owner = new Window();
            var view = new FileSmartOrganizationPreviewView(owner, new FileSmartOrganizationAnalysis { Items = [item] }, false, []);
            try
            {
                Assert.NotNull(view.Form.Validate!());
                Tagged<TextBox>(view.Form, "SmartSuggestionCategory:" + item.Id).Text = "设备协议";
                Tagged<ComboBox>(view.Form, "SmartSuggestionParent:" + item.Id).Text = "技术资料 / 雷达项目";
                Assert.Null(view.Form.Validate!());
                Assert.Contains("技术资料 / 雷达项目 / 设备协议", Tagged<TextBlock>(view.Form, "SmartSuggestionPath:" + item.Id).Text, StringComparison.Ordinal);
            }
            finally { view.Form.Close(); owner.Close(); }
        });
    }

    [Theory]
    [InlineData("CON")]
    [InlineData("合同:待审核")]
    [InlineData("..")]
    [InlineData("工作//协议")]
    [InlineData("工作 / 协议")]
    [InlineData("工作\\协议")]
    public void Preview_MoveModeRejectsInvalidFolderNames(string categoryName)
    {
        host.Run(() =>
        {
            FileSmartOrganizationItem item = CreateItem("设备协议.pdf", categoryName);
            var owner = new Window();
            var view = new FileSmartOrganizationPreviewView(owner, new FileSmartOrganizationAnalysis { Items = [item] }, true, []);
            try
            {
                Assert.NotNull(view.Form.Validate!());
                Tagged<TextBox>(view.Form, "SmartSuggestionCategory:" + item.Id).Text = "设备协议";
                Assert.Null(view.Form.Validate!());
                Assert.Contains(Descendants(view.Form).OfType<Button>(), button => Equals(button.Content, "预览移动路径"));
            }
            finally { view.Form.Close(); owner.Close(); }
        });
    }

    [Fact]
    public void Preview_BatchParentUpdatesSelectedItemsAcrossPages_AndKeepsCurrentPageAndLeafEdits()
    {
        host.Run(() =>
        {
            FileSmartOrganizationItem[] itemArray = Enumerable.Range(1, 24)
                .Select(index => CreateItem($"设备协议_{index:00}.pdf", "设备协议") with { ParentCategoryPath = "原分类" }).ToArray();
            itemArray[2] = itemArray[2] with { Status = FileOperationStatus.Skipped, Message = "文件暂不可用。" };
            var owner = new Window();
            var view = new FileSmartOrganizationPreviewView(owner, new FileSmartOrganizationAnalysis { Items = itemArray }, false, []);
            try
            {
                Tagged<TextBox>(view.Form, "SmartSuggestionCategory:" + itemArray[0].Id).Text = "接口协议";
                Tagged<CheckBox>(view.Form, "SmartSuggestionInclude:" + itemArray[1].Id).IsChecked = false;
                ClickTagged(view.Form, "SmartNextPage");
                Tagged<TextBox>(view.Form, "SmartSuggestionCategory:" + itemArray[23].Id).Text = "历史协议";
                ComboBox batchParent = Tagged<ComboBox>(view.Form, "SmartBatchParent");
                batchParent.Text = "技术资料 / 雷达项目";
                Assert.Contains("22", Tagged<Button>(view.Form, "SmartApplyBatchParent").Content.ToString(), StringComparison.Ordinal);

                ClickTagged(view.Form, "SmartApplyBatchParent");

                Assert.Equal(4, SuggestionCheckboxes(view.Form).Count());
                Assert.False(Tagged<Button>(view.Form, "SmartNextPage").IsEnabled);
                Assert.Equal("技术资料 / 雷达项目", batchParent.Text);
                Assert.Equal("技术资料 / 雷达项目", Tagged<ComboBox>(view.Form, "SmartSuggestionParent:" + itemArray[23].Id).Text);
                Assert.Contains("技术资料 / 雷达项目 / 历史协议", Tagged<TextBlock>(view.Form, "SmartSuggestionPath:" + itemArray[23].Id).Text, StringComparison.Ordinal);
                Assert.All(itemArray.Where((_, index) => index is not 1 and not 2), item => Assert.Equal("技术资料 / 雷达项目", item.ParentCategoryPath));
                Assert.Equal("原分类", itemArray[1].ParentCategoryPath);
                Assert.Equal("原分类", itemArray[2].ParentCategoryPath);
                Assert.False(itemArray[1].IsSelected);
                Assert.True(itemArray[2].IsSelected);
                Assert.Equal("接口协议", itemArray[0].CollectionName);
                Assert.Equal("历史协议", itemArray[23].CollectionName);
                Assert.False(string.IsNullOrWhiteSpace(Tagged<TextBlock>(view.Form, "SmartBatchParentMessage").Text));

                ClickTagged(view.Form, "SmartPreviousPage");

                Assert.Equal("技术资料 / 雷达项目", Tagged<ComboBox>(view.Form, "SmartSuggestionParent:" + itemArray[0].Id).Text);
                Assert.Equal("接口协议", Tagged<TextBox>(view.Form, "SmartSuggestionCategory:" + itemArray[0].Id).Text);
                Assert.False(Tagged<CheckBox>(view.Form, "SmartSuggestionInclude:" + itemArray[1].Id).IsChecked);
                Assert.Null(view.Form.Validate!());
            }
            finally { view.Form.Close(); owner.Close(); }
        });
    }

    [Fact]
    public void Preview_BatchParentButtonTracksEligibleSelection_IncludingOtherPages()
    {
        host.Run(() =>
        {
            FileSmartOrganizationItem[] itemArray = Enumerable.Range(1, 21)
                .Select(index => CreateItem($"协议_{index:00}.pdf", "设备协议", isSelected: false)).ToArray();
            itemArray[0] = itemArray[0] with { IsSelected = true, Status = FileOperationStatus.Skipped };
            var owner = new Window();
            var view = new FileSmartOrganizationPreviewView(owner, new FileSmartOrganizationAnalysis { Items = itemArray }, false, []);
            try
            {
                Assert.False(Tagged<Button>(view.Form, "SmartApplyBatchParent").IsEnabled);
                ClickTagged(view.Form, "SmartNextPage");
                Tagged<CheckBox>(view.Form, "SmartSuggestionInclude:" + itemArray[20].Id).IsChecked = true;
                Assert.True(Tagged<Button>(view.Form, "SmartApplyBatchParent").IsEnabled);
                Assert.Contains("1", Tagged<Button>(view.Form, "SmartApplyBatchParent").Content.ToString(), StringComparison.Ordinal);
                ClickTagged(view.Form, "SmartPreviousPage");
                Assert.True(Tagged<Button>(view.Form, "SmartApplyBatchParent").IsEnabled);

                ClickTagged(view.Form, "SmartClearSelection");

                Assert.False(Tagged<Button>(view.Form, "SmartApplyBatchParent").IsEnabled);
                ClickTagged(view.Form, "SmartSelectRecommended");
                Assert.True(Tagged<Button>(view.Form, "SmartApplyBatchParent").IsEnabled);
                Assert.Contains("20", Tagged<Button>(view.Form, "SmartApplyBatchParent").Content.ToString(), StringComparison.Ordinal);
            }
            finally { view.Form.Close(); owner.Close(); }
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Preview_BatchParentCanBeCleared_WithoutValidatingOrChangingLeafEdits(bool moveFiles)
    {
        host.Run(() =>
        {
            FileSmartOrganizationItem[] itemArray =
            [
                CreateItem("接口协议.pdf", "接口协议") with { ParentCategoryPath = "旧父级" },
                CreateItem("附件.pdf", " ") with { ParentCategoryPath = "旧父级 / 子级" }
            ];
            var owner = new Window();
            var view = new FileSmartOrganizationPreviewView(owner, new FileSmartOrganizationAnalysis { Items = itemArray }, moveFiles, []);
            try
            {
                ComboBox batchParent = Tagged<ComboBox>(view.Form, "SmartBatchParent");
                batchParent.Text = " 工作资料 /  新项目 ";

                ClickTagged(view.Form, "SmartApplyBatchParent");

                Assert.All(itemArray, item => Assert.Equal("工作资料 / 新项目", item.ParentCategoryPath));
                Assert.Equal(" ", itemArray[1].CollectionName);
                Assert.NotNull(view.Form.Validate!());
                batchParent.Text = "";

                ClickTagged(view.Form, "SmartApplyBatchParent");

                Assert.All(itemArray, item => { Assert.Equal("", item.ParentCategoryPath); Assert.True(item.IsSelected); });
                Assert.Equal("接口协议", itemArray[0].CollectionName);
                Assert.Equal(" ", itemArray[1].CollectionName);
                Assert.DoesNotContain("旧父级", Tagged<TextBlock>(view.Form, "SmartSuggestionPath:" + itemArray[0].Id).Text, StringComparison.Ordinal);
                Assert.NotNull(view.Form.Validate!());
            }
            finally { view.Form.Close(); owner.Close(); }
        });
    }

    [Theory]
    [InlineData(false, "..")]
    [InlineData(false, "技术资料 / .. / 外部")]
    [InlineData(false, "技术资料 // 雷达项目")]
    [InlineData(false, "/ 技术资料")]
    [InlineData(false, "技术资料 /")]
    [InlineData(true, "CON / 项目")]
    [InlineData(true, "技术资料 / 合同:待审核")]
    [InlineData(true, "技术资料 / NUL.txt")]
    [InlineData(true, "技术资料 / 项目.")]
    public void Preview_BatchParentRejectsInvalidPath_WithoutPartiallyChangingAnyPage(bool moveFiles, string parentPath)
    {
        AssertInvalidBatchParent(moveFiles, parentPath);
    }

    [Fact]
    public void Preview_BatchParentRejectsSixteenParentLevelsAndOversizedSegment()
    {
        AssertInvalidBatchParent(false, string.Join(" / ", Enumerable.Range(1, 16).Select(index => $"分类{index}")));
        AssertInvalidBatchParent(false, "资料 / " + new string('类', 101));
    }

    [Fact]
    public void Preview_BatchParentOffersExistingHierarchy_AndAllowsSoftwareOnlyPunctuation()
    {
        host.Run(() =>
        {
            FileSmartOrganizationItem item = CreateItem("接口协议.pdf", "接口协议");
            var root = new FileCollection { Id = "technical", Name = "技术资料" };
            var child = new FileCollection { Id = "radar", Name = "雷达项目" };
            FileCollectionTreeNode[] tree =
            [
                new() { Key = "collection:technical", Name = "技术资料", FullName = "技术资料", Collection = root,
                    CollectionIds = [root.Id, child.Id], Children =
                    [new() { Key = "collection:radar", Name = "雷达项目", FullName = "技术资料 / 雷达项目", Collection = child, CollectionIds = [child.Id] }] }
            ];
            var owner = new Window();
            var view = new FileSmartOrganizationPreviewView(owner, new FileSmartOrganizationAnalysis { Items = [item] }, false, [root, child], tree);
            try
            {
                ComboBox batchParent = Tagged<ComboBox>(view.Form, "SmartBatchParent");
                Assert.True(batchParent.IsEditable);
                Assert.Contains(batchParent.Items.Cast<object>(), option => Equals(option, "技术资料 / 雷达项目"));
                batchParent.SelectedItem = "技术资料 / 雷达项目";
                ClickTagged(view.Form, "SmartApplyBatchParent");
                Assert.Equal("技术资料 / 雷达项目", item.ParentCategoryPath);

                batchParent.Text = "资料:待审 / 项目";
                ClickTagged(view.Form, "SmartApplyBatchParent");

                Assert.Equal("资料:待审 / 项目", item.ParentCategoryPath);
                Assert.Null(view.Form.Validate!());
            }
            finally { view.Form.Close(); owner.Close(); }
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Preview_BatchParentStaysInMemoryUntilConfirmation_ThenCreatesSharedHierarchy(bool confirm)
    {
        string directory = Path.Combine(Path.GetTempPath(), "TuantuanSmartBatchUi", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var store = new DataStore(Path.Combine(directory, "state"));
            store.Initialize();
            using var service = new FileAssistantService(store);
            ManagedFile[] fileArray = new[] { "接口协议.txt", "通信协议.txt" }.Select(name =>
            {
                string path = Path.Combine(directory, name);
                File.WriteAllText(path, "独立测试原文，预览不会修改。");
                return service.Catalog.RegisterFile(path);
            }).ToArray();
            DateTime[] modifiedArray = fileArray.Select(file => File.GetLastWriteTimeUtc(file.Path)).ToArray();
            FileSmartOrganizationAnalysis analysis = await service.AnalyzeSmartOrganizationAsync(fileArray.Select(file => file.Id), false);
            foreach (FileSmartOrganizationItem item in analysis.Items) { item.IsSelected = true; item.CollectionName = "设备协议"; }
            host.Run(() =>
            {
                var owner = new Window();
                var view = new FileSmartOrganizationPreviewView(owner, analysis, false, []);
                try
                {
                    Tagged<ComboBox>(view.Form, "SmartBatchParent").Text = "工作资料 / 雷达项目";
                    ClickTagged(view.Form, "SmartApplyBatchParent");
                    if (confirm) Assert.Null(view.Form.Validate!());
                }
                finally { view.Form.Close(); owner.Close(); }
            });

            Assert.Empty(service.Catalog.LoadCollections());
            Assert.Empty(service.Catalog.LoadOperations());
            Assert.Empty(service.LoadCollectionTree());
            Assert.All(fileArray, file => Assert.True(service.Catalog.FindFile(file.Id)!.Inbox));

            if (confirm)
            {
                IReadOnlyList<FileOperationRecord> records = await service.ApplySmartCollectionsAsync(analysis);
                Assert.Equal(2, records.Count);
                Assert.All(records, record => Assert.Equal(FileOperationStatus.Succeeded, record.Status));
                FileCollectionTreeNode root = Assert.Single(service.LoadCollectionTree());
                Assert.Equal("工作资料", root.Name);
                FileCollectionTreeNode parent = Assert.Single(root.Children);
                Assert.Equal("雷达项目", parent.Name);
                FileCollectionTreeNode leaf = Assert.Single(parent.Children);
                Assert.Equal("设备协议", leaf.Name);
                Assert.All(fileArray, file => Assert.Equal(leaf.Collection!.Id, Assert.Single(service.Catalog.FindFile(file.Id)!.Collections).Id));
            }
            for (int index = 0; index < fileArray.Length; index++)
            {
                Assert.Equal(fileArray[index].Path, service.Catalog.FindFile(fileArray[index].Id)!.Path);
                Assert.Equal("独立测试原文，预览不会修改。", File.ReadAllText(fileArray[index].Path));
                Assert.Equal(modifiedArray[index], File.GetLastWriteTimeUtc(fileArray[index].Path));
            }
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public void Preview_ReferenceScene_RendersNativeSuggestionCardsWithoutShowingWindow()
    {
        host.Run(() =>
        {
            FileSmartOrganizationItem protocol = CreateItem("设备通信协议_v1.6.pdf", "设备协议");
            protocol.ParentCategoryPath = "技术资料 / 雷达项目";
            FileSmartOrganizationItem invoice = CreateItem("十月报销明细.xlsx", "发票报销");
            invoice.ParentCategoryPath = "财务资料";
            FileSmartOrganizationItem notes = CreateItem("项目会议记录.docx", "会议纪要", FileSmartConfidence.Medium);
            notes.ParentCategoryPath = "工作资料 / 雷达项目";
            FileSmartOrganizationItem unknown = CreateItem("未命名附件.bin", "其他文件", FileSmartConfidence.Low, false) with
            {
                ContentStatus = "暂不支持此格式的正文提取，仅根据文件名和类型建议。"
            };
            var owner = new Window();
            var view = new FileSmartOrganizationPreviewView(owner,
                new FileSmartOrganizationAnalysis { Items = [protocol, invoice, notes, unknown] }, false, []);
            try
            {
                string output = Path.Combine(RepositoryRoot(), "artifacts", "file-assistant-wpf", "visuals");
                Directory.CreateDirectory(output);
                Render(view.Form, Path.Combine(output, "smart-organization-hierarchy.png"), 920, 780);
                Tagged<ComboBox>(view.Form, "SmartBatchParent").Text = "工作文档 / 雷达项目";
                ClickTagged(view.Form, "SmartApplyBatchParent");
                Render(view.Form, Path.Combine(output, "smart-organization-bulk-parent.png"), 920, 780);
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(view.Form).Handle);
            }
            finally { view.Form.Close(); owner.Close(); }
        });
    }

    private static FileSmartOrganizationItem CreateItem(string name, string categoryName,
        FileSmartConfidence confidence = FileSmartConfidence.High, bool isSelected = true) => new()
    {
        FileId = Guid.NewGuid().ToString("N"),
        SourcePath = Path.Combine("C:\\项目资料", name),
        SourceSize = 1024,
        SourceModifiedUtc = new DateTimeOffset(2026, 10, 16, 8, 0, 0, TimeSpan.Zero),
        Suggestion = new FileSmartSuggestion
        {
            CategoryName = categoryName,
            Confidence = confidence,
            Reason = $"文件名与类型提供“{categoryName}”用途线索。"
        },
        CollectionName = categoryName,
        ContentStatus = "未读取正文，仅根据文件名和类型建议。",
        IsSelected = isSelected
    };

    private void AssertInvalidBatchParent(bool moveFiles, string parentPath)
    {
        host.Run(() =>
        {
            FileSmartOrganizationItem[] itemArray = Enumerable.Range(1, 21)
                .Select(index => CreateItem($"协议_{index:00}.pdf", "设备协议") with { ParentCategoryPath = $"原分类{index}" }).ToArray();
            string[] originalParentArray = itemArray.Select(item => item.ParentCategoryPath).ToArray();
            var owner = new Window();
            var view = new FileSmartOrganizationPreviewView(owner, new FileSmartOrganizationAnalysis { Items = itemArray }, moveFiles, []);
            try
            {
                Tagged<ComboBox>(view.Form, "SmartBatchParent").Text = parentPath;

                ClickTagged(view.Form, "SmartApplyBatchParent");

                Assert.Equal(originalParentArray, itemArray.Select(item => item.ParentCategoryPath));
                Assert.All(itemArray, item => { Assert.Equal("设备协议", item.CollectionName); Assert.True(item.IsSelected); });
                Assert.False(string.IsNullOrWhiteSpace(Tagged<TextBlock>(view.Form, "SmartBatchParentMessage").Text));
                Assert.Equal(originalParentArray[0], Tagged<ComboBox>(view.Form, "SmartSuggestionParent:" + itemArray[0].Id).Text);
            }
            finally { view.Form.Close(); owner.Close(); }
        });
    }

    private static IEnumerable<CheckBox> SuggestionCheckboxes(DependencyObject root) => Descendants(root).OfType<CheckBox>()
        .Where(check => check.Tag is string tag && tag.StartsWith("SmartSuggestionInclude:", StringComparison.Ordinal));

    private static T Tagged<T>(DependencyObject root, string tag) where T : FrameworkElement =>
        Assert.Single(Descendants(root).OfType<T>(), element => Equals(element.Tag, tag));

    private static void ClickTagged(DependencyObject root, string tag)
    {
        Button button = Tagged<Button>(root, tag);
        Assert.True(button.IsEnabled);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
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

    private static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
    {
        foreach (DependencyObject child in LogicalTreeHelper.GetChildren(parent).OfType<DependencyObject>())
        {
            yield return child;
            foreach (DependencyObject descendant in Descendants(child)) yield return descendant;
        }
    }

    private static void Render(Window window, string path, double width, double height)
    {
        var root = (FrameworkElement)window.Content;
        window.Content = null;
        var canvas = new Border { Width = width, Height = height, Background = window.Background, Child = root };
        canvas.Resources.MergedDictionaries.Add(window.Resources);
        System.Windows.Documents.TextElement.SetFontFamily(canvas, window.FontFamily);
        try
        {
            canvas.Measure(new Size(width, height));
            canvas.Arrange(new Rect(0, 0, width, height));
            canvas.UpdateLayout();
            var frame = new DispatcherFrame();
            canvas.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () => frame.Continue = false);
            Dispatcher.PushFrame(frame);
            canvas.UpdateLayout();
            var bitmap = new RenderTargetBitmap((int)width, (int)height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(canvas);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(bitmap));
            using FileStream output = File.Create(path);
            png.Save(output);
        }
        finally { canvas.Child = null; window.Content = root; }
    }

    private static string RepositoryRoot()
    {
        for (DirectoryInfo? directory = new(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "Tuantuan.slnx"))) return directory.FullName;
        throw new DirectoryNotFoundException("无法找到测试产物目录。");
    }
}
