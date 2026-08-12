// ---------------------------------------------------------------------------
// AudioPlayer.cs
//
// Plays a recording back, and plays the alert sound.
//
// Uses NAudio, which the engine already depends on for decoding, rather than
// WinUI's MediaPlayer. That avoids a second audio stack and means playback
// handles exactly the same files the transcriber can read.
// ---------------------------------------------------------------------------

using NAudio.Wave;

namespace RadioTranscriber.App.Services;

public sealed class AudioPlayer : IDisposable
{
    private static readonly Lazy<AudioPlayer> Shared = new(() => new AudioPlayer());
    public static AudioPlayer Instance => Shared.Value;

    private WaveOutEvent? _output;
    private AudioFileReader? _reader;

    /// <summary>Which recording is playing, or null when stopped.</summary>
    public string? NowPlaying { get; private set; }

    /// <summary>Raised when playback stops, for any reason.</summary>
    public event Action? Stopped;

    private AudioPlayer() { }

    /// <summary>
    /// Plays a file, replacing anything already playing.
    /// </summary>
    /// <remarks>
    /// Only one clip at a time on purpose: these are seconds-long radio
    /// transmissions, and overlapping them would be unintelligible.
    /// </remarks>
    public bool Play(string path) => Play(path, fromQueue: false);

    private bool Play(string path, bool fromQueue)
    {
        if (!File.Exists(path)) return false;

        // Starting a single clip abandons any queue, so pressing play on one
        // transmission does not leave a conversation running behind it.
        if (!fromQueue) _queue.Clear();

        StopDevice();

        try
        {
            _reader = new AudioFileReader(path);
            _output = new WaveOutEvent();
            _output.Init(_reader);

            _output.PlaybackStopped += (_, _) =>
            {
                NowPlaying = null;

                // Advance the conversation, or report the stop.
                if (_queue.Count > 0) PlayNextInQueue();
                else Stopped?.Invoke();
            };

            _output.Play();
            NowPlaying = path;
            return true;
        }
        catch (Exception)
        {
            // A corrupt or unsupported file should quietly fail to play, not
            // take the UI down.
            StopDevice();
            return false;
        }
    }

    /// <summary>
    /// Stops the output device without clearing the queue.
    /// </summary>
    /// <remarks>
    /// Separate from <see cref="Stop"/> so advancing between clips does not
    /// discard the rest of the conversation.
    /// </remarks>
    private void StopDevice()
    {
        // Order matters: stop the device before disposing the reader it is
        // pulling from, or NAudio can read from a disposed stream.
        _output?.Stop();
        _output?.Dispose();
        _output = null;

        _reader?.Dispose();
        _reader = null;

        NowPlaying = null;
    }

    private readonly Queue<string> _queue = new();

    /// <summary>True while a conversation is playing through.</summary>
    public bool IsPlayingQueue => _queue.Count > 0;

    /// <summary>
    /// Plays a series of recordings back to back.
    /// </summary>
    /// <remarks>
    /// This is how an incident is actually reviewed: single transmissions are
    /// fragments, and clicking play on each one in turn is exactly the friction
    /// that stops people listening at all.
    ///
    /// Missing files are skipped rather than stopping the run -- retention may
    /// have removed part of an older exchange, and the rest is still worth
    /// hearing.
    /// </remarks>
    public void PlayAll(IEnumerable<string> paths)
    {
        Stop();

        _queue.Clear();
        foreach (var path in paths.Where(File.Exists)) _queue.Enqueue(path);

        PlayNextInQueue();
    }

    private void PlayNextInQueue()
    {
        while (_queue.Count > 0)
        {
            var next = _queue.Dequeue();
            if (Play(next, fromQueue: true)) return;
        }

        // Queue exhausted; tell listeners so any "playing" button resets.
        Stopped?.Invoke();
    }

    /// <summary>Stops playback and abandons any queued conversation.</summary>
    public void Stop()
    {
        _queue.Clear();
        StopDevice();
    }

    /// <summary>
    /// Plays the alert tone.
    /// </summary>
    /// <remarks>
    /// Uses a Windows system sound rather than a bundled audio file. It
    /// respects the user's sound scheme and their "mute system sounds"
    /// setting, and it ships nothing we would need to licence.
    /// </remarks>
    public static void PlayAlertSound()
    {
        try
        {
            System.Media.SystemSounds.Exclamation.Play();
        }
        catch (Exception)
        {
            // No audio device, or sounds disabled. Not worth reporting.
        }
    }

    public void Dispose() => Stop();
}
