// ---------------------------------------------------------------------------
// TranscriptionRepository.cs
//
// All SQL for transcriptions, talkgroups, radios and alerts lives here. The
// rest of the app calls methods and never sees a query, which keeps the schema
// changeable without hunting for SQL scattered through the codebase.
// ---------------------------------------------------------------------------

using System.Globalization;
using Microsoft.Data.Sqlite;
using RadioTranscriber.Core.Alerts;
using RadioTranscriber.Core.Recordings;

namespace RadioTranscriber.Core.Data;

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
    AlertPriority HighestPriority,
    string? AudioPath = null,
    bool AudioExpired = false)
{
    /// <summary>True when the audio file is still on disk and playable.</summary>
    public bool CanPlayAudio => !AudioExpired
                                && !string.IsNullOrEmpty(AudioPath)
                                && File.Exists(AudioPath);
}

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
            // The path after any move out of Live, not where it was found.
            command.Parameters.AddWithValue("$audioPath", processed.AudioPath);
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
        // Interpolated rather than concatenated -- see the note in GetAlerts
        // about raw string literals dropping their trailing newline.
        var where = talkgroupId is not null ? "WHERE t.talkgroup_id = $talkgroup" : "";

        var sql = $"""
            SELECT t.id, t.filename, t.recorded_at, t.system_name, t.talkgroup_id,
                   g.name, g.category, t.radio_id, r.name, t.audio_seconds, t.text, t.rough,
                   t.audio_path, t.audio_expired,
                   (SELECT priority FROM alerts a WHERE a.transcription_id = t.id
                    ORDER BY CASE a.priority
                        WHEN 'High' THEN 3 WHEN 'Medium' THEN 2 WHEN 'Low' THEN 1 ELSE 0 END DESC
                    LIMIT 1)
            FROM transcriptions t
            LEFT JOIN talkgroups g ON g.talkgroup_id = t.talkgroup_id
            LEFT JOIN radios r     ON r.radio_id     = t.radio_id
            {where}
            ORDER BY t.recorded_at DESC
            LIMIT $limit;
            """;

        using var command = database.CreateCommand(sql);
        command.Parameters.AddWithValue("$limit", limit);
        if (talkgroupId is not null) command.Parameters.AddWithValue("$talkgroup", talkgroupId.Value);

        return ReadTranscriptions(command);
    }

    // -----------------------------------------------------------------------
    // The quarantine's memory
    //
    // Failures used to raise a transient status message and persist nothing,
    // which had two costs. The next silent loss was as invisible as the last
    // one - three quarantined recordings were only noticed when they broke an
    // unrelated test. And once the recovery sweep existed, a permanently
    // corrupt file would be re-attempted at every monitoring start forever,
    // writing an identical failure each time, which is how a log stops being
    // read.
    // -----------------------------------------------------------------------

    /// <summary>
    /// Records a processing failure, one row per filename.
    /// </summary>
    /// <param name="permanent">True when the bytes themselves are bad and no
    /// retry can change the outcome. The recovery sweep skips these; only the
    /// user's deliberate retry clears the flag.</param>
    public void RecordFailure(string fileName, Exception error, bool permanent)
    {
        using var command = database.CreateCommand("""
            INSERT INTO failures (filename, error_type, error, permanent, attempts, first_failed_at, last_failed_at)
            VALUES ($file, $type, $error, $permanent, 1, $now, $now)
            ON CONFLICT (filename) DO UPDATE SET
                error_type     = excluded.error_type,
                error          = excluded.error,
                permanent      = excluded.permanent,
                attempts       = attempts + 1,
                last_failed_at = excluded.last_failed_at;
            """);

        command.Parameters.AddWithValue("$file", fileName);
        command.Parameters.AddWithValue("$type", error.GetType().Name);
        command.Parameters.AddWithValue("$error", error.Message);
        command.Parameters.AddWithValue("$permanent", permanent ? 1 : 0);
        command.Parameters.AddWithValue("$now", ToDb(DateTime.Now));
        command.ExecuteNonQuery();
    }

    /// <summary>
    /// Forgets a failure: the file finally processed, or the user chose to
    /// retry it anyway.
    /// </summary>
    public void ClearFailure(string fileName)
    {
        using var command = database.CreateCommand("DELETE FROM failures WHERE filename = $file;");
        command.Parameters.AddWithValue("$file", fileName);
        command.ExecuteNonQuery();
    }

    /// <summary>
    /// Forgets every failure, for the manual retry-everything action. Each
    /// file gets judged fresh; anything that fails again is re-recorded.
    /// </summary>
    public void ClearAllFailures() => database.Execute("DELETE FROM failures;");

    /// <summary>
    /// Filenames whose bytes are known to be bad, for the sweep to skip.
    /// </summary>
    public IReadOnlySet<string> GetPermanentlyQuarantined()
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        using var command = database.CreateCommand("SELECT filename FROM failures WHERE permanent = 1;");
        using var reader = command.ExecuteReader();

        while (reader.Read()) names.Add(reader.GetString(0));

        return names;
    }

    /// <param name="Permanent">The bytes are bad; retrying cannot help.</param>
    public sealed record StoredFailure(
        string FileName,
        string ErrorType,
        string Error,
        bool Permanent,
        int Attempts,
        DateTime FirstFailedAt,
        DateTime LastFailedAt);

    /// <summary>Every recorded failure, most recent first.</summary>
    public List<StoredFailure> GetFailures()
    {
        using var command = database.CreateCommand("""
            SELECT filename, error_type, error, permanent, attempts, first_failed_at, last_failed_at
            FROM failures
            ORDER BY last_failed_at DESC;
            """);

        var results = new List<StoredFailure>();
        using var reader = command.ExecuteReader();

        while (reader.Read())
        {
            results.Add(new StoredFailure(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetInt64(3) != 0,
                (int)reader.GetInt64(4),
                FromDb(reader.GetString(5)),
                FromDb(reader.GetString(6))));
        }

        return results;
    }

    /// <summary>
    /// Every recording filename the database has a row for.
    /// </summary>
    /// <remarks>
    /// For the recovery sweep, which has to tell "processed and moved" apart
    /// from "moved and then the row was never written" - the crash window
    /// between the file move and the database save. Case-insensitive, because
    /// NTFS is.
    /// </remarks>
    public IReadOnlySet<string> GetFilenames()
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        using var command = database.CreateCommand("SELECT filename FROM transcriptions;");
        using var reader = command.ExecuteReader();

        while (reader.Read()) names.Add(reader.GetString(0));

        return names;
    }

    /// <summary>
    /// One stored transcription by its recording's filename, or null.
    /// </summary>
    /// <remarks>
    /// Exists so a caller that has just processed a recording can fetch back
    /// exactly that row. The Dashboard used to approximate this with
    /// GetRecent(1) -- "the newest row" -- which is only the same thing when
    /// recordings are saved in the order they were recorded. They frequently
    /// are not: recorded_at comes from the filename, while rows are saved in
    /// the order transcription finishes, and several recordings settle in the
    /// watched folder at once. Measured on real data, 46 of 60 consecutive
    /// saves were out of chronological order, and each one made the feed
    /// re-insert whatever was already at the top.
    ///
    /// Filenames are unique: the recorder appends a version counter when two
    /// calls land in the same second, which is why RecordingFilename parses one.
    /// </remarks>
    public StoredTranscription? GetByFileName(string fileName)
    {
        const string sql = """
            SELECT t.id, t.filename, t.recorded_at, t.system_name, t.talkgroup_id,
                   g.name, g.category, t.radio_id, r.name, t.audio_seconds, t.text, t.rough,
                   t.audio_path, t.audio_expired,
                   (SELECT priority FROM alerts a WHERE a.transcription_id = t.id
                    ORDER BY CASE a.priority
                        WHEN 'High' THEN 3 WHEN 'Medium' THEN 2 WHEN 'Low' THEN 1 ELSE 0 END DESC
                    LIMIT 1)
            FROM transcriptions t
            LEFT JOIN talkgroups g ON g.talkgroup_id = t.talkgroup_id
            LEFT JOIN radios r     ON r.radio_id     = t.radio_id
            WHERE t.filename = $filename
            LIMIT 1;
            """;

        using var command = database.CreateCommand(sql);
        command.Parameters.AddWithValue("$filename", fileName);

        return ReadTranscriptions(command).FirstOrDefault();
    }

    /// <summary>
    /// Everything the Transcripts page can filter by.
    /// </summary>
    /// <param name="To">Inclusive: the whole of that day is included.</param>
    /// <param name="AlertsOnly">Only calls that raised at least one alert.</param>
    public sealed record TranscriptionFilter(
        DateTime? From = null,
        DateTime? To = null,
        int? TalkgroupId = null,
        string? Category = null,
        int? RadioId = null,
        bool AlertsOnly = false,
        string? SearchText = null);

    /// <summary>
    /// The Transcripts page query: every filter, composed.
    /// </summary>
    /// <remarks>
    /// One method rather than a combinatorial pile of GetByX helpers. The
    /// clauses are assembled into a list and joined, which keeps the SQL
    /// readable and makes it impossible to reproduce the raw-string
    /// concatenation bug that broke GetAlerts.
    ///
    /// Full-text search joins the FTS table only when there is something to
    /// search for; otherwise the join would needlessly restrict results.
    /// </remarks>
    public List<StoredTranscription> Query(TranscriptionFilter filter, int limit = 200)
    {
        var clauses = new List<string>();
        var ftsJoin = "";

        var ftsQuery = BuildFtsQuery(filter.SearchText);
        if (ftsQuery is not null)
        {
            ftsJoin = "JOIN transcription_search s ON s.rowid = t.id";
            clauses.Add("transcription_search MATCH $query");
        }

        if (filter.From is not null) clauses.Add("t.recorded_at >= $from");
        if (filter.To is not null) clauses.Add("t.recorded_at <= $to");
        if (filter.TalkgroupId is not null) clauses.Add("t.talkgroup_id = $talkgroup");
        if (filter.RadioId is not null) clauses.Add("t.radio_id = $radio");
        if (filter.Category is not null) clauses.Add("g.category = $category");

        // EXISTS rather than a join: a call with three alerts must appear once,
        // not three times.
        if (filter.AlertsOnly) clauses.Add("EXISTS (SELECT 1 FROM alerts a2 WHERE a2.transcription_id = t.id)");

        var where = clauses.Count > 0 ? "WHERE " + string.Join(" AND ", clauses) : "";

        var sql = $"""
            SELECT t.id, t.filename, t.recorded_at, t.system_name, t.talkgroup_id,
                   g.name, g.category, t.radio_id, r.name, t.audio_seconds, t.text, t.rough,
                   t.audio_path, t.audio_expired,
                   (SELECT priority FROM alerts a WHERE a.transcription_id = t.id
                    ORDER BY CASE a.priority
                        WHEN 'High' THEN 3 WHEN 'Medium' THEN 2 WHEN 'Low' THEN 1 ELSE 0 END DESC
                    LIMIT 1)
            FROM transcriptions t
            {ftsJoin}
            LEFT JOIN talkgroups g ON g.talkgroup_id = t.talkgroup_id
            LEFT JOIN radios r     ON r.radio_id     = t.radio_id
            {where}
            ORDER BY t.recorded_at DESC
            LIMIT $limit;
            """;

        using var command = database.CreateCommand(sql);

        if (ftsQuery is not null) command.Parameters.AddWithValue("$query", ftsQuery);
        if (filter.From is not null) command.Parameters.AddWithValue("$from", ToDb(filter.From.Value.Date));

        // The "to" date is inclusive of the whole day. Without this, picking
        // the same day for from and to would return nothing, which reads as a
        // broken filter.
        if (filter.To is not null) command.Parameters.AddWithValue("$to", ToDb(filter.To.Value.Date.AddDays(1).AddSeconds(-1)));

        if (filter.TalkgroupId is not null) command.Parameters.AddWithValue("$talkgroup", filter.TalkgroupId.Value);
        if (filter.RadioId is not null) command.Parameters.AddWithValue("$radio", filter.RadioId.Value);
        if (filter.Category is not null) command.Parameters.AddWithValue("$category", filter.Category);
        command.Parameters.AddWithValue("$limit", limit);

        return ReadTranscriptions(command);
    }

    /// <summary>
    /// Turns user text into an FTS5 phrase query, or null if nothing usable.
    /// </summary>
    private static string? BuildFtsQuery(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;

        var terms = text
            .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(term => '"' + term.Replace("\"", "") + '"')
            .Where(term => term.Length > 2)
            .ToList();

        return terms.Count == 0 ? null : string.Join(" ", terms);
    }

    /// <param name="Calls">How much traffic it has carried, so the user can see
    /// what disabling it would actually save.</param>
    public sealed record TalkgroupSetting(
        int TalkgroupId,
        string Name,
        string? Category,
        bool TranscribeEnabled,
        long Calls);

    /// <summary>
    /// Talkgroups heard on air, with their transcription setting.
    /// </summary>
    /// <remarks>
    /// Only talkgroups that have actually carried traffic. Listing all 2,988
    /// from an imported spreadsheet would be unusable, and the user cannot
    /// sensibly decide about a talkgroup they have never received.
    /// </remarks>
    public List<TalkgroupSetting> GetTalkgroupSettings()
    {
        using var command = database.CreateCommand("""
            SELECT t.talkgroup_id,
                   COALESCE(g.name, 'TG ' || t.talkgroup_id),
                   g.category,
                   COALESCE(g.transcribe_enabled, 1),
                   COUNT(*)
            FROM transcriptions t
            LEFT JOIN talkgroups g ON g.talkgroup_id = t.talkgroup_id
            WHERE t.talkgroup_id IS NOT NULL
            GROUP BY t.talkgroup_id
            ORDER BY COUNT(*) DESC;
            """);

        var results = new List<TalkgroupSetting>();
        using var reader = command.ExecuteReader();

        while (reader.Read())
        {
            results.Add(new TalkgroupSetting(
                TalkgroupId: reader.GetInt32(0),
                Name: reader.GetString(1),
                Category: reader.IsDBNull(2) ? null : reader.GetString(2),
                TranscribeEnabled: reader.GetInt32(3) != 0,
                Calls: reader.GetInt64(4)));
        }

        return results;
    }

    /// <summary>
    /// Turns transcription on or off for talkgroups.
    /// </summary>
    /// <remarks>
    /// Inserts a talkgroups row when none exists. A talkgroup can be heard on
    /// air without appearing in any imported spreadsheet, and the user must
    /// still be able to switch it off.
    /// </remarks>
    public void SetTranscribeEnabled(IEnumerable<int> talkgroupIds, bool enabled)
    {
        using var transaction = database.BeginTransaction();

        foreach (var id in talkgroupIds)
        {
            using var command = database.CreateCommand("""
                INSERT INTO talkgroups (talkgroup_id, name, transcribe_enabled, updated_at)
                VALUES ($id, $name, $enabled, $updated)
                ON CONFLICT (talkgroup_id) DO UPDATE SET
                    transcribe_enabled = excluded.transcribe_enabled,
                    updated_at = excluded.updated_at;
                """);

            command.Transaction = transaction;
            command.Parameters.AddWithValue("$id", id);
            command.Parameters.AddWithValue("$name", $"TG {id}");
            command.Parameters.AddWithValue("$enabled", enabled ? 1 : 0);
            command.Parameters.AddWithValue("$updated", ToDb(DateTime.Now));
            command.ExecuteNonQuery();
        }

        transaction.Commit();
    }

    /// <summary>
    /// Talkgroups the user has switched off.
    /// </summary>
    /// <remarks>
    /// Returns the disabled set rather than the enabled one, because the
    /// default is enabled and the disabled list is almost always far shorter.
    /// The caller caches this and tests membership per recording, so the check
    /// costs nothing per call.
    /// </remarks>
    public HashSet<int> GetDisabledTalkgroups()
    {
        using var command = database.CreateCommand(
            "SELECT talkgroup_id FROM talkgroups WHERE transcribe_enabled = 0;");

        var disabled = new HashSet<int>();
        using var reader = command.ExecuteReader();
        while (reader.Read()) disabled.Add(reader.GetInt32(0));
        return disabled;
    }

    /// <summary>Categories that actually appear in stored traffic.</summary>
    public List<string> GetUsedCategories()
    {
        using var command = database.CreateCommand("""
            SELECT DISTINCT g.category
            FROM transcriptions t
            JOIN talkgroups g ON g.talkgroup_id = t.talkgroup_id
            WHERE g.category IS NOT NULL
            ORDER BY g.category;
            """);

        var results = new List<string>();
        using var reader = command.ExecuteReader();
        while (reader.Read()) results.Add(reader.GetString(0));
        return results;
    }

    /// <summary>
    /// How many of these files have not been transcribed yet.
    /// </summary>
    /// <remarks>
    /// The caller passes the filenames currently in the watched folder. We do
    /// not enumerate the folder here because Core should not assume where
    /// recordings live -- that is a user setting.
    ///
    /// One prepared statement reused per file: filename is UNIQUE, so each
    /// check is an index seek, and the watched folder is a working queue
    /// rather than an archive.
    /// </remarks>
    public int CountPending(IEnumerable<string> fileNames)
    {
        using var command = database.CreateCommand(
            "SELECT 1 FROM transcriptions WHERE filename = $name LIMIT 1;");

        var parameter = command.CreateParameter();
        parameter.ParameterName = "$name";
        command.Parameters.Add(parameter);

        var pending = 0;
        foreach (var name in fileNames)
        {
            parameter.Value = name;
            if (command.ExecuteScalar() is null) pending++;
        }

        return pending;
    }

    /// <summary>Size of the database file, including its write-ahead log.</summary>
    public long GetDatabaseSizeBytes()
    {
        long total = 0;

        // The -wal and -shm companions can be substantial between checkpoints,
        // so reporting only the .db file would understate real disk usage.
        foreach (var suffix in new[] { "", "-wal", "-shm" })
        {
            var path = database.Path + suffix;
            if (File.Exists(path)) total += new FileInfo(path).Length;
        }

        return total;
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
                   t.audio_path, t.audio_expired,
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
            // Column order: the audio columns were added after `rough`, so the
            // alert-priority subquery is now last at index 14.
            var priority = reader.IsDBNull(14)
                ? AlertPriority.None
                : Enum.TryParse<AlertPriority>(reader.GetString(14), out var parsed) ? parsed : AlertPriority.None;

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
                HighestPriority: priority,
                AudioPath: reader.IsDBNull(12) ? null : reader.GetString(12),
                AudioExpired: reader.GetInt32(13) != 0));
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

    /// <param name="Keyword">Which configured keyword matched.</param>
    /// <param name="Acknowledged">Whether the user has dismissed it.</param>
    public sealed record StoredAlert(
        long AlertId,
        long TranscriptionId,
        string Keyword,
        AlertPriority Priority,
        DateTime RecordedAt,
        string? TalkgroupName,
        int? TalkgroupId,
        string Text,
        bool Acknowledged);

    /// <summary>
    /// Recent alerts, most urgent first, then most recent.
    /// </summary>
    public List<StoredAlert> GetAlerts(int limit = 100, bool unacknowledgedOnly = false)
    {
        // Built with explicit newlines rather than by concatenating raw string
        // literals. A raw string literal does not include the newline before
        // its closing delimiter, so joining two of them glues the last word of
        // one to the first word of the next -- which produced
        // "t.talkgroup_idORDER BY" here and a SQL syntax error at runtime.
        var where = unacknowledgedOnly ? "WHERE a.acknowledged = 0" : "";

        var sql = $"""
            SELECT a.id, a.transcription_id, a.keyword, a.priority, a.acknowledged,
                   t.recorded_at, t.talkgroup_id, g.name, t.text
            FROM alerts a
            JOIN transcriptions t ON t.id = a.transcription_id
            LEFT JOIN talkgroups g ON g.talkgroup_id = t.talkgroup_id
            {where}
            ORDER BY CASE a.priority
                         WHEN 'High' THEN 3 WHEN 'Medium' THEN 2 WHEN 'Low' THEN 1 ELSE 0 END DESC,
                     t.recorded_at DESC
            LIMIT $limit;
            """;

        using var command = database.CreateCommand(sql);
        command.Parameters.AddWithValue("$limit", limit);

        var results = new List<StoredAlert>();
        using var reader = command.ExecuteReader();

        while (reader.Read())
        {
            results.Add(new StoredAlert(
                AlertId: reader.GetInt64(0),
                TranscriptionId: reader.GetInt64(1),
                Keyword: reader.GetString(2),
                Priority: Enum.TryParse<AlertPriority>(reader.GetString(3), out var p) ? p : AlertPriority.None,
                Acknowledged: reader.GetInt32(4) != 0,
                RecordedAt: FromDb(reader.GetString(5)),
                TalkgroupId: reader.IsDBNull(6) ? null : reader.GetInt32(6),
                TalkgroupName: reader.IsDBNull(7) ? null : reader.GetString(7),
                Text: reader.GetString(8)));
        }

        return results;
    }

    public void AcknowledgeAlert(long alertId)
    {
        using var command = database.CreateCommand("UPDATE alerts SET acknowledged = 1 WHERE id = $id;");
        command.Parameters.AddWithValue("$id", alertId);
        command.ExecuteNonQuery();
    }

    public void AcknowledgeAllAlerts()
    {
        database.Execute("UPDATE alerts SET acknowledged = 1 WHERE acknowledged = 0;");
    }

    /// <summary>
    /// A unit logbook row: what you wrote about a unit, plus what it has done.
    /// </summary>
    /// <param name="Name">Operator-assigned name, or null.</param>
    /// <param name="Notes">Operator-assigned notes, or null.</param>
    /// <param name="Transmissions">Zero for a unit named but never heard.</param>
    /// <param name="FirstHeard">Null when never heard.</param>
    public sealed record UnitLogbookEntry(
        int RadioId,
        string? Name,
        string? Notes,
        long Transmissions,
        double TotalSeconds,
        DateTime? FirstHeard,
        DateTime? LastHeard,
        string? UsualTalkgroup);

    /// <summary>
    /// Every unit you have: heard on the air, named by hand, or imported.
    /// </summary>
    /// <remarks>
    /// A union rather than either table alone, because neither is complete.
    /// The transcriptions table knows only units that have transmitted, and the
    /// radios table knows only units someone has written something about. A
    /// name imported for a unit that has not talked yet exists solely in the
    /// second, and would vanish from an export built on the first -- the user
    /// would edit a file that silently omitted their own work.
    ///
    /// Name and notes are the only fields anyone can edit. Everything else is
    /// derived from the traffic and is exported as context, never read back.
    /// </remarks>
    public List<UnitLogbookEntry> GetUnitLogbook()
    {
        using var command = database.CreateCommand("""
            SELECT u.radio_id,
                   r.name,
                   r.notes,
                   COALESCE(a.calls, 0),
                   COALESCE(a.seconds, 0),
                   a.first_heard,
                   a.last_heard,
                   (SELECT COALESCE(g2.name, 'TG ' || t2.talkgroup_id)
                    FROM transcriptions t2
                    LEFT JOIN talkgroups g2 ON g2.talkgroup_id = t2.talkgroup_id
                    WHERE t2.radio_id = u.radio_id AND t2.talkgroup_id IS NOT NULL
                    GROUP BY t2.talkgroup_id
                    ORDER BY COUNT(*) DESC
                    LIMIT 1)
            FROM (
                SELECT radio_id FROM radios
                UNION
                SELECT DISTINCT radio_id FROM transcriptions WHERE radio_id IS NOT NULL
            ) u
            LEFT JOIN radios r ON r.radio_id = u.radio_id
            LEFT JOIN (
                SELECT radio_id,
                       COUNT(*)                        AS calls,
                       COALESCE(SUM(audio_seconds), 0) AS seconds,
                       MIN(recorded_at)                AS first_heard,
                       MAX(recorded_at)                AS last_heard
                FROM transcriptions
                WHERE radio_id IS NOT NULL
                GROUP BY radio_id
            ) a ON a.radio_id = u.radio_id
            ORDER BY COALESCE(a.calls, 0) DESC, u.radio_id;
            """);

        var results = new List<UnitLogbookEntry>();
        using var reader = command.ExecuteReader();

        while (reader.Read())
        {
            results.Add(new UnitLogbookEntry(
                RadioId: reader.GetInt32(0),
                Name: reader.IsDBNull(1) ? null : reader.GetString(1),
                Notes: reader.IsDBNull(2) ? null : reader.GetString(2),
                Transmissions: reader.GetInt64(3),
                TotalSeconds: reader.GetDouble(4),
                FirstHeard: reader.IsDBNull(5) ? null : FromDb(reader.GetString(5)),
                LastHeard: reader.IsDBNull(6) ? null : FromDb(reader.GetString(6)),
                UsualTalkgroup: reader.IsDBNull(7) ? null : reader.GetString(7)));
        }

        return results;
    }

    /// <param name="Name">Operator-assigned name, if the radio has been identified.</param>
    public sealed record RadioActivity(
        int RadioId,
        string? Name,
        long Transmissions,
        double TotalSeconds,
        DateTime FirstHeard,
        DateTime LastHeard,
        string? UsualTalkgroup);

    /// <summary>
    /// Per-radio activity for the unit logbook.
    /// </summary>
    /// <remarks>
    /// "Usual talkgroup" is the one this radio is heard on most. It is the
    /// single most useful clue for working out who an unidentified unit is,
    /// which is the whole point of the logbook.
    /// </remarks>
    public List<RadioActivity> GetRadioActivity(int limit = 200)
    {
        using var command = database.CreateCommand("""
            SELECT t.radio_id,
                   r.name,
                   COUNT(*),
                   COALESCE(SUM(t.audio_seconds), 0),
                   MIN(t.recorded_at),
                   MAX(t.recorded_at),
                   (SELECT COALESCE(g2.name, 'TG ' || t2.talkgroup_id)
                    FROM transcriptions t2
                    LEFT JOIN talkgroups g2 ON g2.talkgroup_id = t2.talkgroup_id
                    WHERE t2.radio_id = t.radio_id AND t2.talkgroup_id IS NOT NULL
                    GROUP BY t2.talkgroup_id
                    ORDER BY COUNT(*) DESC
                    LIMIT 1)
            FROM transcriptions t
            LEFT JOIN radios r ON r.radio_id = t.radio_id
            WHERE t.radio_id IS NOT NULL
            GROUP BY t.radio_id
            ORDER BY COUNT(*) DESC
            LIMIT $limit;
            """);

        command.Parameters.AddWithValue("$limit", limit);

        var results = new List<RadioActivity>();
        using var reader = command.ExecuteReader();

        while (reader.Read())
        {
            results.Add(new RadioActivity(
                RadioId: reader.GetInt32(0),
                Name: reader.IsDBNull(1) ? null : reader.GetString(1),
                Transmissions: reader.GetInt64(2),
                TotalSeconds: reader.GetDouble(3),
                FirstHeard: FromDb(reader.GetString(4)),
                LastHeard: FromDb(reader.GetString(5)),
                UsualTalkgroup: reader.IsDBNull(6) ? null : reader.GetString(6)));
        }

        return results;
    }

    /// <summary>
    /// Sets or clears the operator-assigned name for a radio.
    /// </summary>
    public void NameRadio(int radioId, string? name)
    {
        using var command = database.CreateCommand("""
            INSERT INTO radios (radio_id, name, updated_at)
            VALUES ($id, $name, $updated)
            ON CONFLICT (radio_id) DO UPDATE SET
                name = excluded.name,
                updated_at = excluded.updated_at;
            """);

        command.Parameters.AddWithValue("$id", radioId);
        command.Parameters.AddWithValue("$name", string.IsNullOrWhiteSpace(name) ? DBNull.Value : name);
        command.Parameters.AddWithValue("$updated", ToDb(DateTime.Now));
        command.ExecuteNonQuery();
    }

    /// <param name="Deleted">Audio files removed from disk.</param>
    /// <param name="BytesFreed">Disk space recovered.</param>
    /// <param name="Missing">Rows whose audio had already gone.</param>
    public sealed record CleanupResult(int Deleted, long BytesFreed, int Missing);

    /// <summary>
    /// Deletes audio older than the retention period.
    /// </summary>
    /// <remarks>
    /// Transcripts are never touched -- only the audio files, which are the
    /// bulk of the disk usage. Rows are marked <c>audio_expired</c> rather than
    /// having their path cleared, so the UI can say "audio expired" instead of
    /// showing a play button that fails.
    ///
    /// A retention of 0 means delete as soon as the recording is transcribed,
    /// which is the Python version's default.
    /// </remarks>
    public CleanupResult CleanupAudio(int retentionDays)
    {
        if (retentionDays < 0) return new CleanupResult(0, 0, 0);

        var cutoff = DateTime.Now.AddDays(-retentionDays);

        // Only rows that still claim to have audio. Anything already expired
        // has been dealt with on a previous run.
        using var select = database.CreateCommand("""
            SELECT id, audio_path
            FROM transcriptions
            WHERE audio_expired = 0
              AND audio_path IS NOT NULL
              AND recorded_at < $cutoff;
            """);

        select.Parameters.AddWithValue("$cutoff", ToDb(cutoff));

        var candidates = new List<(long Id, string Path)>();
        using (var reader = select.ExecuteReader())
        {
            while (reader.Read()) candidates.Add((reader.GetInt64(0), reader.GetString(1)));
        }

        if (candidates.Count == 0) return new CleanupResult(0, 0, 0);

        var deleted = 0;
        var missing = 0;
        long freed = 0;

        using var transaction = database.BeginTransaction();

        foreach (var (id, path) in candidates)
        {
            try
            {
                if (File.Exists(path))
                {
                    freed += new FileInfo(path).Length;
                    File.Delete(path);
                    deleted++;
                }
                else
                {
                    // Already gone -- the user moved or deleted it themselves.
                    // Still mark it expired so we stop looking.
                    missing++;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Locked or permission-denied: skip it and try again next run
                // rather than marking it expired when it is still there.
                continue;
            }

            using var update = database.CreateCommand(
                "UPDATE transcriptions SET audio_expired = 1 WHERE id = $id;");
            update.Transaction = transaction;
            update.Parameters.AddWithValue("$id", id);
            update.ExecuteNonQuery();
        }

        transaction.Commit();
        return new CleanupResult(deleted, freed, missing);
    }

    /// <summary>
    /// Deletes the oldest audio until total usage is under a cap.
    /// </summary>
    /// <remarks>
    /// "Keep 30 days" is a promise about time, which says nothing about disk:
    /// a busy week could be 40 GB. A size cap is a promise about disk, which
    /// is what people actually want to control.
    ///
    /// Oldest first, so what survives is the recent traffic someone might
    /// still want to hear. Transcripts are never touched -- only audio.
    /// </remarks>
    public CleanupResult CleanupAudioBySize(long maxBytes)
    {
        if (maxBytes <= 0) return new CleanupResult(0, 0, 0);

        // Newest first, so the running total keeps the most recent audio and
        // everything past the cap is a deletion candidate.
        using var select = database.CreateCommand("""
            SELECT id, audio_path
            FROM transcriptions
            WHERE audio_expired = 0 AND audio_path IS NOT NULL
            ORDER BY recorded_at DESC;
            """);

        var doomed = new List<(long Id, string Path)>();
        long running = 0;

        using (var reader = select.ExecuteReader())
        {
            while (reader.Read())
            {
                var id = reader.GetInt64(0);
                var path = reader.GetString(1);

                long size = 0;
                try
                {
                    if (File.Exists(path)) size = new FileInfo(path).Length;
                }
                catch (IOException)
                {
                    // Unreadable size: treat as zero rather than abandoning the
                    // sweep over one awkward file.
                }

                if (running + size <= maxBytes) running += size;
                else doomed.Add((id, path));
            }
        }

        return DeleteAudio(doomed);
    }

    /// <summary>
    /// Deletes the given audio files and marks their rows expired.
    /// </summary>
    private CleanupResult DeleteAudio(List<(long Id, string Path)> items)
    {
        if (items.Count == 0) return new CleanupResult(0, 0, 0);

        var deleted = 0;
        var missing = 0;
        long freed = 0;

        using var transaction = database.BeginTransaction();

        foreach (var (id, path) in items)
        {
            try
            {
                if (File.Exists(path))
                {
                    freed += new FileInfo(path).Length;
                    File.Delete(path);
                    deleted++;
                }
                else
                {
                    missing++;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Locked: skip and retry next run rather than marking it
                // expired while the file is still present.
                continue;
            }

            using var update = database.CreateCommand(
                "UPDATE transcriptions SET audio_expired = 1 WHERE id = $id;");
            update.Transaction = transaction;
            update.Parameters.AddWithValue("$id", id);
            update.ExecuteNonQuery();
        }

        transaction.Commit();
        return new CleanupResult(deleted, freed, missing);
    }

    /// <param name="AudioDeleted">Audio files removed from disk, if asked.</param>
    public sealed record ClearResult(long TranscriptionsDeleted, long AlertsDeleted, int AudioDeleted);

    /// <summary>
    /// Deletes traffic: transcriptions and their alerts.
    /// </summary>
    /// <remarks>
    /// Deliberately keeps talkgroups, radios and their user-assigned names.
    /// Those represent work the user did -- importing a 2,988-row spreadsheet,
    /// naming units one at a time in the logbook -- and losing them while
    /// meaning to clear last week's traffic would be a genuinely bad surprise.
    ///
    /// <see cref="ResetEverything"/> is the one that does not spare them.
    /// </remarks>
    public ClearResult ClearTraffic(bool deleteAudio)
    {
        var audioDeleted = 0;

        if (deleteAudio)
        {
            var paths = new List<(long Id, string Path)>();

            using (var select = database.CreateCommand(
                "SELECT id, audio_path FROM transcriptions WHERE audio_path IS NOT NULL AND audio_expired = 0;"))
            using (var reader = select.ExecuteReader())
            {
                while (reader.Read()) paths.Add((reader.GetInt64(0), reader.GetString(1)));
            }

            foreach (var (_, path) in paths)
            {
                try
                {
                    if (File.Exists(path)) { File.Delete(path); audioDeleted++; }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Locked or permission-denied. The row goes either way;
                    // an orphaned file is a smaller problem than a failed clear.
                }
            }
        }

        var transcriptions = CountAll("transcriptions");
        var alerts = CountAll("alerts");

        using (var transaction = database.BeginTransaction())
        {
            // Alerts first: the foreign key cascades, but being explicit keeps
            // the counts honest and does not rely on cascade being enabled.
            database.Execute("DELETE FROM alerts;", transaction);
            database.Execute("DELETE FROM transcriptions;", transaction);
            transaction.Commit();
        }

        // Reclaim the space rather than leaving a large sparse file behind;
        // a "clear everything" that leaves a 150 MB database looks broken.
        database.Execute("VACUUM;");
        database.RebuildSearchIndex();

        return new ClearResult(transcriptions, alerts, audioDeleted);
    }

    /// <summary>
    /// Returns the database to its first-run state.
    /// </summary>
    /// <remarks>
    /// Everything: traffic, talkgroups, radios and their names. Settings files
    /// live outside the database and are the caller's to remove.
    /// </remarks>
    public ClearResult ResetEverything(bool deleteAudio)
    {
        var result = ClearTraffic(deleteAudio);

        using (var transaction = database.BeginTransaction())
        {
            database.Execute("DELETE FROM talkgroups;", transaction);
            database.Execute("DELETE FROM radios;", transaction);
            transaction.Commit();
        }

        database.Execute("VACUUM;");
        return result;
    }

    private long CountAll(string table)
    {
        using var command = database.CreateCommand($"SELECT COUNT(*) FROM {table};");
        return Convert.ToInt64(command.ExecuteScalar());
    }

    /// <param name="WithAudio">Rows whose audio file is still on disk.</param>
    public sealed record StorageUsage(long WithAudio, long Expired, long BytesOnDisk);

    /// <summary>
    /// How much disk the retained audio is using.
    /// </summary>
    public StorageUsage GetStorageUsage()
    {
        using var command = database.CreateCommand("""
            SELECT audio_path, audio_expired
            FROM transcriptions
            WHERE audio_path IS NOT NULL;
            """);

        long withAudio = 0, expired = 0, bytes = 0;

        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            if (reader.GetInt32(1) != 0) { expired++; continue; }

            var path = reader.GetString(0);
            if (!File.Exists(path)) continue;

            withAudio++;
            try { bytes += new FileInfo(path).Length; }
            catch (IOException) { /* size is a nice-to-have, not worth failing over */ }
        }

        return new StorageUsage(withAudio, expired, bytes);
    }

    /// <summary>
    /// Calls per hour of the day, for the statistics page.
    /// </summary>
    public List<(int Hour, long Calls)> GetHourlyDistribution()
    {
        // strftime is SQLite's date formatter; '%H' pulls the hour out of the
        // ISO-8601 string, which is why storing dates in that format matters.
        using var command = database.CreateCommand("""
            SELECT CAST(strftime('%H', recorded_at) AS INTEGER), COUNT(*)
            FROM transcriptions
            GROUP BY 1
            ORDER BY 1;
            """);

        var results = new List<(int, long)>();
        using var reader = command.ExecuteReader();
        while (reader.Read()) results.Add((reader.GetInt32(0), reader.GetInt64(1)));
        return results;
    }

    /// <summary>
    /// Call counts by talkgroup category.
    /// </summary>
    public List<(string Category, long Calls)> GetCategoryBreakdown()
    {
        using var command = database.CreateCommand("""
            SELECT COALESCE(g.category, 'Unmapped'), COUNT(*)
            FROM transcriptions t
            LEFT JOIN talkgroups g ON g.talkgroup_id = t.talkgroup_id
            GROUP BY 1
            ORDER BY COUNT(*) DESC;
            """);

        var results = new List<(string, long)>();
        using var reader = command.ExecuteReader();
        while (reader.Read()) results.Add((reader.GetString(0), reader.GetInt64(1)));
        return results;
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
