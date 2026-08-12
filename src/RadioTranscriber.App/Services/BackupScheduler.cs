// ---------------------------------------------------------------------------
// BackupScheduler.cs
//
// Writes a backup archive every so often, and prunes old ones.
//
// Same deliberately simple approach as DigestScheduler: a periodic check while
// the app runs, plus one at startup. A backup can therefore be late if the
// machine was off, but it cannot be silently missed, and there is no scheduled
// task or external state to fall out of step with the app.
//
// The pruning is not an afterthought. An automatic backup with no cap is how a
// well-meant feature quietly fills a disk, and each archive already contains
// the complete history, so old ones lose their value quickly.
// ---------------------------------------------------------------------------

using RadioTranscriber.Core.Data;

namespace RadioTranscriber.App.Services;

public sealed class BackupScheduler : IDisposable
{
    private static readonly Lazy<BackupScheduler> Shared = new(() => new BackupScheduler());
    public static BackupScheduler Instance => Shared.Value;

    /// <summary>Checked hourly; the interval itself is measured in days.</summary>
    private static readonly TimeSpan CheckInterval = TimeSpan.FromHours(1);

    private const string FilePrefix = "backup-";

    private Timer? _timer;

    /// <summary>Raised when a backup is written.</summary>
    public event Action<string>? BackupWritten;

    /// <summary>Raised when one fails, with a reason.</summary>
    public event Action<string>? BackupFailed;

    private BackupScheduler() { }

    public void Start()
    {
        _timer?.Dispose();
        _timer = new Timer(_ => Tick(), null, TimeSpan.FromMinutes(2), CheckInterval);
    }

    public void Stop()
    {
        _timer?.Dispose();
        _timer = null;
    }

    private void Tick()
    {
        try
        {
            var settings = AppSettings.Load();
            if (!settings.AutoBackupEnabled) return;

            var due = NextDueDate(settings);
            if (DateTime.Now < due) return;

            var path = Run(settings, automatic: true);
            if (path is not null) BackupWritten?.Invoke(path);
        }
        catch (Exception ex)
        {
            BackupFailed?.Invoke(ex.Message);
        }
    }

    /// <summary>
    /// When the next automatic backup is due, based on the newest existing one.
    /// </summary>
    /// <remarks>
    /// Derived from the files on disk rather than a stored timestamp. That
    /// keeps the schedule correct if the user deletes archives by hand, and
    /// means nothing has to be persisted or kept in step.
    /// </remarks>
    public DateTime NextDueDate(AppSettings settings)
    {
        var newest = ExistingBackups(settings).FirstOrDefault();

        return newest is null
            ? DateTime.MinValue   // none yet: due immediately
            : newest.LastWriteTime.AddDays(Math.Max(1, settings.AutoBackupIntervalDays));
    }

    /// <summary>Automatic backups, newest first.</summary>
    public static List<FileInfo> ExistingBackups(AppSettings settings)
    {
        if (!Directory.Exists(settings.BackupFolder)) return [];

        try
        {
            return new DirectoryInfo(settings.BackupFolder)
                .EnumerateFiles($"{FilePrefix}*.zip")
                .OrderByDescending(f => f.LastWriteTime)
                .ToList();
        }
        catch (IOException)
        {
            return [];
        }
    }

    /// <summary>
    /// Writes a backup now.
    /// </summary>
    /// <param name="automatic">Automatic backups are named for pruning and are
    /// subject to the keep limit; manual ones the user saves elsewhere are
    /// never touched by pruning.</param>
    public string? Run(AppSettings settings, bool automatic, IProgress<string>? progress = null)
    {
        Directory.CreateDirectory(settings.BackupFolder);

        var name = $"{FilePrefix}{DateTime.Now:yyyy-MM-dd-HHmm}.zip";
        var path = Path.Combine(settings.BackupFolder, name);

        BackupArchive.Export(
            App.Database,
            path,
            settings.ConfigFolder,
            settings.Folders.Transcribed,
            settings.AutoBackupIncludeAudio,
            AppVersion,
            progress);

        if (automatic) Prune(settings);

        return path;
    }

    /// <summary>
    /// Deletes the oldest automatic backups beyond the keep limit.
    /// </summary>
    private static void Prune(AppSettings settings)
    {
        var keep = Math.Max(1, settings.AutoBackupKeep);
        var backups = ExistingBackups(settings);

        foreach (var old in backups.Skip(keep))
        {
            try
            {
                old.Delete();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Locked or in use. It will be caught by the next prune.
            }
        }
    }

    private static string AppVersion =>
        System.Reflection.Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "1.0.0.0";

    public void Dispose() => Stop();
}
