using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using Tuantuan.AI;
using Tuantuan.Data;
using Tuantuan.Desktop;
using Tuantuan.Files;
using Tuantuan.Files.Views;
using Xunit;

namespace Tuantuan.Tests;

/// <summary>验证设计器与运行时共用 XAML，参数为空的布局不访问应用服务。</summary>
[Collection("Hidden WPF draft lifecycle")]
public sealed class DesktopDesignerLayoutTests(HiddenWpfHost host)
{
    [Theory]
    [InlineData("Tuantuan.Desktop.SettingsWindowLayout", "Tabs")]
    [InlineData("Tuantuan.Desktop.AiSettingsLayout", "Model")]
    [InlineData("Tuantuan.Desktop.SpeechSettingsLayout", "WindowsVoice")]
    [InlineData("Tuantuan.Desktop.SkinSettingsLayout", "PetPicker")]
    [InlineData("Tuantuan.Desktop.HotkeySettingsLayout", "NotesEditor")]
    [InlineData("Tuantuan.Desktop.AppUpdateLayout", "ManifestUrl")]
    [InlineData("Tuantuan.Desktop.AiSettingsWindowLayout", "EditorHost")]
    [InlineData("Tuantuan.Desktop.SpeechSettingsWindowLayout", "EditorHost")]
    [InlineData("Tuantuan.Desktop.CompanionDialogLayout", "ConfirmButton")]
    [InlineData("Tuantuan.Desktop.NotificationLayout", "Message")]
    [InlineData("Tuantuan.Desktop.LocalCommandLayout", "Palette")]
    [InlineData("Tuantuan.Files.FilePanelLayout", "OrganizeButton")]
    [InlineData("Tuantuan.Files.Views.FileInspectorView", "NoteEditor")]
    [InlineData("Tuantuan.Files.Views.FileFiltersView", "Extension")]
    [InlineData("Tuantuan.Files.Views.FilePreviewView", "ContentText")]
    [InlineData("Tuantuan.Files.Views.FileBatchMetadataView", "Mode")]
    [InlineData("Tuantuan.Files.Views.FileCollectionChoiceView", "Collection")]
    [InlineData("Tuantuan.Files.Views.FileMoreMenuView", "HistoryButton")]
    [InlineData("Tuantuan.Files.Views.FileIntakeOptionsView", "IntakeMode")]
    [InlineData("Tuantuan.Files.Views.FolderIntakeOptionsView", "IncludeSubdirectories")]
    public void ParameterlessLayout_LoadsRealNamedControls_WithoutOpeningWindows(string typeName, string controlName)
    {
        host.Run(() =>
        {
            int windowCount = Application.Current.Windows.Count;
            Type type = typeof(SettingsWindow).Assembly.GetType(typeName, throwOnError: true)!;
            Assert.True(type.IsPublic, "设计器视图必须能够由独立宿主公开实例化。");
            Assert.NotNull(type.GetConstructor(Type.EmptyTypes));
            var view = Assert.IsAssignableFrom<UserControl>(Activator.CreateInstance(type));
            Assert.NotNull(view.FindName(controlName));
            Assert.NotNull(view.Content);
            view.Measure(new Size(540, 550));
            view.Arrange(new Rect(0, 0, 540, 550));
            Assert.True(view.ActualWidth > 0);
            Assert.Equal(windowCount, Application.Current.Windows.Count);
        });
    }

    [Fact]
    public void SpeechProviderSwitch_RetainsXamlControlsAndShowsOnlyRelevantFields()
    {
        using var context = new LayoutContext();
        host.Run(() =>
        {
            using var editor = new SpeechSettingsView(context.Store, (_, _) => { }, _ => { }, getWindowsVoices: () => []);
            Grid body = Assert.IsType<Grid>(editor.Content);
            SpeechSettingsLayout layout = Assert.IsType<SpeechSettingsLayout>(Assert.Single(body.Children.Cast<UIElement>()));
            TextBox baseUrl = layout.BaseUrl;
            TextBox windowsRate = layout.WindowsRate;
            Assert.Equal(Visibility.Collapsed, ((FrameworkElement)baseUrl.Parent).Visibility);
            Assert.Equal(Visibility.Visible, ((FrameworkElement)windowsRate.Parent).Visibility);
            layout.Provider.SelectedValue = SpeechProvider.OpenAi;
            Assert.Same(baseUrl, layout.BaseUrl);
            Assert.Equal(Visibility.Visible, ((FrameworkElement)baseUrl.Parent).Visibility);
            Assert.Equal(Visibility.Collapsed, ((FrameworkElement)windowsRate.Parent).Visibility);
            layout.Provider.SelectedValue = SpeechProvider.Windows;
            Assert.Same(windowsRate, layout.WindowsRate);
            Assert.Equal(Visibility.Visible, ((FrameworkElement)windowsRate.Parent).Visibility);
            Assert.Equal(new SpeechSettings(), context.Store.GetSetting(SpeechSettings.SettingsKey, new SpeechSettings()));
        });
    }

