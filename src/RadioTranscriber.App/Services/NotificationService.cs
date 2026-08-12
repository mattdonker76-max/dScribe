// ---------------------------------------------------------------------------
// NotificationService.cs
//
// Windows toast notifications for high-priority alerts.
//
// The sound already tells you SOMETHING happened; a toast tells you what, which
// is the difference between glancing at the screen and having to go looking.
//
// High priority only. Medium and low fire constantly on real dispatch traffic --
// "fire" alone matches every mention of a fire department -- and a notification
// that appears every few minutes trains the user to dismiss them without
// reading, which destroys the value of the ones that matter.
// ---------------------------------------------------------------------------

using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;
using RadioTranscriber.Core.Alerts;
using RadioTranscriber.Core.Recordings;

namespace RadioTranscriber.App.Services;

public static class NotificationService
{
    private static bool _registered;

    /// <summary>
    /// Registers for notifications and handles clicks on them.
    /// </summary>
    /// <remarks>
    /// Must happen before any notification is shown, and only once. Clicking a
    /// toast brings the window back and goes to Alerts, because a notification
    /// you cannot act on is just an interruption.
    /// </remarks>
    public static void Register()
    {
        if (_registered) return;

        try
        {
            var manager = AppNotificationManager.Default;

            manager.NotificationInvoked += (_, _) =>
            {
                App.Main?.DispatcherQueue.TryEnqueue(() =>
                {
                    App.Main.RestoreFromTray();
                    App.Main.NavigateTo("alerts");
                });
            };

            manager.Register();
            _registered = true;
        }
        catch (Exception)
        {
            // Notifications are unavailable in some environments. Losing them
            // must not stop the app; the alert is still recorded and the sound
            // still plays.
        }
    }

    /// <summary>
    /// Shows a toast for a high-priority alert.
    /// </summary>
    public static void ShowAlert(ProcessedRecording result)
    {
        if (!_registered) return;
        if (result.HighestPriority != AlertPriority.High) return;

        var keywords = string.Join(", ", result.Alerts
            .Where(a => a.Priority == AlertPriority.High)
            .Select(a => a.Keyword)
            .Distinct());

        var where = result.Recording.Metadata.DisplayLabel;

        try
        {
            var notification = new AppNotificationBuilder()
                .AddText($"{keywords} - {where}")
                // Trimmed: a toast that overflows is truncated by Windows
                // anyway, and the full transcript is one click away.
                .AddText(Truncate(result.Text, 180))
                .BuildNotification();

            AppNotificationManager.Default.Show(notification);
        }
        catch (Exception)
        {
            // Same reasoning as Register: never let a notification failure
            // interrupt transcription.
        }
    }

    private static string Truncate(string value, int max) =>
        string.IsNullOrWhiteSpace(value) ? "(no speech detected)"
        : value.Length <= max ? value
        : value[..max] + "...";
}
