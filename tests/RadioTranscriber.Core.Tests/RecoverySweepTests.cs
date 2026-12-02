// ---------------------------------------------------------------------------
// RecoverySweepTests.cs
//
// The sweep now does exactly one job: close the crash window between "audio
// moved to Transcribed" and "row written to the database". A kill between
// those two steps leaves a recording that survived on disk but is missing
// from the log, in a folder nothing revisits - this finds those orphans and
// gives them back to the watcher.
//
// It deliberately does NOT touch Failed. That auto-retry existed once, and
// August 2026 showed the cost: re-feeding a file the app had already given up
// on -- including through a "try it anyway" button that ignored even known-bad
// bytes -- was exactly what could wedge the one shared transcription engine
// every other call depends on. A failed recording now stays exactly where it
// landed; the tests below hold the sweep to that.
// ---------------------------------------------------------------------------

using RadioTranscriber.Core.Recordings;
using Xunit;

namespace RadioTranscriber.Core.Tests;

public class RecoverySweepTests : IDisposable
{
    private readonly string _root;
    private readonly RecordingFolders _folders;

    public RecoverySweepTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "sweep-" + Guid.NewGuid().ToString("N")[..8]);
        _folders = new RecordingFolders(_root);
        _folders.EnsureCreated();
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
        GC.SuppressFinalize(this);
    }

    private void Put(string folder, string name) =>
        File.WriteAllBytes(Path.Combine(folder, name), [1, 2, 3]);

    private static readonly IReadOnlySet<string> NoRows =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    private static IReadOnlySet<string> Rows(params string[] names) =>
        new HashSet<string>(names, StringComparer.OrdinalIgnoreCase);

    // -----------------------------------------------------------------------
    // Failed is left alone
    // -----------------------------------------------------------------------

    /// <summary>
    /// The core behaviour change: nothing in Failed moves, no matter how the
    /// database sees it. There is no longer a way for the sweep to put a
    /// known-bad or even a merely unlucky file back in front of the live
    /// engine on its own.
    /// </summary>
    [Fact]
    public void Failed_recordings_are_left_in_place()
    {
        Put(_folders.Failed, "a.mp3");
        Put(_folders.Failed, "b.wav");

        var result = RecoverySweep.Run(_folders, NoRows);

        Assert.True(File.Exists(Path.Combine(_folders.Failed, "a.mp3")));
        Assert.True(File.Exists(Path.Combine(_folders.Failed, "b.wav")));
        Assert.False(File.Exists(Path.Combine(_folders.Live, "a.mp3")));
        Assert.False(File.Exists(Path.Combine(_folders.Live, "b.wav")));
    }

    /// <summary>
    /// Even a file the database already has a row for -- which used to be the
    /// signal that a retry was "safe" because reprocessing is an upsert --
    /// still stays in Failed. The database having heard of the filename before
    /// says nothing about whether the bytes in Failed right now are good.
    /// </summary>
    [Fact]
    public void Failed_recordings_are_left_in_place_even_with_a_known_row()
    {
        Put(_folders.Failed, "failed-but-known.mp3");

        var result = RecoverySweep.Run(_folders, Rows("failed-but-known.mp3"));

        Assert.True(File.Exists(Path.Combine(_folders.Failed, "failed-but-known.mp3")));
    }

    // -----------------------------------------------------------------------
    // Transcribed orphans are recovered
    // -----------------------------------------------------------------------

    /// <summary>
    /// The crash window: audio moved to Transcribed, killed before the row was
    /// written. The file survived; the log never heard of it. It goes back.
    /// </summary>
    [Fact]
    public void A_transcribed_file_without_a_row_is_recovered()
    {
        Put(_folders.Transcribed, "orphan.mp3");

        var result = RecoverySweep.Run(_folders, NoRows);

        Assert.Equal(1, result.RecoveredFromTranscribed);
        Assert.True(File.Exists(Path.Combine(_folders.Live, "orphan.mp3")));
    }

    /// <summary>
    /// The overwhelmingly common case: a Transcribed file WITH a row is simply
    /// done. Moving it would re-transcribe the entire archive on every start.
    /// </summary>
    [Fact]
    public void A_transcribed_file_with_a_row_is_left_alone()
    {
        Put(_folders.Transcribed, "done.mp3");

        var result = RecoverySweep.Run(_folders, Rows("done.mp3"));

        Assert.Equal(0, result.RecoveredFromTranscribed);
        Assert.True(File.Exists(Path.Combine(_folders.Transcribed, "done.mp3")));
    }

    [Fact]
    public void Row_matching_ignores_case_because_ntfs_does()
    {
        Put(_folders.Transcribed, "MiXeD.mp3");

        var result = RecoverySweep.Run(_folders, Rows("mixed.MP3"));

        Assert.Equal(0, result.RecoveredFromTranscribed);
    }

    [Fact]
    public void Non_audio_files_in_transcribed_are_ignored()
    {
        Put(_folders.Transcribed, "notes.txt");
        Put(_folders.Transcribed, "real.mp3");

        var result = RecoverySweep.Run(_folders, NoRows);

        Assert.Equal(1, result.RecoveredFromTranscribed);
        Assert.True(File.Exists(Path.Combine(_folders.Transcribed, "notes.txt")));
    }

    /// <summary>
    /// If a file of the same name is already waiting in Live, the orphan is
    /// the duplicate - clobbering the live one to recover it would destroy
    /// the newer recording.
    /// </summary>
    [Fact]
    public void An_existing_live_file_is_never_overwritten()
    {
        Put(_folders.Live, "same.mp3");
        Put(_folders.Transcribed, "same.mp3");

        var result = RecoverySweep.Run(_folders, NoRows);

        Assert.Equal(0, result.RecoveredFromTranscribed);
        Assert.True(File.Exists(Path.Combine(_folders.Transcribed, "same.mp3")));
    }

    // -----------------------------------------------------------------------
    // Edge cases
    // -----------------------------------------------------------------------

    [Fact]
    public void Empty_folders_sweep_to_nothing()
    {
        var result = RecoverySweep.Run(_folders, NoRows);

        Assert.Equal(0, result.RecoveredFromTranscribed);
    }

    [Fact]
    public void A_missing_transcribed_folder_does_not_throw()
    {
        Directory.Delete(_folders.Transcribed, recursive: true);

        var result = RecoverySweep.Run(_folders, NoRows);

        Assert.Equal(0, result.RecoveredFromTranscribed);
    }
}
