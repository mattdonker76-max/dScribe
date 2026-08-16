using System.Reflection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using RadioTranscriber.App.Pages;
using RadioTranscriber.App.Services;
using RadioTranscriber.Core;

namespace RadioTranscriber.App;

public sealed partial class MainWindow : Window
{
    /// <summary>
    /// Maps a navigation item's Tag to the page it shows. A dictionary rather
    /// than a switch so adding a page is a one-line change here plus the XAML
    /// entry, with no risk of the two drifting apart.
    /// </summary>
    private static readonly Dictionary<string, Type> Pages = new()
    {
        ["dashboard"] = typeof(DashboardPage),
        ["transcripts"] = typeof(TranscriptsPage),
        ["alerts"] = typeof(AlertsPage),
        ["statistics"] = typeof(StatisticsPage),
        ["talkgroups"] = typeof(TalkgroupsPage),
        ["logbook"] = typeof(LogbookPage),
        ["files"] = typeof(TranscribeFilesPage),
        ["settings"] = typeof(SettingsPage),
    };

    public MainWindow()
    {
        InitializeComponent();

        Title = "dScribe";
        ExtendsContentIntoTitleBar = false;

        RestoreOrSetInitialSize();
        TrackBounds();

        var version = Assembly.GetExecutingAssembly().GetName().Version;
        VersionText.Text = version is null ? "" : $"v{version.Major}.{version.Minor}";

        ShowDeviceStatus();

        // A page that throws while loading otherwise takes the whole
        // application down. One broken screen should cost the user that
        // screen, not their monitoring session.
        ContentFrame.NavigationFailed += (_, e) =>
        {
            e.Handled = true;
            SetStatus($"Could not open that page: {e.Exception.Message}", "AlertHighBrush");
        };

        ContentFrame.Navigate(typeof(DashboardPage));

        SetUpTray();

        // Windows shutting down, restarting, or signing out does not run the
        // normal Closing/Closed pipeline; this is the hook that protects data.
        _sessionEnd = new SessionEnd(WinRT.Interop.WindowNative.GetWindowHandle(this));
        _sessionEnd.SessionEnding += App.ProtectDataForSessionEnd;
    }

    private readonly SessionEnd _sessionEnd;

    /// <summary>
    /// Reopens the window where it was last time, or sizes it for a first
    /// launch if that place is no longer there.
    /// </summary>
    /// <remarks>
    /// The fallback is the interesting half. See <see cref="WindowPlacement"/>
    /// for why a remembered position is never trusted without checking it.
    /// </remarks>
    private void RestoreOrSetInitialSize()
    {
        // Catching everything is deliberate, and was earned. This runs inside
        // the constructor, so anything thrown here takes the app down before it
        // has a window or any way to say why -- which is exactly what an
        // unrelated WinRT interop fault in the display lookup did. Reopening in
        // the wrong place is a small annoyance; not opening at all is not.
        try
        {
            if (WindowPlacement.TryRestore(AppWindow, AppSettings.Load().WindowBounds)) return;
        }
        catch (Exception ex)
        {
            // Recorded rather than swallowed. A silent catch here cost real
            // time: the app fell back to first-launch sizing and looked like it
            // had simply ignored the saved position, with nothing anywhere to
            // say an exception had happened at all.
            try
            {
                File.AppendAllText(App.CrashLogPath,
                    $"{Environment.NewLine}===== {DateTime.Now:yyyy-MM-dd HH:mm:ss} =====" +
                    $"{Environment.NewLine}Could not restore the window position; " +
                    $"opening on the primary display instead.{Environment.NewLine}{ex}{Environment.NewLine}");
            }
            catch (Exception)
            {
                // Nothing useful left to do if even the log cannot be written.
            }
        }

        SetInitialSize();
    }

    /// <summary>
    /// The window's restored-down rectangle, kept current while it runs.
    /// </summary>
    /// <remarks>
    /// Tracked rather than read at closing time because a maximised window
    /// reports the maximised rectangle, and saving that would mean un-maximising
    /// a reopened window snapped it to full screen size instead of the size the
    /// user had chosen.
    /// </remarks>
    private Windows.Graphics.RectInt32 _normalBounds;

