// ---------------------------------------------------------------------------
// TestFixtures.cs
//
// Helpers the tests share: a synthetic WAV writer, and the lookup that finds
// real recordings when this machine has some.
// ---------------------------------------------------------------------------

namespace RadioTranscriber.Core.Tests;

/// <summary>
/// A throwaway 16-bit PCM WAV file, deleted when the test finishes.
/// </summary>
/// <remarks>
/// Written by hand rather than with NAudio so the test does not depend on the
/// library it is checking -- if NAudio's writer and reader shared a bug, a
/// round trip through both would agree with itself and prove nothing.
///
/// WAV rather than MP3 because encoding MP3 needs LAME, which is LGPL and
/// therefore banned by CLAUDE.md. That is also why the VBR MP3 case can only be
/// covered by real recordings.
/// </remarks>
public sealed class TempWav : IDisposable
{
    public string Path { get; }

    private TempWav(string path) => Path = path;

    public static TempWav OfSeconds(double seconds, int sampleRate = 16000, int channels = 1)
    {
        var path = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(), $"fixture-{Guid.NewGuid():N}.wav");

        var frames = (int)(seconds * sampleRate);
        var dataBytes = frames * channels * 2;

        using var stream = File.Create(path);
        using var w = new BinaryWriter(stream);

        w.Write("RIFF"u8.ToArray());
        w.Write(36 + dataBytes);
        w.Write("WAVE"u8.ToArray());

        w.Write("fmt "u8.ToArray());
        w.Write(16);                                    // PCM header size
        w.Write((short)1);                              // PCM
        w.Write((short)channels);
        w.Write(sampleRate);
        w.Write(sampleRate * channels * 2);             // byte rate
        w.Write((short)(channels * 2));                 // block align
        w.Write((short)16);                             // bits per sample

        w.Write("data"u8.ToArray());
        w.Write(dataBytes);

        // A quiet tone rather than silence, so silence trimming has something
        // to keep and the duration assertions mean something.
        for (var i = 0; i < frames; i++)
        {
            var value = (short)(8000 * Math.Sin(i * 2 * Math.PI * 440 / sampleRate));
            for (var c = 0; c < channels; c++) w.Write(value);
        }

        return new TempWav(path);
    }

    public void Dispose()
    {
        try { if (File.Exists(Path)) File.Delete(Path); } catch (IOException) { }
        GC.SuppressFinalize(this);
    }
}

/// <summary>
/// Finds real recordings to test the decoder against, if this machine has any.
/// </summary>
/// <remarks>
/// They are deliberately not in git. They are the user's own radio traffic --
/// thousands of files, and not ours to redistribute -- so the tests that need
/// them skip rather than fail on a fresh clone. Skipping is visible in the run
/// summary; passing would not be, and would claim the VBR guard had been
/// checked when it had not run at all.
///
/// Set RT_SAMPLE_AUDIO to point somewhere else.
/// </remarks>
public static class SampleRecordings
{
    public const string WhyMissing =
        "No sample recordings found. These tests need real MP3s, which are not in git. "
      + "Put some under Radio-Data in the repository, or set RT_SAMPLE_AUDIO to a folder "
      + "containing .mp3 files.";

    /// <summary>
    /// How many recordings the app itself quarantined as unprocessable.
    /// </summary>
    /// <remarks>
    /// Surfaced so their exclusion below cannot be silent. A growing Failed
    /// folder is worth knowing about; it is just not evidence that the decoder
    /// is broken, which is what these tests are asking about.
    /// </remarks>
    public static int Quarantined
    {
        get
        {
            var folder = Locate();
            if (folder is null) return 0;

            var failed = Path.Combine(folder, "Failed");
            if (!Directory.Exists(failed)) return 0;

            try { return Directory.EnumerateFiles(failed, "*.mp3").Count(); }
            catch (IOException) { return 0; }
            catch (UnauthorizedAccessException) { return 0; }
        }
    }

    public static IReadOnlyList<string> Take(int count)
    {
        var folder = Locate();
        if (folder is null) return [];

        try
        {
            return Directory
                .EnumerateFiles(folder, "*.mp3", SearchOption.AllDirectories)

                // Skip the app's own quarantine folder.
                //
                // Anything in Failed is a recording the pipeline already
                // refused, so feeding it to "does the decoder read real
                // recordings in full" makes the test fail for a reason it was
                // never asking about. This is not hypothetical: running
                // monitoring once put three undecodable clips in there and all
                // three audio tests went red, describing a corrupt input as a
                // decoder fault.
                //
                // Deliberately not silent - see Quarantined above, which the
                // tests report so a growing Failed folder stays visible.
                .Where(p => !IsUnder(p, folder, "Failed"))
                .Take(count)
                .ToList();
        }
        catch (IOException)
        {
            return [];
        }
        catch (UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static bool IsUnder(string path, string root, string subfolder)
    {
        var relative = Path.GetRelativePath(root, path);

        return relative
            .Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            .Any(segment => segment.Equals(subfolder, StringComparison.OrdinalIgnoreCase));
    }

    private static string? Locate()
    {
        var configured = Environment.GetEnvironmentVariable("RT_SAMPLE_AUDIO");
        if (!string.IsNullOrWhiteSpace(configured) && Directory.Exists(configured)) return configured;

        // Walk up from the test binaries looking for the repository, which is
        // where a developer's own recordings sit.
        var dir = new DirectoryInfo(AppContext.BaseDirectory);

        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "Radio-Data");
            if (Directory.Exists(candidate)) return candidate;

            dir = dir.Parent;
        }

        return null;
    }
}
