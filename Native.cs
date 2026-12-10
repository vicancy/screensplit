using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace ScreenSplit;

public sealed record MonitorInfo(nint Handle, string DeviceName, string StableId, string Name,
    PixelRect Bounds, PixelRect WorkArea, bool Primary)
{
    public bool IsPortrait => Bounds.Height > Bounds.Width;
    public string LayoutKey => new MonitorLayoutKey(StableId, IsPortrait).ToString();
    public string Summary => Localization.Current.Format("MonitorSummary", Bounds.Width, Bounds.Height,
        Localization.Current[IsPortrait ? "OrientationPortrait" : "OrientationLandscape"]);
}

internal static class Native
{
    public const uint EVENT_SYSTEM_FOREGROUND = 3, EVENT_SYSTEM_MOVESIZEEND = 11,
        EVENT_SYSTEM_MINIMIZEEND = 23, EVENT_OBJECT_DESTROY = 0x8001, EVENT_OBJECT_LOCATIONCHANGE = 0x800B;
    public const uint SW_RESTORE = 9, SW_MAXIMIZE = 3, SW_MINIMIZE = 6;
    private const uint SWP_NOZORDER = 4, SWP_NOACTIVATE = 0x10, SWP_NOOWNERZORDER = 0x200,
        SWP_NOSENDCHANGING = 0x400, SWP_ASYNCWINDOWPOS = 0x4000;
    public delegate void WinEventDelegate(nint hook, uint eventType, nint hwnd, int idObject, int idChild, uint thread, uint time);
    public delegate bool EnumWindowsDelegate(nint hwnd, nint data);
    private delegate bool MonitorEnum(nint monitor, nint hdc, ref RECT rect, nint data);

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT
    {
        public int Left, Top, Right, Bottom;
        public readonly PixelRect ToRect() => new(Left, Top, Right - Left, Bottom - Top);
        public static RECT From(PixelRect r) => new() { Left = r.X, Top = r.Y, Right = r.Right, Bottom = r.Bottom };
    }
    [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)]
    public struct WINDOWPLACEMENT
    {
        public uint length, flags, showCmd;
        public POINT minPosition, maxPosition;
        public RECT normalPosition;
    }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MONITORINFOEX
    {
        public int cbSize;
        public RECT Monitor, Work;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Device;
    }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DISPLAY_DEVICE
    {
        public int cb;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceString;
        public uint StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceID;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceKey;
    }

    [DllImport("user32.dll")] public static extern bool IsWindow(nint hwnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern bool SetProp(nint hwnd, string name, nint value);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern nint GetProp(nint hwnd, string name);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll")] public static extern bool IsZoomed(nint hwnd);
    [DllImport("user32.dll")] public static extern bool IsIconic(nint hwnd);
    [DllImport("user32.dll")] public static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] public static extern nint GetAncestor(nint hwnd, uint flags);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(nint hwnd, out uint processId);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] public static extern nint GetWindowLongPtr(nint hwnd, int index);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(nint hwnd, out RECT rect);
    [DllImport("user32.dll")] public static extern bool GetWindowPlacement(nint hwnd, ref WINDOWPLACEMENT placement);
    [DllImport("user32.dll")] public static extern bool SetWindowPlacement(nint hwnd, ref WINDOWPLACEMENT placement);
    [DllImport("user32.dll", SetLastError = true)] public static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] public static extern bool ShowWindow(nint hwnd, uint command);
    [DllImport("user32.dll")] public static extern bool PostMessage(nint hwnd, uint message, nint wparam, nint lparam);
    [DllImport("user32.dll")] public static extern nint MonitorFromWindow(nint hwnd, uint flags);
    [DllImport("user32.dll")] private static extern bool EnumDisplayMonitors(nint hdc, nint clip, MonitorEnum callback, nint data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfo(nint monitor, ref MONITORINFOEX info);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool EnumDisplayDevices(string device, uint number, ref DISPLAY_DEVICE display, uint flags);
    [DllImport("user32.dll")] public static extern bool EnumWindows(EnumWindowsDelegate callback, nint data);
    [DllImport("user32.dll", SetLastError = true)] public static extern nint SetWinEventHook(uint eventMin, uint eventMax, nint module, WinEventDelegate callback, uint processId, uint threadId, uint flags);
    [DllImport("user32.dll")] public static extern bool UnhookWinEvent(nint hook);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint hwnd, uint attribute, out RECT value, int size);
    [DllImport("dwmapi.dll", EntryPoint = "DwmGetWindowAttribute")] private static extern int DwmGetCloaked(nint hwnd, uint attribute, out int value, int size);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(nint hwnd, StringBuilder name, int max);

    public static List<MonitorInfo> Monitors()
    {
        var result = new List<MonitorInfo>();
        EnumDisplayMonitors(0, 0, (nint handle, nint hdc, ref RECT rect, nint data) =>
        {
            var info = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>(), Device = "" };
            if (!GetMonitorInfo(handle, ref info)) return true;
            var display = new DISPLAY_DEVICE { cb = Marshal.SizeOf<DISPLAY_DEVICE>() };
            bool found = EnumDisplayDevices(info.Device, 0, ref display, 1);
            string key = found && !string.IsNullOrWhiteSpace(display.DeviceID) ? display.DeviceID : info.Device;
            string name = found ? display.DeviceString : Localization.Current.Format("DisplayLabel", result.Count + 1);
            result.Add(new(handle, info.Device, key, name, info.Monitor.ToRect(), info.Work.ToRect(), (info.Flags & 1) != 0));
            return true;
        }, 0);
        result.Sort((a, b) => a.Primary != b.Primary ? (a.Primary ? -1 : 1) : string.CompareOrdinal(a.DeviceName, b.DeviceName));
        return result;
    }

    public static bool Eligible(nint hwnd, bool includeIgnored = false)
    {
        if (hwnd == 0 || !IsWindowVisible(hwnd) || GetAncestor(hwnd, 2) != hwnd || IsIconic(hwnd) ||
            (!includeIgnored && GetProp(hwnd, "ScreenSplit.Ignore") != 0)) return false;
        GetWindowThreadProcessId(hwnd, out uint pid);
        if (pid == Environment.ProcessId) return false;
        long style = GetWindowLongPtr(hwnd, -16).ToInt64();
        long exStyle = GetWindowLongPtr(hwnd, -20).ToInt64();
        // Fullscreen media and tool windows must not be resized into zones.
        if ((style & 0x00040000) == 0 || (exStyle & 0x80) != 0) return false;
        if (DwmGetCloaked(hwnd, 14, out int cloaked, sizeof(int)) == 0 && cloaked != 0) return false;
        var cls = new StringBuilder(128);
        GetClassName(hwnd, cls, cls.Capacity);
        // Frameless Electron apps (including Codex) draw their own title bar while
        // retaining native resize and maximize support. Keep Chromium popups excluded.
        bool framelessChromium = cls.ToString() == "Chrome_WidgetWin_1" &&
            (style & 0x00010000) != 0 && (style & 0x80000000) == 0;
        if ((style & 0x00C00000) != 0x00C00000 && !framelessChromium) return false;
        return cls.ToString() is not ("Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd");
    }
    public static PixelRect WindowBounds(nint hwnd) => GetWindowRect(hwnd, out var rect) ? rect.ToRect() : default;
    public static PixelRect VisibleBounds(nint hwnd) => DwmGetWindowAttribute(hwnd, 9, out var rect, Marshal.SizeOf<RECT>()) == 0
        ? rect.ToRect() : WindowBounds(hwnd);
    public static PixelRect NormalBounds(nint hwnd, MonitorInfo monitor)
    {
        var placement = new WINDOWPLACEMENT { length = (uint)Marshal.SizeOf<WINDOWPLACEMENT>() };
        if (!GetWindowPlacement(hwnd, ref placement)) return monitor.WorkArea;
        var normal = placement.normalPosition.ToRect();
        // WINDOWPLACEMENT uses workspace coordinates for normal top-level windows.
        if ((GetWindowLongPtr(hwnd, -20).ToInt64() & 0x80) == 0)
            normal = normal with { X = normal.X + monitor.WorkArea.X - monitor.Bounds.X, Y = normal.Y + monitor.WorkArea.Y - monitor.Bounds.Y };
        return normal;
    }
    public static bool FitVisibleBounds(nint hwnd, PixelRect target)
    {
        var outer = WindowBounds(hwnd);
        var visible = VisibleBounds(hwnd);
        // DWM's invisible resize borders vary with DPI and window style.
        int left = visible.X - outer.X, top = visible.Y - outer.Y;
        int right = outer.Right - visible.Right, bottom = outer.Bottom - visible.Bottom;
        uint flags = SWP_NOZORDER | SWP_NOACTIVATE | SWP_NOOWNERZORDER | SWP_ASYNCWINDOWPOS;
        var windowClass = new StringBuilder(128);
        GetClassName(hwnd, windowClass, windowClass.Capacity);
        // Chromium rewrites maximized bounds to the monitor work area in WM_WINDOWPOSCHANGING.
        // Skip that negotiation for an explicit zone resize. WM_WINDOWPOSCHANGED still updates
        // the browser's content layout, and Windows keeps its maximized state and restore bounds.
        if (windowClass.ToString() == "Chrome_WidgetWin_1") flags |= SWP_NOSENDCHANGING;
        return SetWindowPos(hwnd, 0, target.X - left, target.Y - top,
            target.Width + left + right, target.Height + top + bottom, flags);
    }
    public static void ResetMinimizedMaximize(nint hwnd)
    {
        var placement = new WINDOWPLACEMENT { length = (uint)Marshal.SizeOf<WINDOWPLACEMENT>() };
        if (!GetWindowPlacement(hwnd, ref placement)) return;
        // Let Windows recompute default maximize bounds on the next restore, while keeping
        // the window minimized and preserving its normal rectangle and restore-to-maximized flag.
        placement.maxPosition = new POINT { X = -1, Y = -1 };
        placement.flags |= 4; // WPF_ASYNCWINDOWPLACEMENT: a hung target must not block the tray.
        SetWindowPlacement(hwnd, ref placement);
    }
    public static bool RestoreForResize(nint hwnd, PixelRect bounds, MonitorInfo monitor)
    {
        var placement = new WINDOWPLACEMENT { length = (uint)Marshal.SizeOf<WINDOWPLACEMENT>() };
        if (!GetWindowPlacement(hwnd, ref placement)) return false;
        // Restore directly into the zone instead of briefly jumping to the old normal size.
        if ((GetWindowLongPtr(hwnd, -20).ToInt64() & 0x80) == 0)
            bounds = bounds with { X = bounds.X - monitor.WorkArea.X + monitor.Bounds.X,
                Y = bounds.Y - monitor.WorkArea.Y + monitor.Bounds.Y };
        placement.normalPosition = RECT.From(bounds);
        placement.showCmd = 1; // SW_SHOWNORMAL
        placement.flags = 4; // WPF_ASYNCWINDOWPLACEMENT
        return SetWindowPlacement(hwnd, ref placement);
    }
    public static bool Near(PixelRect a, PixelRect b, int tolerance = 2) => Math.Abs(a.X - b.X) <= tolerance &&
        Math.Abs(a.Y - b.Y) <= tolerance && Math.Abs(a.Width - b.Width) <= tolerance && Math.Abs(a.Height - b.Height) <= tolerance;
}
