// ---------------------------------------------------------------------------
// ProcessingPipeline.cs
//
// Joins the pieces: watch a folder, decode and transcribe each new recording,
// scan the transcript for alert keywords, and report the result.
//
// Deliberately single-threaded through the transcription step. The GPU is one
// resource and running several Whisper sessions against it at once makes
// everything slower, not faster. Concurrency lives in the queue instead: the
// watcher keeps discovering files while transcription works through them one
// at a time, so a burst of traffic backs up rather than being dropped.
// ---------------------------------------------------------------------------

using System.Diagnostics;
using RadioTranscriber.EngineProto.Alerts;

namespace RadioTranscriber.EngineProto.Recordings;

/// <param name="Recording">Which file this came from, and what its name told us.</param>
/// <param name="Text">The transcript. Empty when no speech was found.</param>
/// <param name="Alerts">Keyword matches, most urgent first.</param>
/// <param name="AudioDuration">Length of the recording.</param>
/// <param name="ProcessingTime">Decode plus preprocess plus transcribe.</param>
/// <param name="Rough">The watchdog fired; treat the text as partial.</param>
public sealed record ProcessedRecording(
    DiscoveredRecording Recording,
    string Text,
    IReadOnlyList<AlertMatch> Alerts,
    TimeSpan AudioDuration,
    TimeSpan ProcessingTime,
    bool Rough)
{
    public AlertPriority HighestPriority => Alerts.Count > 0 ? Alerts[0].Priority : AlertPriority.None;

    /// <summary>True when the transcript held no usable speech.</summary>
    public bool IsEmpty => string.IsNullOrWhiteSpace(Text);
}

public sealed class ProcessingPipeline(
    TranscriptionEngine engine,
    AlertRules alertRules)
{
    /// <summary>Raised for every recording processed, in order.</summary>
    public event Action<ProcessedRecording>? Processed;

    /// <summary>Raised when a recording could not be processed at all.</summary>
    public event Action<DiscoveredRecording, Exception>? Failed;

    /// <summary>
    /// Consumes discovered recordings until the watcher stops or is cancelled.
    /// </summary>
    public async Task RunAsync(RecordingWatcher watcher, CancellationToken ct = default)
    {
        // ReadAllAsync yields each queued recording as it arrives and completes
        // when the watcher shuts down, so this loop needs no polling or sleeping.
        await foreach (var recording in watcher.Recordings.ReadAllAsync(ct))
        {
            try
            {
                var result = await ProcessAsync(recording, ct);
                Processed?.Invoke(result);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                // One bad recording must not stop the watcher. A corrupt file
                // mid-incident should cost us that clip, not the whole session.
                Failed?.Invoke(recording, ex);
            }
        }
    }

    /// <summary>
    /// Runs one recording through the full pipeline.
    /// </summary>
    public async Task<ProcessedRecording> ProcessAsync(DiscoveredRecording recording, CancellationToken ct = default)
    {
        var clock = Stopwatch.StartNew();

        var decoded = AudioPipeline.Decode(recording.Path);
        var prepared = AudioPipeline.EnsureMinimumLength(AudioPipeline.Preprocess(decoded.Samples));

        var transcription = await engine.TranscribeAsync(prepared, decoded.DecodedDuration, ct);

        clock.Stop();

        // Alerts are matched against the transcript only. Talkgroup names are
        // not searched: a talkgroup called "Fire Dispatch" would otherwise
        // trigger the "fire" keyword on every single call it carries.
        var alerts = alertRules.Match(transcription.Text);

        return new ProcessedRecording(
            Recording: recording,
            Text: transcription.Text,
            Alerts: alerts,
            AudioDuration: decoded.DecodedDuration,
            ProcessingTime: clock.Elapsed,
            Rough: transcription.Rough);
    }
}
