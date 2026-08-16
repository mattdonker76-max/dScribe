// ---------------------------------------------------------------------------
// HtmlReport.cs
//
// Self-contained HTML reports: the traffic digest, the alert log, and the
// statistics summary.
//
// Design decisions worth stating, because they are not arbitrary:
//
//   * Everything is inline. No external CSS, no fonts, no scripts. The output
//     is one file that survives being emailed, copied to a USB stick, or
//     opened years later. A report that needs a network to render is not a
//     record.
//   * Light theme, not the app's dark one. These get printed and pasted into
//     other documents; dark backgrounds waste toner and read badly on paper.
//   * Print rules are included so a conversation is not split across a page
//     break mid-exchange.
// ---------------------------------------------------------------------------

using System.Globalization;
using System.Text;
using RadioTranscriber.Core.Alerts;
using RadioTranscriber.Core.Data;
using RadioTranscriber.Core.Recordings;

namespace RadioTranscriber.Core.Export;

public static class HtmlReport
{
    /// <summary>
    /// Shared stylesheet: the DCW brand, adapting to the reader's theme.
    /// </summary>
    /// <remarks>
    /// The reports are the one place the brand exists as type, now that the
    /// app itself uses the system font, and they are the artefact that goes to
    /// other people - so Tektur and Outfit are embedded as subset WOFF2 data
    /// URIs (about 38 KB per export) rather than fetched, and a digest opened
    /// offline or archived for years renders identically. Nothing here loads
    /// from the network.
    ///
    /// One file serves both themes. prefers-color-scheme picks light or dark
    /// from the reader's system, so there is no variant to choose and no way
    /// to send someone the wrong one. Print forces light regardless: a dark
    /// page sent to a printer wastes toner and reads badly.
    ///
    /// Every colour is a palette value, not hand-picked hex. Dark is the app's
    /// Palette.xaml verbatim; light is the ReportLight block of the same file,
    /// taken from the website's light theme. HtmlReportPaletteTests parses
    /// that file and fails if these values drift from it - the category
    /// colours once drifted from their palette entries exactly that way.
    ///
    /// The alert colours are shared by both schemes deliberately: they are
    /// domain signal, the same red the app itself uses for urgent.
    /// </remarks>
    private static readonly string Css = $$$"""
        @font-face{font-family:'Tektur';font-weight:400;src:url(data:font/woff2;base64,{{{ReportFonts.TekturRegular}}}) format('woff2')}
        @font-face{font-family:'Outfit';font-weight:400;src:url(data:font/woff2;base64,{{{ReportFonts.OutfitRegular}}}) format('woff2')}
        @font-face{font-family:'Outfit';font-weight:700;src:url(data:font/woff2;base64,{{{ReportFonts.OutfitBold}}}) format('woff2')}
        :root{
          --bg:#FFFFFF;--panel:#F6F6F6;--inset:#EDEDED;--ink:#0A0A0A;--text:#333333;
          --muted:#666666;--line:#DCDCDC;--accent:#003594;
          --alert-high:#E66767;--alert-medium:#C98500;--alert-low:#4FB3C9}
        @media (prefers-color-scheme:dark){:root{
          --bg:#000000;--panel:#141414;--inset:#0C0C0C;--ink:#FFFFFF;--text:#C9C9C9;
          --muted:#888888;--line:#2A2A2A;--accent:#C08449}}
        body{font-family:'Outfit','Segoe UI',Arial,sans-serif;margin:36px;background:var(--bg);color:var(--text);max-width:1000px}
        h1,h2{font-family:'Tektur','Segoe UI',Arial,sans-serif;letter-spacing:.05em;color:var(--ink)}
        h1{font-size:22px;border-bottom:2px solid var(--ink);padding-bottom:6px;margin-bottom:4px}
        h2{font-size:15px;margin:26px 0 8px;border-bottom:1px solid var(--line);padding-bottom:4px}
        .sub{color:var(--muted);font-size:12px;margin:0 0 18px}
        .stats{display:flex;flex-wrap:wrap;gap:26px;font-size:13px;margin:16px 0 4px;color:var(--muted)}
        .stats b{display:block;font-size:20px;color:var(--ink);line-height:1.2}
        .stats .al b{color:var(--alert-high)}
        table{border-collapse:collapse;width:100%}
        td,th{padding:4px 14px 4px 0;font-size:13px;border-bottom:1px solid var(--line);text-align:left}
        th{color:var(--muted);font-weight:600;font-size:12px}
        td.n,th.n{text-align:right;color:var(--muted)}
        .bar{background:var(--inset);height:9px;overflow:hidden;min-width:120px}
        .bar span{display:block;height:100%;background:var(--accent)}
        .thread{margin:12px 0;padding:10px 14px;border:1px solid var(--line);page-break-inside:avoid}
        .th-h{font-weight:700;font-size:14px;margin-bottom:6px;color:var(--ink)}
        .th-h .meta{font-weight:400;color:var(--muted);font-size:12px}
        .call{font-size:13px;padding:2px 0;line-height:1.5}
        .call .t{color:var(--muted);font-size:11px;margin-right:10px}
        .call .u{font-weight:700;color:var(--accent);margin-right:8px}
        .code{color:var(--muted);font-size:11px;font-style:italic;margin-left:6px}
        .alert{color:var(--alert-high);font-weight:700}
        .pri{display:inline-block;padding:1px 7px;color:#fff;font-size:10px;font-weight:700;margin-right:8px}
        .pri.high{background:var(--alert-high)}.pri.medium{background:var(--alert-medium)}.pri.low{background:var(--alert-low)}
        .quote{background:var(--panel);padding:7px 10px;margin:4px 0 0;font-size:13px}
        .foot{color:var(--muted);font-size:11px;margin-top:30px;border-top:1px solid var(--line);padding-top:10px}
        @media print{
          :root{--bg:#FFFFFF;--panel:#F6F6F6;--inset:#EDEDED;--ink:#0A0A0A;--text:#333333;
                --muted:#666666;--line:#DCDCDC;--accent:#003594}
          body{margin:12px}}
        """;

