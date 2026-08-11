// ---------------------------------------------------------------------------
// ModelManager.cs
//
// Ties the catalog, the downloader and the files on disk together, and answers
// the one question the rest of the app actually asks: "given what the user
// chose, which file do I hand to Whisper?"
//
// The key design rule is that a model reference is a STRING -- either a catalog
// id like "large-v3-turbo", or an absolute path to any .bin file. It is never
// an enum. An enum would need a code change and a new release every time a
// model came out, which is exactly what this design exists to avoid.
// ---------------------------------------------------------------------------

using System.Buffers.Binary;

namespace RadioTranscriber.EngineProto.Models;

/// <summary>
/// What we can tell about a model file by reading its header.
/// </summary>
/// <param name="IsValid">False if this isn't a ggml model at all.</param>
/// <param name="VocabularySize">Vocabulary size from the header. Identifies the model family.</param>
/// <param name="IsMultilingual">False for the English-only ".en" models.</param>
/// <param name="Description">Human-readable summary of the above.</param>
public sealed record ModelFileInfo(
    bool IsValid,
    int VocabularySize,
    bool IsMultilingual,
    string Description);

/// <summary>Raised when a model reference can't be turned into a usable file.</summary>
public sealed class ModelNotAvailableException(string message) : Exception(message);

/// <param name="Info">Catalog entry, or null for a user-supplied file not in the catalog.</param>
public sealed record InstalledModel(string Id, string DisplayName, string Path, long SizeBytes, ModelInfo? Info);

public sealed class ModelManager(ModelCatalog catalog, ModelDownloader downloader, string modelFolder)
{
    /// <summary>
    /// Every ggml model file starts with these four bytes. Read as a
    /// little-endian 32-bit integer this is 0x67676D6C; on disk it appears as
    /// the ASCII characters "lmgg". Verified against all four catalog models.
    /// </summary>
    private const uint GgmlMagic = 0x67676D6C;

    // Vocabulary sizes, which sit immediately after the magic number and
    // identify the model family. Confirmed by reading the real files.
    private const int VocabEnglishOnly = 51864;
    private const int VocabMultilingual = 51865;   // v1 and v2
    private const int VocabMultilingualV3 = 51866; // v3, including turbo

    public ModelCatalog Catalog { get; } = catalog;
    public string ModelFolder { get; } = modelFolder;

