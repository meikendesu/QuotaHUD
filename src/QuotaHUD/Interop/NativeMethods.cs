using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace QuotaHUD.Interop;

public static class NativeMethods
{
    private const int GwlExStyle = -20;
    private const int WsExToolWindow = 0x00000080;
    private const int WsExNoActivate = 0x08000000;

    [DllImport("user32.dll", EntryPoint = "GetWindowLong")]
    private static extern int GetWindowLong32(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtr")]
    private static extern IntPtr GetWindowLongPtr64(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLong")]
    private static extern int SetWindowLong32(IntPtr hWnd, int nIndex, int dwNewLong);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtr")]
    private static extern IntPtr SetWindowLongPtr64(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    private static IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex) =>
        IntPtr.Size == 8 ? GetWindowLongPtr64(hWnd, nIndex) : new IntPtr(GetWindowLong32(hWnd, nIndex));

    private static IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong) =>
        IntPtr.Size == 8 ? SetWindowLongPtr64(hWnd, nIndex, dwNewLong) : new IntPtr(SetWindowLong32(hWnd, nIndex, dwNewLong.ToInt32()));

    public static void ApplyToolWindowStyle(Window window, bool noActivate)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero)
        {
            return;
        }

        var exStyle = GetWindowLongPtr(handle, GwlExStyle).ToInt64();
        exStyle |= WsExToolWindow;
        if (noActivate)
        {
            exStyle |= WsExNoActivate;
        }

        SetWindowLongPtr(handle, GwlExStyle, new IntPtr(exStyle));
    }

    public static Rect GetWorkAreaForWindow(Window window)
    {
        var source = PresentationSource.FromVisual(window);
        var toDevice = source?.CompositionTarget?.TransformToDevice ?? System.Windows.Media.Matrix.Identity;
        var fromDevice = source?.CompositionTarget?.TransformFromDevice ?? System.Windows.Media.Matrix.Identity;

        var centerDip = new System.Windows.Point(
            (double.IsNaN(window.Left) ? 100 : window.Left) + Math.Max(window.ActualWidth, window.Width) / 2.0,
            (double.IsNaN(window.Top) ? 100 : window.Top) + Math.Max(window.ActualHeight, window.Height) / 2.0);
        var centerPx = toDevice.Transform(centerDip);

        var screen = System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point((int)centerPx.X, (int)centerPx.Y));
        var wa = screen.WorkingArea;

        var topLeftDip = fromDevice.Transform(new System.Windows.Point(wa.Left, wa.Top));
        var bottomRightDip = fromDevice.Transform(new System.Windows.Point(wa.Right, wa.Bottom));

        return new Rect(topLeftDip, bottomRightDip);
    }
}
