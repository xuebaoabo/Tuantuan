using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using TactileUI.Wpf;
using Tuantuan.Data;
using Tuantuan.Features;
using Xunit;

namespace Tuantuan.Tests;

/// <summary>使用无 HWND 的视觉源验证备忘导航过渡，不显示窗口或改变用户动画设置。</summary>
[Collection("Hidden WPF draft lifecycle")]
public sealed class NotesNavigationTransitionTests(HiddenWpfHost host)
{
    [Fact]
    public void SelectGroup_FromList_StopsRemainingTransitionWithoutStartingAnother()
    {
        RunWithStore(store =>
        {
            ContentGroup first = store.CreateGroup(ContentGroupKind.Notes, "第一组");
            ContentGroup second = store.CreateGroup(ContentGroupKind.Notes, "第二组");
            store.SaveNote(new Note { Title = "第一组备忘", GroupId = first.Id });
            store.SaveNote(new Note { Title = "第二组备忘", GroupId = second.Id });
            var window = new NotesWindow(store);
            WithOffscreenContent(window, () =>
            {
                Grid list = Field<Grid>(window, "_listView");
                ScaleTransform scale = Field<ScaleTransform>(window, "_listScale");
                ContentGroupBar groups = Field<ContentGroupBar>(window, "_groupBar");
                Assert.True(list.IsVisible);
                list.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(.55, 1, TimeSpan.FromSeconds(10)));
                scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1.025, 1, TimeSpan.FromSeconds(10)));
                scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1.025, 1, TimeSpan.FromSeconds(10)));

                groups.SelectGroup(first.Id);
                AssertSettled(list, scale);
                groups.SelectGroup(second.Id);
                AssertSettled(list, scale);
                Assert.Equal("编辑备忘：第二组备忘", Assert.Single(VisibleNoteNames(window)));
                Assert.Equal(2, store.LoadNotes().Count);
            });
        });
    }

    [Fact]
    public void SelectGroup_FromEditor_PreservesReturnTransitionAndSavesDraft()
    {
        RunWithStore(store =>
        {
            ContentGroup first = store.CreateGroup(ContentGroupKind.Notes, "编辑组");
            ContentGroup second = store.CreateGroup(ContentGroupKind.Notes, "目标组");
            var note = new Note { Title = "编辑中的备忘", Body = "原文", GroupId = first.Id };
            store.SaveNote(note);
            store.SaveNote(new Note { Title = "目标备忘", GroupId = second.Id });
            var window = new NotesWindow(store);
            WithOffscreenContent(window, () =>
            {
                window.OpenLinkedNote(note.Id);
                Field<TextBox>(window, "_bodyBox").Text = "切换前保存正文";
                Field<ContentGroupBar>(window, "_groupBar").SelectGroup(second.Id);

                Grid list = Field<Grid>(window, "_listView");
                Assert.True(list.IsVisible);
                Assert.Equal(Motion.ShouldAnimate(list), list.HasAnimatedProperties);
                Assert.Equal(Motion.ShouldAnimate(list), Field<ScaleTransform>(window, "_listScale").HasAnimatedProperties);
                Assert.False(Field<Grid>(window, "_editorView").HasAnimatedProperties);
                Assert.False(Field<ScaleTransform>(window, "_editorScale").HasAnimatedProperties);
                Assert.Equal("切换前保存正文", store.LoadNotes().Single(saved => saved.Id == note.Id).Body);
                Assert.Equal("编辑备忘：目标备忘", Assert.Single(VisibleNoteNames(window)));
            });
        });
    }

    private static void AssertSettled(Grid list, ScaleTransform scale)
    {
        Assert.False(list.HasAnimatedProperties);
        Assert.False(scale.HasAnimatedProperties);
        Assert.Equal(1, list.Opacity);
        Assert.Equal(1, scale.ScaleX);
        Assert.Equal(1, scale.ScaleY);
    }

    private static IEnumerable<string> VisibleNoteNames(NotesWindow window) =>
        Field<StackPanel>(window, "_noteList").Children.OfType<Grid>()
            .SelectMany(row => row.Children.OfType<Button>()).Select(AutomationProperties.GetName)
            .Where(name => name.StartsWith("编辑备忘：", StringComparison.Ordinal));

    private static T Field<T>(object instance, string name) =>
        (T)instance.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(instance)!;

    private static void WithOffscreenContent(NotesWindow window, Action verify)
    {
        var content = Assert.IsAssignableFrom<FrameworkElement>(window.Content);
        window.Content = null;
        var frame = new Border { Child = content, Resources = window.Resources, Width = window.Width, Height = window.Height };
        Motion.SetIsEnabled(frame, true);
        using var source = new OffscreenPresentationSource(frame);
        try
        {
            frame.Measure(new Size(frame.Width, frame.Height));
            frame.Arrange(new Rect(0, 0, frame.Width, frame.Height));
            frame.UpdateLayout();
            verify();
            Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window).Handle);
        }
        finally
        {
            frame.Child = null;
            window.Content = content;
            window.Close();
        }
    }

    private void RunWithStore(Action<DataStore> verify)
    {
        string directory = Directory.CreateTempSubdirectory("Tuantuan.NotesNavigation.Tests-").FullName;
        try
        {
            var store = new DataStore(directory);
            store.Initialize();
            host.Run(() => verify(store));
        }
        finally
        {
            string absoluteDirectory = Path.GetFullPath(directory);
            string tempRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath())) + Path.DirectorySeparatorChar;
            Assert.StartsWith(tempRoot, absoluteDirectory, StringComparison.OrdinalIgnoreCase);
            Assert.StartsWith("Tuantuan.NotesNavigation.Tests-", Path.GetFileName(absoluteDirectory), StringComparison.Ordinal);
            Directory.Delete(absoluteDirectory, true);
        }
    }

    private sealed class OffscreenPresentationSource : PresentationSource, IDisposable
    {
        private Visual _root = null!;
        private bool _isDisposed;

        internal OffscreenPresentationSource(Visual root)
        {
            AddSource();
            RootVisual = root;
        }

        public override Visual RootVisual
        {
            get => _root;
            set
            {
                Visual previous = _root;
                _root = value;
                RootChanged(previous, value);
            }
        }

        public override bool IsDisposed => _isDisposed;
        protected override CompositionTarget GetCompositionTargetCore() => null!;

        public void Dispose()
        {
            if (_isDisposed) return;
            RootVisual = null!;
            RemoveSource();
            _isDisposed = true;
        }
    }
}
