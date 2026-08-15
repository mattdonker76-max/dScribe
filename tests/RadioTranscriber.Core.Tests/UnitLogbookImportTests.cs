// ---------------------------------------------------------------------------
// UnitLogbookImportTests.cs
//
// This is the code that writes over unit names the user may have built up over
// weeks, from a file they edited in a spreadsheet. The failure mode is not a
// crash: it is a quietly wrong import that clears the wrong thing, or does
// nothing at all while reporting success.
// ---------------------------------------------------------------------------

using RadioTranscriber.Core.Data;
using Xunit;

namespace RadioTranscriber.Core.Tests;

public class UnitLogbookImportTests
{
    private static TranscriptionRepository.UnitLogbookEntry Unit(
        int id, string? name = null, string? notes = null, long calls = 5)
        => new(
            RadioId: id,
            Name: name,
            Notes: notes,
            Transmissions: calls,
            TotalSeconds: calls * 3.0,
            FirstHeard: new DateTime(2026, 8, 14, 9, 0, 0),
            LastHeard: new DateTime(2026, 8, 14, 17, 0, 0),
            UsualTalkgroup: "CS PP 1");

    private const string Header = "radio_id,name,notes,calls,airtime_seconds,first_heard,last_heard,usual_talkgroup";

    // -----------------------------------------------------------------------
    // What the plan reports
    // -----------------------------------------------------------------------

    [Fact]
    public void Naming_an_unnamed_unit_counts_as_an_update()
    {
        var plan = UnitLogbookImport.Plan(
            $"{Header}\n426506,Engine 1,,5,15,,,",
            [Unit(426506)]);

        Assert.Equal(1, plan.Updated);
        Assert.Equal(0, plan.Cleared);
        Assert.Equal(0, plan.New);
        Assert.True(plan.ChangesAnything);
    }

    [Fact]
    public void A_row_matching_what_is_stored_changes_nothing()
    {
        var plan = UnitLogbookImport.Plan(
            $"{Header}\n426506,Engine 1,spare,5,15,,,",
            [Unit(426506, "Engine 1", "spare")]);

        Assert.Equal(1, plan.Unchanged);
        Assert.False(plan.ChangesAnything);
        Assert.Empty(UnitLogbookImport.ToEntries(plan));
    }

    /// <summary>
    /// Emptying a cell means "remove this", which is what the user asked for.
    /// It is counted separately because it is the change most likely to be an
    /// accident and the one most worth seeing before it happens.
    /// </summary>
    [Fact]
    public void Emptying_a_name_is_reported_as_a_clear_not_an_update()
    {
        var plan = UnitLogbookImport.Plan(
            $"{Header}\n426506,,,5,15,,,",
            [Unit(426506, "Engine 1", "spare")]);

        Assert.Equal(1, plan.Cleared);
        Assert.Equal(0, plan.Updated);

        var entry = Assert.Single(UnitLogbookImport.ToEntries(plan));
        Assert.Null(entry.Name);
        Assert.Null(entry.Notes);
    }

    [Fact]
    public void A_unit_not_in_the_database_is_reported_as_new()
    {
        var plan = UnitLogbookImport.Plan(
            $"{Header}\n999999,Spare Unit,,0,0,,,",
            [Unit(426506, "Engine 1")]);

        Assert.Equal(1, plan.New);
        Assert.Single(UnitLogbookImport.ToEntries(plan));
    }

    /// <summary>
    /// The whole point of planning before applying: nothing is written until
    /// the caller acts on the plan.
    /// </summary>
    [Fact]
    public void A_plan_that_changes_nothing_produces_no_entries_to_write()
    {
        var plan = UnitLogbookImport.Plan(
            $"{Header}\n1,A,,0,0,,,\n2,B,,0,0,,,",
            [Unit(1, "A"), Unit(2, "B")]);

        Assert.Equal(2, plan.Unchanged);
        Assert.Empty(UnitLogbookImport.ToEntries(plan));
    }

    // -----------------------------------------------------------------------
    // Derived columns must never be read back
    // -----------------------------------------------------------------------

    /// <summary>
    /// Call counts and airtime are computed from the traffic. A file claiming
    /// otherwise is either stale or edited, and either way accepting it would
    /// be inventing history.
    /// </summary>
    [Fact]
    public void Edited_call_counts_and_times_are_ignored()
    {
        var plan = UnitLogbookImport.Plan(
            $"{Header}\n426506,Engine 1,spare,99999,88888,2001-01-01 00:00:00,2001-01-01 00:00:00,Nonsense",
            [Unit(426506, "Engine 1", "spare")]);

        // Only name and notes are compared, and both match, so there is
        // nothing to do despite every other column being wrong.
        Assert.Equal(1, plan.Unchanged);
        Assert.False(plan.ChangesAnything);
    }

    // -----------------------------------------------------------------------
    // Files as they really arrive
    // -----------------------------------------------------------------------

