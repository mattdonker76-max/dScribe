using Microsoft.UI.Xaml;
using RadioTranscriber.Core.Data;

namespace RadioTranscriber.App;

public partial class App : Application
{
    private Window? _window;

    /// <summary>
    /// The open database, shared by every page.
    /// </summary>
    /// <remarks>
    /// Deliberately a single instance for the app's lifetime. SQLite handles
    /// concurrent reads fine in WAL mode, and opening a connection per page
    /// would multiply file handles for no benefit.
    ///
    /// This is a static property rather than dependency injection because the
    /// app is small and one shared service does not justify a container. If
    /// that changes, this is the seam to replace.
    /// </remarks>
    public static Database Database { get; private set; } = null!;

    public static TranscriptionRepository Repository { get; private set; } = null!;

    /// <summary>
    /// The main window, so pages can reach the shared status bar.
    /// </summary>
    /// <remarks>
    /// WinUI 3 has no <c>Window.Current</c> -- that was UWP, where an app had
    /// exactly one window. WinUI 3 supports several, so the app has to keep
    /// its own reference.
    /// </remarks>
    public static MainWindow? Main { get; private set; }

    /// <summary>
    /// Runs one cleanup step, recording rather than propagating any failure.
    /// </summary>
    /// <remarks>
    /// Shutdown is the worst place for an exception to travel. There is no UI
    /// left to report it, the user has already gone, and anything after it in
    /// the sequence silently does not happen.
    /// </remarks>
    private static void Shutdown(string what, Action step)
    {
        try
        {
            step();
        }
        catch (Exception ex)
        {
            LogShutdownProblem(what, ex);
        }
    }

    /// <summary>
    /// Records a shutdown failure where it can be found afterwards.
    /// </summary>
    /// <remarks>
    /// The same file the unhandled handler writes. A shutdown fault leaves no
    /// other trace: the process is going away, so a status message has nobody
    /// to show it to.
    /// </remarks>
    public static void LogShutdownProblem(string what, Exception ex) =>
        AppendCrashLog($"Shutdown step failed: {what}\n{ex}");

    /// <summary>Where crash details are written.</summary>
    public static string CrashLogPath =>
        Path.Combine(Path.GetDirectoryName(Database.DefaultPath) ?? ".", "crash.log");

    // A megabyte of stack traces is years of them. The cap exists for the
    // abnormal case: something throwing on a timer in a machine that runs
    // this app 24/7 and is never looked at.
    private const long CrashLogMaxBytes = 1024 * 1024;

    private static readonly object CrashLogGate = new();

    /// <summary>
    /// Appends one timestamped entry to crash.log, trimming the oldest half
    /// once the file outgrows its cap.
    /// </summary>
    /// <remarks>
    /// The single writer for what used to be four independent
    /// File.AppendAllText sites, none of which capped the file. Never throws:
    /// logging must never be the thing that crashes the crash handler.
    /// </remarks>
    public static void AppendCrashLog(string entry)
    {
        try
        {
            lock (CrashLogGate)
            {
                var directory = Path.GetDirectoryName(CrashLogPath);
                if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

                File.AppendAllText(CrashLogPath,
                    $"""

                    ===== {DateTime.Now:yyyy-MM-dd HH:mm:ss} =====
                    {entry}

                    """);

                var info = new FileInfo(CrashLogPath);
                if (info.Length <= CrashLogMaxBytes) return;

                // Keep the newest half, cut on an entry boundary so the file
                // never starts mid-stack-trace. Anchored to a line start:
                // bare "=====" would also match the end of a header line.
                var text = File.ReadAllText(CrashLogPath);
                var cut = text.IndexOf("\n=====", text.Length / 2, StringComparison.Ordinal);
                if (cut > 0) File.WriteAllText(CrashLogPath, text[(cut + 1)..]);
            }
        }
        catch (Exception)
        {
            // See the remark.
        }
    }

    public App()
    {
        InitializeComponent();

        // A XAML exception otherwise terminates the process with nothing but
        // an "Exception code 0xc000027b" in the Windows event log, which says
        // nothing about what actually went wrong. Writing the real exception
        // to a file makes support possible.
        UnhandledException += (_, e) => AppendCrashLog($"{e.Message}\n{e.Exception}");
    }

