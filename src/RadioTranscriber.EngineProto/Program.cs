// ---------------------------------------------------------------------------
// Program.cs -- Phase 1 engine prototype.
//
// Runs the full pipeline (decode -> trim silence -> normalize -> transcribe)
// over a batch of real recordings and reports how long each stage took, and
// provides the model management commands (list / download).
//
// The question the benchmark exists to answer is whether the Arc 140V can
// transcribe radio traffic comfortably faster than real time. Everything is
// reported in "xRT" (times real time): audio seconds divided by processing
// seconds. 1.0x means it exactly keeps up with the radio; 10x means ten
// minutes of traffic transcribes in one minute.
//
// C# note: this file uses "top-level statements". The executable code below
// sits directly in the file with no Main method or enclosing class -- the
// compiler generates those. It reads much like a Python script. The one rule
// that matters is that the statements must come before any type declarations,
// which is why the helper functions and classes are all at the bottom.
// ---------------------------------------------------------------------------

using System.Diagnostics;
using System.Globalization;
using System.Text;
using RadioTranscriber.Core;
using RadioTranscriber.EngineProto;
using RadioTranscriber.Core.Alerts;
using RadioTranscriber.Core.Data;
using RadioTranscriber.Core.Models;

// "args" is provided automatically by top-level statements: the command line
// arguments, same as Python's sys.argv[1:].
var options = CliOptions.Parse(args);
if (options is null) return 1;   // Parse already printed the reason why.

// --- Model services ---------------------------------------------------------
// These are constructed the same way the WinUI app will construct them in
// Phase 4. Nothing below this point knows where a model came from.

using var http = new HttpClient
{
    // Model downloads run to gigabytes and can legitimately take many minutes.
    // The default 100-second timeout would abort them, so cancellation is
    // handled through the CancellationToken instead.
    Timeout = Timeout.InfiniteTimeSpan,
};

var modelFolder = options.ModelFolder ?? ModelManager.DefaultModelFolder;

// A catalog file in the model folder overrides the built-in list, which is how
// new models can appear without shipping a new build of the app.
var catalog = await ModelCatalog.LoadAsync(Path.Combine(modelFolder, "models.json"));
var modelManager = new ModelManager(catalog, new ModelDownloader(http), modelFolder);

// Ctrl+C should cancel a download cleanly, leaving the partial file for resume,
// rather than killing the process mid-write.
using var cancellation = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;              // stop the runtime killing us immediately
    cancellation.Cancel();
};

// --- Commands that don't run the benchmark ---------------------------------

if (options.CheckSystem)
{
    var report = SystemCapabilities.Check();
    SystemCapabilities.PrintReport(report, modelFolder);
    ModelCommands.List(modelManager);
    return report.MeetsRequirements ? 0 : 1;
}

if (options.ParseCheck is not null)
{
    return RecordingCommands.ParseCheck(options.ParseCheck);
}

// --- Database commands ------------------------------------------------------
// These need no model and no GPU, so they run before either is touched.

if (options.Import)
{
    return DataCommands.Import(options.DbPath, options.TalkgroupsFile, options.RadiosFile, options.ImportHistory);
}

if (options.Stats)
{
    return DataCommands.Stats(options.DbPath, options.Count);
}

if (options.SearchQuery is not null)
{
    return DataCommands.Search(options.DbPath, options.SearchQuery, options.Count);
}

if (options.ListModels)
{
    ModelCommands.List(modelManager);
    return 0;
}

if (options.DownloadModel is not null)
{
    return await ModelCommands.DownloadAsync(modelManager, options.DownloadModel, cancellation.Token);
}

// --- Benchmark --------------------------------------------------------------

if (options.ModelReference is null || options.Input is null)
{
    Console.Error.WriteLine("--model and --input are both required to run the benchmark.");
    CliOptions.PrintUsage();
    return 1;
}