    [Fact]
    public async Task FilePanel_TaskProgressAndUnrelatedMetadata_KeepCardsAndRowsAttached()
    {
        using var context = new LayoutContext();
        using var service = new FileAssistantService(context.Store);
        string path = Path.Combine(context.Directory, "sample.txt");
        File.WriteAllText(path, "isolated fixture");
        ManagedFile file = service.Catalog.RegisterFile(path);
        FilePanelWindow? window = null;
        FilePanelLayout? layout = null;
        UIElement[]? cards = null;
        UIElement? firstRow = null;
        host.Run(() =>
        {
            window = new FilePanelWindow(service, (_, _) => { });
            layout = Assert.IsType<FilePanelLayout>(window.Content);
            cards = layout.Body.Children.Cast<UIElement>().ToArray();
            firstRow = Assert.Single(layout.InboxRows.Children.Cast<UIElement>());
            Assert.Empty(service.Tasks);
        });
        try
        {
            await service.RunBackgroundAsync("隔离进度验证", (task, _) => { task.Report(1, 2); task.Report(2, 2); return Task.FromResult(0); });
            service.Catalog.SetNote(file.Id, "metadata change does not alter this panel row");
            host.Run(() =>
            {
                typeof(FilePanelWindow).GetMethod("RenderSummary", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, null);
                Assert.Equal(cards, layout!.Body.Children.Cast<UIElement>().ToArray());
                Assert.Same(firstRow, Assert.Single(layout.InboxRows.Children.Cast<UIElement>()));
            });
        }
        finally { host.Run(() => window!.Close()); }
    }

    [Fact]
    public void Inspector_UnrelatedSettingsAndStarChange_KeepEditorDraftAndExpandedSections()
    {
        using var context = new LayoutContext();
        using var service = new FileAssistantService(context.Store);
        string path = Path.Combine(context.Directory, "inspector.txt");
        File.WriteAllText(path, "isolated inspector fixture");
        ManagedFile file = service.Catalog.RegisterFile(path);
        host.Run(() =>
        {
            var window = new FilesWindow(service);
            try
            {
                window.NavigateTo("all", file.Id);
                StackPanel inspector = (StackPanel)typeof(FilesWindow).GetField("_inspector", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
                FileInspectorView view = Assert.IsType<FileInspectorView>(Assert.Single(inspector.Children.Cast<UIElement>()));
                TextBox editor = view.NoteEditor;
                editor.Text = "unsaved draft";
                view.NoteSection.IsExpanded = true;
                view.RelatedSection.IsExpanded = true;
                UIElement? preview = view.ImagePreviewHost.Content as UIElement;
                service.Store.SetSetting("isolated-layout-setting", true);
                typeof(FilesWindow).GetMethod("RenderInspector", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, null);
                Assert.Same(view, Assert.Single(inspector.Children.Cast<UIElement>()));
                Assert.Same(editor, view.NoteEditor);
                Assert.Equal("unsaved draft", editor.Text);
                Assert.True(view.NoteSection.IsExpanded);
                service.Catalog.SetStarred(file.Id, true);
                typeof(FilesWindow).GetMethod("RenderInspector", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, null);
                Assert.Equal("★", view.StarButton.Content);
                Assert.Equal("unsaved draft", editor.Text);
                Assert.True(view.RelatedSection.IsExpanded);
                Assert.Same(preview, view.ImagePreviewHost.Content);
            }
            finally { window.Close(); }
        });
        service.Dispose();
        Assert.True(SpinWait.SpinUntil(() => service.Tasks.All(task => task.IsFinished), TimeSpan.FromSeconds(5)));
    }

    private sealed class LayoutContext : IDisposable
    {
        internal string Directory { get; } = Path.Combine(Path.GetTempPath(), "TuantuanDesktopLayoutTests", Guid.NewGuid().ToString("N"));
        internal DataStore Store { get; }

        internal LayoutContext()
        {
            System.IO.Directory.CreateDirectory(Directory);
            Store = new DataStore(Path.Combine(Directory, "state"));
            Store.Initialize();
        }

        public void Dispose() => System.IO.Directory.Delete(Directory, recursive: true);
    }
}
