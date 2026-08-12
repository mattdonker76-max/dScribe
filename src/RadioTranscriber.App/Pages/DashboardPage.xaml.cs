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

        StatCards.Items.Clear();
        StatCards.Items.Add(CardFactory.StatCard("Calls", $"{totals.Transcriptions:N0}", "AccentBrush"));
        StatCards.Items.Add(CardFactory.StatCard("Audio", UiHelpers.Duration(totals.AudioSeconds), "TextPrimaryBrush"));
        StatCards.Items.Add(CardFactory.StatCard("Alerts", $"{totals.Alerts:N0}", "AlertHighBrush"));
        StatCards.Items.Add(CardFactory.StatCard("Talkgroups", $"{totals.Talkgroups:N0}", "SuccessBrush"));
        StatCards.Items.Add(CardFactory.StatCard("Units", $"{totals.Radios:N0}", "WarningBrush"));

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
        StatCards.Items.Clear();
        StatCards.Items.Add(CardFactory.StatCard("Calls", $"{totals.Transcriptions:N0}", "AccentBrush"));
        StatCards.Items.Add(CardFactory.StatCard("Audio", UiHelpers.Duration(totals.AudioSeconds), "TextPrimaryBrush"));
        StatCards.Items.Add(CardFactory.StatCard("Alerts", $"{totals.Alerts:N0}", "AlertHighBrush"));
        StatCards.Items.Add(CardFactory.StatCard("Talkgroups", $"{totals.Talkgroups:N0}", "SuccessBrush"));
        StatCards.Items.Add(CardFactory.StatCard("Units", $"{totals.Radios:N0}", "WarningBrush"));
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