// Turn whatever the user asked for -- a catalog id or a path to any .bin -- into
// a real file. This is the only place that mapping happens.
string modelPath;
try
{
    modelPath = await modelManager.ResolveAsync(
        options.ModelReference,
        options.AllowDownload,
        null,
        cancellation.Token);
}
catch (ModelNotAvailableException ex)
{
    Console.Error.WriteLine(ex.Message);
    return 1;
}

// Only the benchmark needs a list of clips up front. Watch mode starts on an
// empty folder by design -- that is the normal case, since it is waiting for
// recordings that have not happened yet.
var clips = new List<FileInfo>();
if (!options.Watch)
{
    clips = ResolveClips(options.Input, options.Count, options.MinKilobytes);
    if (clips.Count == 0)
    {
        Console.Error.WriteLine($"No .wav or .mp3 files matched under: {options.Input}");
        return 1;
    }
}

// This app is GPU-only. Check before loading a model, so a machine without a
// usable GPU gets an accurate explanation rather than a native failure that we
// would otherwise misattribute to the model file.
//
// The CPU backend is still reachable with --backend cpu, but purely as a
// development and benchmarking tool. It is not a supported way to run the app.
if (options.Backend == Backend.Vulkan)
{
    var systemCheck = SystemCapabilities.Check();
    if (!systemCheck.MeetsRequirements)
    {
        Console.Error.WriteLine();
        Console.Error.WriteLine($"Cannot start: {systemCheck.Explanation}");
        Console.Error.WriteLine();
        Console.Error.WriteLine("Run with --check-system for a full diagnostic report.");
        return 1;
    }
}

// Must happen before the engine is constructed -- see SelectBackend's comments.
TranscriptionEngine.SelectBackend(options.Backend);

Console.WriteLine("=========================================================");
Console.WriteLine(" Radio Transcriber - engine prototype benchmark");
Console.WriteLine("=========================================================");
Console.WriteLine($" Model     : {Path.GetFileName(modelPath)}");
Console.WriteLine($" Backend   : {options.Backend} (requested)");
Console.WriteLine($" Threads   : {options.Threads}");
Console.WriteLine($" Clips     : {clips.Count}");
Console.WriteLine();

TranscriptionEngine engine;
try
{
    engine = new TranscriptionEngine(modelPath, options.Threads);
}
catch (ModelNotAvailableException ex)
{
    // This is where "the model needs a newer engine" surfaces as a sentence a
    // user can act on, rather than as a native crash.
    Console.Error.WriteLine(ex.Message);
    return 1;
}

