// ---------------------------------------------------------------------------
// AlertRulesTests.cs
//
// Most of these were written as a throwaway console program on 2026-08-14 while
// building the keyword editor. One of them failed and found a real bug: an
// emptied keyword list was silently replaced with the 33 defaults, while the
// settings page said "No keywords. Nothing will ever raise an alert."
//
// That program was then deleted, which is exactly the problem this project
// exists to fix. Nothing would have caught the bug a second time.
// ---------------------------------------------------------------------------

using System.Text.Json;
using RadioTranscriber.Core.Alerts;
using Xunit;

namespace RadioTranscriber.Core.Tests;

public class AlertRulesTests : IDisposable
{
    private readonly string _dir;
    private readonly string _path;

    public AlertRulesTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "alertrules-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(_dir);
        _path = Path.Combine(_dir, "alerts_config.json");
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
        GC.SuppressFinalize(this);
    }

    // -----------------------------------------------------------------------
    // Matching
    // -----------------------------------------------------------------------

    /// <summary>
    /// The improvement this class makes over the Python original. Whisper's
    /// punctuation varies between clips, so a keyword of "code 3" has to find
    /// "code-3" as well, or the misses are real and silent.
    /// </summary>
    [Theory]
    [InlineData("responding code 3")]
    [InlineData("responding code-3")]
    [InlineData("responding code  3")]
    public void Separator_between_words_is_flexible(string text)
    {
        var rules = new AlertRules([new AlertKeyword("code 3", AlertPriority.High)]);

        Assert.Single(rules.Match(text));
    }

    /// <summary>
    /// The word boundaries matter as much as the flexibility. Without them
    /// "armed" fires on "alarmed" and "fire" on "fired" -- the kind of false
    /// alarm that trains a user to ignore alerts entirely.
    /// </summary>
    [Theory]
    [InlineData("armed", "the resident was alarmed")]
    [InlineData("fire", "he fired twice")]
    [InlineData("shots", "gunshots heard")]
    public void Keywords_do_not_match_inside_longer_words(string keyword, string text)
    {
        var rules = new AlertRules([new AlertKeyword(keyword, AlertPriority.High)]);

        Assert.Empty(rules.Match(text));
    }

    [Fact]
    public void Matching_ignores_case()
    {
        var rules = new AlertRules([new AlertKeyword("shots fired", AlertPriority.High)]);

        Assert.Single(rules.Match("SHOTS FIRED on Main Street"));
    }

    [Fact]
    public void A_disabled_keyword_never_matches()
    {
        var rules = new AlertRules([new AlertKeyword("pursuit", AlertPriority.High, Enabled: false)]);

        Assert.Empty(rules.Match("in pursuit northbound"));
    }

    [Fact]
    public void Matches_come_back_most_urgent_first()
    {
        var rules = new AlertRules(
        [
            new AlertKeyword("traffic stop", AlertPriority.Low),
            new AlertKeyword("shots fired", AlertPriority.High),
            new AlertKeyword("backup", AlertPriority.Medium),
        ]);

        // Deliberately said in the opposite order to the priorities.
        var matches = rules.Match("traffic stop, requesting backup, shots fired");

        Assert.Equal(
            [AlertPriority.High, AlertPriority.Medium, AlertPriority.Low],
            matches.Select(m => m.Priority));
    }

    [Fact]
    public void Highest_priority_of_nothing_is_none()
    {
        var rules = AlertRules.Default;

        Assert.Equal(AlertPriority.None, rules.HighestPriority("nothing of interest here"));
        Assert.Equal(AlertPriority.None, rules.HighestPriority(""));
        Assert.Equal(AlertPriority.None, rules.HighestPriority(null));
    }

    // -----------------------------------------------------------------------
    // Configuration
    // -----------------------------------------------------------------------

    [Fact]
    public async Task Saved_keywords_come_back_unchanged()
    {
        List<AlertKeyword> original =
        [
            new("shots fired", AlertPriority.High),
            new("structure fire", AlertPriority.Medium, Enabled: false),
            new("welfare check", AlertPriority.Low),
        ];

        await AlertRules.SaveAsync(_path, original, soundEnabled: true, notificationsEnabled: false);
        var reloaded = await AlertRules.LoadAsync(_path);

        Assert.Equal(
            original.Select(k => (k.Keyword, k.Priority, k.Enabled)),
            reloaded.Keywords.Select(k => (k.Keyword, k.Priority, k.Enabled)));
    }

    /// <summary>
    /// The file format is shared with the Python app, so a user moving between
    /// them keeps their keywords. Priorities must stay lowercase strings and
    /// the two flags must survive even though this app reads them elsewhere.
    /// </summary>
    [Fact]
    public async Task Saved_file_stays_readable_by_the_Python_app()
    {
        await AlertRules.SaveAsync(
            _path,
            [new AlertKeyword("shots fired", AlertPriority.High)],
            soundEnabled: true,
            notificationsEnabled: false);

        using var doc = JsonDocument.Parse(File.ReadAllText(_path));
        var root = doc.RootElement;

        Assert.True(root.TryGetProperty("sound_enabled", out _));
        Assert.True(root.TryGetProperty("notifications_enabled", out var notifications));
        Assert.False(notifications.GetBoolean());

        var first = root.GetProperty("keywords")[0];
        Assert.Equal("shots fired", first.GetProperty("keyword").GetString());
        Assert.True(first.GetProperty("enabled").GetBoolean());

        var priority = first.GetProperty("priority");
        Assert.Equal(JsonValueKind.String, priority.ValueKind);
        Assert.Equal("high", priority.GetString());
    }

    /// <summary>
    /// The bug this project would have caught. Emptying the list used to be
    /// read back as "no usable configuration" and replaced with the defaults,
    /// so deleting every keyword and restarting brought all 33 back.
    /// </summary>
    [Fact]
    public async Task An_emptied_list_stays_empty()
    {
        await AlertRules.SaveAsync(_path, [], soundEnabled: true, notificationsEnabled: true);
        var reloaded = await AlertRules.LoadAsync(_path);

        Assert.Empty(reloaded.Keywords);
        Assert.Empty(reloaded.Match("shots fired"));
    }

    [Fact]
    public async Task A_missing_file_falls_back_to_the_starter_list()
    {
        var rules = await AlertRules.LoadAsync(Path.Combine(_dir, "not-there.json"));

        Assert.NotEmpty(rules.Keywords);
    }

    /// <summary>
    /// A hand-edited file that no longer parses must not stop the app or leave
    /// it with no alerting at all.
    /// </summary>
    [Fact]
    public async Task A_corrupt_file_falls_back_to_the_starter_list()
    {
        File.WriteAllText(_path, "{ this is not json ");

        var rules = await AlertRules.LoadAsync(_path);

        Assert.NotEmpty(rules.Keywords);
    }

    /// <summary>
    /// The fallback must not be silent. A corrupt config means the user's own
    /// alert rules are gone and the starter set is in force -- a decode
    /// failure costs one recording, this costs the feature. The message has to
    /// name the repair, which is re-saving from the editor.
    /// </summary>
    [Fact]
    public async Task A_corrupt_file_is_reported_not_just_defaulted()
    {
        File.WriteAllText(_path, "{ this is not json ");

        var load = await AlertRules.LoadCheckedAsync(_path);

        Assert.NotNull(load.Problem);
        Assert.Contains("starter keywords", load.Problem);
        Assert.Contains("Settings", load.Problem);
        Assert.NotEmpty(load.Rules.Keywords);
    }

    /// <summary>
    /// A missing file is an ordinary first run, not a problem. Warning about
    /// it would teach the user to ignore the warning that matters.
    /// </summary>
    [Fact]
    public async Task A_missing_file_is_clean_not_a_problem()
    {
        var load = await AlertRules.LoadCheckedAsync(Path.Combine(_dir, "never-existed.json"));

        Assert.Null(load.Problem);
        Assert.NotEmpty(load.Rules.Keywords);
    }

    [Fact]
    public async Task A_healthy_file_loads_clean()
    {
        await AlertRules.SaveAsync(_path, [new AlertKeyword("test", AlertPriority.Low)], true, true);

        var load = await AlertRules.LoadCheckedAsync(_path);

        Assert.Null(load.Problem);
        Assert.Single(load.Rules.Keywords);
    }

    /// <summary>
    /// Saving writes to a temporary file and moves it into place. Since a file
    /// that will not parse falls back to the defaults, a half-written one would
    /// discard every keyword the user had and look like the app resetting
    /// itself.
    /// </summary>
    [Fact]
    public async Task Saving_leaves_no_temporary_file_behind()
    {
        await AlertRules.SaveAsync(_path, AlertRules.Default.Keywords, true, true);

        Assert.True(File.Exists(_path));
        Assert.False(File.Exists(_path + ".tmp"));
    }

    [Fact]
    public async Task Saving_creates_the_folder_if_it_is_missing()
    {
        var nested = Path.Combine(_dir, "does", "not", "exist", "alerts_config.json");

        await AlertRules.SaveAsync(nested, [new AlertKeyword("test", AlertPriority.Low)], true, true);

        Assert.True(File.Exists(nested));
    }

    [Fact]
    public void The_starter_list_is_not_empty_and_has_a_high_priority_entry()
    {
        Assert.NotEmpty(AlertRules.Default.Keywords);
        Assert.Contains(AlertRules.Default.Keywords, k => k.Priority == AlertPriority.High);
    }
}
