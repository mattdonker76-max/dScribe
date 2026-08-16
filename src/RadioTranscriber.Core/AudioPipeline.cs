// ---------------------------------------------------------------------------
// AudioPipeline.cs
//
// Turns a recording on disk into the exact array of numbers Whisper expects.
//
// A few C# notes, since this is the first file in the project:
//
//   * "namespace X;" at the top scopes every type in this file, the same way a
//     Python package path does. There is no import of local files -- anything
//     in the same namespace is visible automatically.
//   * "using NAudio.Wave;" is like Python's "from naudio.wave import *": it
//     brings that library's names into scope. It is not a runtime import.
//   * "static class" means the class holds only functions and constants and is
//     never instantiated. It is the C# equivalent of a plain Python module of
//     helper functions.
//   * "var x = ..." lets the compiler work out the type. The variable is still
//     strongly typed; you are just not writing the type name twice.
// ---------------------------------------------------------------------------

using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace RadioTranscriber.Core;

/// <summary>
/// Decodes and conditions radio recordings for Whisper.
///
/// Whisper always wants the same thing: 16 kHz, mono, 32-bit float samples in
/// the range -1..+1. Everything here exists to produce exactly that, and then
/// to clean up the two things that make radio traffic harder than podcast
/// audio: wildly varying levels, and long stretches of dead air / squelch.
/// </summary>
/// <remarks>
/// Triple-slash comments like this one are "XML documentation". Visual Studio
/// shows them as tooltips when you hover over a name, and they can be exported
/// as API documentation. They are the C# convention for documenting a type or
/// method; plain double-slash comments are for explaining code inside a method.
/// </remarks>
public static class AudioPipeline
{
    /// <summary>The sample rate Whisper is trained on. Not negotiable.</summary>
    public const int SampleRate = 16000;

    // Silence-detection constants, matched to the Python version's
    // librosa.effects.split(top_db=35, frame_length=2048, hop_length=512).
    // These are deliberately identical so the C# app makes the same cuts the
    // Python app did -- if transcripts differ between the two, we want the
    // cause to be Whisper, not a different idea of what counts as silence.
    private const int FrameLength = 2048;   // samples per analysis window
    private const int HopLength = 512;      // how far each window advances
    private const double TopDb = 35.0;      // how far below the peak counts as silence

    /// <summary>Keep a little audio either side of speech so words aren't clipped.</summary>
    private const double PadSeconds = 0.25;

    /// <summary>If trimming would remove more than this fraction, we don't trust it.</summary>
    private const double MinKeepFraction = 0.2;

    /// <summary>
    /// What <see cref="Decode"/> hands back.
    /// </summary>
    /// <remarks>
    /// A "record" is a class whose whole job is to carry data. Writing it on
    /// one line like this generates the constructor, the properties, equality,
    /// and a readable ToString() automatically. Records are immutable by
    /// default, so once created these values cannot be changed -- which is what
    /// you want for a result object being passed around.
    /// </remarks>
    /// <param name="Samples">16 kHz mono audio, values between -1 and +1.</param>
    /// <param name="DecodedDuration">How much audio we actually produced.</param>
    /// <param name="ExpectedDuration">How much the file really contains, measured independently.</param>
    /// <param name="LengthMismatchSuspected">True when the two disagree, i.e. we may have lost audio.</param>
    public sealed record DecodeResult(
        float[] Samples,
        TimeSpan DecodedDuration,
        TimeSpan ExpectedDuration,
        bool LengthMismatchSuspected);

