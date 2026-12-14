using Microsoft.Win32;

namespace MTDesk.Host;

public static class Startup
{
    public const string Argument = "--autostart";
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "MTDesk";

    public static void Set(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        if (enabled) key.SetValue(ValueName, $"\"{Environment.ProcessPath}\" {Argument}");
        else key.DeleteValue(ValueName, throwOnMissingValue: false);
    }
}
