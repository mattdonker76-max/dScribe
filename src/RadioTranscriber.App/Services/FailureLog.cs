// ---------------------------------------------------------------------------
// FailureLog.cs
//
// The human-readable half of the failure record. The database table is what
// the sweep and the UI consult; this file is what a person reads when asked
// "has anything been failing?", and what gets pasted into a support thread.
//
// Its own file, deliberately. crash.log answers "why did the process die";
// mixing "a recording would not decode" into it buries the rare fatal entry
// under the routine ones, and the two need different retention. This one is
// capped, because a 24/7 app appending forever is a slow disk leak.
// ---------------------------------------------------------------------------

using RadioTranscriber.Core.Data;

namespace RadioTranscriber.App.Services;

public static class FailureLog
{
    /// <summary>Beside the database and crash.log, where support can find it.</summary>
    public static string Path =>
        System.IO.Path.Combine(
            System.IO.Path.GetDirectoryName(Database.DefaultPath) ?? ".", "failures.log");

    // Half a megabyte of one-line entries is years of ordinary failure volume;
    // the cap exists for the abnormal case, a recorder misconfiguration
    // spewing bad files for a week.
    private const long MaxBytes = 512 * 1024;

    private static readonly object Gate = new();

    /// <summary>
    /// Appends one failure, trimming the oldest half of the file if it has
    /// outgrown its cap.
    /// </summary>
    /// <remarks>
    /// Never throws: a failure to log a failure has nowhere useful to go, and
    /// must not disturb the monitoring that is still working.
    /// </remarks>
    public static void Append(string fileName, Exception error)
    {
        try
        {
            lock (Gate)
            {
                var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {error.GetType().Name}  {fileName}  {OneLine(error.Message)}{Environment.NewLine}";
                File.AppendAllText(Path, line);

                var info = new FileInfo(Path);
                if (info.Length <= MaxBytes) return;

                // Keep the newest half, cut on a line boundary. Newest entries
                // are the ones a support conversation is about.
                var lines = File.ReadAllLines(Path);
                File.WriteAllLines(Path, lines.Skip(lines.Length / 2));
            }
        }
        catch (Exception)
        {
            // See the remark.
        }
    }

    private static string OneLine(string message) =>
        message.Replace("\r", " ").Replace("\n", " ");
}
