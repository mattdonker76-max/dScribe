// ---------------------------------------------------------------------------
// StartupRegistration.cs
//
// "Start with Windows", by whichever mechanism suits how the app was installed.
//
// Packaged (MSIX) builds use a StartupTask declared in the manifest. That is
// the correct mechanism for a packaged app: it appears in Windows Settings >
// Apps > Startup where the user can see and disable it, and it is removed
// cleanly when the app is uninstalled. A registry Run key written by a
// packaged app would be left behind on uninstall.
//
// Unpackaged builds fall back to the per-user Run key. HKCU rather than HKLM
// deliberately: the machine-wide key needs administrator rights, and an app
// that demands elevation to tick a checkbox is an app people stop trusting.
//
// One behaviour worth knowing: Windows can VETO a StartupTask. If the user has
// disabled it in Settings, the app cannot turn it back on in code -- by design,
// so software cannot override a user's decision. Set() reports that honestly
// rather than pretending it succeeded.
// ---------------------------------------------------------------------------

using Microsoft.Win32;
using Windows.ApplicationModel;

namespace RadioTranscriber.App.Services;

public static class StartupRegistration
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "RadioTranscriber";

    /// <summary>Must match the TaskId in Package.appxmanifest.</summary>
    private const string TaskId = "RadioTranscriberStartup";

    /// <summary>
    /// Whether this build is running with package identity.
    /// </summary>
    /// <remarks>
    /// Probing by catching the exception is the pragmatic test: the packaged
    /// APIs throw rather than returning null when there is no identity, and
    /// there is no cheap "am I packaged" property that works in both cases.
    /// </remarks>
    private static bool IsPackaged
    {
        get
        {
            try
            {
                return Package.Current is not null;
            }
            catch (Exception)
            {
                return false;
            }
        }
    }

    public static bool IsEnabled() => IsPackaged ? IsStartupTaskEnabled() : IsRunKeySet();

    private static bool IsStartupTaskEnabled()
    {
        try
        {
            var task = StartupTask.GetAsync(TaskId).AsTask().GetAwaiter().GetResult();
            return task.State is StartupTaskState.Enabled or StartupTaskState.EnabledByPolicy;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static bool IsRunKeySet()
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
    public static bool Set(bool enabled) => IsPackaged ? SetStartupTask(enabled) : SetRunKey(enabled);

    /// <summary>
    /// Enables or disables the manifest StartupTask.
    /// </summary>
    /// <remarks>
    /// Returns false when Windows refuses. DisabledByUser means the user turned
    /// it off in Settings and only they can turn it back on; DisabledByPolicy
    /// means an administrator has forbidden it. Reporting failure lets the
    /// checkbox show the truth instead of a state the system will not honour.
    /// </remarks>
    private static bool SetStartupTask(bool enabled)
    {
        try
        {
            var task = StartupTask.GetAsync(TaskId).AsTask().GetAwaiter().GetResult();

            if (!enabled)
            {
                task.Disable();
                return true;
            }

            var state = task.RequestEnableAsync().AsTask().GetAwaiter().GetResult();
            return state is StartupTaskState.Enabled or StartupTaskState.EnabledByPolicy;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static bool SetRunKey(bool enabled)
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
