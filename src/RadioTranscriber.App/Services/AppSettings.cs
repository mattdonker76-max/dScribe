// ---------------------------------------------------------------------------
// AppSettings.cs
//
// User settings, stored as JSON next to the database in local app data.
//
// JSON rather than a settings table because these are read at startup and
// written rarely, and a plain file is something a user can inspect or fix by
// hand when support asks them to.
// ---------------------------------------------------------------------------

using System.Text.Json;
using System.Text.Json.Serialization;
using RadioTranscriber.Core.Data;
using RadioTranscriber.Core.Models;

namespace RadioTranscriber.App.Services;

public sealed class AppSettings
{
    [JsonPropertyName("recordingsFolder")]
    public string RecordingsFolder { get; set; } = "";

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

    public static string SettingsPath =>
        Path.Combine(Path.GetDirectoryName(Database.DefaultPath)!, "settings.json");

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
                if (loaded is not null) return loaded;
            }
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            // Fall through to defaults.
        }

        return new AppSettings();
    }

    public void Save()
    {
        var directory = Path.GetDirectoryName(SettingsPath);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

        File.WriteAllText(SettingsPath, JsonSerializer.Serialize(this, JsonOptions));
    }
}
