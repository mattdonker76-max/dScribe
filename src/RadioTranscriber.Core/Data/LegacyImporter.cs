// ---------------------------------------------------------------------------
// LegacyImporter.cs
//
// Brings a user's history across from the Python version.
//
// This matters commercially, not just technically: someone switching to the
// paid app should not lose the transcripts they already have. The Python app
// keeps them in transcriptions_data.json, capped at a rolling 1,000 records
// because the entire file is rewritten on every save.
// ---------------------------------------------------------------------------

using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;

namespace RadioTranscriber.Core.Data;

public sealed class LegacyImporter(Database database)
{
    /// <param name="Imported">Rows newly written.</param>
    /// <param name="Skipped">Rows already present, matched on filename.</param>
    /// <param name="Alerts">Alert rows created from alerts_triggered.</param>
    public sealed record ImportResult(int Imported, int Skipped, int Alerts, int Talkgroups, int Radios);

    /// <summary>
    /// A record as the Python app writes it. Field names match its JSON
    /// exactly; anything it writes that we don't need is simply not declared.
    /// </summary>
    private sealed class LegacyRecord
    {
        [JsonPropertyName("filename")] public string FileName { get; init; } = "";
        [JsonPropertyName("datetime")] public string? DateTime { get; init; }
        [JsonPropertyName("talkgroup_id")] public int? TalkgroupId { get; init; }
        [JsonPropertyName("talkgroup_name")] public string? TalkgroupName { get; init; }
        [JsonPropertyName("talkgroup_category")] public string? Category { get; init; }
        [JsonPropertyName("radio_id")] public int? RadioId { get; init; }
        [JsonPropertyName("system")] public string? System { get; init; }
        [JsonPropertyName("audio_duration")] public double AudioDuration { get; init; }
        [JsonPropertyName("transcribe_time")] public double TranscribeTime { get; init; }
        [JsonPropertyName("text")] public string Text { get; init; } = "";
        [JsonPropertyName("alerts_triggered")] public List<string>? AlertsTriggered { get; init; }
        [JsonPropertyName("processed_at")] public string? ProcessedAt { get; init; }
        [JsonPropertyName("wav_path")] public string? WavPath { get; init; }
    }

    private sealed class LegacyFile
    {
        [JsonPropertyName("records")] public List<LegacyRecord> Records { get; init; } = [];
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,

        // The Python app writes nulls for absent optional fields, and numbers
        // occasionally arrive as strings. Being lenient here means a single odd
        // record cannot abort an entire import.
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
    };

