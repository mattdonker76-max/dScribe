// ---------------------------------------------------------------------------
// CsvReport.cs
//
// CSV export, for anyone who wants the data in a spreadsheet rather than a
// document. Mirrors HtmlReport so the two always describe the same rows.
//
// The escaping here is not boilerplate. Transcripts are machine-generated from
// speech and routinely contain commas, quotation marks and apostrophes; a naive
// join would silently shift every column after the first offending line, and
// the corruption would not be obvious until someone tried to use the data.
// ---------------------------------------------------------------------------

using System.Globalization;
using System.Text;
using RadioTranscriber.Core.Alerts;
using RadioTranscriber.Core.Data;

namespace RadioTranscriber.Core.Export;

public static class CsvReport
{
    /// <summary>
    /// Quotes a field and doubles any embedded quotes.
    /// </summary>
    /// <remarks>
    /// Every field is quoted rather than only the ones that need it. It costs
    /// a few bytes and removes an entire class of "works until it doesn't".
    /// </remarks>
    private static string Field(string? value) =>
        '"' + (value ?? "").Replace("\"", "\"\"") + '"';

    private static string Field(double value) =>
        value.ToString("F2", CultureInfo.InvariantCulture);

    private static string Field(long value) =>
        value.ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// Transcriptions, one row per call.
    /// </summary>
    public static string Transcriptions(IReadOnlyList<StoredTranscription> rows)
    {
        var sb = new StringBuilder();

        sb.AppendLine("recorded_at,talkgroup_id,talkgroup,category,radio_id,unit,"
                      + "audio_seconds,alert_priority,rough,text,filename");

        foreach (var row in rows)
        {
            sb.Append(Field(row.RecordedAt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture))).Append(',')
              .Append(Field(row.TalkgroupId?.ToString(CultureInfo.InvariantCulture))).Append(',')
              .Append(Field(row.TalkgroupName)).Append(',')
              .Append(Field(row.Category)).Append(',')
              .Append(Field(row.RadioId?.ToString(CultureInfo.InvariantCulture))).Append(',')
              .Append(Field(row.RadioName)).Append(',')
              .Append(Field(row.AudioSeconds)).Append(',')
              .Append(Field(row.HighestPriority == AlertPriority.None ? "" : row.HighestPriority.ToString())).Append(',')
              .Append(Field(row.Rough ? "yes" : "no")).Append(',')
              .Append(Field(row.Text)).Append(',')
              .Append(Field(row.FileName))
              .AppendLine();
        }

        return sb.ToString();
    }

    /// <summary>
    /// Alerts, one row per match.
    /// </summary>
    public static string Alerts(IReadOnlyList<TranscriptionRepository.StoredAlert> alerts)
    {
        var sb = new StringBuilder();

        sb.AppendLine("recorded_at,priority,keyword,talkgroup_id,talkgroup,acknowledged,text");

        foreach (var alert in alerts)
        {
            sb.Append(Field(alert.RecordedAt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture))).Append(',')
              .Append(Field(alert.Priority.ToString())).Append(',')
              .Append(Field(alert.Keyword)).Append(',')
              .Append(Field(alert.TalkgroupId?.ToString(CultureInfo.InvariantCulture))).Append(',')
              .Append(Field(alert.TalkgroupName)).Append(',')
              .Append(Field(alert.Acknowledged ? "yes" : "no")).Append(',')
              .Append(Field(alert.Text))
              .AppendLine();
        }

        return sb.ToString();
    }
}
