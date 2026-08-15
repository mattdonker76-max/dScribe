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

    public DashboardPage() => InitializeComponent();

    /// <summary>
    /// Subscribes to the monitoring service while this page is on screen.
    /// </summary>
    /// <remarks>
    /// Paired with <see cref="OnNavigatedFrom"/> deliberately. These used to be
    /// attached in the constructor and detached on Unloaded, which are not
    /// reliably paired: Unloaded is a visual-tree event, and a Frame can hold a
    /// page in its back stack or skip Unloaded altogether. Every visit that
    /// missed it left another live subscription behind, so the next call to
    /// arrive was prepended once per leaked subscription -- the same
    /// transmission appearing four times over, identical down to the second.
    ///
    /// Navigating away and back is ordinary use, so this got worse the longer
    /// the app was used.
    ///
    /// The detach before each attach is belt and braces. It costs nothing, and
    /// it makes a double subscription impossible even if these two ever stop
    /// being paired for some reason no one has thought of yet.
    /// </remarks>
    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);

        var monitor = MonitoringService.Instance;

        monitor.Processed -= OnProcessed;
        monitor.Problem -= OnProblem;
        monitor.StateChanged -= UpdateButtons;

        monitor.Processed += OnProcessed;
        monitor.Problem += OnProblem;
        monitor.StateChanged += UpdateButtons;

        Refresh();
        UpdateButtons();
    }

    /// <summary>
    /// Detaches on the way out. The service outlives the page, so a handler
    /// left attached fires against dead UI elements and keeps the page alive.
    /// </summary>
    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);

        var monitor = MonitoringService.Instance;

        monitor.Processed -= OnProcessed;
        monitor.Problem -= OnProblem;
        monitor.StateChanged -= UpdateButtons;
    }

    /// <summary>
    /// The rows behind the feed cards, in the same order.
    /// </summary>
    /// <remarks>
    /// Kept alongside because the cards are built visual trees, not bound data,
    /// so there is no way to ask a card when its call was recorded -- and that
    /// is exactly what deciding where to insert the next one requires.
    /// </remarks>
    private readonly List<Core.Data.StoredTranscription> _feed = [];

    private void Refresh()
    {
        var settings = AppSettings.Load();

        WatchFolderText.Text = $"Watching  {settings.Folders.Live}";

        var totals = App.Repository.GetTotals();

        SubtitleText.Text = totals.Latest is null
            ? "No traffic recorded yet"
            : $"Last heard {UiHelpers.RelativeTime(totals.Latest.Value)}";

        BuildStatCards(totals);

        FeedItems.Items.Clear();
        _feed.Clear();

        var recent = App.Repository.GetRecent(FeedLength);

        foreach (var row in recent)
        {
            _feed.Add(row);
            FeedItems.Items.Add(CardFactory.TranscriptCard(row));
        }

        EmptyFeedText.Visibility = recent.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>
    /// Adds a newly transcribed call to the feed, in the right place.
    /// </summary>
    /// <remarks>
    /// Inserting one card rather than reloading the whole list: a full refresh
    /// on every transmission would throw away the user's scroll position and
    /// any text they had selected, several times a minute during busy traffic.
    ///
    /// Two things here were wrong and produced the same visible fault -- one
    /// call appearing over and over.
    ///
    /// It fetched GetRecent(1), "the newest row in the database", as a stand-in
    /// for "the row just transcribed". Those only agree when recordings are
    /// saved in the order they were recorded, and they usually are not:
    /// recorded_at comes from the filename while rows are saved as
    /// transcription finishes, and several recordings settle in the watched
    /// folder at once. On real data 46 of 60 consecutive saves were out of
    /// order, so nearly every completed call re-inserted whatever was already
    /// at the top. Starting monitoring on a backlog made it unmistakable.
    ///
    /// It also always inserted at position 0, which would push an older call
    /// above newer ones in a feed that claims to be most recent first.
    /// </remarks>
    private void OnProcessed(ProcessedRecording result)
    {
        EmptyFeedText.Visibility = Visibility.Collapsed;

        var stored = App.Repository.GetByFileName(result.Recording.Metadata.FileName);

        if (stored is not null)
        {
            // Where it goes is decided in Core, where it can be tested.
            var index = Core.Data.RecentFeed.PlaceFor(_feed, stored, FeedLength);

            if (index >= 0)
            {
                _feed.Insert(index, stored);
                FeedItems.Items.Insert(index, CardFactory.TranscriptCard(stored));

                while (_feed.Count > FeedLength)
                {
                    _feed.RemoveAt(_feed.Count - 1);
                    FeedItems.Items.RemoveAt(FeedItems.Items.Count - 1);
                }
            }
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
    /// Since the folder restructure this is simply a count of the Live folder:
    /// audio moves to Transcribed once done, so anything still in Live is by
    /// definition outstanding. No database comparison needed, and the number
    /// cannot disagree with what the user sees in Explorer.
    /// </remarks>
    private static int CountPending() => AppSettings.Load().Folders.PendingUsage().Count;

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

    /// <summary>
    /// Stops monitoring.
    /// </summary>
    /// <remarks>
    /// Awaited rather than fire-and-forget, and both buttons are disabled while
    /// it runs: stopping has to wait for whatever clip is being transcribed, so
    /// there is a real pause here, and a Start click landing in the middle of a
    /// teardown would be a mess.
    /// </remarks>
    private async void OnStopClick(object sender, RoutedEventArgs e)
    {
        StartButton.IsEnabled = false;
        StopButton.IsEnabled = false;
        SetStatus("Stopping...", "WarningBrush");

        await MonitoringService.Instance.StopAsync();

        UpdateButtons();
    }

    private void OnRefreshClick(object sender, RoutedEventArgs e) => Refresh();

    private static void SetStatus(string text, string brushKey = "TextMutedBrush") =>
        App.Main?.SetStatus(text, brushKey);
}
