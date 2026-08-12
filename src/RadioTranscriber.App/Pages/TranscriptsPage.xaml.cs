using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using RadioTranscriber.App.Controls;
using RadioTranscriber.Core.Data;
using RadioTranscriber.Core.Recordings;
using Windows.System;

namespace RadioTranscriber.App.Pages;

public sealed partial class TranscriptsPage : Page
{
    private const int PageSize = 100;

    /// <summary>
    /// Talkgroup ids in the filter dropdown, indexed to match its items.
    /// Index 0 is "All talkgroups" and has no id.
    /// </summary>
    private readonly List<int?> _filterIds = [];

    private bool _loadingFilters;

    public TranscriptsPage() => InitializeComponent();

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        LoadFilters();
        Load();
    }

    /// <summary>
    /// Fills the talkgroup dropdown from what has actually been heard.
    /// </summary>
    /// <remarks>
    /// Deliberately not every talkgroup in the imported spreadsheet -- that
    /// would be a 2,988-entry list, almost all of which the user has never
    /// received traffic on.
    /// </remarks>
    private void LoadFilters()
    {
        _loadingFilters = true;

        TalkgroupFilter.Items.Clear();
        _filterIds.Clear();

        TalkgroupFilter.Items.Add("All talkgroups");
        _filterIds.Add(null);

        foreach (var (id, name, calls, _) in App.Repository.GetBusiestTalkgroups(100))
        {
            TalkgroupFilter.Items.Add($"{name ?? $"TG {id}"}  ({calls})");
            _filterIds.Add(id);
        }

        TalkgroupFilter.SelectedIndex = 0;
        _loadingFilters = false;
    }

    private void Load()
    {
        var query = SearchBox.Text?.Trim() ?? "";
        var talkgroupId = SelectedTalkgroupId();

        List<StoredTranscription> results;

        if (string.IsNullOrWhiteSpace(query))
        {
            results = App.Repository.GetRecent(PageSize, talkgroupId);
            SubtitleText.Text = talkgroupId is null
                ? $"Showing the {results.Count} most recent"
                : $"Showing the {results.Count} most recent on this talkgroup";
        }
        else
        {
            results = App.Repository.Search(query, PageSize);

            // Search runs across everything; the talkgroup filter is applied
            // afterwards so the two controls compose as the user expects.
            if (talkgroupId is not null)
            {
                results = results.Where(r => r.TalkgroupId == talkgroupId).ToList();
            }

            SubtitleText.Text = $"{results.Count} result(s) for “{query}”";
        }

        Render(results, query);
    }

    private void Render(List<StoredTranscription> results, string query)
    {
        ResultItems.Items.Clear();

        if (ThreadToggle.IsOn)
        {
            // Grouped view. Search results are grouped too, which means a hit
            // arrives with the surrounding exchange rather than as an isolated
            // line -- usually the thing that makes it make sense.
            var threads = ConversationGrouping.Group(results);

            SubtitleText.Text += threads.Count > 0
                ? $"  ·  {threads.Count} conversation(s)"
                : "";

            foreach (var thread in threads)
            {
                ResultItems.Items.Add(CardFactory.ConversationCard(thread));
            }
        }
        else
        {
            foreach (var row in results)
            {
                ResultItems.Items.Add(CardFactory.TranscriptCard(row, showRelativeTime: false));
            }
        }

        if (results.Count > 0)
        {
            EmptyText.Visibility = Visibility.Collapsed;
            return;
        }

        EmptyText.Visibility = Visibility.Visible;
        EmptyText.Text = string.IsNullOrWhiteSpace(query)
            ? "Nothing transcribed yet. Start monitoring from the Dashboard, or import history on the Settings page."
            // Search words shorter than three characters are dropped before
            // the query runs, so say so rather than reporting a bare zero.
            : $"No transcripts match “{query}”. Try a different word, or a longer one — very short words are ignored.";
    }

    private int? SelectedTalkgroupId()
    {
        var index = TalkgroupFilter.SelectedIndex;
        return index >= 0 && index < _filterIds.Count ? _filterIds[index] : null;
    }

    private void OnSearchClick(object sender, RoutedEventArgs e) => Load();

    private void OnSearchKeyDown(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
    {
        // Enter should search. Without this the user has to reach for the mouse
        // after typing, which is the wrong shape for a search box.
        if (e.Key == VirtualKey.Enter) Load();
    }

    private void OnFilterChanged(object sender, SelectionChangedEventArgs e)
    {
        // Ignore the selection change raised while the dropdown is being built.
        if (_loadingFilters) return;
        Load();
    }

    private void OnThreadToggled(object sender, RoutedEventArgs e)
    {
        // Toggled fires while the page is still being constructed.
        if (!IsLoaded) return;
        Load();
    }

    private void OnClearClick(object sender, RoutedEventArgs e)
    {
        SearchBox.Text = "";
        TalkgroupFilter.SelectedIndex = 0;
        Load();
    }
}
