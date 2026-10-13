using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using TactileUI.Wpf;
using Xunit;

namespace Tuantuan.Tests;

/// <summary>组件几何、状态与生命周期的隔离 STA 回归，不声称覆盖物理鼠标或桌面合成。</summary>
[Collection("Hidden WPF draft lifecycle")]
public sealed class TactileLibraryTests(HiddenWpfHost host)
{
    [Fact]
    public void RotaryKnob_SnapValue_UsesMinimumOriginAndClampsBoundaries()
    {
        host.Run(() =>
        {
            var knob = new RotaryKnob { Minimum = 3, Maximum = 22, Step = 5 };
            Assert.Equal(3, knob.SnapValue(-5));
            Assert.Equal(8, knob.SnapValue(6));
            Assert.Equal(22, knob.SnapValue(500));
            Assert.Throws<ArgumentException>(() => knob.Step = 0);
        });
    }

    [Fact]
    public void FusionBridge_IncreasingGap_NarrowsNeckThenDisconnects()
    {
        host.Run(() =>
        {
            Geometry connected = Assert.IsAssignableFrom<Geometry>(FusionPanel.CreateBridge(0, 84));
            Geometry thin = Assert.IsAssignableFrom<Geometry>(FusionPanel.CreateBridge(0, 109));
            Assert.True(connected.FillContains(new Point(84, 35)));
            Assert.True(thin.FillContains(new Point(96.5, 25)));
            Assert.False(thin.FillContains(new Point(96.5, 35)));
            Assert.Null(FusionPanel.CreateBridge(0, 110));
            Assert.Null(FusionPanel.CreateBridge(0, 0));
        });
    }

    [Fact]
    public void Motion_DisabledDuringFusion_SettlesImmediatelyAtLatestState()
    {
        host.Run(() =>
        {
            var root = new Grid();
            var filter = new FusionFilter { IsExpanded = true };
            root.Children.Add(filter);
            filter.BeginAnimation(FusionFilter.ExpansionProgressProperty, new DoubleAnimation(0, 1, TimeSpan.FromMinutes(1)));
            Assert.True(filter.HasAnimatedProperties);
            Motion.SetIsEnabled(root, false);
            Assert.Equal(1, filter.ExpansionProgress);
            Assert.False(filter.HasAnimatedProperties);
            filter.IsExpanded = false;
            Assert.Equal(0, filter.ExpansionProgress);
        });
    }

    [Fact]
    public void PullCard_ThresholdCancelAndUnload_PreserveRealStateAndMutableTransforms()
    {
        host.Run(() =>
        {
            var input = new TextBox { Text = "保留真实草稿" };
            var card = new PullCard { Header = "抽拉", Content = "摘要", DetailContent = input, DragThreshold = 64 };
            ApplyTheme(card);
            var handle = (Thumb)card.Template.FindName("PART_Handle", card);
            var front = (FrameworkElement)card.Template.FindName("PART_Front", card);
            Assert.False(((TranslateTransform)front.RenderTransform).IsFrozen);
            handle.RaiseEvent(new DragStartedEventArgs(0, 0) { RoutedEvent = Thumb.DragStartedEvent });
            handle.RaiseEvent(new DragDeltaEventArgs(0, 30) { RoutedEvent = Thumb.DragDeltaEvent });
            handle.RaiseEvent(new DragCompletedEventArgs(0, 30, false) { RoutedEvent = Thumb.DragCompletedEvent });
            Assert.False(card.IsExpanded);
            handle.RaiseEvent(new DragStartedEventArgs(0, 0) { RoutedEvent = Thumb.DragStartedEvent });
            handle.RaiseEvent(new DragDeltaEventArgs(0, 90) { RoutedEvent = Thumb.DragDeltaEvent });
            handle.RaiseEvent(new DragCompletedEventArgs(0, 90, true) { RoutedEvent = Thumb.DragCompletedEvent });
            Assert.False(card.IsExpanded);
            handle.RaiseEvent(new DragStartedEventArgs(0, 0) { RoutedEvent = Thumb.DragStartedEvent });
            handle.RaiseEvent(new DragDeltaEventArgs(0, 90) { RoutedEvent = Thumb.DragDeltaEvent });
            handle.RaiseEvent(new DragCompletedEventArgs(0, 90, false) { RoutedEvent = Thumb.DragCompletedEvent });
            Assert.True(card.IsExpanded);
            Assert.Same(input, card.DetailContent);
            card.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
            Assert.Equal(0, ((TranslateTransform)front.RenderTransform).Y);
        });
    }

