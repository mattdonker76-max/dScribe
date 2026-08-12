using System.Reflection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using RadioTranscriber.App.Pages;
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
    }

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