    /// <summary>
    /// Imports transcriptions from the Python app's JSON store.
    /// </summary>
    /// <remarks>
    /// Existing rows are left alone rather than overwritten. Re-running the
    /// import is therefore safe, and anything the C# app has already
    /// transcribed keeps its own (better) metadata instead of being replaced
    /// by the legacy record.
    /// </remarks>
    public ImportResult ImportTranscriptions(string jsonPath)
    {
        if (!File.Exists(jsonPath))
            throw new FileNotFoundException($"Not found: {jsonPath}");

        var json = File.ReadAllText(jsonPath);
        var file = JsonSerializer.Deserialize<LegacyFile>(json, JsonOptions)
                   ?? throw new InvalidDataException("Could not read the transcriptions file.");

        var imported = 0;
        var skipped = 0;
        var alertCount = 0;

        // Talkgroup names in the legacy records are the only place some of
        // this information exists, so they are harvested into the talkgroups
        // table as we go rather than being thrown away with the record.
        var talkgroups = new Dictionary<int, TalkgroupEntry>();

        using var transaction = database.BeginTransaction();

        foreach (var record in file.Records)
        {
            if (string.IsNullOrWhiteSpace(record.FileName)) continue;

            if (record.TalkgroupId is { } tgId
                && !string.IsNullOrWhiteSpace(record.TalkgroupName)
                && !talkgroups.ContainsKey(tgId))
            {
                talkgroups[tgId] = new TalkgroupEntry(tgId, record.TalkgroupName, null, record.Category);
            }

            var recordedAt = ParseLegacyDate(record.DateTime) ?? ParseLegacyDate(record.ProcessedAt);
            if (recordedAt is null) continue;

            long id;
            using (var command = database.CreateCommand("""
                INSERT INTO transcriptions
                    (filename, recorded_at, system_name, talkgroup_id, is_patch, radio_id, mode,
                     audio_seconds, transcribe_seconds, text, rough, audio_path, audio_expired, processed_at)
                VALUES
                    ($filename, $recordedAt, $system, $talkgroup, 0, $radio, 'Trunked',
                     $audioSeconds, $transcribeSeconds, $text, 0, $audioPath, $expired, $processedAt)
                ON CONFLICT (filename) DO NOTHING
                RETURNING id;
                """))
            {
                command.Transaction = transaction;
                command.Parameters.AddWithValue("$filename", record.FileName);
                command.Parameters.AddWithValue("$recordedAt", recordedAt.Value.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture));
                command.Parameters.AddWithValue("$system", (object?)record.System ?? DBNull.Value);
                command.Parameters.AddWithValue("$talkgroup", (object?)record.TalkgroupId ?? DBNull.Value);
                // The Python version writes 0 for "no source radio" rather than
            // omitting the field, so 0 must be mapped back to null. Taken
            // literally it becomes a phantom "Unit 0" in the logbook, credited
            // with every call that had no identified source.
            var radioId = record.RadioId is null or 0 ? (object)DBNull.Value : record.RadioId.Value;
            command.Parameters.AddWithValue("$radio", radioId);
                command.Parameters.AddWithValue("$audioSeconds", record.AudioDuration);
                command.Parameters.AddWithValue("$transcribeSeconds", record.TranscribeTime);
                command.Parameters.AddWithValue("$text", record.Text ?? "");

                // The Python app clears wav_path once retention deletes the
                // audio. Preserving that distinction means the UI can say
                // "audio expired" rather than "audio missing".
                var hasAudio = !string.IsNullOrWhiteSpace(record.WavPath) && File.Exists(record.WavPath);
                command.Parameters.AddWithValue("$audioPath", hasAudio ? record.WavPath! : DBNull.Value);
                command.Parameters.AddWithValue("$expired", hasAudio ? 0 : 1);
                command.Parameters.AddWithValue("$processedAt",
                    (ParseLegacyDate(record.ProcessedAt) ?? recordedAt.Value).ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture));

                // DO NOTHING returns no row when the record already existed.
                var result = command.ExecuteScalar();
                if (result is null or DBNull)
                {
                    skipped++;
                    continue;
                }

                id = Convert.ToInt64(result);
                imported++;
            }

            foreach (var keyword in record.AlertsTriggered ?? [])
            {
                if (string.IsNullOrWhiteSpace(keyword)) continue;

                using var command = database.CreateCommand("""
                    INSERT INTO alerts (transcription_id, keyword, priority, matched_text)
                    VALUES ($id, $keyword, $priority, $keyword);
                    """);
                command.Transaction = transaction;
                command.Parameters.AddWithValue("$id", id);
                command.Parameters.AddWithValue("$keyword", keyword);

                // The legacy format stores only the keyword, not its priority.
                // Looking it up in the current rules recovers the severity
                // instead of importing everything as unclassified.
                command.Parameters.AddWithValue("$priority", LookupPriority(keyword));
                command.ExecuteNonQuery();
                alertCount++;
            }
        }

        transaction.Commit();

        var talkgroupCount = talkgroups.Count > 0
            ? new TranscriptionRepository(database).UpsertTalkgroups(talkgroups.Values)
            : 0;

        return new ImportResult(imported, skipped, alertCount, talkgroupCount, 0);
    }

    private static string LookupPriority(string keyword)
    {
        var match = Alerts.AlertRules.Default.Keywords
            .FirstOrDefault(k => string.Equals(k.Keyword, keyword, StringComparison.OrdinalIgnoreCase));

        return (match?.Priority ?? Alerts.AlertPriority.Low).ToString();
    }

    /// <summary>
    /// Parses the Python app's timestamps.
    /// </summary>
    /// <remarks>
    /// It writes two shapes: "2026-08-10T21:37:31" for the recording time and
    /// "2026-08-10T21:37:38.428195" (microseconds) for processed_at. A single
    /// exact format string cannot read both, so this parses leniently.
    /// </remarks>
    private static DateTime? ParseLegacyDate(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;

        return DateTime.TryParse(value, CultureInfo.InvariantCulture,
            DateTimeStyles.None, out var parsed)
            ? DateTime.SpecifyKind(parsed, DateTimeKind.Local)
            : null;
    }
}
