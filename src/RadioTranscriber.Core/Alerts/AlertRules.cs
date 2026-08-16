// ---------------------------------------------------------------------------
// AlertRules.cs
//
// Keyword alerts: scans a transcript for phrases the user cares about and
// reports the most urgent match.
//
// Ported from the Python alert_manager.py, with one deliberate improvement.
// The Python alert matcher builds the pattern as \b + escape(keyword) + \b,
// which requires the separator in the transcript to match the keyword exactly:
// a keyword of "code 3" does not match "code-3", and "10-33" does not match
// "10 33". Whisper's punctuation varies between clips, so those misses are
// real. The SAME Python codebase already solves this in its radio-codes
// matcher, joining tokens with [\s\-]+ instead. This uses that better approach
// for alerts too.
// ---------------------------------------------------------------------------

using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace RadioTranscriber.Core.Alerts;

/// <summary>
/// How urgent a matched keyword is. Order matters: higher value = more urgent,
/// which is what the sorting relies on.
/// </summary>
public enum AlertPriority
{
    None = 0,
    Low = 1,
    Medium = 2,
    High = 3,
}

/// <param name="Keyword">The phrase to look for.</param>
/// <param name="Priority">How urgent a match is.</param>
/// <param name="Enabled">Lets a user turn one off without deleting it.</param>
public sealed record AlertKeyword(
    [property: JsonPropertyName("keyword")] string Keyword,
    [property: JsonPropertyName("priority")] AlertPriority Priority,
    [property: JsonPropertyName("enabled")] bool Enabled = true);

/// <param name="Keyword">The configured keyword that matched.</param>
/// <param name="MatchedText">What the transcript actually said, which can differ
/// in spacing or punctuation from the keyword.</param>
/// <param name="Position">Character offset, so the UI can highlight it.</param>
public sealed record AlertMatch(string Keyword, AlertPriority Priority, string MatchedText, int Position);

/// <summary>
/// The configured keyword list, and the matching itself.
/// </summary>
public sealed class AlertRules
{
    private readonly List<(Regex Pattern, AlertKeyword Keyword)> _compiled = [];

    public IReadOnlyList<AlertKeyword> Keywords { get; }

    public AlertRules(IEnumerable<AlertKeyword> keywords)
    {
        Keywords = keywords.ToList();

        // Compile once at construction. These patterns run against every
        // transcript, so rebuilding them per call would be wasteful.
        foreach (var keyword in Keywords)
        {
            if (!keyword.Enabled) continue;

            var pattern = BuildPattern(keyword.Keyword);
            if (pattern is not null) _compiled.Add((pattern, keyword));
        }
    }

    /// <summary>
    /// Turns a keyword into a word-bounded, separator-flexible pattern.
    /// </summary>
    /// <remarks>
    /// "officer down" becomes \bofficer[\s\-]+down\b, which matches
    /// "officer down", "officer-down" and "officer  down" alike.
    ///
    /// The \b anchors matter as much as the flexibility: without them "armed"
    /// would fire on "alarmed" and "fire" on "fired", producing exactly the
    /// kind of false alarm that trains a user to ignore alerts.
    /// </remarks>
    private static Regex? BuildPattern(string keyword)
    {
        var tokens = Regex.Split(keyword.Trim(), @"[\s\-]+")
            .Where(t => !string.IsNullOrEmpty(t))
            .Select(Regex.Escape)
            .ToList();

        if (tokens.Count == 0) return null;

        // \b only works next to a word character. A keyword starting or ending
        // with punctuation would make the anchor silently never match, so those
        // edges drop the anchor instead.
        var leading = char.IsLetterOrDigit(keyword.Trim()[0]) ? @"\b" : "";
        var trailing = char.IsLetterOrDigit(keyword.Trim()[^1]) ? @"\b" : "";

        var body = string.Join(@"[\s\-]+", tokens);

        return new Regex(leading + body + trailing,
            RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant);
    }

    /// <summary>
    /// Finds every enabled keyword present in the text, most urgent first.
    /// </summary>
    public IReadOnlyList<AlertMatch> Match(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return [];

        var matches = new List<AlertMatch>();

        foreach (var (pattern, keyword) in _compiled)
        {
            var match = pattern.Match(text);
            if (match.Success)
            {
                matches.Add(new AlertMatch(keyword.Keyword, keyword.Priority, match.Value, match.Index));
            }
        }

        // Most urgent first; within a priority, whichever was said first.
        return matches
            .OrderByDescending(m => m.Priority)
            .ThenBy(m => m.Position)
            .ToList();
    }

    /// <summary>
    /// The single most urgent priority in this text, or None.
    /// </summary>
    public AlertPriority HighestPriority(string? text)
    {
        var matches = Match(text);
        return matches.Count > 0 ? matches[0].Priority : AlertPriority.None;
    }

    // -----------------------------------------------------------------------
    // Configuration loading
    // -----------------------------------------------------------------------

    /// <summary>
    /// Shape of alerts_config.json. Deliberately matches the Python app's file
    /// exactly, so an existing user's configuration imports without conversion.
    /// </summary>
    private sealed class AlertConfigFile
    {
        [JsonPropertyName("keywords")]
        public List<AlertKeyword> Keywords { get; init; } = [];

        [JsonPropertyName("sound_enabled")]
        public bool SoundEnabled { get; init; } = true;