    /// <summary>
    /// Wraps report content in the document shell.
    /// </summary>
    private static string Document(string title, string subtitle, string body) => $"""
        <!DOCTYPE html>
        <html lang="en"><head><meta charset="utf-8">
        <title>{Escape(title)}</title>
        <style>{Css}</style>
        </head><body>
        <h1>{Escape(title)}</h1>
        <p class="sub">{Escape(subtitle)}</p>
        {body}
        <p class="foot">Generated by dScribe on {DateTime.Now:d MMMM yyyy, HH:mm}</p>
        </body></html>
        """;

    /// <summary>
    /// HTML-escapes text. Transcripts are speech transcribed by a machine and
    /// can contain anything, so nothing goes into the document unescaped.
    /// </summary>
    private static string Escape(string? value) => (value ?? "")
        .Replace("&", "&amp;")
        .Replace("<", "&lt;")
        .Replace(">", "&gt;")
        .Replace("\"", "&quot;");

    private static string Stat(string label, string value, bool alert = false) =>
        $"<span class=\"{(alert ? "al" : "")}\"><b>{Escape(value)}</b>{Escape(label)}</span>";

    // -----------------------------------------------------------------------
    // Traffic digest
    // -----------------------------------------------------------------------

    /// <summary>
    /// The conversation digest: what was said, grouped into exchanges.
    /// </summary>
    /// <remarks>
    /// Conversations run oldest first, unlike the app's newest-first lists. A
    /// digest is read like a document from the top, and an exchange only makes
    /// sense forwards.
    /// </remarks>
    public static string TrafficDigest(
        IReadOnlyList<StoredTranscription> transcriptions,
        string subtitle,
        RadioCodeBook? codes = null)
    {
        var threads = ConversationGrouping.Group(transcriptions);
        var body = new StringBuilder();

        var totalAudio = transcriptions.Sum(t => t.AudioSeconds);
        var alertCount = transcriptions.Count(t => t.HighestPriority != AlertPriority.None);
        var units = transcriptions.Where(t => t.RadioId is not null).Select(t => t.RadioId!.Value).Distinct().Count();

        body.Append("<div class=\"stats\">")
            .Append(Stat("calls", $"{transcriptions.Count:N0}"))
            .Append(Stat("minutes of audio", $"{totalAudio / 60:N0}"))
            .Append(Stat("conversations", $"{threads.Count:N0}"))
            .Append(Stat("units heard", $"{units:N0}"))
            .Append(Stat("alerts", $"{alertCount:N0}", alert: true))
            .Append("</div>");

        // Busiest talkgroups, so the reader sees the shape before the detail.
        var busiest = transcriptions
            .Where(t => t.TalkgroupId is not null)
            .GroupBy(t => t.TalkgroupName ?? $"TG {t.TalkgroupId}")
            .OrderByDescending(g => g.Count())
            .Take(10)
            .ToList();

        if (busiest.Count > 0)
        {
            body.Append("<h2>Busiest talkgroups</h2><table>");
            foreach (var g in busiest)
            {
                body.Append($"<tr><td>{Escape(g.Key)}</td><td class=\"n\">{g.Count():N0}</td></tr>");
            }
            body.Append("</table>");
        }

        body.Append("<h2>Traffic</h2>");

        if (threads.Count == 0)
        {
            body.Append("<p class=\"sub\">No traffic in this period.</p>");
        }

        foreach (var thread in threads.OrderBy(t => t.Started))
        {
            var count = thread.Transmissions.Count;
            body.Append("<div class=\"thread\"><div class=\"th-h\">")
                .Append(Escape(thread.Label))
                .Append("<span class=\"meta\"> &middot; ")
                .Append(Escape(thread.Category ?? "uncategorised"))
                .Append(" &middot; ")
                .Append(thread.Started.ToString("d MMM HH:mm:ss", CultureInfo.InvariantCulture))
                .Append(" &middot; ")
                .Append(count == 1 ? "1 call" : $"{count} calls")
                .Append("</span></div>");

            foreach (var item in thread.Transmissions)
            {
                var unit = item.RadioName ?? (item.RadioId is null ? "unknown" : $"Unit {item.RadioId}");
                var mark = item.HighestPriority != AlertPriority.None ? " <span class=\"alert\">&#9650;</span>" : "";

                // Radio codes glossed inline, the same as in the app.
                var gloss = "";
                if (codes is not null && !codes.IsEmpty)
                {
                    var found = codes.FindInText(item.Text);
                    if (found.Count > 0)
                    {
                        gloss = " <span class=\"code\">(" +
                                string.Join("; ", found.Select(c => Escape($"{c.Code} = {c.Meaning}"))) +
                                ")</span>";
                    }
                }

                body.Append("<div class=\"call\"><span class=\"t\">")
                    .Append(item.RecordedAt.ToString("HH:mm:ss", CultureInfo.InvariantCulture))
                    .Append("</span><span class=\"u\">").Append(Escape(unit)).Append("</span>")
                    .Append(Escape(string.IsNullOrWhiteSpace(item.Text) ? "(no speech detected)" : item.Text))
                    .Append(mark).Append(gloss).Append("</div>");
            }

            body.Append("</div>");
        }

        return Document("Radio Traffic Digest", subtitle, body.ToString());
    }

