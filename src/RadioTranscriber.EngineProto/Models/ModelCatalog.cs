// ---------------------------------------------------------------------------
// ModelCatalog.cs
//
// The list of Whisper models the app knows how to offer.
//
// The whole point of this file is that adding a model is DATA, not code. When
// a Whisper v4 appears, a new entry in a JSON file makes it available -- no
// recompile, no app update. Users can also point the app at any .bin file on
// disk that isn't in the catalog at all (see ModelManager.ResolveAsync).
// ---------------------------------------------------------------------------

using System.Text.Json;
using System.Text.Json.Serialization;

namespace RadioTranscriber.EngineProto.Models;

/// <summary>
/// One downloadable model.
/// </summary>
/// <param name="Id">Stable identifier. This is what gets stored in settings --
/// never a numbered enum, which would need a code change per model.</param>
/// <param name="DisplayName">What the user sees.</param>
/// <param name="FileName">Name on disk once downloaded.</param>
/// <param name="Url">Where to fetch it from.</param>
/// <param name="SizeBytes">Expected size, used for progress and a sanity check.</param>
/// <param name="Sha256">Expected hash. A 3 GB download over a flaky connection
/// can complete and still be corrupt; without this the failure shows up as an
/// incomprehensible native crash much later.</param>
/// <param name="Summary">One line explaining who this model is for.</param>
/// <param name="Recommended">Marks the default choice for a new install.</param>
/// <param name="MinEngineVersion">Minimum Whisper.net version known to load this
/// model. A genuinely new architecture can need a newer whisper.cpp than the one
/// bundled in the app, and this lets us say so clearly instead of crashing.</param>
public sealed record ModelInfo(
    string Id,
    string DisplayName,
    string FileName,
    string Url,
    long SizeBytes,
    string Sha256,
    string Summary,
    bool Recommended = false,
    string MinEngineVersion = "1.9.1")
{
    /// <summary>Human-readable size, e.g. "1.5 GB".</summary>
    public string SizeDisplay => SizeBytes switch
    {
        >= 1024L * 1024 * 1024 => $"{SizeBytes / (1024.0 * 1024 * 1024):F1} GB",
        >= 1024L * 1024 => $"{SizeBytes / (1024.0 * 1024):F0} MB",
        _ => $"{SizeBytes / 1024.0:F0} KB",
    };
}

/// <summary>
/// A set of <see cref="ModelInfo"/> entries, loadable from JSON.
/// </summary>
public sealed class ModelCatalog
{
    /// <summary>
    /// Bumped whenever the shape of the catalog file changes, so a future
    /// version can migrate or reject an old file rather than misread it.
    /// </summary>
    [JsonPropertyName("catalogVersion")]
    public int CatalogVersion { get; init; } = 1;

    [JsonPropertyName("models")]
    public List<ModelInfo> Models { get; init; } = [];

    public ModelInfo? FindById(string id) =>
        Models.FirstOrDefault(m => string.Equals(m.Id, id, StringComparison.OrdinalIgnoreCase));

    public ModelInfo? Recommended =>
        Models.FirstOrDefault(m => m.Recommended) ?? Models.FirstOrDefault();

