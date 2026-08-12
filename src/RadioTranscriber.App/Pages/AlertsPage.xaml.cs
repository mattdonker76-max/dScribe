using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using RadioTranscriber.App.Controls;
using RadioTranscriber.Core.Alerts;
using RadioTranscriber.Core.Data;

namespace RadioTranscriber.App.Pages;

public sealed partial class AlertsPage : Page
{
    public AlertsPage() => InitializeComponent();

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        Load();
    }

    private void Load()
    {
        var unreadOnly = UnreadOnlyToggle.IsOn;
        var alerts = App.Repository.GetAlerts(200, unreadOnly);

        var high = alerts.Count(a => a.Priority == AlertPriority.High);
        var unacknowledged = alerts.Count(a => !a.Acknowledged);

        SubtitleText.Text = alerts.Count == 0
            ? "Nothing flagged"
            : $"{alerts.Count} shown  ·  {high} high priority  ·  {unacknowledged} unacknowledged";

        AlertItems.Items.Clear();
        foreach (var alert in alerts) AlertItems.Items.Add(BuildCard(alert));

        EmptyText.Visibility = alerts.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>
    /// One alert: what matched, when, on which talkgroup, and what was said.
    /// </summary>
    private Border BuildCard(TranscriptionRepository.StoredAlert alert)
    {
        var outer = new StackPanel();

        var header = new Grid();
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var badge = CardFactory.PriorityBadge(alert.Priority);
        badge.Margin = new Thickness(0, 0, 10, 0);
        Grid.SetColumn(badge, 0);
        header.Children.Add(badge);

        var titles = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        titles.Children.Add(new TextBlock
        {
            Text = $"“{alert.Keyword}”",
            FontSize = 14,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["TextPrimaryBrush"],
            VerticalAlignment = VerticalAlignment.Center,
        });
        titles.Children.Add(new TextBlock
        {
            Text = alert.TalkgroupName ?? (alert.TalkgroupId is null ? "" : $"TG {alert.TalkgroupId}"),
            Style = (Style)Application.Current.Resources["MetaTextStyle"],
        });
        Grid.SetColumn(titles, 1);
        header.Children.Add(titles);

        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        right.Children.Add(new TextBlock
        {
            Text = UiHelpers.RelativeTime(alert.RecordedAt),
            Style = (Style)Application.Current.Resources["MetaTextStyle"],
        });

        // Acknowledged alerts keep their place in the list but lose the button,
        // so the history stays readable without inviting a pointless click.
        if (!alert.Acknowledged)
        {
            var ack = new Button
            {
                Content = "Acknowledge",
                Style = (Style)Application.Current.Resources["SubtleButtonStyle"],
                Padding = new Thickness(10, 3, 10, 4),
                FontSize = 11,
            };

            ack.Click += (_, _) =>
            {
                App.Repository.AcknowledgeAlert(alert.AlertId);
                Load();
            };

            right.Children.Add(ack);
        }
        else
        {
            right.Children.Add(new TextBlock
            {
                Text = "acknowledged",
                Style = (Style)Application.Current.Resources["MetaTextStyle"],
            });
        }

        Grid.SetColumn(right, 2);
        header.Children.Add(right);

        outer.Children.Add(header);

        outer.Children.Add(new Border
        {
            Style = (Style)Application.Current.Resources["InsetBorderStyle"],
            Child = new TextBlock
            {
                Text = alert.Text,
                Style = (Style)Application.Current.Resources["TranscriptTextStyle"],
            },
        });

        var card = new Border { Style = (Style)Application.Current.Resources["CardBorderStyle"], Child = outer };

        // A coloured left edge makes priority scannable down the list without
        // reading each badge.
        card.BorderThickness = new Thickness(3, 1, 1, 1);
        card.BorderBrush = UiHelpers.PriorityBrush(alert.Priority);

        return card;
    }

    private void OnFilterToggled(object sender, RoutedEventArgs e)
    {
        // Toggled fires during initial load before the page is ready.
        if (!IsLoaded) return;
        Load();
    }

    private void OnAcknowledgeAllClick(object sender, RoutedEventArgs e)
    {
        App.Repository.AcknowledgeAllAlerts();
        Load();
    }

    /// <summary>
    /// Exports the alert log, honouring the unacknowledged-only filter.
    /// </summary>
    private async void OnExportClick(object sender, RoutedEventArgs e)
    {
        var unreadOnly = UnreadOnlyToggle.IsOn;
        var alerts = App.Repository.GetAlerts(2000, unreadOnly);

        if (alerts.Count == 0)
        {
            SubtitleText.Text = "Nothing to export.";
            return;
        }

        var subtitle = unreadOnly
            ? $"{alerts.Count:N0} unacknowledged alerts"
            : $"{alerts.Count:N0} alerts";

        var html = Core.Export.HtmlReport.AlertLog(alerts, subtitle);

        var path = await Services.ExportService.SaveHtmlAsync(html, "alert-log");
        if (path is not null) Services.ExportService.Open(path);
    }

    private async void OnExportCsvClick(object sender, RoutedEventArgs e)
    {
        var alerts = App.Repository.GetAlerts(2000, UnreadOnlyToggle.IsOn);
        if (alerts.Count == 0)
        {
            SubtitleText.Text = "Nothing to export.";
            return;
        }

        await Services.ExportService.SaveCsvAsync(Core.Export.CsvReport.Alerts(alerts), "alert-log");
    }
}
