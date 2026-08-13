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

    /// <summary>Where crash details are written.</summary>
    public static string CrashLogPath =>
        Path.Combine(Path.GetDirectoryName(Database.DefaultPath) ?? ".", "crash.log");

    public App()
    {
        InitializeComponent();

        // A XAML exception otherwise terminates the process with nothing but
        // an "Exception code 0xc000027b" in the Windows event log, which says
        // nothing about what actually went wrong. Writing the real exception
        // to a file makes support possible.
        UnhandledException += (_, e) =>
        {
            try
            {
                var directory = Path.GetDirectoryName(CrashLogPath);
                if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

                File.AppendAllText(CrashLogPath,
                    $"""

                    ===== {DateTime.Now:yyyy-MM-dd HH:mm:ss} =====
                    {e.Message}
                    {e.Exception}

                    """);
            }
            catch (IOException)
            {
                // Logging must never be the thing that crashes the crash handler.
            }
        };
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
        // Before anything else, and in particular before the database is
        // opened. A second instance that got as far as opening the database
        // would already be contending with the first for it.
        if (!Services.SingleInstance.ClaimOrHandOver("Radio Transcriber"))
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

        _window.Closed += (_, _) =>
        {
            // Remove the tray icon first; a leftover icon that does nothing
            // until the user hovers over it is a common and irritating bug.
            Main?.DisposeTray();
            Services.DigestScheduler.Instance.Stop();
            Services.BackupScheduler.Instance.Stop();

            // Stop transcribing before closing the database, or an in-flight
            // save would fail on a disposed connection.
            Services.MonitoringService.Instance.Stop();
            Database.Dispose();
        };

        _window.Activate();

        StartMonitoringIfConfigured();

        // Checks at startup as well as on its interval, so a digest missed
        // while the app was closed is still written.
        Services.DigestScheduler.Instance.Start();
        Services.BackupScheduler.Instance.Start();
    }
}