    /// <summary>
    /// Where models live: under the user's local app data.
    /// </summary>
    /// <remarks>
    /// This matters for MSIX packaging in Phase 5. An MSIX app's install
    /// directory is READ-ONLY, so models cannot be written next to the .exe and
    /// cannot be bundled into the package either -- nobody wants a 3 GB
    /// installer. They have to be downloaded to app data on first run.
    /// </remarks>
    public static string DefaultModelFolder =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "RadioTranscriber",
            "Models");

    /// <summary>
    /// Turns a user's choice into a model file that is present and valid.
    ///
    /// Accepts either a catalog id or a path to any .bin file. The path case is
    /// the real future-proofing: the day a Whisper v4 appears, a user can
    /// download it and point the app straight at it, with no update from us.
    /// </summary>
    /// <param name="reference">A catalog id, or an absolute path to a .bin file.</param>
    /// <param name="autoDownload">If true, fetch a known catalog model that isn't installed yet.</param>
    public async Task<string> ResolveAsync(
        string reference,
        bool autoDownload = false,
        IProgress<DownloadProgress>? progress = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(reference))
            throw new ModelNotAvailableException("No model was specified.");

        // Case 1: a path to a file on disk. Checked first so that a file named
        // the same as a catalog id still resolves to the actual file.
        if (File.Exists(reference))
        {
            ValidateOrThrow(reference);
            return Path.GetFullPath(reference);
        }

        // Case 2: a catalog id.
        var info = Catalog.FindById(reference);
        if (info is null)
        {
            // Distinguish "you gave me a path that doesn't exist" from "that id
            // isn't in the catalog" -- they need different fixes.
            if (LooksLikeAPath(reference))
                throw new ModelNotAvailableException($"Model file not found: {reference}");

            var known = string.Join(", ", Catalog.Models.Select(m => m.Id));
            throw new ModelNotAvailableException(
                $"Unknown model '{reference}'. Known models: {known}. " +
                "You can also pass the full path to any ggml .bin file.");
        }

        var installedPath = Path.Combine(ModelFolder, info.FileName);
        if (File.Exists(installedPath))
        {
            ValidateOrThrow(installedPath);
            return installedPath;
        }

        if (!autoDownload)
            throw new ModelNotAvailableException(
                $"{info.DisplayName} is not installed ({info.SizeDisplay}). " +
                $"Download it first, or re-run allowing downloads.");

        var downloaded = await downloader.DownloadAsync(info, ModelFolder, progress, ct);
        ValidateOrThrow(downloaded);
        return downloaded;
    }

    /// <summary>
    /// Lists every model present in the model folder, including files that
    /// aren't in the catalog -- a user's own v4 download should still appear.
    /// </summary>
    public IReadOnlyList<InstalledModel> ListInstalled()
    {
        if (!Directory.Exists(ModelFolder)) return [];

        var installed = new List<InstalledModel>();

        foreach (var file in Directory.EnumerateFiles(ModelFolder, "*.bin"))
        {
            var name = Path.GetFileName(file);
            var info = Catalog.Models.FirstOrDefault(m =>
                string.Equals(m.FileName, name, StringComparison.OrdinalIgnoreCase));

            installed.Add(new InstalledModel(
                Id: info?.Id ?? name,
                DisplayName: info?.DisplayName ?? name,
                Path: file,
                SizeBytes: new FileInfo(file).Length,
                Info: info));
        }

        return installed.OrderBy(m => m.DisplayName, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>
    /// Reads a model file's header to check it is what it claims to be.
    ///
    /// This is cheap -- eight bytes -- and it converts two nasty failure modes
    /// into clear messages: a truncated or corrupt download, and a user picking
    /// entirely the wrong file. Without it, both surface as an unexplained
    /// crash inside the native library.
    /// </summary>
    public static ModelFileInfo Inspect(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);

            Span<byte> header = stackalloc byte[8];
            if (stream.Read(header) < 8)
                return new ModelFileInfo(false, 0, false, "File is too small to be a Whisper model.");

            var magic = BinaryPrimitives.ReadUInt32LittleEndian(header[..4]);
            if (magic != GgmlMagic)
                return new ModelFileInfo(false, 0, false,
                    "Not a Whisper model file. Expected a ggml-format .bin file.");

            var vocab = BinaryPrimitives.ReadInt32LittleEndian(header[4..8]);

            var multilingual = vocab != VocabEnglishOnly;
            var description = vocab switch
            {
                VocabEnglishOnly => "English-only Whisper model",
                VocabMultilingual => "Multilingual Whisper model (v1/v2 family)",
                VocabMultilingualV3 => "Multilingual Whisper model (v3 family)",

                // An unrecognised vocabulary size is not an error. A future
                // model may well use a new one, and refusing to load it would
                // defeat the whole point of this design. Note it and continue.
                _ => $"Whisper model with an unrecognised vocabulary size ({vocab})",
            };

            return new ModelFileInfo(true, vocab, multilingual, description);
        }
        catch (IOException ex)
        {
            return new ModelFileInfo(false, 0, false, $"Could not read the file: {ex.Message}");
        }
    }

    /// <summary>
    /// Validates a file, throwing a message a user could act on.
    /// </summary>
    private static void ValidateOrThrow(string path)
    {
        var info = Inspect(path);
        if (info.IsValid) return;

        throw new ModelNotAvailableException(
            $"{Path.GetFileName(path)} could not be used: {info.Description}");
    }

    /// <summary>
    /// Wraps a model-load failure in an explanation the user can act on.
    ///
    /// This is the honest answer to the limit of this design. A new model file
    /// format alone is fine, but a genuinely new ARCHITECTURE can need a newer
    /// whisper.cpp than the one bundled in this app -- large-v3-turbo needed
    /// exactly that when it launched. We cannot prevent that. What we can do is
    /// say so plainly instead of showing a native crash, and point at the fix.
    /// </summary>
    public static Exception ExplainLoadFailure(string modelPath, Exception inner)
    {
        var info = Inspect(modelPath);

        // Careful with the wording here. A load failure has two plausible
        // causes and blaming the wrong one sends the user chasing a fix that
        // cannot work. The GPU case is normally caught earlier by
        // SystemCapabilities.Check(), but it is still named here so this
        // message is never actively misleading on its own.
        var message = info.IsValid
            ? $"'{Path.GetFileName(modelPath)}' is a valid Whisper model file, but it could not be " +
              "loaded. Either it needs a newer transcription engine than this release contains " +
              "(check for an app update), or there is a problem with the graphics driver. " +
              "Run with --check-system to tell which."
            : $"'{Path.GetFileName(modelPath)}' could not be loaded: {info.Description}";

        return new ModelNotAvailableException(message + $" (Details: {inner.Message})");
    }

    private static bool LooksLikeAPath(string reference) =>
        reference.Contains(Path.DirectorySeparatorChar)
        || reference.Contains(Path.AltDirectorySeparatorChar)
        || reference.EndsWith(".bin", StringComparison.OrdinalIgnoreCase);
}
