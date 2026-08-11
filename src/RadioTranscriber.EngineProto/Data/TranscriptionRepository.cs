// ---------------------------------------------------------------------------
// TranscriptionRepository.cs
//
// All SQL for transcriptions, talkgroups, radios and alerts lives here. The
// rest of the app calls methods and never sees a query, which keeps the schema
// changeable without hunting for SQL scattered through the codebase.
// ---------------------------------------------------------------------------

using System.Globalization;
using Microsoft.Data.Sqlite;
using RadioTranscriber.EngineProto.Alerts;
using RadioTranscriber.EngineProto.Recordings;

namespace RadioTranscriber.EngineProto.Data;

/// <param name="TalkgroupName">Resolved name, or null if the talkgroup is unmapped.</param>
public sealed record StoredTranscription(
    long Id,
    string FileName,
    DateTime RecordedAt,
    string? SystemName,
    int? TalkgroupId,
    string? TalkgroupName,
    string? Category,
    int? RadioId,
    string? RadioName,
    double AudioSeconds,
    string Text,
    bool Rough,
    AlertPriority HighestPriority);

public sealed record TalkgroupEntry(int TalkgroupId, string Name, string? Description, string? Category);

public sealed record RadioEntry(int RadioId, string? Name, string? Notes);

public sealed class TranscriptionRepository(Database database)
{
    /// <summary>
    /// SQLite stores no date type. ISO-8601 with a fixed format is used
    /// throughout so values sort chronologically as plain strings, which is
    /// what the indexes rely on.
    /// </summary>
    private const string TimeFormat = "yyyy-MM-ddTHH:mm:ss";

    private static string ToDb(DateTime value) => value.ToString(TimeFormat, CultureInfo.InvariantCulture);

