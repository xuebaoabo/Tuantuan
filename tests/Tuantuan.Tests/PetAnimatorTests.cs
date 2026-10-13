using System.Windows.Controls;
using Tuantuan.Pet;
using Xunit;

namespace Tuantuan.Tests;

/// <summary>验证动作仲裁和变长帧时间边界，不依赖 UI tick 或系统墙上时间。</summary>
[Collection("Hidden WPF draft lifecycle")]
public sealed class PetAnimatorTests(HiddenWpfHost host)
{
    [Theory]
    [InlineData(PetAnimator.DragPriority, PetAnimator.ReminderPriority, false)]
    [InlineData(PetAnimator.ReminderPriority, PetAnimator.CompletionPriority, false)]
    [InlineData(PetAnimator.CompletionPriority, PetAnimator.PreviewPriority, false)]
    [InlineData(PetAnimator.PreviewPriority, PetAnimator.IdlePriority, false)]
    [InlineData(PetAnimator.PreviewPriority, PetAnimator.ReminderPriority, true)]
    [InlineData(PetAnimator.ReminderPriority, PetAnimator.ReminderPriority, true)]
    public void CanInterrupt_ActiveAction_RespectsInteractionPriority(int current, int requested, bool expected)
    {
        Assert.Equal(expected, PetAnimator.CanInterrupt(current, requested, false));
    }

    [Fact]
    public void CanInterrupt_ExpiredDrag_AllowsIdleOrPreview()
    {
        Assert.True(PetAnimator.CanInterrupt(PetAnimator.DragPriority, PetAnimator.IdlePriority, true));
        Assert.True(PetAnimator.CanInterrupt(PetAnimator.DragPriority, PetAnimator.PreviewPriority, true));
    }

    [Fact]
    public void SelectFrame_VariableDurations_ChangesAtExactFrameBoundary()
    {
        var animation = new PetAnimator.PetAnimation { Frames = [new("idle.png", 4100), new("blink.png", 140), new("idle.png", 2900)] };
        PetAnimator.FrameSelection beforeBlink = PetAnimator.SelectFrame(animation, TimeSpan.FromMilliseconds(4099));
        PetAnimator.FrameSelection atBlink = PetAnimator.SelectFrame(animation, TimeSpan.FromMilliseconds(4100));
        PetAnimator.FrameSelection afterBlink = PetAnimator.SelectFrame(animation, TimeSpan.FromMilliseconds(4240));
        Assert.Equal(0, beforeBlink.Index);
        Assert.Equal(TimeSpan.FromMilliseconds(1), beforeBlink.UntilNextFrame);
        Assert.Equal(1, atBlink.Index);
        Assert.Equal(TimeSpan.FromMilliseconds(140), atBlink.UntilNextFrame);
        Assert.Equal(2, afterBlink.Index);
        Assert.Equal(TimeSpan.FromMilliseconds(2900), afterBlink.UntilNextFrame);
    }

    [Fact]
    public void SelectFrame_MissedMultipleLoops_SelectsCurrentFrameWithoutCatchUp()
    {
        var animation = new PetAnimator.PetAnimation { Frames = [new("a.png", 120), new("b.png", 180), new("c.png", 100)] };
        PetAnimator.FrameSelection frame = PetAnimator.SelectFrame(animation, TimeSpan.FromMilliseconds(3 * 400 + 250));
        Assert.Equal(1, frame.Index);
        Assert.Equal(TimeSpan.FromMilliseconds(50), frame.UntilNextFrame);
        Assert.Equal(0, PetAnimator.SelectFrame(animation, TimeSpan.FromMilliseconds(400)).Index);
    }

    [Fact]
    public void SelectFrame_NonLoopFinished_HoldsLastFrameWithoutPeriodicWakeup()
    {
        var animation = new PetAnimator.PetAnimation { Frames = [new("jump.png", 120), new("idle.png", 180)], Loop = false };
        PetAnimator.FrameSelection frame = PetAnimator.SelectFrame(animation, TimeSpan.FromMinutes(10));
        Assert.Equal(1, frame.Index);
        Assert.Null(frame.UntilNextFrame);
    }

