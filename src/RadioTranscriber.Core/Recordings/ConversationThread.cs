// ---------------------------------------------------------------------------
// ConversationThread.cs
//
// Groups individual transmissions into conversations.
//
// A single radio transmission is rarely meaningful on its own -- "Copy." means
// nothing without the call it answers. Dispatch traffic naturally comes in
// bursts: several units talking about one incident over a minute or two, then
// silence. Grouping by talkgroup and breaking on a gap reconstructs those
// exchanges, which is what makes a transcript readable rather than a list of
// disconnected fragments.
//
// The two-minute rule is carried over from the Python version.
// ---------------------------------------------------------------------------

using RadioTranscriber.Core.Alerts;
using RadioTranscriber.Core.Data;

namespace RadioTranscriber.Core.Recordings;

/// <param name="Transmissions">In chronological order, oldest first.</param>
public sealed record ConversationThread(
    int? TalkgroupId,
    string Label,
    string? Category,
    IReadOnlyList<StoredTranscription> Transmissions)
{
    public DateTime Started => Transmissions[0].RecordedAt;
    public DateTime Ended => Transmissions[^1].RecordedAt;

    /// <summary>Wall-clock span of the exchange, not the sum of audio.</summary>
    public TimeSpan Span => Ended - Started;

    public double TotalAudioSeconds => Transmissions.Sum(t => t.AudioSeconds);

    /// <summary>Distinct radios that took part, ignoring unknown sources.</summary>
    public int ParticipantCount => Transmissions
        .Where(t => t.RadioId is not null)
        .Select(t => t.RadioId!.Value)
        .Distinct()
        .Count();

    /// <summary>The most urgent alert anywhere in the exchange.</summary>
    public AlertPriority HighestPriority => Transmissions.Count == 0
        ? AlertPriority.None
        : Transmissions.Max(t => t.HighestPriority);

    public bool HasAlert => HighestPriority != AlertPriority.None;
}

public static class ConversationGrouping
{
    /// <summary>
    /// The silence that ends a conversation. Carried over from the Python
    /// version, where it was tuned against real dispatch traffic.
    /// </summary>
    public static readonly TimeSpan DefaultGap = TimeSpan.FromMinutes(2);

    /// <summary>
    /// Groups transmissions into conversation threads.
    /// </summary>
    /// <remarks>
    /// Threads are per-talkgroup: two talkgroups active at once are two
    /// separate conversations even though their transmissions interleave in
    /// time. That is why this cannot simply walk the list in time order and
    /// split on gaps -- it has to track the last transmission seen on each
    /// talkgroup independently.
    /// </remarks>
    /// <param name="transcriptions">Any order; sorted internally.</param>
    /// <param name="gap">Silence that ends a thread. Defaults to two minutes.</param>
    public static List<ConversationThread> Group(
        IEnumerable<StoredTranscription> transcriptions,
        TimeSpan? gap = null)
    {
        var maxGap = gap ?? DefaultGap;

        // Oldest first, so each thread reads in the order it was spoken.
        var ordered = transcriptions.OrderBy(t => t.RecordedAt).ToList();
        if (ordered.Count == 0) return [];

        // Keyed by talkgroup. -1 stands in for conventional recordings, which
        // have no talkgroup but still form conversations on their channel.
        var open = new Dictionary<int, List<StoredTranscription>>();
        var finished = new List<List<StoredTranscription>>();

        foreach (var item in ordered)
        {
            var key = item.TalkgroupId ?? -1;

            if (open.TryGetValue(key, out var current))
            {
                if (item.RecordedAt - current[^1].RecordedAt > maxGap)
                {
                    // Too long since the last transmission here: that
                    // conversation is over and this starts a new one.
                    finished.Add(current);
                    open[key] = [item];
                }
                else
                {
                    current.Add(item);
                }
            }
            else
            {
                open[key] = [item];
            }
        }

        finished.AddRange(open.Values);

        return finished
            .Where(t => t.Count > 0)
            .Select(Build)
            // Most recent conversation first, which is what the UI wants.
            .OrderByDescending(t => t.Ended)
            .ToList();
    }

    private static ConversationThread Build(List<StoredTranscription> transmissions)
    {
        var first = transmissions[0];

        // Prefer a mapped talkgroup name; fall back through the id to the
        // system name, so a thread is never labelled with nothing.
        var label = first.TalkgroupName
                    ?? (first.TalkgroupId is not null ? $"TG {first.TalkgroupId}" : null)
                    ?? first.SystemName
                    ?? "Unknown";

        return new ConversationThread(first.TalkgroupId, label, first.Category, transmissions);
    }
}
