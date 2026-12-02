// ---------------------------------------------------------------------------
// Database.cs
//
// Creates and opens the SQLite database, and owns the schema.
//
// This replaces the Python version's JSON files. The reason is not tidiness:
// transcriptions_data.json holds a rolling window of 1,000 records because the
// whole file has to be rewritten on every change, and searching it means
// loading all of it into memory. A database gives unlimited history, indexed
// lookups, and full-text search over transcripts -- all of which the
// Transcripts, Statistics and Unit Logbook pages need.
// ---------------------------------------------------------------------------

using Microsoft.Data.Sqlite;

namespace RadioTranscriber.Core.Data;

public sealed class Database : IDisposable
{
    /// <summary>
    /// Bumped whenever the schema changes. <see cref="Migrate"/> uses it to
    /// decide what to apply, so an existing user's database is upgraded in
    /// place rather than recreated -- their history is the valuable part.
    /// </summary>
    private const int CurrentSchemaVersion = 5;

    private readonly SqliteConnection _connection;

    public string Path { get; }

    private Database(SqliteConnection connection, string path)
    {
        _connection = connection;
        Path = path;
    }

    /// <summary>
    /// Where the database lives by default.
    /// </summary>
    /// <remarks>
    /// Local app data, for the same reason models go there: an MSIX package's
    /// install directory is read-only, so nothing writable can sit beside the
    /// executable. "Local" rather than "Roaming" because this can grow to
    /// hundreds of megabytes and should not sync to a domain profile.
    /// </remarks>
    public static string DefaultPath =>
        System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "RadioTranscriber",
            "transcriptions.db");

    public static Database Open(string? path = null)
    {
        path ??= DefaultPath;

        var directory = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadWriteCreate,
        }.ToString());

        connection.Open();

        var database = new Database(connection, path);
        database.Configure();
        database.Migrate();
        return database;
    }

    /// <summary>
    /// Connection settings that matter for how this app uses SQLite.
    /// </summary>
    private void Configure()
    {
        // WAL lets the UI read while the transcription pipeline writes, instead
        // of the two blocking each other. That matters here because writes
        // arrive continuously while the user is browsing.
        Execute("PRAGMA journal_mode = WAL;");

        // NORMAL trades a tiny durability window for far fewer disk syncs. With
        // WAL this is safe against application crashes; only an OS crash or
        // power loss could lose the last transaction, and the cost of that is
        // one radio transmission.
        Execute("PRAGMA synchronous = NORMAL;");

        // Off by default in SQLite, which silently lets orphaned alert rows
        // survive a deleted transcription.
        Execute("PRAGMA foreign_keys = ON;");
    }

    private void Migrate()
    {
        Execute("CREATE TABLE IF NOT EXISTS schema_info (version INTEGER NOT NULL);");

        var version = QueryScalarInt("SELECT version FROM schema_info LIMIT 1;") ?? 0;

        if (version == 0)
        {
            CreateInitialSchema();
            version = CurrentSchemaVersion;
        }

        if (version < 2)
        {
            // The Python app wrote radio_id = 0 to mean "no source radio".
            // Imported literally, that becomes a phantom "Unit 0" in the
            // logbook credited with every unattributed call, and inflates the
            // count of distinct radios heard. The importer no longer does this;
            // this repairs databases created before that fix.
            Execute("UPDATE transcriptions SET radio_id = NULL WHERE radio_id = 0;");
            Execute("DELETE FROM radios WHERE radio_id = 0;");
            version = 2;
        }

        if (version < 3)
        {
            // Per-talkgroup transcription control. Defaults to enabled so an
            // upgrade changes nothing until the user decides otherwise --
            // silently stopping transcription on existing talkgroups would be
            // the worst possible upgrade behaviour.
            Execute("ALTER TABLE talkgroups ADD COLUMN transcribe_enabled INTEGER NOT NULL DEFAULT 1;");
            version = 3;
        }

        if (version < 4)
        {
            // A permanent record of failures, added when quarantine still
            // auto-retried and a corrupt file could otherwise be re-attempted
            // forever, writing an identical failure every start. Retrying is
            // gone now (see RecoverySweep), but the table remains as the
            // failure history: "permanent" still records whether the bytes
            // themselves were bad.
            Execute(FailuresTableSql);
            version = 4;
        }

        if (version < 5)
        {
            // Distinguishes a call that genuinely had no speech from one the
            // engine never got a chance to transcribe. Before this, both
            // looked identical as an empty transcript, which is how a stuck
            // engine went unnoticed for a full day of live traffic.
            Execute("ALTER TABLE transcriptions ADD COLUMN errored INTEGER NOT NULL DEFAULT 0;");
            version = 5;
        }

        Execute("DELETE FROM schema_info;");
        Execute($"INSERT INTO schema_info (version) VALUES ({version});");
    }

    /// <summary>
    /// One definition, used by both the initial schema and the migration, so
    /// a fresh database and an upgraded one cannot differ.
    /// </summary>
    private const string FailuresTableSql = """
        CREATE TABLE IF NOT EXISTS failures (
            filename        TEXT    NOT NULL UNIQUE,
            error_type      TEXT    NOT NULL,
            error           TEXT    NOT NULL,
            permanent       INTEGER NOT NULL DEFAULT 0,
            attempts        INTEGER NOT NULL DEFAULT 1,
            first_failed_at TEXT    NOT NULL,
            last_failed_at  TEXT    NOT NULL
        );
        """;

    private void CreateInitialSchema()
    {
        // One transaction so a failure part-way leaves no half-built schema.
        using var transaction = _connection.BeginTransaction();

        Execute("""
            CREATE TABLE transcriptions (
                id                 INTEGER PRIMARY KEY AUTOINCREMENT,

                -- Unique so re-processing the same recording updates rather
                -- than duplicating. The watcher can legitimately see a file
                -- twice, e.g. after a restart.
                filename           TEXT    NOT NULL UNIQUE,

                -- ISO-8601 local time, from the filename. Stored as TEXT
                -- because SQLite has no date type and ISO-8601 sorts and
                -- compares correctly as a string.
                recorded_at        TEXT    NOT NULL,

                system_name        TEXT,
                talkgroup_id       INTEGER,
                is_patch           INTEGER NOT NULL DEFAULT 0,
                radio_id           INTEGER,
                mode               TEXT    NOT NULL,

                audio_seconds      REAL    NOT NULL,
                transcribe_seconds REAL    NOT NULL,

                text               TEXT    NOT NULL,

                -- The watchdog fired; treat the text as partial.
                rough              INTEGER NOT NULL DEFAULT 0,

                -- The engine never produced usable text: an exception, or a
                -- watchdog timeout with nothing to show for it. Distinct from
                -- ordinary silence, which is an empty text with errored = 0.
                errored            INTEGER NOT NULL DEFAULT 0,

                -- Null once audio retention has deleted the file. Kept
                -- separate from audio_expired so we can tell "never had a
                -- path" from "had one, now cleaned up".
                audio_path         TEXT,
                audio_expired      INTEGER NOT NULL DEFAULT 0,

                processed_at       TEXT    NOT NULL
            );
            """, transaction);

        // Indexes chosen for the queries the UI actually runs: recent-first
        // lists, per-talkgroup filtering, and the unit logbook by radio.
        Execute("CREATE INDEX idx_transcriptions_recorded ON transcriptions (recorded_at DESC);", transaction);
        Execute("CREATE INDEX idx_transcriptions_talkgroup ON transcriptions (talkgroup_id, recorded_at DESC);", transaction);
        Execute("CREATE INDEX idx_transcriptions_radio ON transcriptions (radio_id, recorded_at DESC);", transaction);

        Execute("""
            CREATE TABLE talkgroups (
                talkgroup_id INTEGER PRIMARY KEY,
                name         TEXT    NOT NULL,
                description  TEXT,
                category     TEXT,
                updated_at   TEXT    NOT NULL
            );
            """, transaction);

        Execute("""
            CREATE TABLE radios (
                radio_id   INTEGER PRIMARY KEY,
                name       TEXT,
                notes      TEXT,
                updated_at TEXT NOT NULL
            );
            """, transaction);

        Execute(FailuresTableSql, transaction);

        Execute("""
            CREATE TABLE alerts (
                id               INTEGER PRIMARY KEY AUTOINCREMENT,
                transcription_id INTEGER NOT NULL
                                 REFERENCES transcriptions (id) ON DELETE CASCADE,
                keyword          TEXT    NOT NULL,
                priority         TEXT    NOT NULL,
                matched_text     TEXT,
                acknowledged     INTEGER NOT NULL DEFAULT 0
            );
            """, transaction);

        Execute("CREATE INDEX idx_alerts_transcription ON alerts (transcription_id);", transaction);
        Execute("CREATE INDEX idx_alerts_unacknowledged ON alerts (acknowledged, priority);", transaction);

        // Full-text search over transcripts.
        //
        // "content=" makes this an external-content table: FTS5 stores only the
        // search index and reads the actual text from transcriptions, so the
        // transcripts are not duplicated on disk. The triggers below keep the
        // index in step -- without them the index silently goes stale, which is
        // the classic FTS5 mistake.
        Execute("""
            CREATE VIRTUAL TABLE transcription_search USING fts5 (
                text,
                content = 'transcriptions',
                content_rowid = 'id'
            );
            """, transaction);

        Execute("""
            CREATE TRIGGER transcriptions_ai AFTER INSERT ON transcriptions BEGIN
                INSERT INTO transcription_search (rowid, text) VALUES (new.id, new.text);
            END;
            """, transaction);

        Execute("""
            CREATE TRIGGER transcriptions_ad AFTER DELETE ON transcriptions BEGIN
                INSERT INTO transcription_search (transcription_search, rowid, text)
                VALUES ('delete', old.id, old.text);
            END;
            """, transaction);

        Execute("""
            CREATE TRIGGER transcriptions_au AFTER UPDATE ON transcriptions BEGIN
                INSERT INTO transcription_search (transcription_search, rowid, text)
                VALUES ('delete', old.id, old.text);
                INSERT INTO transcription_search (rowid, text) VALUES (new.id, new.text);
            END;
            """, transaction);

        transaction.Commit();
    }

    // -----------------------------------------------------------------------
    // Small helpers. Everything else in this project goes through the
    // repository rather than talking to the connection directly.
    // -----------------------------------------------------------------------

    public SqliteCommand CreateCommand(string sql)
    {
        var command = _connection.CreateCommand();
        command.CommandText = sql;
        return command;
    }

    public SqliteTransaction BeginTransaction() => _connection.BeginTransaction();

    public void Execute(string sql, SqliteTransaction? transaction = null)
    {
        using var command = _connection.CreateCommand();
        command.CommandText = sql;
        command.Transaction = transaction;
        command.ExecuteNonQuery();
    }

    private int? QueryScalarInt(string sql)
    {
        using var command = _connection.CreateCommand();
        command.CommandText = sql;
        var result = command.ExecuteScalar();
        return result is null or DBNull ? null : Convert.ToInt32(result);
    }

    /// <summary>
    /// Writes a consistent snapshot of the database to another file.
    /// </summary>
    /// <remarks>
    /// VACUUM INTO rather than copying the file. In WAL mode recent writes live
    /// in a separate -wal file, so a plain file copy taken while the app is
    /// running can miss them and produce a subtly inconsistent database -- the
    /// worst kind of broken backup, because it restores without complaint and
    /// only misbehaves later.
    ///
    /// VACUUM INTO also compacts as it writes, so the snapshot is typically
    /// smaller than the live file.
    /// </remarks>
    public void SnapshotTo(string destinationPath)
    {
        // VACUUM INTO refuses to overwrite, so clear any previous attempt.
        if (File.Exists(destinationPath)) File.Delete(destinationPath);

        var directory = System.IO.Path.GetDirectoryName(destinationPath);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

        using var command = _connection.CreateCommand();
        command.CommandText = "VACUUM INTO $path;";
        command.Parameters.AddWithValue("$path", destinationPath);
        command.ExecuteNonQuery();
    }

    /// <summary>
    /// Replaces the contents of this database with another file's.
    /// </summary>
    /// <remarks>
    /// Done by copying tables inside one transaction rather than swapping files
    /// on disk. The connection stays open and valid throughout, so no other
    /// part of the app has to be told to let go of it and reconnect -- and if
    /// anything fails, the transaction rolls back and the user still has their
    /// data.
    /// </remarks>
    public void ReplaceContentsFrom(string sourcePath, IEnumerable<string> tables)
    {
        if (!File.Exists(sourcePath)) throw new FileNotFoundException("Backup database not found.", sourcePath);

        Execute("PRAGMA foreign_keys = OFF;");

        using (var attach = _connection.CreateCommand())
        {
            attach.CommandText = "ATTACH DATABASE $path AS backup;";
            attach.Parameters.AddWithValue("$path", sourcePath);
            attach.ExecuteNonQuery();
        }

        try
        {
            using var transaction = _connection.BeginTransaction();

            foreach (var table in tables)
            {
                Execute($"DELETE FROM main.{table};", transaction);
                Execute($"INSERT INTO main.{table} SELECT * FROM backup.{table};", transaction);
            }

            transaction.Commit();
        }
        finally
        {
            Execute("DETACH DATABASE backup;");
            Execute("PRAGMA foreign_keys = ON;");
        }

        // The search index is external-content, so it does not follow the rows
        // in automatically; it has to be rebuilt or searches silently return
        // results for transcripts that no longer exist.
        RebuildSearchIndex();
    }

    /// <summary>
    /// Merges rows from another database, skipping anything already present.
    /// </summary>
    /// <returns>How many transcriptions were added.</returns>
    public int MergeFrom(string sourcePath)
    {
        if (!File.Exists(sourcePath)) throw new FileNotFoundException("Backup database not found.", sourcePath);

        using (var attach = _connection.CreateCommand())
        {
            attach.CommandText = "ATTACH DATABASE $path AS backup;";
            attach.Parameters.AddWithValue("$path", sourcePath);
            attach.ExecuteNonQuery();
        }

        try
        {
            using var transaction = _connection.BeginTransaction();

            var before = CountRows("main.transcriptions", transaction);

            // Filenames are unique, which is what makes merging safe: the same
            // recording restored twice cannot produce two rows.
            Execute("""
                INSERT OR IGNORE INTO main.transcriptions
                SELECT * FROM backup.transcriptions;
                """, transaction);

            // Reference data is merged too, so restoring an old archive does
            // not lose talkgroup names or unit names recorded since.
            Execute("INSERT OR IGNORE INTO main.talkgroups SELECT * FROM backup.talkgroups;", transaction);
            Execute("INSERT OR IGNORE INTO main.radios SELECT * FROM backup.radios;", transaction);

            // Alerts carry their own ids which may already be taken, so they
            // are re-keyed by letting SQLite assign new ones.
            Execute("""
                INSERT INTO main.alerts (transcription_id, keyword, priority, matched_text, acknowledged)
                SELECT t.id, b.keyword, b.priority, b.matched_text, b.acknowledged
                FROM backup.alerts b
                JOIN backup.transcriptions bt ON bt.id = b.transcription_id
                JOIN main.transcriptions t ON t.filename = bt.filename
                WHERE NOT EXISTS (
                    SELECT 1 FROM main.alerts a
                    WHERE a.transcription_id = t.id AND a.keyword = b.keyword);
                """, transaction);

            var added = CountRows("main.transcriptions", transaction) - before;

            transaction.Commit();
            RebuildSearchIndex();
            return added;
        }
        finally
        {
            Execute("DETACH DATABASE backup;");
        }
    }

    private int CountRows(string table, SqliteTransaction? transaction = null)
    {
        using var command = _connection.CreateCommand();
        command.CommandText = $"SELECT COUNT(*) FROM {table};";
        command.Transaction = transaction;
        return Convert.ToInt32(command.ExecuteScalar());
    }

    /// <summary>
    /// Rebuilds the full-text index from the transcriptions table.
    /// </summary>
    public void RebuildSearchIndex() =>
        Execute("INSERT INTO transcription_search (transcription_search) VALUES ('rebuild');");

    public void Dispose()
    {
        // Folds the write-ahead log back into the main file so the database is
        // a single tidy file when the app is not running -- which matters for
        // backups and for users who copy the file around.
        try
        {
            Execute("PRAGMA wal_checkpoint(TRUNCATE);");
        }
        catch (SqliteException)
        {
            // Best effort; never let cleanup stop shutdown.
        }

        _connection.Dispose();
    }
}
