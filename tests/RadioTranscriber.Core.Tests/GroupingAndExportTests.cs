// ---------------------------------------------------------------------------
// GroupingAndExportTests.cs
//
// Conversation threading and CSV export. Both are rules that are easy to break
// without anything looking wrong: threads that split in the wrong place still
// render fine, and a CSV with a broken quote still opens -- just with the
// columns shifted from the row where it went wrong onward.
// ---------------------------------------------------------------------------

using RadioTranscriber.Core.Alerts;
using RadioTranscriber.Core.Data;
using RadioTranscriber.Core.Export;
using RadioTranscriber.Core.Recordings;
using Xunit;

namespace RadioTranscriber.Core.Tests;

public class GroupingAndExportTests
{
    private static StoredTranscription Call(
        DateTime at, int talkgroup = 100, string text = "traffic", double seconds = 3)
        => new(
            Id: 0,
            FileName: $"{at:yyyyMMdd_HHmmss}System__TO_{talkgroup}_FROM_1.mp3",
            RecordedAt: at,
            SystemName: "System",
            TalkgroupId: talkgroup,
            TalkgroupName: $"TG {talkgroup}",
            Category: "police",
            RadioId: 1,
            RadioName: null,
            AudioSeconds: seconds,
            Text: text,
            Rough: false,
            HighestPriority: AlertPriority.None);

    private static readonly DateTime Noon = new(2026, 8, 14, 12, 0, 0);

    // -----------------------------------------------------------------------
    // Conversation threading
    // -----------------------------------------------------------------------

    [Fact]
    public void Calls_close_together_form_one_thread()
    {
        var threads = ConversationGrouping.Group(
        [
            Call(Noon),
            Call(Noon.AddSeconds(20)),
            Call(Noon.AddSeconds(45)),
        ]);

        Assert.Single(threads);
        Assert.Equal(3, threads[0].Transmissions.Count);
    }

    /// <summary>
    /// Two minutes of silence ends a conversation. The value came from the
    /// Python version, tuned against real dispatch traffic.
    /// </summary>
    [Fact]
    public void A_gap_longer_than_two_minutes_starts_a_new_thread()
    {
        var threads = ConversationGrouping.Group(
        [
            Call(Noon),
            Call(Noon.AddMinutes(3)),
        ]);

        Assert.Equal(2, threads.Count);
    }

    [Fact]
    public void A_gap_shorter_than_two_minutes_does_not()
    {
        var threads = ConversationGrouping.Group(
        [
            Call(Noon),
            Call(Noon.AddSeconds(110)),
        ]);

        Assert.Single(threads);
    }

    /// <summary>
    /// Different talkgroups are different conversations even when they overlap
    /// in time -- two agencies talking at once is not one exchange.
    /// </summary>
    [Fact]
    public void Different_talkgroups_never_share_a_thread()
    {
        var threads = ConversationGrouping.Group(
        [
            Call(Noon, talkgroup: 100),
            Call(Noon.AddSeconds(5), talkgroup: 200),
            Call(Noon.AddSeconds(10), talkgroup: 100),
        ]);

        Assert.Equal(2, threads.Count);
        Assert.All(threads, t => Assert.All(
            t.Transmissions, x => Assert.Equal(t.TalkgroupId, x.TalkgroupId)));
    }

    [Fact]
    public void Input_order_does_not_matter()
    {
        var jumbled = ConversationGrouping.Group(
        [
            Call(Noon.AddSeconds(45)),
            Call(Noon),
            Call(Noon.AddSeconds(20)),
        ]);

        Assert.Single(jumbled);

        // Oldest first within the thread, whatever order they arrived in.
        var times = jumbled[0].Transmissions.Select(t => t.RecordedAt).ToList();
        Assert.Equal(times.OrderBy(t => t), times);
    }

    [Fact]
    public void Grouping_nothing_returns_nothing()
    {
        Assert.Empty(ConversationGrouping.Group([]));
    }

    [Fact]
    public void The_gap_can_be_overridden()
    {
        var calls = new[] { Call(Noon), Call(Noon.AddSeconds(30)) };

        Assert.Single(ConversationGrouping.Group(calls, TimeSpan.FromMinutes(1)));
        Assert.Equal(2, ConversationGrouping.Group(calls, TimeSpan.FromSeconds(10)).Count);
    }

    // -----------------------------------------------------------------------
    // CSV export
    // -----------------------------------------------------------------------

    /// <summary>
    /// Transcripts are free text from a speech model, so they contain commas
    /// constantly and quotes often enough. An unescaped one shifts every column
    /// after it, and a spreadsheet opens the result without complaint.
    /// </summary>
    [Fact]
    public void A_transcript_containing_a_comma_stays_in_one_field()
    {
        var csv = CsvReport.Transcriptions([Call(Noon, text: "unit 12, respond code 3")]);

        var lines = csv.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(2, lines.Length);                 // header plus one row
        Assert.Contains("\"unit 12, respond code 3\"", csv);
    }

    [Fact]
    public void A_transcript_containing_a_quote_has_it_doubled()
    {
        var csv = CsvReport.Transcriptions([Call(Noon, text: "he said \"stop\" twice")]);

        // The CSV convention: a literal quote inside a quoted field is written
        // twice. Anything else terminates the field early.
        Assert.Contains("\"he said \"\"stop\"\" twice\"", csv);
    }

    [Fact]
    public void A_transcript_containing_a_newline_does_not_become_two_rows()
    {
        var csv = CsvReport.Transcriptions([Call(Noon, text: "first line\nsecond line")]);

        // Still one record: the newline lives inside a quoted field.
        Assert.Contains("\"first line\nsecond line\"", csv);
    }

    [Fact]
    public void Export_of_nothing_still_has_a_header()
    {
        var csv = CsvReport.Transcriptions([]);

        Assert.False(string.IsNullOrWhiteSpace(csv));
    }
}
