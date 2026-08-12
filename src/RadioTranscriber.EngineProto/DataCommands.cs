// ---------------------------------------------------------------------------
// DataCommands.cs
//
// Console front-end for the database: import, stats, search. Presentation only.
// ---------------------------------------------------------------------------

using RadioTranscriber.Core.Alerts;
using RadioTranscriber.Core.Data;

namespace RadioTranscriber.EngineProto;

public static class DataCommands
{
    /// <summary>
    /// Imports talkgroups, radio IDs and legacy transcriptions.
    /// </summary>
    public static int Import(string dbPath, string? talkgroupsPath, string? radiosPath, string? legacyJsonPath)
    {
        using var database = Database.Open(dbPath);
        var repository = new TranscriptionRepository(database);

        Console.WriteLine();
        Console.WriteLine($"Database: {database.Path}");
        Console.WriteLine();

        var didSomething = false;

        if (talkgroupsPath is not null)
        {
            didSomething = true;
            try
            {
                var entries = TalkgroupImporter.ReadTalkgroups(talkgroupsPath);
                var count = repository.UpsertTalkgroups(entries);
                Console.WriteLine($"  Talkgroups : {count:N0} imported from {Path.GetFileName(talkgroupsPath)}");

                foreach (var group in entries.GroupBy(e => e.Category).OrderByDescending(g => g.Count()))
                {
                    Console.WriteLine($"      {group.Key,-14} {group.Count(),6:N0}");
                }
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"  Talkgroups : FAILED - {ex.Message}");
                return 1;
            }
        }

        if (radiosPath is not null)
        {
            didSomething = true;
            try
            {
                var entries = TalkgroupImporter.ReadRadios(radiosPath);
                var count = repository.UpsertRadios(entries);
                var named = entries.Count(e => !string.IsNullOrWhiteSpace(e.Name));
                Console.WriteLine($"  Radio IDs  : {count:N0} imported ({named:N0} with names)");
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"  Radio IDs  : FAILED - {ex.Message}");
                return 1;
            }
        }

        if (legacyJsonPath is not null)
        {
            didSomething = true;
            try
            {
                var result = new LegacyImporter(database).ImportTranscriptions(legacyJsonPath);
                Console.WriteLine($"  History    : {result.Imported:N0} transcriptions imported, " +
                                  $"{result.Skipped:N0} already present");
                Console.WriteLine($"               {result.Alerts:N0} alerts, " +
                                  $"{result.Talkgroups:N0} talkgroup names recovered from records");
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"  History    : FAILED - {ex.Message}");
                return 1;
            }
        }

        if (!didSomething)
        {
            Console.Error.WriteLine("Nothing to import. Pass --talkgroups, --radios or --import-history.");
            return 1;
        }

        Console.WriteLine();
        PrintTotals(repository);
        return 0;
    }

    /// <summary>
    /// Prints database contents: totals, busiest talkgroups, recent calls.
    /// </summary>
    public static int Stats(string dbPath, int recent)
    {
        using var database = Database.Open(dbPath);
        var repository = new TranscriptionRepository(database);

        Console.WriteLine();
        Console.WriteLine($"Database: {database.Path}");
        Console.WriteLine();
        PrintTotals(repository);

        var busiest = repository.GetBusiestTalkgroups(8);
        if (busiest.Count > 0)
        {
            Console.WriteLine();
            Console.WriteLine("  BUSIEST TALKGROUPS");
            foreach (var (id, name, calls, seconds) in busiest)
            {
                // An unmapped talkgroup shows its number, so it is obvious
                // which ones a talkgroup import would still improve.
                var label = name ?? $"TG {id} (unmapped)";
                Console.WriteLine($"    {label,-32} {calls,6:N0} calls  {seconds / 60,7:N1} min");
            }
        }

        if (recent > 0)
        {
            var rows = repository.GetRecent(recent);
            if (rows.Count > 0)
            {
                Console.WriteLine();
                Console.WriteLine($"  MOST RECENT {rows.Count}");
                foreach (var row in rows)
                {
                    var who = row.TalkgroupName ?? (row.TalkgroupId is null ? row.SystemName : $"TG {row.TalkgroupId}");
                    var alert = row.HighestPriority != AlertPriority.None ? $" [{row.HighestPriority}]" : "";
                    Console.WriteLine($"    {row.RecordedAt:MM-dd HH:mm:ss}  {who,-24}{alert}");
                    Console.WriteLine($"      {Truncate(row.Text, 100)}");
                }
            }
        }

        Console.WriteLine();
        return 0;
    }

    /// <summary>
    /// Full-text search across stored transcripts.
    /// </summary>
    public static int Search(string dbPath, string query, int limit)
    {
        using var database = Database.Open(dbPath);
        var repository = new TranscriptionRepository(database);

        var results = repository.Search(query, limit);

        Console.WriteLine();
        Console.WriteLine($"  \"{query}\" - {results.Count} result(s)");
        Console.WriteLine();

        foreach (var row in results)
        {
            var who = row.TalkgroupName ?? (row.TalkgroupId is null ? row.SystemName : $"TG {row.TalkgroupId}");
            var alert = row.HighestPriority != AlertPriority.None ? $" [{row.HighestPriority}]" : "";
            var radio = row.RadioName ?? row.RadioId?.ToString();

            Console.WriteLine($"  {row.RecordedAt:yyyy-MM-dd HH:mm:ss}  {who}{alert}" +
                              (radio is null ? "" : $"  (from {radio})"));
            Console.WriteLine($"    {row.Text}");
            Console.WriteLine();
        }

        return 0;
    }

    private static void PrintTotals(TranscriptionRepository repository)
    {
        var totals = repository.GetTotals();

        Console.WriteLine("  TOTALS");
        Console.WriteLine($"    Transcriptions : {totals.Transcriptions:N0}");
        Console.WriteLine($"    Audio          : {totals.AudioSeconds / 3600:N1} hours");
        Console.WriteLine($"    Alerts         : {totals.Alerts:N0}");
        Console.WriteLine($"    Talkgroups     : {totals.Talkgroups:N0}");
        Console.WriteLine($"    Radios heard   : {totals.Radios:N0}");

        if (totals.Earliest is not null && totals.Latest is not null)
        {
            Console.WriteLine($"    Covering       : {totals.Earliest:yyyy-MM-dd HH:mm} to {totals.Latest:yyyy-MM-dd HH:mm}");
        }
    }

    private static string Truncate(string value, int max) =>
        value.Length <= max ? value : value[..max] + "...";
}
