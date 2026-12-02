// ---------------------------------------------------------------------------
// MonitoringService.cs
//
// Owns the live transcription loop for the UI: loads the model, watches the
// recordings folder, transcribes, saves, and raises an event per result.
//
// A single shared instance, because the model is expensive to load and the GPU
// is one resource. Starting monitoring from the Dashboard and then navigating
// to another page must not stop it, so this outlives any page.
// ---------------------------------------------------------------------------

using Microsoft.UI.Dispatching;
using RadioTranscriber.Core;
using RadioTranscriber.Core.Alerts;
using RadioTranscriber.Core.Data;
using RadioTranscriber.Core.Models;
using RadioTranscriber.Core.Recordings;

namespace RadioTranscriber.App.Services;

/// <summary>What monitoring is doing, in the order it happens.</summary>
public enum MonitoringPhase
{
    Idle,

    /// <summary>Reading gigabytes of model off disk and onto the GPU.</summary>
    LoadingModel,

    Running,

    /// <summary>Waiting for the clip in flight before releasing the model.</summary>
    Stopping,
}

public sealed class MonitoringService
{
    private static readonly Lazy<MonitoringService> Shared = new(() => new MonitoringService());
    public static MonitoringService Instance => Shared.Value;

    private readonly HttpClient _http = new() { Timeout = Timeout.InfiniteTimeSpan };

    private TranscriptionEngine? _engine;
    private string? _modelPath;
    private RecordingWatcher? _watcher;
    private CancellationTokenSource? _cancellation;
    private Task? _pumpTask;
    private ProcessingPipeline? _pipeline;

    /// <summary>
    /// Guards against overlapping recycles. The pipeline can raise
    /// <c>EngineUnhealthy</c> more than once in quick succession -- an
    /// exception on one clip and a rough streak completing on the next --
    /// and building a second replacement engine while the first is still
    /// loading would waste GPU memory for no benefit.
    /// </summary>
    private volatile bool _recycling;

    private MonitoringService() { }

    public bool IsRunning { get; private set; }
    public string? LoadedModel { get; private set; }

    /// <summary>
    /// What monitoring is doing, for the status bar.
    /// </summary>
    /// <remarks>
    /// Owned here rather than by the page that started it, because monitoring
    /// can be started three ways -- the Dashboard button, the tray menu, and
    /// automatically at launch -- and only the first of those was reporting
    /// anything. Loading the model is the app's one genuinely slow moment, so
    /// the two silent paths were the ones where the app looked hung.
    ///
    /// A phase rather than a string: what to call it, and what colour to draw
    /// it, are decisions for the window, not for a service.
    /// </remarks>
    public MonitoringPhase Phase { get; private set; } = MonitoringPhase.Idle;

    private void SetPhase(MonitoringPhase phase)
    {
        if (Phase == phase) return;

        Phase = phase;
        StateChanged?.Invoke();
    }

    /// <summary>
    /// The loaded engine, or null when monitoring is not running.
    /// </summary>
    /// <remarks>
    /// Exposed so hand-picked files can be transcribed on the engine that is
    /// already loaded rather than loading the model a second time -- another
    /// copy means another one to two gigabytes on the GPU and several seconds
    /// of waiting, for no benefit.
    ///
    /// Sharing measured safe: twenty-four clips run concurrently through one
    /// engine produced no crash, no empty results, and no clip timing out
    /// while it waited. The borrower still transcribes its own files one at a
    /// time, so the most this ever adds is a second clip alongside live
    /// traffic -- which is also why a batch can slow a live call down, and why
    /// the page that borrows this says so before it starts.
    ///
    /// Borrowers must not dispose it. It belongs to this service and goes away
    /// with <see cref="StopAsync"/>.
    /// </remarks>
    public TranscriptionEngine? Engine => _engine;

    /// <summary>Raised on the UI thread for each processed recording.</summary>
    public event Action<ProcessedRecording>? Processed;

