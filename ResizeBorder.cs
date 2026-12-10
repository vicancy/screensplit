using System;
using System.ComponentModel;
using System.Drawing;
using System.Runtime.InteropServices;
using Forms = System.Windows.Forms;

namespace ScreenSplit;

// Maximized windows have no native resize hit targets. A thin, owned border supplies
// those targets until a drag restores the window and hands sizing back to Windows.
internal sealed class ResizeBorder : Forms.NativeWindow, IDisposable
{
    private readonly Action<int, nint> _beginResize;
    private PixelRect _bounds;
    private int _thickness;
    public nint Owner { get; }

    [DllImport("user32.dll", SetLastError = true)] private static extern bool SetLayeredWindowAttributes(nint hwnd, uint color, byte alpha, uint flags);
    [DllImport("user32.dll", SetLastError = true)] private static extern int SetWindowRgn(nint hwnd, nint region, bool redraw);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(nint hwnd);
    [DllImport("user32.dll")] private static extern nint GetWindow(nint hwnd, uint command);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint value);

    public ResizeBorder(nint owner, Action<int, nint> beginResize)
    {
        Owner = owner; _beginResize = beginResize;
        CreateHandle(new Forms.CreateParams
        {
            Caption = "ScreenSplit resize border", Parent = owner,
            Style = unchecked((int)0x80000000), // WS_POPUP: owned, never a child or topmost window.
            ExStyle = 0x08080080 // WS_EX_NOACTIVATE | WS_EX_LAYERED | WS_EX_TOOLWINDOW.
        });
        // Alpha zero would also make the border transparent to mouse input.
        if (!SetLayeredWindowAttributes(Handle, 0, 1, 2))
        {
            int error = Marshal.GetLastWin32Error();
            DestroyHandle();
            throw new Win32Exception(error);
        }
    }

    public void Update(PixelRect bounds)
    {
        int thickness = Math.Max(4, (int)(6 * GetDpiForWindow(Owner) / 96));
        if (_bounds == bounds && _thickness == thickness) return;
        _bounds = bounds; _thickness = thickness;
        using var region = new Region(new Rectangle(0, 0, bounds.Width, bounds.Height));
        region.Exclude(new Rectangle(thickness, thickness,
            Math.Max(0, bounds.Width - 2 * thickness), Math.Max(0, bounds.Height - 2 * thickness)));
        using var graphics = Graphics.FromHwnd(Handle);
        nint nativeRegion = region.GetHrgn(graphics);
        if (SetWindowRgn(Handle, nativeRegion, false) == 0)
        {
            int error = Marshal.GetLastWin32Error();
            DeleteObject(nativeRegion);
            throw new Win32Exception(error);
        }
        // Sit immediately above the owner, below any unrelated windows covering it.
        nint previous = GetWindow(Owner, 3); // GW_HWNDPREV
        Native.SetWindowPos(Handle, previous == Handle ? 0 : previous,
            bounds.X, bounds.Y, bounds.Width, bounds.Height, previous == Handle ? 0x254u : 0x250u);
    }

    private int HitTest(nint point)
    {
        int x = (short)(point.ToInt64() & 0xffff) - _bounds.X;
        int y = (short)((point.ToInt64() >> 16) & 0xffff) - _bounds.Y;
        bool left = x < _thickness, right = x >= _bounds.Width - _thickness;
        bool top = y < _thickness, bottom = y >= _bounds.Height - _thickness;
        if (top) return left ? 13 : right ? 14 : 12;
        if (bottom) return left ? 16 : right ? 17 : 15;
        return left ? 10 : right ? 11 : 0;
    }

    protected override void WndProc(ref Forms.Message m)
    {
        if (m.Msg == 0x0084) { m.Result = HitTest(m.LParam); return; } // WM_NCHITTEST
        if (m.Msg == 0x0021) { m.Result = 3; return; } // MA_NOACTIVATE
        if (m.Msg == 0x0020) // WM_SETCURSOR
        {
            int hit = (int)(m.LParam.ToInt64() & 0xffff);
            Forms.Cursor.Current = hit switch
            {
                10 or 11 => Forms.Cursors.SizeWE,
                12 or 15 => Forms.Cursors.SizeNS,
                13 or 17 => Forms.Cursors.SizeNWSE,
                14 or 16 => Forms.Cursors.SizeNESW,
                _ => Forms.Cursors.Default
            };
            m.Result = 1; return;
        }
        if (m.Msg == 0x00A1 && (int)m.WParam is >= 10 and <= 17) // WM_NCLBUTTONDOWN
        {
            _beginResize((int)m.WParam, m.LParam);
            m.Result = 0; return;
        }
        base.WndProc(ref m);
    }

    public void Dispose() => DestroyHandle();
}
