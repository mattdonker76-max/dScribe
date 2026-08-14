// ---------------------------------------------------------------------------
// AppSettings.cs
//
// User settings, stored as JSON next to the database in local app data.
//
// JSON rather than a settings table because these are read at startup and
// written rarely, and a plain file is something a user can inspect or fix by
// hand when support asks them to.
// ---------------------------------------------------------------------------

using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using RadioTranscriber.Core.Data;
using RadioTranscriber.Core.Models;
using RadioTranscriber.Core.Recordings;

namespace RadioTranscriber.App.Services;

public sealed class AppSettings
{
    /// <summary>
    /// Root holding Live, Transcribed, Failed and Daily Digest.
    /// </summary>
    [JsonPropertyName("recordingsRoot")]
    public string RecordingsRoot { get; set; } = "";

    /// <summary>
    /// The pre-restructure single-folder setting, kept only so an existing
    /// settings file still parses. Migrated to <see cref="RecordingsRoot"/> on
    /// load and then ignored.
    /// </summary>
    [JsonPropertyName("recordingsFolder")]
    public string LegacyRecordingsFolder { get; set; } = "";

    /// <summary>Move failures to Failed, rather than leaving them in Live.</summary>
    [JsonPropertyName("useFailedFolder")]
    public bool UseFailedFolder { get; set; } = true;

    // Computed properties are all ignored: they are derived from the stored
    // values, must never be written to the file, and an accidental name
    // collision with a stored property is a hard startup failure.

    [JsonIgnore]
    public string EffectiveRecordingsRoot =>
        string.IsNullOrWhiteSpace(RecordingsRoot) ? RecordingFolders.DefaultRoot : RecordingsRoot;

    [JsonIgnore]
    public RecordingFolders Folders => new(EffectiveRecordingsRoot);

    /// <summary>Catalog id, or a full path to any ggml .bin file.</summary>
    [JsonPropertyName("modelId")]
    public string ModelId { get; set; } = "large-v3-turbo";

    /// <summary>
    /// Where model files live. Empty means the default under local app data.
    /// </summary>
    /// <remarks>
    /// Configurable because models run to gigabytes and users reasonably keep
    /// them on a different drive -- or already have them somewhere from a
    /// previous install. Forcing a re-download of several gigabytes because
    /// the app only looks in one folder would be a poor first impression.
    /// </remarks>
    [JsonPropertyName("modelFolder")]
    public string ModelFolder { get; set; } = "";

    /// <summary>The model folder to actually use.</summary>
    [JsonIgnore]
    public string EffectiveModelFolder =>
        string.IsNullOrWhiteSpace(ModelFolder) ? ModelManager.DefaultModelFolder : ModelFolder;

    /// <summary>Transcribe files already present when monitoring starts.</summary>
    [JsonPropertyName("processExistingOnStart")]
    public bool ProcessExistingOnStart { get; set; }

    /// <summary>0 = delete audio immediately after transcribing.</summary>
    [JsonPropertyName("audioRetentionDays")]
    public int AudioRetentionDays { get; set; }

    [JsonPropertyName("alertSoundEnabled")]
    public bool AlertSoundEnabled { get; set; } = true;

    /// <summary>Show a Windows toast for high-priority alerts.</summary>
    [JsonPropertyName("alertNotificationsEnabled")]
    public bool AlertNotificationsEnabled { get; set; } = true;

    /// <summary>Closing the window hides it to the tray instead of exiting.</summary>
    [JsonPropertyName("minimizeToTray")]
    public bool MinimizeToTray { get; set; } = true;

    /// <summary>
    /// Where the window was last time, so it reopens on the same display.
    /// Null until the app has been closed once.
    /// </summary>
    /// <remarks>
    /// Never trusted directly -- see <see cref="WindowPlacement"/>, which
    /// checks the remembered position still lands on a display that exists
    /// before using it. Restoring it blindly makes the app open invisible when
    /// a monitor has been unplugged.
    /// </remarks>
    [JsonPropertyName("windowBounds")]
    public WindowBounds? WindowBounds { get; set; }

    /// <summary>
    /// Begin monitoring as soon as the app launches.
    /// </summary>
    /// <remarks>
    /// Off by default. A first run should not start loading a multi-gigabyte
    /// model and transcribing before the user has chosen a folder or a model.
    /// Anyone running this continuously will turn it on, and it pairs with
    /// "start with Windows" so a reboot does not silently stop transcription.
    /// </remarks>
    [JsonPropertyName("autoStartMonitoring")]
    public bool AutoStartMonitoring { get; set; }

    /// <summary>Write a digest of the previous day's traffic each morning.</summary>
    [JsonPropertyName("dailyDigestEnabled")]
    public bool DailyDigestEnabled { get; set; }

    /// <summary>
    /// When to write it, as "HH:mm". Stored as text so the settings file stays
    /// hand-editable; TimeSpan serialises as an unhelpful duration otherwise.
    /// </summary>
    [JsonPropertyName("dailyDigestTime")]
    public string DailyDigestTimeText { get; set; } = "06:00";

