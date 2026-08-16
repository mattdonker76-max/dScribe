// ---------------------------------------------------------------------------
// HtmlReportPaletteTests.cs
//
// The exported reports must use the palette's colours, not hand-picked hex.
// That rule broke once before without any test noticing: the category colours
// were defined in Palette.xaml and CategoryBrush quietly used different values
// for months. These tests parse Palette.xaml out of the repository and fail if
// the report CSS ever drifts from it.
// ---------------------------------------------------------------------------

using System.Text.RegularExpressions;
using RadioTranscriber.Core.Export;
using Xunit;

namespace RadioTranscriber.Core.Tests;

public class HtmlReportPaletteTests
{
    /// <summary>An empty digest is enough: the stylesheet is in every export.</summary>
    private static readonly string Html = HtmlReport.TrafficDigest([], "palette check");

    private static Dictionary<string, string> PaletteColours()
    {
        // Walk up from the test binaries to the repository, the same way the
        // sample-recording lookup does.
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        string? palette = null;

        while (dir is not null)
        {
            var candidate = Path.Combine(
                dir.FullName, "src", "RadioTranscriber.App", "Themes", "Palette.xaml");

            if (File.Exists(candidate)) { palette = candidate; break; }
            dir = dir.Parent;
        }

        Assert.NotNull(palette);

        return Regex
            .Matches(File.ReadAllText(palette!), """<Color x:Key="(\w+)">(#[0-9A-Fa-f]{6})</Color>""")
            .ToDictionary(m => m.Groups[1].Value, m => m.Groups[2].Value);
    }

    /// <summary>
    /// The dark scheme is the app's own palette, verbatim.
    /// </summary>
    [Theory]
    [InlineData("WindowBackgroundColor")]
    [InlineData("CardBackgroundColor")]
    [InlineData("PanelBackgroundColor")]
    [InlineData("TextPrimaryColor")]
    [InlineData("TextSecondaryColor")]
    [InlineData("TextMutedColor")]
    [InlineData("BorderColor")]
    [InlineData("AccentColor")]
    [InlineData("AlertHighColor")]
    [InlineData("AlertMediumColor")]
    [InlineData("AlertLowColor")]
    public void The_report_uses_the_palette_dark_value(string key)
    {
        var colours = PaletteColours();

        Assert.True(colours.ContainsKey(key), $"{key} missing from Palette.xaml");
        Assert.Contains(colours[key], Html, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The light scheme comes from the ReportLight block of the same file.
    /// </summary>
    [Theory]
    [InlineData("ReportLightBackgroundColor")]
    [InlineData("ReportLightPanelColor")]
    [InlineData("ReportLightInsetColor")]
    [InlineData("ReportLightInkColor")]
    [InlineData("ReportLightTextColor")]
    [InlineData("ReportLightMutedColor")]
    [InlineData("ReportLightLineColor")]
    [InlineData("ReportLightAccentColor")]
    public void The_report_uses_the_palette_light_value(string key)
    {
        var colours = PaletteColours();

        Assert.True(colours.ContainsKey(key), $"{key} missing from Palette.xaml");
        Assert.Contains(colours[key], Html, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void The_report_adapts_to_the_readers_scheme()
    {
        Assert.Contains("prefers-color-scheme:dark", Html);
    }

    /// <summary>
    /// Print forces light whatever the screen scheme was: a dark page sent to
    /// a printer wastes toner and reads badly. The print block must come after
    /// the dark block, or the dark values would win under a dark scheme.
    /// </summary>
    [Fact]
    public void Print_forces_the_light_scheme()
    {
        var print = Html.IndexOf("@media print", StringComparison.Ordinal);
        var dark = Html.IndexOf("prefers-color-scheme:dark", StringComparison.Ordinal);

        Assert.True(print > dark, "the print block must follow the dark block");

        var printBlock = Html[print..];
        Assert.Contains("--bg:#FFFFFF", printBlock);
    }

    /// <summary>
    /// The brand faces are embedded, not fetched. A digest opened offline or
    /// archived for years must render identically, so no URL may be loaded at
    /// open time.
    /// </summary>
    [Fact]
    public void Fonts_are_embedded_and_nothing_is_fetched_from_the_network()
    {
        Assert.Contains("font/woff2;base64,", Html);
        Assert.Contains("'Tektur'", Html);
        Assert.Contains("'Outfit'", Html);

        Assert.DoesNotContain("http://", Html);
        Assert.DoesNotContain("https://", Html);
        Assert.DoesNotContain("@import", Html);
    }
}
