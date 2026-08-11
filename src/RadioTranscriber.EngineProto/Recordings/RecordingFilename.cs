// ---------------------------------------------------------------------------
// RecordingFilename.cs
//
// Extracts metadata from a recording's filename. The recorder encodes when the
// call happened, which system it came from, which talkgroup it was on and which
// radio transmitted -- all in the name, because the audio file itself carries
// none of it.
//
// Everything here was checked against 5,860 real recordings rather than against
// the documented format alone, which turned up three variants the Python
// version does not handle. See the notes on each below.
// ---------------------------------------------------------------------------

using System.Globalization;
using System.Text.RegularExpressions;

namespace RadioTranscriber.EngineProto.Recordings;

public enum RecordingMode
{
    /// <summary>Trunked system call: has a talkgroup, usually a source radio.</summary>
    Trunked,

    /// <summary>Conventional or analog: identified by channel name, no talkgroup.</summary>
    Conventional,

    /// <summary>Filename didn't match anything we recognise.</summary>
    Unknown,
}

/// <param name="FileName">The original filename, unmodified.</param>
/// <param name="Timestamp">When the call was recorded, from the filename.</param>
/// <param name="SystemName">System (trunked) or channel (conventional), underscores turned back into spaces.</param>
/// <param name="TalkgroupId">Talkgroup, or null for conventional recordings.</param>
/// <param name="IsPatch">True when this talkgroup is a patch of several others.</param>
/// <param name="PatchedTalkgroups">The talkgroups combined by the patch, if listed.</param>
/// <param name="RadioId">Transmitting radio, or null when absent or unknown.</param>
/// <param name="Version">Collision counter the recorder appends when two calls land in the same second.</param>
public sealed record RecordingMetadata(
    string FileName,
    DateTime? Timestamp,
    string SystemName,
    int? TalkgroupId,
    bool IsPatch,
    IReadOnlyList<int> PatchedTalkgroups,
    int? RadioId,
    int? Version,
    RecordingMode Mode)
{
    /// <summary>
    /// What to show when there is no talkgroup name mapped yet.
    /// </summary>
    public string DisplayLabel => Mode switch
    {
        // Only name the members when the filename actually listed them --
        // most patch recordings don't, and "Patch 2522 ()" reads like a bug.
        RecordingMode.Trunked when IsPatch && PatchedTalkgroups.Count > 0 =>
            $"Patch {TalkgroupId} ({string.Join(" + ", PatchedTalkgroups)})",
        RecordingMode.Trunked when IsPatch => $"Patch {TalkgroupId}",
        RecordingMode.Trunked => $"TG {TalkgroupId}",
        RecordingMode.Conventional => SystemName,
        _ => FileName,
    };
}

public static partial class RecordingFilename
{
    /// <summary>
    /// The P25 "all ones" identifier (0xFFFFFF). It is not a real radio -- it
    /// means the source was not reported. Treated as no radio ID at all so it
    /// never shows up in the unit logbook as a radio that transmitted.
    /// </summary>
    private const int UnknownRadioId = 16777215;

    /// <summary>
    /// Trunked recordings.
    ///
    /// Format: YYYYMMDD_HHMMSS[System]__TO_[tg][_[patched]][_FROM_radio][_Vn].wav|mp3
    ///
    /// Three details beyond the documented format, all found in real data:
    ///
    ///   * The talkgroup can carry a "P" prefix (TO_P2522) meaning a PATCH --
    ///     several talkgroups temporarily combined. 125 of 5,860 files. The
    ///     Python version's regex requires digits straight after TO_, so all of
    ///     these fall through to its conventional branch and are misfiled as
    ///     analog channels.
    ///   * A patch may list its members in brackets: TO_P4711_[4710__4712].
    ///   * FROM_ is optional; 505 files have no source radio at all.
    ///
    /// The system name uses a lazy quantifier so it stops at the first "_TO_"
    /// rather than swallowing one that appears inside the system name itself.
    /// </summary>
    [GeneratedRegex(
        @"^(?<date>\d{8})_(?<time>\d{6})(?<system>.+?)__?TO_(?<patch>P)?(?<tg>\d+)" +
        @"(?:_\[(?<members>[\d_]+)\])?" +
        @"(?:_FROM_(?<radio>\d+))?" +
        @"(?:_V(?<version>\d+))?" +
        @"\.(?:wav|mp3)$",
        RegexOptions.IgnoreCase | RegexOptions.ExplicitCapture)]
    private static partial Regex TrunkedPattern { get; }

