// ---------------------------------------------------------------------------
// RecordingWatcher.cs
//
// Watches the recordings folder and reports files once they are safe to read.
//
// The hard part is not noticing new files -- Windows will tell us. The hard
// part is that Windows tells us the moment the file is CREATED, which is
// usually before the recorder has finished writing it. Transcribing at that
// point yields a truncated clip, or an outright file-locked error.
//
// Three problems this class solves, all learned from how recorders behave:
//
//   1. A file appears before it is complete. We wait until its size stops
//      changing AND we can open it exclusively.
//   2. FileSystemWatcher silently drops events when many files arrive at once
//      (its internal buffer overflows), and raises nothing at all for files
//      that appeared while the app was closed. So we also sweep the folder
//      periodically rather than trusting events alone.
//   3. The same file can raise several events. We de-duplicate.
// ---------------------------------------------------------------------------

using System.Collections.Concurrent;
using System.Threading.Channels;

namespace RadioTranscriber.Core.Recordings;

/// <param name="Path">Full path to the recording.</param>
/// <param name="Metadata">What the filename told us about it.</param>
/// <param name="SizeBytes">Size once it settled.</param>
public sealed record DiscoveredRecording(string Path, RecordingMetadata Metadata, long SizeBytes);

public sealed class RecordingWatcherOptions
{
    /// <summary>How long a file's size must stay unchanged before we call it finished.</summary>
    public TimeSpan StableFor { get; init; } = TimeSpan.FromMilliseconds(750);

    /// <summary>How often to poll a file that is still growing.</summary>
    public TimeSpan PollInterval { get; init; } = TimeSpan.FromMilliseconds(250);

