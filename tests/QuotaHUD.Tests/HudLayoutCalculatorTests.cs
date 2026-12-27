using System.Windows;
using QuotaHUD.Interop;

namespace QuotaHUD.Tests;

public class HudLayoutCalculatorTests
{
    [Fact]
    public void ComputeFlyoutPosition_OpensBelowAndInward_WhenPillAtTopRight()
    {
        var workArea = new Rect(0, 0, 1920, 1040);
        var pill = new Rect(1680, 16, 224, 38);
        var flyoutSize = new Size(360, 420);

        var pos = HudLayoutCalculator.ComputeFlyoutPosition(pill, flyoutSize, workArea, gap: 8);

        Assert.Equal(16 + 38 + 8, pos.Y);
        Assert.True(pos.X + flyoutSize.Width <= workArea.Right - 8);
        Assert.True(pos.X >= workArea.Left + 8);
    }

    [Fact]
    public void ComputeFlyoutPosition_FlipsAbove_WhenPillNearBottomEdge()
    {
        var workArea = new Rect(0, 0, 1920, 1040);
        var pill = new Rect(1680, 990, 224, 38);
        var flyoutSize = new Size(360, 420);

        var pos = HudLayoutCalculator.ComputeFlyoutPosition(pill, flyoutSize, workArea, gap: 8);

        Assert.Equal(990 - 8 - 420, pos.Y);
        Assert.True(pos.Y >= workArea.Top + 8);
    }

    [Fact]
    public void ClampAndSnapPill_SnapsToRightAndTopEdges_WhenWithinSnapMargin()
    {
        var workArea = new Rect(0, 0, 1920, 1040);
        var pill = new Rect(1685, 12, 224, 38); // 11px from right edge, 12px from top

        var snapped = HudLayoutCalculator.ClampAndSnapPill(pill, workArea, snapMargin: 18, edgePadding: 10);

        Assert.Equal(1920 - 224 - 10, snapped.X);
        Assert.Equal(10, snapped.Y);
    }

    [Fact]
    public void ClampAndSnapPill_ClampsOutsideCoordinatesIntoWorkArea()
    {
        var workArea = new Rect(0, 0, 1920, 1040);
        var pill = new Rect(2100, -50, 224, 38);

        var clamped = HudLayoutCalculator.ClampAndSnapPill(pill, workArea, snapMargin: 16, edgePadding: 8);

        Assert.Equal(1920 - 224 - 8, clamped.X);
        Assert.Equal(8, clamped.Y);
    }

    [Fact]
    public void KeepWithinWorkAreaOnResize_PreservesRightEdgeAlignment_WhenWidthGrows()
    {
        var workArea = new Rect(0, 0, 1707, 1020);
        var previousLeft = 1560.0;
        var previousWidth = 135.0; // was right-docked (12px from right edge)
        var newWidth = 286.0;

        var adjusted = HudLayoutCalculator.KeepWithinWorkAreaOnResize(
            previousLeft,
            top: 48,
            previousWidth,
            newWidth,
            newHeight: 46,
            workArea,
            edgePadding: 10);

        Assert.Equal(1707 - 286 - 10, adjusted.X);
        Assert.Equal(48, adjusted.Y);
        Assert.True(adjusted.X + newWidth <= workArea.Right - 10);
    }
}