    /// <summary>Raised on the UI thread when something goes wrong.</summary>
    public event Action<string>? Problem;

    /// <summary>Raised on the UI thread when the running state changes.</summary>
    public event Action? StateChanged;

    /// <summary>
    /// Re-reads the alert keywords and applies them to a running session.
    /// </summary>
    /// <remarks>
    /// Called when the user edits the keyword list. Without this the rules are
    /// read once at <see cref="StartAsync"/> and compiled into regexes, so an
    /// edit made while monitoring did nothing at all until the session was
    /// stopped and started -- and nothing said so, which is the worst kind of
    /// setting: one that appears to have been accepted.
    ///
    /// Doing nothing when idle is correct rather than lazy: the next
    /// <see cref="StartAsync"/> loads the file fresh anyway.
    /// </remarks>
    /// <returns>Null when the reload was clean, otherwise a sentence for the
    /// user explaining what is actually in force.</returns>
    public async Task<string?> ReloadAlertRulesAsync()
    {
        var pipeline = _pipeline;
        if (pipeline is null) return null;

        var load = await AlertRules.LoadCheckedAsync(AppSettings.Load().AlertsConfigPath);
        pipeline.AlertRules = load.Rules;
        return load.Problem;
    }

    /// <summary>
    /// Starts monitoring. Loading the model takes seconds, so the caller should
    /// expect this to be slow the first time.
    /// </summary>
    public async Task StartAsync(DispatcherQueue dispatcher)
    {
        if (IsRunning) return;

        var settings = AppSettings.Load();

        var folders = settings.Folders;

        // Created rather than demanded: on a first run the user has set a root
        // but the subfolders do not exist yet, and failing here would be a
        // pointless obstacle.
        try
        {
            folders.EnsureCreated();
        }
        catch (Exception ex)
        {
            Problem?.Invoke($"Could not create recording folders under {folders.Root}: {ex.Message}");
            return;
        }

        // The GPU check runs before the model loads, so a machine without one
        // gets the real explanation rather than a native failure blamed on the
        // model file.
        var capabilities = SystemCapabilities.Check();
        if (!capabilities.MeetsRequirements)
        {
            Problem?.Invoke(capabilities.Explanation);
            return;
        }

        // Announced before the slow part, not after. This is the only moment
        // the app makes the user wait, and until now two of the three ways to
        // reach it said nothing at all while it happened.
        SetPhase(MonitoringPhase.LoadingModel);

        try
        {
            var modelFolder = settings.EffectiveModelFolder;

            var catalog = await ModelCatalog.LoadAsync(Path.Combine(modelFolder, "models.json"));
            var manager = new ModelManager(catalog, new ModelDownloader(_http), modelFolder);
            var modelPath = await manager.ResolveAsync(settings.ModelId);

            TranscriptionEngine.SelectBackend(Backend.Vulkan);

            // Loading the model blocks for several seconds; keeping it off the
            // UI thread is what stops the window greying out.
            _engine = await Task.Run(() => new TranscriptionEngine(modelPath, Environment.ProcessorCount));
            _modelPath = modelPath;
            LoadedModel = Path.GetFileNameWithoutExtension(modelPath);
        }
        catch (Exception ex)
        {
            // Back to idle, or the status bar would sit on "Loading model"
            // forever while the error is reported somewhere else.
            SetPhase(MonitoringPhase.Idle);
            Problem?.Invoke(ex.Message);
            return;
        }

        // Give orphaned recordings their way back in before the watcher
        // starts: the sweep moves them into Live, and the watcher's first
        // pass delivers them through the normal pipeline. Off the UI thread
        // because it lists folders and may move files.
        //
        // Failed recordings are not part of this any more. See RecoverySweep
        // for why.
        try
        {
            var recovered = await Task.Run(() =>
                RecoverySweep.Run(folders, App.Repository.GetFilenames()));

            if (recovered.RecoveredFromTranscribed > 0)
            {
                dispatcher.TryEnqueue(() => Problem?.Invoke(
                    $"Recovering {recovered.RecoveredFromTranscribed} unrecorded recording(s) from earlier sessions."));
            }
        }
        catch (Exception ex)
        {
            // The sweep is a rescue, and a rescue that fails must not stop
            // monitoring from starting - that would trade recorded history for
            // live traffic, the wrong direction.
            dispatcher.TryEnqueue(() => Problem?.Invoke($"Recovery sweep failed: {ex.Message}"));
        }

        // A corrupt keyword file is reported, not silently defaulted: it means
        // the user's own alert rules are gone and the starter set is in force,
        // and alerts are the point of the app.
        var alertLoad = await AlertRules.LoadCheckedAsync(settings.AlertsConfigPath);
        if (alertLoad.Problem is not null)
        {
            dispatcher.TryEnqueue(() => Problem?.Invoke(alertLoad.Problem));
        }
        var alertRules = alertLoad.Rules;

        // Read the disabled set once and test membership per recording, rather
        // than querying the database for every call that arrives.
        _disabledTalkgroups = App.Repository.GetDisabledTalkgroups();

        var pipeline = new ProcessingPipeline(
            _engine,
            alertRules,
            folders,
            settings.UseFailedFolder,
            shouldTranscribe: ShouldTranscribe);

        // Kept so the settings page can push edited keywords in without the
        // user having to stop and start monitoring.
        _pipeline = pipeline;

        pipeline.EngineUnhealthy += () => OnEngineUnhealthy(dispatcher);

        _cancellation = new CancellationTokenSource();
        _watcher = new RecordingWatcher(folders.Live, new RecordingWatcherOptions
        {
            // Always true now. Everything in Live is unprocessed by definition,
            // so there is no such thing as an existing file to skip -- which
            // also removes the trap where a backlog was stranded forever.
            ProcessExisting = true,
        });

        pipeline.Processed += result =>
        {
            try
            {
                App.Repository.Save(result);

                // A success wipes any failure record: a file that eventually
                // processed is not a failure, and leaving the stale row would
                // make the failures list lie.
                App.Repository.ClearFailure(result.Recording.Metadata.FileName);

                // Retention runs here rather than on a timer: it only has work
                // to do when something new arrives, and this keeps it off a
                // background thread that would contend for the same database.
                MaybeRunCleanup(settings, dispatcher);
            }
            catch (Exception ex)
            {
                // Never let a storage problem stop live monitoring; the
                // operator still needs to see the traffic.
                dispatcher.TryEnqueue(() => Problem?.Invoke($"Could not save: {ex.Message}"));
            }

            // A high-priority keyword is the reason someone runs this app while
            // doing something else, so it makes a noise. Medium and low do not
            // -- an alert that fires constantly stops being an alert.
            if (result.HighestPriority == AlertPriority.High)
            {
                if (settings.AlertSoundEnabled) AudioPlayer.PlayAlertSound();

                // Toasts must be raised on the UI thread.
                if (settings.AlertNotificationsEnabled)
                {
                    dispatcher.TryEnqueue(() => NotificationService.ShowAlert(result));
                }
            }

            // Events arrive on a background thread. Anything touching the UI
            // has to be marshalled back, or WinUI throws.
            dispatcher.TryEnqueue(() => Processed?.Invoke(result));
        };

        pipeline.Failed += (recording, ex) =>
        {
            // Persisted, not just flashed in the status bar. The three
            // recordings this app has ever lost were only noticed because they
            // broke an unrelated test; a failure with no record is invisible.
            //
            // "Permanent" still records whether the bytes themselves were bad
            // -- the translated no-MPEG-frames error -- as part of the failure
            // history. It no longer changes what happens to the file: nothing
            // retries recordings in Failed any more, permanent or not. See
            // RecoverySweep for why.
            try
            {
                App.Repository.RecordFailure(
                    recording.Metadata.FileName, ex, permanent: ex is InvalidDataException);
                FailureLog.Append(recording.Metadata.FileName, ex);
            }
            catch (Exception record)
            {
                // Failing to record a failure must not disturb monitoring.
                dispatcher.TryEnqueue(() => Problem?.Invoke($"Could not record a failure: {record.Message}"));
            }

            dispatcher.TryEnqueue(() => Problem?.Invoke($"{recording.Metadata.FileName}: {ex.Message}"));
        };

        _watcher.Start(_cancellation.Token);
        _pumpTask = Task.Run(() => pipeline.RunAsync(_watcher, _cancellation.Token));

        IsRunning = true;
        SetPhase(MonitoringPhase.Running);
        StateChanged?.Invoke();
    }

