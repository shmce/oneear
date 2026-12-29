using Microsoft.Win32;

namespace OneEar;

/// <summary>Controls whether Windows opens OneEar when the current user signs in.</summary>
internal static class StartupRegistration
{
    public const string BackgroundArgument = "--background";

    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "OneEar";

    public static bool IsEnabled
    {
        get
        {
            using RegistryKey? runKey = Registry.CurrentUser.OpenSubKey(RunKeyPath);
            return runKey?.GetValue(ValueName) != null;
        }
    }

    /// <summary>Turning this on also records where OneEar.exe is now, in case it was moved.</summary>
    public static void Set(bool isEnabled)
    {
        using RegistryKey runKey = Registry.CurrentUser.CreateSubKey(RunKeyPath);

        if (isEnabled)
        {
            runKey.SetValue(ValueName, $"\"{Environment.ProcessPath}\" {BackgroundArgument}");
        }
        else
        {
            runKey.DeleteValue(ValueName, throwOnMissingValue: false);
        }
    }
}
