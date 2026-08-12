// ---------------------------------------------------------------------------
// RadioCodes.cs
//
// The user's radio code reference: ten-codes, priority codes, local shorthand.
//
// Licensing note, and it is not optional: this app ships NO code data. Radio
// code lists are licensed content, so the user supplies their own
// radio_codes.json. We provide the file format, the search and the inline
// matching; they provide the codes. Same arrangement as talkgroups.
//
// Two jobs here. Looking a code up is the obvious one. The more useful one is
// spotting codes inside a transcript so the UI can gloss them, because
// "Code 1" means nothing to someone reading back through traffic they did not
// hear live.
// ---------------------------------------------------------------------------

using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace RadioTranscriber.Core;

/// <param name="Code">How it is written, e.g. "Code 1" or "10-33".</param>
/// <param name="Meaning">What it means, in plain language.</param>
/// <param name="Match">Spoken variants to detect in transcripts, e.g. "code one".</param>
public sealed record RadioCode(
    [property: JsonPropertyName("code")] string Code,
    [property: JsonPropertyName("meaning")] string Meaning,
    [property: JsonPropertyName("match")] List<string>? Match = null)
{
    public string Category { get; init; } = "";
}

public sealed class RadioCodeBook
{
    private readonly List<(Regex Pattern, RadioCode Code)> _compiled = [];

    /// <summary>Codes grouped by the category headings in the file.</summary>
    public IReadOnlyDictionary<string, List<RadioCode>> Categories { get; }

    public IReadOnlyList<RadioCode> All { get; }

    public bool IsEmpty => All.Count == 0;

    /// <summary>Where the file lives, alongside the database and settings.</summary>
    public static string DefaultPath =>
        Path.Combine(
            Path.GetDirectoryName(Data.Database.DefaultPath)!,
            "radio_codes.json");

    public RadioCodeBook(IReadOnlyDictionary<string, List<RadioCode>> categories)
    {
        Categories = categories;
        All = categories.SelectMany(c => c.Value).ToList();

        foreach (var code in All)
        {
            // Every alias gets its own pattern. The code itself is included so
            // "10-33" is found even when the file lists no spoken variants.
            var aliases = new List<string> { code.Code };
            if (code.Match is not null) aliases.AddRange(code.Match);

            foreach (var alias in aliases.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var pattern = BuildPattern(alias);
                if (pattern is not null) _compiled.Add((pattern, code));
            }
        }
    }

    /// <summary>
    /// Word-bounded pattern with flexible separators, matching how the alert
    /// keywords work: "code 1" also matches "code-1" and "code  1".
    /// </summary>
    private static Regex? BuildPattern(string alias)
    {
        var tokens = Regex.Split(alias.Trim(), @"[\s\-]+")
            .Where(t => !string.IsNullOrEmpty(t))
            .Select(Regex.Escape)
            .ToList();

        if (tokens.Count == 0) return null;

        var trimmed = alias.Trim();
        var leading = char.IsLetterOrDigit(trimmed[0]) ? @"\b" : "";
        var trailing = char.IsLetterOrDigit(trimmed[^1]) ? @"\b" : "";

        return new Regex(leading + string.Join(@"[\s\-]+", tokens) + trailing,
            RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant);
    }

    /// <summary>
    /// Filters codes by text typed into a search box.
    /// </summary>
    public IReadOnlyDictionary<string, List<RadioCode>> Search(string? query)
    {
        if (string.IsNullOrWhiteSpace(query)) return Categories;

        var q = query.Trim();

        return Categories
            .Select(pair => (pair.Key, Matches: pair.Value
                .Where(c => c.Code.Contains(q, StringComparison.OrdinalIgnoreCase)
                            || c.Meaning.Contains(q, StringComparison.OrdinalIgnoreCase))
                .ToList()))
            .Where(x => x.Matches.Count > 0)
            .ToDictionary(x => x.Key, x => x.Matches);
    }

    /// <summary>
    /// Finds codes mentioned in a transcript, for inline annotation.
    /// </summary>
    /// <remarks>
    /// Limited, and de-duplicated by code, because the point is a short gloss
    /// under a transcript line. Annotating six codes on one transmission would
    /// bury the transcript itself.
    /// </remarks>
    public IReadOnlyList<RadioCode> FindInText(string? text, int limit = 2)
    {
        if (string.IsNullOrWhiteSpace(text) || _compiled.Count == 0) return [];

        var found = new List<RadioCode>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var (pattern, code) in _compiled)
        {
            if (seen.Contains(code.Code)) continue;
            if (!pattern.IsMatch(text)) continue;

            found.Add(code);
            seen.Add(code.Code);
            if (found.Count >= limit) break;
        }

        return found;
    }

    // -----------------------------------------------------------------------

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    /// <summary>
    /// Loads the user's code file. Returns an empty book when absent.
    /// </summary>
    /// <remarks>
    /// An empty book is a normal state, not an error: most users will not have
    /// created one. Callers should hide code features rather than complain.
    ///
    /// Trailing commas and comments are tolerated because this is a file people
    /// edit by hand, and a stray comma should not silently disable the feature.
    /// </remarks>
    public static RadioCodeBook Load(string? path = null)
    {
        path ??= DefaultPath;

        if (!File.Exists(path)) return Empty;

        try
        {
            var json = File.ReadAllText(path);
            var raw = JsonSerializer.Deserialize<Dictionary<string, List<RadioCode>>>(json, JsonOptions);

            if (raw is null || raw.Count == 0) return Empty;

            // Stamp each code with its category so the UI can group and the
            // HTML export can render headings without a second lookup.
            var categories = raw.ToDictionary(
                pair => pair.Key,
                pair => pair.Value.Select(c => c with { Category = pair.Key }).ToList());

            return new RadioCodeBook(categories);
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            return Empty;
        }
    }

    public static RadioCodeBook Empty { get; } = new(new Dictionary<string, List<RadioCode>>());

    /// <summary>
    /// Writes a small starter file so the user has something to edit.
    /// </summary>
    /// <remarks>
    /// Deliberately three generic, universally published examples rather than a
    /// real agency's code list, which would be exactly the licensed content we
    /// must not ship.
    /// </remarks>
    public static void WriteStarterFile(string? path = null)
    {
        path ??= DefaultPath;
        if (File.Exists(path)) return;

        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

        var starter = new Dictionary<string, List<RadioCode>>
        {
            ["Example - replace with your agency's codes"] =
            [
                new("10-4", "Acknowledged", ["ten four", "ten-four"]),
                new("Code 3", "Emergency response, lights and siren", ["code three"]),
                new("Signal 100", "Emergency traffic only, hold the channel", ["signal one hundred"]),
            ],
        };

        File.WriteAllText(path, JsonSerializer.Serialize(starter, new JsonSerializerOptions
        {
            WriteIndented = true,
        }));
    }
}