    private HashSet<int> _disabledTalkgroups = [];

    /// <summary>
    /// Whether this recording should be transcribed at all.
    /// </summary>
    /// <remarks>
    /// Skipped calls are still logged, with an empty transcript, so the traffic
    /// record stays complete -- only the GPU work is avoided. Recordings with no
    /// talkgroup (conventional channels) are always transcribed, since there is
    /// nothing to switch them off by.
    /// </remarks>
    private bool ShouldTranscribe(RecordingMetadata metadata) =>
        metadata.TalkgroupId is not { } id || !_disabledTalkgroups.Contains(id);

    /// <summary>
    /// Picks up talkgroup changes made while monitoring is running.
    /// </summary>
    public void RefreshTalkgroupFilter() => _disabledTalkgroups = App.Repository.GetDisabledTalkgroups();

    /// <summary>Last time retention cleanup ran, to avoid running it per clip.</summary>
    private DateTime _lastCleanup = DateTime.MinValue;

    /// <summary>
    /// Runs audio retention cleanup, at most once every few minutes.
    /// </summary>
    /// <remarks>
    /// Rate-limited because during busy traffic this would otherwise run
    /// several times a minute, scanning rows to find nothing new to delete.
    /// </remarks>
    private void MaybeRunCleanup(AppSettings settings, DispatcherQueue dispatcher)
    {
        if (DateTime.Now - _lastCleanup < TimeSpan.FromMinutes(5)) return;
        _lastCleanup = DateTime.Now;

        try
        {
            // One rule or the other, never both. Combining them would make the
            // outcome hard to predict, which defeats the purpose of a promise
            // about either time or disk.
            var result = settings.RetentionMode == "size"
                ? App.Repository.CleanupAudioBySize((long)(settings.AudioRetentionGigabytes * 1024 * 1024 * 1024))
                : App.Repository.CleanupAudio(settings.AudioRetentionDays);

            if (result.Deleted > 0)
            {
                var freedMb = result.BytesFreed / (1024.0 * 1024);
                dispatcher.TryEnqueue(() =>
                    Problem?.Invoke($"Retention: removed {result.Deleted} audio file(s), freed {freedMb:F0} MB"));
            }
        }
        catch (Exception ex)
        {
            dispatcher.TryEnqueue(() => Problem?.Invoke($"Retention cleanup failed: {ex.Message}"));
        }
    }

