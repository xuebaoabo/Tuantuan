using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using Tuantuan.Data;
using Tuantuan.Files;
using Tuantuan.Files.ToolPages;
using Tuantuan.Files.ToolPages.Editors;
using Tuantuan.Files.Views;
using Xunit;

namespace Tuantuan.Tests;

/// <summary>工具页的实际 XAML 加载与刷新稳定性；只使用隔离的临时资料库。</summary>
[Collection("Hidden WPF draft lifecycle")]
public sealed class FileToolPageStabilityTests(HiddenWpfHost host)
{
    [Fact]
    public void History_RefreshAndNavigation_PreserveSearchPageAndControlInstances()
    {
        using var context = new ToolPageContext();
        for (int index = 0; index < 201; index++)
            context.Service.Catalog.AppendOperation(new FileOperationRecord { SourcePath = "设备协议-" + index, Kind = FileActionKind.Copy, Status = FileOperationStatus.Succeeded });
        host.Run(() =>
        {
            var window = new FilesWindow(context.Service);
            try
            {
                window.NavigateTo("history");
                HistoryPage history = Field<HistoryPage>(window, "_historyPage");
                history.SearchInput.Text = "设备协议";
                history.SearchInput.CaretIndex = 2;
                history.NextButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(1, history.PageIndex);
                UIElement record = Assert.Single(history.RecordCards.Children.Cast<UIElement>());

                Invoke(window, "RefreshWorkspace");
                Assert.Same(history, Field<HistoryPage>(window, "_historyPage"));
                Assert.Same(record, Assert.Single(history.RecordCards.Children.Cast<UIElement>()));
                Assert.Equal("设备协议", history.SearchInput.Text);
                Assert.Equal(2, history.SearchInput.CaretIndex);
                Assert.Equal(1, history.PageIndex);

                window.NavigateTo("recycle");
                HistoryPage recycle = Field<HistoryPage>(window, "_recycleHistoryPage");
                Assert.NotSame(history, recycle);
                Assert.Empty(recycle.SearchInput.Text);
                window.NavigateTo("history");
                Assert.Same(history, Field<HistoryPage>(window, "_historyPage"));
                Assert.Equal("设备协议", history.SearchInput.Text);
                Assert.Equal(1, history.PageIndex);
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public async Task DuplicateSelection_UpdatesExistingRows_AndRetainsOneCopy()
    {
        using var context = new ToolPageContext();
        ManagedFile first = context.AddFile("first.txt", "identical data");
        ManagedFile second = context.AddFile("second.txt", "identical data");
        await context.Service.Duplicates.ScanAsync([first, second]);
        host.Run(() =>
        {
            var window = new FilesWindow(context.Service);
            try
            {
                window.NavigateTo("duplicates");
                DuplicatesPage page = Field<DuplicatesPage>(window, "_duplicatesPage");
                DuplicateGroupCard card = Assert.IsType<DuplicateGroupCard>(Assert.Single(page.GroupCards.Children.Cast<UIElement>()));
                DuplicateMemberRow row = Assert.IsType<DuplicateMemberRow>(card.MemberRows.Children[0]);
                DuplicateMemberRow other = Assert.IsType<DuplicateMemberRow>(card.MemberRows.Children[1]);

                row.RecycleButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Same(page, Field<DuplicatesPage>(window, "_duplicatesPage"));
                Assert.Same(row, card.MemberRows.Children[0]);
                Assert.Same(other, card.MemberRows.Children[1]);
                Assert.Equal(1, context.Service.Duplicates.CurrentGroups.Single().SelectedCount);
                Assert.Equal("预览回收 1 份副本", page.RecycleSelectedButton.Content);

                other.RecycleButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(1, context.Service.Duplicates.CurrentGroups.Single().SelectedCount);
                Invoke(window, "RefreshWorkspace");
                Assert.Same(card, Assert.Single(page.GroupCards.Children.Cast<UIElement>()));
                page.KeepAllButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(0, context.Service.Duplicates.CurrentGroups.Single().SelectedCount);
                Assert.False(page.RecycleSelectedButton.IsEnabled);
                Assert.Same(row, card.MemberRows.Children[0]);
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void RuleCounts_Complete_UpdatesBadgeWithoutRecreatingPageOrCards()
    {
        using var context = new ToolPageContext();
        FileCollection collection = context.Service.Catalog.CreateCollection("技术资料");
        var rule = new FileRule { Name = "协议文件", Conditions = [new FileRuleCondition { Field = FileRuleConditionField.Name, Value = "协议" }], Actions = [new FileRuleAction { Kind = FileActionKind.AddCollection, TargetId = collection.Id }] };
        context.Service.Catalog.SaveRule(rule);
        host.Run(() =>
        {
            var window = new FilesWindow(context.Service);
            try
            {
                window.NavigateTo("rules");
                RulesPage page = Field<RulesPage>(window, "_rulesPage");
                RuleCard card = Assert.IsType<RuleCard>(Assert.Single(page.RuleCards.Children.Cast<UIElement>()));
                SetField(window, "_countsCache", (IReadOnlyList<FileRuleCounts>)new[] { new FileRuleCounts(rule.Id, 4, 3, 1, 0) });
                SetField(window, "_countsCacheKey", Field<string>(window, "_requestedCountsKey"));

                Invoke(window, "RefreshRuleCountsView");
                Assert.Equal("命中 3 份", card.HitCount.Text);
                Assert.Same(card, Assert.Single(page.RuleCards.Children.Cast<UIElement>()));
                Invoke(window, "RefreshWorkspace");
                Assert.Same(page, Field<RulesPage>(window, "_rulesPage"));
                Assert.Same(card, Assert.Single(page.RuleCards.Children.Cast<UIElement>()));
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void LocationsPanel_FirstMeasure_ChoosesResponsiveColumnsBeforeFirstArrange()
    {
        host.Run(() =>
        {
            var panel = new AdaptiveLocationPanel();
            var first = new Border { Height = 100 };
            var second = new Border { Height = 120 };
            panel.Children.Add(first); panel.Children.Add(second);
            panel.Measure(new Size(700, double.PositiveInfinity));
            panel.Arrange(new Rect(0, 0, 700, panel.DesiredSize.Height));
            Assert.Equal(100, VisualTreeHelper.GetOffset(second).Y);
            Assert.Equal(700, second.ActualWidth);

            panel.Measure(new Size(900, double.PositiveInfinity));
            panel.Arrange(new Rect(0, 0, 900, panel.DesiredSize.Height));
            Assert.Equal(0, VisualTreeHelper.GetOffset(second).Y);
            Assert.Equal(450, VisualTreeHelper.GetOffset(second).X);
            Assert.Equal(450, second.ActualWidth);
        });
    }

    [Fact]
    public void ToolPagesAndEditors_LoadWithoutServiceOrUserDatabase()
    {
        host.Run(() =>
        {
            UserControl[] views = [new RulesPage(), new LocationsPage(), new HistoryPage(), new DuplicatesPage(),
                new RuleCard(), new LocationCard(), new HistoryRecordCard(), new DuplicateGroupCard(), new DuplicateMemberRow(),
                new RuleEditor(), new RuleConditionEditor(), new RuleActionEditor(), new LocationEditor(),
                new RenameOptionsEditor(), new FileOperationOptionsEditor(), new DuplicateScanEditor(),
                new OperationPreviewEditor(), new OperationPreviewStep(), new DuplicateRecycleEditor(), new DuplicateRecycleGroup(),
                new ToolToggleSwitch(), new ToolEmptyState(), new SmartOrganizationOptionsContent(), new SmartOrganizationPreviewContent(),
                new SmartSuggestionRow(), new SmartBatchParentEditor(), new FileFormTextField(), new FileFormChoiceField(), new FileFormCheckField()];
            foreach (UserControl view in views)
            {
                Assert.NotNull(view.Content);
                view.Measure(new Size(980, 720));
                view.Arrange(new Rect(0, 0, 980, 720));
                Assert.True(view.DesiredSize.Height > 0);
            }
        });
    }

    [Fact]
    public void FileForm_XamlShellAndFieldTemplates_PreserveApiAndInlineValidation()
    {
        host.Run(() =>
        {
            var owner = new Window();
            var form = new FileForm(owner, "规则编辑", "保存规则");
            try
            {
                Assert.Equal("规则编辑", form.Heading.Text);
                Assert.Equal("保存规则", form.ConfirmButton.Content);
                TextBox text = form.AddText("备注", "设计器字段", true);
                Assert.IsType<FileFormTextField>(form.Fields.Children[0]);
                Assert.True(text.AcceptsReturn);
                Assert.Equal("设计器字段", text.Text);
                ComboBox choice = form.AddChoice("选项", ["第一项", "第二项"], 1);
                Assert.Equal("第二项", choice.SelectedItem);
                Assert.IsType<FileFormChoiceField>(form.Fields.Children[1]);
                Assert.True(form.AddCheck("启用", true).IsChecked);
                Assert.IsType<FileFormCheckField>(form.Fields.Children[2]);
                form.Validate = () => "请补充规则名称";
                form.ConfirmButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal("请补充规则名称", form._error.Text);
                form.Validate = () => throw new InvalidOperationException("校验失败");
                form.ConfirmButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal("校验失败", form._error.Text);
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(form).Handle);
            }
            finally { form.Close(); owner.Close(); }
        });
    }

    [Fact]
    public void SmartPreview_PageChange_KeepsToolbarAndDetachesOldParentEditor()
    {
        host.Run(() =>
        {
            var owner = new Window();
            FileSmartOrganizationItem[] items = Enumerable.Range(0, 21).Select(index => new FileSmartOrganizationItem
            {
                SourcePath = $"C:\\设计样本\\协议{index}.pdf", CollectionName = "设备协议", ParentCategoryPath = "技术资料", IsSelected = true,
                Suggestion = new FileSmartSuggestion { Confidence = FileSmartConfidence.High, CategoryName = "设备协议" }
            }).ToArray();
            var view = new FileSmartOrganizationPreviewView(owner, new FileSmartOrganizationAnalysis { Items = items }, false, []);
            try
            {
                SmartOrganizationPreviewContent content = Assert.IsType<SmartOrganizationPreviewContent>(view.Form.Fields.Children[0]);
                Button next = content.NextButton, previous = content.PreviousButton;
                ComboBox batch = content.BatchParentEditor.ParentChoice;
                SmartSuggestionRow first = Assert.IsType<SmartSuggestionRow>(content.RowsHost.Children[0]);
                next.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Same(next, content.NextButton);
                Assert.Same(previous, content.PreviousButton);
                Assert.Same(batch, content.BatchParentEditor.ParentChoice);
                first.ParentChoice.Text = "已移除的旧编辑器";
                Assert.Equal("技术资料", items[0].ParentCategoryPath);
                previous.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal("技术资料", Assert.IsType<SmartSuggestionRow>(content.RowsHost.Children[0]).ParentChoice.Text);
            }
            finally { view.Form.Close(); owner.Close(); }
        });
    }

    private static T Field<T>(object target, string name) => (T)target.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(target)!;
    private static void SetField(object target, string name, object value) => target.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(target, value);
    private static void Invoke(object target, string name) => target.GetType().GetMethod(name, BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(target, null);

    private sealed class ToolPageContext : IDisposable
    {
        private readonly string _directory = Path.Combine(Path.GetTempPath(), "TuantuanToolPageTests", Guid.NewGuid().ToString("N"));
        internal FileAssistantService Service { get; }

        internal ToolPageContext()
        {
            Directory.CreateDirectory(_directory);
            var store = new DataStore(Path.Combine(_directory, "state"));
            store.Initialize();
            Service = new FileAssistantService(store);
        }

        internal ManagedFile AddFile(string name, string contents)
        {
            string path = Path.Combine(_directory, name);
            File.WriteAllText(path, contents);
            return Service.Catalog.RegisterFile(path);
        }

        public void Dispose()
        {
            Service.Dispose();
            Assert.True(SpinWait.SpinUntil(() => Service.Tasks.All(task => task.IsFinished), TimeSpan.FromSeconds(5)));
            Directory.Delete(_directory, true);
        }
    }
}
