// ---------------------------------------------------------------------------
// TranscriptionEngine.cs
//
// Wraps Whisper.net, which is a thin C# layer over whisper.cpp -- the same C++
// implementation of Whisper that many desktop tools use. The actual maths runs
// in a native DLL; this class just feeds it audio and collects the text.
// ---------------------------------------------------------------------------

using System.Diagnostics;
using System.Text;
using Whisper.net;
using Whisper.net.LibraryLoader;

namespace RadioTranscriber.Core;

/// <summary>
/// Which native library does the work.
/// </summary>
/// <remarks>
/// An enum is a fixed set of named values -- safer than passing strings around,
/// because a typo becomes a compile error instead of a runtime surprise.
/// </remarks>
public enum Backend
{
    /// <summary>Plain CPU inference. Always available; the fallback.</summary>
    Cpu,

    /// <summary>GPU inference via Vulkan. The path for Intel Arc, which has no CUDA.</summary>
    Vulkan,
}

/// <summary>
/// Loads a Whisper model and transcribes prepared audio with it.
///
/// The model is the expensive thing -- loading large-v3 means reading roughly
/// three gigabytes off disk and handing it to the GPU. This class loads it once
/// and keeps it, along with a reusable processor, so the per-clip cost is
/// inference and nothing else. In the finished app there will be one of these
/// alive for as long as the app is running.
/// </summary>
public sealed class TranscriptionEngine : IDisposable, IAsyncDisposable
{
    // "readonly" means these can only be assigned in the constructor. It is a
    // promise to the reader (and the compiler) that they never change after the
    // object is built.
    private readonly WhisperFactory _factory;
    private readonly WhisperProcessor _processor;

    // One engine can be shared by several callers -- the folder watcher and the
    // Transcribe Files page both use one, rather than loading the model twice
    // and spending another one to two gigabytes of GPU memory on the copy.
    //
    // A semaphore serialising clips here was tried and removed. It was added on
    // the assumption that the processor could not handle two clips at once;
    // measurement said otherwise. Twenty-four clips run concurrently through
    // one engine took 36.5s unserialised and 43.3s with the gate, with no
    // crash, no empty results and no clip timing out while it waited. The gate
    // cost 19% and prevented nothing that could be demonstrated.
    //
    // If a reason to serialise ever does turn up, note the trap that made the
    // gate look attractive: the watchdog below is a budget of 4x the clip's own
    // length, so anything that makes a clip WAIT must happen before that clock
    // starts. Queue behind a gate afterwards and a clip can time out having
    // never been handed to Whisper at all, coming back empty and flagged
    // "rough" -- indistinguishable from one Whisper genuinely choked on.

    /// <summary>How long the model took to load. Paid once at startup.</summary>
    public TimeSpan ModelLoadTime { get; }

    /// <summary>
    /// Which native library actually loaded. Worth checking rather than
    /// assuming -- see the note in <see cref="SelectBackend"/>.
    /// </summary>
    /// <remarks>
    /// "=&gt;" on a property means it is computed each time it is read, rather
    /// than stored. This one just forwards to Whisper.net's global state.
    /// The "?" marks it nullable: it is null until a model has been loaded.
    /// </remarks>
    public RuntimeLibrary? LoadedLibrary => RuntimeOptions.LoadedLibrary;

    /// <summary>
    /// Chooses the native backend. Must be called before any engine is created.
    ///
    /// whisper.cpp loads its native library once per process and keeps it for
    /// the life of that process, so a single run of this program can only ever
    /// exercise one backend. That is why the benchmark script launches a
    /// separate process per backend rather than looping inside one.
    ///
    /// Note that we pin the order to exactly one library rather than listing a
    /// CPU fallback after Vulkan. That is deliberate. If Vulkan cannot load we
    /// want a loud failure, because a silent fallback would quietly produce CPU
    /// timings and label them as GPU results -- which would invalidate the
    /// entire go/no-go decision this prototype exists to make.
    /// </summary>
    public static void SelectBackend(Backend backend)
    {
        // "switch expression": each arm maps an input to a value. The "_" arm is
        // the default case. "[RuntimeLibrary.Vulkan]" is shorthand for creating
        // a one-element list.
        RuntimeOptions.RuntimeLibraryOrder = backend switch
        {
            Backend.Vulkan => [RuntimeLibrary.Vulkan],
            Backend.Cpu => [RuntimeLibrary.Cpu],
            _ => throw new ArgumentOutOfRangeException(nameof(backend)),
        };
    }

