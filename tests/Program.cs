using System;
using System.Linq;
using Forms = System.Windows.Forms;

namespace ScreenSplit;

internal static class TestProgram
{
    [STAThread]
    public static int Main(string[] args)
    {
        Forms.Application.SetHighDpiMode(Forms.HighDpiMode.PerMonitorV2);
        try
        {
            if (args.Contains("--test-chromium-window")) return ChromiumTestWindow.Run(args.Contains("--frameless"));
            if (args.Contains("--test-window")) return SelfTests.RunFixture(args.Contains("--wpf"));
            if (args.Length == 0) return SelfTests.Run();
            if (args.Length == 1 && args[0] == "--core") return SelfTests.Run(coreOnly: true);
            if (args.Length == 1 && args[0] == "--pointer-resize") return SelfTests.Run(pointerResize: true);
            Console.Error.WriteLine("Usage: ScreenSplit.Tests.exe [--core | --pointer-resize (requires an idle desktop)]");
            return 2;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            return 1;
        }
    }
}
