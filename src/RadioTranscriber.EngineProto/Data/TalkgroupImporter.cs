// ---------------------------------------------------------------------------
// TalkgroupImporter.cs
//
// Reads talkgroup and radio-ID spreadsheets.
//
// Users export these from RadioReference themselves -- we ship none of that
// data, deliberately, because it is licensed. The export format is
// Decimal / Hex / Alpha Tag / Mode / Description / Tag / Category, but people
// also hand-maintain simpler sheets, so columns are located by name rather
// than by position.
//
// Reading is done with ExcelDataReader (MIT). ClosedXML was the obvious
// alternative but it depends on SixLabors.Fonts, which carries a revenue-based
// split licence rather than a plain permissive one -- not something to build a
// product for sale on top of.
// ---------------------------------------------------------------------------

using System.Data;
using System.Globalization;
using System.Text;
using ExcelDataReader;

namespace RadioTranscriber.EngineProto.Data;

public static class TalkgroupImporter
{
    /// <summary>
    /// Category keywords, carried over from the Python version so an imported
    /// sheet lands in the same categories the user is used to.
    /// </summary>
    private static readonly (string Category, string[] Keywords)[] CategoryKeywords =
    [
        ("Sheriff", ["sheriff", "epso", "detention", "swat", "sar", "search and rescue"]),
        ("Police", ["police", "pd ", " pd", "svpd", "state patrol", "csp "]),
        ("Fire", ["fire", "engine", "ladder", "rescue"]),
        ("EMS", ["ems", "ambulance", "medic", "amr", "hospital"]),
        ("Public Works", ["public works", "utilities", "water", "roads", "transit"]),
        ("Government", ["city", "county", "government", "admin", "schools"]),
    ];

    private static bool _encodingRegistered;

    /// <summary>
    /// ExcelDataReader needs the legacy code pages registered before it can
    /// read older binary .xls files. Harmless for .xlsx, and doing it once
    /// here means callers never have to remember.
    /// </summary>
    private static void EnsureEncodingRegistered()
    {
        if (_encodingRegistered) return;
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        _encodingRegistered = true;
    }

    /// <summary>
    /// Reads a talkgroup spreadsheet.
    /// </summary>
    public static List<TalkgroupEntry> ReadTalkgroups(string path)
    {
        var table = ReadFirstSheet(path);
        var entries = new List<TalkgroupEntry>();

        // Locate columns by normalised name, so "Alpha Tag", "alpha_tag" and
        // "ALPHATAG" all resolve to the same thing.
        var idColumn = FindColumn(table, "decimal", "dec", "talkgroup", "tgid", "id", "talkgroupid");
        var alphaColumn = FindColumn(table, "alphatag", "alpha", "shortname");
        var descriptionColumn = FindColumn(table, "description", "name", "talkgroupname");
        var tagColumn = FindColumn(table, "tag", "servicetag", "service");
        var categoryColumn = FindColumn(table, "category", "group");

        // Fallbacks for hand-made sheets with unrecognised headers. "hex" and
        // "mode" are excluded explicitly: an earlier version of the Python
        // importer grabbed the first two columns and ended up showing every
        // talkgroup's name as its hex code.
        idColumn ??= FirstColumnExcept(table, "hex", "mode");
        if (alphaColumn is null && descriptionColumn is null)
        {
            descriptionColumn = FirstColumnExcept(table, "hex", "mode", idColumn?.ColumnName?.ToLowerInvariant() ?? "");
        }

        if (idColumn is null) return entries;

        foreach (DataRow row in table.Rows)
        {
            if (!TryReadInt(row, idColumn, out var talkgroupId)) continue;

            var alpha = ReadString(row, alphaColumn);
            var description = ReadString(row, descriptionColumn);
            var tag = ReadString(row, tagColumn);
            var sheetCategory = ReadString(row, categoryColumn);

            // Prefer the short Alpha Tag for display -- it is what fits on a
            // transcript card. Fall back to the longer description.
            var name = !string.IsNullOrWhiteSpace(alpha) ? alpha
                     : !string.IsNullOrWhiteSpace(description) ? description
                     : $"TG {talkgroupId}";

            entries.Add(new TalkgroupEntry(
                talkgroupId,
                name,
                string.IsNullOrWhiteSpace(description) ? null : description,
                Categorize(tag, name, description, sheetCategory)));
        }

        return entries;
    }

