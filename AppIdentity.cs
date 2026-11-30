using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Security.Principal;
using Microsoft.Win32;

namespace ScreenSplit;

internal static class AppIdentity
{
    private static readonly string User = WindowsIdentity.GetCurrent().User!.Value;
    public static readonly string Scope = User + "." + Process.GetCurrentProcess().SessionId;
    public static string PipeName => "ScreenSplit." + Scope;
    public static string Name(string purpose) => "Local\\ScreenSplit." + purpose + "." + Scope;
    public static string EditorName(string purpose) => Name($"{purpose}.v{HostProtocol.Version}");
    public static Icon LoadIcon()
    {
        using var stream = typeof(AppIdentity).Assembly.GetManifestResourceStream("ScreenSplit.Assets.ScreenSplit.ico")!;
        using var icon = new Icon(stream, System.Windows.Forms.SystemInformation.SmallIconSize);
        return (Icon)icon.Clone();
    }
    public static void OpenEditor()
    {
        using var process = Process.Start(new ProcessStartInfo(Environment.ProcessPath!)
            { UseShellExecute = false, WindowStyle = ProcessWindowStyle.Hidden });
    }
}

internal static class CrashLog
{
    public static void Write(string component, Exception error)
    {
        try
        {
            Directory.CreateDirectory(SettingsStore.Folder);
            string file = Path.Combine(SettingsStore.Folder, "errors-" + Environment.ProcessId + ".log");
            if (File.Exists(file) && new FileInfo(file).Length > 1024 * 1024) File.Move(file, file + ".previous", true);
            File.AppendAllText(file, $"{DateTimeOffset.Now:O} [{component}] {error}\n\n");
        }
        catch { /* Error reporting must never cause another crash. */ }
    }
}

internal static class StartupRegistration
{
    private const string KeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    public static bool IsEnabled
    {
        get { using var key = Registry.CurrentUser.OpenSubKey(KeyPath); return key?.GetValue("ScreenSplit") is string; }
    }
    public static void SetEnabled(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(KeyPath);
        if (enabled) key.SetValue("ScreenSplit", $"\"{Environment.ProcessPath}\" --background");
        else key.DeleteValue("ScreenSplit", false);
    }
}
