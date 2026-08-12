// ---------------------------------------------------------------------------
// UiHelpers.cs
//
// Small formatting and colour helpers shared by the pages. Kept together so
// the same duration reads the same way on every screen -- inconsistent
// formatting between pages is the sort of thing that makes an app feel
// homemade.
// ---------------------------------------------------------------------------

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using RadioTranscriber.Core.Alerts;

namespace RadioTranscriber.App;

public static class UiHelpers
{
    private static Brush Brush(string key) => (Brush)Application.Current.Resources[key];

    /// <summary>
    /// The colour for a talkgroup category, matching the importer's categories.
    /// </summary>
    public static Brush CategoryBrush(string? category) => category switch
    {
        "Sheriff" => Brush("AccentBrush"),
        "Police" => new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(0xFF, 0x19, 0x9E, 0x70)),
        "Fire" => Brush("AlertHighBrush"),
        "EMS" => new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(0xFF, 0xD5, 0x51, 0x81)),
        "Public Works" => Brush("WarningBrush"),
        "Government" => new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(0xFF, 0x90, 0x85, 0xE9)),
        _ => Brush("TextDimBrush"),
    };

    public static Brush PriorityBrush(AlertPriority priority) => priority switch
    {
        AlertPriority.High => Brush("AlertHighBrush"),
        AlertPriority.Medium => Brush("AlertMediumBrush"),
        AlertPriority.Low => Brush("AlertLowBrush"),
        _ => Brush("TextDimBrush"),
    };

    /// <summary>
    /// Formats a duration for display.
    /// </summary>
    /// <remarks>
    /// Radio traffic is mostly seconds long, so sub-minute durations keep one
    /// decimal ("4.2s") -- rounding a 1.4 second transmission to "1s" loses
    /// information the user is actually comparing.
    /// </remarks>
    public static string Duration(double seconds) => seconds switch
    {
        < 60 => $"{seconds:F1}s",
        < 3600 => $"{(int)(seconds / 60)}m {(int)(seconds % 60)}s",
        _ => $"{(int)(seconds / 3600)}h {(int)(seconds % 3600 / 60)}m",
    };

    /// <summary>
    /// Relative time for recent events, absolute for older ones.
    /// </summary>
    /// <remarks>
    /// "3 minutes ago" is what matters while monitoring; a date is what matters
    /// when reading back through history. The cutoff is a day.
    /// </remarks>
    public static string RelativeTime(DateTime when)
    {
        var elapsed = DateTime.Now - when;

        return elapsed switch
        {
            { TotalSeconds: < 60 } => "just now",
            { TotalMinutes: < 60 } => $"{(int)elapsed.TotalMinutes} min ago",
            { TotalHours: < 24 } => $"{(int)elapsed.TotalHours} hr ago",
            { TotalDays: < 7 } => $"{(int)elapsed.TotalDays} d ago",
            _ => when.ToString("MMM d, yyyy"),
        };
    }

    /// <summary>
    /// What to call a transcription when no talkgroup name is mapped.
    /// </summary>
    public static string DisplayName(string? talkgroupName, int? talkgroupId, string? systemName) =>
        talkgroupName
        ?? (talkgroupId is not null ? $"TG {talkgroupId}" : null)
        ?? systemName
        ?? "Unknown";
}
