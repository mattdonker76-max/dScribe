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

public sealed class MonitoringService
{
    private static readonly Lazy<MonitoringService> Shared = new(() => new MonitoringService());
    public static MonitoringService Instance => Shared.Value;

    private readonly HttpClient _http = new() { Timeout = Timeout.InfiniteTimeSpan };

    private TranscriptionEngine? _engine;
    private RecordingWatcher? _watcher;
    private CancellationTokenSource? _cancellation;
    private Task? _pumpTask;

    private MonitoringService() { }

    public bool IsRunning { get; private set; }
    public string? LoadedModel { get; private set; }

    /// <summary>Raised on the UI thread for each processed recording.</summary>
    public event Action<ProcessedRecording>? Processed;

    /// <summary>Raised on the UI thread when something goes wrong.</summary>
    public event Action<string>? Problem;

    /// <summary>Raised on the UI thread when the running state changes.</summary>
    public event Action? StateChanged;

    /// <summary>
    /// Starts monitoring. Loading the model takes seconds, so the caller should
    /// expect this to be slow the first time.
    /// </summary>
    public async Task StartAsync(DispatcherQueue dispatcher)
    {
        if (IsRunning) return;

        var settings = AppSettings.Load();

        if (!Directory.Exists(settings.RecordingsFolder))
        {
            Problem?.Invoke($"Recordings folder not found: {settings.RecordingsFolder}");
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

        try
        {
            var catalog = await ModelCatalog.LoadAsync(
                Path.Combine(ModelManager.DefaultModelFolder, "models.json"));

            var manager = new ModelManager(catalog, new ModelDownloader(_http), ModelManager.DefaultModelFolder);
            var modelPath = await manager.ResolveAsync(settings.ModelId);

            TranscriptionEngine.SelectBackend(Backend.Vulkan);

            // Loading the model blocks for several seconds; keeping it off the
            // UI thread is what stops the window greying out.
            _engine = await Task.Run(() => new TranscriptionEngine(modelPath, Environment.ProcessorCount));
            LoadedModel = Path.GetFileNameWithoutExtension(modelPath);
        }
        catch (Exception ex)
        {
            Problem?.Invoke(ex.Message);
            return;
        }

        var alertRules = await AlertRules.LoadAsync(settings.AlertsConfigPath);
        var pipeline = new ProcessingPipeline(_engine, alertRules);

        _cancellation = new CancellationTokenSource();
        _watcher = new RecordingWatcher(settings.RecordingsFolder, new RecordingWatcherOptions
        {
            ProcessExisting = settings.ProcessExistingOnStart,
        });

        pipeline.Processed += result =>
        {
            try
            {
                App.Repository.Save(result);
            }
            catch (Exception ex)
            {
                // Never let a storage problem stop live monitoring; the
                // operator still needs to see the traffic.
                dispatcher.TryEnqueue(() => Problem?.Invoke($"Could not save: {ex.Message}"));
            }

            // Events arrive on a background thread. Anything touching the UI
            // has to be marshalled back, or WinUI throws.
            dispatcher.TryEnqueue(() => Processed?.Invoke(result));
        };

        pipeline.Failed += (recording, ex) =>
            dispatcher.TryEnqueue(() => Problem?.Invoke($"{recording.Metadata.FileName}: {ex.Message}"));

        _watcher.Start(_cancellation.Token);
        _pumpTask = Task.Run(() => pipeline.RunAsync(_watcher, _cancellation.Token));

        IsRunning = true;
        StateChanged?.Invoke();
    }

    public void Stop()
    {
        if (!IsRunning) return;

        _cancellation?.Cancel();
        _watcher?.Dispose();

        try
        {
            _pumpTask?.Wait(TimeSpan.FromSeconds(3));
        }
        catch (AggregateException)
        {
            // Cancellation surfaces here; nothing to do.
        }

        // The engine is disposed too. Holding several gigabytes of model
        // weights on the GPU while stopped would be rude on a laptop.
        _engine?.Dispose();
        _engine = null;
        _watcher = null;
        _cancellation?.Dispose();
        _cancellation = null;

        IsRunning = false;
        LoadedModel = null;
        StateChanged?.Invoke();
    }
}
