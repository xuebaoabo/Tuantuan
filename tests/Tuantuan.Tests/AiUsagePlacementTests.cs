using System.Windows;
using Tuantuan.Desktop;
using Tuantuan.Pet;
using Xunit;

namespace Tuantuan.Tests;

public sealed class AiUsagePlacementTests
{
    [Theory]
    [InlineData(400, 300, 800, 600, 550, 337)]
    [InlineData(660, 300, 800, 600, 426, 337)]
    [InlineData(400, 0, 800, 600, 550, 37)]
    [InlineData(80, 300, 300, 600, 38, 224)]
    [InlineData(80, 0, 300, 600, 38, 150)]
    public void CalculatePlacement_Flow_CentersBesidePetAndFallsBackWithoutOverlap(
        int petX, int petY, int workWidth, int workHeight, int expectedX, int expectedY)
    {
        var pet = new DesktopInterop.PixelRect(petX, petY, petX + 140, petY + 140);
        var work = new DesktopInterop.PixelRect(0, 0, workWidth, workHeight);
        (int X, int Y)? position = AiUsageWindow.CalculatePlacement(pet, new Size(224, 66), work, 10, 10, AiUsageDisplayMode.Flow);
        Assert.Equal((expectedX, expectedY), position);
        var bounds = new Rect(position!.Value.X, position.Value.Y, 224, 66);
        Assert.True(new Rect(work.Left, work.Top, work.Width, work.Height).Contains(bounds));
        Assert.False(new Rect(pet.Left, pet.Top, pet.Width, pet.Height).IntersectsWith(bounds));
    }

    [Theory]
    [InlineData(1.0, 80)]
    [InlineData(1.25, 140)]
    [InlineData(1.5, 140)]
    [InlineData(2.0, 200)]
    public void CalculatePlacement_Flow_NegativeMonitorAndDpiKeepPetAndOrbCentered(double scale, int petSize)
    {
        int size = (int)Math.Round(petSize * scale);
        var pet = new DesktopInterop.PixelRect(-1100, 100, -1100 + size, 100 + size);
        var work = new DesktopInterop.PixelRect(-1920, -300, 0, 1200);
        int width = (int)Math.Ceiling(224 * scale);
        int height = (int)Math.Ceiling(66 * scale);
        int gap = (int)Math.Ceiling(10 * scale);
        (int X, int Y)? position = AiUsageWindow.CalculatePlacement(pet, new Size(width, height), work, gap, gap, AiUsageDisplayMode.Flow);
        Assert.NotNull(position);
        Assert.Equal(pet.Right + gap, position.Value.X);
        Assert.InRange(Math.Abs(position.Value.Y + height / 2.0 - (pet.Top + size * 0.5)), 0, 0.5);
        Assert.True(position.Value.Y + height < pet.Bottom);
    }

    [Fact]
    public void CalculatePlacement_TopEdgeAndNoSpace_ClampsOrHides()
    {
        var pet = new DesktopInterop.PixelRect(400, -10, 480, 70);
        Assert.Equal((490, 0), AiUsageWindow.CalculatePlacement(pet, new Size(224, 66),
            new DesktopInterop.PixelRect(0, 0, 800, 600), 10, 10, AiUsageDisplayMode.Flow));
        Assert.Null(AiUsageWindow.CalculatePlacement(new DesktopInterop.PixelRect(80, 0, 220, 140), new Size(224, 66),
            new DesktopInterop.PixelRect(0, 0, 300, 160), 10, 10, AiUsageDisplayMode.Flow));
        Assert.Null(AiUsageWindow.CalculatePlacement(pet, new Size(900, 66),
            new DesktopInterop.PixelRect(0, 0, 800, 600), 10, 10, AiUsageDisplayMode.Flow));
    }

    [Fact]
    public void CalculatePlacement_Details_KeepsExistingAlignmentWhileFlowCenters()
    {
        var pet = new DesktopInterop.PixelRect(400, 300, 540, 440);
        var work = new DesktopInterop.PixelRect(0, 0, 800, 600);
        Assert.Equal((550, 312), AiUsageWindow.CalculatePlacement(pet, new Size(188, 128), work, 10, 10));
        (int X, int Y)? traffic = AiUsageWindow.CalculatePlacement(pet, new Size(224, 66), work, 10, 10, AiUsageDisplayMode.Flow);
        Assert.NotNull(traffic);
        Assert.Equal(pet.Top + pet.Height / 2.0, traffic.Value.Y + 66 / 2.0);
    }
}
