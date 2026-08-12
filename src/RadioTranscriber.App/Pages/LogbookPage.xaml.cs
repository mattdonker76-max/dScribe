using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using RadioTranscriber.Core.Data;

namespace RadioTranscriber.App.Pages;

/// <summary>
/// Every radio heard, how active it is, and where. Naming a unit here is how a
/// list of anonymous numbers slowly turns into something readable.
/// </summary>
public sealed partial class LogbookPage : Page
{
    public LogbookPage() => InitializeComponent();

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        Load();
    }

    private void Load()
    {
        var units = App.Repository.GetRadioActivity(300);
        var named = units.Count(u => !string.IsNullOrWhiteSpace(u.Name));

        SubtitleText.Text = units.Count == 0
            ? "No units heard yet"
            : $"{units.Count:N0} units heard  ·  {named:N0} identified";

        UnitItems.Items.Clear();
        foreach (var unit in units) UnitItems.Items.Add(BuildRow(unit));

        EmptyText.Visibility = units.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private Border BuildRow(TranscriptionRepository.RadioActivity unit)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(230) }); // id + name
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); // usual TG
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) }); // counts
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(120) }); // last heard
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });     // name button

        // --- Identity ---
        var identity = new StackPanel();
        identity.Children.Add(new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(unit.Name) ? $"Unit {unit.RadioId}" : unit.Name,
            FontSize = 14,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = (Brush)Application.Current.Resources["TextPrimaryBrush"],
        });

        // Once a unit is named, the raw ID still matters -- it is what appears
        // in the recording filenames the user may be cross-referencing.
        if (!string.IsNullOrWhiteSpace(unit.Name))
        {
            identity.Children.Add(new TextBlock
            {
                Text = $"ID {unit.RadioId}",
                Style = (Style)Application.Current.Resources["MetaTextStyle"],
            });
        }

        Grid.SetColumn(identity, 0);
        grid.Children.Add(identity);

        // --- Usual talkgroup: the best clue to who this unit is ---
        var usual = new TextBlock
        {
            Text = unit.UsualTalkgroup ?? "",
            Style = (Style)Application.Current.Resources["MetaTextStyle"],
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        Grid.SetColumn(usual, 1);
        grid.Children.Add(usual);

        var counts = new TextBlock
        {
            Text = $"{unit.Transmissions:N0} calls",
            Style = (Style)Application.Current.Resources["MetaTextStyle"],
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(counts, 2);
        grid.Children.Add(counts);

        var lastHeard = new TextBlock
        {
            Text = UiHelpers.RelativeTime(unit.LastHeard),
            Style = (Style)Application.Current.Resources["MetaTextStyle"],
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(lastHeard, 3);
        grid.Children.Add(lastHeard);

        var nameButton = new Button
        {
            Content = string.IsNullOrWhiteSpace(unit.Name) ? "Name" : "Rename",
            Style = (Style)Application.Current.Resources["SubtleButtonStyle"],
            Padding = new Thickness(10, 3, 10, 4),
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center,
        };
        nameButton.Click += async (_, _) => await PromptForNameAsync(unit);
        Grid.SetColumn(nameButton, 4);
        grid.Children.Add(nameButton);

        return new Border
        {
            Style = (Style)Application.Current.Resources["CardBorderStyle"],
            Padding = new Thickness(14, 10, 14, 10),
            Margin = new Thickness(0, 0, 0, 6),
            Child = grid,
        };
    }

    private async Task PromptForNameAsync(TranscriptionRepository.RadioActivity unit)
    {
        var input = new TextBox
        {
            Text = unit.Name ?? "",
            PlaceholderText = "e.g. Engine 12, Sgt Alvarez",
        };

        var dialog = new ContentDialog
        {
            Title = $"Name unit {unit.RadioId}",
            Content = new StackPanel
            {
                Spacing = 10,
                Children =
                {
                    new TextBlock
                    {
                        Text = unit.UsualTalkgroup is null
                            ? $"Heard {unit.Transmissions:N0} times."
                            : $"Heard {unit.Transmissions:N0} times, mostly on {unit.UsualTalkgroup}.",
                        Style = (Style)Application.Current.Resources["MetaTextStyle"],
                        TextWrapping = TextWrapping.Wrap,
                    },
                    input,
                },
            },
            PrimaryButtonText = "Save",
            SecondaryButtonText = "Clear name",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,

            // Required in WinUI 3: a dialog has no implicit parent window, and
            // without this it throws rather than displaying.
            XamlRoot = XamlRoot,
        };

        var result = await dialog.ShowAsync();

        if (result == ContentDialogResult.Primary)
        {
            App.Repository.NameRadio(unit.RadioId, input.Text);
            Load();
        }
        else if (result == ContentDialogResult.Secondary)
        {
            App.Repository.NameRadio(unit.RadioId, null);
            Load();
        }
    }
}