    [Fact]
    public void SelectNextDelay_LongFrame_StillReturnsIdleAtStateDeadline()
    {
        Assert.Equal(TimeSpan.FromSeconds(2), PetAnimator.SelectNextDelay(TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(2), true));
        Assert.Equal(TimeSpan.FromMilliseconds(140), PetAnimator.SelectNextDelay(TimeSpan.FromMilliseconds(140), TimeSpan.FromSeconds(2), true));
    }

    [Fact]
    public void SelectNextDelay_AnimationDisabled_KeepsOnlyStateExpiryWakeup()
    {
        Assert.Equal(TimeSpan.FromSeconds(2), PetAnimator.SelectNextDelay(TimeSpan.FromMilliseconds(140), TimeSpan.FromSeconds(2), false));
        Assert.Null(PetAnimator.SelectNextDelay(TimeSpan.FromSeconds(4), null, false));
    }

    [Fact]
    public void PlayState_CorruptFrame_FallsBackToIdleAndDoesNotDecodeItAgain()
    {
        RunWithIsolatedAssets(assetDirectory =>
        {
            File.WriteAllText(Path.Combine(assetDirectory, "broken.png"), "This is not a PNG.");
            var image = new Image();
            var symbol = new Image();
            using var animator = new PetAnimator(image, assetDirectory, symbol);
            object? idle = image.Source;
            Assert.NotNull(idle);

            animator.PlayState("broken");
            Assert.Same(idle, image.Source);
            Assert.Null(symbol.Source);
            // 已知坏帧本进程只尝试一次；即使文件后来变好也不在 tick 中重试。
            File.Copy(Path.Combine(assetDirectory, "idle.png"), Path.Combine(assetDirectory, "broken.png"), true);
            animator.PlayState("broken");
            Assert.Same(idle, image.Source);
            animator.PlayState("missing");
            Assert.Same(idle, image.Source);
        });
    }

    [Fact]
    public void PlayState_IdleAndRequestedFrameMissing_StopsWithoutRecursiveFailure()
    {
        RunWithIsolatedAssets(assetDirectory =>
        {
            File.Delete(Path.Combine(assetDirectory, "idle.png"));
            var image = new Image();
            using var animator = new PetAnimator(image, assetDirectory);
            animator.PlayState("missing");
            animator.SetActivity(false, false);
            animator.SetActivity(true, true);
            Assert.Null(image.Source);
        });
    }

    [Fact]
    public void LoadAnimations_InvalidManifest_FallsBackToExistingIdle()
    {
        RunWithIsolatedAssets(assetDirectory =>
        {
            File.WriteAllText(Path.Combine(assetDirectory, "manifest.json"), "{\"states\": {\"idle\": {\"frames\": []}}}");
            var image = new Image();
            using var animator = new PetAnimator(image, assetDirectory);
            Assert.NotNull(image.Source);
            Assert.Equal("idle", Assert.Single(animator.States));
        });
    }

    [Fact]
    public void PreviewSymbol_AllTenPackagedResources_LoadAsIndependentFrozenDrawings()
    {
        RunWithIsolatedAssets(assetDirectory =>
        {
            var image = new Image();
            var symbol = new Image();
            using var animator = new PetAnimator(image, assetDirectory, symbol);
            object? idle = image.Source;
            Assert.Equal(new[] { "ellipsis", "question", "exclamation", "heart", "sweat", "star", "clock", "note", "bubble", "translation" }, animator.EmotionSymbols);
            foreach (string name in animator.EmotionSymbols)
            {
                animator.PreviewSymbol(name);
                var drawing = Assert.IsType<System.Windows.Media.DrawingImage>(symbol.Source);
                Assert.True(drawing.IsFrozen);
                Assert.Equal(32, drawing.Width);
                Assert.Equal(32, drawing.Height);
                Assert.Same(idle, image.Source);
            }
        });
    }

