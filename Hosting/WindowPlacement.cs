using System.Runtime.InteropServices;
using PoE2Modpack.Services;
using static PoE2Modpack.Hosting.NativeMethods;

namespace PoE2Modpack.Hosting;

/// <summary>Brings one of our windows to where the user is: onto the virtual desktop they are on, and onto the monitor they are using.
/// Uses Windows' documented IVirtualDesktopManager interface, which can only move windows that belong to the calling process (ours do).</summary>
internal static class WindowPlacement
{
    [ComImport, Guid("a5cd92ff-29be-454c-8d04-d82879fb3f1b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IVirtualDesktopManager
    {
        [PreserveSig] int IsWindowOnCurrentVirtualDesktop(IntPtr topLevelWindow, [MarshalAs(UnmanagedType.Bool)] out bool onCurrentDesktop);
        [PreserveSig] int GetWindowDesktopId(IntPtr topLevelWindow, out Guid desktopId);
        [PreserveSig] int MoveWindowToDesktop(IntPtr topLevelWindow, ref Guid desktopId);
    }

    [ComImport, Guid("aa509086-5ca9-4c25-8f95-589d3c07b48a")]
    private class VirtualDesktopManagerCom { }

    [StructLayout(LayoutKind.Sequential)] private struct PT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct MONITORINFO { public int cbSize; public RECT rcMonitor; public RECT rcWork; public uint dwFlags; }

    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(PT pt, uint flags);
    [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out PT pt);
    private const uint MONITOR_DEFAULTTONEAREST = 2;

    /// <summary>Moves <paramref name="hwnd"/> to the virtual desktop the user is working on. The desktop is read from
    /// <paramref name="reference"/> (normally the window that is in front, such as the game); if that has no usable desktop,
    /// any visible window on the current desktop is used. Returns true if the window is now on the current desktop.</summary>
    public static bool MoveToCurrentDesktop(IntPtr hwnd, IntPtr reference)
    {
        try
        {
            var vdm = (IVirtualDesktopManager)new VirtualDesktopManagerCom();
            if (vdm.IsWindowOnCurrentVirtualDesktop(hwnd, out var already) == 0 && already) return true;

            Guid id = Guid.Empty;
            if (reference != IntPtr.Zero && vdm.GetWindowDesktopId(reference, out var refId) == 0) id = refId;
            if (id == Guid.Empty)
            {
                Guid found = Guid.Empty;
                EnumWindows((h, _) =>
                {
                    if (h == hwnd || !IsWindowVisible(h)) return true;
                    if (vdm.IsWindowOnCurrentVirtualDesktop(h, out var cur) == 0 && cur && vdm.GetWindowDesktopId(h, out var g) == 0 && g != Guid.Empty)
                    { found = g; return false; }
                    return true;
                }, IntPtr.Zero);
                id = found;
            }
            if (id == Guid.Empty) { AppLog.Write("window", "could not tell which virtual desktop is current"); return false; }
            int hr = vdm.MoveWindowToDesktop(hwnd, ref id);
            if (hr != 0) AppLog.Write("window", $"MoveWindowToDesktop returned 0x{hr:X8}");
            return hr == 0;
        }
        catch (Exception ex)
        {
            AppLog.Write("window", "virtual desktop move failed: " + ex.Message);
            return false;
        }
    }

    /// <summary>The monitor the user is on (where the cursor is, or where <paramref name="reference"/> is), or Zero if our window is already on it.</summary>
    public static IntPtr TargetMonitor(IntPtr hwnd, IntPtr reference, bool useCursor)
    {
        IntPtr target = IntPtr.Zero;
        if (useCursor && GetCursorPos(out var pt)) target = MonitorFromPoint(pt, MONITOR_DEFAULTTONEAREST);
        else if (reference != IntPtr.Zero) target = MonitorFromWindow(reference, MONITOR_DEFAULTTONEAREST);
        if (target == IntPtr.Zero) return IntPtr.Zero;
        return MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST) == target ? IntPtr.Zero : target;
    }

    /// <summary>Centres the (non-maximised) window in the work area of the given monitor.</summary>
    public static void MoveToMonitor(IntPtr hwnd, IntPtr monitor)
    {
        var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (!GetMonitorInfo(monitor, ref mi) || !GetWindowRect(hwnd, out var r)) return;
        int w = r.Right - r.Left, h = r.Bottom - r.Top;
        int x = mi.rcWork.Left + Math.Max(0, (mi.rcWork.Right - mi.rcWork.Left - w) / 2);
        int y = mi.rcWork.Top + Math.Max(0, (mi.rcWork.Bottom - mi.rcWork.Top - h) / 2);
        SetWindowPos(hwnd, IntPtr.Zero, x, y, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
    }
}
