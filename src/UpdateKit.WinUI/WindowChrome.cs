using System.Runtime.InteropServices;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Windows.Graphics;
using WinRT.Interop;

namespace UpdateKit.WinUI;

internal static class WindowChrome
{
    public static (int X, int Y, int Width, int Height) WorkArea(Window window) =>
        WorkAreaFromHwnd(WindowNative.GetWindowHandle(window));

    public static (int X, int Y, int Width, int Height) WorkAreaFromHwnd(nint hwnd)
    {
        var area = DisplayArea.GetFromWindowId(Win32Interop.GetWindowIdFromWindow(hwnd), DisplayAreaFallback.Primary);
        var work = area.WorkArea;
        return (work.X, work.Y, work.Width, work.Height);
    }

    public static nint HwndFromWindow(Window? window)
    {
        if (window is null)
        {
            return 0;
        }

        try
        {
            return WindowNative.GetWindowHandle(window);
        }
        catch (Exception exception) when (exception is InvalidOperationException or COMException)
        {
            return 0;
        }
    }

    public static nint HwndFromRoot(XamlRoot? root)
    {
        if (root is null)
        {
            return 0;
        }

        try
        {
            return Win32Interop.GetWindowFromWindowId(root.ContentIslandEnvironment.AppWindowId);
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or COMException)
        {
            return 0;
        }
    }

    public static void MoveTo(Window window, int x, int y) =>
        window.AppWindow.Move(new PointInt32(x, y));

    public static void CenterInWorkArea(Window window)
    {
        var work = WorkArea(window);
        var size = window.AppWindow.Size;
        var x = work.X + Math.Max(0, (work.Width - size.Width) / 2);
        var y = work.Y + Math.Max(0, (work.Height - size.Height) / 2);
        MoveTo(window, x, y);
    }

    public static void CenterOn(Window window, nint owner)
    {
        if (owner == 0 || !GetWindowRect(owner, out var rect))
        {
            CenterInWorkArea(window);
            return;
        }

        var size = window.AppWindow.Size;
        var x = rect.Left + ((rect.Right - rect.Left) - size.Width) / 2;
        var y = rect.Top + ((rect.Bottom - rect.Top) - size.Height) / 2;
        var work = owner != 0 ? WorkAreaFromHwnd(owner) : WorkArea(window);
        var maxX = work.X + Math.Max(0, work.Width - size.Width);
        var maxY = work.Y + Math.Max(0, work.Height - size.Height);
        MoveTo(window, Math.Clamp(x, work.X, maxX), Math.Clamp(y, work.Y, maxY));
    }

    public static void ApplyTitleBar(Window window, FrameworkElement root)
    {
        var dark = root.ActualTheme == ElementTheme.Dark;
        var background = dark ? Color(32, 32, 32) : Color(249, 249, 249);
        var foreground = dark ? Color(255, 255, 255) : Color(28, 28, 28);
        var hover = dark ? Color(48, 48, 48) : Color(229, 229, 229);
        var pressed = dark ? Color(64, 64, 64) : Color(210, 210, 210);
        var title = window.AppWindow.TitleBar;
        title.BackgroundColor = background;
        title.ForegroundColor = foreground;
        title.InactiveBackgroundColor = background;
        title.InactiveForegroundColor = foreground;
        title.ButtonBackgroundColor = background;
        title.ButtonForegroundColor = foreground;
        title.ButtonInactiveBackgroundColor = background;
        title.ButtonInactiveForegroundColor = foreground;
        title.ButtonHoverBackgroundColor = hover;
        title.ButtonHoverForegroundColor = foreground;
        title.ButtonPressedBackgroundColor = pressed;
        title.ButtonPressedForegroundColor = foreground;
    }

    public static void ResizeClient(Window window, double widthDip, double heightDip, double scale)
    {
        window.AppWindow.ResizeClient(new SizeInt32(
            Math.Max(1, (int)Math.Ceiling(widthDip * scale)),
            Math.Max(1, (int)Math.Ceiling(heightDip * scale))));
    }

    private static Windows.UI.Color Color(byte red, byte green, byte blue) =>
        Windows.UI.Color.FromArgb(255, red, green, blue);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetWindowRect(nint hWnd, out NativeRect rect);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }
}

internal static class WindowModality
{
    private const int OwnerIndex = -8;

    public static bool MakeOwned(nint dialog, nint owner)
    {
        _ = SetWindowLongPtrW(dialog, OwnerIndex, owner);
        if (owner == 0 || !IsWindowEnabled(owner))
        {
            return false;
        }

        _ = EnableWindow(owner, false);
        return true;
    }

    public static void Release(nint owner)
    {
        if (owner == 0)
        {
            return;
        }

        _ = EnableWindow(owner, true);
        _ = SetForegroundWindow(owner);
    }

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static extern nint SetWindowLongPtrW(nint hWnd, int index, nint newValue);

    [DllImport("user32.dll")]
    private static extern bool EnableWindow(nint hWnd, bool enable);

    [DllImport("user32.dll")]
    private static extern bool IsWindowEnabled(nint hWnd);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(nint hWnd);
}
