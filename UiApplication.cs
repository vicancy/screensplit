using System;
using System.Threading;
using System.Windows;

namespace ScreenSplit;

internal static class UiApplication
{
    public static int Run()
    {
        var backend = new HostConnection();
        var settings = backend.GetSettingsAsync().GetAwaiter().GetResult();
        using var instance = new Mutex(true, AppIdentity.EditorName("Editor"), out bool first);
        using var show = new EventWaitHandle(false, EventResetMode.AutoReset, AppIdentity.EditorName("Show"));
        using var quit = new EventWaitHandle(false, EventResetMode.AutoReset, AppIdentity.EditorName("CloseEditor"));
        if (!first) { show.Set(); return 0; }
        var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
        var window = new MainWindow(settings, backend);
        app.MainWindow = window;
        app.DispatcherUnhandledException += (_, e) =>
        {
            CrashLog.Write("editor", e.Exception);
            e.Handled = true;
            window.CloseForExit();
            app.Shutdown(1);
        };
        var openRegistration = ThreadPool.RegisterWaitForSingleObject(show, (_, _) =>
            app.Dispatcher.BeginInvoke(new Action(window.Open)), null, Timeout.Infinite, false);
        var closeRegistration = ThreadPool.RegisterWaitForSingleObject(quit, (_, _) =>
            app.Dispatcher.BeginInvoke(new Action(window.CloseForExit)), null, Timeout.Infinite, false);
        try { window.Open(); return app.Run(); }
        finally { openRegistration.Unregister(null); closeRegistration.Unregister(null); }
    }
}
