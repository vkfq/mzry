using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace Mzry.Core;

/// <summary>
/// Minimal Win32 / DWM interop for the borderless shell on Windows 10.
/// Windows 10 has no public Mica/rounded-corner API, so corners are clipped with a
/// window region and blur uses the (undocumented but long-stable) AccentPolicy only on
/// small floating overlays, where it is cheap and reliable.
/// </summary>
internal static class Native
{
    public const int WM_GETMINMAXINFO = 0x0024;
    public const int WM_NCHITTEST = 0x0084;
    public const int WM_XBUTTONUP = 0x020C;
    public const int MONITOR_DEFAULTTONEAREST = 2;

    [StructLayout(LayoutKind.Sequential)]
    public struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    public struct MINMAXINFO
    {
        public POINT ptReserved, ptMaxSize, ptMaxPosition, ptMinTrackSize, ptMaxTrackSize;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor, rcWork;
        public int dwFlags;
    }

    [DllImport("user32.dll")] public static extern IntPtr MonitorFromWindow(IntPtr hwnd, int flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);
    [DllImport("user32.dll")] public static extern int SetWindowRgn(IntPtr hWnd, IntPtr hRgn, bool bRedraw);
    [DllImport("gdi32.dll")] public static extern IntPtr CreateRoundRectRgn(int x1, int y1, int x2, int y2, int w, int h);
    [DllImport("user32.dll")] public static extern bool GetCursorPos(out POINT p);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);

    /// <summary>How far a maximized window overhangs its monitor's work area, in device pixels (L, T, R, B).</summary>
    public const int SWP_NOZORDER = 0x0004, SWP_FRAMECHANGED = 0x0020;
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, int flags);

    /// <summary>Full bounds (device pixels) of the monitor the window is on, taskbar included.</summary>
    public static RECT MonitorRect(IntPtr hwnd)
    {
        var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        GetMonitorInfo(MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST), ref info);
        return info.rcMonitor;
    }

    public static (int l, int t, int r, int b) MaximizedOverhang(IntPtr hwnd)
    {
        if (!GetWindowRect(hwnd, out var w)) return (0, 0, 0, 0);
        var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (!GetMonitorInfo(MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST), ref info)) return (0, 0, 0, 0);
        var a = info.rcWork;
        return (Math.Max(0, a.Left - w.Left), Math.Max(0, a.Top - w.Top), Math.Max(0, w.Right - a.Right), Math.Max(0, w.Bottom - a.Bottom));
    }
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hWnd);

    [StructLayout(LayoutKind.Sequential)]
    private struct AccentPolicy { public int AccentState, AccentFlags, GradientColor, AnimationId; }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowCompositionAttributeData { public int Attribute; public IntPtr Data; public int SizeOfData; }

    [DllImport("user32.dll")]
    private static extern int SetWindowCompositionAttribute(IntPtr hwnd, ref WindowCompositionAttributeData data);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    /// <summary>Fixes maximize bounds for a borderless window so it respects the taskbar.</summary>
    public static void ApplyWorkArea(IntPtr hwnd, IntPtr lParam, bool wholeMonitor = false)
    {
        var mmi = Marshal.PtrToStructure<MINMAXINFO>(lParam);
        var monitor = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
        if (monitor != IntPtr.Zero)
        {
            var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            GetMonitorInfo(monitor, ref info);
            var work = wholeMonitor ? info.rcMonitor : info.rcWork; var mon = info.rcMonitor;
            mmi.ptMaxPosition.X = Math.Abs(work.Left - mon.Left);
            mmi.ptMaxPosition.Y = Math.Abs(work.Top - mon.Top);
            mmi.ptMaxSize.X = Math.Abs(work.Right - work.Left);
            mmi.ptMaxSize.Y = Math.Abs(work.Bottom - work.Top);
            mmi.ptMaxTrackSize = mmi.ptMaxSize;
        }
        Marshal.StructureToPtr(mmi, lParam, true);
    }

    /// <summary>Clips a window to rounded corners (Windows 10 has no DWM corner API). radiusPx = 0 removes clipping.</summary>
    public static void SetRoundedRegion(IntPtr hwnd, int widthPx, int heightPx, int radiusPx)
    {
        if (hwnd == IntPtr.Zero) return;
        if (radiusPx <= 0) { SetWindowRgn(hwnd, IntPtr.Zero, true); return; }
        var rgn = CreateRoundRectRgn(0, 0, widthPx + 1, heightPx + 1, radiusPx * 2, radiusPx * 2);
        SetWindowRgn(hwnd, rgn, true); // system owns rgn after this call
    }

    /// <summary>
    /// Compositor blur-behind for small floating overlays. Uses ACCENT_ENABLE_BLURBEHIND (3), which is
    /// GPU-composited by DWM (no per-frame bitmap capture). Fails silently on builds that do not support it;
    /// the overlay's translucent dark fill keeps it legible either way.
    /// </summary>
    public static void EnableBlurBehind(Window w)
    {
        try
        {
            var hwnd = new WindowInteropHelper(w).Handle;
            if (hwnd == IntPtr.Zero) return;
            var accent = new AccentPolicy { AccentState = 3, AccentFlags = 0 };
            var size = Marshal.SizeOf(accent);
            var ptr = Marshal.AllocHGlobal(size);
            try
            {
                Marshal.StructureToPtr(accent, ptr, false);
                var data = new WindowCompositionAttributeData { Attribute = 19, Data = ptr, SizeOfData = size };
                SetWindowCompositionAttribute(hwnd, ref data);
            }
            finally { Marshal.FreeHGlobal(ptr); }
        }
        catch { /* best effort */ }
    }

    /// <summary>Asks DWM for a dark (immersive) frame where supported (Windows 10 1809+).</summary>
    public static void UseDarkFrame(IntPtr hwnd)
    {
        int on = 1;
        if (DwmSetWindowAttribute(hwnd, 20, ref on, 4) != 0) DwmSetWindowAttribute(hwnd, 19, ref on, 4);
    }
}