    private void TrackBounds()
    {
        _normalBounds = new Windows.Graphics.RectInt32(
            AppWindow.Position.X, AppWindow.Position.Y,
            AppWindow.Size.Width, AppWindow.Size.Height);

        AppWindow.Changed += (sender, args) =>
        {
            if (!args.DidPositionChange && !args.DidSizeChange) return;
            if (sender.Presenter is not Microsoft.UI.Windowing.OverlappedPresenter presenter) return;
            if (presenter.State != Microsoft.UI.Windowing.OverlappedPresenterState.Restored) return;

            _normalBounds = new Windows.Graphics.RectInt32(
                sender.Position.X, sender.Position.Y,
                sender.Size.Width, sender.Size.Height);
        };
    }

    /// <summary>Records where the window is, so the next launch can reopen there.</summary>
    private void SaveBounds()
    {
        try
        {
            var handle = WinRT.Interop.WindowNative.GetWindowHandle(this);

            var settings = AppSettings.Load();
            settings.WindowBounds = new WindowBounds
            {
                X = _normalBounds.X,
                Y = _normalBounds.Y,
                Width = _normalBounds.Width,
                Height = _normalBounds.Height,
                Maximized = AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter p
                            && p.State == Microsoft.UI.Windowing.OverlappedPresenterState.Maximized,
                Dpi = GetDpiForWindow(handle),
            };
            settings.Save();
        }
        catch (Exception)
        {
            // Losing the remembered position is a triviality; failing to close
            // because the settings file was momentarily locked is not.
        }
    }

    /// <summary>
    /// Opens the window at a comfortable size on whatever display it lands on.
    /// </summary>
    /// <remarks>
    /// WinUI opens a small default window; this app shows a sidebar plus a row
    /// of stat cards and needs real width to avoid wrapping on first launch.
    ///
    /// The size has to be converted, because AppWindow.Resize works in
    /// physical pixels while 1500x950 describes the layout we want in
    /// device-independent ones. Before the app declared DPI awareness the two
    /// happened to coincide, since Windows was rendering everything at 96 DPI
    /// and stretching it. Now that it does not, asking for 1500 pixels on a
    /// 150% display would produce a window two thirds the intended size.
    ///
    /// Clamped to the work area as well: 1500x950 scaled up by 150% is larger
    /// than a 1080p screen, and a first launch that opens off the bottom of
    /// the display is worse than one that opens slightly small.
    /// </remarks>
    private void SetInitialSize()
    {
        var handle = WinRT.Interop.WindowNative.GetWindowHandle(this);
        var scale = GetDpiForWindow(handle) / 96.0;

        var width = (int)(1500 * scale);
        var height = (int)(950 * scale);

        var work = Microsoft.UI.Windowing.DisplayArea
            .GetFromWindowId(AppWindow.Id, Microsoft.UI.Windowing.DisplayAreaFallback.Primary)
            .WorkArea;

        width = Math.Min(width, (int)(work.Width * 0.95));
        height = Math.Min(height, (int)(work.Height * 0.95));

        AppWindow.Resize(new Windows.Graphics.SizeInt32(width, height));
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint hwnd);

    private TrayIcon? _tray;

    /// <summary>True once Exit was chosen from the tray menu.</summary>
    private bool _exitRequested;

    /// <summary>
    /// True once monitoring has been stopped and the window may close.
    /// </summary>
    /// <remarks>
    /// Two flags rather than one because closing now happens in two passes.
    /// The first cancels the close, stops monitoring properly, and asks to
    /// close again; the second is allowed through. Without the second flag the
    /// teardown would restart on every pass and never finish.
    /// </remarks>
    private bool _shutdownComplete;