using (engine)
{
    // --- Live monitoring mode -----------------------------------------------
    if (options.Watch)
    {
        var alertRules = await AlertRules.LoadAsync(
            options.AlertsConfig ?? Path.Combine(modelFolder, "alerts_config.json"),
            cancellation.Token);

        Console.WriteLine($" Loaded    : {engine.LoadedLibrary?.ToString() ?? "unknown"}");
        Console.WriteLine($" Model load: {engine.ModelLoadTime.TotalSeconds:F2} s");

        // The database is opened here and disposed when watching ends, so the
        // write-ahead log is checkpointed into the main file on a clean exit.
        using var database = options.NoSave ? null : Database.Open(options.DbPath);
        var repository = database is null ? null : new TranscriptionRepository(database);

        return await WatchCommand.RunAsync(
            options.Input,
            engine,
            alertRules,
            options.ProcessExisting,
            repository,
            cancellation.Token);
    }

    // Report what actually loaded, not what we asked for. If a GPU run does not
    // print "Vulkan" here, every number below it is a CPU number and the whole
    // comparison is worthless.
    Console.WriteLine($" Loaded    : {engine.LoadedLibrary?.ToString() ?? "unknown"}");
    Console.WriteLine($" Model load: {engine.ModelLoadTime.TotalSeconds:F2} s");
    Console.WriteLine();

    // The very first inference pays one-off costs: compiling GPU shaders,
    // allocating buffers, warming caches. That cost is real, but it is paid once
    // per app start rather than once per clip, so measuring it separately keeps
    // it from being smeared across the per-clip results and making them look
    // worse than steady-state performance actually is.
    Console.WriteLine("Warming up (first inference pays one-off setup costs)...");
    var warmupDecode = AudioPipeline.Decode(clips[0].FullName);
    var warmupSamples = AudioPipeline.EnsureMinimumLength(AudioPipeline.Preprocess(warmupDecode.Samples));
    var warmup = await engine.TranscribeAsync(warmupSamples, warmupDecode.DecodedDuration);
    Console.WriteLine($"Warm-up took {warmup.Elapsed.TotalSeconds:F2} s on a {warmupDecode.DecodedDuration.TotalSeconds:F1} s clip.");
    Console.WriteLine();

    var results = new List<ClipResult>();
    var overall = Stopwatch.StartNew();

    foreach (var clip in clips)
    {
        // One clip failing should not abandon the whole benchmark run, so each
        // iteration is wrapped individually and failures are reported and skipped.
        try
        {
            // --- Stage 1: decode --------------------------------------------
            var decodeWatch = Stopwatch.StartNew();
            var decoded = AudioPipeline.Decode(clip.FullName);
            decodeWatch.Stop();

            if (decoded.Samples.Length == 0)
            {
                Console.WriteLine($"  [skip] {clip.Name}: decoded to zero samples");
                continue;
            }

            // This is the guard against the bug that broke the Python version.
            // It should never fire; if it does, we are losing audio and any
            // transcript from this clip is incomplete.
            if (decoded.LengthMismatchSuspected)
            {
                Console.WriteLine(
                    $"  [warn] {clip.Name}: decoded {decoded.DecodedDuration.TotalSeconds:F2}s but the file " +
                    $"contains {decoded.ExpectedDuration.TotalSeconds:F2}s - TRUNCATED DECODE");
            }

            // --- Stage 2: normalize and trim silence ------------------------
            var prepWatch = Stopwatch.StartNew();
            var prepared = AudioPipeline.EnsureMinimumLength(AudioPipeline.Preprocess(decoded.Samples));
            prepWatch.Stop();

            // --- Stage 3: transcribe ----------------------------------------
            // Timed inside TranscriptionEngine so the figure covers inference only.
            var result = await engine.TranscribeAsync(prepared, decoded.DecodedDuration);

            // xRT is measured against the ORIGINAL audio duration, not the
            // trimmed length. That is the honest number: what matters
            // operationally is how much radio time the app can keep up with, and
            // silence removal making the job smaller is part of why it keeps up.
            var audioSeconds = decoded.DecodedDuration.TotalSeconds;
            var endToEnd = decodeWatch.Elapsed + prepWatch.Elapsed + result.Elapsed;

            results.Add(new ClipResult(
                clip.Name,
                audioSeconds,
                decodeWatch.Elapsed.TotalMilliseconds,
                prepWatch.Elapsed.TotalMilliseconds,
                result.Elapsed.TotalMilliseconds,
                endToEnd.TotalMilliseconds,
                result.Rough,
                result.Text));

            var xrt = result.Elapsed.TotalSeconds > 0 ? audioSeconds / result.Elapsed.TotalSeconds : 0;
            var roughFlag = result.Rough ? " [ROUGH]" : "";

            // The numbers after the comma in {x,6:F1} are alignment and format:
            // pad to 6 characters, one decimal place. It keeps columns lined up.
            Console.WriteLine($"  {audioSeconds,6:F1}s audio -> {result.Elapsed.TotalMilliseconds,7:F0} ms  ({xrt,6:F1}x){roughFlag}  {clip.Name}");

            if (!options.Quiet)
            {
                // Speed is only half the go/no-go decision -- the transcripts
                // have to be usable too, so print them for eyeballing.
                var text = string.IsNullOrWhiteSpace(result.Text) ? "(no speech detected)" : result.Text;
                Console.WriteLine($"      \"{text}\"");
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"  [fail] {clip.Name}: {ex.GetType().Name}: {ex.Message}");
        }
    }

    overall.Stop();

    if (results.Count == 0)
    {
        Console.Error.WriteLine("Every clip failed - nothing to report.");
        return 1;
    }

    PrintSummary(modelPath, engine, results, overall.Elapsed);

    if (options.CsvPath is not null)
    {
        WriteCsv(options, modelPath, engine, results);
        Console.WriteLine($"CSV written to {options.CsvPath}");
    }
}

