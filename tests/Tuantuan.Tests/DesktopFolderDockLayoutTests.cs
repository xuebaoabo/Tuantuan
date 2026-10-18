using Tuantuan.Desktop;
using Tuantuan.Files;
using Xunit;

namespace Tuantuan.Tests;

public sealed class DesktopFolderDockLayoutTests
{
    [Theory]
    [InlineData(1, 300, 397)]
    [InlineData(2, 648, 397)]
    [InlineData(3, 474, 200)]
    [InlineData(4, 474, 594)]
    public void Arrange_CurrentWindowPosition_PreservesPositionAndUsesItsOwnEdge(int edgeValue, int labelLeft, int labelTop)
    {
        var workArea = new DesktopInterop.PixelRect(0, 0, 1920, 1040);
        DesktopFolderDockLayoutItem[] folders = [new("folder", 380, 430, 1, 1, 300, 200)];

        DesktopFolderDockLayoutResult arranged = DesktopFolderDockLayout.Arrange(workArea, (FileDesktopFolderDockEdge)edgeValue, folders);

        DesktopFolderDockLayoutPlacement placement = Assert.Single(arranged.Placements);
        Assert.Equal(new DesktopFolderNativeBounds(labelLeft, labelTop, 32, 36), ScreenBounds(placement));
        AssertPreservedWindowPositionsAndVisibleLabels(arranged, folders, workArea);
        Assert.Empty(arranged.OverflowNodeKeys);
    }

