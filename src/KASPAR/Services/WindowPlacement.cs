using System.Runtime.InteropServices;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Windows.Graphics;
using WinRT.Interop;

namespace KASPAR.Services;

internal static class WindowPlacement
{
    /// <summary>
    /// Sizes and centers a window. AppWindow works in physical pixels, so without scaling the window would be too
    /// small for its content on a display set to more than 100%.
    /// </summary>
    public static void CenterOnScreen(Window window, int width, int height)
    {
        var workArea = DisplayArea.GetFromWindowId(window.AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        var dpi = GetDpiForWindow(WindowNative.GetWindowHandle(window));
        window.AppWindow.MoveAndResize(CenteredRect(workArea, width, height, dpi));
    }

    /// <summary>The scaled size, at most as large as <paramref name="workArea"/>, in the middle of it.</summary>
    internal static RectInt32 CenteredRect(RectInt32 workArea, int width, int height, uint dpi)
    {
        width = Math.Min(width * (int)dpi / 96, workArea.Width);
        height = Math.Min(height * (int)dpi / 96, workArea.Height);
        return new RectInt32(
            workArea.X + (workArea.Width - width) / 2,
            workArea.Y + (workArea.Height - height) / 2,
            width,
            height);
    }

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint hwnd);
}