return 0;   // Exit code 0 means success, which the benchmark script checks.

// ---------------------------------------------------------------------------
// Helper functions. In top-level statements these must be declared "static"
// and must appear after all the executable code above.
// ---------------------------------------------------------------------------

/// <summary>
/// Builds the list of clips to process, from either a single file or a folder.
/// </summary>
static List<FileInfo> ResolveClips(string input, int count, int minKilobytes)
{
    var minBytes = minKilobytes * 1024L;

    // "[new FileInfo(input)]" is collection-expression shorthand for a list
    // containing one item.
    if (File.Exists(input)) return [new FileInfo(input)];

    if (!Directory.Exists(input)) return [];

    // This chain is LINQ -- read it top to bottom as a pipeline, like chained
    // filters in Python. Sorting by name rather than picking at random means
    // repeated runs use exactly the same clips, so the numbers stay comparable
    // between backends and models. Without that, a lucky draw of short clips
    // could make one backend look faster than it is.
    return new DirectoryInfo(input)
        .EnumerateFiles("*", SearchOption.AllDirectories)
        .Where(f => f.Extension.Equals(".wav", StringComparison.OrdinalIgnoreCase)
                    || f.Extension.Equals(".mp3", StringComparison.OrdinalIgnoreCase))
        .Where(f => f.Length >= minBytes)
        .OrderBy(f => f.Name, StringComparer.Ordinal)
        .Take(count)
        .ToList();
}

/// <summary>
/// Prints the aggregate results -- the part that answers the go/no-go question.
/// </summary>
static void PrintSummary(string modelPath, TranscriptionEngine engine, List<ClipResult> results, TimeSpan wallClock)
{
    var totalAudio = results.Sum(r => r.AudioSeconds);
    var totalTranscribe = results.Sum(r => r.TranscribeMs) / 1000.0;
    var totalEndToEnd = results.Sum(r => r.TotalMs) / 1000.0;

    var perClipXrt = results
        .Where(r => r.TranscribeMs > 0)
        .Select(r => r.AudioSeconds / (r.TranscribeMs / 1000.0))
        .OrderBy(x => x)
        .ToList();

    Console.WriteLine();
    Console.WriteLine("---------------------------------------------------------");
    Console.WriteLine($" SUMMARY  |  {Path.GetFileName(modelPath)}  |  {engine.LoadedLibrary}");
    Console.WriteLine("---------------------------------------------------------");
    Console.WriteLine($" Clips transcribed    : {results.Count}");
    Console.WriteLine($" Flagged rough        : {results.Count(r => r.Rough)}");
    Console.WriteLine($" Total audio          : {totalAudio:F1} s");
    Console.WriteLine($" Total transcribe     : {totalTranscribe:F1} s");
    Console.WriteLine($" Total end-to-end     : {totalEndToEnd:F1} s  (decode + prep + transcribe)");
    Console.WriteLine($" Wall clock           : {wallClock.TotalSeconds:F1} s");
    Console.WriteLine();

    // Throughput is the headline figure: total audio divided by total time.
    // This is the number to judge "comfortably faster than real time" against.
    Console.WriteLine($" Throughput (transcribe only) : {SafeRatio(totalAudio, totalTranscribe):F1}x real time");
    Console.WriteLine($" Throughput (end-to-end)      : {SafeRatio(totalAudio, totalEndToEnd):F1}x real time");

    if (perClipXrt.Count > 0)
    {
        // The median and worst-case matter separately from the average. Short
        // clips have proportionally more fixed overhead, so they score much
        // lower -- and short clips are the common case in radio traffic.
        Console.WriteLine($" Per-clip xRT  median         : {Median(perClipXrt):F1}x");
        Console.WriteLine($" Per-clip xRT  worst / best   : {perClipXrt[0]:F1}x / {perClipXrt[^1]:F1}x");
    }

    // Where the time actually goes. If decode or preprocessing ever became
    // significant next to transcription, that would be worth optimising.
    var decodeShare = results.Sum(r => r.DecodeMs) / 1000.0;
    var prepShare = results.Sum(r => r.PreprocessMs) / 1000.0;
    Console.WriteLine();
    Console.WriteLine($" Time split: decode {decodeShare:F1}s | preprocess {prepShare:F1}s | transcribe {totalTranscribe:F1}s");
    Console.WriteLine("---------------------------------------------------------");
}

