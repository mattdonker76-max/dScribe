// ---------------------------------------------------------------------------
// RecentFeedTests.cs
//
// Guards the bug Matt reported on 2026-08-14: the same call rendered four
// times over in the Dashboard's Recent traffic, identical down to the second.
//
// The cause was that the page inserted "the newest row in the database" rather
// than the row it had just transcribed. Those agree only when recordings are
// saved in the order they were recorded -- and on real data 46 of 60
// consecutive saves were out of chronological order, because recorded_at comes
// from the filename while rows are saved as transcription finishes.
// ---------------------------------------------------------------------------

using RadioTranscriber.Core.Alerts;
using RadioTranscriber.Core.Data;
using Xunit;

namespace RadioTranscriber.Core.Tests;

public class RecentFeedTests
{
    private const int FeedLength = 12;
    private static readonly DateTime Noon = new(2026, 8, 14, 12, 0, 0);

    private static StoredTranscription Row(long id, DateTime at)
        => new(
            Id: id,
            FileName: $"{at:yyyyMMdd_HHmmss}System__TO_1_FROM_1.mp3",
            RecordedAt: at,
            SystemName: "System",
            TalkgroupId: 1,
            TalkgroupName: "TG 1",
            Category: null,
            RadioId: 1,
            RadioName: null,
            AudioSeconds: 2,
            Text: "traffic",
            Rough: false,
            HighestPriority: AlertPriority.None);

    /// <summary>Newest first, as the feed is displayed.</summary>
    private static List<StoredTranscription> Feed(params int[] minutesAgo)
        => minutesAgo.Select((m, i) => Row(i + 1, Noon.AddMinutes(-m))).ToList();

    [Fact]
    public void The_newest_call_goes_to_the_top()
    {
        var feed = Feed(1, 2, 3);

        var place = RecentFeed.PlaceFor(feed, Row(99, Noon), FeedLength);

        Assert.Equal(0, place);
    }

    /// <summary>
    /// The bug itself. A call already on screen must not be added again,
    /// however it got there.
    /// </summary>
    [Fact]
    public void A_call_already_in_the_feed_is_refused()
    {
        var feed = Feed(1, 2, 3);

        var place = RecentFeed.PlaceFor(feed, feed[0], FeedLength);

        Assert.Equal(-1, place);
    }

    /// <summary>
    /// What the old code did on every out-of-order save: fetch the top row and
    /// insert it again. Doing that repeatedly is what produced four identical
    /// cards.
    /// </summary>
    [Fact]
    public void Re_inserting_the_top_row_repeatedly_is_refused_every_time()
    {
        var feed = Feed(1, 2, 3);
        var top = feed[0];

        for (var attempt = 0; attempt < 5; attempt++)
        {
            Assert.Equal(-1, RecentFeed.PlaceFor(feed, top, FeedLength));
        }
    }

    /// <summary>
    /// An older call must not be pushed above newer ones. The old code always
    /// inserted at position 0, which would do exactly that whenever a backlog
    /// was being worked through.
    /// </summary>
    [Fact]
    public void An_older_call_goes_below_the_newer_ones()
    {
        var feed = Feed(1, 3, 5);

        // Recorded four minutes ago: newer than the third card, older than the
        // second, so it belongs between them.
        var place = RecentFeed.PlaceFor(feed, Row(99, Noon.AddMinutes(-4)), FeedLength);

        Assert.Equal(2, place);
    }

    [Fact]
    public void A_call_older_than_everything_goes_on_the_end()
    {
        var feed = Feed(1, 2, 3);

        var place = RecentFeed.PlaceFor(feed, Row(99, Noon.AddMinutes(-10)), FeedLength);

        Assert.Equal(3, place);
    }

    [Fact]
    public void The_first_call_goes_into_an_empty_feed()
    {
        Assert.Equal(0, RecentFeed.PlaceFor([], Row(1, Noon), FeedLength));
    }

    /// <summary>
    /// A full feed of newer calls has nowhere to put an older one. It appears
    /// when the feed is next rebuilt rather than being dropped in below the
    /// visible end.
    /// </summary>
    [Fact]
    public void A_full_feed_refuses_a_call_older_than_all_of_it()
    {
        var feed = Feed(Enumerable.Range(1, FeedLength).ToArray());

        var place = RecentFeed.PlaceFor(feed, Row(99, Noon.AddMinutes(-100)), FeedLength);

        Assert.Equal(-1, place);
    }

    [Fact]
    public void A_full_feed_still_accepts_a_newer_call()
    {
        var feed = Feed(Enumerable.Range(1, FeedLength).ToArray());

        var place = RecentFeed.PlaceFor(feed, Row(99, Noon), FeedLength);

        Assert.Equal(0, place);
    }

    /// <summary>
    /// Two calls in the same second happen on busy traffic -- it is why the
    /// recorder appends a version counter to filenames. The second must still
    /// be placed rather than mistaken for the first.
    /// </summary>
    [Fact]
    public void Two_calls_recorded_in_the_same_second_are_both_kept()
    {
        var feed = new List<StoredTranscription> { Row(1, Noon) };

        var place = RecentFeed.PlaceFor(feed, Row(2, Noon), FeedLength);

        Assert.True(place >= 0);
        Assert.NotEqual(-1, place);
    }

    /// <summary>
    /// The real shape of the fault: rows arriving out of chronological order,
    /// as measured on live data. Every one must land somewhere sensible and
    /// none may duplicate.
    /// </summary>
    [Fact]
    public void Out_of_order_arrivals_produce_a_feed_that_is_sorted_and_unique()
    {
        var arrivals = new[] { 4, 6, 1, 9, 2, 8, 3, 7, 5 }
            .Select((m, i) => Row(i + 1, Noon.AddMinutes(-m)))
            .ToList();

        var feed = new List<StoredTranscription>();

        foreach (var row in arrivals)
        {
            var place = RecentFeed.PlaceFor(feed, row, FeedLength);
            if (place >= 0) feed.Insert(place, row);

            while (feed.Count > FeedLength) feed.RemoveAt(feed.Count - 1);
        }

        Assert.Equal(arrivals.Count, feed.Count);
        Assert.Equal(feed.Select(f => f.Id).Distinct().Count(), feed.Count);

        var times = feed.Select(f => f.RecordedAt).ToList();
        Assert.Equal(times.OrderByDescending(t => t), times);
    }
}