    /// <summary>
    /// Reads a WAV or MP3 file and returns 16 kHz mono float samples.
    ///
    /// Note on the decode loop: we read until the reader returns 0 samples and
    /// never ask the file how long it is. The Python version's worst bug came
    /// from a decoder that trusted a VBR MP3's header, estimated the length
    /// from the first frame's bitrate, and silently threw away everything past
    /// roughly ten seconds. Reading to end-of-stream cannot make that mistake.
    ///
    /// We then verify the result against an independently derived expected
    /// length. This is cheap on files this size, and it means a truncated
    /// decode can never again pass silently.
    /// </summary>
    public static DecodeResult Decode(string path)
    {
        var expectedDuration = ExpectedDurationOf(path);

        // "using var" means: when this method ends, call reader.Dispose() to
        // release the file handle -- even if an exception is thrown on the way
        // out. It is C#'s equivalent of Python's "with" block, but it runs to
        // the end of the enclosing scope instead of needing its own indent.
        using var reader = OpenReader(path);

        // NAudio works by chaining "sample providers": each one wraps the
        // previous and transforms the audio as it is pulled through. Nothing is
        // read from disk yet -- we are only describing the chain here. The work
        // happens in the Read() loop further down. This is why the variable is
        // typed as the ISampleProvider interface rather than a concrete class:
        // each step below swaps in a different wrapper.
        ISampleProvider source = reader;

        // Collapse to mono first -- it's cheaper to resample one channel than two.
        if (source.WaveFormat.Channels == 2)
        {
            // 0.5 each averages the two channels rather than summing them,
            // which would clip anything already near full scale.
            source = new StereoToMonoSampleProvider(source) { LeftVolume = 0.5f, RightVolume = 0.5f };
        }
        else if (source.WaveFormat.Channels > 2)
        {
            throw new NotSupportedException(
                $"{Path.GetFileName(path)} has {source.WaveFormat.Channels} channels; " +
                "only mono and stereo recordings are supported.");
        }

        // WdlResamplingSampleProvider is NAudio's fully-managed resampler. It
        // needs no Media Foundation and no native codec, which keeps this
        // behaving identically on every machine we ship to.
        if (source.WaveFormat.SampleRate != SampleRate)
        {
            source = new WdlResamplingSampleProvider(source, SampleRate);
        }

        // Pre-sizing the list from the expected duration avoids repeatedly
        // reallocating and copying as it grows. Purely a performance detail.
        var samples = new List<float>(capacity: (int)(expectedDuration.TotalSeconds * SampleRate) + SampleRate);
        var buffer = new float[SampleRate]; // pull one second at a time

        // Read() fills the buffer and returns how many samples it managed to
        // get, returning 0 at end of stream. Assigning inside the condition is
        // idiomatic C# here: read, store the count, then test it.
        int read;
        while ((read = source.Read(buffer, 0, buffer.Length)) > 0)
        {
            // ReadOnlySpan is a view over part of the buffer with no copying,
            // so we append exactly the samples that were filled this time.
            samples.AddRange(new ReadOnlySpan<float>(buffer, 0, read));
        }

        var decoded = samples.ToArray();
        var decodedDuration = TimeSpan.FromSeconds((double)decoded.Length / SampleRate);

        // Canary for the truncated-decode class of bug.
        //
        // The allowance is a percentage OR a fixed amount, whichever is larger,
        // and the fixed part is not optional. Some of what a decoder drops is a
        // constant, not a proportion: an MP3 carries 528 samples of encoder
        // delay at the start (33 ms at 16 kHz) which is padding rather than
        // audio, plus at most a partial final frame (36 ms). That is about
        // 70 ms lost from every MP3 however long it is.
        //
        // A flat 2% therefore fires on every short clip: 33 ms is 2.2% of a
        // 1.5 second recording but 7.6% of a 0.4 second one. Measured against
        // real traffic it flagged 13 of 40 recordings as truncated, every one
        // of them short by exactly 0.033 s -- the delay, correctly discarded.
        // Radio traffic is mostly short transmissions, so the canary was
        // crying wolf on roughly a third of everything.
        //
        // A real truncation of the kind this exists to catch loses far more:
        // the Python version's VBR bug produced 15.4 s of a 23.8 s file.
        var allowance = TimeSpan.FromSeconds(Math.Max(expectedDuration.TotalSeconds * 0.02, 0.1));

        var mismatch = expectedDuration > TimeSpan.Zero
                       && decodedDuration < expectedDuration - allowance;

        return new DecodeResult(decoded, decodedDuration, expectedDuration, mismatch);
    }

    /// <summary>
    /// Opens the file, translating Media Foundation's least helpful error.
    /// </summary>
    /// <remarks>
    /// A file whose bytes contain no MPEG frames at all -- an ID3 header
    /// followed by garbage, which is what a recorder killed at the very start
    /// of a write leaves behind -- falls out of NAudio's MP3 path and into
    /// MediaFoundationReader, which reports it as COMException 0xC00D36C4,
    /// "the byte stream type of the given URL is unsupported". That message is
    /// a dead end: it names neither the file's problem nor anything the user
    /// could check. Measured against the real corrupt recording of 2026-08-14
    /// and reproduced by the frameless test fixture.
    ///
    /// Translated to InvalidDataException for two readers. A person gets an
    /// error that says what is actually wrong with the file. The pipeline gets
    /// a type that cleanly means "the bytes are bad": corruption is
    /// quarantined immediately, while IOException (including EndOfStream from
    /// a half-written file) stays retryable.
    /// </remarks>
    private static AudioFileReader OpenReader(string path)
    {
        try
        {
            return new AudioFileReader(path);
        }
        catch (System.Runtime.InteropServices.COMException ex)
            when (ex.HResult == unchecked((int)0xC00D36C4))
        {
            throw new InvalidDataException(
                $"{Path.GetFileName(path)} contains no playable audio: no MPEG frames were found " +
                "after the file header. The recording was most likely cut off at the start of " +
                "writing, or the file is corrupt.", ex);
        }
    }