    [Fact]
    public void StandardSwitch_LoadToggleUnload_UsesLatestCheckedStateWithoutFrozenResourceFailure()
    {
        host.Run(() =>
        {
            ResourceDictionary theme = LoadTheme();
            var toggle = new CheckBox { IsChecked = true, Style = (Style)theme["Tactile.Switch"] };
            toggle.Resources.MergedDictionaries.Add(theme);
            toggle.ApplyTemplate();
            toggle.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
            var knob = (FrameworkElement)toggle.Template.FindName("PART_SwitchKnob", toggle);
            var transform = (TranslateTransform)knob.RenderTransform;
            Assert.False(transform.IsFrozen);
            Assert.Equal(18, transform.X);
            toggle.IsChecked = false;
            Assert.Equal(0, transform.X);
            toggle.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
            toggle.IsChecked = true;
            toggle.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
            Assert.Equal(18, ((TranslateTransform)knob.RenderTransform).X);
            toggle.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
        });
    }

    [Fact]
    public void SurfaceCard_RecursiveBackgroundAndSystemRequest_ReportExplicitFallbackWithoutBlurringInput()
    {
        host.Run(() =>
        {
            var input = new TextBox { Text = "清晰输入" };
            var surface = new SurfaceCard { Content = input, BackdropMode = BackdropMode.ApplicationBlur };
            ApplyTheme(surface);
            surface.BackgroundVisual = surface;
            Assert.Equal(BackdropMode.StyleGlass, surface.ActualBackdropMode);
            Assert.Contains("独立", surface.BackdropStatus);
            Assert.Null(input.Effect);
            surface.BackdropMode = BackdropMode.SystemBackdrop;
            Assert.Equal(BackdropMode.StyleGlass, surface.ActualBackdropMode);
            Assert.Contains("降级", surface.BackdropStatus);
            Assert.Null(surface.Effect);
            Assert.Null(input.Effect);
        });
    }

    [Fact]
    public void MechanicalNumber_NewValuesAndMotionOff_StopOwnedDigitAnimations()
    {
        host.Run(() =>
        {
            var number = new MechanicalNumber { Value = 999 };
            ApplyTheme(number);
            number.Value = 1000;
            var digits = (StackPanel)number.Template.FindName("PART_Digits", number);
            Assert.Equal(5, digits.Children.Count);
            var first = (StackPanel)((Grid)digits.Children[0]).Children[0];
            var transform = (TranslateTransform)first.RenderTransform;
            transform.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0, -20, TimeSpan.FromMinutes(1)));
            Motion.SetIsEnabled(number, false);
            Assert.False(transform.HasAnimatedProperties);
            number.Value = -1;
            Assert.Equal(-1, number.Value);
        });
    }

    [Fact]
    public void Theme_OnlyNativeExplicitKeys_DoesNotReplaceHostButtons()
    {
        host.Run(() =>
        {
            ResourceDictionary theme = LoadTheme();
            Assert.False(theme.Contains(typeof(Button)));
            Assert.False(theme.Contains(typeof(CheckBox)));
            Assert.True(theme.Contains("Tactile.Button"));
            Assert.True(theme.Contains("Tactile.Switch"));
            Assert.True(theme.Contains(typeof(SurfaceCard)));
        });
    }

    [Fact]
    public void Theme_SharedShadow_IsFrozenAndPerElementOverrideIsIndependent()
    {
        host.Run(() =>
        {
            ResourceDictionary theme = LoadTheme();
            var sharedShadow = Assert.IsType<DropShadowEffect>(theme["Tactile.Shadow"]);
            Assert.True(sharedShadow.IsFrozen);
            var first = new Button { Style = (Style)theme["Tactile.Button"] };
            var second = new Button { Style = (Style)theme["Tactile.Button"] };
            first.Resources.MergedDictionaries.Add(theme);
            second.Resources.MergedDictionaries.Add(theme);
            first.ApplyTemplate();
            second.ApplyTemplate();
            var firstLayer = (Border)first.Template.FindName("Shadow", first);
            var secondLayer = (Border)second.Template.FindName("Shadow", second);
            var secondShadow = Assert.IsType<DropShadowEffect>(secondLayer.Effect);
            Assert.True(secondShadow.IsFrozen);
            double originalRadius = secondShadow.BlurRadius;
            var individualShadow = sharedShadow.CloneCurrentValue();
            individualShadow.BlurRadius = originalRadius + 5;
            firstLayer.Effect = individualShadow;
            Assert.Equal(originalRadius + 5, ((DropShadowEffect)firstLayer.Effect).BlurRadius);
            Assert.Equal(originalRadius, secondShadow.BlurRadius);
            Assert.Equal(originalRadius, sharedShadow.BlurRadius);
        });
    }

    private static ResourceDictionary LoadTheme() => new() { Source = new Uri("/TactileUI.Wpf;component/Themes/SoftGlass.xaml", UriKind.Relative) };

    private static void ApplyTheme(Control control)
    {
        ResourceDictionary theme = LoadTheme();
        control.Resources.MergedDictionaries.Add(theme);
        control.Style = (Style)theme[control.GetType()];
        control.ApplyTemplate();
        control.Measure(new Size(500, 300));
        control.Arrange(new Rect(0, 0, 500, 300));
        control.UpdateLayout();
    }
}