    [Theory]
    [InlineData(1, 300, 482)]
    [InlineData(2, 648, 482)]
    [InlineData(3, 484, 200)]
    [InlineData(4, 484, 594)]
    public void Arrange_PreferredCenter_ClosesAtRequestedPositionWithoutMovingWindow(int edgeValue, int labelLeft, int labelTop)
    {
        var workArea = new DesktopInterop.PixelRect(0, 0, 1920, 1040);
        DesktopFolderDockLayoutItem[] folders = [new("folder", 380, 430, 1, 1, 300, 200, 500)];

        DesktopFolderDockLayoutResult arranged = DesktopFolderDockLayout.Arrange(workArea, (FileDesktopFolderDockEdge)edgeValue, folders);

        Assert.Equal(new DesktopFolderNativeBounds(labelLeft, labelTop, 32, 36), ScreenBounds(Assert.Single(arranged.Placements)));
        AssertPreservedWindowPositionsAndVisibleLabels(arranged, folders, workArea);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void Arrange_OverlappingUserPositions_DoesNotAvoidOrAutomaticallyReorderLabels(int edgeValue)
    {
        var workArea = new DesktopInterop.PixelRect(0, 0, 1920, 1040);
        DesktopFolderDockLayoutItem[] folders = Enumerable.Range(0, 40)
            .Select(index => new DesktopFolderDockLayoutItem("folder-" + index, 380, 430, 1, 1, 250, 300, 500)).ToArray();

        DesktopFolderDockLayoutResult arranged = DesktopFolderDockLayout.Arrange(workArea, (FileDesktopFolderDockEdge)edgeValue, folders);

        Assert.Empty(arranged.OverflowNodeKeys);
        Assert.Equal(folders.Select(folder => folder.NodeKey), arranged.Placements.Select(placement => placement.NodeKey));
        DesktopFolderNativeBounds first = ScreenBounds(arranged.Placements[0]);
        Assert.All(arranged.Placements, placement => Assert.Equal(first, ScreenBounds(placement)));
        AssertPreservedWindowPositionsAndVisibleLabels(arranged, folders, workArea);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void Arrange_NegativeMonitorWithMixedDpi_PreservesIndividualPositionsAndPhysicalSizes(int edgeValue)
    {
        var workArea = new DesktopInterop.PixelRect(-2560, -200, 0, 1240);
        DesktopFolderDockLayoutItem[] folders =
        [
            new("one", 380, 430, 1, 1, -2200, 100),
            new("two", 760, 645, 2, 1.5, -1700, 200),
            new("three", 570, 860, 1.5, 2, -700, -100)
        ];

        DesktopFolderDockLayoutResult arranged = DesktopFolderDockLayout.Arrange(workArea, (FileDesktopFolderDockEdge)edgeValue, folders);

        Assert.Empty(arranged.OverflowNodeKeys);
        Assert.Equal(new[] { 32, 64, 48 }, arranged.Placements.Select(placement => placement.HandleWidth));
        Assert.Equal(new[] { 36, 54, 72 }, arranged.Placements.Select(placement => placement.HandleHeight));
        AssertPreservedWindowPositionsAndVisibleLabels(arranged, folders, workArea);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void Arrange_PartlyOffscreenOrOversizedWindow_ClampsOnlyLabelToVisibleIntersection(int edgeValue)
    {
        var workArea = new DesktopInterop.PixelRect(-50, -10, 30, 130);
        DesktopFolderDockLayoutItem[] folders =
        [
            new("oversized", 760, 908, 2, 2, -100, -20),
            new("tiny", 20, 12, 1, 1, -25, 15)
        ];

        DesktopFolderDockLayoutResult arranged = DesktopFolderDockLayout.Arrange(workArea, (FileDesktopFolderDockEdge)edgeValue, folders);

        Assert.Empty(arranged.OverflowNodeKeys);
        Assert.Equal(64, arranged.Placements[0].HandleWidth);
        Assert.Equal(20, arranged.Placements[1].HandleWidth);
        Assert.Equal(12, arranged.Placements[1].HandleHeight);
        AssertPreservedWindowPositionsAndVisibleLabels(arranged, folders, workArea);
    }

    [Theory]
    [InlineData(-1000, 200)]
    [InlineData(10000, 594)]
    public void Arrange_PreferredCenterBeyondWindow_ClampsLabelButPreservesWindow(double center, int expectedTop)
    {
        var workArea = new DesktopInterop.PixelRect(0, 0, 1920, 1040);
        DesktopFolderDockLayoutItem[] folders = [new("folder", 380, 430, 1, 1, 300, 200, center)];

        DesktopFolderDockLayoutResult arranged = DesktopFolderDockLayout.Arrange(workArea, FileDesktopFolderDockEdge.Left, folders);

        Assert.Equal(expectedTop, ScreenBounds(Assert.Single(arranged.Placements)).Top);
        AssertPreservedWindowPositionsAndVisibleLabels(arranged, folders, workArea);
    }

    [Fact]
    public void Arrange_PeerRemovedOrInputOrderChanged_DoesNotMoveRemainingLabel()
    {
        var workArea = new DesktopInterop.PixelRect(0, 0, 1920, 1040);
        DesktopFolderDockLayoutItem[] folders =
        [
            new("one", 380, 430, 1, 1, 0, 450, 600),
            new("two", 380, 430, 1, 1, 0, 100, 300)
        ];

        DesktopFolderDockLayoutResult first = DesktopFolderDockLayout.Arrange(workArea, FileDesktopFolderDockEdge.Left, folders);
        DesktopFolderDockLayoutResult reversed = DesktopFolderDockLayout.Arrange(workArea, FileDesktopFolderDockEdge.Left, folders.Reverse().ToArray());
        DesktopFolderDockLayoutResult alone = DesktopFolderDockLayout.Arrange(workArea, FileDesktopFolderDockEdge.Left, [folders[1]]);

        Assert.Equal(first.Placements[0], reversed.Placements[1]);
        Assert.Equal(first.Placements[1], reversed.Placements[0]);
        Assert.Equal(first.Placements[1], Assert.Single(alone.Placements));
    }

    [Fact]
    public void Arrange_OnePixelVisibleArea_KeepsWindowPositionAndVisibleLabel()
    {
        var workArea = new DesktopInterop.PixelRect(-1, -1, 0, 0);
        DesktopFolderDockLayoutItem[] folders = [new("folder", 380, 430, 1, 1, -10, -20)];

        DesktopFolderDockLayoutResult arranged = DesktopFolderDockLayout.Arrange(workArea, FileDesktopFolderDockEdge.Bottom, folders);

        Assert.Equal(new DesktopFolderNativeBounds(-1, -1, 1, 1), ScreenBounds(Assert.Single(arranged.Placements)));
        AssertPreservedWindowPositionsAndVisibleLabels(arranged, folders, workArea);
    }

    [Fact]
    public void Arrange_InvalidOrEntirelyOffscreenItems_ReturnsOnlyThoseItemsAsUnavailable()
    {
        DesktopFolderDockLayoutItem[] folders =
        [
            new("zero-width", 0, 430, 1, 1),
            new("zero-height", 380, 0, 1, 1),
            new("nan-dpi", 380, 430, double.NaN, 1),
            new("zero-dpi", 380, 430, 1, 0),
            new("nan-center", 380, 430, 1, 1, PreferredHandleCenter: double.NaN),
            new("offscreen", 380, 430, 1, 1, 2500, 100),
            new("valid", 380, 430, 1, 1, 200, 300)
        ];

        DesktopFolderDockLayoutResult arranged = DesktopFolderDockLayout.Arrange(new(0, 0, 1920, 1040),
            FileDesktopFolderDockEdge.Left, folders);

        Assert.Equal("valid", Assert.Single(arranged.Placements).NodeKey);
        Assert.Equal(folders.Take(6).Select(folder => folder.NodeKey), arranged.OverflowNodeKeys);
    }

    [Fact]
    public void Arrange_InvalidWorkAreaOrEdge_ReturnsAllFoldersAsUnavailable()
    {
        DesktopFolderDockLayoutItem[] folders = [new("folder", 380, 430, 1, 1)];
        DesktopFolderDockLayoutResult[] arrangements =
        [
            DesktopFolderDockLayout.Arrange(new(10, 0, 0, 100), FileDesktopFolderDockEdge.Left, folders),
            DesktopFolderDockLayout.Arrange(new(0, 0, 100, 0), FileDesktopFolderDockEdge.Right, folders),
            DesktopFolderDockLayout.Arrange(new(0, 0, 100, 100), FileDesktopFolderDockEdge.None, folders),
            DesktopFolderDockLayout.Arrange(new(int.MinValue, 0, int.MaxValue, 100), FileDesktopFolderDockEdge.Left, folders)
        ];

        foreach (DesktopFolderDockLayoutResult arranged in arrangements)
        {
            Assert.Empty(arranged.Placements);
            Assert.Equal(folders.Select(folder => folder.NodeKey), arranged.OverflowNodeKeys);
        }
    }

    private static DesktopFolderNativeBounds ScreenBounds(DesktopFolderDockLayoutPlacement placement) =>
        new(placement.WindowLeft + placement.HandleLeft, placement.WindowTop + placement.HandleTop,
            placement.HandleWidth, placement.HandleHeight);

    private static void AssertPreservedWindowPositionsAndVisibleLabels(DesktopFolderDockLayoutResult arranged,
        IReadOnlyList<DesktopFolderDockLayoutItem> folders, DesktopInterop.PixelRect workArea)
    {
        foreach (DesktopFolderDockLayoutPlacement placement in arranged.Placements)
        {
            DesktopFolderDockLayoutItem folder = folders.Single(folder => folder.NodeKey == placement.NodeKey);
            DesktopFolderNativeBounds screen = ScreenBounds(placement);
            Assert.Equal(folder.WindowLeft, placement.WindowLeft);
            Assert.Equal(folder.WindowTop, placement.WindowTop);
            Assert.True(screen.Left >= workArea.Left && screen.Top >= workArea.Top);
            Assert.True((long)screen.Left + screen.Width <= workArea.Right);
            Assert.True((long)screen.Top + screen.Height <= workArea.Bottom);
            Assert.True(placement.HandleLeft >= 0 && placement.HandleTop >= 0);
            Assert.True((long)placement.HandleLeft + placement.HandleWidth <= folder.WindowWidth);
            Assert.True((long)placement.HandleTop + placement.HandleHeight <= folder.WindowHeight);
        }
    }
}
