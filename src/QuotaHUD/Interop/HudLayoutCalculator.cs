using System.Windows;

namespace QuotaHUD.Interop;

public static class HudLayoutCalculator
{
    public static System.Windows.Point ClampAndSnapPill(
        Rect pill,
        Rect workArea,
        double snapMargin = 16,
        double edgePadding = 8)
    {
        var minX = workArea.Left + edgePadding;
        var maxX = Math.Max(minX, workArea.Right - pill.Width - edgePadding);
        var minY = workArea.Top + edgePadding;
        var maxY = Math.Max(minY, workArea.Bottom - pill.Height - edgePadding);

        var x = Math.Clamp(pill.Left, minX, maxX);
        var y = Math.Clamp(pill.Top, minY, maxY);

        if (x - minX <= snapMargin)
        {
            x = minX;
        }
        else if (maxX - x <= snapMargin)
        {
            x = maxX;
        }

        if (y - minY <= snapMargin)
        {
            y = minY;
        }
        else if (maxY - y <= snapMargin)
        {
            y = maxY;
        }

        return new System.Windows.Point(Math.Round(x), Math.Round(y));
    }

    public static System.Windows.Point ComputeFlyoutPosition(
        Rect pill,
        System.Windows.Size flyoutSize,
        Rect workArea,
        double gap = 8,
        double edgePadding = 8)
    {
        // Prefer opening below the pill; flip above if insufficient room below.
        double y;
        var belowY = pill.Bottom + gap;
        var aboveY = pill.Top - gap - flyoutSize.Height;

        if (belowY + flyoutSize.Height <= workArea.Bottom - edgePadding)
        {
            y = belowY;
        }
        else if (aboveY >= workArea.Top + edgePadding)
        {
            y = aboveY;
        }
        else
        {
            y = Math.Clamp(belowY, workArea.Top + edgePadding, Math.Max(workArea.Top + edgePadding, workArea.Bottom - flyoutSize.Height - edgePadding));
        }

        // Align right edges when pill is on right half of screen, left edges when on left half.
        var pillCenterX = pill.Left + pill.Width / 2.0;
        var screenCenterX = workArea.Left + workArea.Width / 2.0;
        var preferredX = pillCenterX >= screenCenterX
            ? pill.Right - flyoutSize.Width
            : pill.Left;

        var minX = workArea.Left + edgePadding;
        var maxX = Math.Max(minX, workArea.Right - flyoutSize.Width - edgePadding);
        var x = Math.Clamp(preferredX, minX, maxX);

        return new System.Windows.Point(Math.Round(x), Math.Round(y));
    }

    public static System.Windows.Point KeepWithinWorkAreaOnResize(
        double currentLeft,
        double top,
        double previousWidth,
        double newWidth,
        double newHeight,
        Rect workArea,
        double edgePadding = 8,
        double rightDockTolerance = 24)
    {
        var minX = workArea.Left + edgePadding;
        var maxX = Math.Max(minX, workArea.Right - newWidth - edgePadding);
        var minY = workArea.Top + edgePadding;
        var maxY = Math.Max(minY, workArea.Bottom - newHeight - edgePadding);

        var wasRightDocked = previousWidth > 0 &&
                             (workArea.Right - (currentLeft + previousWidth)) <= rightDockTolerance;

        var x = wasRightDocked
            ? maxX
            : Math.Clamp(currentLeft, minX, maxX);
        var y = Math.Clamp(top, minY, maxY);

        return new System.Windows.Point(Math.Round(x), Math.Round(y));
    }
}
