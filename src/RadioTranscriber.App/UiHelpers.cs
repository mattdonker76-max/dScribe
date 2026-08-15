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
    /// <remarks>
    /// Every colour comes from Palette.xaml. It used to borrow whatever brush
    /// happened to be the right shade - the accent for Sheriff, the alert red
    /// for Fire - and hardcode raw hex for the rest. Both are traps. The
    /// borrowed ones silently repaint when the brush they borrowed changes,
    /// which is how Sheriff turned copper the moment the accent became the
    /// brand colour, putting the brand somewhere it means something else. The
    /// hardcoded ones simply cannot be found when the palette is edited.
    ///
    /// The values are unchanged: the Category entries in Palette.xaml already
    /// held exactly these colours, unused, since the day they were written.
    /// </remarks>
    public static Brush CategoryBrush(string? category) => category switch
    {
        "Sheriff" => Brush("CategorySheriffBrush"),
        "Police" => Brush("CategoryPoliceBrush"),
        "Fire" => Brush("CategoryFireBrush"),
        "EMS" => Brush("CategoryEmsBrush"),
        "Public Works" => Brush("CategoryPublicWorksBrush"),
        "Government" => Brush("CategoryGovernmentBrush"),
        _ => Brush("CategoryOtherBrush"),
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