    /// <param name="modelPath">Path to a ggml-format .bin model file.</param>
    /// <param name="threads">CPU threads to use. Still matters on GPU, since
    /// parts of the work stay on the CPU.</param>
    public TranscriptionEngine(string modelPath, int threads)
    {
        var sw = Stopwatch.StartNew();

        // This is the slow step: reads the model file and prepares the backend.
        //
        // A failure here is the one case where this design cannot promise that
        // any future model will work: a new architecture may need a newer
        // whisper.cpp than the one bundled in this build. ExplainLoadFailure
        // turns the native error into something a user can act on.
        try
        {
            _factory = WhisperFactory.FromPath(modelPath);
        }
        catch (Exception ex)
        {
            throw Models.ModelManager.ExplainLoadFailure(modelPath, ex);
        }

        // The builder pattern: each .With... call configures one setting and
        // returns the builder, so they chain. .Build() produces the finished
        // processor.
        _processor = _factory.CreateBuilder()
            .WithLanguage("en")

            // Each recording is a separate, independent transmission. Without
            // this, Whisper carries text context from one clip into the next
            // and starts inventing continuations of the previous transmission
            // -- which reads convincingly and is entirely fabricated.
            .WithNoContext()

            .WithThreads(threads)
            .Build();

        // Note for future work: SegmentData exposes a NoSpeechProbability that
        // looks like the obvious way to detect Whisper hallucinating text over
        // silence. It is NOT usable here -- measured across 30 real recordings
        // it returns 0.00 for every segment, including obvious hallucinations,
        // both with and without .WithProbabilities(). Do not build a threshold
        // on it without re-measuring first. See SESSION-NOTES.md.

        sw.Stop();
        ModelLoadTime = sw.Elapsed;
    }

    /// <param name="Text">The transcribed words.</param>
    /// <param name="SegmentCount">How many segments Whisper split the audio into.</param>
    /// <param name="Rough">True if the watchdog fired; the text is partial and needs review.</param>
    /// <param name="Elapsed">Inference time only, excluding decode and preprocessing.</param>
    public sealed record TranscriptionResult(
        string Text,
        int SegmentCount,
        bool Rough,
        TimeSpan Elapsed);

    /// <summary>
    /// Transcribes prepared samples, with a watchdog.
    ///
    /// Noisy clips occasionally send Whisper into a repetition loop where it
    /// emits the same phrase over and over and never finishes. The Python
    /// version's rule -- give up after four times the clip's duration, with a
    /// 30 second floor for very short clips -- is carried over here unchanged.
    ///
    /// A clip that hits the timeout is returned with whatever text it managed
    /// to produce, flagged "rough", rather than thrown away. Partial radio
    /// traffic is still useful to a dispatcher reading back through the log.
    /// </summary>
    /// <param name="samples">16 kHz mono audio from <see cref="AudioPipeline"/>.</param>
    /// <param name="originalDuration">Duration before silence trimming, which
    /// is what the watchdog budget is based on.</param>
    /// <param name="outerToken">Lets the caller cancel, e.g. on app shutdown.</param>
    public async Task<TranscriptionResult> TranscribeAsync(
        float[] samples,
        TimeSpan originalDuration,
        CancellationToken outerToken = default)
    {
        {
            var limit = TimeSpan.FromSeconds(Math.Max(30.0, originalDuration.TotalSeconds * 4.0));

            // A CancellationToken is C#'s standard way to ask a long-running
            // operation to stop. Linking the two means this is cancelled either
            // by our timeout or by the caller, whichever happens first.
            using var watchdog = CancellationTokenSource.CreateLinkedTokenSource(outerToken);
            watchdog.CancelAfter(limit);

            // StringBuilder is the efficient way to assemble a string in a loop;
            // repeatedly using "+" would allocate a new string every time.
            var text = new StringBuilder();
            var segments = 0;
            var rough = false;

            var sw = Stopwatch.StartNew();
            try
            {
                // "await foreach" consumes results as they arrive rather than
                // waiting for all of them, so segments stream in as Whisper
                // decodes them. In the finished app this is what will let
                // transcripts appear progressively instead of all at once.
                await foreach (var segment in _processor.ProcessAsync(samples, watchdog.Token))
                {
                    text.Append(segment.Text);
                    segments++;
                }
            }
            // The "when" clause filters which exceptions this catch handles.
            // Here it distinguishes our watchdog firing (which we handle by
            // flagging the result) from the caller cancelling (which should
            // propagate as a real cancellation, so we let it through).
            catch (OperationCanceledException) when (!outerToken.IsCancellationRequested)
            {
                rough = true;
            }
            sw.Stop();

            return new TranscriptionResult(text.ToString().Trim(), segments, rough, sw.Elapsed);
        }
    }

    /// <summary>
    /// Releases the model and native resources.
    /// </summary>
    /// <remarks>
    /// Implementing IDisposable is how a C# class says "I hold something the
    /// garbage collector cannot clean up for me" -- here, native memory holding
    /// several gigabytes of model weights. Callers use "using var engine = ..."
    /// to guarantee this runs.
    ///
    /// Only safe when no transcription is in flight. Whisper.net throws
    /// "Cannot dispose while processing" rather than waiting, because tearing
    /// down native state underneath a running inference would crash the
    /// process. Anything that can be disposed while work may still be running
    /// must use <see cref="DisposeAsync"/> instead.
    /// </remarks>
    public void Dispose()
    {
        _processor.Dispose();
        _factory.Dispose();
    }

    /// <summary>
    /// Releases the model, waiting for any in-flight transcription to stop.
    /// </summary>
    /// <remarks>
    /// This is the one to call when a transcription may still be running --
    /// stopping monitoring, or closing the app mid-clip. It waits for the
    /// native side to unwind before freeing anything.
    /// </remarks>
    public async ValueTask DisposeAsync()
    {
        await _processor.DisposeAsync();
        _factory.Dispose();
    }
}
