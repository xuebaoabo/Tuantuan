using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using Tuantuan.Features;
using Tuantuan.Pet;
using Xunit;

namespace Tuantuan.Tests;

/// <summary>功能布局可独立载入，不依赖数据库、语音服务或桌面窗口句柄。</summary>
[Collection("Hidden WPF draft lifecycle")]
public sealed class FeatureXamlViewTests(HiddenWpfHost host)
{
    [Fact]
    public void FeatureViews_InitializeAndLayoutWithoutServicesOrNativeWindow()
    {
        host.Run(() =>
        {
            FeatureView[] views =
            [
                new CardShell(), new NotesView(), new TodosView(), new RemindersView(),
                new ChatView(), new TranslationView(), new AiActionView(), new CompactFeatureView(),
                new ContentGroupView(), new ContentGroupEditorView(), new CardAppearanceView(),
                new TimePickerView(), new ColorPaletteView(),
                new AiUsageDetailsView(), new AiUsageTrafficView(), new RadialMenuView()
            ];
            var window = new Window();
            window.Resources.MergedDictionaries.Add(new ResourceDictionary
            {
                Source = new Uri("/Tuantuan;component/Resources/Styles.xaml", UriKind.Relative)
            });
            try
            {
                foreach (FeatureView view in views)
                {
                    Assert.NotNull(view.Content);
                    window.Content = view;
                    view.Measure(new Size(520, 520));
                    view.Arrange(new Rect(0, 0, 520, 520));
                    view.UpdateLayout();
                    Assert.True(view.IsMeasureValid);
                    Assert.True(view.IsArrangeValid);
                    Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window).Handle);
                    window.Content = null;
                }
            }
            finally { window.Close(); }
        });
    }
}