/// <summary>Divides, returning 0 rather than infinity when the divisor is 0.</summary>
static double SafeRatio(double numerator, double denominator) => denominator > 0 ? numerator / denominator : 0;

/// <summary>Middle value of an already-sorted list.</summary>
static double Median(List<double> sorted) =>
    sorted.Count % 2 == 1
        ? sorted[sorted.Count / 2]
        : (sorted[sorted.Count / 2 - 1] + sorted[sorted.Count / 2]) / 2.0;

/// <summary>
/// Writes per-clip results so runs can be compared in a spreadsheet later.
/// </summary>
static void WriteCsv(CliOptions options, string modelPath, TranscriptionEngine engine, List<ClipResult> results)
{
    var directory = Path.GetDirectoryName(Path.GetFullPath(options.CsvPath!));
    if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

    var model = Path.GetFileNameWithoutExtension(modelPath);
    var backend = engine.LoadedLibrary?.ToString() ?? "unknown";

    var sb = new StringBuilder();
    sb.AppendLine("model,backend,threads,file,audio_seconds,decode_ms,preprocess_ms,transcribe_ms,total_ms,xrt_transcribe,xrt_end_to_end,rough,text");

    foreach (var r in results)
    {
        var xrtTranscribe = r.TranscribeMs > 0 ? r.AudioSeconds / (r.TranscribeMs / 1000.0) : 0;
        var xrtTotal = r.TotalMs > 0 ? r.AudioSeconds / (r.TotalMs / 1000.0) : 0;

        sb.Append(Csv(model)).Append(',')
          .Append(Csv(backend)).Append(',')
          .Append(options.Threads.ToString(CultureInfo.InvariantCulture)).Append(',')
          .Append(Csv(r.File)).Append(',')
          .Append(Num(r.AudioSeconds)).Append(',')
          .Append(Num(r.DecodeMs)).Append(',')
          .Append(Num(r.PreprocessMs)).Append(',')
          .Append(Num(r.TranscribeMs)).Append(',')
          .Append(Num(r.TotalMs)).Append(',')
          .Append(Num(xrtTranscribe)).Append(',')
          .Append(Num(xrtTotal)).Append(',')
          .Append(r.Rough ? "1" : "0").Append(',')
          .Append(Csv(r.Text))
          .AppendLine();
    }

    File.WriteAllText(options.CsvPath!, sb.ToString());

    // Local functions -- helpers scoped to just this method.

    // InvariantCulture forces "1.5" rather than "1,5". Without it the CSV would
    // silently change shape on a machine with European regional settings.
    static string Num(double value) => value.ToString("F3", CultureInfo.InvariantCulture);

    // Quote every field and double any embedded quotes, so transcript text
    // containing commas or quotes cannot break the column layout.
    static string Csv(string value) => $"\"{value.Replace("\"", "\"\"")}\"";
}

// ---------------------------------------------------------------------------
// Types. "internal" means visible within this project only, which is the right
// default for anything that is not deliberately part of a public API.
// ---------------------------------------------------------------------------

