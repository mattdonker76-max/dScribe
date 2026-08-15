// ---------------------------------------------------------------------------
// RecentFeed.cs
//
// Where a newly transcribed call belongs in the Dashboard's "Recent traffic"
// list.
//
// Lives in Core rather than in the page so it can be tested. The bug it exists
// to prevent was invisible in code review and obvious on screen: the same call
// rendered four times over, identical down to the second.
// ---------------------------------------------------------------------------

namespace RadioTranscriber.Core.Data;

public static class RecentFeed
{
    /// <summary>
    /// Where to insert a freshly transcribed call, or -1 if it does not belong.
    /// </summary>
    /// <param name="feed">What is on screen, newest first.</param>
    /// <param name="row">The call that has just been transcribed.</param>
    /// <param name="maxLength">How many cards the feed holds.</param>
    /// <remarks>
    /// The feed is ordered by when a call was <em>recorded</em>, not by when it
    /// finished transcribing, and those differ constantly. recorded_at comes
    /// from the filename while rows are saved as transcription completes, and
    /// several recordings settle in the watched folder at once -- on real data,
    /// 46 of 60 consecutive saves were out of chronological order.
    ///
    /// That is why this returns a position rather than assuming the top. Always
    /// inserting at 0 would push an older call above newer ones in a list that
    /// claims to be most recent first.
    ///
    /// It also refuses a call already on screen. The original code asked the
    /// database for "the newest row" instead of the row it had just processed,
    /// so on any out-of-order save it re-inserted whatever was already at the
    /// top -- once per completed call, for as long as monitoring ran.
    /// </remarks>
    public static int PlaceFor(
        IReadOnlyList<StoredTranscription> feed,
        StoredTranscription row,
        int maxLength)
    {
        if (maxLength <= 0) return -1;

        for (var i = 0; i < feed.Count; i++)
        {
            if (feed[i].Id == row.Id) return -1;
        }

        var index = feed.Count;

        for (var i = 0; i < feed.Count; i++)
        {
            if (feed[i].RecordedAt >= row.RecordedAt) continue;

            index = i;
            break;
        }

        // Older than everything already shown, and there is no room to grow.
        // It will appear the next time the feed is rebuilt.
        return index >= maxLength ? -1 : index;
    }
}