    [Fact]
    public void Columns_may_be_reordered_or_renamed()
    {
        var plan = UnitLogbookImport.Plan(
            "Name,Notes,Radio ID\nEngine 1,spare,426506",
            [Unit(426506)]);

        Assert.Equal(1, plan.Updated);
        var entry = Assert.Single(UnitLogbookImport.ToEntries(plan));
        Assert.Equal("Engine 1", entry.Name);
        Assert.Equal("spare", entry.Notes);
    }

    /// <summary>
    /// The spellings the existing xlsx radio importer accepts, so a file from
    /// either route works.
    /// </summary>
    [Theory]
    [InlineData("decimal")]
    [InlineData("unit")]
    [InlineData("radioid")]
    public void The_spreadsheet_importers_id_column_names_are_accepted(string idHeader)
    {
        var plan = UnitLogbookImport.Plan(
            $"{idHeader},alphatag\n426506,Engine 1",
            [Unit(426506)]);

        Assert.Equal(1, plan.Updated);
    }

    /// <summary>
    /// Excel turns an ID column into a number and writes it back with a
    /// decimal part, or with thousands separators. Both are the same unit.
    /// </summary>
    [Theory]
    [InlineData("426506.00")]
    [InlineData("426,506")]
    [InlineData(" 426506 ")]
    public void Ids_mangled_by_a_spreadsheet_are_still_understood(string written)
    {
        var plan = UnitLogbookImport.Plan(
            $"radio_id,name\n\"{written}\",Engine 1",
            [Unit(426506)]);

        Assert.Equal(1, plan.Updated);
        Assert.Equal(426506, UnitLogbookImport.ToEntries(plan).Single().RadioId);
    }

    [Fact]
    public void A_semicolon_file_from_a_european_excel_still_imports()
    {
        var plan = UnitLogbookImport.Plan(
            "radio_id;name;notes\n426506;Engine 1;spare",
            [Unit(426506)]);

        Assert.Equal(1, plan.Updated);
    }

    [Fact]
    public void A_name_containing_a_comma_survives_the_round_trip()
    {
        var plan = UnitLogbookImport.Plan(
            "radio_id,name\n426506,\"Engine 1, Station 3\"",
            [Unit(426506)]);

        Assert.Equal("Engine 1, Station 3", UnitLogbookImport.ToEntries(plan).Single().Name);
    }

    // -----------------------------------------------------------------------
    // Files that are wrong
    // -----------------------------------------------------------------------

    /// <summary>
    /// A row whose ID cannot be read is counted, not guessed at. There is no
    /// safe way to decide which unit a name belongs to.
    /// </summary>
    [Fact]
    public void Rows_without_a_usable_id_are_skipped_and_counted()
    {
        var plan = UnitLogbookImport.Plan(
            "radio_id,name\n426506,Engine 1\n,Orphan\nnot-a-number,Also orphan",
            [Unit(426506)]);

        Assert.Equal(2, plan.Skipped);
        Assert.Equal(1, plan.Updated);
    }

    /// <summary>
    /// Without an ID column nothing can be matched. Reporting every row as
    /// skipped tells the user why; silently importing nothing would look like
    /// success.
    /// </summary>
    [Fact]
    public void A_file_with_no_id_column_reports_every_row_skipped()
    {
        var plan = UnitLogbookImport.Plan(
            "name,notes\nEngine 1,spare\nEngine 2,spare",
            [Unit(426506)]);

        Assert.Equal(2, plan.Skipped);
        Assert.False(plan.ChangesAnything);
    }

    [Fact]
    public void An_empty_file_does_nothing()
    {
        var plan = UnitLogbookImport.Plan("", [Unit(1, "A")]);

        Assert.False(plan.ChangesAnything);
        Assert.Equal(0, plan.Skipped);
    }

    /// <summary>
    /// A header with no data rows is a file someone emptied. It must not be
    /// read as "clear everything", because it says nothing about any unit.
    /// </summary>
    [Fact]
    public void A_header_with_no_rows_leaves_everything_alone()
    {
        var plan = UnitLogbookImport.Plan(Header, [Unit(1, "A"), Unit(2, "B")]);

        Assert.False(plan.ChangesAnything);
        Assert.Empty(UnitLogbookImport.ToEntries(plan));
    }

    /// <summary>
    /// Units absent from the file are simply not mentioned, so they keep what
    /// they had. Anything else would make a partial export destructive.
    /// </summary>
    [Fact]
    public void Units_missing_from_the_file_are_untouched()
    {
        var plan = UnitLogbookImport.Plan(
            "radio_id,name\n1,Renamed",
            [Unit(1, "A"), Unit(2, "B"), Unit(3, "C")]);

        var entries = UnitLogbookImport.ToEntries(plan);

        Assert.Single(entries);
        Assert.Equal(1, entries[0].RadioId);
    }

    [Fact]
    public void A_unit_listed_twice_is_applied_once()
    {
        var plan = UnitLogbookImport.Plan(
            "radio_id,name\n426506,First\n426506,Second",
            [Unit(426506)]);

        var entry = Assert.Single(UnitLogbookImport.ToEntries(plan));
        Assert.Equal("First", entry.Name);
    }
}
