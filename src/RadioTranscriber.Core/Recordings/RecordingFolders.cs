// ---------------------------------------------------------------------------
// RecordingFolders.cs
//
// The working folders, all under one configurable root:
//
//   <root>\Live           SDR software writes here; anything present is queued
//   <root>\Transcribed    moved here once transcribed successfully
//   <root>\Failed         moved here when processing failed (optional)
//   <root>\Daily Digest   generated HTML digests
//
// One root rather than four independent settings. Four paths could be set
// inconsistently -- pointing Transcribed at the same folder as Live would make
// the app reprocess its own output forever -- and there is no reason a user
// would want them scattered.
//
// The split earns its place beyond tidiness:
//
//   * Pending becomes trivially correct. Files in Live ARE the backlog, so no
//     filename matching against the database is needed to know what is
//     outstanding.
//   * Retention becomes safe. It only ever touches Transcribed, so audio that
//     has not been transcribed cannot be deleted by a retention setting.
// ---------------------------------------------------------------------------

namespace RadioTranscriber.Core.Recordings;

public sealed class RecordingFolders
{
    public const string LiveName = "Live";
    public const string TranscribedName = "Transcribed";
    public const string FailedName = "Failed";
    public const string DigestName = "Daily Digest";

    public string Root { get; }

    public RecordingFolders(string root)
    {
        Root = Path.GetFullPath(root);
    }

    /// <summary>Where the SDR software writes. Everything here is unprocessed.</summary>
    public string Live => Path.Combine(Root, LiveName);

    /// <summary>Audio kept after transcription. Retention applies here only.</summary>
    public string Transcribed => Path.Combine(Root, TranscribedName);

    /// <summary>Recordings that could not be processed.</summary>
    public string Failed => Path.Combine(Root, FailedName);

    /// <summary>Generated daily digests.</summary>
    public string DailyDigest => Path.Combine(Root, DigestName);

    /// <summary>
    /// Where recordings live when the user has not chosen a location.
    /// </summary>
    /// <remarks>
    /// Under Documents rather than app data or the drive root. Users have to
    /// point their SDR software at the Live folder by hand and will browse the
    /// audio themselves, so it must be somewhere they can find and reach --
    /// which rules out AppData. A path at the root of C: needs permissions a
    /// standard user may not have, and writing there is poor manners for a
    /// packaged application.
    /// </remarks>
    public static string DefaultRoot => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        "dScribe");

    /// <summary>
    /// Whether a filename is one of the audio formats this app processes.
    /// </summary>
    /// <remarks>
    /// Shared by the watcher and the recovery sweep so the two can never
    /// disagree about what counts as a recording.
    /// </remarks>
    public static bool IsAudioFile(string fileName)
    {
        var extension = Path.GetExtension(fileName);

        return extension.Equals(".wav", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".mp3", StringComparison.OrdinalIgnoreCase);
    }

    public void EnsureCreated()
    {
        foreach (var folder in new[] { Live, Transcribed, Failed, DailyDigest })
        {
            Directory.CreateDirectory(folder);
        }
    }

    /// <summary>
    /// Moves a processed recording out of Live.
    /// </summary>
    /// <remarks>
    /// Returns the file's new path, or the original path if the move could not
    /// be made. Failing to move is never fatal: the transcript is already
    /// safe, and leaving the audio in Live means the next sweep will simply
    /// find it again rather than the recording being lost.
    ///
    /// A name collision is resolved by suffixing rather than overwriting.
    /// Recorders do reuse names -- two calls in the same second differ only by
    /// a "_V2" suffix -- and silently overwriting one recording with another
    /// would be the worst possible outcome here.
    /// </remarks>
    public string MoveOut(string sourcePath, bool succeeded, bool useFailedFolder = true)
    {
        // When the Failed folder is switched off, unsuccessful recordings stay
        // in Live so the user can see and retry them.
        if (!succeeded && !useFailedFolder) return sourcePath;

        var destinationFolder = succeeded ? Transcribed : Failed;

        try
        {
            Directory.CreateDirectory(destinationFolder);

            var target = Path.Combine(destinationFolder, Path.GetFileName(sourcePath));
            target = MakeUnique(target);

            File.Move(sourcePath, target);
            return target;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Locked, or the destination is unwritable. Leave it where it is.
            return sourcePath;
        }
    }

    /// <summary>
    /// Finds a free filename, appending " (2)", " (3)" and so on.
    /// </summary>
    private static string MakeUnique(string path)
    {
        if (!File.Exists(path)) return path;

        var directory = Path.GetDirectoryName(path)!;
        var name = Path.GetFileNameWithoutExtension(path);
        var extension = Path.GetExtension(path);

        for (var i = 2; i < 1000; i++)
        {
            var candidate = Path.Combine(directory, $"{name} ({i}){extension}");
            if (!File.Exists(candidate)) return candidate;
        }

        // Astronomically unlikely; fall back to a timestamp rather than loop.
        return Path.Combine(directory, $"{name} ({DateTime.Now.Ticks}){extension}");
    }

    /// <summary>
    /// Counts and sizes the audio waiting in Live.
    /// </summary>
    /// <remarks>
    /// This is what the Dashboard's Pending figure becomes: a directory
    /// listing, not a database comparison. Everything in Live is by definition
    /// not yet transcribed.
    /// </remarks>
    public (int Count, long Bytes) PendingUsage() => Usage(Live);

    public (int Count, long Bytes) TranscribedUsage() => Usage(Transcribed);

    public (int Count, long Bytes) FailedUsage() => Usage(Failed);

    private static (int Count, long Bytes) Usage(string folder)
    {
        if (!Directory.Exists(folder)) return (0, 0);

        try
        {
            var files = new DirectoryInfo(folder)
                .EnumerateFiles("*", SearchOption.TopDirectoryOnly)
                .Where(f => f.Extension.Equals(".wav", StringComparison.OrdinalIgnoreCase)
                            || f.Extension.Equals(".mp3", StringComparison.OrdinalIgnoreCase))
                .ToList();

            return (files.Count, files.Sum(f => f.Length));
        }
        catch (IOException)
        {
            return (0, 0);
        }
    }
}
