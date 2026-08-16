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

        // The queue is captured while we are certainly on the UI thread. The
        // handlers below can arrive on any thread, and asking a page for its
        // DispatcherQueue from the wrong one is not something to rely on.
        _ui = DispatcherQueue;

        var monitor = MonitoringService.Instance;

        monitor.Processed -= OnProcessedFromService;
        monitor.Problem -= OnProblemFromService;
        monitor.StateChanged -= OnStateChangedFromService;

        monitor.Processed += OnProcessedFromService;
        monitor.Problem += OnProblemFromService;
        monitor.StateChanged += OnStateChangedFromService;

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

        monitor.Processed -= OnProcessedFromService;
        monitor.Problem -= OnProblemFromService;
        monitor.StateChanged -= OnStateChangedFromService;
    }

    private Microsoft.UI.Dispatching.DispatcherQueue? _ui;

    // -----------------------------------------------------------------------
    // Every handler the service can raise arrives here first, and is put back
    // on the UI thread before it touches anything.
    //
    // Marshalled on this side rather than inside the service, deliberately. A
    // background service that dispatches to a UI thread has to know there is
    // one, and it silently becomes every future subscriber's assumption --
    // which is precisely the trap that was set here. Whoever owns the controls
    // owns getting to the right thread to touch them.
    //
    // This was not theoretical. StateChanged reached UpdateButtons on a
    // threadpool thread during shutdown, setting IsEnabled threw
    // RPC_E_WRONG_THREAD, and the process died mid-close taking the database
    // close with it. Two recordings were quarantined because they were being
    // decoded while the app tore itself down.
    //
    // Named methods rather than lambdas because a lambda cannot be unsubscribed
    // -- each mention creates a new delegate, so the "-=" above would silently
    // remove nothing and the handlers would stack up on every visit.
    // -----------------------------------------------------------------------

    private void OnStateChangedFromService() => OnUiThread(UpdateButtons);

    private void OnProcessedFromService(ProcessedRecording result) =>
        OnUiThread(() => OnProcessed(result));

    private void OnProblemFromService(string message) =>
        OnUiThread(() => OnProblem(message));

    private void OnUiThread(Action action)
    {
        var queue = _ui;
        if (queue is null) return;

        // Already there on the common path, so do not pay for a round trip or
        // delay the update by a frame.
        if (queue.HasThreadAccess) action();
        else queue.TryEnqueue(() => action());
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

        // Only the two numbers that mean something are coloured.
        //
        // Pending amber says the app is behind; alerts red says something was
        // said that you asked to know about. A count of calls, talkgroups or
        // units is neither good nor bad, so colouring them spent the reader's
        // attention on decoration and left five of six cards competing. Worse,
        // it put three near-identical warm colours in a row once the palette
        // became copper, so the two that do carry meaning stopped standing out.
        StatCards.Items.Add(CardFactory.StatCard("Calls", $"{totals.Transcriptions:N0}", "TextPrimaryBrush"));
        StatCards.Items.Add(CardFactory.StatCard("Audio", UiHelpers.Duration(totals.AudioSeconds), "TextPrimaryBrush"));
        StatCards.Items.Add(CardFactory.StatCard("Alerts", $"{totals.Alerts:N0}", "AlertHighBrush"));
        StatCards.Items.Add(CardFactory.StatCard("Talkgroups", $"{totals.Talkgroups:N0}", "TextPrimaryBrush"));
        StatCards.Items.Add(CardFactory.StatCard("Units", $"{totals.Radios:N0}", "TextPrimaryBrush"));

        // Only when there is something to report. Recordings failing is signal
        // by the same rule that colours Pending and Alerts, but a permanent
        // "Failed 0" card would be decoration -- and this count was previously
        // buried on disk, which is how three lost recordings went unnoticed
        // until they broke an unrelated test.
        var failed = CountFailed();
        if (failed > 0)
        {
            StatCards.Items.Add(CardFactory.StatCard("Failed", $"{failed:N0}", "DangerBrush"));
        }

        RetryFailedButton.Visibility = failed > 0 ? Visibility.Visible : Visibility.Collapsed;
        RetryFailedButton.Content = $"Retry {failed} failed";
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

    /// <summary>
    /// Recordings in quarantine. A folder count for the same reason as
    /// Pending: it cannot disagree with what the user sees in Explorer.
    /// </summary>
    private static int CountFailed()
    {
        var failed = AppSettings.Load().Folders.Failed;
        if (!Directory.Exists(failed)) return 0;

        return Directory.EnumerateFiles(failed)
            .Count(f => Core.Recordings.RecordingFolders.IsAudioFile(f));
    }

    /// <summary>
    /// The deliberate "try it anyway": everything in Failed goes back to Live
    /// and the quarantine's memory is wiped, so each file is judged fresh.
    /// </summary>
    /// <remarks>
    /// The automatic sweep cannot do this -- it skips files whose bytes are
    /// known bad, or every start would re-attempt the same corrupt file
    /// forever. A human pressing a button is the right authority for
    /// overriding that. If monitoring is running, the watcher's sweep picks
    /// the files up within about fifteen seconds; if not, they sit in Live and
    /// count as pending until it starts.
    /// </remarks>
    private async void OnRetryFailedClick(object sender, RoutedEventArgs e)
    {
        RetryFailedButton.IsEnabled = false;

        try
        {
            var moved = await Task.Run(() =>
            {
                var count = Core.Recordings.RecoverySweep.RetryAllFailed(AppSettings.Load().Folders);
                App.Repository.ClearAllFailures();
                return count;
            });

            SetStatus(
                MonitoringService.Instance.IsRunning
                    ? $"Returned {moved} recording(s) for retry; the watcher will pick them up shortly."
                    : $"Returned {moved} recording(s) to Live; start monitoring to process them.",
                "TextMutedBrush");
        }
        catch (Exception ex)
        {
            SetStatus($"Could not retry: {ex.Message}", "AlertHighBrush");
        }
        finally
        {
            RetryFailedButton.IsEnabled = true;
            Refresh();
        }
    }

    private void OnProblem(string message) => SetStatus(message, "AlertHighBrush");

    /// <summary>
    /// Enables the buttons for the current state. The status bar is not this
    /// page's to write: the window reports the monitoring phase, because
    /// monitoring can also be started from the tray or automatically at launch,
    /// and this page is not open in either case.
    /// </summary>
    private void UpdateButtons()
    {
        var running = MonitoringService.Instance.IsRunning;
        StartButton.IsEnabled = !running;
        StopButton.IsEnabled = running;
    }

    private async void OnStartClick(object sender, RoutedEventArgs e)
    {
        // No status set here: the service announces the model load itself, so
        // the tray and auto-start paths report it too.
        StartButton.IsEnabled = false;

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

        await MonitoringService.Instance.StopAsync();

        UpdateButtons();
    }

    private void OnRefreshClick(object sender, RoutedEventArgs e) => Refresh();

    private static void SetStatus(string text, string brushKey = "TextMutedBrush") =>
        App.Main?.SetStatus(text, brushKey);
}
