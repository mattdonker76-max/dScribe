// ---------------------------------------------------------------------------
// UnitLogbookImport.cs
//
// Reading an edited unit logbook back in.
//
// Deliberately split into two steps: work out what would change, show it, then
// apply it. A spreadsheet edit can go wrong in ways nobody notices until
// afterwards -- a sort that moved one column, a find-and-replace that emptied
// more than intended, a file saved from the wrong tab -- and this writes over
// names the user may have spent weeks building up.
//
// Only name and notes are read. Call counts, airtime and first and last heard
// are derived from the traffic; accepting them from a file would be inventing
// history.
// ---------------------------------------------------------------------------

using System.Globalization;
using RadioTranscriber.Core.Export;

namespace RadioTranscriber.Core.Data;

/// <param name="RadioId">The unit this row is about.</param>
/// <param name="Name">Name after the import, or null to clear it.</param>
/// <param name="Notes">Notes after the import, or null to clear them.</param>
/// <param name="Kind">What this row does to the database.</param>
public sealed record UnitLogbookChange(
    int RadioId,
    string? Name,
    string? Notes,
    UnitChangeKind Kind);

public enum UnitChangeKind
{
    /// <summary>The file agrees with what is already stored.</summary>
    Unchanged,

    /// <summary>A name or notes are being set or altered.</summary>
    Updated,

    /// <summary>A name or notes are being emptied.</summary>
    Cleared,

    /// <summary>A unit not currently in the database at all.</summary>
    New,
}

/// <param name="Changes">Every row that would do something, plus unchanged ones.</param>
/// <param name="Skipped">Rows with no usable radio ID.</param>
public sealed record UnitLogbookPlan(
    IReadOnlyList<UnitLogbookChange> Changes,
    int Skipped)
{
    public int Updated => Changes.Count(c => c.Kind == UnitChangeKind.Updated);
    public int Cleared => Changes.Count(c => c.Kind == UnitChangeKind.Cleared);
    public int New => Changes.Count(c => c.Kind == UnitChangeKind.New);
    public int Unchanged => Changes.Count(c => c.Kind == UnitChangeKind.Unchanged);

    /// <summary>Rows that would actually write something.</summary>
    public IEnumerable<UnitLogbookChange> Effective =>
        Changes.Where(c => c.Kind != UnitChangeKind.Unchanged);

    public bool ChangesAnything => Effective.Any();
}

public static class UnitLogbookImport
{
    /// <summary>
    /// Works out what an edited file would do, without doing any of it.
    /// </summary>
    /// <param name="text">The CSV, as read from disk.</param>
    /// <param name="existing">What is currently stored.</param>
    /// <remarks>
    /// Column names are matched loosely, and the same spellings the xlsx radio
    /// importer already accepts are honoured here, so a file from either route
    /// works. A row without a readable radio ID is skipped and counted rather
    /// than guessed at -- there is no safe way to attribute a name to a unit
    /// whose number could not be read.
    /// </remarks>
    public static UnitLogbookPlan Plan(
        string text,
        IReadOnlyList<TranscriptionRepository.UnitLogbookEntry> existing)
    {
        var rows = CsvFile.Parse(text);
        if (rows.Count == 0) return new UnitLogbookPlan([], 0);

        var header = CsvFile.HeaderMap(rows[0]);

        var idColumn = CsvFile.Column(header, "radio_id", "radioid", "radio", "id", "unit", "decimal", "dec");
        var nameColumn = CsvFile.Column(header, "name", "unit_name", "alphatag", "alpha", "description");
        var notesColumn = CsvFile.Column(header, "notes", "note", "comment", "comments", "agency");

        // Without an ID column nothing can be matched, so nothing is proposed.
        // Reporting every row as skipped says why, rather than silently
        // producing an import that does nothing.
        if (idColumn < 0) return new UnitLogbookPlan([], rows.Count - 1);

        var current = existing.ToDictionary(u => u.RadioId);
        var seen = new HashSet<int>();

        var changes = new List<UnitLogbookChange>();
        var skipped = 0;

        for (var i = 1; i < rows.Count; i++)
        {
            var row = rows[i];

            if (!TryReadId(CsvFile.Value(row, idColumn), out var radioId))
            {
                skipped++;
                continue;
            }

            // A unit listed twice is the user's file, not ours to merge. The
            // first wins, matching how a spreadsheet lookup would behave.
            if (!seen.Add(radioId)) continue;

            var name = Blank(CsvFile.Value(row, nameColumn));
            var notes = Blank(CsvFile.Value(row, notesColumn));

            if (!current.TryGetValue(radioId, out var stored))
            {
                changes.Add(new UnitLogbookChange(radioId, name, notes, UnitChangeKind.New));
                continue;
            }

            var sameName = string.Equals(name, stored.Name, StringComparison.Ordinal);
            var sameNotes = string.Equals(notes, stored.Notes, StringComparison.Ordinal);

            if (sameName && sameNotes)
            {
                changes.Add(new UnitLogbookChange(radioId, name, notes, UnitChangeKind.Unchanged));
                continue;
            }

            // Emptying something the user had written is called out separately.
            // It is the change most likely to be an accident, and the one they
            // would most want to catch before it happens.
            var clearing = (name is null && stored.Name is not null)
                        || (notes is null && stored.Notes is not null);

            changes.Add(new UnitLogbookChange(
                radioId, name, notes,
                clearing ? UnitChangeKind.Cleared : UnitChangeKind.Updated));
        }

        return new UnitLogbookPlan(changes, skipped);
    }

    /// <summary>
    /// Turns a plan into the entries to upsert. Unchanged rows are left out.
    /// </summary>
    public static List<RadioEntry> ToEntries(UnitLogbookPlan plan) =>
        plan.Effective
            .Select(c => new RadioEntry(c.RadioId, c.Name, c.Notes))
            .ToList();

    /// <summary>
    /// Reads a radio ID, tolerating what spreadsheets do to numbers.
    /// </summary>
    /// <remarks>
    /// Excel readily turns an ID into "426506.00", and thousands separators
    /// appear when a column has been formatted as a number. Both are the same
    /// unit, and refusing them would send the user hunting for a fault in
    /// their data that is really a fault in ours.
    /// </remarks>
    private static bool TryReadId(string value, out int radioId)
    {
        radioId = 0;
        if (string.IsNullOrWhiteSpace(value)) return false;

        if (int.TryParse(value, NumberStyles.Integer | NumberStyles.AllowThousands,
                CultureInfo.InvariantCulture, out radioId))
        {
            return true;
        }

        if (double.TryParse(value, NumberStyles.Float | NumberStyles.AllowThousands,
                CultureInfo.InvariantCulture, out var asDouble)
            && Math.Abs(asDouble - Math.Round(asDouble)) < 0.0001
            && asDouble is > int.MinValue and < int.MaxValue)
        {
            radioId = (int)Math.Round(asDouble);
            return true;
        }

        return false;
    }

    private static string? Blank(string value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