    /// <summary>
    /// Reads a radio-ID spreadsheet. These are usually hand-maintained and are
    /// often just a column of IDs with names filled in over time.
    /// </summary>
    public static List<RadioEntry> ReadRadios(string path)
    {
        var table = ReadFirstSheet(path);
        var entries = new List<RadioEntry>();

        var idColumn = FindColumn(table, "decimal", "dec", "radioid", "radio", "id", "unit")
                       ?? (table.Columns.Count > 0 ? table.Columns[0] : null);
        var nameColumn = FindColumn(table, "alphatag", "alpha", "name", "description", "unitname");
        var notesColumn = FindColumn(table, "notes", "comment", "comments", "agency");

        if (idColumn is null) return entries;

        foreach (DataRow row in table.Rows)
        {
            if (!TryReadInt(row, idColumn, out var radioId)) continue;

            var name = ReadString(row, nameColumn);
            var notes = ReadString(row, notesColumn);

            entries.Add(new RadioEntry(
                radioId,
                string.IsNullOrWhiteSpace(name) ? null : name,
                string.IsNullOrWhiteSpace(notes) ? null : notes));
        }

        return entries;
    }

    /// <summary>
    /// Works out which app category a talkgroup belongs to.
    /// </summary>
    /// <remarks>
    /// RadioReference's own "Tag" column is the most reliable signal, so it is
    /// checked first. Sheriff and Police both tag as "Law Dispatch", hence the
    /// extra look for sheriff-specific words before defaulting to Police.
    /// Only if the tag says nothing useful do we fall back to guessing from
    /// the name.
    /// </remarks>
    private static string Categorize(string tag, string name, string description, string sheetCategory)
    {
        var t = tag.ToLowerInvariant();
        var blob = $"{name} {description} {sheetCategory}".ToLowerInvariant();

        if (t.Contains("law") || t.Contains("police") || t.Contains("sheriff"))
        {
            return blob.Contains("sheriff") || blob.Contains("epso") || blob.Contains("detention")
                ? "Sheriff"
                : "Police";
        }

        if (t.Contains("fire")) return "Fire";
        if (t.Contains("ems") || t.Contains("medical") || t.Contains("hospital")) return "EMS";
        if (t.Contains("public works") || t.Contains("utilities") || t.Contains("transportation")) return "Public Works";
        if (t.Contains("school") || t.Contains("government") || t.Contains("corrections") || t.Contains("municip")) return "Government";

        foreach (var (category, keywords) in CategoryKeywords)
        {
            if (keywords.Any(blob.Contains)) return category;
        }

        return "Other";
    }

    // -----------------------------------------------------------------------

    private static DataTable ReadFirstSheet(string path)
    {
        EnsureEncodingRegistered();

        using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = ExcelReaderFactory.CreateReader(stream);

        var dataSet = reader.AsDataSet(new ExcelDataSetConfiguration
        {
            ConfigureDataTable = _ => new ExcelDataTableConfiguration
            {
                // Treat the first row as headers, which is what every export
                // and nearly every hand-made sheet does.
                UseHeaderRow = true,
            },
        });

        if (dataSet.Tables.Count == 0)
            throw new InvalidDataException($"{Path.GetFileName(path)} contains no worksheets.");

        return dataSet.Tables[0];
    }

    private static DataColumn? FindColumn(DataTable table, params string[] names)
    {
        foreach (var name in names)
        {
            foreach (DataColumn column in table.Columns)
            {
                if (Normalize(column.ColumnName) == name) return column;
            }
        }

        return null;
    }

    private static DataColumn? FirstColumnExcept(DataTable table, params string[] excluded)
    {
        foreach (DataColumn column in table.Columns)
        {
            if (!excluded.Contains(Normalize(column.ColumnName))) return column;
        }

        return table.Columns.Count > 0 ? table.Columns[0] : null;
    }

    private static string Normalize(string value) =>
        value.ToLowerInvariant().Replace(" ", "").Replace("_", "");

    private static string ReadString(DataRow row, DataColumn? column)
    {
        if (column is null) return "";
        var value = row[column];
        return value is null or DBNull ? "" : value.ToString()?.Trim() ?? "";
    }

    /// <summary>
    /// Reads a numeric cell. Excel hands back doubles for numbers and strings
    /// for anything typed as text, so both have to be handled.
    /// </summary>
    private static bool TryReadInt(DataRow row, DataColumn column, out int result)
    {
        result = 0;
        var value = row[column];
        if (value is null or DBNull) return false;

        switch (value)
        {
            case double d when d is >= int.MinValue and <= int.MaxValue:
                result = (int)d;
                return true;
            case int i:
                result = i;
                return true;
            default:
                return int.TryParse(
                    value.ToString()?.Trim(),
                    NumberStyles.Integer,
                    CultureInfo.InvariantCulture,
                    out result);
        }
    }
}