    /// <summary>
    /// Works out how much audio a file really contains, without decoding it.
    ///
    /// For MP3 this counts actual frames. That matters: NAudio's reported
    /// <c>TotalTime</c> is derived from an average bitrate and overestimates
    /// badly on variable-bitrate files -- on real recordings from this system
    /// we measured it claiming 23.8 s for a file holding 15.4 s. Frame counting
    /// is exact, because every MP3 frame carries a fixed number of samples, so
    /// total samples divided by sample rate is the true duration.
    ///
    /// WAV headers state their length directly and are trustworthy.
    /// </summary>
    private static TimeSpan ExpectedDurationOf(string path)
    {
        if (!Path.GetExtension(path).Equals(".mp3", StringComparison.OrdinalIgnoreCase))
        {
            using var reader = new AudioFileReader(path);
            return reader.TotalTime;
        }

        long totalSamples = 0;
        var sampleRate = 0;

        using var stream = File.OpenRead(path);

        // "is { } frame" is a pattern match meaning "is not null, and if so call
        // it frame". LoadFromStream returns null at end of file, so this loops
        // over every frame in the file and stops cleanly at the end.
        while (Mp3Frame.LoadFromStream(stream) is { } frame)
        {
            totalSamples += frame.SampleCount;
            sampleRate = frame.SampleRate;
        }

        // "?:" is the conditional operator: condition ? valueIfTrue : valueIfFalse.
        return sampleRate > 0
            ? TimeSpan.FromSeconds((double)totalSamples / sampleRate)
            : TimeSpan.Zero;
    }

    /// <summary>
    /// Peak-normalizes, then removes silence and squelch tails.
    ///
    /// Both steps earn their place. Radio recordings vary hugely in level and
    /// Whisper tends to ignore very quiet passages, so we bring the peak up to
    /// a consistent 0.95. Dead air is worse than useless: it provokes Whisper
    /// into repetition loops and early stops, so we cut it out entirely --
    /// including silence in the middle of a clip, not just at the ends.
    ///
    /// Safety valve: if the trim would throw away more than 80% of the audio,
    /// we assume the detector got it wrong and keep the original. That rule
    /// comes straight from the Python version, where it stopped badly-gated
    /// recordings from being reduced to nothing.
    /// </summary>
    public static float[] Preprocess(float[] raw)
    {
        if (raw.Length == 0) return raw;

        var working = PeakNormalize(raw);

        var intervals = SplitOnSilence(working);
        if (intervals.Count == 0) return working;

        var padSamples = (int)(PadSeconds * SampleRate);

        // "(int Start, int End)" is a tuple with named fields -- a lightweight
        // way to group two values without declaring a whole type for them.
        var pieces = new List<(int Start, int End)>();
        var lastEnd = 0;

        foreach (var (rawStart, rawEnd) in intervals)
        {
            // Clamping the start to lastEnd stops padded regions from
            // overlapping, which would otherwise duplicate a slice of audio
            // whenever two bursts of speech sit close together.
            var start = Math.Max(lastEnd, rawStart - padSamples);
            var end = Math.Min(working.Length, rawEnd + padSamples);
            if (end > start)
            {
                pieces.Add((start, end));
                lastEnd = end;
            }
        }

        if (pieces.Count == 0) return working;

        // .Sum(...) is LINQ, C#'s equivalent of a comprehension plus sum().
        // "p => p.End - p.Start" is a lambda, the same idea as Python's lambda.
        var keptLength = pieces.Sum(p => p.End - p.Start);
        if (keptLength < MinKeepFraction * working.Length) return working;

        // Stitch the kept pieces together into one continuous array.
        var trimmed = new float[keptLength];
        var offset = 0;
        foreach (var (start, end) in pieces)
        {
            Array.Copy(working, start, trimmed, offset, end - start);
            offset += end - start;
        }

        return trimmed;
    }