/// <summary>Timings and output for a single clip.</summary>
internal sealed record ClipResult(
    string File,
    double AudioSeconds,
    double DecodeMs,
    double PreprocessMs,
    double TranscribeMs,
    double TotalMs,
    bool Rough,
    string Text);

/// <summary>
/// Command line options, and the parser for them.
/// </summary>
internal sealed class CliOptions
{
    /// <summary>A catalog id like "large-v3-turbo", or a path to any .bin file.</summary>
    public string? ModelReference { get; init; }

    public string? Input { get; init; }
    public string? ModelFolder { get; init; }

    public Backend Backend { get; init; } = Backend.Vulkan;
    public int Count { get; init; } = 10;
    public int Threads { get; init; } = Environment.ProcessorCount;
    public int MinKilobytes { get; init; }
    public string? CsvPath { get; init; }
    public bool Quiet { get; init; }

    // Model management and diagnostic commands.
    public bool ListModels { get; init; }
    public string? DownloadModel { get; init; }
    public bool AllowDownload { get; init; }
    public bool CheckSystem { get; init; }
    public string? ParseCheck { get; init; }

    // Live monitoring.
    public bool Watch { get; init; }
    public bool ProcessExisting { get; init; }
    public string? AlertsConfig { get; init; }

    // Database.
    public string DbPath { get; init; } = Database.DefaultPath;
    public bool Import { get; init; }
    public bool Stats { get; init; }
    public string? SearchQuery { get; init; }
    public string? TalkgroupsFile { get; init; }
    public string? RadiosFile { get; init; }
    public string? ImportHistory { get; init; }

    /// <summary>Don't write results to the database (benchmark runs).</summary>
    public bool NoSave { get; init; }

