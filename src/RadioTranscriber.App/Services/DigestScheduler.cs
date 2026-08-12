// ---------------------------------------------------------------------------
// DigestScheduler.cs
//
// Writes a daily HTML digest of the previous day's traffic.
//
// Carried over from the Python version, which generated one on a timer. The
// report itself already exists (HtmlReport.TrafficDigest); this only decides
// when to write one and where.
//
// The scheduling is deliberately simple. There is no cron, no background
// service, no scheduled task -- just a check every few minutes while the app is
// running, plus one at startup. That means a digest can be late if the machine
// was off, but it can never be missed entirely, and there is no external state
// to get out of step with the app.
// ---------------------------------------------------------------------------

using Microsoft.UI.Dispatching;
using RadioTranscriber.Core.Data;
using RadioTranscriber.Core.Export;

namespace RadioTranscriber.App.Services;

public sealed class DigestScheduler : IDisposable
{
    private static readonly Lazy<DigestScheduler> Shared = new(() => new DigestScheduler());
    public static DigestScheduler Instance => Shared.Value;

    /// <summary>
    /// How often to check. Well below an hour so the configured time is not
    /// missed, but rare enough to cost nothing.
    /// </summary>
    private static readonly TimeSpan CheckInterval = TimeSpan.FromMinutes(5);

    private Timer? _timer;

    /// <summary>Raised when a digest is written, so the UI can report it.</summary>
    public event Action<string>? DigestWritten;

    private DigestScheduler() { }

    public void Start()
    {
        _timer?.Dispose();

        // Runs once immediately, catching a digest missed while the app was
        // closed, then on the interval.
        _timer = new Timer(_ => Tick(), null, TimeSpan.Zero, CheckInterval);
    }

    public void Stop()
    {
        _timer?.Dispose();
        _timer = null;
    }

    private void Tick()
    {
        try
        {
            var settings = AppSettings.Load();
            if (!settings.DailyDigestEnabled) return;

            // Only after the configured time of day. Before it, yesterday's
            // digest is presumed already written and today's is not due.
            if (DateTime.Now.TimeOfDay < settings.DailyDigestTime) return;

            var day = DateTime.Today.AddDays(-1);
            Generate(settings, day);
        }
        catch (Exception)
        {
            // A failed digest must never disturb monitoring. It will be
            // retried on the next tick.
        }
    }

    /// <summary>
    /// Writes the digest for one day, unless it already exists.
    /// </summary>
    /// <returns>The file path, or null if there was nothing to write.</returns>
    public string? Generate(AppSettings settings, DateTime day, bool overwrite = false)
    {
        var folders = settings.Folders;
        Directory.CreateDirectory(folders.DailyDigest);

        var path = Path.Combine(folders.DailyDigest, $"digest_{day:yyyy-MM-dd}.html");

        // Skipping an existing file is what makes restarting safe: without it,
        // every launch would rewrite the same digest.
        if (!overwrite && File.Exists(path)) return null;

        var rows = App.Repository.Query(new TranscriptionRepository.TranscriptionFilter(
            From: day, To: day), limit: 20000);

        // A quiet day produces no file rather than an empty one. An empty
        // digest is noise in the folder and tells the reader nothing.
        if (rows.Count == 0) return null;

        var html = HtmlReport.TrafficDigest(
            rows,
            $"{day:dddd d MMMM yyyy}",
            RadioCodeService.Current);

        File.WriteAllText(path, html);

        // Marshalled by the subscriber; this runs on a timer thread.
        DigestWritten?.Invoke(path);
        return path;
    }

    public void Dispose() => Stop();
}
