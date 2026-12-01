using System;
using System.ComponentModel;
using System.Linq;
using System.Runtime.InteropServices;

namespace ScreenSplit;

// Reproduces Chromium's maximize-bound negotiation in an isolated native test process.
// The regular background host ignores this window; only the scoped test manager handles it.
internal static class ChromiumTestWindow
{
    private delegate nint WindowProcedure(nint hwnd, uint message, nint wparam, nint lparam);
    private static readonly WindowProcedure Callback = WndProc;
    private static PixelRect _maximizeBounds;
    private static bool _rejectZone;
    private static int _zoneResizes;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WindowClass
    {
        public uint Size, Style;
        public nint Procedure;
        public int ClassExtra, WindowExtra;
        public nint Instance, Icon, Cursor, Background;
        public string? MenuName;
        public string ClassName;
        public nint SmallIcon;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct Message
    {
        public nint Window;
        public uint Id;
        public nuint Wparam;
        public nint Lparam;
        public uint Time;
        public Native.POINT Point;
        public uint Private;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct WindowPosition
    {
        public nint Window, InsertAfter;
        public int X, Y, Width, Height;
        public uint Flags;
    }
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern nint GetModuleHandle(string? name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern ushort RegisterClassEx(ref WindowClass windowClass);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateWindowEx(uint exStyle, string windowClass, string title, uint style,
        int x, int y, int width, int height, nint parent, nint menu, nint instance, nint data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint DefWindowProc(nint hwnd, uint message, nint wparam, nint lparam);
    [DllImport("user32.dll")] private static extern int GetMessage(out Message message, nint hwnd, uint minimum, uint maximum);
    [DllImport("user32.dll")] private static extern bool TranslateMessage(ref Message message);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint DispatchMessage(ref Message message);
    [DllImport("user32.dll")] private static extern void PostQuitMessage(int code);
    [DllImport("user32.dll")] private static extern nuint SetTimer(nint hwnd, nuint id, uint delay, nint callback);
    [DllImport("user32.dll")] private static extern bool KillTimer(nint hwnd, nuint id);
    [DllImport("user32.dll")] private static extern nint MonitorFromRect(ref Native.RECT rect, uint flags);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern nint SetWindowLongPtr(nint hwnd, int index, nint value);

    public static int Run(bool frameless = false)
    {
        var windowClass = new WindowClass
        {
            Size = (uint)Marshal.SizeOf<WindowClass>(), Procedure = Marshal.GetFunctionPointerForDelegate(Callback),
            Instance = GetModuleHandle(null), Background = 6, ClassName = "Chrome_WidgetWin_1"
        };
        if (RegisterClassEx(ref windowClass) == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
        // Electron apps such as Codex keep resize/maximize styles but draw their own title bar.
        uint style = frameless ? 0x00070000u : 0x00CF0000u;
        var hwnd = CreateWindowEx(0, windowClass.ClassName, "ScreenSplit Chromium-style window verification", style,
            200, 200, 500, 350, 0, 0, windowClass.Instance, 0);
        if (hwnd == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
        Native.SetProp(hwnd, "ScreenSplit.Ignore", 1);
        Native.ShowWindow(hwnd, 5); Native.ShowWindow(hwnd, 5);
        int result;
        while ((result = GetMessage(out var message, 0, 0, 0)) > 0)
        {
            TranslateMessage(ref message); DispatchMessage(ref message);
        }
        GC.KeepAlive(Callback);
        return result < 0 ? 1 : 0;
    }
    private static nint WndProc(nint hwnd, uint message, nint wparam, nint lparam)
    {
        if (message == 0x8002) // Test-only window-role changes for eligibility checks.
        {
            SetWindowLongPtr(hwnd, -16, (nint)(wparam.ToInt64() | 0x10000000)); // Keep visible.
            return 0;
        }
        if (message == 0x8001) // Test-only delayed rejection of otherwise successful zone resizes.
        {
            _maximizeBounds = Native.WindowBounds(hwnd);
            _rejectZone = wparam != 0;
            _zoneResizes = 0;
            Native.SetProp(hwnd, "ScreenSplit.Test.ZoneResizes", 0);
            KillTimer(hwnd, 1);
            return 0;
        }
        if (message == 0x0047 && _rejectZone && Native.IsZoomed(hwnd) && !Native.Near(Native.WindowBounds(hwnd), _maximizeBounds))
        {
            // Accept the resize long enough for the manager to observe success, then undo it.
            Native.SetProp(hwnd, "ScreenSplit.Test.ZoneResizes", ++_zoneResizes);
            SetTimer(hwnd, 1, 150, 0);
        }
        if (message == 0x0113 && wparam == 1)
        {
            KillTimer(hwnd, 1);
            var r = _maximizeBounds;
            if (_rejectZone && Native.IsZoomed(hwnd)) Native.SetWindowPos(hwnd, 0, r.X, r.Y, r.Width, r.Height, 0x14);
            return 0;
        }
        if (message == 0x0046 && Native.IsZoomed(hwnd) && !Native.IsIconic(hwnd)) // WM_WINDOWPOSCHANGING
        {
            var position = Marshal.PtrToStructure<WindowPosition>(lparam);
            if ((position.Flags & 3) == 0)
            {
                // During restore the current rectangle can still be the offscreen minimized
                // position. Negotiate against the destination, not that stale position.
                var destination = Native.RECT.From(new(position.X, position.Y, position.Width, position.Height));
                nint monitorHandle = MonitorFromRect(ref destination, 2);
                var monitor = Native.Monitors().FirstOrDefault(m => m.Handle == monitorHandle);
                if (monitor is not null)
                {
                    var outer = Native.WindowBounds(hwnd); var visible = Native.VisibleBounds(hwnd);
                    position.X = monitor.WorkArea.X - (visible.X - outer.X);
                    position.Y = monitor.WorkArea.Y - (visible.Y - outer.Y);
                    position.Width = monitor.WorkArea.Width + outer.Width - visible.Width;
                    position.Height = monitor.WorkArea.Height + outer.Height - visible.Height;
                    Marshal.StructureToPtr(position, lparam, false);
                }
            }
        }
        if (message == 0x0002) { PostQuitMessage(0); return 0; }
        return DefWindowProc(hwnd, message, wparam, lparam);
    }
}
