// ---------------------------------------------------------------------------
// WatchCommand.cs
//
// Console front-end for live monitoring: watch a folder and transcribe
// recordings as they appear. Presentation only.
//
// This is the closest thing to how the finished app will behave, so it is also
// the best place to find out whether the engine keeps up with real traffic.
// ---------------------------------------------------------------------------

using RadioTranscriber.Core;
using RadioTranscriber.Core.Alerts;
using RadioTranscriber.Core.Data;
using RadioTranscriber.Core.Recordings;

namespace RadioTranscriber.EngineProto;

public static class WatchCommand
{
    public static async Task<int> RunAsync(
        string folder,
        TranscriptionEngine engine,
        AlertRules alertRules,
        bool processExisting,
        TranscriptionRepository? repository,
        CancellationToken ct)
    {
        if (!Directory.Exists(folder))
        {
            Console.Error.WriteLine($"Recordings folder not found: {folder}");
            return 1;
        }

        var options = new RecordingWatcherOptions { ProcessExisting = processExisting };
        using var watcher = new RecordingWatcher(folder, options);

        var pipeline = new ProcessingPipeline(engine, alertRules);

        // Running totals, so the operator can see whether we are keeping pace
        // with the radio rather than quietly falling behind.
        var processed = 0;
        var alerted = 0;
        var saved = 0;
        var totalAudio = TimeSpan.Zero;
        var totalProcessing = TimeSpan.Zero;

        pipeline.Processed += result =>
        {
            processed++;
            totalAudio += result.AudioDuration;
            totalProcessing += result.ProcessingTime;
            if (result.Alerts.Count > 0) alerted++;

            PrintResult(result);

            if (repository is null) return;

            try
            {
                repository.Save(result);
                saved++;
            }
            catch (Exception ex)
            {
                // A database problem must not stop live monitoring. The
                // transcript has already been printed, so the operator still
                // sees the traffic even if we cannot store it.
                Console.WriteLine($"    [db] could not save: {ex.Message}");
            }
        };

        pipeline.Failed += (recording, ex) =>
            Console.WriteLine($"  [fail] {recording.Metadata.FileName}: {ex.GetType().Name}: {ex.Message}");

        watcher.Skipped += (path, reason) =>
            Console.WriteLine($"  [skip] {Path.GetFileName(path)}: {reason}");

        Console.WriteLine("=========================================================");
        Console.WriteLine(" Live monitoring");
        Console.WriteLine("=========================================================");
        Console.WriteLine($" Folder   : {folder}");
        Console.WriteLine($" Existing : {(processExisting ? "will be processed" : "skipped")}");
        Console.WriteLine($" Keywords : {alertRules.Keywords.Count}");
        Console.WriteLine($" Database : {(repository is null ? "not saving (--no-save)" : "saving")}");
        Console.WriteLine();
        Console.WriteLine(" Press Ctrl+C to stop.");
        Console.WriteLine();

        watcher.Start(ct);

        try
        {
            await pipeline.RunAsync(watcher, ct);
        }
        catch (OperationCanceledException)
        {
            // Ctrl+C. Fall through to the summary.
        }

        Console.WriteLine();
        Console.WriteLine("---------------------------------------------------------");
        Console.WriteLine($" Recordings processed : {processed}");
        Console.WriteLine($" With alerts          : {alerted}");
        if (repository is not null) Console.WriteLine($" Saved to database    : {saved}");
        Console.WriteLine($" Audio                : {totalAudio.TotalSeconds:F1} s");
        Console.WriteLine($" Processing           : {totalProcessing.TotalSeconds:F1} s");

        if (totalProcessing.TotalSeconds > 0)
        {
            var xrt = totalAudio.TotalSeconds / totalProcessing.TotalSeconds;
            Console.WriteLine($" Throughput           : {xrt:F1}x real time");

            // The operationally meaningful statement, rather than a bare ratio.
            Console.WriteLine(xrt >= 1.0
                ? $"   Keeping up: could handle about {xrt:F0} channels of continuous traffic."
                : "   FALLING BEHIND: processing slower than the audio arrives.");
        }

        Console.WriteLine("---------------------------------------------------------");
        return 0;
    }

    private static void PrintResult(ProcessedRecording result)
    {
        var meta = result.Recording.Metadata;
        var time = meta.Timestamp?.ToString("HH:mm:ss") ?? "--:--:--";
        var xrt = result.ProcessingTime.TotalSeconds > 0
            ? result.AudioDuration.TotalSeconds / result.ProcessingTime.TotalSeconds
            : 0;

        var source = meta.RadioId is not null ? $" from {meta.RadioId}" : "";
        var rough = result.Rough ? " [ROUGH]" : "";

        Console.WriteLine();
        Console.WriteLine($"[{time}] {meta.DisplayLabel}{source}   " +
                          $"{result.AudioDuration.TotalSeconds:F1}s audio, {xrt:F1}x{rough}");

        if (result.IsEmpty)
        {
            Console.WriteLine("    (no speech detected)");
            return;
        }

        Console.WriteLine($"    {result.Text}");

        if (result.Alerts.Count == 0) return;

        // One line per priority level. Listing every matched keyword under the
        // highest banner is actively misleading -- a transcript matching
        // "code 3" (high) and "fire" (medium) would read as though "fire" were
        // a high-priority hit.
        //
        // Distinct because several configured keywords can match the same
        // phrase, and "shots, shots fired" reads as two separate incidents.
        foreach (var group in result.Alerts
                     .GroupBy(a => a.Priority)
                     .OrderByDescending(g => g.Key))
        {
            var label = group.Key switch
            {
                AlertPriority.High => "*** HIGH  ",
                AlertPriority.Medium => " ** MEDIUM",
                AlertPriority.Low => "  * LOW   ",
                _ => "",
            };

            var keywords = string.Join(", ", group.Select(a => a.Keyword).Distinct());
            Console.WriteLine($"    {label} ALERT: {keywords}");
        }
    }
}
