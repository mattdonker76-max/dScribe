using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using RadioTranscriber.App.Controls;
using RadioTranscriber.App.Services;
using RadioTranscriber.Core;
using RadioTranscriber.Core.Data;
using RadioTranscriber.Core.Export;
using RadioTranscriber.Core.Recordings;
using Windows.System;

namespace RadioTranscriber.App.Pages;

public sealed partial class TranscriptsPage : Page
{
    private const int PageSize = 500;

    // Dropdown selections are held as parallel lists indexed by SelectedIndex.
    // Index 0 is always the "any" option.
    private readonly List<int?> _talkgroupIds = [];
    private readonly List<string?> _categories = [];
    private readonly List<int?> _unitIds = [];

    private List<StoredTranscription> _current = [];

    /// <summary>
    /// Suppresses reloading while the filter dropdowns are being populated,
    /// which would otherwise fire a query per item added.
    /// </summary>
    private bool _loadingFilters;

    public TranscriptsPage() => InitializeComponent();

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        LoadFilters();
        Load();
    }

    private void LoadFilters()
    {
        _loadingFilters = true;

        TalkgroupFilter.Items.Clear();
        _talkgroupIds.Clear();
        TalkgroupFilter.Items.Add("All talkgroups");
        _talkgroupIds.Add(null);

        // Only talkgroups actually heard, not all 2,988 in the imported
        // spreadsheet -- almost none of which carry traffic here.
        foreach (var (id, name, calls, _) in App.Repository.GetBusiestTalkgroups(150))
        {
            TalkgroupFilter.Items.Add($"{name ?? $"TG {id}"}  ({calls})");
            _talkgroupIds.Add(id);
        }
        TalkgroupFilter.SelectedIndex = 0;

        CategoryFilter.Items.Clear();
        _categories.Clear();
        CategoryFilter.Items.Add("All");
        _categories.Add(null);
        foreach (var category in App.Repository.GetUsedCategories())
        {
            CategoryFilter.Items.Add(category);
            _categories.Add(category);
        }
        CategoryFilter.SelectedIndex = 0;

        UnitFilter.Items.Clear();
        _unitIds.Clear();
        UnitFilter.Items.Add("All units");
        _unitIds.Add(null);

        // Busiest units first: the ones worth filtering to are the ones that
        // talk, and a full list would run to hundreds.
        foreach (var unit in App.Repository.GetRadioActivity(150))
        {
            var label = unit.Name is null
                ? $"Unit {unit.RadioId}  ({unit.Transmissions})"
                : $"{unit.Name}  ({unit.Transmissions})";
            UnitFilter.Items.Add(label);
            _unitIds.Add(unit.RadioId);
        }
        UnitFilter.SelectedIndex = 0;

        _loadingFilters = false;
    }

    /// <summary>Assembles the current filter state.</summary>
    private TranscriptionRepository.TranscriptionFilter BuildFilter() => new(
        From: FromDate.Date?.DateTime,
        To: ToDate.Date?.DateTime,
        TalkgroupId: Pick(_talkgroupIds, TalkgroupFilter.SelectedIndex),
        Category: Pick(_categories, CategoryFilter.SelectedIndex),
        RadioId: Pick(_unitIds, UnitFilter.SelectedIndex),
        AlertsOnly: AlertsOnlyToggle.IsOn,
        SearchText: SearchBox.Text?.Trim());

    private static T? Pick<T>(List<T?> values, int index) =>
        index >= 0 && index < values.Count ? values[index] : default;

    private void Load()
    {
        var filter = BuildFilter();
        _current = App.Repository.Query(filter, PageSize);

        SubtitleText.Text = DescribeResults(filter, _current.Count);
        Render(filter);
    }

    /// <summary>
    /// Describes what is being shown, including which filters are active.
    /// </summary>
    /// <remarks>
    /// Worth the effort: with six filters it is easy to leave one set and then
    /// wonder why results look wrong. Naming them makes that self-correcting.
    /// </remarks>
    private static string DescribeResults(TranscriptionRepository.TranscriptionFilter filter, int count)
    {
        var active = new List<string>();

        if (!string.IsNullOrWhiteSpace(filter.SearchText)) active.Add($"matching “{filter.SearchText}”");
        if (filter.From is not null) active.Add($"from {filter.From:d MMM yyyy}");
        if (filter.To is not null) active.Add($"to {filter.To:d MMM yyyy}");
        if (filter.Category is not null) active.Add(filter.Category);
        if (filter.AlertsOnly) active.Add("with alerts");

        var suffix = active.Count > 0 ? "  ·  " + string.Join("  ·  ", active) : "";
        return $"{count:N0} call(s){suffix}";
    }

    /// <summary>
    /// Plays every result that still has audio, in the order shown.
    /// </summary>
    /// <remarks>
    /// A page-level control rather than a per-card one, because in the flat
    /// view there is no container to hang it off. It also works in the grouped
    /// view, where it plays across conversations rather than within one.
    ///
    /// Rows whose audio has expired or gone missing are skipped rather than
    /// blocking the run: the count on the button says how many will actually
    /// play, so a much smaller number than the result count is the answer to
    /// "why did that stop so soon".
    /// </remarks>
    private void OnPlayAllClick(object sender, RoutedEventArgs e)
    {
        var player = Services.AudioPlayer.Instance;

        if (player.IsPlayingQueue)
        {
            player.Stop();
            UpdatePlayAll();
            return;
        }

        var paths = _current.Where(r => r.CanPlayAudio).Select(r => r.AudioPath!).ToList();
        if (paths.Count == 0) return;

        Action? onStopped = null;
        onStopped = () =>
        {
            DispatcherQueue.TryEnqueue(UpdatePlayAll);
            player.Stopped -= onStopped;
        };
        player.Stopped += onStopped;

        player.PlayAll(paths);
        UpdatePlayAll();
    }

    private void UpdatePlayAll()
    {
        if (Services.AudioPlayer.Instance.IsPlayingQueue)
        {
            PlayAllResults.Content = "Stop";
            PlayAllResults.IsEnabled = true;
            return;
        }

        var playable = _current.Count(r => r.CanPlayAudio);

        PlayAllResults.Content = playable > 0 ? $"Play all ({playable})" : "Play all";
        PlayAllResults.IsEnabled = playable > 0;
    }

    private void Render(TranscriptionRepository.TranscriptionFilter filter)
    {
        ResultItems.Items.Clear();

        if (ThreadToggle.IsOn)
        {
            // Grouping search results too means a hit arrives with the exchange
            // around it, which is usually what makes it make sense.
            var threads = ConversationGrouping.Group(_current);
            foreach (var thread in threads) ResultItems.Items.Add(CardFactory.ConversationCard(thread));
        }
        else
        {
            foreach (var row in _current) ResultItems.Items.Add(CardFactory.TranscriptCard(row, showRelativeTime: false));
        }

        UpdatePlayAll();

        if (_current.Count > 0)
        {
            EmptyText.Visibility = Visibility.Collapsed;
            return;
        }

        EmptyText.Visibility = Visibility.Visible;
        EmptyText.Text = string.IsNullOrWhiteSpace(filter.SearchText)
            ? "Nothing matches these filters. Try widening the date range, or use Clear all."
            // Terms under three characters are dropped before the query runs,
            // so a bare "no results" would be misleading.
            : $"No transcripts match “{filter.SearchText}”. Try a different or longer word — very short words are ignored.";
    }

    // -----------------------------------------------------------------------

    private void OnSearchClick(object sender, RoutedEventArgs e) => Load();

    private void OnSearchKeyDown(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter) Load();
    }

    /// <summary>Shared by every filter control.</summary>
    private void OnFilterChanged(object sender, RoutedEventArgs e)
    {
        if (_loadingFilters || !IsLoaded) return;
        Load();
    }

    private void OnFilterChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingFilters || !IsLoaded) return;
        Load();
    }

    private void OnDateChanged(CalendarDatePicker sender, CalendarDatePickerDateChangedEventArgs args)
    {
        if (_loadingFilters || !IsLoaded) return;
        Load();
    }

    private void OnClearClick(object sender, RoutedEventArgs e)
    {
        _loadingFilters = true;

        SearchBox.Text = "";
        FromDate.Date = null;
        ToDate.Date = null;
        TalkgroupFilter.SelectedIndex = 0;
        CategoryFilter.SelectedIndex = 0;
        UnitFilter.SelectedIndex = 0;
        AlertsOnlyToggle.IsOn = false;

        _loadingFilters = false;
        Load();
    }

    /// <summary>
    /// Exports exactly what is on screen.
    /// </summary>
    /// <remarks>
    /// The export honours the current filters rather than dumping everything.
    /// "Export what I am looking at" is the behaviour people expect, and it is
    /// what makes a filtered digest of one incident possible.
    /// </remarks>
    private async void OnExportClick(object sender, RoutedEventArgs e)
    {
        if (_current.Count == 0)
        {
            SubtitleText.Text = "Nothing to export with these filters.";
            return;
        }

        var filter = BuildFilter();
        var subtitle = DescribeResults(filter, _current.Count);

        var html = HtmlReport.TrafficDigest(_current, subtitle, RadioCodeBook.Load());

        var path = await ExportService.SaveHtmlAsync(html, "radio-traffic-digest");
        if (path is not null) ExportService.Open(path);
    }

    /// <summary>
    /// Exports the same filtered rows as CSV.
    /// </summary>
    /// <remarks>
    /// Uses the identical result set as the HTML export, so the two can never
    /// disagree about what "this selection" means.
    /// </remarks>
    private async void OnExportCsvClick(object sender, RoutedEventArgs e)
    {
        if (_current.Count == 0)
        {
            SubtitleText.Text = "Nothing to export with these filters.";
            return;
        }

        var csv = CsvReport.Transcriptions(_current);
        await ExportService.SaveCsvAsync(csv, "radio-transcripts");
    }
}