    /// <summary>
    /// Pads very short clips out to one second of audio.
    ///
    /// whisper.cpp works on 30-second windows internally and behaves poorly
    /// when handed a fraction of a second. Many radio transmissions are well
    /// under a second, so this comes up constantly. Padding with silence is
    /// safe: it changes the timing but not the words.
    /// </summary>
    public static float[] EnsureMinimumLength(float[] samples, double minSeconds = 1.0)
    {
        var minLength = (int)(minSeconds * SampleRate);
        if (samples.Length >= minLength) return samples;

        // A new float[] in C# is already zero-filled, so the tail is silence.
        var padded = new float[minLength];
        Array.Copy(samples, padded, samples.Length);
        return padded;
    }

    /// <summary>
    /// Scales the audio so its loudest point sits at 0.95.
    /// </summary>
    private static float[] PeakNormalize(float[] samples)
    {
        var peak = 0f;
        foreach (var s in samples)
        {
            var abs = Math.Abs(s);
            if (abs > peak) peak = abs;
        }

        // Below this threshold the clip is effectively silent. Scaling it up
        // would only amplify the noise floor into something Whisper tries to
        // interpret as speech, so leave it alone.
        if (peak <= 0.001f) return samples;

        var gain = 0.95f / peak;
        var result = new float[samples.Length];
        for (var i = 0; i < samples.Length; i++) result[i] = samples[i] * gain;
        return result;
    }

    /// <summary>
    /// Finds the non-silent stretches of the signal, as sample index pairs.
    ///
    /// This mirrors librosa.effects.split. The method: chop the signal into
    /// overlapping windows, measure the RMS (root-mean-square) energy of each
    /// one, and keep the windows whose energy is within <see cref="TopDb"/>
    /// decibels of the loudest window.
    ///
    /// The key property is that the threshold is relative to the clip's own
    /// peak, not an absolute level. That makes it adapt automatically to
    /// recordings made at wildly different gain settings, which is exactly the
    /// situation with scanner audio.
    /// </summary>
    private static List<(int Start, int End)> SplitOnSilence(float[] samples)
    {
        var result = new List<(int, int)>();
        if (samples.Length == 0) return result;

        // librosa centres its analysis windows, which it implements by
        // zero-padding the signal by half a window at each end. Doing the same
        // here means window i lines up with sample i * HopLength in the
        // original signal, which keeps our cut points identical to Python's.
        var half = FrameLength / 2;
        var frameCount = 1 + samples.Length / HopLength;

        var rms = new double[frameCount];
        var maxRms = 0.0;

        for (var i = 0; i < frameCount; i++)
        {
            // Window i spans [i*hop - half, i*hop + half) in original
            // coordinates. Indices outside the signal are the zero padding, so
            // we simply skip them and they contribute nothing to the energy.
            var from = i * HopLength - half;
            var sumSquares = 0.0;

            for (var j = 0; j < FrameLength; j++)
            {
                var idx = from + j;
                if (idx < 0 || idx >= samples.Length) continue;
                double v = samples[idx];
                sumSquares += v * v;
            }

            rms[i] = Math.Sqrt(sumSquares / FrameLength);
            if (rms[i] > maxRms) maxRms = rms[i];
        }

        if (maxRms <= 0) return result;

        // Convert "35 dB below the peak" into a plain amplitude ratio.
        // Decibels for amplitude are 20*log10(ratio), so the inverse is
        // 10^(-35/20), which is about 0.018 -- roughly 1.8% of peak level.
        var threshold = maxRms * Math.Pow(10.0, -TopDb / 20.0);

        // Walk the windows and collect runs of consecutive non-silent ones.
        // runStart holds the index the current run began at, or -1 when we are
        // in silence and not currently inside a run.
        var runStart = -1;
        for (var i = 0; i < frameCount; i++)
        {
            var loud = rms[i] > threshold;

            if (loud && runStart < 0)
            {
                runStart = i;                                  // a run begins
            }
            else if (!loud && runStart >= 0)
            {
                AddInterval(result, runStart, i, samples.Length); // a run ends
                runStart = -1;
            }
        }

        // If the audio was still loud when we ran out of windows, close the
        // final run at the end of the signal.
        if (runStart >= 0) AddInterval(result, runStart, frameCount, samples.Length);

        return result;
    }

    /// <summary>
    /// Converts a run of window indices into sample indices and records it.
    /// </summary>
    private static void AddInterval(List<(int, int)> into, int startFrame, int endFrame, int totalSamples)
    {
        // Window index times hop length gives the sample index. Clamping to the
        // signal length matters for the last window, which can extend past the
        // real end of the audio into the zero padding.
        var start = Math.Min(startFrame * HopLength, totalSamples);
        var end = Math.Min(endFrame * HopLength, totalSamples);
        if (end > start) into.Add((start, end));
    }
}
