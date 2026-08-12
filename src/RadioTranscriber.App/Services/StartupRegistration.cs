// ---------------------------------------------------------------------------
// StartupRegistration.cs
//
// "Start with Windows", via the per-user Run key.
//
// HKCU rather than HKLM deliberately: the machine-wide key needs administrator
// rights, and an app that demands elevation to tick a checkbox is an app people
// stop trusting. This also means the setting follows the user rather than
// applying to everyone who signs in.
//
// Note for Phase 5: a packaged MSIX app should use the StartupTask manifest
// entry instead, which Windows surfaces in Settings > Startup Apps and lets the
// user override. This registry approach is correct for the unpackaged build.
// ---------------------------------------------------------------------------

using Microsoft.Win32;

namespace RadioTranscriber.App.Services;

public static class StartupRegistration
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "RadioTranscriber";

    public static bool IsEnabled()
    {
        if (!OperatingSystem.IsWindows()) return false;

        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(ValueName) is string value && value.Length > 0;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// Adds or removes the startup entry.
    /// </summary>
    /// <returns>True if the change was made.</returns>
    public static bool Set(bool enabled)
    {
        if (!OperatingSystem.IsWindows()) return false;

        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
            if (key is null) return false;

            if (!enabled)
            {
                key.DeleteValue(ValueName, throwOnMissingValue: false);
                return true;
            }

            var exe = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exe)) return false;

            // Quoted because the path can contain spaces, and an unquoted path
            // is the classic way a Run entry silently launches the wrong thing.
            key.SetValue(ValueName, $"\"{exe}\"");
            return true;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
