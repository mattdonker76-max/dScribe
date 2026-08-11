// ---------------------------------------------------------------------------
// Program.cs -- Phase 1 engine prototype.
//
// Runs the full pipeline (decode -> trim silence -> normalize -> transcribe)
// over a batch of real recordings and reports how long each stage took.
//
// The question this program exists to answer is whether the Arc 140V can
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
using RadioTranscriber.EngineProto;

// "args" is provided automatically by top-level statements: the command line
// arguments, same as Python's sys.argv[1:].
var options = CliOptions.Parse(args);
if (options is null) return 1;   // Parse already printed the reason why.

var clips = ResolveClips(options.Input, options.Count, options.MinKilobytes);
if (clips.Count == 0)
{
    Console.Error.WriteLine($"No .wav or .mp3 files matched under: {options.Input}");
    return 1;
}

// Must happen before the engine is constructed -- see SelectBackend's comments.
TranscriptionEngine.SelectBackend(options.Backend);

Console.WriteLine("=========================================================");
Console.WriteLine(" Radio Transcriber - engine prototype benchmark");
Console.WriteLine("=========================================================");
Console.WriteLine($" Model     : {Path.GetFileName(options.ModelPath)}");
Console.WriteLine($" Backend   : {options.Backend} (requested)");
Console.WriteLine($" Threads   : {options.Threads}");
Console.WriteLine($" Clips     : {clips.Count}");
Console.WriteLine();

using var engine = new TranscriptionEngine(options.ModelPath, options.Threads);

// Report what actually loaded, not what we asked for. If a GPU run does not
// print "Vulkan" here, every number below it is a CPU number and the whole
// comparison is worthless.
Console.WriteLine($" Loaded    : {engine.LoadedLibrary?.ToString() ?? "unknown"}");
Console.WriteLine($" Model load: {engine.ModelLoadTime.TotalSeconds:F2} s");
Console.WriteLine();

