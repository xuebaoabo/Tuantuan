using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Tuantuan.Desktop;
using Tuantuan.Pet;
using Xunit;

namespace Tuantuan.Tests;

/// <summary>点击判定和轮盘变换的逻辑、离屏检查；不创建可见窗口或发送桌面输入。</summary>
[Collection("Hidden WPF draft lifecycle")]
public sealed class PetInteractionTests(HiddenWpfHost host)
{
    [Fact]
    public void ClickGesture_SingleRelease_WaitsForDeadlineAndPlaysOnlyOnce()
    {
        var gesture = new PetClickGesture();
        gesture.BeginPress(1);
        Assert.Equal(PetClickAction.None, gesture.CompleteSingleClick());
        Assert.Equal(PetClickAction.WaitForSingleClick, gesture.CompletePress(false));
        Assert.Equal(PetClickAction.PlayExpression, gesture.CompleteSingleClick());
        Assert.Equal(PetClickAction.None, gesture.CompleteSingleClick());
        Assert.Equal(PetClickAction.None, gesture.CompletePress(false));
    }

    [Fact]
    public void ClickGesture_DoubleClick_TogglesOnlyAfterReleaseAndSuppressesExpression()
    {
        var gesture = new PetClickGesture();
        gesture.BeginPress(1);
        Assert.Equal(PetClickAction.WaitForSingleClick, gesture.CompletePress(false));
        gesture.BeginPress(2);
        Assert.Equal(PetClickAction.None, gesture.CompleteSingleClick());
        Assert.Equal(PetClickAction.ToggleMenu, gesture.CompletePress(false));
        Assert.Equal(PetClickAction.None, gesture.CompleteSingleClick());
        Assert.Equal(PetClickAction.None, gesture.CompletePress(false));
    }