    /// <summary>
    /// Parsed digest time, defaulting to 06:00 if the text is unusable.
    /// </summary>
    /// <remarks>
    /// JsonIgnore is required, not tidiness. Without it this property serialises
    /// as "DailyDigestTime", which collides case-insensitively with the
    /// "dailyDigestTime" of the backing text property, and System.Text.Json
    /// throws on the very first Load -- which is exactly how it crashed the app
    /// on startup.
    /// </remarks>
    [JsonIgnore]
    public TimeSpan DailyDigestTime =>
        TimeSpan.TryParse(DailyDigestTimeText, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : TimeSpan.FromHours(6);

    /// <summary>
    /// Retention rule. Days is predictable in time, size is predictable in
    /// disk; users want one or the other, not a combination they must reason
    /// about.
    /// </summary>
    [JsonPropertyName("retentionMode")]
    public string RetentionMode { get; set; } = "days";

    /// <summary>Cap in gigabytes, when retention is size-based.</summary>
    [JsonPropertyName("audioRetentionGigabytes")]
    public double AudioRetentionGigabytes { get; set; } = 20;

    /// <summary>Write a backup archive on a schedule.</summary>
    [JsonPropertyName("autoBackupEnabled")]
    public bool AutoBackupEnabled { get; set; }

    /// <summary>Days between automatic backups.</summary>
    [JsonPropertyName("autoBackupIntervalDays")]
    public int AutoBackupIntervalDays { get; set; } = 7;

    /// <summary>
    /// How many automatic backups to keep before deleting the oldest.
    /// </summary>
    /// <remarks>
    /// Kept deliberately small. Backups without a cap are how a "helpful"
    /// feature quietly fills a disk, and older archives lose value fast when
    /// each one already contains the full history.
    /// </remarks>
    [JsonPropertyName("autoBackupKeep")]
    public int AutoBackupKeep { get; set; } = 5;

    /// <summary>Include audio in automatic backups.</summary>
    /// <remarks>
    /// Off by default: audio is roughly sixteen times the size of the
    /// transcripts, and a scheduled job is exactly where that cost compounds
    /// unnoticed.
    /// </remarks>
    [JsonPropertyName("autoBackupIncludeAudio")]
    public bool AutoBackupIncludeAudio { get; set; }

    /// <summary>Where automatic backups are written.</summary>
    [JsonIgnore]
    public string BackupFolder => Path.Combine(EffectiveRecordingsRoot, "Backups");

    /// <summary>The folder holding settings, keywords and radio codes.</summary>
    [JsonIgnore]
    public string ConfigFolder => Path.GetDirectoryName(Database.DefaultPath)!;

    public static string SettingsPath =>
        Path.Combine(Path.GetDirectoryName(Database.DefaultPath)!, "settings.json");

    [JsonIgnore]
    public string AlertsConfigPath =>
        Path.Combine(Path.GetDirectoryName(Database.DefaultPath)!, "alerts_config.json");

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    /// <summary>
    /// Loads settings, falling back to defaults.
    /// </summary>
    /// <remarks>
    /// Never throws. A corrupt settings file must not stop the app starting --
    /// the user would have no way to fix it from inside the app if it did.
    /// </remarks>
    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                var json = File.ReadAllText(SettingsPath);
                var loaded = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
                if (loaded is not null)
                {
                    loaded.MigrateLegacyFolder();
                    return loaded;
                }
            }
        }
        catch (Exception)
        {
            // Deliberately catches everything. This method is documented as
            // never throwing, and it is called during startup before any window
            // exists -- anything escaping here takes the whole app down with no
            // UI to explain why, which is precisely what a JSON property-name
            // collision did.
            //
            // Falling back to defaults is always safe: the file is re-read on
            // every Load, so a user who fixes it does not have to restart.
        }

        return new AppSettings();
    }

    /// <summary>
    /// Moves an old single-folder setting to the new root.
    /// </summary>
    /// <remarks>
    /// The old setting pointed at the folder the recorder wrote to, which is
    /// now the Live subfolder. Its PARENT therefore becomes the root, so an
    /// existing user's audio stays where it is rather than the app silently
    /// starting to watch somewhere else.
    ///
    /// If the old path was already named "Live", its parent is exactly right.
    /// Otherwise the old folder itself becomes the root and Live is created
    /// inside it, which keeps everything under one place the user chose.
    /// </remarks>
    private void MigrateLegacyFolder()
    {
        if (!string.IsNullOrWhiteSpace(RecordingsRoot)) return;
        if (string.IsNullOrWhiteSpace(LegacyRecordingsFolder)) return;

        var old = LegacyRecordingsFolder.TrimEnd(Path.DirectorySeparatorChar);

        RecordingsRoot = string.Equals(
            Path.GetFileName(old), RecordingFolders.LiveName, StringComparison.OrdinalIgnoreCase)
            ? Path.GetDirectoryName(old) ?? RecordingFolders.DefaultRoot
            : old;

        LegacyRecordingsFolder = "";
    }

    public void Save()
    {
        var directory = Path.GetDirectoryName(SettingsPath);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

        File.WriteAllText(SettingsPath, JsonSerializer.Serialize(this, JsonOptions));
    }
}

/// <summary>
/// A remembered window rectangle, in physical pixels, plus the display scaling
/// it was captured at.
/// </summary>
/// <remarks>
/// The DPI is stored because the size is meaningless without it. 2250x1425 is
/// a comfortable window on a 150% display and an oversized one on a 100%
/// display, so restoring the number without knowing what it was measured
/// against produces a window of the wrong size on any other monitor.
/// </remarks>
public sealed class WindowBounds
{
    [JsonPropertyName("x")]
    public int X { get; set; }

    [JsonPropertyName("y")]
    public int Y { get; set; }

    [JsonPropertyName("width")]
    public int Width { get; set; }

    [JsonPropertyName("height")]
    public int Height { get; set; }

    /// <summary>
    /// Whether it was maximised. Stored separately from the rectangle, which
    /// always holds the restored-down size -- otherwise un-maximising a
    /// reopened window would snap it to full screen dimensions.
    /// </summary>
    [JsonPropertyName("maximized")]
    public bool Maximized { get; set; }

    /// <summary>Effective DPI of the display it was captured on. 0 if unknown.</summary>
    [JsonPropertyName("dpi")]
    public uint Dpi { get; set; }
}
