// ---------------------------------------------------------------------------
// RecoverySweep.cs
//
// Runs when monitoring starts, and closes one specific crash window: the gap
// between "audio moved to Transcribed" and "row written to the database". A
// kill between those two steps leaves a recording that survived on disk but
// is missing from the log, in a folder nothing revisits. This sweep finds
// those orphans and gives them back to the watcher.
//
// Recordings that ended up in Failed are left alone. This used to auto-retry
// them, on the theory that a corrupt file costs one harmless re-attempt per
// session. August 2026 showed the real cost: re-feeding a file the app had
// already given up on -- including through the Dashboard's "try it anyway"
// button, which retried even bytes already known to be bad -- was exactly
// what could wedge the one shared transcription engine every other call
// depends on, for everyone, until the app was restarted by hand. A failed
// call gets a visible "Error transcribing" card and its failure is logged
// with a timestamp; nothing feeds it back in.
//
// Recovery is deliberately nothing more than moving files back into Live. The
// watcher's periodic sweep then delivers them through the one normal path -
// settle wait, retry classification - instead of this code growing a second,
// slightly different processing pipeline. Re-processing is safe by
// construction, because the database save is an upsert keyed on filename.
// ---------------------------------------------------------------------------

namespace RadioTranscriber.Core.Recordings;

/// <param name="RecoveredFromTranscribed">Files in Transcribed that had no
/// database row - audio that survived a crash its bookkeeping did not.</param>
public sealed record RecoverySweepResult(int RecoveredFromTranscribed);

public static class RecoverySweep
{
    /// <summary>
    /// Returns orphaned recordings to Live for reprocessing.
    /// </summary>
    /// <param name="folders">The recording folders to sweep.</param>
    /// <param name="knownFilenames">Every filename the database has a row for.</param>
    public static RecoverySweepResult Run(
        RecordingFolders folders,
        IReadOnlySet<string> knownFilenames)
    {
        // Only files the database has never heard of. A Transcribed file WITH
        // a row is simply done, and one whose audio was later removed by
        // retention still has its transcript - neither needs anything.
        var recovered = MoveBack(folders.Transcribed, folders.Live,
            name => !knownFilenames.Contains(name));

        return new RecoverySweepResult(recovered);
    }

    private static int MoveBack(string from, string to, Func<string, bool> shouldMove)
    {
        if (!Directory.Exists(from)) return 0;

        var moved = 0;

        foreach (var path in Directory.EnumerateFiles(from))
        {
            var name = Path.GetFileName(path);

            if (!RecordingFolders.IsAudioFile(name)) continue;
            if (!shouldMove(name)) continue;

            var destination = Path.Combine(to, name);

            try
            {
                // Never overwrite: if a file of the same name is somehow
                // already waiting in Live, the one here is the duplicate, and
                // clobbering the live one to prove it would be absurd.
                if (File.Exists(destination)) continue;

                File.Move(path, destination);
                moved++;
            }
            catch (IOException)
            {
                // A locked or vanishing file stays where it is and gets its
                // chance on the next start. The sweep must never take the
                // whole startup down over one file.
            }
            catch (UnauthorizedAccessException)
            {
                // Same reasoning.
            }
        }

        return moved;
    }
}
