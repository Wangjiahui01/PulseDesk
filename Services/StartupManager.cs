using System.Reflection;
using Microsoft.Win32;

namespace PulseDesk.Services;

public static class StartupManager
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "PulseDesk";

    public static void Apply(bool enabled, bool startMinimized)
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true)
                        ?? Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true);
        if (key == null)
            throw new InvalidOperationException("无法写入当前用户的启动项");

        if (enabled)
            key.SetValue(ValueName, BuildLaunchCommand(startMinimized), RegistryValueKind.String);
        else
            key.DeleteValue(ValueName, throwOnMissingValue: false);
    }

    public static bool IsEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            return key?.GetValue(ValueName) != null;
        }
        catch
        {
            return false;
        }
    }

    private static string BuildLaunchCommand(bool startMinimized)
    {
        var processPath = Environment.ProcessPath ?? string.Empty;
        var fileName = Path.GetFileNameWithoutExtension(processPath);
        if (string.Equals(fileName, "dotnet", StringComparison.OrdinalIgnoreCase))
        {
            var assemblyPath = Assembly.GetEntryAssembly()?.Location ?? string.Empty;
            return $"\"{processPath}\" \"{assemblyPath}\"{(startMinimized ? " --minimized" : string.Empty)}";
        }
        return $"\"{processPath}\"{(startMinimized ? " --minimized" : string.Empty)}";
    }
}