        [JsonPropertyName("notifications_enabled")]
        public bool NotificationsEnabled { get; init; } = true;
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        // The Python file writes priorities as lowercase strings ("high"), not
        // numbers, so the enum has to be read as a string.
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    /// <summary>Rules, plus what went wrong loading them, if anything did.</summary>
    /// <param name="Problem">Null when the load was clean. A missing file is
    /// clean -- that is an ordinary first run. A file that exists and cannot
    /// be read is not, because it means every alert rule silently reverted to
    /// the defaults, and alerts are the point of the app.</param>
    public sealed record LoadResult(AlertRules Rules, string? Problem);

    /// <summary>
    /// Loads keyword configuration, falling back to the defaults.
    /// </summary>
    public static async Task<AlertRules> LoadAsync(string path, CancellationToken ct = default) =>
        (await LoadCheckedAsync(path, ct)).Rules;

    /// <summary>
    /// Loads keyword configuration and says whether the load was clean.
    /// </summary>
    /// <remarks>
    /// The silent fallback used to cover corruption too, which is the wrong
    /// kind of quiet: a decode failure costs one recording, a corrupt alert
    /// config costs the feature -- the user's own keywords are gone and the
    /// thirty-three defaults are in force with nothing anywhere saying so.
    /// The fallback still happens, because broken alerts are better than no
    /// monitoring, but callers now get a sentence to put in front of the user.
    /// </remarks>
    public static async Task<LoadResult> LoadCheckedAsync(string path, CancellationToken ct = default)
    {
        if (!File.Exists(path)) return new LoadResult(Default, null);

        try
        {
            await using var stream = File.OpenRead(path);
            var config = await JsonSerializer.DeserializeAsync<AlertConfigFile>(stream, JsonOptions, ct);

            if (config is null)
            {
                return new LoadResult(Default,
                    "The alert keyword file was empty of content, so the starter keywords are in force. " +
                    "Re-save your keywords from Settings to repair it.");
            }

            // An empty list is honoured, not replaced with the defaults. It
            // used to fall back, which was harmless while nothing could write
            // this file -- but the keyword editor can now empty it, and a user
            // who deletes every keyword and is told "nothing will ever raise an
            // alert" must not find all thirty-odd back after a restart.
            return new LoadResult(new AlertRules(config.Keywords), null);
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            return new LoadResult(Default,
                "Your alert keywords could not be read, so the starter keywords are in force instead. " +
                $"Re-save your keywords from Settings to repair the file. ({ex.Message})");
        }
    }

    /// <summary>
    /// Writes the keyword configuration, replacing whatever was there.
    /// </summary>
    /// <remarks>
    /// Written to a temporary file and moved into place. The move is the point:
    /// <see cref="LoadAsync"/> falls back to <see cref="Default"/> on a file it
    /// cannot parse, so a write interrupted half way -- a crash, a full disk,
    /// the machine losing power -- would silently discard every keyword the
    /// user had configured and look like the app had reset itself. A move is
    /// atomic, so the file on disk is either the old list or the new one.
    ///
    /// The sound and notification flags are written even though the app reads
    /// those from its own settings, because the file format is shared with the
    /// Python version and dropping fields would make it unreadable there.
    /// </remarks>
    public static async Task SaveAsync(
        string path,
        IEnumerable<AlertKeyword> keywords,
        bool soundEnabled,
        bool notificationsEnabled,
        CancellationToken ct = default)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

        var config = new AlertConfigFile
        {
            Keywords = keywords.ToList(),
            SoundEnabled = soundEnabled,
            NotificationsEnabled = notificationsEnabled,
        };

        var temp = path + ".tmp";

        await using (var stream = File.Create(temp))
        {
            await JsonSerializer.SerializeAsync(stream, config, JsonOptions, ct);
        }

        File.Move(temp, path, overwrite: true);
    }

    /// <summary>
    /// The starter keyword list, carried over from the Python version.
    /// </summary>
    /// <remarks>
    /// These are a starting point, not a recommendation. "fire" at medium
    /// priority fires on every mention of a fire department, which on this
    /// user's traffic is constant -- worth tuning once real alert volume is
    /// visible in the UI.
    /// </remarks>
    public static AlertRules Default { get; } = new(
    [
        new("shots fired", AlertPriority.High),
        new("active shooter", AlertPriority.High),
        new("officer down", AlertPriority.High),
        new("officer needs help", AlertPriority.High),
        new("pursuit", AlertPriority.High),
        new("10-33", AlertPriority.High),
        new("emergency", AlertPriority.High),
        new("mayday", AlertPriority.High),
        new("code 3", AlertPriority.High),
        new("shots", AlertPriority.High),
        new("shooting", AlertPriority.High),
        new("armed", AlertPriority.High),
        new("weapon", AlertPriority.High),

        new("structure fire", AlertPriority.Medium),
        new("fire", AlertPriority.Medium),
        new("injury accident", AlertPriority.Medium),
        new("backup", AlertPriority.Medium),
        new("domestic", AlertPriority.Medium),
        new("assault", AlertPriority.Medium),
        new("robbery", AlertPriority.Medium),
        new("burglary", AlertPriority.Medium),
        new("fight", AlertPriority.Medium),
        new("10-32", AlertPriority.Medium),
        new("code 2", AlertPriority.Medium),
        new("urgent", AlertPriority.Medium),

        new("traffic stop", AlertPriority.Low),
        new("welfare check", AlertPriority.Low),
        new("suspicious", AlertPriority.Low),
        new("alarm", AlertPriority.Low),
        new("10-31", AlertPriority.Low),
        new("disturbance", AlertPriority.Low),
        new("noise complaint", AlertPriority.Low),
        new("trespass", AlertPriority.Low),
    ]);
}
