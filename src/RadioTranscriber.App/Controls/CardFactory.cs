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
        // honest than presenting it as a complete transcript. Not shown
        // alongside an error card -- "partial" would read as if there is
        // some text here worth trusting, and there is not.
        if (row.Rough && !row.Errored)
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

        // Playback, when the audio still exists. Saying why it is unavailable
        // is better than silently offering nothing: it tells the user the
        // retention setting worked rather than that something broke.
        //
        // "Missing" and "expired" are deliberately different words. Expired
        // means retention deleted it on purpose. Missing means the row still
        // claims a file that is not there -- deleted outside the app, or on a
        // drive that is not currently attached. Showing nothing at all in that
        // case, which is what this did, reads as the app being broken.
        if (row.CanPlayAudio)
        {
            meta.Children.Add(MetaText("|"));
            meta.Children.Add(PlayButton(row.AudioPath!));
        }
        else if (row.AudioExpired)
        {
            meta.Children.Add(MetaText("|"));
            meta.Children.Add(MetaText("audio expired"));
        }
        else if (!string.IsNullOrEmpty(row.AudioPath))
        {
            meta.Children.Add(MetaText("|"));
            meta.Children.Add(MetaText("audio missing"));
        }

        outer.Children.Add(meta);

        // --- Transcript text, in a recessed inset ---
        //
        // "Error transcribing" is deliberately distinct from "(no speech
        // detected)". The two used to look identical -- an empty transcript
        // either way -- which is how a stuck transcription engine produced a
        // full day of silent-looking cards before anyone noticed.
        var textBlock = new TextBlock
        {
            Text = row.Errored
                ? "Error transcribing"
                : string.IsNullOrWhiteSpace(row.Text) ? "(no speech detected)" : row.Text,
            Style = Style("TranscriptTextStyle"),
        };

        if (row.Errored)
        {
            textBlock.Foreground = Brush("DangerBrush");
            textBlock.FontStyle = Windows.UI.Text.FontStyle.Italic;
        }
        else if (string.IsNullOrWhiteSpace(row.Text))
        {
            textBlock.Foreground = Brush("TextDimBrush");
            textBlock.FontStyle = Windows.UI.Text.FontStyle.Italic;
        }

        var inset = new StackPanel();
        inset.Children.Add(textBlock);

        // Gloss any radio codes mentioned. This is the half of the codes
        // feature that earns its place: "Code 2" means nothing to someone
        // reading back through traffic they did not hear live.
        var gloss = CodeGloss(row.Text);
        if (gloss is not null) inset.Children.Add(gloss);

        outer.Children.Add(new Border
        {
            Style = Style("InsetBorderStyle"),
            Child = inset,
        });

        return new Border { Style = Style("CardBorderStyle"), Child = outer };
    }

    /// <summary>
    /// A small italic line explaining any radio codes found in the text.
    /// </summary>
    /// <remarks>
    /// Returns null when there is nothing to say, so no empty element is added
    /// to every card. Deliberately understated: it is an annotation on the
    /// transcript, not a competing headline.
    /// </remarks>
    private static TextBlock? CodeGloss(string? text)
    {
        var codes = Services.RadioCodeService.Current.FindInText(text);
        if (codes.Count == 0) return null;

        return new TextBlock
        {
            Text = string.Join("   ", codes.Select(c => $"{c.Code} = {c.Meaning}")),
            FontSize = 11,
            FontStyle = Windows.UI.Text.FontStyle.Italic,
            Foreground = Brush("TextDimBrush"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 6, 0, 0),
        };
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
            CornerRadius = new CornerRadius(0),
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

    /// <summary>
    /// Plays every transmission in a conversation, in order.
    /// </summary>
    private static Button PlayAllButton(List<string> paths)
    {
        var button = new Button
        {
            Content = $"play all ({paths.Count})",
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
            FontSize = 11,
            Foreground = Brush("AccentBrush"),
            VerticalAlignment = VerticalAlignment.Center,
        };

        button.Click += (_, _) =>
        {
            var player = Services.AudioPlayer.Instance;

            if (player.IsPlayingQueue)
            {
                player.Stop();
                button.Content = $"play all ({paths.Count})";
                return;
            }

            player.PlayAll(paths);
            button.Content = "stop";

            Action? onStopped = null;
            onStopped = () =>
            {
                button.DispatcherQueue.TryEnqueue(() => button.Content = $"play all ({paths.Count})");
                player.Stopped -= onStopped;
            };
            player.Stopped += onStopped;
        };

        return button;
    }

    /// <summary>
    /// A small play/stop toggle for one recording.
    /// </summary>
    /// <remarks>
    /// Deliberately a plain text button rather than an icon with a border: the
    /// metadata line is 11pt and a full-size button would dominate the card.
    /// </remarks>
    private static Button PlayButton(string audioPath)
    {
        var button = new Button
        {
            Content = "play",
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
            FontSize = 11,
            Foreground = Brush("AccentBrush"),
            VerticalAlignment = VerticalAlignment.Center,
        };

        button.Click += (_, _) =>
        {
            var player = Services.AudioPlayer.Instance;

            // Clicking the button of the clip already playing stops it.
            if (player.NowPlaying == audioPath)
            {
                player.Stop();
                button.Content = "play";
                return;
            }

            if (player.Play(audioPath))
            {
                button.Content = "stop";

                // Reset the label when playback ends on its own. The handler
                // removes itself so buttons do not accumulate subscriptions
                // over a long session.
                Action? onStopped = null;
                onStopped = () =>
                {
                    button.DispatcherQueue.TryEnqueue(() => button.Content = "play");
                    player.Stopped -= onStopped;
                };
                player.Stopped += onStopped;
            }
            else
            {
                button.Content = "unavailable";
                button.IsEnabled = false;
            }
        };

        return button;
    }

    /// <summary>
    /// A conversation: several transmissions on one talkgroup, grouped.
    /// </summary>
    /// <remarks>
    /// The header carries what the exchange was, and the transmissions sit
    /// inside in the order they were spoken -- oldest first, unlike everywhere
    /// else in the app, because a conversation only reads correctly forwards.
    /// </remarks>
    public static Border ConversationCard(Core.Recordings.ConversationThread thread)
    {
        var outer = new StackPanel();

        var header = new Grid { Margin = new Thickness(0, 0, 0, 4) };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var dot = new Ellipse { Style = Style("CategoryDotStyle"), Fill = UiHelpers.CategoryBrush(thread.Category) };
        Grid.SetColumn(dot, 0);
        header.Children.Add(dot);

        var titles = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        titles.Children.Add(new TextBlock
        {
            Text = thread.Label,
            FontSize = 15,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = Brush("TextPrimaryBrush"),
            VerticalAlignment = VerticalAlignment.Center,
        });

        if (thread.HasAlert) titles.Children.Add(PriorityBadge(thread.HighestPriority));

        // Play the whole exchange. This is how an incident is actually
        // reviewed -- clicking play on each transmission in turn is the
        // friction that stops people listening at all.
        var playable = thread.Transmissions.Where(t => t.CanPlayAudio).Select(t => t.AudioPath!).ToList();
        if (playable.Count > 1) titles.Children.Add(PlayAllButton(playable));

        Grid.SetColumn(titles, 1);
        header.Children.Add(titles);

        var when = new TextBlock
        {
            Text = thread.Started.ToString("MMM d, HH:mm:ss"),
            Style = Style("MetaTextStyle"),
        };
        Grid.SetColumn(when, 2);
        header.Children.Add(when);

        outer.Children.Add(header);

        // Summary line: what a user needs to decide whether to read the whole
        // exchange.
        var participants = thread.ParticipantCount == 1
            ? "1 unit"
            : $"{thread.ParticipantCount} units";

        outer.Children.Add(new TextBlock
        {
            Text = $"{thread.Transmissions.Count} transmissions · {participants} · " +
                   $"over {UiHelpers.Duration(thread.Span.TotalSeconds)}",
            Style = Style("MetaTextStyle"),
            Margin = new Thickness(17, 0, 0, 8),
        });

        // Each transmission, oldest first.
        var body = new StackPanel { Margin = new Thickness(17, 0, 0, 0), Spacing = 6 };

        foreach (var item in thread.Transmissions)
        {
            var line = new StackPanel();

            var lineMeta = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            lineMeta.Children.Add(MetaText(item.RecordedAt.ToString("HH:mm:ss")));
            lineMeta.Children.Add(MetaText(item.RadioName ?? (item.RadioId is null ? "unknown unit" : $"Unit {item.RadioId}")));

            if (item.CanPlayAudio) lineMeta.Children.Add(PlayButton(item.AudioPath!));

            line.Children.Add(lineMeta);

            var lineInset = new StackPanel();
            lineInset.Children.Add(new TextBlock
            {
                Text = item.Errored
                    ? "Error transcribing"
                    : string.IsNullOrWhiteSpace(item.Text) ? "(no speech detected)" : item.Text,
                Style = Style("TranscriptTextStyle"),
                Foreground = item.Errored
                    ? Brush("DangerBrush")
                    : string.IsNullOrWhiteSpace(item.Text)
                        ? Brush("TextDimBrush")
                        : Brush("TextPrimaryBrush"),
            });

            var lineGloss = CodeGloss(item.Text);
            if (lineGloss is not null) lineInset.Children.Add(lineGloss);

            line.Children.Add(new Border
            {
                Style = Style("InsetBorderStyle"),
                Margin = new Thickness(0, 3, 0, 0),
                Child = lineInset,
            });

            body.Children.Add(line);
        }

        outer.Children.Add(body);

        return new Border { Style = Style("CardBorderStyle"), Child = outer };
    }
}