    // -----------------------------------------------------------------------
    // Alerts
    // -----------------------------------------------------------------------

    public static string AlertLog(IReadOnlyList<TranscriptionRepository.StoredAlert> alerts, string subtitle)
    {
        var body = new StringBuilder();

        var high = alerts.Count(a => a.Priority == AlertPriority.High);
        var medium = alerts.Count(a => a.Priority == AlertPriority.Medium);
        var low = alerts.Count(a => a.Priority == AlertPriority.Low);
        var unacknowledged = alerts.Count(a => !a.Acknowledged);

        body.Append("<div class=\"stats\">")
            .Append(Stat("total", $"{alerts.Count:N0}"))
            .Append(Stat("high", $"{high:N0}", alert: true))
            .Append(Stat("medium", $"{medium:N0}"))
            .Append(Stat("low", $"{low:N0}"))
            .Append(Stat("unacknowledged", $"{unacknowledged:N0}"))
            .Append("</div>");

        // Which keywords are actually firing. This is the number that tells a
        // user their keyword list needs tuning.
        var byKeyword = alerts.GroupBy(a => a.Keyword)
            .OrderByDescending(g => g.Count())
            .ToList();

        if (byKeyword.Count > 0)
        {
            body.Append("<h2>By keyword</h2><table><tr><th>Keyword</th><th>Priority</th><th class=\"n\">Times</th></tr>");
            foreach (var g in byKeyword)
            {
                body.Append($"<tr><td>{Escape(g.Key)}</td><td>{g.First().Priority}</td>")
                    .Append($"<td class=\"n\">{g.Count():N0}</td></tr>");
            }
            body.Append("</table>");
        }

        body.Append("<h2>Alerts</h2>");

        if (alerts.Count == 0) body.Append("<p class=\"sub\">No alerts in this period.</p>");

        foreach (var alert in alerts)
        {
            var priority = alert.Priority.ToString().ToLowerInvariant();
            var where = alert.TalkgroupName ?? (alert.TalkgroupId is null ? "" : $"TG {alert.TalkgroupId}");

            body.Append("<div class=\"thread\"><div class=\"th-h\">")
                .Append($"<span class=\"pri {priority}\">{alert.Priority.ToString().ToUpperInvariant()}</span>")
                .Append(Escape($"“{alert.Keyword}”"))
                .Append("<span class=\"meta\"> &middot; ").Append(Escape(where))
                .Append(" &middot; ").Append(alert.RecordedAt.ToString("d MMM yyyy HH:mm:ss", CultureInfo.InvariantCulture))
                .Append(alert.Acknowledged ? " &middot; acknowledged" : "")
                .Append("</span></div>")
                .Append("<div class=\"quote\">").Append(Escape(alert.Text)).Append("</div></div>");
        }

        return Document("Alert Log", subtitle, body.ToString());
    }