    /// <summary>
    /// Stops monitoring, waiting for any clip still being transcribed.
    /// </summary>
    /// <remarks>
    /// This used to wait three seconds for the pipeline and then dispose the
    /// engine regardless. A clip mid-transcription takes longer than that, so
    /// the wait timed out and the engine was torn down underneath a running
    /// inference -- Whisper.net threw "Cannot dispose while processing" and the
    /// app went down with it.
    ///
    /// So the wait is now real. Cancelling makes the pipeline abandon the clip
    /// at its next segment boundary, which is quick, but "quick" is not
    /// something to hard-code a deadline against: on a long clip, or with the
    /// GPU busy, it is however long it is. The timeout that remains is a
    /// backstop against a genuine hang, not a routine path, and even then the
    /// engine is released asynchronously so it cannot throw.
    /// </remarks>
    public async Task StopAsync()
    {
        if (!IsRunning) return;

        // Cleared first, so the UI disables Stop immediately and a second click
        // cannot start a parallel teardown.
        IsRunning = false;
        SetPhase(MonitoringPhase.Stopping);
        StateChanged?.Invoke();

        _cancellation?.Cancel();
        _watcher?.Dispose();

        if (_pumpTask is not null)
        {
            try
            {
                await _pumpTask.WaitAsync(TimeSpan.FromSeconds(60));
            }
            catch (OperationCanceledException)
            {
                // The expected way for a cancelled pipeline to finish.
            }
            catch (TimeoutException)
            {
                Problem?.Invoke("Monitoring did not stop cleanly; the model was released anyway.");
            }
            catch (Exception ex)
            {
                Problem?.Invoke($"Error while stopping: {ex.Message}");
            }
        }

        // The engine goes too. Holding several gigabytes of model weights on
        // the GPU while stopped would be rude on a laptop.
        if (_engine is not null) await _engine.DisposeAsync();

        _engine = null;
        _modelPath = null;
        _watcher = null;
        _pumpTask = null;
        _pipeline = null;
        _cancellation?.Dispose();
        _cancellation = null;

        LoadedModel = null;
        SetPhase(MonitoringPhase.Idle);
        StateChanged?.Invoke();
    }

