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
    public bool Play(string path)
    {
        if (!File.Exists(path)) return false;

        Stop();

        try
        {
            _reader = new AudioFileReader(path);
            _output = new WaveOutEvent();
            _output.Init(_reader);

            _output.PlaybackStopped += (_, _) =>
            {
                NowPlaying = null;
                Stopped?.Invoke();
            };

            _output.Play();
            NowPlaying = path;
            return true;
        }
        catch (Exception)
        {
            // A corrupt or unsupported file should quietly fail to play, not
            // take the UI down.
            Stop();
            return false;
        }
    }

    public void Stop()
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