    /// <summary>
    /// Conventional and analog recordings: timestamp plus a channel name, with
    /// no talkgroup or radio. Only tried after the trunked pattern fails.
    /// </summary>
    [GeneratedRegex(
        @"^(?<date>\d{8})_(?<time>\d{6})(?<system>.+?)(?:_V(?<version>\d+))?\.(?:wav|mp3)$",
        RegexOptions.IgnoreCase | RegexOptions.ExplicitCapture)]
    private static partial Regex ConventionalPattern { get; }

    /// <summary>
    /// Parses a recording filename. Never throws and never returns null -- an
    /// unrecognised name comes back as <see cref="RecordingMode.Unknown"/> with
    /// the filename preserved, because a file we cannot label is still a file
    /// we should transcribe.
    /// </summary>
    public static RecordingMetadata Parse(string fileNameOrPath)
    {
        var fileName = Path.GetFileName(fileNameOrPath);

        var trunked = TrunkedPattern.Match(fileName);
        if (trunked.Success)
        {
            var radio = ParseRadioId(trunked.Groups["radio"]);

            return new RecordingMetadata(
                FileName: fileName,
                Timestamp: ParseTimestamp(trunked.Groups["date"].Value, trunked.Groups["time"].Value),
                SystemName: CleanName(trunked.Groups["system"].Value),
                TalkgroupId: int.Parse(trunked.Groups["tg"].Value, CultureInfo.InvariantCulture),
                IsPatch: trunked.Groups["patch"].Success,
                PatchedTalkgroups: ParseMembers(trunked.Groups["members"]),
                RadioId: radio,
                Version: ParseOptionalInt(trunked.Groups["version"]),
                Mode: RecordingMode.Trunked);
        }

        var conventional = ConventionalPattern.Match(fileName);
        if (conventional.Success)
        {
            return new RecordingMetadata(
                FileName: fileName,
                Timestamp: ParseTimestamp(conventional.Groups["date"].Value, conventional.Groups["time"].Value),
                SystemName: CleanName(conventional.Groups["system"].Value),
                TalkgroupId: null,
                IsPatch: false,
                PatchedTalkgroups: [],
                RadioId: null,
                Version: ParseOptionalInt(conventional.Groups["version"]),
                Mode: RecordingMode.Conventional);
        }

        return new RecordingMetadata(
            FileName: fileName,
            Timestamp: null,
            SystemName: "Unknown",
            TalkgroupId: null,
            IsPatch: false,
            PatchedTalkgroups: [],
            RadioId: null,
            Version: null,
            Mode: RecordingMode.Unknown);
    }

    /// <summary>
    /// Turns the filename's date and time fields into a DateTime.
    /// </summary>
    /// <remarks>
    /// Treated as local time, because the recorder writes local time and the
    /// user reads these timestamps against their own clock. DateTimeKind.Local
    /// is set explicitly so this assumption is visible rather than implied --
    /// it matters once these go into SQLite in Phase 3.
    /// </remarks>
    private static DateTime? ParseTimestamp(string date, string time)
    {
        return DateTime.TryParseExact(
            $"{date}{time}",
            "yyyyMMddHHmmss",
            CultureInfo.InvariantCulture,
            DateTimeStyles.None,
            out var parsed)
            ? DateTime.SpecifyKind(parsed, DateTimeKind.Local)
            : null;
    }

    /// <summary>
    /// Reads the source radio ID, filtering out the P25 "unknown" value.
    /// </summary>
    private static int? ParseRadioId(Group group)
    {
        if (!group.Success) return null;
        if (!int.TryParse(group.Value, CultureInfo.InvariantCulture, out var radio)) return null;

        return radio == UnknownRadioId ? null : radio;
    }

    /// <summary>
    /// Parses the bracketed patch member list, e.g. "4710__4712" or "4553".
    /// </summary>
    private static IReadOnlyList<int> ParseMembers(Group group)
    {
        if (!group.Success) return [];

        return group.Value
            .Split('_', StringSplitOptions.RemoveEmptyEntries)
            .Select(part => int.TryParse(part, CultureInfo.InvariantCulture, out var id) ? id : (int?)null)
            .Where(id => id.HasValue)
            .Select(id => id!.Value)
            .ToList();
    }

    private static int? ParseOptionalInt(Group group) =>
        group.Success && int.TryParse(group.Value, CultureInfo.InvariantCulture, out var value) ? value : null;

    /// <summary>
    /// The recorder replaces spaces with underscores; this puts them back.
    /// </summary>
    private static string CleanName(string raw) => raw.Replace('_', ' ').Trim();
}
