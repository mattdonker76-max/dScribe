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
        ["settings"] = typeof(SettingsPage),
    };

    public MainWindow()
    {
        InitializeComponent();

        Title = "Radio Transcriber";
        ExtendsContentIntoTitleBar = false;

        // WinUI opens a small default window. This app shows a sidebar plus a
        // row of stat cards, which needs real width to avoid wrapping on first
        // launch. Sized to fit comfortably on a 1920x1080 display.
        AppWindow.Resize(new Windows.Graphics.SizeInt32(1500, 950));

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
    }

    private TrayIcon? _tray;

    /// <summary>True once Exit was chosen, so closing really closes.</summary>
    private bool _reallyExiting;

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
        _tray.Show("Radio Transcriber");

        _tray.OpenRequested += () => DispatcherQueue.TryEnqueue(RestoreFromTray);

        _tray.MonitoringRequested += start => DispatcherQueue.TryEnqueue(async () =>
        {
            if (start) await MonitoringService.Instance.StartAsync(DispatcherQueue);
            else MonitoringService.Instance.Stop();
            UpdateTrayTooltip();
        });

        _tray.ExitRequested += () => DispatcherQueue.TryEnqueue(() =>
        {
            _reallyExiting = true;
            Close();
        });

        AppWindow.Closing += (_, e) =>
        {
            if (_reallyExiting) return;
            if (!AppSettings.Load().MinimizeToTray) return;

            // Cancel the close and hide instead. Monitoring keeps running,
            // which is the whole point.
            e.Cancel = true;
            AppWindow.Hide();
            UpdateTrayTooltip();
        };

        MonitoringService.Instance.StateChanged += () =>
            DispatcherQueue.TryEnqueue(UpdateTrayTooltip);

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
            ? $"Radio Transcriber - {state} - {unacknowledged} unacknowledged alert(s)"
            : $"Radio Transcriber - {state}");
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
            DeviceText.Text = "No compatible GPU";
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
}
