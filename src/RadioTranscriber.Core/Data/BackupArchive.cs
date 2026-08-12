// ---------------------------------------------------------------------------
// BackupArchive.cs
//
// Exports and imports everything the user would be upset to lose, as a .zip.
//
// The size asymmetry drives the design. Transcripts are roughly 0.8 KB per
// call and irreplaceable; audio is roughly 13 KB per call and semi-disposable,
// since retention already deletes it on a schedule. A heavy year is therefore
// about 150 MB of transcripts against 2.5 GB of audio. Audio is opt-in, on the
// principle that a small backup someone actually takes beats a large one they
// keep putting off.
//
// Layout inside the archive:
//
//   manifest.json          what this is, when, and how much
//   transcriptions.db      consistent snapshot (see Database.SnapshotTo)
//   config/*.json          settings, alert keywords, radio codes
//   audio/*.mp3|wav        only when the user asked for it
// ---------------------------------------------------------------------------

using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace RadioTranscriber.Core.Data;

/// <param name="FormatVersion">Bumped if the layout changes, so a future
/// version can refuse or migrate an old archive rather than misread it.</param>
public sealed record BackupManifest(
    [property: JsonPropertyName("formatVersion")] int FormatVersion,
    [property: JsonPropertyName("createdAt")] DateTime CreatedAt,
    [property: JsonPropertyName("appVersion")] string AppVersion,
    [property: JsonPropertyName("transcriptionCount")] long TranscriptionCount,
    [property: JsonPropertyName("alertCount")] long AlertCount,
    [property: JsonPropertyName("audioFileCount")] int AudioFileCount,
    [property: JsonPropertyName("includesAudio")] bool IncludesAudio,
    [property: JsonPropertyName("earliest")] DateTime? Earliest,
    [property: JsonPropertyName("latest")] DateTime? Latest);

/// <param name="Skipped">Rows already present, when merging.</param>
public sealed record ImportResult(int TranscriptionsAdded, int Skipped, int AudioFilesRestored, BackupManifest Manifest);

public static class BackupArchive
{
    public const int CurrentFormatVersion = 1;

    private const string ManifestEntry = "manifest.json";
    private const string DatabaseEntry = "transcriptions.db";
    private const string ConfigPrefix = "config/";
    private const string AudioPrefix = "audio/";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    /// <param name="progress">Reports a description of the current step.</param>
    public static BackupManifest Export(
        Database database,
        string archivePath,
        string configFolder,
        string? audioFolder,
        bool includeAudio,
        string appVersion,
        IProgress<string>? progress = null)
    {
        var repository = new TranscriptionRepository(database);
        var totals = repository.GetTotals();

        // Snapshot to a temporary file first. Writing the database straight
        // into the zip is not possible: VACUUM INTO needs a real file path.
        var tempDb = Path.Combine(Path.GetTempPath(), $"rt-backup-{Guid.NewGuid():N}.db");

        try
        {
            progress?.Report("Taking a consistent snapshot of the database...");
            database.SnapshotTo(tempDb);

            var audioFiles = includeAudio && audioFolder is not null && Directory.Exists(audioFolder)
                ? new DirectoryInfo(audioFolder)
                    .EnumerateFiles("*", SearchOption.TopDirectoryOnly)
                    .Where(f => f.Extension.Equals(".mp3", StringComparison.OrdinalIgnoreCase)
                                || f.Extension.Equals(".wav", StringComparison.OrdinalIgnoreCase))
                    .ToList()
                : [];

            var manifest = new BackupManifest(
                CurrentFormatVersion,
                DateTime.Now,
                appVersion,
                totals.Transcriptions,
                totals.Alerts,
                audioFiles.Count,
                includeAudio,
                totals.Earliest,
                totals.Latest);

            var directory = Path.GetDirectoryName(Path.GetFullPath(archivePath));
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            if (File.Exists(archivePath)) File.Delete(archivePath);

            using var zip = ZipFile.Open(archivePath, ZipArchiveMode.Create);

            progress?.Report("Writing manifest...");
            WriteText(zip, ManifestEntry, JsonSerializer.Serialize(manifest, JsonOptions));

            progress?.Report("Adding database...");
            // The database is already compact after VACUUM; Optimal costs
            // little here and the file compresses well.
            zip.CreateEntryFromFile(tempDb, DatabaseEntry, CompressionLevel.Optimal);

            progress?.Report("Adding settings...");
            foreach (var name in new[] { "settings.json", "alerts_config.json", "radio_codes.json" })
            {
                var path = Path.Combine(configFolder, name);
                if (File.Exists(path)) zip.CreateEntryFromFile(path, ConfigPrefix + name, CompressionLevel.Optimal);
            }

            if (audioFiles.Count > 0)
            {
                var done = 0;
                foreach (var file in audioFiles)
                {
                    // MP3 is already compressed; asking for Optimal would burn
                    // CPU on thousands of files for almost no size saving.
                    zip.CreateEntryFromFile(file.FullName, AudioPrefix + file.Name, CompressionLevel.NoCompression);

                    if (++done % 100 == 0) progress?.Report($"Adding audio... {done:N0} of {audioFiles.Count:N0}");
                }
            }

            progress?.Report("Finishing...");
            return manifest;
        }
        finally
        {
            if (File.Exists(tempDb)) File.Delete(tempDb);
        }
    }

