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

    /// <summary>
    /// True when the engine did not do its job -- a thrown exception, or the
    /// watchdog firing with nothing to show for it -- as opposed to a
    /// transmission that genuinely held no speech.
    /// </summary>
    /// <remarks>
    /// Before this existed, both cases rendered as identical "(no speech
    /// detected)" cards, which is how a stuck transcription engine produced a
    /// day of silently empty transcripts before anyone noticed. See
    /// SESSION-NOTES 2026-08-19/20.
    /// </remarks>
    public bool Errored { get; init; }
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

    private volatile TranscriptionEngine _engine = engine;

    /// <summary>
    /// The transcription engine in use. Replaceable for the same reason as
    /// <see cref="AlertRules"/> -- so a call in flight and a call just about
    /// to start never straddle two different objects -- but for a much less
    /// routine reason: see <see cref="EngineUnhealthy"/>.
    /// </summary>
    public TranscriptionEngine Engine
    {
        get => _engine;
        set => _engine = value;
    }

    /// <summary>Raised for every recording processed, in order.</summary>
    public event Action<ProcessedRecording>? Processed;

    /// <summary>Raised when a recording could not be processed at all.</summary>
    public event Action<DiscoveredRecording, Exception>? Failed;

    /// <summary>
    /// Raised when there is reason to believe the shared engine itself, not
    /// just the file it was just given, may be compromised.
    /// </summary>
    /// <remarks>
    /// Investigated 2026-08-19/20: an SEHException from whisper.cpp's native
    /// Vulkan library, thrown from inside a transcription call, left every
    /// later clip -- regardless of length or talkgroup -- hitting the full
    /// watchdog timeout and producing nothing, silently, for over a day. The
    /// only thing that ever cleared it was stopping and restarting
    /// monitoring, which happens to be the one place that rebuilds the
    /// engine from scratch.
    ///
    /// Two things raise this, deliberately not just one: an exception thrown
    /// from inside the transcription call itself (never from decoding --
    /// that never touches the engine, and a bad file is just a bad file), or
    /// two consecutive watchdog timeouts. A single timeout is not evidence by
    /// itself -- TranscriptionEngine's own remarks describe noisy clips
    /// occasionally sending Whisper into a repetition loop, a known, benign,
    /// one-off cost. Several in a row across clips of different lengths is
    /// not that; it is the exact fingerprint measured on 2026-08-19, where 58
    /// consecutive clips from 0.4 to over 4 seconds each separately ran the
    /// full 30-second floor and returned nothing.
    /// </remarks>
    public event Action? EngineUnhealthy;

    /// <summary>
    /// How many watchdog timeouts in a row justify rebuilding the engine.
    /// </summary>
    private const int RoughStreakThreshold = 2;

    /// <summary>
    /// Consecutive rough results seen. Touched only by the serial consumer
    /// loop -- see the note on <see cref="_retryAttempts"/> -- so it needs no
    /// locking, and resets to zero the moment a clean result arrives.
    /// </summary>
    private int _consecutiveRough;

    /// <summary>
    /// How many re-deliveries a transiently failing file gets before it is
    /// quarantined for real.
    /// </summary>
    /// <remarks>
    /// The transient case this exists for is a file that looked settled but
    /// was still being written -- or, as actually happened on 2026-08-14, was
    /// being read while the machine was tearing itself down: two of the three
    /// recordings ever quarantined decode perfectly today and would have
    /// survived on any second attempt.
    ///
    /// The retry is a re-delivery, not a sleep. The first version of this
    /// slept between attempts in the processing loop, and because the pipeline
    /// is serial, a genuinely dead file made every live recording behind it
    /// wait out the whole backoff. Now the file is left in place, the watcher
    /// is told to forget it, and its periodic sweep re-delivers it about
    /// fifteen seconds later through the normal path -- settle wait included,
    /// which is precisely what a still-being-written file needs more of. The
    /// queue never waits. (The feared watchdog interaction was checked and
    /// does not exist either way: the 4x-duration clock starts inside
    /// TranscribeAsync, after dequeue, so a queued clip is on no clock.)
    /// </remarks>
    private const int MaxRetries = 3;

    /// <summary>
    /// Attempts so far per still-retrying path. Touched only by the serial
    /// consumer loop, so it needs no locking; entries leave when a file
    /// succeeds or is quarantined, and a restart forgets them, which just
    /// means a fresh session gives a file its retries back.
    /// </summary>
    private readonly Dictionary<string, int> _retryAttempts = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Whether a failure is worth another attempt, or the file itself is bad.
    /// </summary>
    /// <remarks>
    /// The two failure signatures were established from fixtures and want
    /// opposite handling. EndOfStreamException means the file stops mid-frame:
    /// that is what a half-written file looks like, and the writer may simply
    /// not be done -- retry. It derives from IOException, whose other family
    /// members (a sharing violation from a writer still holding the file, a
    /// transient disk error) are the same story, so the whole family retries.
    ///
    /// InvalidDataException means the bytes themselves are wrong -- no MPEG
    /// frames at all, the translated 0xC00D36C4 -- and no number of retries
    /// changes bad bytes, so it quarantines immediately instead of sitting in
    /// the watched folder through three pointless re-deliveries. Conveniently
    /// it is not part of the IOException family (it derives from
    /// SystemException, which the compiler pointed out when this expression
    /// tried to exclude it), so the rule needs no exclusion. Anything
    /// unrecognised also goes straight to quarantine: retrying an unknown
    /// failure is how a poison file gets three free chances to do whatever it
    /// did again. That is survivable only because the startup sweep revisits
    /// the quarantine, which is the next piece of this work.
    /// </remarks>
    public static bool IsWorthRetrying(Exception ex) => ex is IOException;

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
                _retryAttempts.Remove(recording.Path);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (IsWorthRetrying(ex)
                                       && _retryAttempts.GetValueOrDefault(recording.Path) < MaxRetries)
            {
                // Leave the file where it is and let the watcher's next sweep
                // re-deliver it -- see the note on MaxRetries for why this is
                // a re-delivery rather than a sleep. A failed ProcessAsync has
                // not moved the file, so there is nothing to undo.
                _retryAttempts[recording.Path] = _retryAttempts.GetValueOrDefault(recording.Path) + 1;
                watcher.Forget(recording.Path);
            }
            catch (Exception ex)
            {
                // Out of retries, or a failure retries cannot help. One bad
                // recording must not stop the watcher: a corrupt file
                // mid-incident should cost us that clip, not the session.
                //
                // Moving it out of Live matters as much as reporting it: left
                // in place and forgotten, the sweep would re-deliver it
                // forever. Nothing here retries the file automatically -- see
                // 2026-08-19/20 -- it stays in Failed for a human to look at,
                // and nothing feeds it back to the engine on its own.
                _retryAttempts.Remove(recording.Path);
                var finalPath = folders?.MoveOut(recording.Path, succeeded: false, useFailedFolder)
                                ?? recording.Path;

                // Still a card, not just a line in a log nobody reads. The
                // call happened; the log of what came over the air should say
                // so, the same as it would for a clean transcription, just
                // marked so it is never mistaken for genuine silence.
                Processed?.Invoke(new ProcessedRecording(
                    Recording: recording,
                    Text: "",
                    Alerts: [],
                    AudioDuration: TimeSpan.Zero,
                    ProcessingTime: TimeSpan.Zero,
                    Rough: false,
                    AudioPath: finalPath)
                {
                    Errored = true,
                });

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

            TranscriptionEngine.TranscriptionResult transcription;
            try
            {
                transcription = await _engine.TranscribeAsync(prepared, decoded.DecodedDuration, ct);
            }
            catch (Exception) when (ct.IsCancellationRequested is false)
            {
                // Anything that escapes the engine itself, as opposed to a
                // bad recording file, is reason enough on its own to distrust
                // whatever native state it left behind -- see the remarks on
                // EngineUnhealthy. The file's own fate is still decided by
                // the caller in RunAsync; this only flags the engine.
                EngineUnhealthy?.Invoke();
                _consecutiveRough = 0;
                throw;
            }

            text = transcription.Text;
            rough = transcription.Rough;

            if (rough)
            {
                _consecutiveRough++;
                if (_consecutiveRough >= RoughStreakThreshold)
                {
                    _consecutiveRough = 0;
                    EngineUnhealthy?.Invoke();
                }
            }
            else
            {
                _consecutiveRough = 0;
            }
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

        // The watchdog firing and producing nothing at all is functionally
        // the same failure as a thrown exception -- the engine did not do
        // its job -- and needs the same "Error transcribing" treatment
        // rather than looking like a transmission that was genuinely silent.
        var errored = rough && string.IsNullOrWhiteSpace(text);

        return new ProcessedRecording(
            Recording: recording,
            Text: text,
            Alerts: alerts,
            AudioDuration: decoded.DecodedDuration,
            ProcessingTime: clock.Elapsed,
            Rough: rough,
            AudioPath: finalPath)
        {
            Errored = errored,
        };
    }
}
