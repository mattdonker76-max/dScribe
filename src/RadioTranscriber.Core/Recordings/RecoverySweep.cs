// ---------------------------------------------------------------------------
// RecoverySweep.cs
//
// Runs when monitoring starts, and exists because quarantine used to be
// permanent: one failure moved a recording to Failed and nothing ever looked
// again. Of the first three files that ever landed there, two decode perfectly
// today - they were casualties of a moment (the app tearing down underneath
// them), not bad files, and they were only found because they broke an
// unrelated test. For an app whose job is capturing traffic that does not come
// back, silent permanent loss is the worst failure mode there is.
//
// The sweep also closes the crash window between "audio moved to Transcribed"
// and "row written to the database": a kill between those two steps leaves a
// recording that survived on disk but is missing from the log, in a folder
// nothing revisits.
//
// Recovery is deliberately nothing more than moving files back into Live. The
// watcher's periodic sweep then delivers them through the one normal path -
// settle wait, retry classification, quarantine on real corruption - instead
// of this code growing a second, slightly different processing pipeline. A
// genuinely corrupt file costs one re-attempt per session and goes straight
// back to Failed; a transient victim comes home. Re-processing is safe by
// construction, because the database save is an upsert keyed on filename.
// ---------------------------------------------------------------------------

namespace RadioTranscriber.Core.Recordings;

/// <param name="RetriedFromFailed">Quarantined recordings given another attempt.</param>
/// <param name="RecoveredFromTranscribed">Files in Transcribed that had no
/// database row - audio that survived a crash its bookkeeping did not.</param>
public sealed record RecoverySweepResult(int RetriedFromFailed, int RecoveredFromTranscribed);

public static class RecoverySweep
{
    /// <summary>
    /// Returns quarantined and orphaned recordings to Live for reprocessing.
    /// </summary>
    /// <param name="folders">The recording folders to sweep.</param>
    /// <param name="knownFilenames">Every filename the database has a row for.</param>
    /// <param name="permanentlyQuarantined">Filenames whose bytes are known
    /// bad. Skipped, or every monitoring start would re-attempt the same
    /// corrupt file forever and record an identical failure each time. The
    /// user's manual retry clears the flag when "try it anyway" is deliberate.</param>
    public static RecoverySweepResult Run(
        RecordingFolders folders,
        IReadOnlySet<string> knownFilenames,
        IReadOnlySet<string> permanentlyQuarantined)
    {
        var retried = MoveBack(folders.Failed, folders.Live,
            name => !permanentlyQuarantined.Contains(name));

        // Only files the database has never heard of. A Transcribed file WITH
        // a row is simply done, and one whose audio was later removed by
        // retention still has its transcript - neither needs anything.
        var recovered = MoveBack(folders.Transcribed, folders.Live,
            name => !knownFilenames.Contains(name));

        return new RecoverySweepResult(retried, recovered);
    }

    /// <summary>
    /// The user's "try it anyway": returns everything in Failed to Live, with
    /// no regard for the quarantine's memory.
    /// </summary>
    /// <remarks>
    /// The automatic sweep is deliberately unable to do this -- it skips files
    /// whose bytes are known bad, or every start would re-attempt the same
    /// corrupt file forever. Overriding that memory is a decision, so it
    /// belongs to a button, not a schedule. The caller clears the failure
    /// records alongside, so a file that fails again is judged fresh.
    /// </remarks>
    public static int RetryAllFailed(RecordingFolders folders) =>
        MoveBack(folders.Failed, folders.Live, _ => true);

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