    /// <summary>
    /// Reads an archive's manifest without importing anything.
    /// </summary>
    /// <remarks>
    /// Lets the UI show what a file contains before the user commits to
    /// replacing their data with it.
    /// </remarks>
    public static BackupManifest? PeekManifest(string archivePath)
    {
        try
        {
            using var zip = ZipFile.OpenRead(archivePath);
            var entry = zip.GetEntry(ManifestEntry);
            if (entry is null) return null;

            using var reader = new StreamReader(entry.Open());
            return JsonSerializer.Deserialize<BackupManifest>(reader.ReadToEnd(), JsonOptions);
        }
        catch (Exception ex) when (ex is InvalidDataException or JsonException or IOException)
        {
            return null;
        }
    }

    /// <summary>Tables restored by a replace import, in dependency order.</summary>
    private static readonly string[] RestorableTables =
        ["alerts", "transcriptions", "talkgroups", "radios"];

    /// <param name="replace">True wipes existing data first; false merges.</param>
    public static ImportResult Import(
        Database database,
        string archivePath,
        string configFolder,
        string? audioFolder,
        bool replace,
        bool restoreConfig,
        IProgress<string>? progress = null)
    {
        var manifest = PeekManifest(archivePath)
                       ?? throw new InvalidDataException(
                           "This does not look like a Radio Transcriber backup: its manifest is missing.");

        if (manifest.FormatVersion > CurrentFormatVersion)
        {
            throw new InvalidDataException(
                $"This backup was made by a newer version of the app (format {manifest.FormatVersion}). " +
                "Update Radio Transcriber to restore it.");
        }

        var tempDb = Path.Combine(Path.GetTempPath(), $"rt-restore-{Guid.NewGuid():N}.db");

        try
        {
            using var zip = ZipFile.OpenRead(archivePath);

            var dbEntry = zip.GetEntry(DatabaseEntry)
                          ?? throw new InvalidDataException("This backup contains no database.");

            progress?.Report("Reading backup...");
            dbEntry.ExtractToFile(tempDb, overwrite: true);

            int added, skipped;

            if (replace)
            {
                progress?.Report("Replacing existing data...");
                database.ReplaceContentsFrom(tempDb, RestorableTables);

                added = (int)manifest.TranscriptionCount;
                skipped = 0;
            }
            else
            {
                progress?.Report("Merging with existing data...");
                added = database.MergeFrom(tempDb);
                skipped = (int)manifest.TranscriptionCount - added;
            }

            // --- Audio ----------------------------------------------------
            var restored = 0;
            if (audioFolder is not null)
            {
                var audioEntries = zip.Entries.Where(e => e.FullName.StartsWith(AudioPrefix, StringComparison.Ordinal)
                                                          && e.Length > 0).ToList();

                if (audioEntries.Count > 0)
                {
                    Directory.CreateDirectory(audioFolder);
                    progress?.Report($"Restoring {audioEntries.Count:N0} audio files...");

                    foreach (var entry in audioEntries)
                    {
                        var target = Path.Combine(audioFolder, Path.GetFileName(entry.FullName));

                        // Never overwrite audio already on disk: the local copy
                        // is at least as current as the archived one.
                        if (File.Exists(target)) continue;

                        entry.ExtractToFile(target);
                        restored++;
                    }
                }
            }

            // --- Configuration ---------------------------------------------
            if (restoreConfig)
            {
                progress?.Report("Restoring settings...");
                Directory.CreateDirectory(configFolder);

                foreach (var entry in zip.Entries.Where(e => e.FullName.StartsWith(ConfigPrefix, StringComparison.Ordinal)))
                {
                    var name = Path.GetFileName(entry.FullName);
                    if (string.IsNullOrEmpty(name)) continue;

                    entry.ExtractToFile(Path.Combine(configFolder, name), overwrite: true);
                }
            }

            return new ImportResult(added, skipped, restored, manifest);
        }
        finally
        {
            if (File.Exists(tempDb)) File.Delete(tempDb);
        }
    }

    private static void WriteText(ZipArchive zip, string entryName, string content)
    {
        var entry = zip.CreateEntry(entryName, CompressionLevel.Optimal);
        using var writer = new StreamWriter(entry.Open());
        writer.Write(content);
    }
}