    // -----------------------------------------------------------------------
    // Statistics
    // -----------------------------------------------------------------------

    public static string Statistics(
        TranscriptionRepository.Totals totals,
        IReadOnlyList<(int TalkgroupId, string? Name, long Calls, double Seconds)> talkgroups,
        IReadOnlyList<(string Category, long Calls)> categories,
        IReadOnlyList<(int Hour, long Calls)> hourly,
        string subtitle)
    {
        var body = new StringBuilder();

        body.Append("<div class=\"stats\">")
            .Append(Stat("calls", $"{totals.Transcriptions:N0}"))
            .Append(Stat("hours of audio", $"{totals.AudioSeconds / 3600:N1}"))
            .Append(Stat("alerts", $"{totals.Alerts:N0}", alert: true))
            .Append(Stat("talkgroups", $"{totals.Talkgroups:N0}"))
            .Append(Stat("units heard", $"{totals.Radios:N0}"))
            .Append("</div>");

        body.Append(BarTable("Busiest talkgroups", "Talkgroup",
            talkgroups.Select(t => (t.Name ?? $"TG {t.TalkgroupId}", t.Calls)).ToList()));

        body.Append(BarTable("By category", "Category", categories.ToList()));

        // All 24 hours, including the quiet ones: the shape of the day is the
        // point, and skipping empty hours would distort it.
        var byHour = hourly.ToDictionary(h => h.Hour, h => h.Calls);
        var hours = Enumerable.Range(0, 24)
            .Select(h => ($"{h:00}:00", byHour.GetValueOrDefault(h, 0L)))
            .ToList();

        body.Append(BarTable("Traffic by hour of day", "Hour", hours));

        return Document("Statistics", subtitle, body.ToString());
    }

    /// <summary>
    /// A labelled table with proportional bars.
    /// </summary>
    private static string BarTable(string heading, string columnLabel, List<(string Label, long Value)> rows)
    {
        if (rows.Count == 0) return "";

        var max = rows.Max(r => r.Value);
        var sb = new StringBuilder();

        sb.Append($"<h2>{Escape(heading)}</h2><table>")
          .Append($"<tr><th>{Escape(columnLabel)}</th><th></th><th class=\"n\">Calls</th></tr>");

        foreach (var (label, value) in rows)
        {
            // Guard against divide-by-zero when every row is zero.
            var percent = max > 0 ? value * 100.0 / max : 0;

            sb.Append("<tr><td>").Append(Escape(label)).Append("</td>")
              .Append($"<td><div class=\"bar\"><span style=\"width:{percent:F1}%\"></span></div></td>")
              .Append($"<td class=\"n\">{value:N0}</td></tr>");
        }

        return sb.Append("</table>").ToString();
    }

    // -----------------------------------------------------------------------
    // Radio codes
    // -----------------------------------------------------------------------

    public static string RadioCodes(RadioCodeBook book)
    {
        var body = new StringBuilder();

        foreach (var (category, codes) in book.Categories)
        {
            body.Append($"<h2>{Escape(category)}</h2><table>");
            foreach (var code in codes)
            {
                body.Append($"<tr><td style=\"width:130px;font-weight:600\">{Escape(code.Code)}</td>")
                    .Append($"<td>{Escape(code.Meaning)}</td></tr>");
            }
            body.Append("</table>");
        }

        return Document("Radio Codes", $"{book.All.Count} codes", body.ToString());
    }
}
