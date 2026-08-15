// ---------------------------------------------------------------------------
// CsvFile.cs
//
// Reading CSV back in. The counterpart to CsvReport, which only ever wrote it.
//
// Hand-written rather than pulling in a library, because the only files this
// needs to read are ones a user has exported from here and edited in a
// spreadsheet. That is a small, well-understood shape, and it avoids adding a
// dependency whose licence would need clearing.
//
// It is still not naive. Every trap below has been seen in the wild:
//
//   A leading byte order mark, which Excel writes and which otherwise becomes
//   part of the first column's name so no column matches.
//
//   Quoted fields containing the delimiter, a newline, or doubled quotes --
//   exactly what a transcript or a free-text note produces.
//
//   Line endings of either kind, since a file may have been edited on a
//   different machine.
//
//   A semicolon delimiter. Excel writes CSV using the list separator from the
//   user's locale, so in much of Europe a file saved from Excel is semicolon
//   separated. Parsed as commas it yields one enormous column and an import
//   that silently does nothing.
// ---------------------------------------------------------------------------

namespace RadioTranscriber.Core.Export;

public static class CsvFile
{
    /// <summary>
    /// Splits CSV text into rows of fields.
    /// </summary>
    /// <param name="text">The whole file.</param>
    /// <param name="delimiter">
    /// Field separator, or null to work it out from the first line.
    /// </param>
    public static List<string[]> Parse(string text, char? delimiter = null)
    {
        var rows = new List<string[]>();
        if (string.IsNullOrEmpty(text)) return rows;

        // A byte order mark survives File.ReadAllText as a zero-width character
        // at the front of the first field. Left in place it silently breaks
        // header matching, because "radio_id" is no longer equal to "radio_id".
        text = text.TrimStart('﻿');

        var separator = delimiter ?? DetectDelimiter(text);

        var field = new System.Text.StringBuilder();
        var row = new List<string>();
        var inQuotes = false;

        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];

            if (inQuotes)
            {
                if (c != '"')
                {
                    field.Append(c);
                    continue;
                }

                // A doubled quote inside a quoted field is one literal quote.
                if (i + 1 < text.Length && text[i + 1] == '"')
                {
                    field.Append('"');
                    i++;
                    continue;
                }

                inQuotes = false;
                continue;
            }

            switch (c)
            {
                case '"':
                    inQuotes = true;
                    break;

                case '\r':
                    // Swallowed; the newline that follows ends the row. A lone
                    // carriage return ends it too, handled by the \n case not
                    // arriving.
                    if (i + 1 >= text.Length || text[i + 1] != '\n') EndRow(rows, row, field);
                    break;

                case '\n':
                    EndRow(rows, row, field);
                    break;

                default:
                    if (c == separator)
                    {
                        row.Add(field.ToString());
                        field.Clear();
                    }
                    else
                    {
                        field.Append(c);
                    }
                    break;
            }
        }

        // Whatever is left when the text runs out is a final row, unless the
        // file ended with a newline and there is genuinely nothing pending.
        if (field.Length > 0 || row.Count > 0) EndRow(rows, row, field);

        return rows;
    }

    private static void EndRow(List<string[]> rows, List<string> row, System.Text.StringBuilder field)
    {
        row.Add(field.ToString());
        field.Clear();

        // A blank line is not a row. Spreadsheets leave trailing ones behind,
        // and treating them as data means an import reports rows it did not
        // actually have.
        if (row.Count > 1 || row[0].Length > 0) rows.Add(row.ToArray());

        row.Clear();
    }

    /// <summary>
    /// Guesses the field separator from the first line.
    /// </summary>
    /// <remarks>
    /// Whichever candidate appears most often outside quotes wins, with a comma
    /// breaking ties because that is what this app writes. Looking only at the
    /// first line is deliberate: it is the header, which is the one line
    /// guaranteed to contain several separators and no free text.
    /// </remarks>
    private static char DetectDelimiter(string text)
    {
        var end = text.IndexOf('\n');
        var firstLine = end >= 0 ? text[..end] : text;

        var best = ',';
        var bestCount = 0;

        foreach (var candidate in new[] { ',', ';', '\t' })
        {
            var count = 0;
            var inQuotes = false;

            foreach (var c in firstLine)
            {
                if (c == '"') inQuotes = !inQuotes;
                else if (c == candidate && !inQuotes) count++;
            }

            if (count > bestCount)
            {
                best = candidate;
                bestCount = count;
            }
        }

        return best;
    }

    /// <summary>
    /// Maps header names to column positions, case and space insensitively.
    /// </summary>
    /// <remarks>
    /// Users rename columns, reorder them, and add their own. Matching by name
    /// rather than position means all of that keeps working, and an unknown
    /// column is simply ignored rather than shifting everything after it.
    /// </remarks>
    public static Dictionary<string, int> HeaderMap(string[] header)
    {
        var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        for (var i = 0; i < header.Length; i++)
        {
            var key = Normalise(header[i]);
            if (key.Length > 0 && !map.ContainsKey(key)) map[key] = i;
        }

        return map;
    }

    /// <summary>Finds the first of several acceptable column names.</summary>
    public static int Column(Dictionary<string, int> header, params string[] names)
    {
        foreach (var name in names)
        {
            if (header.TryGetValue(Normalise(name), out var index)) return index;
        }

        return -1;
    }

    /// <summary>Reads a field, or empty when the column is absent or short.</summary>
    public static string Value(string[] row, int column) =>
        column >= 0 && column < row.Length ? row[column].Trim() : "";

    private static string Normalise(string name) =>
        name.Trim().Replace(" ", "").Replace("_", "").Replace("-", "");
}