    [Fact]
    public void PlayState_ReminderActive_RejectsLowerPrioritySymbolsAndAcceptsDragSymbol()
    {
        RunWithIsolatedAssets(assetDirectory =>
        {
            var symbol = new Image();
            using var animator = new PetAnimator(new Image(), assetDirectory, symbol);
            animator.PlayState("reminder", PetAnimator.ReminderPriority, 60);
            object? clock = symbol.Source;
            Assert.NotNull(clock);
            animator.PlayState("happy", PetAnimator.CompletionPriority);
            Assert.Same(clock, symbol.Source);
            animator.PreviewSymbol("heart");
            Assert.Same(clock, symbol.Source);
            animator.PlayState("surprised", PetAnimator.DragPriority);
            Assert.NotNull(symbol.Source);
            Assert.NotSame(clock, symbol.Source);
        });
    }

    [Fact]
    public void PlayState_PackagedOfflineStates_UseConfiguredIndependentSymbol()
    {
        host.Run(() =>
        {
            foreach ((string state, string name) in new[] { ("happy", "star"), ("error", "question"), ("surprised", "exclamation"), ("reminder", "clock"), ("hold-note", "note") })
            {
                var symbol = new Image();
                using var animator = new PetAnimator(new Image(), symbolImage: symbol);
                animator.PreviewSymbol(name);
                object? expected = symbol.Source;
                Assert.NotNull(expected);
                animator.PlayState(state, PetAnimator.ReminderPriority);
                Assert.Same(expected, symbol.Source);
            }
        });
    }

    [Fact]
    public void PlayState_UnknownSymbol_PreservesValidCharacterWithoutDecoration()
    {
        RunWithIsolatedAssets(assetDirectory =>
        {
            var image = new Image();
            var symbol = new Image();
            using var animator = new PetAnimator(image, assetDirectory, symbol);
            object? idle = image.Source;
            animator.PlayState("unknown-symbol");
            Assert.Same(idle, image.Source);
            Assert.Null(symbol.Source);
        });
    }

    [Fact]
    public void SetActivity_SymbolPreviewHiddenUntilExpired_ClearsSymbolWithAnimationDisabled()
    {
        RunWithIsolatedAssets(assetDirectory =>
        {
            var symbol = new Image();
            using var animator = new PetAnimator(new Image(), assetDirectory, symbol);
            animator.PreviewSymbol("heart", 0.08);
            object? heart = symbol.Source;
            Assert.NotNull(heart);
            animator.SetActivity(true, false);
            Assert.Same(heart, symbol.Source);
            animator.SetActivity(false, false);
            Assert.Null(symbol.Source);
            // 暂停期间没有 UI tick；恢复时必须按真实经过时间清理过期符号。
            Thread.Sleep(120);
            animator.SetActivity(true, false);
            Assert.Null(symbol.Source);
            animator.PreviewSymbol("star");
            Assert.NotNull(symbol.Source);
            animator.Dispose();
            Assert.Null(symbol.Source);
        });
    }

    private void RunWithIsolatedAssets(Action<string> action)
    {
        string assetDirectory = Directory.CreateTempSubdirectory("Tuantuan.Pet.Tests-").FullName;
        try
        {
            File.Copy(Path.Combine(AppContext.BaseDirectory, "Resources", "Pet", "idle.png"), Path.Combine(assetDirectory, "idle.png"));
            File.WriteAllText(Path.Combine(assetDirectory, "manifest.json"), """
                { "states": {
                  "idle": { "frames": [{ "file": "idle.png", "durationMs": 4100 }], "loop": false },
                  "broken": { "frames": [{ "file": "broken.png", "durationMs": 150 }], "loop": false, "symbol": "question" },
                  "missing": { "frames": [{ "file": "missing.png", "durationMs": 150 }], "loop": false },
                  "reminder": { "frames": [{ "file": "idle.png", "durationMs": 150 }], "loop": false, "symbol": "clock" },
                  "happy": { "frames": [{ "file": "idle.png", "durationMs": 150 }], "loop": false, "symbol": "star" },
                  "surprised": { "frames": [{ "file": "idle.png", "durationMs": 150 }], "loop": false, "symbol": "exclamation" },
                  "unknown-symbol": { "frames": [{ "file": "idle.png", "durationMs": 150 }], "loop": false, "symbol": "unavailable" }
                } }
                """);
            host.Run(() => action(assetDirectory));
        }
        finally
        {
            if (Path.GetFileName(assetDirectory).StartsWith("Tuantuan.Pet.Tests-", StringComparison.Ordinal))
                Directory.Delete(assetDirectory, true);
        }
    }
}