    /// <summary>
    /// Creates the tray icon and redirects the close button to it.
    /// </summary>
    /// <remarks>
    /// A monitoring tool that runs for hours should not occupy a taskbar slot,
    /// and closing the window must not silently stop transcription -- which is
    /// the failure mode that left 72 recordings unprocessed during testing.
    /// </remarks>
    private void SetUpTray()
    {
        var handle = WinRT.Interop.WindowNative.GetWindowHandle(this);

        _tray = new TrayIcon(handle);
        _tray.Show("dScribe");

        _tray.OpenRequested += () => DispatcherQueue.TryEnqueue(RestoreFromTray);

        _tray.MonitoringRequested += start => DispatcherQueue.TryEnqueue(async () =>
        {
            if (start) await MonitoringService.Instance.StartAsync(DispatcherQueue);
            else await MonitoringService.Instance.StopAsync();
            UpdateTrayTooltip();
        });

        _tray.ExitRequested += () => DispatcherQueue.TryEnqueue(() =>
        {
            _exitRequested = true;
            Close();
        });

        // Async on purpose. Monitoring has to stop before the window goes away,
        // and stopping means waiting for the clip in flight and releasing the
        // model -- work that has to be awaited, not blocked on.
        //
        // It used to be blocked on, from the window's Closed handler, via
        // Task.Run(StopAsync).Wait(). That put StopAsync on a threadpool thread,
        // so the StateChanged it raises fired there too, and any subscriber
        // touching UI without marshalling threw RPC_E_WRONG_THREAD and killed
        // the process mid-shutdown. It also took Database.Dispose with it,
        // since that came after the throwing call in the same handler.
        //
        // Cancelling and re-closing is the standard shape for this: a Closing
        // handler cannot be awaited by the framework, so the first pass stops
        // the work and asks to close again, and the second pass is let through.
        AppWindow.Closing += async (_, e) =>
        {
            // Saved on the way out whichever path this is. Hiding to the tray
            // is how the window is usually "closed", so only saving on a real
            // exit would mean the position was almost never recorded.
            SaveBounds();

            // Second pass: teardown already done, let it close.
            if (_shutdownComplete) return;

            var exiting = _exitRequested || !AppSettings.Load().MinimizeToTray;

            if (!exiting)
            {
                // Cancel the close and hide instead. Monitoring keeps running,
                // which is the whole point.
                e.Cancel = true;
                AppWindow.Hide();
                UpdateTrayTooltip();
                return;
            }

            // Cancel must be set before the first await, while the framework is
            // still looking at it.
            e.Cancel = true;

            try
            {
                // Bounded. Without the timeout a teardown that hangs -- a clip
                // that never finishes, a native call that does not return --
                // leaves the window cancelled and never reclosed, and an app
                // that will not close is worse than one that crashes on the way
                // out. The database is closed by the Closed handler regardless,
                // so giving up here costs an unfinished clip, not data.
                await MonitoringService.Instance.StopAsync()
                    .WaitAsync(TimeSpan.FromSeconds(20));
            }
            catch (Exception ex)
            {
                App.LogShutdownProblem("stopping monitoring", ex);
            }
            finally
            {
                // Unconditional, in finally, and after the catch: whatever
                // happened above, the second pass must be allowed through.
                // Every way of leaving this block has to end in the window
                // actually closing.
                _shutdownComplete = true;
                Close();
            }
        };

        MonitoringService.Instance.StateChanged += () => DispatcherQueue.TryEnqueue(() =>
        {
            UpdateTrayTooltip();
            ShowMonitoringStatus();
        });

        UpdateTrayTooltip();
    }

    public void RestoreFromTray()
    {
        AppWindow.Show();
        Activate();
    }

    /// <summary>
    /// Navigates by tag, so a notification click can land on the right page.
    /// </summary>
    public void NavigateTo(string tag)
    {
        foreach (var item in Nav.MenuItems.OfType<NavigationViewItem>())
        {
            if (item.Tag as string != tag) continue;

            // Setting the selection raises SelectionChanged, which performs the
            // navigation and keeps the sidebar highlight in step.
            Nav.SelectedItem = item;
            return;
        }
    }

    /// <summary>
    /// Puts the state and any unacknowledged alerts in the tray tooltip.
    /// </summary>
    private void UpdateTrayTooltip()
    {
        if (_tray is null) return;

        var state = MonitoringService.Instance.IsRunning ? "Monitoring" : "Idle";

        var unacknowledged = 0;
        try
        {
            unacknowledged = App.Repository.GetAlerts(500, unacknowledgedOnly: true).Count;
        }
        catch (Exception)
        {
            // The database may be closing during shutdown. The tooltip is not
            // worth failing over.
        }

        _tray.UpdateTooltip(unacknowledged > 0
            ? $"dScribe - {state} - {unacknowledged} unacknowledged alert(s)"
            : $"dScribe - {state}");
    }

