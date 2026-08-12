using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using RadioTranscriber.App.Services;
using RadioTranscriber.Core;
using RadioTranscriber.Core.Export;

namespace RadioTranscriber.App;

/// <summary>
/// A searchable reference of the user's radio codes.
/// </summary>
/// <remarks>
/// A separate window rather than a page, because it is something you keep open
/// beside the transcripts while reading them. Putting it in the navigation
/// would mean leaving the traffic to look a code up.
/// </remarks>
public sealed partial class RadioCodesWindow : Window
{
    private RadioCodeBook _book = RadioCodeBook.Empty;

    public RadioCodesWindow()
    {
        InitializeComponent();

        Title = "Radio Codes";
        AppWindow.Resize(new Windows.Graphics.SizeInt32(560, 800));

        LoadCodes();
    }

    private void LoadCodes()
    {
        _book = RadioCodeBook.Load();
        Render();

        // The file is user-supplied and hand-edited, so its location is shown
        // rather than hidden: that is the only way for someone to add to it.
        FooterText.Text = _book.IsEmpty
            ? $"No codes yet. Create {RadioCodeBook.DefaultPath} and press Reload."
            : $"{_book.All.Count} codes  ·  edit {RadioCodeBook.DefaultPath} and press Reload";
    }

    private void Render()
    {
        CodeItems.Items.Clear();

        var matches = _book.Search(SearchBox?.Text);
        var shown = 0;

        foreach (var (category, codes) in matches)
        {
            CodeItems.Items.Add(new TextBlock
            {
                Text = category,
                Style = (Style)Application.Current.Resources["SectionHeaderStyle"],
                Margin = new Thickness(0, 12, 0, 6),
            });

            foreach (var code in codes)
            {
                CodeItems.Items.Add(BuildRow(code));
                shown++;
            }
        }

        EmptyText.Visibility = shown == 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyText.Text = _book.IsEmpty
            ? "No radio codes are configured.\n\n" +
              "This application deliberately ships no code data — code lists are licensed content, " +
              "so you supply your own. Press Reload after creating the file, or use the button below " +
              "to write a small starter file you can edit."
            // Null-conditional for the same reason as the Search call above:
            // Render runs during construction, before the control is assigned.
            : $"No codes match “{SearchBox?.Text}”.";

        // The starter-file offer only makes sense when there is nothing at all.
        if (_book.IsEmpty && CodeItems.Items.Count == 0)
        {
            var create = new Button
            {
                Content = "Create a starter file",
                Style = (Style)Application.Current.Resources["PrimaryButtonStyle"],
                Margin = new Thickness(0, 14, 0, 0),
            };

            create.Click += (_, _) =>
            {
                RadioCodeBook.WriteStarterFile();
                LoadCodes();
            };

            CodeItems.Items.Add(create);
        }
    }

    private static Border BuildRow(RadioCode code)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var label = new TextBlock
        {
            Text = code.Code,
            FontSize = 13,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = (Brush)Application.Current.Resources["AccentBrush"],
            VerticalAlignment = VerticalAlignment.Top,
        };
        Grid.SetColumn(label, 0);
        grid.Children.Add(label);

        var meaning = new TextBlock
        {
            Text = code.Meaning,
            FontSize = 13,
            Foreground = (Brush)Application.Current.Resources["TextSecondaryBrush"],
            TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = true,
        };
        Grid.SetColumn(meaning, 1);
        grid.Children.Add(meaning);

        return new Border
        {
            Style = (Style)Application.Current.Resources["CardBorderStyle"],
            Padding = new Thickness(12, 9, 12, 9),
            Margin = new Thickness(0, 0, 0, 5),
            Child = grid,
        };
    }

    private void OnSearchChanged(object sender, TextChangedEventArgs e) => Render();

    /// <summary>
    /// Re-reads the file, picking up edits without restarting the app.
    /// </summary>
    private void OnReloadClick(object sender, RoutedEventArgs e) => LoadCodes();

    private async void OnExportClick(object sender, RoutedEventArgs e)
    {
        if (_book.IsEmpty) return;

        var html = HtmlReport.RadioCodes(_book);
        var path = await ExportService.SaveHtmlAsync(html, "radio-codes");
        if (path is not null) ExportService.Open(path);
    }
}
