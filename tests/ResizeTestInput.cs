using System;
using System.Runtime.InteropServices;

namespace ScreenSplit;

internal static class ResizeTestInput
{
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(nint hwnd);
    [DllImport("user32.dll")] public static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] public static extern nint SendMessage(nint hwnd, uint message, nint wparam, nint lparam);
    [DllImport("user32.dll")] private static extern int GetWindowRgn(nint hwnd, nint region);
    [DllImport("gdi32.dll")] private static extern nint CreateRectRgn(int left, int top, int right, int bottom);
    [DllImport("gdi32.dll")] private static extern bool PtInRegion(nint region, int x, int y);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint value);
    [DllImport("user32.dll")] public static extern nint WindowFromPoint(Native.POINT point);
    [DllImport("user32.dll")] public static extern nint GetWindow(nint hwnd, uint command);
    [DllImport("user32.dll")] public static extern bool GetCursorPos(out Native.POINT point);
    [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] private static extern uint SendInput(uint count, Input[] inputs, int size);

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput
    {
        public int X, Y;
        public uint Data, Flags, Time;
        public nint ExtraInfo;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct Input { public uint Type; public MouseInput Mouse; }

    public static nint BorderFor(nint hwnd)
    {
        nint border = 0;
        Native.EnumWindows((candidate, _) =>
        {
            Native.GetWindowThreadProcessId(candidate, out uint pid);
            if (pid == Environment.ProcessId && GetWindow(candidate, 4) == hwnd) border = candidate;
            return true;
        }, 0);
        return border;
    }

    public static void Button(bool down)
    {
        var inputs = new[] { new Input { Mouse = new MouseInput { Flags = down ? 2u : 4u } } };
        if (SendInput(1, inputs, Marshal.SizeOf<Input>()) != 1)
            throw new InvalidOperationException("Could not send resize test mouse input.");
    }

    public static bool Contains(nint hwnd, int x, int y)
    {
        nint region = CreateRectRgn(0, 0, 0, 0);
        try { return GetWindowRgn(hwnd, region) != 0 && PtInRegion(region, x, y); }
        finally { DeleteObject(region); }
    }
}
