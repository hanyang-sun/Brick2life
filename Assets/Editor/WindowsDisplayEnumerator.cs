#if UNITY_EDITOR_WIN
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace Brick2Life.Editor
{
    /// <summary>Enumerates active Windows displays via Win32 EnumDisplayMonitors for Editor second-screen placement.</summary>
    internal static class WindowsDisplayEnumerator
    {
        internal readonly struct MonitorBounds
        {
            public readonly int Index;
            public readonly string DeviceName;
            public readonly bool IsPrimary;
            public readonly int Left;
            public readonly int Top;
            public readonly int Width;
            public readonly int Height;
            public readonly float ScaleFactor;

            public MonitorBounds(int index, string deviceName, bool isPrimary, int left, int top, int width, int height, float scaleFactor)
            {
                Index = index;
                DeviceName = deviceName;
                IsPrimary = isPrimary;
                Left = left;
                Top = top;
                Width = width;
                Height = height;
                ScaleFactor = scaleFactor > 0.25f ? scaleFactor : 1f;
            }
        }

        private const int MonitorInfoPrimary = 1;
        private const int MdtEffectiveDpi = 0;

        [StructLayout(LayoutKind.Sequential)]
        private struct RectWin32
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct MonitorInfoEx
        {
            public int cbSize;
            public RectWin32 rcMonitor;
            public RectWin32 rcWork;
            public int dwFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string szDevice;
        }

        private delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdcMonitor, ref RectWin32 lprcMonitor, IntPtr dwData);
        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        private const uint SwpNoZOrder = 0x0004;
        private const uint SwpFrameChanged = 0x0020;
        private const uint SwpShowWindow = 0x0040;
        private const int GwlStyle = -16;
        private const int WsCaption = 0x00C00000;
        private const int WsThickFrame = 0x00040000;

        [DllImport("user32.dll")]
        private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr lprcClip, MonitorEnumProc lpfnEnum, IntPtr dwData);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool GetMonitorInfoW(IntPtr hMonitor, ref MonitorInfoEx lpmi);

        [DllImport("shcore.dll")]
        private static extern int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);

        [DllImport("kernel32.dll")]
        private static extern uint GetCurrentThreadId();

        [DllImport("user32.dll")]
        private static extern bool EnumThreadWindows(uint dwThreadId, EnumWindowsProc lpfn, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern IntPtr GetActiveWindow();

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

        [DllImport("user32.dll")]
        private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll")]
        private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

        public static HashSet<IntPtr> SnapshotVisibleThreadWindows()
        {
            var set = new HashSet<IntPtr>();
            try
            {
                EnumThreadWindows(GetCurrentThreadId(), (hWnd, _) =>
                {
                    if (IsWindowVisible(hWnd)) set.Add(hWnd);
                    return true;
                }, IntPtr.Zero);
            }
            catch { }
            return set;
        }

        public static IntPtr FindNewlyOpenedWindow(HashSet<IntPtr> before)
        {
            try
            {
                IntPtr active = GetActiveWindow();
                if (active != IntPtr.Zero && (before == null || !before.Contains(active)))
                    return active;

                IntPtr found = IntPtr.Zero;
                EnumThreadWindows(GetCurrentThreadId(), (hWnd, _) =>
                {
                    if (IsWindowVisible(hWnd) && (before == null || !before.Contains(hWnd)))
                    {
                        found = hWnd;
                        return false;
                    }
                    return true;
                }, IntPtr.Zero);
                return found;
            }
            catch
            {
                return IntPtr.Zero;
            }
        }

        /// <summary>Moves and resizes a Win32 HWND directly in physical virtual-desktop pixels, bypassing mixed-DPI scaling errors.</summary>
        public static bool MoveWindowToPhysicalMonitor(IntPtr hwnd, MonitorBounds monitor, bool stripFrame = true)
        {
            if (hwnd == IntPtr.Zero) return false;
            try
            {
                if (stripFrame)
                {
                    int style = GetWindowLong(hwnd, GwlStyle);
                    int borderless = style & ~(WsCaption | WsThickFrame);
                    if (borderless != style) SetWindowLong(hwnd, GwlStyle, borderless);
                }
                return SetWindowPos(hwnd, IntPtr.Zero, monitor.Left, monitor.Top, monitor.Width, monitor.Height,
                    SwpNoZOrder | SwpFrameChanged | SwpShowWindow);
            }
            catch
            {
                return false;
            }
        }

        public static List<MonitorBounds> GetMonitors()
        {
            var monitors = new List<MonitorBounds>();
            try
            {
                EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr hMon, IntPtr _, ref RectWin32 _, IntPtr _) =>
                {
                    var info = new MonitorInfoEx { cbSize = Marshal.SizeOf<MonitorInfoEx>() };
                    if (GetMonitorInfoW(hMon, ref info))
                    {
                        float scale = 1f;
                        try
                        {
                            if (GetDpiForMonitor(hMon, MdtEffectiveDpi, out uint dpiX, out _) == 0 && dpiX >= 48)
                                scale = dpiX / 96f;
                        }
                        catch
                        {
                            scale = 1f;
                        }
                        monitors.Add(new MonitorBounds(
                            monitors.Count,
                            info.szDevice ?? string.Empty,
                            (info.dwFlags & MonitorInfoPrimary) != 0,
                            info.rcMonitor.Left,
                            info.rcMonitor.Top,
                            info.rcMonitor.Right - info.rcMonitor.Left,
                            info.rcMonitor.Bottom - info.rcMonitor.Top,
                            scale));
                    }
                    return true;
                }, IntPtr.Zero);
            }
            catch
            {
                // Fallback safely if Win32 enumeration fails in unusual environments.
            }

            // Sort primary first so index 0 is main display and index 1+ are extended displays.
            monitors.Sort((a, b) =>
            {
                if (a.IsPrimary != b.IsPrimary) return a.IsPrimary ? -1 : 1;
                int cmpX = a.Left.CompareTo(b.Left);
                return cmpX != 0 ? cmpX : a.Top.CompareTo(b.Top);
            });
            return monitors;
        }
    }
}
#endif