    [Fact]
    public void ClickGesture_TwoConsecutiveDoubleClicks_TogglesTwiceWithoutExpression()
    {
        var gesture = new PetClickGesture();
        for (int click = 1; click <= 4; click++)
        {
            gesture.BeginPress(click);
            Assert.Equal(click % 2 == 0 ? PetClickAction.ToggleMenu : PetClickAction.WaitForSingleClick, gesture.CompletePress(false));
        }
        Assert.Equal(PetClickAction.None, gesture.CompleteSingleClick());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ClickGesture_DraggingEitherPress_DiscardsClickAndDoubleClick(bool afterFirstClick)
    {
        var gesture = new PetClickGesture();
        if (afterFirstClick)
        {
            gesture.BeginPress(1);
            Assert.Equal(PetClickAction.WaitForSingleClick, gesture.CompletePress(false));
        }
        gesture.BeginPress(afterFirstClick ? 2 : 1);
        Assert.Equal(PetClickAction.None, gesture.CompletePress(true));
        Assert.Equal(PetClickAction.None, gesture.CompleteSingleClick());
    }

    [Fact]
    public void ClickGesture_SecondPressOutsideSystemDoubleClickArea_DoesNotToggle()
    {
        var gesture = new PetClickGesture();
        gesture.BeginPress(1);
        gesture.CompletePress(false);
        gesture.BeginPress(1);
        Assert.Equal(PetClickAction.WaitForSingleClick, gesture.CompletePress(false));
        Assert.Equal(PetClickAction.PlayExpression, gesture.CompleteSingleClick());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ClickGesture_CaptureLostHiddenOrSuspended_CancelsLateReleaseAndTimer(bool wasReleased)
    {
        var gesture = new PetClickGesture();
        gesture.BeginPress(1);
        if (wasReleased) gesture.CompletePress(false);
        gesture.Cancel();
        gesture.Cancel();
        Assert.Equal(PetClickAction.None, gesture.CompletePress(false));
        Assert.Equal(PetClickAction.None, gesture.CompleteSingleClick());
        gesture.BeginPress(2);
        Assert.Equal(PetClickAction.WaitForSingleClick, gesture.CompletePress(false));
    }

    [Fact]
    public void SelectClickExpression_MultipleLoadedExpressions_AvoidsRepeatsAndActionStates()
    {
        string[] states = ["idle", "happy", "confused", "surprised", "reminder", "error", "hold-note", "hold-list", "jump", "run"];
        var random = new Random(741);
        string? previous = null;
        for (int click = 0; click < 50; click++)
        {
            string? next = PetWindow.SelectClickExpression(states, previous, random);
            Assert.Contains(next, new[] { "happy", "confused", "surprised" });
            Assert.NotEqual(previous, next);
            previous = next;
        }
    }

    [Fact]
    public void SelectClickExpression_MissingOrSingleExpression_DoesNotInventAnAction()
    {
        var random = new Random(1);
        Assert.Null(PetWindow.SelectClickExpression(["idle", "reminder", "error"], null, random));
        Assert.Equal("happy", PetWindow.SelectClickExpression(["idle", "happy"], "happy", random));
    }

    [Theory]
    [InlineData("shy")]
    [InlineData("talking")]
    [InlineData("sit")]
    [InlineData("lying")]
    [InlineData("stretch")]
    [InlineData("wave")]
    [InlineData("turn")]
    [InlineData("walk")]
    [InlineData("jump")]
    public void SelectClickExpression_SilverDragon_LoadedNewActionIsSelectableWithoutChangingOtherPets(string action)
    {
        string[] states = ["idle", "reminder", "error", "hold-note", "hold-list", action];
        var random = new Random(8);
        Assert.Equal(action, PetWindow.SelectClickExpression(states, action, random, PetAppearanceCatalog.SilverDragonId));
        Assert.Null(PetWindow.SelectClickExpression(states, null, random));
        Assert.Null(PetWindow.SelectClickExpression(states, null, random, PetAppearanceCatalog.DefaultId));
        Assert.Null(PetWindow.SelectClickExpression(states, null, random, PetAppearanceCatalog.BlueFatFishId));
        Assert.Null(PetWindow.SelectClickExpression(states, null, random, "imported-appearance"));
    }

    [Fact]
    public void SelectClickExpression_SilverDragon_MixesExpressionsAndActionsWithoutRepeatingOrInventingStates()
    {
        string[] states = ["idle", "happy", "sit", "wave", "walk", "reminder", "error", "hold-note", "hold-list"];
        string[] allowedStateArray = ["happy", "sit", "wave", "walk"];
        var random = new Random(42);
        string? previousState = null;
        for (int click = 0; click < 50; click++)
        {
            string? nextState = PetWindow.SelectClickExpression(states, previousState, random, PetAppearanceCatalog.SilverDragonId);
            Assert.Contains(nextState, allowedStateArray);
            Assert.NotEqual(previousState, nextState);
            previousState = nextState;
        }
        Assert.Null(PetWindow.SelectClickExpression(["idle", "reminder", "error", "hold-note"], null, random, PetAppearanceCatalog.SilverDragonId));
        Assert.Equal("walk", PetWindow.SelectClickExpression(["walk", "wave"], "wave", random, PetAppearanceCatalog.SilverDragonId));
    }

    [Fact]
    public void PetWindow_HoverHint_UsesHandCursorAndDocumentsBothClicks()
    {
        host.Run(() =>
        {
            var pet = new PetWindow(new AppSettings { HasAnimation = false }, () => { }, (_, _) => { }, new ContextMenu());
            try
            {
                Assert.Same(Cursors.Hand, pet.Cursor);
                string hint = Assert.IsType<string>(pet.ToolTip);
                Assert.Contains("单击随机表情", hint);
                Assert.Contains("双击打开或收起工具", hint);
                Assert.False(pet.IsVisible);
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(pet).Handle);
            }
            finally { pet.Close(); }
        });
    }

    [Theory]
    [InlineData(80)]
    [InlineData(140)]
    [InlineData(200)]
    public void RadialOpeningTransform_AtEveryPetSize_KeepsOriginalPetCenterFixed(double petSize)
    {
        host.Run(() =>
        {
            var pet = new Window { Width = petSize, Height = petSize };
            var radial = new RadialMenuWindow(pet, _ => { });
            try
            {
                Canvas canvas = Assert.IsType<Canvas>(radial.Content);
                TransformGroup transform = Assert.IsType<TransformGroup>(canvas.RenderTransform);
                ScaleTransform scale = Assert.IsType<ScaleTransform>(transform.Children[0]);
                RotateTransform rotation = Assert.IsType<RotateTransform>(transform.Children[1]);
                Assert.Equal(radial.PetAnchor, new Point(scale.CenterX, scale.CenterY));
                Assert.Equal(radial.PetAnchor, new Point(rotation.CenterX, rotation.CenterY));
                foreach ((double size, double angle) in new[] { (0.08, -65.0), (0.4, -40.0), (0.8, -14.0), (1.0, 0.0) })
                {
                    scale.ScaleX = scale.ScaleY = size;
                    rotation.Angle = angle;
                    Point transformedAnchor = transform.Transform(radial.PetAnchor);
                    Assert.Equal(radial.PetAnchor.X, transformedAnchor.X, 8);
                    Assert.Equal(radial.PetAnchor.Y, transformedAnchor.Y, 8);
                }
                Assert.Equal(6, canvas.Children.Count);
                Assert.All(canvas.Children.Cast<UIElement>(), entry => Assert.IsType<Button>(entry));
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(radial).Handle);
            }
            finally { radial.CloseMenu(); pet.Close(); }
        });
    }