    private static DateTime FromDb(string value) =>
        DateTime.TryParseExact(value, TimeFormat, CultureInfo.InvariantCulture,
            DateTimeStyles.None, out var parsed)
            ? DateTime.SpecifyKind(parsed, DateTimeKind.Local)
            // Older rows, or data imported from the Python app, may carry
            // fractional seconds. Fall back to a lenient parse rather than
            // losing the record.
            : DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out var loose)
                ? DateTime.SpecifyKind(loose, DateTimeKind.Local)
                : default;

    /// <summary>
    /// Stores a processed recording and its alerts. Returns the row id.
    /// </summary>
    /// <remarks>
    /// Both writes happen in one transaction: a transcription with its alerts
    /// missing would show up in the UI as a call that never triggered anything,
    /// which is worse than not storing it at all.
    ///
    /// ON CONFLICT updates rather than failing, because the watcher can
    /// legitimately see the same file twice -- after a restart, or when the
    /// periodic sweep races the file-system event.
    /// </remarks>
    public long Save(ProcessedRecording processed)
    {
        var meta = processed.Recording.Metadata;

        using var transaction = database.BeginTransaction();

        long id;
        using (var command = database.CreateCommand("""
            INSERT INTO transcriptions
                (filename, recorded_at, system_name, talkgroup_id, is_patch, radio_id, mode,
                 audio_seconds, transcribe_seconds, text, rough, audio_path, processed_at)
            VALUES
                ($filename, $recordedAt, $system, $talkgroup, $isPatch, $radio, $mode,
                 $audioSeconds, $transcribeSeconds, $text, $rough, $audioPath, $processedAt)
            ON CONFLICT (filename) DO UPDATE SET
                text               = excluded.text,
                rough              = excluded.rough,
                transcribe_seconds = excluded.transcribe_seconds,
                processed_at       = excluded.processed_at
            RETURNING id;
            """))
        {
            command.Transaction = transaction;

            // Falling back to file write time keeps a recording whose name we
            // could not parse, rather than discarding it for lack of a stamp.
            var recordedAt = meta.Timestamp ?? File.GetLastWriteTime(processed.Recording.Path);

            command.Parameters.AddWithValue("$filename", meta.FileName);
            command.Parameters.AddWithValue("$recordedAt", ToDb(recordedAt));
            command.Parameters.AddWithValue("$system", (object?)meta.SystemName ?? DBNull.Value);
            command.Parameters.AddWithValue("$talkgroup", (object?)meta.TalkgroupId ?? DBNull.Value);
            command.Parameters.AddWithValue("$isPatch", meta.IsPatch ? 1 : 0);
            command.Parameters.AddWithValue("$radio", (object?)meta.RadioId ?? DBNull.Value);
            command.Parameters.AddWithValue("$mode", meta.Mode.ToString());
            command.Parameters.AddWithValue("$audioSeconds", processed.AudioDuration.TotalSeconds);
            command.Parameters.AddWithValue("$transcribeSeconds", processed.ProcessingTime.TotalSeconds);
            command.Parameters.AddWithValue("$text", processed.Text);
            command.Parameters.AddWithValue("$rough", processed.Rough ? 1 : 0);
            command.Parameters.AddWithValue("$audioPath", processed.Recording.Path);
            command.Parameters.AddWithValue("$processedAt", ToDb(DateTime.Now));

            id = Convert.ToInt64(command.ExecuteScalar());
        }

        // Replace rather than append, so re-processing a file does not
        // accumulate duplicate alerts for the same call.
        using (var clear = database.CreateCommand("DELETE FROM alerts WHERE transcription_id = $id;"))
        {
            clear.Transaction = transaction;
            clear.Parameters.AddWithValue("$id", id);
            clear.ExecuteNonQuery();
        }

        foreach (var alert in processed.Alerts)
        {
            using var command = database.CreateCommand("""
                INSERT INTO alerts (transcription_id, keyword, priority, matched_text)
                VALUES ($id, $keyword, $priority, $matched);
                """);
            command.Transaction = transaction;
            command.Parameters.AddWithValue("$id", id);
            command.Parameters.AddWithValue("$keyword", alert.Keyword);
            command.Parameters.AddWithValue("$priority", alert.Priority.ToString());
            command.Parameters.AddWithValue("$matched", alert.MatchedText);
            command.ExecuteNonQuery();
        }

        transaction.Commit();
        return id;
    }

    /// <summary>
    /// Most recent transcriptions, with talkgroup and radio names resolved.
    /// </summary>
    public List<StoredTranscription> GetRecent(int limit = 50, int? talkgroupId = null)
    {
        var sql = """
            SELECT t.id, t.filename, t.recorded_at, t.system_name, t.talkgroup_id,
                   g.name, g.category, t.radio_id, r.name, t.audio_seconds, t.text, t.rough,
                   (SELECT priority FROM alerts a WHERE a.transcription_id = t.id
                    ORDER BY CASE a.priority
                        WHEN 'High' THEN 3 WHEN 'Medium' THEN 2 WHEN 'Low' THEN 1 ELSE 0 END DESC
                    LIMIT 1)
            FROM transcriptions t
            LEFT JOIN talkgroups g ON g.talkgroup_id = t.talkgroup_id
            LEFT JOIN radios r     ON r.radio_id     = t.radio_id
            """
            + (talkgroupId is not null ? " WHERE t.talkgroup_id = $talkgroup" : "")
            + " ORDER BY t.recorded_at DESC LIMIT $limit;";

        using var command = database.CreateCommand(sql);
        command.Parameters.AddWithValue("$limit", limit);
        if (talkgroupId is not null) command.Parameters.AddWithValue("$talkgroup", talkgroupId.Value);

        return ReadTranscriptions(command);
    }

    /// <summary>
    /// Full-text search across transcripts.
    /// </summary>
    /// <remarks>
    /// FTS5 has its own query syntax where characters like " and * are
    /// operators, so a user typing an apostrophe or a stray quote would
    /// otherwise get a syntax error instead of results. Wrapping each term in
    /// double quotes turns the whole thing into a literal phrase search, which
    /// is what someone typing into a search box expects.
    /// </remarks>
    public List<StoredTranscription> Search(string query, int limit = 100)
    {
        if (string.IsNullOrWhiteSpace(query)) return [];

        var terms = query
            .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(term => '"' + term.Replace("\"", "") + '"')
            .Where(term => term.Length > 2);

        var ftsQuery = string.Join(" ", terms);
        if (string.IsNullOrWhiteSpace(ftsQuery)) return [];

        using var command = database.CreateCommand("""
            SELECT t.id, t.filename, t.recorded_at, t.system_name, t.talkgroup_id,
                   g.name, g.category, t.radio_id, r.name, t.audio_seconds, t.text, t.rough,
                   (SELECT priority FROM alerts a WHERE a.transcription_id = t.id
                    ORDER BY CASE a.priority
                        WHEN 'High' THEN 3 WHEN 'Medium' THEN 2 WHEN 'Low' THEN 1 ELSE 0 END DESC
                    LIMIT 1)
            FROM transcription_search s
            JOIN transcriptions t ON t.id = s.rowid
            LEFT JOIN talkgroups g ON g.talkgroup_id = t.talkgroup_id
            LEFT JOIN radios r     ON r.radio_id     = t.radio_id
            WHERE transcription_search MATCH $query
            ORDER BY t.recorded_at DESC
            LIMIT $limit;
            """);

        command.Parameters.AddWithValue("$query", ftsQuery);
        command.Parameters.AddWithValue("$limit", limit);

        return ReadTranscriptions(command);
    }

    private static List<StoredTranscription> ReadTranscriptions(SqliteCommand command)
    {
        var results = new List<StoredTranscription>();
        using var reader = command.ExecuteReader();

        while (reader.Read())
        {
            var priority = reader.IsDBNull(12)
                ? AlertPriority.None
                : Enum.TryParse<AlertPriority>(reader.GetString(12), out var parsed) ? parsed : AlertPriority.None;

            results.Add(new StoredTranscription(
                Id: reader.GetInt64(0),
                FileName: reader.GetString(1),
                RecordedAt: FromDb(reader.GetString(2)),
                SystemName: reader.IsDBNull(3) ? null : reader.GetString(3),
                TalkgroupId: reader.IsDBNull(4) ? null : reader.GetInt32(4),
                TalkgroupName: reader.IsDBNull(5) ? null : reader.GetString(5),
                Category: reader.IsDBNull(6) ? null : reader.GetString(6),
                RadioId: reader.IsDBNull(7) ? null : reader.GetInt32(7),
                RadioName: reader.IsDBNull(8) ? null : reader.GetString(8),
                AudioSeconds: reader.GetDouble(9),
                Text: reader.GetString(10),
                Rough: reader.GetInt32(11) != 0,
                HighestPriority: priority));
        }

        return results;
    }

    // -----------------------------------------------------------------------
    // Talkgroups and radios
    // -----------------------------------------------------------------------

    /// <summary>
    /// Inserts or updates talkgroups in bulk.
    /// </summary>
    /// <remarks>
    /// One transaction for the whole batch. SQLite commits each statement
    /// separately otherwise, which turns importing a few thousand talkgroups
    /// from seconds into minutes.
    /// </remarks>
    public int UpsertTalkgroups(IEnumerable<TalkgroupEntry> entries)
    {
        using var transaction = database.BeginTransaction();
        var count = 0;

        foreach (var entry in entries)
        {
            using var command = database.CreateCommand("""
                INSERT INTO talkgroups (talkgroup_id, name, description, category, updated_at)
                VALUES ($id, $name, $description, $category, $updated)
                ON CONFLICT (talkgroup_id) DO UPDATE SET
                    name        = excluded.name,
                    description = excluded.description,
                    category    = excluded.category,
                    updated_at  = excluded.updated_at;
                """);

            command.Transaction = transaction;
            command.Parameters.AddWithValue("$id", entry.TalkgroupId);
            command.Parameters.AddWithValue("$name", entry.Name);
            command.Parameters.AddWithValue("$description", (object?)entry.Description ?? DBNull.Value);
            command.Parameters.AddWithValue("$category", (object?)entry.Category ?? DBNull.Value);
            command.Parameters.AddWithValue("$updated", ToDb(DateTime.Now));
            command.ExecuteNonQuery();
            count++;
        }

        transaction.Commit();
        return count;
    }

    public int UpsertRadios(IEnumerable<RadioEntry> entries)
    {
        using var transaction = database.BeginTransaction();
        var count = 0;

        foreach (var entry in entries)
        {
            using var command = database.CreateCommand("""
                INSERT INTO radios (radio_id, name, notes, updated_at)
                VALUES ($id, $name, $notes, $updated)
                ON CONFLICT (radio_id) DO UPDATE SET
                    name       = excluded.name,
                    notes      = excluded.notes,
                    updated_at = excluded.updated_at;
                """);

            command.Transaction = transaction;
            command.Parameters.AddWithValue("$id", entry.RadioId);
            command.Parameters.AddWithValue("$name", (object?)entry.Name ?? DBNull.Value);
            command.Parameters.AddWithValue("$notes", (object?)entry.Notes ?? DBNull.Value);
            command.Parameters.AddWithValue("$updated", ToDb(DateTime.Now));
            command.ExecuteNonQuery();
            count++;
        }

        transaction.Commit();
        return count;
    }

    // -----------------------------------------------------------------------
    // Statistics
    // -----------------------------------------------------------------------

    /// <param name="Transcriptions">Total rows stored.</param>
    /// <param name="AudioSeconds">Total audio transcribed.</param>
    /// <param name="Alerts">Total alerts raised.</param>
    /// <param name="Talkgroups">Talkgroups seen on air.</param>
    /// <param name="Radios">Distinct radios heard.</param>
    public sealed record Totals(
        long Transcriptions,
        double AudioSeconds,
        long Alerts,
        long Talkgroups,
        long Radios,
        DateTime? Earliest,
        DateTime? Latest);

    /// <summary>
    /// Headline counts.
    /// </summary>
    /// <remarks>
    /// Computed on demand rather than maintained as running totals. The Python
    /// version had to keep aggregate files because recomputing meant re-reading
    /// every JSON record; in SQL these are indexed aggregates over one table,
    /// so there is no separate stats table to drift out of sync.
    /// </remarks>
    public Totals GetTotals()
    {
        using var command = database.CreateCommand("""
            SELECT
                (SELECT COUNT(*) FROM transcriptions),
                (SELECT COALESCE(SUM(audio_seconds), 0) FROM transcriptions),
                (SELECT COUNT(*) FROM alerts),
                (SELECT COUNT(DISTINCT talkgroup_id) FROM transcriptions WHERE talkgroup_id IS NOT NULL),
                (SELECT COUNT(DISTINCT radio_id) FROM transcriptions WHERE radio_id IS NOT NULL),
                (SELECT MIN(recorded_at) FROM transcriptions),
                (SELECT MAX(recorded_at) FROM transcriptions);
            """);

        using var reader = command.ExecuteReader();
        if (!reader.Read()) return new Totals(0, 0, 0, 0, 0, null, null);

        return new Totals(
            reader.GetInt64(0),
            reader.GetDouble(1),
            reader.GetInt64(2),
            reader.GetInt64(3),
            reader.GetInt64(4),
            reader.IsDBNull(5) ? null : FromDb(reader.GetString(5)),
            reader.IsDBNull(6) ? null : FromDb(reader.GetString(6)));
    }

    /// <summary>
    /// Busiest talkgroups, with names where known.
    /// </summary>
    public List<(int TalkgroupId, string? Name, long Calls, double Seconds)> GetBusiestTalkgroups(int limit = 10)
    {
        using var command = database.CreateCommand("""
            SELECT t.talkgroup_id, g.name, COUNT(*), COALESCE(SUM(t.audio_seconds), 0)
            FROM transcriptions t
            LEFT JOIN talkgroups g ON g.talkgroup_id = t.talkgroup_id
            WHERE t.talkgroup_id IS NOT NULL
            GROUP BY t.talkgroup_id
            ORDER BY COUNT(*) DESC
            LIMIT $limit;
            """);

        command.Parameters.AddWithValue("$limit", limit);

        var results = new List<(int, string?, long, double)>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            results.Add((
                reader.GetInt32(0),
                reader.IsDBNull(1) ? null : reader.GetString(1),
                reader.GetInt64(2),
                reader.GetDouble(3)));
        }

        return results;
    }
}
