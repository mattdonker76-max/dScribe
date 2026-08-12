// ---------------------------------------------------------------------------
// CardFactory.cs
//
// Builds the repeated visual elements -- stat cards and transcript cards -- in
// code rather than as XAML DataTemplates.
//
// That is a deliberate trade. A DataTemplate would need value converters for
// the category colour, the duration text, the relative time and the alert
// styling, which is four extra classes and a lot of XAML plumbing to render
// one card. Building it here keeps the whole card in one readable method,
// which matters more while the design is still moving.
// ---------------------------------------------------------------------------

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using RadioTranscriber.Core.Alerts;
using RadioTranscriber.Core.Data;

namespace RadioTranscriber.App.Controls;

public static class CardFactory
{
    private static Style Style(string key) => (Style)Application.Current.Resources[key];
    private static Brush Brush(string key) => (Brush)Application.Current.Resources[key];

    /// <summary>
    /// A headline number with a label under it.
    /// </summary>
    public static Border StatCard(string label, string value, string brushKey)
    {
        var stack = new StackPanel();

        stack.Children.Add(new TextBlock
        {
            Text = value,
            Style = Style("StatValueStyle"),
            Foreground = Brush(brushKey),
        });

        stack.Children.Add(new TextBlock
        {
            Text = label.ToUpperInvariant(),
            Style = Style("StatLabelStyle"),
        });

        return new Border { Style = Style("StatCardStyle"), Child = stack };
    }

    /// <summary>
    /// A transcript card: who, when, how long, and what was said.
    /// </summary>
    /// <param name="showRelativeTime">Relative on the dashboard where recency
    /// matters, absolute in transcript history where the date matters.</param>
    public static Border TranscriptCard(StoredTranscription row, bool showRelativeTime = true)
    {
        var outer = new StackPanel();

        // --- Header: category dot, name, alert badge, time ---
        var header = new Grid();
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var dot = new Ellipse
        {
            Style = Style("CategoryDotStyle"),
            Fill = UiHelpers.CategoryBrush(row.Category),
        };
        Grid.SetColumn(dot, 0);
        header.Children.Add(dot);

        var titleRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };

        titleRow.Children.Add(new TextBlock
        {
            Text = UiHelpers.DisplayName(row.TalkgroupName, row.TalkgroupId, row.SystemName),
            FontSize = 14,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = Brush("TextPrimaryBrush"),
            VerticalAlignment = VerticalAlignment.Center,
        });

        if (row.HighestPriority != AlertPriority.None)
        {
            titleRow.Children.Add(PriorityBadge(row.HighestPriority));
        }

        // The watchdog fired: the text is partial, and saying so is more
        // honest than presenting it as a complete transcript.
        if (row.Rough)
        {
            titleRow.Children.Add(new TextBlock
            {
                Text = "partial",
                FontSize = 11,
                Foreground = Brush("WarningBrush"),
                VerticalAlignment = VerticalAlignment.Center,
            });
        }

        Grid.SetColumn(titleRow, 1);
        header.Children.Add(titleRow);

        var when = new TextBlock
        {
            Text = showRelativeTime
                ? UiHelpers.RelativeTime(row.RecordedAt)
                : row.RecordedAt.ToString("MMM d, yyyy  HH:mm:ss"),
            Style = Style("MetaTextStyle"),
        };
        Grid.SetColumn(when, 2);
        header.Children.Add(when);

        outer.Children.Add(header);

        // --- Metadata line ---
        var meta = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            Margin = new Thickness(17, 6, 0, 0),
        };

        meta.Children.Add(MetaText(row.RecordedAt.ToString("HH:mm:ss")));
        meta.Children.Add(MetaText("|"));
        meta.Children.Add(MetaText(UiHelpers.Duration(row.AudioSeconds)));

        if (row.RadioId is not null)
        {
            meta.Children.Add(MetaText("|"));
            // A named radio is far more useful than a number, so prefer it.
            meta.Children.Add(MetaText(row.RadioName ?? $"Unit {row.RadioId}"));
        }

        outer.Children.Add(meta);

        // --- Transcript text, in a recessed inset ---
        var textBlock = new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(row.Text) ? "(no speech detected)" : row.Text,
            Style = Style("TranscriptTextStyle"),
        };

        if (string.IsNullOrWhiteSpace(row.Text))
        {
            textBlock.Foreground = Brush("TextDimBrush");
            textBlock.FontStyle = Windows.UI.Text.FontStyle.Italic;
        }

        outer.Children.Add(new Border
        {
            Style = Style("InsetBorderStyle"),
            Child = textBlock,
        });

        return new Border { Style = Style("CardBorderStyle"), Child = outer };
    }

    /// <summary>
    /// Small coloured pill showing an alert's priority.
    /// </summary>
    public static Border PriorityBadge(AlertPriority priority)
    {
        var brush = UiHelpers.PriorityBrush(priority);

        return new Border
        {
            Background = brush,
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(7, 1, 7, 2),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = priority.ToString().ToUpperInvariant(),
                FontSize = 10,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Microsoft.UI.Colors.White),
            },
        };
    }

    private static TextBlock MetaText(string text) =>
        new() { Text = text, Style = Style("MetaTextStyle") };
}
