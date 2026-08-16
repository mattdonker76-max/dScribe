// ---------------------------------------------------------------------------
// RecoverySweepTests.cs
//
// The sweep is what makes "quarantine immediately on unknown failures" a safe
// rule instead of a data-loss rule: disk-full, OOM and transient GPU faults
// all quarantine on first sight, and this is the mechanism that looks again.
// Of the first three recordings ever quarantined, two were perfectly good
// files lost to a bad moment - so the failure this guards against is real,
// not hypothetical.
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

    [Fact]
    public void Quarantined_recordings_are_returned_to_live()
    {
        Put(_folders.Failed, "a.mp3");
        Put(_folders.Failed, "b.wav");

        var result = RecoverySweep.Run(_folders, NoRows, NoRows);

        Assert.Equal(2, result.RetriedFromFailed);
        Assert.True(File.Exists(Path.Combine(_folders.Live, "a.mp3")));
        Assert.True(File.Exists(Path.Combine(_folders.Live, "b.wav")));
        Assert.Empty(Directory.GetFiles(_folders.Failed));
    }

    /// <summary>
    /// The crash window: audio moved to Transcribed, killed before the row was
    /// written. The file survived; the log never heard of it. It goes back.
    /// </summary>
    [Fact]
    public void A_transcribed_file_without_a_row_is_recovered()
    {
        Put(_folders.Transcribed, "orphan.mp3");

        var result = RecoverySweep.Run(_folders, NoRows, NoRows);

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

        var result = RecoverySweep.Run(_folders, Rows("done.mp3"), NoRows);

        Assert.Equal(0, result.RecoveredFromTranscribed);
        Assert.True(File.Exists(Path.Combine(_folders.Transcribed, "done.mp3")));
    }

    [Fact]
    public void Row_matching_ignores_case_because_ntfs_does()
    {
        Put(_folders.Transcribed, "MiXeD.mp3");

        var result = RecoverySweep.Run(_folders, Rows("mixed.MP3"), NoRows);

        Assert.Equal(0, result.RecoveredFromTranscribed);
    }

    /// <summary>
    /// Failed recordings go back even when they have a row: a row can exist
    /// from an earlier successful run of the same filename, and the file being
    /// in Failed means the latest attempt failed. Reprocessing is an upsert,
    /// so the worst case is an unchanged row.
    /// </summary>
    [Fact]
    public void Failed_recordings_are_retried_even_with_a_row()
    {
        Put(_folders.Failed, "failed-but-known.mp3");

        var result = RecoverySweep.Run(_folders, Rows("failed-but-known.mp3"), NoRows);

        Assert.Equal(1, result.RetriedFromFailed);
    }

    [Fact]
    public void Non_audio_files_are_ignored()
    {
        Put(_folders.Failed, "notes.txt");
        Put(_folders.Failed, "real.mp3");

        var result = RecoverySweep.Run(_folders, NoRows, NoRows);

        Assert.Equal(1, result.RetriedFromFailed);
        Assert.True(File.Exists(Path.Combine(_folders.Failed, "notes.txt")));
    }

    /// <summary>
    /// If a file of the same name is already waiting in Live, the one in
    /// quarantine is the duplicate - clobbering the live one to recover it
    /// would destroy the newer recording.
    /// </summary>
    [Fact]
    public void An_existing_live_file_is_never_overwritten()
    {
        Put(_folders.Live, "same.mp3");
        Put(_folders.Failed, "same.mp3");

        var result = RecoverySweep.Run(_folders, NoRows, NoRows);

        Assert.Equal(0, result.RetriedFromFailed);
        Assert.True(File.Exists(Path.Combine(_folders.Failed, "same.mp3")));
    }

    /// <summary>
    /// The quarantine's memory. A file whose bytes are known bad must not be
    /// re-attempted at every monitoring start forever, recording an identical
    /// failure each time - which is how a log stops being read. Only the
    /// user's deliberate manual retry clears the flag.
    /// </summary>
    [Fact]
    public void A_permanently_quarantined_file_is_left_in_failed()
    {
        Put(_folders.Failed, "corrupt.mp3");
        Put(_folders.Failed, "transient.mp3");

        var result = RecoverySweep.Run(_folders, NoRows, Rows("corrupt.mp3"));

        Assert.Equal(1, result.RetriedFromFailed);
        Assert.True(File.Exists(Path.Combine(_folders.Failed, "corrupt.mp3")));
        Assert.True(File.Exists(Path.Combine(_folders.Live, "transient.mp3")));
    }

    [Fact]
    public void Permanent_matching_ignores_case_because_ntfs_does()
    {
        Put(_folders.Failed, "CoRrUpT.mp3");

        var result = RecoverySweep.Run(_folders, NoRows, Rows("corrupt.MP3"));

        Assert.Equal(0, result.RetriedFromFailed);
    }

    [Fact]
    public void Empty_folders_sweep_to_nothing()
    {
        var result = RecoverySweep.Run(_folders, NoRows, NoRows);

        Assert.Equal(0, result.RetriedFromFailed);
        Assert.Equal(0, result.RecoveredFromTranscribed);
    }

    [Fact]
    public void A_missing_folder_does_not_throw()
    {
        Directory.Delete(_folders.Failed, recursive: true);

        var result = RecoverySweep.Run(_folders, NoRows, NoRows);

        Assert.Equal(0, result.RetriedFromFailed);
    }
}