// The very first inference pays one-off costs: compiling GPU shaders,
// allocating buffers, warming caches. That cost is real, but it is paid once
// per app start rather than once per clip, so measuring it separately keeps it
// from being smeared across the per-clip results and making them look worse
// than steady-state performance actually is.
Console.WriteLine("Warming up (first inference pays one-off setup costs)...");
var warmupClip = clips[0];
var warmupDecode = AudioPipeline.Decode(warmupClip.FullName);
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
        // --- Stage 1: decode ------------------------------------------------
        var decodeWatch = Stopwatch.StartNew();
        var decoded = AudioPipeline.Decode(clip.FullName);
        decodeWatch.Stop();

        if (decoded.Samples.Length == 0)
        {
            Console.WriteLine($"  [skip] {clip.Name}: decoded to zero samples");
            continue;
        }

        // This is the guard against the bug that broke the Python version. It
        // should never fire; if it does, we are losing audio and any transcript
        // from this clip is incomplete.
        if (decoded.LengthMismatchSuspected)
        {
            Console.WriteLine(
                $"  [warn] {clip.Name}: decoded {decoded.DecodedDuration.TotalSeconds:F2}s but the file " +
                $"contains {decoded.ExpectedDuration.TotalSeconds:F2}s - TRUNCATED DECODE");
        }

        // --- Stage 2: normalize and trim silence ----------------------------
        var prepWatch = Stopwatch.StartNew();
        var prepared = AudioPipeline.EnsureMinimumLength(AudioPipeline.Preprocess(decoded.Samples));
        prepWatch.Stop();

        // --- Stage 3: transcribe --------------------------------------------
        // Timed inside TranscriptionEngine so the figure covers inference only.
        var result = await engine.TranscribeAsync(prepared, decoded.DecodedDuration);

        // xRT is measured against the ORIGINAL audio duration, not the trimmed
        // length. That is the honest number: what matters operationally is how
        // much radio time the app can keep up with, and silence removal making
        // the job smaller is part of why it keeps up.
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
        // pad to 6 characters, one decimal place. It keeps the columns lined up.
        Console.WriteLine($"  {audioSeconds,6:F1}s audio -> {result.Elapsed.TotalMilliseconds,7:F0} ms  ({xrt,6:F1}x){roughFlag}  {clip.Name}");

        if (!options.Quiet)
        {
            // Speed is only half the go/no-go decision -- the transcripts have
            // to be usable too, so print them for eyeballing.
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

PrintSummary(options, engine, results, overall.Elapsed);

if (options.CsvPath is not null)
{
    WriteCsv(options, engine, results);
    Console.WriteLine($"CSV written to {options.CsvPath}");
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
static void PrintSummary(CliOptions options, TranscriptionEngine engine, List<ClipResult> results, TimeSpan wallClock)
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
    Console.WriteLine($" SUMMARY  |  {Path.GetFileName(options.ModelPath)}  |  {engine.LoadedLibrary}");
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
static void WriteCsv(CliOptions options, TranscriptionEngine engine, List<ClipResult> results)
{
    var directory = Path.GetDirectoryName(Path.GetFullPath(options.CsvPath!));
    if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

    var model = Path.GetFileNameWithoutExtension(options.ModelPath);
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
    // "required" makes the compiler reject any attempt to build a CliOptions
    // without setting these. "init" means they can be set when the object is
    // created but never changed afterwards.
    public required string ModelPath { get; init; }
    public required string Input { get; init; }

    public Backend Backend { get; init; } = Backend.Vulkan;
    public int Count { get; init; } = 10;
    public int Threads { get; init; } = Environment.ProcessorCount;
    public int MinKilobytes { get; init; }
    public string? CsvPath { get; init; }   // "?" = may legitimately be null
    public bool Quiet { get; init; }

    /// <summary>
    /// Parses the command line. Returns null (after printing why) if the
    /// arguments are unusable, which the caller turns into a non-zero exit.
    /// </summary>
    public static CliOptions? Parse(string[] args)
    {
        string? model = null, input = null, csv = null;
        var backend = Backend.Vulkan;
        var count = 10;
        var threads = Environment.ProcessorCount;
        var minKb = 0;
        var quiet = false;

        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--model": model = Next(args, ref i); break;
                case "--input": input = Next(args, ref i); break;
                case "--csv": csv = Next(args, ref i); break;
                case "--count": count = int.Parse(Next(args, ref i)!, CultureInfo.InvariantCulture); break;
                case "--threads": threads = int.Parse(Next(args, ref i)!, CultureInfo.InvariantCulture); break;
                case "--min-kb": minKb = int.Parse(Next(args, ref i)!, CultureInfo.InvariantCulture); break;
                case "--quiet": quiet = true; break;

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

        if (model is null || input is null)
        {
            Console.Error.WriteLine("--model and --input are both required.");
            PrintUsage();
            return null;
        }

        // Fail here with a clear message rather than deep inside Whisper.net
        // with a native library error that says nothing useful.
        if (!File.Exists(model))
        {
            Console.Error.WriteLine($"Model file not found: {model}");
            return null;
        }

        return new CliOptions
        {
            ModelPath = model,
            Input = input,
            Backend = backend,
            Count = count,
            Threads = threads,
            MinKilobytes = minKb,
            CsvPath = csv,
            Quiet = quiet,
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

    private static void PrintUsage()
    {
        // """ ... """ is a raw string literal: everything between the triple
        // quotes is taken literally, and the closing quotes' indentation is
        // stripped from each line. Handy for blocks of text like this.
        Console.Error.WriteLine("""
            Usage:
              EngineProto --model <ggml-*.bin> --input <file-or-folder> [options]

            Options:
              --backend cpu|vulkan   Native backend to force (default: vulkan)
              --count <n>            Number of clips to process (default: 10)
              --threads <n>          CPU threads (default: logical processor count)
              --min-kb <n>           Skip files smaller than this (default: 0)
              --csv <path>           Append per-clip results to a CSV file
              --quiet                Don't print transcript text
            """);
    }
}