    // JsonSerializerOptions is expensive to build, so it's created once and
    // reused. WriteIndented keeps the file readable if someone edits it by hand.
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    /// <summary>
    /// The catalog compiled into the app. Used on first run, and as the
    /// fallback whenever a downloaded or user-edited catalog can't be read.
    ///
    /// Sizes and hashes below were taken from Hugging Face's LFS metadata,
    /// which is the authoritative source, and verified against local downloads.
    ///
    /// Note that "small" is deliberately absent. It benchmarked fastest by a
    /// wide margin but transcribed "El Paso County" as "Mail Paso County" and
    /// rendered street numbers digit-by-digit, which breaks address search.
    /// Offering it would invite users to pick it on speed and quietly get worse
    /// results in a product they paid for.
    /// </summary>
    public static ModelCatalog BuiltIn { get; } = new()
    {
        CatalogVersion = 1,
        Models =
        [
            new ModelInfo(
                Id: "large-v3-turbo",
                DisplayName: "Large v3 Turbo",
                FileName: "ggml-large-v3-turbo.bin",
                Url: "https://huggingface.co/ggerganov/whisper.cpp/resolve/main/ggml-large-v3-turbo.bin",
                SizeBytes: 1_624_555_275,
                Sha256: "1fc70f774d38eb169993ac391eea357ef47c88757ef72ee5943879b7e8e2bc69",
                Summary: "Best balance of speed and accuracy. Recommended for most machines.",
                Recommended: true),

            new ModelInfo(
                Id: "large-v3-turbo-q8",
                DisplayName: "Large v3 Turbo (compressed, 8-bit)",
                FileName: "ggml-large-v3-turbo-q8_0.bin",
                Url: "https://huggingface.co/ggerganov/whisper.cpp/resolve/main/ggml-large-v3-turbo-q8_0.bin",
                SizeBytes: 874_188_075,
                Sha256: "317eb69c11673c9de1e1f0d459b253999804ec71ac4c23c17ecf5fbe24e259a1",
                Summary: "Nearly half the size of Turbo. Matched full Turbo on 22 of 25 test clips. Good for limited disk or memory."),

            new ModelInfo(
                Id: "large-v3-turbo-q5",
                DisplayName: "Large v3 Turbo (compressed, 5-bit)",
                FileName: "ggml-large-v3-turbo-q5_0.bin",
                Url: "https://huggingface.co/ggerganov/whisper.cpp/resolve/main/ggml-large-v3-turbo-q5_0.bin",
                SizeBytes: 574_041_195,
                Sha256: "394221709cd5ad1f40c46e6031ca61bce88931e6e088c188294c6d5a55ffa7e2",
                Summary: "Smallest option, but measurably less accurate: matched full Turbo on only 14 of 25 test clips " +
                         "and split a street name ('Care Free Circle' for 'Carefree Circle'), which harms address search. " +
                         "Choose 8-bit unless disk space is genuinely tight."),

            new ModelInfo(
                Id: "large-v3",
                DisplayName: "Large v3",
                FileName: "ggml-large-v3.bin",
                Url: "https://huggingface.co/ggerganov/whisper.cpp/resolve/main/ggml-large-v3.bin",
                SizeBytes: 3_095_033_483,
                Sha256: "64d182b440b98d5203c4f9bd541544d84c605196c4f7b845dfa11fb23594d1e2",
                Summary: "The full original model. Slower than Turbo with no measurable accuracy gain on radio traffic."),
        ],
    };

    /// <summary>
    /// Loads a catalog from disk, falling back to <see cref="BuiltIn"/>.
    ///
    /// A corrupt or hand-edited catalog must never stop the app starting, so
    /// any failure here degrades to the built-in list rather than throwing.
    /// </summary>
    public static async Task<ModelCatalog> LoadAsync(string path, CancellationToken ct = default)
    {
        if (!File.Exists(path)) return BuiltIn;

        try
        {
            await using var stream = File.OpenRead(path);
            var loaded = await JsonSerializer.DeserializeAsync<ModelCatalog>(stream, JsonOptions, ct);

            // An empty catalog is as useless as a missing one.
            if (loaded is null || loaded.Models.Count == 0) return BuiltIn;

            return loaded;
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            return BuiltIn;
        }
    }

    public async Task SaveAsync(string path, CancellationToken ct = default)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

        await using var stream = File.Create(path);
        await JsonSerializer.SerializeAsync(stream, this, JsonOptions, ct);
    }

    /// <summary>
    /// Fetches an updated catalog from a URL, so models released after this app
    /// version can appear in the picker without shipping an update.
    ///
    /// This is deliberately something the caller triggers explicitly -- a
    /// "Check for new models" button -- and never a background poll. All
    /// processing in this app stays local and the user should not be making
    /// unexpected network requests.
    /// </summary>
    public static async Task<ModelCatalog> FetchAsync(HttpClient http, string url, CancellationToken ct = default)
    {
        var json = await http.GetStringAsync(url, ct);
        var fetched = JsonSerializer.Deserialize<ModelCatalog>(json, JsonOptions)
                      ?? throw new InvalidDataException("Catalog was empty.");

        if (fetched.Models.Count == 0)
            throw new InvalidDataException("Catalog contained no models.");

        // Refuse a catalog written for a newer app. Reading it with today's
        // rules could silently misinterpret fields that have changed meaning.
        if (fetched.CatalogVersion > BuiltIn.CatalogVersion)
            throw new InvalidDataException(
                $"Catalog version {fetched.CatalogVersion} is newer than this app understands " +
                $"({BuiltIn.CatalogVersion}). Update the app to use it.");

        return fetched;
    }
}