    /// <summary>Give up on a file that never settles (a recorder crashed mid-write).</summary>
    public TimeSpan StabilityTimeout { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>
    /// How often to sweep the whole folder, catching anything the event stream
    /// missed. Cheap: it is a directory listing plus a set lookup.
    /// </summary>
    public TimeSpan SweepInterval { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>Process files already present when the watcher starts.</summary>
    public bool ProcessExisting { get; init; } = true;

    public bool IncludeSubdirectories { get; init; }
}

/// <summary>
/// Reports recordings as they become ready to process.
/// </summary>
/// <remarks>
/// Results arrive through a Channel, which is .NET's producer/consumer queue.
/// The consumer reads with "await foreach", and back-pressure is handled for
/// us: if transcription falls behind during a busy incident, files queue up
/// rather than being dropped or spawning unbounded work.
/// </remarks>
public sealed class RecordingWatcher : IDisposable
{
    private static readonly string[] AudioExtensions = [".wav", ".mp3"];

    private readonly string _folder;
    private readonly RecordingWatcherOptions _options;
    private readonly Channel<DiscoveredRecording> _channel;

    // Every path we have already queued. Guards against duplicate events and
    // against the periodic sweep re-reporting what the event stream caught.
    private readonly ConcurrentDictionary<string, byte> _seen = new(StringComparer.OrdinalIgnoreCase);

    // Paths currently being watched for stability, so two events for the same
    // growing file don't start two waiters.
    private readonly ConcurrentDictionary<string, byte> _settling = new(StringComparer.OrdinalIgnoreCase);

    private FileSystemWatcher? _watcher;
    private CancellationTokenSource? _cancellation;
    private Task? _sweepTask;

    public RecordingWatcher(string folder, RecordingWatcherOptions? options = null)
    {
        _folder = Path.GetFullPath(folder);
        _options = options ?? new RecordingWatcherOptions();

        // Unbounded because dropping a recording is worse than using memory:
        // each queued item is a path and a little metadata, not audio.
        _channel = Channel.CreateUnbounded<DiscoveredRecording>(new UnboundedChannelOptions
        {
            SingleReader = false,
            SingleWriter = false,
        });
    }

    /// <summary>Recordings ready to process. Consume with "await foreach".</summary>
    public ChannelReader<DiscoveredRecording> Recordings => _channel.Reader;

    /// <summary>
    /// Lets a path be discovered again, so the next sweep re-delivers it.
    /// </summary>
    /// <remarks>
    /// This is how a transient decode failure gets its retry without holding
    /// the queue. The pipeline leaves the file in the watched folder, forgets
    /// it here, and the periodic sweep (every <see cref="RecordingWatcherOptions.SweepInterval"/>)
    /// re-delivers it through the normal path -- including the settle wait,
    /// which is exactly what a still-being-written file needs more of.
    ///
    /// The alternative, sleeping between retries in the processing loop, was
    /// built first and taken out: the pipeline is serial, so a dead file's
    /// backoff made every live recording behind it wait. Re-delivery costs the
    /// queue nothing, and the sweep interval is the backoff.
    /// </remarks>
    public void Forget(string path) => _seen.TryRemove(path, out _);

    /// <summary>Raised when a file is seen but never settles, or can't be read.</summary>
    public event Action<string, string>? Skipped;

    public void Start(CancellationToken ct = default)
    {
        if (!Directory.Exists(_folder))
            throw new DirectoryNotFoundException($"Recordings folder not found: {_folder}");

        _cancellation = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var token = _cancellation.Token;

        _watcher = new FileSystemWatcher(_folder)
        {
            // Both matter: Created fires when the recorder opens the file, and
            // Renamed fires for recorders that write to a temp name first and
            // rename on completion.
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.Size | NotifyFilters.LastWrite,
            IncludeSubdirectories = _options.IncludeSubdirectories,

            // The largest buffer Windows allows. Does not make overflow
            // impossible, which is why the sweep below exists, but makes it rare.
            InternalBufferSize = 64 * 1024,
        };

        _watcher.Created += (_, e) => OnCandidate(e.FullPath, token);
        _watcher.Renamed += (_, e) => OnCandidate(e.FullPath, token);
        _watcher.Error += (_, e) => Skipped?.Invoke(_folder, $"Watcher error: {e.GetException().Message}");
        _watcher.EnableRaisingEvents = true;

        _sweepTask = Task.Run(() => SweepLoopAsync(token), token);
    }

    /// <summary>
    /// Periodically re-scans the folder for anything the event stream missed.
    /// </summary>
    private async Task SweepLoopAsync(CancellationToken ct)
    {
        // The first sweep picks up files that already existed. Everything after
        // is the safety net for dropped events.
        var first = true;

        try
        {
            while (!ct.IsCancellationRequested)
            {
                if (!first || _options.ProcessExisting)
                {
                    foreach (var path in EnumerateAudioFiles())
                    {
                        OnCandidate(path, ct);
                    }
                }
                else
                {
                    // Not processing existing files, but still record them as
                    // seen so a later sweep doesn't pick them up as "new".
                    foreach (var path in EnumerateAudioFiles()) _seen.TryAdd(path, 0);
                }

                first = false;
                await Task.Delay(_options.SweepInterval, ct);
            }
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown.
        }
        finally
        {
            _channel.Writer.TryComplete();
        }
    }

    private IEnumerable<string> EnumerateAudioFiles()
    {
        var search = _options.IncludeSubdirectories
            ? SearchOption.AllDirectories
            : SearchOption.TopDirectoryOnly;

        IEnumerable<string> files;
        try
        {
            files = Directory.EnumerateFiles(_folder, "*", search);
        }
        catch (DirectoryNotFoundException)
        {
            // The folder can disappear if a removable drive is unplugged. Report
            // nothing this round rather than crashing the sweep loop.
            yield break;
        }

        foreach (var file in files)
        {
            if (AudioExtensions.Contains(Path.GetExtension(file), StringComparer.OrdinalIgnoreCase))
                yield return file;
        }
    }

    /// <summary>
    /// Considers a path, and if it's new, starts waiting for it to finish writing.
    /// </summary>
    private void OnCandidate(string path, CancellationToken ct)
    {
        if (!AudioExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase)) return;
        if (_seen.ContainsKey(path)) return;

        // TryAdd returns false if another event already started settling this
        // file, which keeps us to one waiter per file.
        if (!_settling.TryAdd(path, 0)) return;

        _ = Task.Run(() => WaitForStableThenPublishAsync(path, ct), ct);
    }

    /// <summary>
    /// Waits for a file to stop growing, then publishes it.
    /// </summary>
    private async Task WaitForStableThenPublishAsync(string path, CancellationToken ct)
    {
        try
        {
            var deadline = DateTime.UtcNow + _options.StabilityTimeout;
            long lastSize = -1;
            var stableSince = DateTime.UtcNow;

            while (!ct.IsCancellationRequested)
            {
                if (DateTime.UtcNow > deadline)
                {
                    Skipped?.Invoke(path, "File never finished being written (timed out waiting).");
                    return;
                }

                long size;
                try
                {
                    var info = new FileInfo(path);
                    if (!info.Exists)
                    {
                        // Recorders sometimes create and immediately delete a
                        // file, e.g. a call that ends before any audio arrives.
                        return;
                    }
                    size = info.Length;
                }
                catch (IOException)
                {
                    // Locked mid-write. Try again shortly.
                    await Task.Delay(_options.PollInterval, ct);
                    continue;
                }

                if (size != lastSize)
                {
                    // Still growing -- restart the stability clock.
                    lastSize = size;
                    stableSince = DateTime.UtcNow;
                }
                else if (DateTime.UtcNow - stableSince >= _options.StableFor && size > 0)
                {
                    // Size has held steady. Confirm with an exclusive open: on
                    // Windows this fails while another process still has the
                    // file open for writing, which is the definitive check.
                    // Size alone is not enough, because a recorder can pause
                    // between writes for longer than our stability window.
                    if (CanOpenExclusively(path))
                    {
                        Publish(path, size);
                        return;
                    }
                }

                await Task.Delay(_options.PollInterval, ct);
            }
        }
        catch (OperationCanceledException)
        {
            // Shutting down.
        }
        finally
        {
            _settling.TryRemove(path, out _);
        }
    }

    private static bool CanOpenExclusively(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
            return true;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    private void Publish(string path, long size)
    {
        // Claim the path before writing, so a concurrent sweep cannot publish
        // the same file twice.
        if (!_seen.TryAdd(path, 0)) return;

        var metadata = RecordingFilename.Parse(path);
        _channel.Writer.TryWrite(new DiscoveredRecording(path, metadata, size));
    }

    public void Dispose()
    {
        _cancellation?.Cancel();

        if (_watcher is not null)
        {
            _watcher.EnableRaisingEvents = false;
            _watcher.Dispose();
        }

        try
        {
            _sweepTask?.Wait(TimeSpan.FromSeconds(2));
        }
        catch (AggregateException)
        {
            // Cancellation surfaces here during shutdown; nothing to do.
        }

        _channel.Writer.TryComplete();
        _cancellation?.Dispose();
    }
}
