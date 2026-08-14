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
using RadioTranscriber.Core.Alerts;

namespace RadioTranscriber.Core.Recordings;

/// <param name="Recording">Which file this came from, and what its name told us.</param>
/// <param name="Text">The transcript. Empty when no speech was found.</param>
/// <param name="Alerts">Keyword matches, most urgent first.</param>
/// <param name="AudioDuration">Length of the recording.</param>
/// <param name="ProcessingTime">Decode plus preprocess plus transcribe.</param>
/// <param name="Rough">The watchdog fired; treat the text as partial.</param>
/// <param name="AudioPath">Where the audio ended up. Differs from the
/// discovered path once the file has been moved out of Live, and is what must
/// be stored so playback later finds it.</param>
public sealed record ProcessedRecording(
    DiscoveredRecording Recording,
    string Text,
    IReadOnlyList<AlertMatch> Alerts,
    TimeSpan AudioDuration,
    TimeSpan ProcessingTime,
    bool Rough,
    string AudioPath)
{
    public AlertPriority HighestPriority => Alerts.Count > 0 ? Alerts[0].Priority : AlertPriority.None;

    /// <summary>True when the transcript held no usable speech.</summary>
    public bool IsEmpty => string.IsNullOrWhiteSpace(Text);
}

/// <param name="folders">When supplied, audio is moved out of Live once
/// processed. Optional so the benchmark harness can run over a read-only
/// archive without relocating anything.</param>
/// <param name="useFailedFolder">Whether failures move to Failed, or stay in
/// Live for the user to see and retry.</param>
/// <param name="shouldTranscribe">Optional gate, used for per-talkgroup
/// control. Returning false skips transcription entirely, which is the point:
/// GPU time not spent on traffic the user does not care about.</param>
public sealed class ProcessingPipeline(
    TranscriptionEngine engine,
    AlertRules alertRules,
    RecordingFolders? folders = null,
    bool useFailedFolder = true,
    Func<RecordingMetadata, bool>? shouldTranscribe = null)
{
    private volatile AlertRules _alertRules = alertRules;

    /// <summary>
    /// The keyword rules in force. Replaceable while the pipeline is running.
    /// </summary>
    /// <remarks>
    /// Swappable because the rules are otherwise read once when monitoring
    /// starts and compiled into regexes, so editing a keyword did nothing until
    /// the user stopped and restarted monitoring -- with nothing telling them
    /// that. Replacing the whole object rather than mutating a list keeps this
    /// safe without a lock: recordings are processed on a background thread,
    /// and a reader either sees the old rules or the new ones, never a
    /// half-rebuilt set of patterns.
    /// </remarks>
    public AlertRules AlertRules
    {
        get => _alertRules;
        set => _alertRules = value;
    }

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
                //
                // Moving it out of Live matters as much as reporting it: left
                // in place, the periodic sweep would rediscover and re-fail it
                // on every pass.
                folders?.MoveOut(recording.Path, succeeded: false, useFailedFolder);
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

        // Per-talkgroup control. Skipped recordings are still moved out of
        // Live and still recorded, with an empty transcript, so the call is
        // not lost from the log -- only its audio goes untranscribed.
        var wanted = shouldTranscribe?.Invoke(recording.Metadata) ?? true;

        var text = "";
        var rough = false;

        if (wanted)
        {
            var prepared = AudioPipeline.EnsureMinimumLength(AudioPipeline.Preprocess(decoded.Samples));
            var transcription = await engine.TranscribeAsync(prepared, decoded.DecodedDuration, ct);
            text = transcription.Text;
            rough = transcription.Rough;
        }

        clock.Stop();

        // Alerts are matched against the transcript only. Talkgroup names are
        // not searched: a talkgroup called "Fire Dispatch" would otherwise
        // trigger the "fire" keyword on every single call it carries.
        // Read the field once. Reading the property twice could straddle a
        // reload and match against two different rule sets.
        var alerts = _alertRules.Match(text);

        // Move before returning, so the caller stores where the audio actually
        // is rather than where it used to be.
        var finalPath = folders?.MoveOut(recording.Path, succeeded: true, useFailedFolder)
                        ?? recording.Path;

        return new ProcessedRecording(
            Recording: recording,
            Text: text,
            Alerts: alerts,
            AudioDuration: decoded.DecodedDuration,
            ProcessingTime: clock.Elapsed,
            Rough: rough,
            AudioPath: finalPath);
    }
}