    /// <summary>
    /// Protects data when the Windows session is ending.
    /// </summary>
    /// <remarks>
    /// Called from <see cref="Services.SessionEnd"/> inside WM_ENDSESSION,
    /// where the process is about to be terminated on a short grace clock.
    /// The same steps as the Closed handler, minus the tray icon -- Windows
    /// clears the notification area itself on session end. Closing the
    /// database is the step that matters: it folds the write-ahead log back
    /// into the single file. Everything else here just keeps a scheduler from
    /// firing into a disposed database during the grace period.
    /// </remarks>
    public static void ProtectDataForSessionEnd()
    {
        Shutdown("stopping the digest scheduler", Services.DigestScheduler.Instance.Stop);
        Shutdown("stopping the backup scheduler", Services.BackupScheduler.Instance.Stop);
        Shutdown("stopping monitoring", Services.MonitoringService.Instance.Stop);
        Shutdown("closing the database", Database.Dispose);
    }

    /// <summary>
    /// Begins monitoring at launch when the user has asked for it.
    /// </summary>
    /// <remarks>
    /// Fire-and-forget on purpose: loading the model takes several seconds and
    /// blocking startup on it would leave the window unresponsive before the
    /// user has seen anything. Failures surface through the service's Problem
    /// event, which the Dashboard shows in the status bar.
    /// </remarks>
    private static void StartMonitoringIfConfigured()
    {
        if (!Services.AppSettings.Load().AutoStartMonitoring) return;
        if (Main is null) return;

        var dispatcher = Main.DispatcherQueue;
        _ = Services.MonitoringService.Instance.StartAsync(dispatcher);
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        // Diagnostic: writes one entry through the capped crash logger and
        // exits. Exists so the cap is provable from outside the process --
        // there is no other way to make this code path run on demand.
        if (Environment.GetCommandLineArgs().Contains("--test-crash-log"))
        {
            AppendCrashLog("Test entry (--test-crash-log).");
            Exit();
            return;
        }

        // Before anything else, and in particular before the database is
        // opened. A second instance that got as far as opening the database
        // would already be contending with the first for it.
        if (!Services.SingleInstance.ClaimOrHandOver("dScribe"))
        {
            Exit();
            return;
        }

        Database = Database.Open();
        Repository = new TranscriptionRepository(Database);

        // Must happen before any notification is shown.
        Services.NotificationService.Register();

        Main = new MainWindow();
        _window = Main;

        // Every step is isolated, because they used to share a fate.
        //
        // This ran as five bare statements. MonitoringService.Stop threw
        // RPC_E_WRONG_THREAD during shutdown, and because Database.Dispose came
        // after it in the same block, the database was never closed: the
        // write-ahead log was still sitting there at three quarters of a
        // megabyte afterwards. Nothing recorded that either, so it went
        // unnoticed until a crash log was read for an unrelated reason.
        //
        // Each of these is independent cleanup. One failing says nothing about
        // whether the next should run, and the database close is the one that
        // must happen whatever else went wrong.
        _window.Closed += (_, _) =>
        {
            // The tray icon goes first; a leftover icon that does nothing until
            // the user hovers over it is a common and irritating bug.
            Shutdown("removing the tray icon", () => Main?.DisposeTray());
            Shutdown("stopping the digest scheduler", Services.DigestScheduler.Instance.Stop);
            Shutdown("stopping the backup scheduler", Services.BackupScheduler.Instance.Stop);

            // Normally a no-op by now: the window's Closing handler stops
            // monitoring properly, awaited, before allowing the close. This
            // stays as a backstop for any path that reaches Closed without it.
            Shutdown("stopping monitoring", Services.MonitoringService.Instance.Stop);

            Shutdown("closing the database", Database.Dispose);
        };

        _window.Activate();

        StartMonitoringIfConfigured();

        // Checks at startup as well as on its interval, so a digest missed
        // while the app was closed is still written.
        Services.DigestScheduler.Instance.Start();
        Services.BackupScheduler.Instance.Start();
    }
}
