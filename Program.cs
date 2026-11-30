using System;
using System.Linq;
using System.Runtime.CompilerServices;
using Forms = System.Windows.Forms;

namespace ScreenSplit;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        Forms.Application.SetHighDpiMode(Forms.HighDpiMode.PerMonitorV2);
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            CrashLog.Write("unhandled", e.ExceptionObject as Exception ?? new Exception("Unknown fatal error"));
        try
        {
            if (args.Contains("--background") || args.Contains("--tray")) return BackgroundHost.Run();
            return OpenSettings();
        }
        catch (Exception ex)
        {
            CrashLog.Write("fatal", ex);
            if (!args.Contains("--background") && !args.Contains("--tray"))
                Forms.MessageBox.Show(Localization.Current.Format("StartupError", ex.Message), "ScreenSplit", Forms.MessageBoxButtons.OK, Forms.MessageBoxIcon.Error);
            return 1;
        }
    }
    // Load the WPF editor only in the settings process, never in the background host.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int OpenSettings() => UiApplication.Run();
}
