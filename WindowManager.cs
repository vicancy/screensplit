using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace ScreenSplit;

public sealed class WindowManager : IDisposable
{
    private readonly SynchronizationContext _context;
    private readonly Native.WinEventDelegate _callback;
    private readonly List<nint> _hooks = new();
    private readonly HashSet<nint> _pending = new();
    private readonly HashSet<nint> _destroyed = new();
    private readonly HashSet<nint> _restored = new();
    private readonly object _pendingLock = new();
    private readonly Dictionary<nint, Assignment> _managed = new();
    private readonly Timer _timer;
    private bool _flushScheduled;
    private AppSettings _settings;
    private List<MonitorInfo> _monitors;
    private volatile bool _disposed;
    private readonly uint _targetProcessId;
    private readonly Func<List<MonitorInfo>> _readMonitors;
    private readonly Func<bool> _resizeButtonDown;
    private nint _resizing;
    private int _resizeGeneration;
    private sealed record Assignment(string MonitorId, string ZoneId, uint ProcessId)
    {
        public PixelRect LastTarget { get; set; }
        public int Attempts { get; set; }
        public ResizeBorder? Border { get; set; }
    }
    public event Action<string>? Notice;
    public IReadOnlyList<MonitorInfo> Monitors => _monitors;

    public WindowManager(AppSettings settings, SynchronizationContext context, uint targetProcessId = 0,
        Func<List<MonitorInfo>>? readMonitors = null, Func<bool>? resizeButtonDown = null)
    {
        _readMonitors = readMonitors ?? Native.Monitors;
        _resizeButtonDown = resizeButtonDown ?? (() => Native.GetAsyncKeyState(1) < 0);
        _settings = settings; _context = context; _monitors = _readMonitors(); _targetProcessId = targetProcessId;
        _callback = OnEvent;
        _timer = new Timer(_ =>
        {
            try { if (!_disposed) _context.Post(_ => { if (!_disposed) Flush(); }, null); }
            catch (InvalidOperationException) when (_disposed) { }
        }, null, Timeout.Infinite, Timeout.Infinite);
        try
        {
            foreach (uint kind in new[] { Native.EVENT_OBJECT_LOCATIONCHANGE, Native.EVENT_OBJECT_DESTROY,
                         Native.EVENT_SYSTEM_FOREGROUND, Native.EVENT_SYSTEM_MOVESIZEEND, Native.EVENT_SYSTEM_MINIMIZEEND })
            {
                // Out-of-context hooks do not inject code into other applications.
                nint hook = Native.SetWinEventHook(kind, kind, 0, _callback, targetProcessId, 0, 2 /* skip own process */);
                if (hook == 0) throw new Win32Exception(Marshal.GetLastWin32Error(), Localization.Current["ErrorWindowHook"]);
                _hooks.Add(hook);
            }
        }
        catch { Dispose(); throw; }
        QueueAll();
    }

    private void OnEvent(nint hook, uint kind, nint hwnd, int idObject, int idChild, uint thread, uint time)
    {
        if (_disposed || hwnd == 0 || idObject != 0 || idChild != 0) return;
        // Coalesce before posting to the UI thread; one callback per notification can
        // otherwise create an unbounded queue during a window-event storm.
        QueueWindow(hwnd, kind);
    }
    private void QueueWindow(nint hwnd, uint kind = 0)
    {
        lock (_pendingLock)
        {
            if (_disposed) return;
            if (kind == Native.EVENT_OBJECT_DESTROY) { _destroyed.Add(hwnd); _pending.Remove(hwnd); _restored.Remove(hwnd); }
            else
            {
                _pending.Add(hwnd);
                if (kind == Native.EVENT_SYSTEM_MINIMIZEEND) _restored.Add(hwnd);
            }
            if (_flushScheduled) return;
            _flushScheduled = true;
            _timer.Change(40, Timeout.Infinite);
        }
    }