    /// <summary>
    /// Rebuilds the transcription engine in the background and swaps it into
    /// the running pipeline, in response to <see cref="ProcessingPipeline.EngineUnhealthy"/>.
    /// </summary>
    /// <remarks>
    /// August 2026: a shared engine got stuck after a native fault and sat
    /// broken for a full day of live traffic, because nothing noticed and
    /// nothing rebuilt it -- the app just kept feeding it clips that came back
    /// as "(no speech detected)". The pipeline now tells us when that has
    /// probably happened (an exception mid-transcription, or two watchdog
    /// timeouts in a row); this is the other half, the part that actually
    /// does something about it.
    ///
    /// Runs on a background thread and swaps the reference in once the new
    /// engine is ready, the same way <see cref="ReloadAlertRulesAsync"/> swaps
    /// alert rules into a running session. The old engine is disposed
    /// afterwards rather than before, so a clip already in flight on it keeps
    /// running to completion instead of being torn out from under itself --
    /// <see cref="TranscriptionEngine.DisposeAsync"/> already waits for that.
    /// </remarks>
    private void OnEngineUnhealthy(DispatcherQueue dispatcher)
    {
        if (_recycling) return;
        if (_modelPath is null || _pipeline is null) return;

        _recycling = true;

        Task.Run(async () =>
        {
            try
            {
                var fresh = await Task.Run(() => new TranscriptionEngine(_modelPath, Environment.ProcessorCount));
                var stale = _engine;

                _engine = fresh;
                if (_pipeline is not null) _pipeline.Engine = fresh;

                if (stale is not null) await stale.DisposeAsync();

                dispatcher.TryEnqueue(() => Problem?.Invoke(
                    "Transcription engine reloaded automatically after repeated failures."));
            }
            catch (Exception ex)
            {
                // Monitoring keeps running on the old engine rather than
                // stopping outright -- a wedged engine that is still up is
                // better than no engine at all, and the next failure tries
                // the recycle again.
                dispatcher.TryEnqueue(() => Problem?.Invoke(
                    $"Could not reload the transcription engine: {ex.Message}"));
            }
            finally
            {
                _recycling = false;
            }
        });
    }

    /// <summary>
    /// Blocking stop, for shutdown paths that cannot await.
    /// </summary>
    /// <remarks>
    /// Only the window's Closed handler should use this. It runs the async stop
    /// on a threadpool thread rather than blocking on it directly: awaiting
    /// from the UI thread and then blocking that same thread is the classic way
    /// to deadlock, and a hang here would leave a process the user cannot
    /// close.
    /// </remarks>
    public void Stop() => Task.Run(StopAsync).Wait(TimeSpan.FromSeconds(70));
}