    [Fact]
    public void RadialMenu_AiUsageEntry_ClosesMenuBeforeOpeningCardExactlyOnce()
    {
        host.Run(() =>
        {
            var pet = new Window { Width = 140, Height = 140 };
            var openedFeatureList = new List<string>();
            int closedCount = 0;
            var radial = new RadialMenuWindow(pet, feature =>
            {
                Assert.Equal(1, closedCount);
                openedFeatureList.Add(feature);
            }, false);
            radial.Closed += (_, _) => closedCount++;
            try
            {
                Canvas canvas = Assert.IsType<Canvas>(radial.Content);
                Button entry = Assert.Single(canvas.Children.OfType<Button>(),
                    button => System.Windows.Automation.AutomationProperties.GetName(button) == "AI 消耗");
                entry.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                entry.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal("ai-usage", Assert.Single(openedFeatureList));
                Assert.Equal(1, closedCount);
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(radial).Handle);
            }
            finally { radial.CloseMenu(); pet.Close(); }
        });
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void StartOpeningAnimation_RespectsAnimationSettingAndStopsOnClose(bool hasAnimation)
    {
        host.Run(() =>
        {
            var pet = new Window { Width = 140, Height = 140 };
            var radial = new RadialMenuWindow(pet, _ => { }, hasAnimation);
            try
            {
                Canvas canvas = Assert.IsType<Canvas>(radial.Content);
                TransformGroup transform = Assert.IsType<TransformGroup>(canvas.RenderTransform);
                ScaleTransform scale = Assert.IsType<ScaleTransform>(transform.Children[0]);
                RotateTransform rotation = Assert.IsType<RotateTransform>(transform.Children[1]);
                radial.StartOpeningAnimation();
                Assert.Equal(hasAnimation, scale.HasAnimatedProperties);
                Assert.Equal(hasAnimation, rotation.HasAnimatedProperties);
                Assert.Equal(!hasAnimation, canvas.IsHitTestVisible);
                Assert.Equal(1.0, (double)scale.GetAnimationBaseValue(ScaleTransform.ScaleXProperty));
                Assert.Equal(0.0, (double)rotation.GetAnimationBaseValue(RotateTransform.AngleProperty));
                foreach (Button entry in canvas.Children.OfType<Button>())
                {
                    TransformGroup entryTransform = Assert.IsType<TransformGroup>(entry.RenderTransform);
                    Assert.Equal(hasAnimation, Assert.IsType<ScaleTransform>(entryTransform.Children[0]).HasAnimatedProperties);
                    Assert.Equal(hasAnimation, Assert.IsType<RotateTransform>(entryTransform.Children[1]).HasAnimatedProperties);
                    Assert.Equal(hasAnimation, entry.HasAnimatedProperties);
                }
                Assert.False(radial.IsVisible);
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(radial).Handle);

                radial.CloseMenu();
                radial.CloseMenu();
                radial.StartOpeningAnimation();
                Assert.True(radial.IsClosingOrClosed);
                Assert.False(scale.HasAnimatedProperties);
                Assert.False(rotation.HasAnimatedProperties);
                foreach (Button entry in canvas.Children.OfType<Button>())
                {
                    TransformGroup entryTransform = Assert.IsType<TransformGroup>(entry.RenderTransform);
                    Assert.False(Assert.IsType<ScaleTransform>(entryTransform.Children[0]).HasAnimatedProperties);
                    Assert.False(Assert.IsType<RotateTransform>(entryTransform.Children[1]).HasAnimatedProperties);
                    Assert.False(entry.HasAnimatedProperties);
                }
            }
            finally { radial.CloseMenu(); pet.Close(); }
        });
    }
}