    public void Update(AppSettings settings)
    {
        // Reset native maximize bounds before changing layouts, including disabled displays.
        ReleaseWindows();
        _settings = settings;
        _monitors = _readMonitors();
        QueueAll();
    }
    public void RefreshDisplays()
    {
        ReleaseWindows();
        _monitors = _readMonitors();
        QueueAll();
    }
    private void QueueAll()
    {
        if (_disposed || !_settings.Enabled) return;
        Native.EnumWindows((hwnd, _) =>
        {
            Native.GetWindowThreadProcessId(hwnd, out uint pid);
            if ((_targetProcessId == 0 || _targetProcessId == pid) && Native.IsZoomed(hwnd)) QueueWindow(hwnd);
            return true;
        }, 0);
    }
    private void Flush()
    {
        nint[] windows, destroyed, restored;
        lock (_pendingLock)
        {
            if (_disposed) return;
            _flushScheduled = false;
            windows = _pending.ToArray(); _pending.Clear();
            destroyed = _destroyed.ToArray(); _destroyed.Clear();
            restored = _restored.ToArray(); _restored.Clear();
        }
        foreach (nint hwnd in destroyed) RemoveAssignment(hwnd);
        // A new restore gets its own resize budget; location changes alone must not renew it.
        foreach (nint hwnd in restored)
            if (_managed.TryGetValue(hwnd, out var assignment)) assignment.Attempts = 0;
        if (!_settings.Enabled || _disposed) return;
        foreach (nint hwnd in windows) ProcessWindow(hwnd);
        UpdateResizeBorders();
    }
    private void ProcessWindow(nint hwnd)
    {
        if (hwnd == _resizing) return;
        if (!Native.IsWindow(hwnd)) { RemoveAssignment(hwnd); return; }
        // A minimized maximized window retains its assignment for the next restore.
        if (Native.IsIconic(hwnd)) return;
        if (!Native.IsZoomed(hwnd)) { RemoveAssignment(hwnd); return; }
        // Explicit process-scoped verification can manage its fixtures while the regular host ignores them.
        if (!Native.Eligible(hwnd, includeIgnored: _targetProcessId != 0)) return;
        var monitor = _monitors.FirstOrDefault(m => m.Handle == Native.MonitorFromWindow(hwnd, 2));
        if (monitor is null) return;
        var layout = _settings.For(monitor);
        if (!layout.Enabled || layout.Root.IsLeaf) return;
        var zones = LayoutGeometry.Zones(layout.Root, monitor.WorkArea, layout.Gap);
        Native.GetWindowThreadProcessId(hwnd, out uint pid);
        _managed.TryGetValue(hwnd, out var assigned);
        if (assigned is null || assigned.ProcessId != pid || assigned.MonitorId != monitor.StableId || !zones.Any(z => z.Id == assigned.ZoneId))
        {
            var anchor = Native.NormalBounds(hwnd, monitor);
            if (anchor.Overlap(monitor.WorkArea) == 0) anchor = monitor.WorkArea;
            var picked = LayoutGeometry.Pick(zones, anchor);
            assigned?.Border?.Dispose();
            assigned = new(monitor.StableId, picked.Id, pid);
            _managed[hwnd] = assigned;
        }
        var target = zones.First(z => z.Id == assigned.ZoneId).Bounds;
        // A briefly successful resize must not renew the budget: some applications
        // asynchronously undo it, creating a permanent resize / redraw loop.
        if (assigned.LastTarget != target) { assigned.LastTarget = target; assigned.Attempts = 0; }
        if (Native.Near(Native.VisibleBounds(hwnd), target)) return;
        // Respect applications with a larger minimum size or custom resize rules; avoid an event loop.
        if (assigned.Attempts >= 3) return;
        assigned.Attempts++;
        if (!Native.FitVisibleBounds(hwnd, target))
        {
            assigned.Attempts = 3;
            Notice?.Invoke(Localization.Current["NoticeAccessDenied"]);
        }
        else if (assigned.Attempts == 3 && !Native.Near(Native.VisibleBounds(hwnd), target))
            Notice?.Invoke(Localization.Current["NoticeMinimumSize"]);
    }
    private void ReleaseWindows()
    {
        _resizeGeneration++; _resizing = 0;
        foreach (var assignment in _managed.Values) assignment.Border?.Dispose();
        var monitors = _readMonitors();
        foreach (var (hwnd, assignment) in _managed)
        {
            if (!Native.IsWindow(hwnd)) continue;
            Native.GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid != assignment.ProcessId) continue;
            if (Native.IsIconic(hwnd)) { Native.ResetMinimizedMaximize(hwnd); continue; }
            if (!Native.IsZoomed(hwnd)) continue;
            var monitor = monitors.FirstOrDefault(m => m.Handle == Native.MonitorFromWindow(hwnd, 2));
            if (monitor is not null) Native.FitVisibleBounds(hwnd, monitor.WorkArea);
        }
        _managed.Clear();
    }
    private void RemoveAssignment(nint hwnd)
    {
        if (_managed.Remove(hwnd, out var assignment)) assignment.Border?.Dispose();
    }
    private void UpdateResizeBorders()
    {
        foreach (var (hwnd, assignment) in _managed)
        {
            bool available = hwnd != _resizing && Native.IsZoomed(hwnd) && !Native.IsIconic(hwnd) &&
                Native.Eligible(hwnd, includeIgnored: _targetProcessId != 0) &&
                Native.Near(Native.VisibleBounds(hwnd), assignment.LastTarget);
            if (!available) { assignment.Border?.Dispose(); assignment.Border = null; continue; }
            try
            {
                assignment.Border ??= new ResizeBorder(hwnd,
                    (hit, point) => _context.Post(_ => BeginResize(hwnd, hit, point), null));
                assignment.Border.Update(Native.VisibleBounds(hwnd));
            }
            catch (Win32Exception)
            {
                // The owner may close while its border is being created.
                assignment.Border?.Dispose(); assignment.Border = null;
                Notice?.Invoke(Localization.Current["NoticeAccessDenied"]);
            }
        }
    }
    private async void BeginResize(nint hwnd, int hit, nint point)
    {
        if (_disposed || !_managed.TryGetValue(hwnd, out var assignment) || !Native.IsZoomed(hwnd)) return;
        var monitor = _monitors.FirstOrDefault(m => m.Handle == Native.MonitorFromWindow(hwnd, 2));
        if (monitor is null) return;
        var bounds = Native.VisibleBounds(hwnd);
        int generation = ++_resizeGeneration;
        _resizing = hwnd;
        assignment.Border?.Dispose(); assignment.Border = null;
        bool Current()
        {
            Native.GetWindowThreadProcessId(hwnd, out uint pid);
            return !_disposed && generation == _resizeGeneration && pid == assignment.ProcessId;
        }
        try
        {
            if (!Native.RestoreForResize(hwnd, bounds, monitor)) return;
            // The target can run on another UI thread or be unresponsive. Never block the host.
            for (int i = 0; i < 50 && Current() && Native.IsZoomed(hwnd); i++) await Task.Delay(10);
            if (!Current() || Native.IsZoomed(hwnd) || Native.IsIconic(hwnd)) return;
            RemoveAssignment(hwnd);
            // Restoring changes the invisible DWM frame, so fit using the restored borders.
            if (!Native.FitVisibleBounds(hwnd, bounds)) return;
            for (int i = 0; i < 50 && Current() && !Native.Near(Native.VisibleBounds(hwnd), bounds); i++) await Task.Delay(10);
            if (!Current() || !Native.Near(Native.VisibleBounds(hwnd), bounds) || !_resizeButtonDown()) return;
            int edge = hit switch { 10 => 1, 11 => 2, 12 => 3, 13 => 4, 14 => 5, 15 => 6, 16 => 7, _ => 8 };
            Native.PostMessage(hwnd, 0x0112, 0xF000 | edge, point); // SC_SIZE: native resizing respects app minimum sizes.
        }
        finally
        {
            if (generation == _resizeGeneration) { _resizing = 0; QueueWindow(hwnd); }
        }
    }
    public void Dispose()
    {
        lock (_pendingLock)
        {
            if (_disposed) return;
            _disposed = true;
            _timer.Dispose();
            _pending.Clear(); _destroyed.Clear(); _restored.Clear();
        }
        foreach (var hook in _hooks) Native.UnhookWinEvent(hook);
        _hooks.Clear();
        ReleaseWindows();
        GC.KeepAlive(_callback);
    }
}
