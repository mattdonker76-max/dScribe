// ---------------------------------------------------------------------------
// CsvFileTests.cs
//
// CSV parsing is the classic "works until it doesn't". Every case here is one
// a real exported-and-edited file can produce, and every one of them fails
// silently rather than loudly: a mis-parsed file does not throw, it just
// imports the wrong thing or nothing at all.
// ---------------------------------------------------------------------------

using RadioTranscriber.Core.Export;
using Xunit;

namespace RadioTranscriber.Core.Tests;

public class CsvFileTests
{
    [Fact]
    public void Plain_rows_split_on_commas()
    {
        var rows = CsvFile.Parse("a,b,c\n1,2,3");

        Assert.Equal(2, rows.Count);
        Assert.Equal(["a", "b", "c"], rows[0]);
        Assert.Equal(["1", "2", "3"], rows[1]);
    }

    [Fact]
    public void Quoted_field_may_contain_the_delimiter()
    {
        var rows = CsvFile.Parse("id,name\n7,\"Smith, John\"");

        Assert.Equal(["7", "Smith, John"], rows[1]);
    }

    [Fact]
    public void Doubled_quotes_become_one_quote()
    {
        var rows = CsvFile.Parse("id,note\n7,\"he said \"\"stop\"\"\"");

        Assert.Equal("he said \"stop\"", rows[1][1]);
    }

    [Fact]
    public void Quoted_field_may_contain_a_newline()
    {
        var rows = CsvFile.Parse("id,note\n7,\"first line\nsecond line\"");

        Assert.Equal(2, rows.Count);
        Assert.Equal("first line\nsecond line", rows[1][1]);
    }

    [Theory]
    [InlineData("a,b\n1,2")]
    [InlineData("a,b\r\n1,2")]
    [InlineData("a,b\r1,2")]
    public void Either_line_ending_works(string text)
    {
        var rows = CsvFile.Parse(text);

        Assert.Equal(2, rows.Count);
        Assert.Equal(["1", "2"], rows[1]);
    }

    /// <summary>
    /// Excel writes one of these. Left in place it becomes part of the first
    /// header name, so "radio_id" stops matching and the import quietly finds
    /// no ID column at all.
    /// </summary>
    [Fact]
    public void A_byte_order_mark_does_not_corrupt_the_first_column()
    {
        var rows = CsvFile.Parse("﻿radio_id,name\n7,Engine 1");

        Assert.Equal("radio_id", rows[0][0]);

        var header = CsvFile.HeaderMap(rows[0]);
        Assert.NotEqual(-1, CsvFile.Column(header, "radio_id"));
    }

    /// <summary>
    /// Excel uses the list separator from the user's locale, so across much of
    /// Europe a file saved from Excel is semicolon separated. Parsed as commas
    /// it becomes one enormous column and the import silently does nothing.
    /// </summary>
    [Fact]
    public void A_semicolon_separated_file_is_understood()
    {
        var rows = CsvFile.Parse("radio_id;name;notes\n7;Engine 1;spare");

        Assert.Equal(["radio_id", "name", "notes"], rows[0]);
        Assert.Equal(["7", "Engine 1", "spare"], rows[1]);
    }

    [Fact]
    public void A_tab_separated_file_is_understood()
    {
        var rows = CsvFile.Parse("radio_id\tname\n7\tEngine 1");

        Assert.Equal(["7", "Engine 1"], rows[1]);
    }

    /// <summary>
    /// A comma inside a quoted name must not make the file look
    /// comma-delimited when it is actually semicolons.
    /// </summary>
    [Fact]
    public void Delimiter_detection_ignores_quoted_commas()
    {
        var rows = CsvFile.Parse("id;\"name, full\";notes\n7;Engine 1;spare");

        Assert.Equal(3, rows[0].Length);
        Assert.Equal("name, full", rows[0][1]);
    }

    [Fact]
    public void Trailing_blank_lines_are_not_rows()
    {
        var rows = CsvFile.Parse("a,b\n1,2\n\n\n");

        Assert.Equal(2, rows.Count);
    }

    [Fact]
    public void An_empty_file_yields_no_rows()
    {
        Assert.Empty(CsvFile.Parse(""));
        Assert.Empty(CsvFile.Parse("\n"));
    }

    [Fact]
    public void A_row_ending_without_a_newline_is_still_read()
    {
        var rows = CsvFile.Parse("a,b\n1,2");

        Assert.Equal(2, rows.Count);
    }

    [Fact]
    public void Empty_fields_are_preserved()
    {
        var rows = CsvFile.Parse("a,b,c\n1,,3");

        Assert.Equal(["1", "", "3"], rows[1]);
    }

    // -----------------------------------------------------------------------
    // Header matching
    // -----------------------------------------------------------------------

    /// <summary>
    /// Users rename and reorder columns. Matching by name means that keeps
    /// working; matching by position would import the wrong field into the
    /// wrong place without complaint.
    /// </summary>
    [Fact]
    public void Columns_are_found_by_name_whatever_the_order()
    {
        var rows = CsvFile.Parse("name,notes,radio_id\nEngine 1,spare,7");
        var header = CsvFile.HeaderMap(rows[0]);

        Assert.Equal("7", CsvFile.Value(rows[1], CsvFile.Column(header, "radio_id")));
        Assert.Equal("Engine 1", CsvFile.Value(rows[1], CsvFile.Column(header, "name")));
    }

    [Theory]
    [InlineData("radio_id")]
    [InlineData("Radio ID")]
    [InlineData("RADIOID")]
    [InlineData("radio-id")]
    public void Header_matching_ignores_case_spaces_and_punctuation(string written)
    {
        var header = CsvFile.HeaderMap([written]);

        Assert.Equal(0, CsvFile.Column(header, "radio_id"));
    }

    [Fact]
    public void A_missing_column_reports_minus_one_and_reads_as_empty()
    {
        var header = CsvFile.HeaderMap(["radio_id", "name"]);

        var column = CsvFile.Column(header, "notes");

        Assert.Equal(-1, column);
        Assert.Equal("", CsvFile.Value(["7", "Engine 1"], column));
    }

    /// <summary>
    /// A short row happens when a spreadsheet drops trailing empty cells.
    /// Reading past the end must give empty, not throw.
    /// </summary>
    [Fact]
    public void A_short_row_does_not_throw()
    {
        var header = CsvFile.HeaderMap(["radio_id", "name", "notes"]);

        Assert.Equal("", CsvFile.Value(["7"], CsvFile.Column(header, "notes")));
    }
}
