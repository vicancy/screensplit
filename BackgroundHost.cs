using System;
using System.Threading;
using System.Threading.Tasks;
using Forms = System.Windows.Forms;

namespace ScreenSplit;

internal sealed class BackgroundHost : Forms.ApplicationContext
{
    private readonly WindowManager _manager;
    private readonly SettingsService _settings;
    private readonly HostServer _server;
    private readonly Forms.NotifyIcon _tray;
    private readonly System.Drawing.Icon _icon;
    private readonly DisplayWindow _displayWindow;
    private readonly Forms.ToolStripMenuItem _pause;
    private readonly Forms.ToolStripMenuItem _openSettings;
    private readonly Forms.ToolStripMenuItem _exit;
    private DateTime _lastNotice;
    private bool _disposed;

    public static int Run()
    {
        using var instance = new Mutex(true, AppIdentity.Name("Background"), out bool first);
        if (!first) return 0;
        Forms.Application.SetUnhandledExceptionMode(Forms.UnhandledExceptionMode.ThrowException);
        var context = new Forms.WindowsFormsSynchronizationContext();
        SynchronizationContext.SetSynchronizationContext(context);
        using var host = new BackgroundHost(context);
        Forms.Application.Run(host);
        return 0;
    }
    private BackgroundHost(SynchronizationContext context)
    {
        var store = new SettingsStore();
        var saved = store.Load(out string? warning);
        Localization.Current.SetLanguage(saved.Language);
        _manager = new WindowManager(saved, context);
        _settings = new SettingsService(saved, store, _manager.Update);
        _icon = AppIdentity.LoadIcon();
        _tray = new Forms.NotifyIcon { Icon = _icon, Visible = true };
        var menu = new Forms.ContextMenuStrip();
        _openSettings = new Forms.ToolStripMenuItem();
        _openSettings.Click += (_, _) => AppIdentity.OpenEditor();
        menu.Items.Add(_openSettings);
        _pause = new Forms.ToolStripMenuItem();
        _pause.Click += async (_, _) =>
        {
            try { await _settings.SetEnabledAsync(!_settings.Current.Enabled); }
            catch (Exception ex) { CrashLog.Write("settings", ex); ShowNotice(ex.Message); }
        };
        menu.Items.Add(_pause); menu.Items.Add(new Forms.ToolStripSeparator());
        _exit = new Forms.ToolStripMenuItem();
        _exit.Click += (_, _) => ExitThread();
        menu.Items.Add(_exit);
        _tray.ContextMenuStrip = menu;
        _tray.DoubleClick += (_, _) => AppIdentity.OpenEditor();
        _settings.Changed += UpdateTray;
        _manager.Notice += ShowNotice;
        _displayWindow = new DisplayWindow(_manager.RefreshDisplays, ExitThread);
        _server = new HostServer(context, HandleRequest);
        _server.ShutdownRequested += ExitThread;
        UpdateTray();
        if (warning is not null) ShowNotice(warning);
    }
    private async Task<HostResponse> HandleRequest(HostRequest request) => request.Command switch
    {
        "status" or "shutdown" => new(true, _settings.Current.Clone()),
        "enabled" => new(true, await _settings.SetEnabledAsync(request.Enabled)),
        "language" when request.Language is not null => new(true, await _settings.SetLanguageAsync(request.Language)),
        "layouts" when request.Layouts is not null => new(true, await _settings.SaveLayoutsAsync(request.Layouts)),
        _ => new(false, Error: Localization.Current["ErrorUnsupportedCommand"])
    };
    private void UpdateTray()
    {
        Localization.Current.SetLanguage(_settings.Current.Language);
        _openSettings.Text = Localization.Current["TrayOpenSettings"];
        _exit.Text = Localization.Current["TrayExit"];
        _pause.Text = Localization.Current[_settings.Current.Enabled ? "TrayPause" : "TrayEnable"];
        _tray.Text = Localization.Current[_settings.Current.Enabled ? "TrayRunning" : "TrayPaused"];
    }
    private void ShowNotice(string message)
    {
        if (DateTime.UtcNow - _lastNotice < TimeSpan.FromSeconds(20)) return;
        _lastNotice = DateTime.UtcNow;
        _tray.ShowBalloonTip(5000, "ScreenSplit", message, Forms.ToolTipIcon.Info);
    }
    protected override void ExitThreadCore()
    {
        try { using var quit = EventWaitHandle.OpenExisting(AppIdentity.EditorName("CloseEditor")); quit.Set(); }
        catch (WaitHandleCannotBeOpenedException) { }
        Dispose();
        base.ExitThreadCore();
    }
    protected override void Dispose(bool disposing)
    {
        if (disposing && !_disposed)
        {
            _disposed = true;
            _server.Dispose(); _displayWindow.Dispose(); _manager.Dispose();
            _tray.Visible = false; _tray.ContextMenuStrip?.Dispose(); _tray.Dispose(); _icon.Dispose();
        }
        base.Dispose(disposing);
    }
    private sealed class DisplayWindow : Forms.NativeWindow, IDisposable
    {
        private readonly Forms.Timer _debounce = new() { Interval = 700 };
        private readonly Action _exit;
        public DisplayWindow(Action refresh, Action exit)
        {
            _exit = exit;
            _debounce.Tick += (_, _) => { _debounce.Stop(); refresh(); };
            CreateHandle(new Forms.CreateParams { Caption = "ScreenSplit background events" });
        }
        protected override void WndProc(ref Forms.Message m)
        {
            if (m.Msg is 0x007E or 0x001A) { _debounce.Stop(); _debounce.Start(); }
            if (m.Msg == 0x0011) { m.Result = 1; return; }
            if (m.Msg == 0x0016 && m.WParam != 0) { _exit(); return; }
            base.WndProc(ref m);
        }
        public void Dispose() { _debounce.Dispose(); DestroyHandle(); }
    }
}