    public void DisposeTray() => _tray?.Dispose();

    /// <summary>
    /// Puts the GPU in the status bar.
    /// </summary>
    /// <remarks>
    /// Prominent because this app requires a GPU. If something is wrong with
    /// the graphics driver the user should see it here rather than discovering
    /// it when transcription silently fails to start.
    /// </remarks>
    private void ShowDeviceStatus()
    {
        var check = SystemCapabilities.Check();

        if (check.MeetsRequirements)
        {
            var gpu = check.VulkanAdapters.First().Name;
            DeviceText.Text = gpu;
            DeviceText.Foreground = (Brush)Application.Current.Resources["TextDimBrush"];
        }
        else
        {
            // The short label has to match the actual failure. "No compatible
            // GPU" on a machine whose GPU is fine but whose VC++ runtime is
            // missing sends the user shopping for hardware they already own.
            DeviceText.Text = check.VulkanAdapters.Any() && !check.VcRuntimePresent
                ? "Missing VC++ runtime"
                : "No compatible GPU";
            DeviceText.Foreground = (Brush)Application.Current.Resources["AlertHighBrush"];

            StatusText.Text = check.Explanation;
            StatusDot.Fill = (Brush)Application.Current.Resources["AlertHighBrush"];
        }
    }

    private void OnNavSelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (args.SelectedItem is not NavigationViewItem item) return;
        if (item.Tag is not string tag || !Pages.TryGetValue(tag, out var pageType)) return;

        // Re-navigating to the page already shown would reset its scroll
        // position and re-run its queries for nothing.
        if (ContentFrame.CurrentSourcePageType == pageType) return;

        ContentFrame.Navigate(pageType, null, new EntranceNavigationTransitionInfo());
    }

    private RadioCodesWindow? _codesWindow;

    /// <summary>
    /// Opens the Radio Codes window, or brings the existing one forward.
    /// </summary>
    /// <remarks>
    /// Tracking the instance matters: without it, clicking the button five
    /// times would leave five identical windows open. The reference is cleared
    /// on close so the next click opens a fresh one.
    /// </remarks>
    private void OnRadioCodesClick(object sender, RoutedEventArgs e)
    {
        if (_codesWindow is not null)
        {
            _codesWindow.Activate();
            return;
        }

        _codesWindow = new RadioCodesWindow();
        _codesWindow.Closed += (_, _) =>
        {
            _codesWindow = null;

            // The user may have edited and reloaded codes while it was open,
            // so refresh the cache the transcript cards annotate from.
            Services.RadioCodeService.Reload();
        };

        _codesWindow.Activate();
    }

    /// <summary>
    /// Lets pages report what they are doing in the shared status bar.
    /// </summary>
    public void SetStatus(string text, string brushKey = "TextMutedBrush")
    {
        StatusText.Text = text;
        StatusText.Foreground = (Brush)Application.Current.Resources[brushKey];
        StatusDot.Fill = (Brush)Application.Current.Resources[brushKey];
    }

    /// <summary>
    /// Puts the monitoring phase in the status bar, however it was started.
    /// </summary>
    /// <remarks>
    /// Here rather than on the Dashboard because monitoring can start three
    /// ways -- that page's button, the tray menu, and automatically at launch
    /// -- and only the first reported anything. Loading the model is the app's
    /// one genuinely slow moment, so the two silent paths were exactly the ones
    /// where it looked hung.
    ///
    /// Naming and colouring the phase is this window's job; the service only
    /// says which phase it is in.
    /// </remarks>
    private void ShowMonitoringStatus()
    {
        var monitor = MonitoringService.Instance;

        switch (monitor.Phase)
        {
            case MonitoringPhase.LoadingModel:
                SetStatus("Loading model...", "WarningBrush");
                break;

            case MonitoringPhase.Running:
                SetStatus(
                    monitor.LoadedModel is null ? "Monitoring" : $"Monitoring - {monitor.LoadedModel}",
                    "SuccessBrush");
                break;

            case MonitoringPhase.Stopping:
                SetStatus("Stopping...", "WarningBrush");
                break;

            default:
                SetStatus("Idle");
                break;
        }
    }
}
