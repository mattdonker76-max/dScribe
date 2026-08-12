using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using RadioTranscriber.App.Controls;
using RadioTranscriber.App.Services;
using RadioTranscriber.Core.Recordings;

namespace RadioTranscriber.App.Pages;

public sealed partial class DashboardPage : Page
{
    private const int FeedLength = 12;

    public DashboardPage()
    {
        InitializeComponent();

        var monitor = MonitoringService.Instance;
        monitor.Processed += OnProcessed;
        monitor.Problem += OnProblem;
        monitor.StateChanged += UpdateButtons;

        // Unsubscribing matters: the service outlives the page, so leaving
        // these attached would keep every visited Dashboard alive and its
        // handlers firing against dead UI elements.
        Unloaded += (_, _) =>
        {
            monitor.Processed -= OnProcessed;
            monitor.Problem -= OnProblem;
            monitor.StateChanged -= UpdateButtons;
        };
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        Refresh();
        UpdateButtons();
    }

    private void Refresh()
    {
        var settings = AppSettings.Load();

        WatchFolderText.Text = string.IsNullOrWhiteSpace(settings.RecordingsFolder)
            ? "No recordings folder set. Choose one on the Settings page."
            : $"Watching  {settings.RecordingsFolder}";

        var totals = App.Repository.GetTotals();

        SubtitleText.Text = totals.Latest is null
            ? "No traffic recorded yet"
            : $"Last heard {UiHelpers.RelativeTime(totals.Latest.Value)}";

        BuildStatCards(totals);

        FeedItems.Items.Clear();
        var recent = App.Repository.GetRecent(FeedLength);

        foreach (var row in recent)
        {
            FeedItems.Items.Add(CardFactory.TranscriptCard(row));
        }

        EmptyFeedText.Visibility = recent.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>
    /// Adds a newly transcribed call to the top of the feed.
    /// </summary>
    /// <remarks>
    /// Prepending one card rather than reloading the whole list: a full refresh
    /// on every transmission would throw away the user's scroll position and
    /// any text they had selected, several times a minute during busy traffic.
    /// </remarks>
    private void OnProcessed(ProcessedRecording result)
    {
        EmptyFeedText.Visibility = Visibility.Collapsed;

        var stored = App.Repository.GetRecent(1);
        if (stored.Count > 0)
        {
            FeedItems.Items.Insert(0, CardFactory.TranscriptCard(stored[0]));
            while (FeedItems.Items.Count > FeedLength) FeedItems.Items.RemoveAt(FeedItems.Items.Count - 1);
        }

        var totals = App.Repository.GetTotals();
        SubtitleText.Text = $"Last heard {UiHelpers.RelativeTime(DateTime.Now)}";

        // Only the counts change per call, so rebuild just those.
        BuildStatCards(totals);
    }

    /// <summary>
    /// Builds the stat row. Pending leads, because it is the number that tells
    /// you whether the app is keeping up right now.
    /// </summary>
    private void BuildStatCards(Core.Data.TranscriptionRepository.Totals totals)
    {
        StatCards.Items.Clear();

        var pending = CountPending();
        StatCards.Items.Add(CardFactory.StatCard(
            "Pending",
            $"{pending:N0}",
            // Amber once a backlog builds: zero pending is the healthy state,
            // so it should not be shouting for attention.
            pending > 0 ? "WarningBrush" : "TextDimBrush"));

        StatCards.Items.Add(CardFactory.StatCard("Calls", $"{totals.Transcriptions:N0}", "AccentBrush"));
        StatCards.Items.Add(CardFactory.StatCard("Audio", UiHelpers.Duration(totals.AudioSeconds), "TextPrimaryBrush"));
        StatCards.Items.Add(CardFactory.StatCard("Alerts", $"{totals.Alerts:N0}", "AlertHighBrush"));
        StatCards.Items.Add(CardFactory.StatCard("Talkgroups", $"{totals.Talkgroups:N0}", "SuccessBrush"));
        StatCards.Items.Add(CardFactory.StatCard("Units", $"{totals.Radios:N0}", "WarningBrush"));
    }

    /// <summary>
    /// Recordings sitting in the watched folder that have not been transcribed.
    /// </summary>
    /// <remarks>
    /// Unlike the Python version, this app leaves files where the recorder put
    /// them, so the folder is not itself the queue. Pending has to be computed
    /// as "present on disk but not yet in the database", which also means the
    /// figure survives restarts and reflects reality rather than bookkeeping.
    /// </remarks>
    private static int CountPending()
    {
        var settings = AppSettings.Load();
        if (string.IsNullOrWhiteSpace(settings.RecordingsFolder)) return 0;
        if (!Directory.Exists(settings.RecordingsFolder)) return 0;

        try
        {
            var names = new DirectoryInfo(settings.RecordingsFolder)
                .EnumerateFiles("*", SearchOption.TopDirectoryOnly)
                .Where(f => f.Extension.Equals(".wav", StringComparison.OrdinalIgnoreCase)
                            || f.Extension.Equals(".mp3", StringComparison.OrdinalIgnoreCase))
                .Select(f => f.Name);

            return App.Repository.CountPending(names);
        }
        catch (IOException)
        {
            // Folder disappeared or is on a disconnected drive. Not worth an
            // error banner on the dashboard.
            return 0;
        }
    }

    private void OnProblem(string message) => SetStatus(message, "AlertHighBrush");

    private void UpdateButtons()
    {
        var running = MonitoringService.Instance.IsRunning;
        StartButton.IsEnabled = !running;
        StopButton.IsEnabled = running;

        if (running)
        {
            var model = MonitoringService.Instance.LoadedModel;
            SetStatus($"Monitoring{(model is null ? "" : $" - {model}")}", "SuccessBrush");
        }
        else
        {
            SetStatus("Idle");
        }
    }

    private async void OnStartClick(object sender, RoutedEventArgs e)
    {
        StartButton.IsEnabled = false;
        SetStatus("Loading model...", "WarningBrush");

        await MonitoringService.Instance.StartAsync(DispatcherQueue);

        UpdateButtons();
    }

    private void OnStopClick(object sender, RoutedEventArgs e)
    {
        MonitoringService.Instance.Stop();
        UpdateButtons();
    }

    private void OnRefreshClick(object sender, RoutedEventArgs e) => Refresh();

    private static void SetStatus(string text, string brushKey = "TextMutedBrush") =>
        App.Main?.SetStatus(text, brushKey);
}
