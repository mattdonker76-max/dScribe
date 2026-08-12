using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using Microsoft.UI.Xaml.Shapes;
using RadioTranscriber.App.Services;
using RadioTranscriber.Core.Data;

namespace RadioTranscriber.App.Pages;

/// <summary>
/// Chooses which talkgroups get transcribed.
/// </summary>
/// <remarks>
/// The point is cost, not tidiness: transcription is the only expensive thing
/// this app does, and traffic the user never reads is pure waste of GPU time,
/// disk and power.
/// </remarks>
public sealed partial class TalkgroupsPage : Page
{
    private List<TranscriptionRepository.TalkgroupSetting> _all = [];
    private readonly List<string?> _categories = [];
    private bool _loading;

    public TalkgroupsPage() => InitializeComponent();

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        Load();
    }

    private void Load()
    {
        _all = App.Repository.GetTalkgroupSettings();

        _loading = true;
        var selected = CategoryFilter.SelectedIndex;

        CategoryFilter.Items.Clear();
        _categories.Clear();
        CategoryFilter.Items.Add("All");
        _categories.Add(null);

        foreach (var category in _all.Select(t => t.Category).Where(c => c is not null).Distinct().Order())
        {
            CategoryFilter.Items.Add(category);
            _categories.Add(category);
        }

        CategoryFilter.SelectedIndex = selected >= 0 && selected < _categories.Count ? selected : 0;
        _loading = false;

        Render();
    }

    private List<TranscriptionRepository.TalkgroupSetting> Visible()
    {
        var category = CategoryFilter.SelectedIndex >= 0 && CategoryFilter.SelectedIndex < _categories.Count
            ? _categories[CategoryFilter.SelectedIndex]
            : null;

        return category is null ? _all : _all.Where(t => t.Category == category).ToList();
    }

    private void Render()
    {
        var visible = Visible();

        var disabled = _all.Count(t => !t.TranscribeEnabled);
        var skippedCalls = _all.Where(t => !t.TranscribeEnabled).Sum(t => t.Calls);

        SubtitleText.Text = disabled == 0
            ? $"{_all.Count} talkgroups heard, all transcribed"
            // Naming the call count makes the saving concrete rather than
            // abstract: this is how much traffic is being skipped.
            : $"{_all.Count} talkgroups heard  ·  {disabled} switched off  ·  " +
              $"{skippedCalls:N0} past calls would have been skipped";

        TalkgroupItems.Items.Clear();
        foreach (var talkgroup in visible) TalkgroupItems.Items.Add(BuildRow(talkgroup));

        EmptyText.Visibility = _all.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        // Changes only reach a running session when the filter is refreshed, so
        // say so rather than letting the user wonder why nothing changed.
        RunningNoteText.Visibility = MonitoringService.Instance.IsRunning
            ? Visibility.Visible
            : Visibility.Collapsed;
        RunningNoteText.Text = "Monitoring is running — changes here take effect immediately.";
    }

    private Border BuildRow(TranscriptionRepository.TalkgroupSetting talkgroup)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(120) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var dot = new Ellipse
        {
            Style = (Style)Application.Current.Resources["CategoryDotStyle"],
            Fill = UiHelpers.CategoryBrush(talkgroup.Category),
        };
        Grid.SetColumn(dot, 0);
        grid.Children.Add(dot);

        var names = new StackPanel();
        names.Children.Add(new TextBlock
        {
            Text = talkgroup.Name,
            FontSize = 14,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            // Dim a switched-off talkgroup so the list is scannable at a glance.
            Foreground = (Brush)Application.Current.Resources[
                talkgroup.TranscribeEnabled ? "TextPrimaryBrush" : "TextDimBrush"],
        });
        names.Children.Add(new TextBlock
        {
            Text = $"TG {talkgroup.TalkgroupId}  ·  {talkgroup.Category ?? "uncategorised"}",
            Style = (Style)Application.Current.Resources["MetaTextStyle"],
        });
        Grid.SetColumn(names, 1);
        grid.Children.Add(names);

        var calls = new TextBlock
        {
            Text = $"{talkgroup.Calls:N0} calls",
            Style = (Style)Application.Current.Resources["MetaTextStyle"],
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(calls, 2);
        grid.Children.Add(calls);

        var toggle = new ToggleSwitch
        {
            IsOn = talkgroup.TranscribeEnabled,
            OnContent = "Transcribing",
            OffContent = "Off",
            VerticalAlignment = VerticalAlignment.Center,
        };

        toggle.Toggled += (_, _) =>
        {
            if (_loading) return;
            App.Repository.SetTranscribeEnabled([talkgroup.TalkgroupId], toggle.IsOn);
            ApplyToRunningSession();
            Load();
        };

        Grid.SetColumn(toggle, 3);
        grid.Children.Add(toggle);

        return new Border
        {
            Style = (Style)Application.Current.Resources["CardBorderStyle"],
            Padding = new Thickness(14, 10, 14, 10),
            Margin = new Thickness(0, 0, 0, 6),
            Child = grid,
        };
    }

    /// <summary>
    /// Pushes the change into a running session so it takes effect at once.
    /// </summary>
    private static void ApplyToRunningSession()
    {
        if (MonitoringService.Instance.IsRunning) MonitoringService.Instance.RefreshTalkgroupFilter();
    }

    private void OnCategoryChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || !IsLoaded) return;
        Render();
    }

    private void OnEnableAllClick(object sender, RoutedEventArgs e) => SetAllVisible(true);

    private void OnDisableAllClick(object sender, RoutedEventArgs e) => SetAllVisible(false);

    /// <summary>
    /// Bulk change, scoped to what the category filter is showing.
    /// </summary>
    /// <remarks>
    /// Scoping to the visible set is what makes this useful: "disable all
    /// Public Works" is a real intention, whereas disabling everything rarely is.
    /// </remarks>
    private void SetAllVisible(bool enabled)
    {
        var ids = Visible().Select(t => t.TalkgroupId).ToList();
        if (ids.Count == 0) return;

        App.Repository.SetTranscribeEnabled(ids, enabled);
        ApplyToRunningSession();
        Load();
    }
}
