using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using RadioTranscriber.App.Controls;

namespace RadioTranscriber.App.Pages;

public sealed partial class StatisticsPage : Page
{
    public StatisticsPage() => InitializeComponent();

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        Load();
    }

    private void Load()
    {
        var totals = App.Repository.GetTotals();

        SubtitleText.Text = totals.Earliest is null
            ? "No data yet"
            : $"{totals.Earliest:d MMM yyyy} to {totals.Latest:d MMM yyyy}";

        StatCards.Items.Clear();
        // Same reasoning as the Dashboard: only alerts carries meaning here, so
        // only alerts is coloured. See the note there.
        StatCards.Items.Add(CardFactory.StatCard("Calls", $"{totals.Transcriptions:N0}", "TextPrimaryBrush"));
        StatCards.Items.Add(CardFactory.StatCard("Audio", UiHelpers.Duration(totals.AudioSeconds), "TextPrimaryBrush"));
        StatCards.Items.Add(CardFactory.StatCard("Alerts", $"{totals.Alerts:N0}", "AlertHighBrush"));
        StatCards.Items.Add(CardFactory.StatCard("Talkgroups", $"{totals.Talkgroups:N0}", "TextPrimaryBrush"));
        StatCards.Items.Add(CardFactory.StatCard("Units", $"{totals.Radios:N0}", "TextPrimaryBrush"));

        // Average call length is more useful than total audio alone: it tells
        // you what kind of traffic this system carries.
        if (totals.Transcriptions > 0)
        {
            var average = totals.AudioSeconds / totals.Transcriptions;
            StatCards.Items.Add(CardFactory.StatCard("Avg call", UiHelpers.Duration(average), "TextSecondaryBrush"));
        }

        BuildTalkgroupBars();
        BuildCategoryBars();
        BuildHourBars();
    }

    /// <summary>
    /// Exports the same figures shown on this page.
    /// </summary>
    private async void OnExportClick(object sender, RoutedEventArgs e)
    {
        var totals = App.Repository.GetTotals();

        if (totals.Transcriptions == 0)
        {
            SubtitleText.Text = "Nothing to export yet.";
            return;
        }

        var subtitle = totals.Earliest is null
            ? ""
            : $"{totals.Earliest:d MMM yyyy} to {totals.Latest:d MMM yyyy}";

        var html = Core.Export.HtmlReport.Statistics(
            totals,
            App.Repository.GetBusiestTalkgroups(20),
            App.Repository.GetCategoryBreakdown(),
            App.Repository.GetHourlyDistribution(),
            subtitle);

        var path = await Services.ExportService.SaveHtmlAsync(html, "statistics");
        if (path is not null) Services.ExportService.Open(path);
    }

    private void BuildTalkgroupBars()
    {
        TalkgroupBars.Items.Clear();

        var rows = App.Repository.GetBusiestTalkgroups(12);
        if (rows.Count == 0) return;

        var max = rows.Max(r => r.Calls);

        foreach (var (id, name, calls, _) in rows)
        {
            TalkgroupBars.Items.Add(Bar(
                name ?? $"TG {id}",
                $"{calls:N0}",
                calls / (double)max,
                (Brush)Application.Current.Resources["AccentBrush"]));
        }
    }

    private void BuildCategoryBars()
    {
        CategoryBars.Items.Clear();

        var rows = App.Repository.GetCategoryBreakdown();
        if (rows.Count == 0) return;

        var max = rows.Max(r => r.Calls);

        foreach (var (category, calls) in rows)
        {
            CategoryBars.Items.Add(Bar(
                category,
                $"{calls:N0}",
                calls / (double)max,
                UiHelpers.CategoryBrush(category)));
        }
    }

    /// <summary>
    /// Traffic by hour, with every hour shown even when empty.
    /// </summary>
    /// <remarks>
    /// Showing all 24 rows including zeros is the point: the quiet hours are
    /// as informative as the busy ones, and skipping them would make the shape
    /// of the day misleading.
    /// </remarks>
    private void BuildHourBars()
    {
        HourBars.Items.Clear();

        var byHour = App.Repository.GetHourlyDistribution().ToDictionary(r => r.Hour, r => r.Calls);
        if (byHour.Count == 0) return;

        var max = byHour.Values.Max();

        for (var hour = 0; hour < 24; hour++)
        {
            var calls = byHour.GetValueOrDefault(hour, 0);
            HourBars.Items.Add(Bar(
                $"{hour:00}:00",
                calls == 0 ? "" : $"{calls:N0}",
                max == 0 ? 0 : calls / (double)max,
                (Brush)Application.Current.Resources["AlertLowBrush"],
                labelWidth: 54));
        }
    }

    /// <summary>
    /// One labelled horizontal bar.
    /// </summary>
    /// <remarks>
    /// Hand-built rather than using a charting library: a bar is a Rectangle
    /// in a Grid, and adding a dependency for that would be poor value -- as
    /// well as another licence to vet.
    /// </remarks>
    private static Grid Bar(string label, string value, double fraction, Brush fill, double labelWidth = 170)
    {
        var grid = new Grid { Margin = new Thickness(0, 0, 0, 6) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(labelWidth) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(60) });

        var name = new TextBlock
        {
            Text = label,
            Style = (Style)Application.Current.Resources["MetaTextStyle"],
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        Grid.SetColumn(name, 0);
        grid.Children.Add(name);

        // The track sits behind the bar so short bars still read as "a small
        // share of something" rather than floating in space.
        var track = new Border
        {
            Background = (Brush)Application.Current.Resources["InsetBackgroundBrush"],
            CornerRadius = new CornerRadius(0),
            Height = 14,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };

        var barGrid = new Grid();
        barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(fraction, 0.001), GridUnitType.Star) });
        barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(1 - fraction, 0.001), GridUnitType.Star) });

        var fillBorder = new Border { Background = fill, CornerRadius = new CornerRadius(0) };
        Grid.SetColumn(fillBorder, 0);
        barGrid.Children.Add(fillBorder);

        track.Child = barGrid;
        Grid.SetColumn(track, 1);
        grid.Children.Add(track);

        var count = new TextBlock
        {
            Text = value,
            Style = (Style)Application.Current.Resources["MetaTextStyle"],
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(8, 0, 0, 0),
        };
        Grid.SetColumn(count, 2);
        grid.Children.Add(count);

        return grid;
    }
}