    /// <summary>
    /// Parses the command line. Returns null (after printing why) if the
    /// arguments are unusable, which the caller turns into a non-zero exit.
    /// </summary>
    public static CliOptions? Parse(string[] args)
    {
        string? model = null, input = null, csv = null, modelFolder = null, download = null, parseCheck = null;
        var backend = Backend.Vulkan;
        var count = 10;
        var threads = Environment.ProcessorCount;
        var minKb = 0;
        var quiet = false;
        var listModels = false;
        var allowDownload = false;
        var checkSystem = false;
        var watch = false;
        var processExisting = false;
        string? alertsConfig = null;

        var dbPath = Database.DefaultPath;
        var import = false;
        var stats = false;
        var noSave = false;
        string? searchQuery = null, talkgroupsFile = null, radiosFile = null, importHistory = null;

        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--model": model = Next(args, ref i); break;
                case "--input": input = Next(args, ref i); break;
                case "--csv": csv = Next(args, ref i); break;
                case "--model-folder": modelFolder = Next(args, ref i); break;
                case "--download": download = Next(args, ref i); break;
                case "--count": count = int.Parse(Next(args, ref i)!, CultureInfo.InvariantCulture); break;
                case "--threads": threads = int.Parse(Next(args, ref i)!, CultureInfo.InvariantCulture); break;
                case "--min-kb": minKb = int.Parse(Next(args, ref i)!, CultureInfo.InvariantCulture); break;
                case "--quiet": quiet = true; break;
                case "--list-models": listModels = true; break;
                case "--download-if-missing": allowDownload = true; break;
                case "--check-system": checkSystem = true; break;
                case "--parse-check": parseCheck = Next(args, ref i); break;
                case "--watch": watch = true; break;
                case "--process-existing": processExisting = true; break;
                case "--alerts": alertsConfig = Next(args, ref i); break;

                case "--db": dbPath = Next(args, ref i)!; break;
                case "--import": import = true; break;
                case "--stats": stats = true; break;
                case "--search": searchQuery = Next(args, ref i); break;
                case "--talkgroups": talkgroupsFile = Next(args, ref i); break;
                case "--radios": radiosFile = Next(args, ref i); break;
                case "--import-history": importHistory = Next(args, ref i); break;
                case "--no-save": noSave = true; break;

                case "--backend":
                    var raw = Next(args, ref i)!;
                    if (!Enum.TryParse<Backend>(raw, ignoreCase: true, out backend))
                    {
                        Console.Error.WriteLine($"Unknown backend '{raw}'. Use cpu or vulkan.");
                        return null;
                    }
                    break;

                case "--help" or "-h":
                    PrintUsage();
                    return null;

                default:
                    Console.Error.WriteLine($"Unknown argument: {args[i]}");
                    PrintUsage();
                    return null;
            }
        }

        return new CliOptions
        {
            ModelReference = model,
            Input = input,
            ModelFolder = modelFolder,
            Backend = backend,
            Count = count,
            Threads = threads,
            MinKilobytes = minKb,
            CsvPath = csv,
            Quiet = quiet,
            ListModels = listModels,
            DownloadModel = download,
            AllowDownload = allowDownload,
            CheckSystem = checkSystem,
            ParseCheck = parseCheck,
            Watch = watch,
            ProcessExisting = processExisting,
            AlertsConfig = alertsConfig,
            DbPath = dbPath,
            Import = import,
            Stats = stats,
            SearchQuery = searchQuery,
            TalkgroupsFile = talkgroupsFile,
            RadiosFile = radiosFile,
            ImportHistory = importHistory,
            NoSave = noSave,
        };

        // "ref int i" passes the loop counter by reference, so advancing it here
        // also advances it in the loop above -- that is how consuming a value
        // skips past it.
        static string? Next(string[] args, ref int i)
        {
            if (i + 1 >= args.Length) throw new ArgumentException($"Missing value after {args[i]}");
            return args[++i];
        }
    }

    public static void PrintUsage()
    {
        // """ ... """ is a raw string literal: everything between the triple
        // quotes is taken literally, and the closing quotes' indentation is
        // stripped from each line. Handy for blocks of text like this.
        Console.Error.WriteLine("""
            Usage:
              EngineProto --model <id> --input <folder> --watch
              EngineProto --model <id-or-path> --input <file-or-folder> [options]
              EngineProto --check-system
              EngineProto --list-models
              EngineProto --download <model-id>

            Database:
              --db <path>            Database file (default: %LOCALAPPDATA%)
              --import               Import data. Combine with:
                  --talkgroups <xlsx>      talkgroup spreadsheet
                  --radios <xlsx>          radio ID spreadsheet
                  --import-history <json>  transcriptions_data.json from the
                                           Python app
              --stats                Show totals, busiest talkgroups, recent calls
              --search <text>        Full-text search over stored transcripts
              --no-save              Don't write to the database

            Diagnostics:
              --check-system         Report GPU, Vulkan status and installed
                                     models. This app requires a GPU; CPU-only
                                     machines are not supported.
              --parse-check <dir>    Parse every recording filename under <dir>
                                     and report what was extracted. Exits
                                     non-zero if any file fails to parse.

            Model selection:
              --model <id|path>      Catalog id (e.g. large-v3-turbo) OR the full
                                     path to any ggml .bin file. The path form is
                                     what lets a future model work with no update.
              --model-folder <dir>   Where models live (default: %LOCALAPPDATA%)
              --download-if-missing  Download the model if it isn't installed

            Model management:
              --list-models          Show catalog and installed models
              --download <id>        Download a model, with progress and
                                     integrity verification

            Live monitoring:
              --watch                Watch --input for new recordings and
                                     transcribe them as they arrive
              --process-existing     Also process files already in the folder
                                     (default: only new ones)
              --alerts <path>        Keyword config (alerts_config.json format,
                                     compatible with the Python version's file)

            Benchmark:
              --input <path>         Recording, or folder of recordings
              --backend cpu|vulkan   Native backend to force (default: vulkan)
              --count <n>            Number of clips to process (default: 10)
              --threads <n>          CPU threads (default: logical processor count)
              --min-kb <n>           Skip files smaller than this (default: 0)
              --csv <path>           Write per-clip results to a CSV file
              --quiet                Don't print transcript text
            """);
    }
}
