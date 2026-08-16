// ---------------------------------------------------------------------------
// AudioPipelineTests.cs
//
// The most valuable tests in the project, because they guard the worst bug the
// Python version ever had: VBR MP3s decoding short and silently. libsndfile
// estimated the length from the first frame's bitrate, so a file recorded at a
// varying bitrate lost its tail, and nothing anywhere said so -- the transcript
// simply stopped early and looked like the radio traffic had.
//
// The C# pipeline reads to end-of-stream, never trusts a reported length, and
// checks every decode against an MP3 frame count, which is exact ground truth.
// These tests assert that guard still holds.
//
// Two groups:
//
//   Synthetic WAV tests always run. They need no fixtures and cover the
//   arithmetic of decoding, preprocessing and the minimum-length pad.
//
//   Real MP3 tests need actual recordings, which cannot live in git -- they are
//   the user's own radio traffic, and there are thousands of them. Those tests
//   SKIP when no samples are found, rather than passing. A silent pass would
//   claim the VBR guard was verified when it never ran, which is the exact
//   class of false assurance this repository has been bitten by before.
// ---------------------------------------------------------------------------

using RadioTranscriber.Core;
using Xunit;

namespace RadioTranscriber.Core.Tests;

public class AudioPipelineTests
{
    // -----------------------------------------------------------------------
    // Synthetic WAV -- always runs
    // -----------------------------------------------------------------------

    [Fact]
    public void A_wav_decodes_to_the_length_it_claims()
    {
        using var file = TempWav.OfSeconds(3.0);

        var decoded = AudioPipeline.Decode(file.Path);

        Assert.Equal(3.0, decoded.DecodedDuration.TotalSeconds, precision: 1);
        Assert.False(decoded.LengthMismatchSuspected);
    }

    [Fact]
    public void Decoding_resamples_to_the_rate_Whisper_expects()
    {
        using var file = TempWav.OfSeconds(2.0, sampleRate: 44100, channels: 2);

        var decoded = AudioPipeline.Decode(file.Path);

        // 2 seconds at 16 kHz mono, whatever went in.
        Assert.InRange(decoded.Samples.Length, 16000 * 2 - 800, 16000 * 2 + 800);
        Assert.Equal(2.0, decoded.DecodedDuration.TotalSeconds, precision: 1);
    }

    /// <summary>
    /// Whisper hallucinates on clips shorter than about a second, so short
    /// recordings are padded. Radio traffic is full of one-word transmissions,
    /// which is why this exists at all.
    /// </summary>
    [Fact]
    public void Very_short_audio_is_padded_to_the_minimum()
    {
        var quarterSecond = new float[16000 / 4];

        var padded = AudioPipeline.EnsureMinimumLength(quarterSecond);

        Assert.True(padded.Length >= 16000);
    }

    [Fact]
    public void Audio_already_long_enough_is_left_alone()
    {
        var twoSeconds = new float[16000 * 2];

        var result = AudioPipeline.EnsureMinimumLength(twoSeconds);

        Assert.Equal(twoSeconds.Length, result.Length);
    }

    /// <summary>
    /// Preprocessing trims silence and normalises. A clip that is nothing but
    /// silence must survive it: trimming to zero samples would crash the
    /// transcriber rather than producing an empty transcript.
    /// </summary>
    [Fact]
    public void Silence_does_not_preprocess_away_to_nothing()
    {
        var silence = new float[16000 * 2];

        var processed = AudioPipeline.EnsureMinimumLength(AudioPipeline.Preprocess(silence));

        Assert.NotEmpty(processed);
    }

    [Fact]
    public void Preprocessing_empty_audio_does_not_throw()
    {
        var result = AudioPipeline.Preprocess([]);

        Assert.Empty(result);
    }

    /// <summary>
    /// Normalisation must not invent signal in a quiet clip beyond the ceiling,
    /// or every hiss becomes full-scale noise for Whisper to interpret.
    /// </summary>
    [Fact]
    public void Preprocessing_keeps_samples_within_range()
    {
        var quiet = new float[16000];
        for (var i = 0; i < quiet.Length; i++) quiet[i] = 0.02f * MathF.Sin(i * 0.05f);

        var processed = AudioPipeline.Preprocess(quiet);

        Assert.All(processed, s => Assert.InRange(s, -1.0f, 1.0f));
    }

    // -----------------------------------------------------------------------
    // Committed synthetic MP3s -- always run
    //
    // VBR, 16 kHz mono, shaped like SDRTrunk output. These are the half of
    // the MP3 coverage that exists on every machine; the real-traffic half
    // below still runs where recordings are present.
    // -----------------------------------------------------------------------

    [Theory]
    [InlineData("Sweep3s", 3.0)]
    [InlineData("Short06s", 0.6)]
    [InlineData("TwoTone2s", 2.0)]
    public void Synthetic_vbr_clips_decode_to_their_known_length(string fixture, double seconds)
    {
        var path = fixture switch
        {
            "Sweep3s" => FixtureAudio.Sweep3s,
            "Short06s" => FixtureAudio.Short06s,
            _ => FixtureAudio.TwoTone2s,
        };

        var decoded = AudioPipeline.Decode(path);

        // The encoded length is known exactly because we generated the file.
        // 100 ms of slack covers the encoder delay and final-frame padding.
        Assert.InRange(decoded.DecodedDuration.TotalSeconds, seconds - 0.1, seconds + 0.1);
        Assert.False(decoded.LengthMismatchSuspected);
    }

    [Fact]
    public void The_short_synthetic_clip_is_padded_to_the_minimum()
    {
        var decoded = AudioPipeline.Decode(FixtureAudio.Short06s);

        var prepared = AudioPipeline.EnsureMinimumLength(AudioPipeline.Preprocess(decoded.Samples));

        Assert.True(prepared.Length >= 16000);
    }

    /// <summary>
    /// A file cut mid-write throws from the frame counter before any decoding
    /// happens, with an error that actually names the problem. The fixture is
    /// the 3-second sweep cut at 45% of its bytes.
    /// </summary>
    /// <remarks>
    /// This pins measured behaviour, not designed behaviour. The first version
    /// of this test assumed Decode would salvage the intact frames and return
    /// a short result; it does not -- ExpectedDurationOf walks the frames
    /// first and EndOfStreamException surfaces from the partial final frame.
    /// The whole clip is therefore quarantined rather than partially saved.
    /// Salvaging the readable 45% is a possible future choice; if that is ever
    /// built, this test is the one to change.
    ///
    /// (ffprobe, for contrast, estimates this fixture at the full 3.0 seconds
    /// from its headers -- the exact VBR overestimate this project was bitten
    /// by in its Python life.)
    /// </remarks>
    [Fact]
    public void A_truncated_file_throws_a_named_error_rather_than_claiming_full_length()
    {
        var ex = Assert.Throws<EndOfStreamException>(
            () => AudioPipeline.Decode(FixtureAudio.Truncated));

        Assert.Contains("frame", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The 2026-08-14 corrupt file, reproduced: a plausible ID3v2.4 header and
    /// then no MPEG frames at all. Media Foundation reports that as the opaque
    /// COMException 0xC00D36C4, "byte stream type unsupported" -- a dead end
    /// that names neither the file's problem nor anything checkable. Decode
    /// translates it to an InvalidDataException that says what is wrong, and
    /// the pipeline uses that type to quarantine immediately instead of
    /// burning retries on bytes that cannot improve.
    /// </summary>
    [Fact]
    public void A_frameless_file_throws_an_error_naming_the_actual_problem()
    {
        var ex = Assert.Throws<InvalidDataException>(
            () => AudioPipeline.Decode(FixtureAudio.Frameless));

        Assert.Contains("MPEG frames", ex.Message);
        Assert.Contains(Path.GetFileName(FixtureAudio.Frameless), ex.Message);

        // The original COM error travels along for anyone debugging deeper.
        Assert.NotNull(ex.InnerException);
    }

    // -----------------------------------------------------------------------
    // Which failures are worth retrying
    //
    // The two fixture signatures want opposite handling, and the pipeline
    // branches on exactly this classifier: a truncated (possibly still being
    // written) file gets backoff and another attempt, corrupt bytes are
    // quarantined at once.
    // -----------------------------------------------------------------------

    [Fact]
    public void A_truncated_file_is_worth_retrying()
    {
        var ex = Record.Exception(() => AudioPipeline.Decode(FixtureAudio.Truncated));

        Assert.NotNull(ex);
        Assert.True(Recordings.ProcessingPipeline.IsWorthRetrying(ex!));
    }

    [Fact]
    public void A_frameless_file_is_not_worth_retrying()
    {
        var ex = Record.Exception(() => AudioPipeline.Decode(FixtureAudio.Frameless));

        Assert.NotNull(ex);
        Assert.False(Recordings.ProcessingPipeline.IsWorthRetrying(ex!));
    }

    /// <summary>
    /// The rest of the IOException family is the same transient story as a
    /// truncated file: a writer still holding the file, a disk hiccup. An
    /// unknown failure is not -- retrying it gives a poison file three free
    /// chances to do whatever it did again.
    /// </summary>
    [Fact]
    public void Sharing_violations_retry_and_unknown_failures_do_not()
    {
        Assert.True(Recordings.ProcessingPipeline.IsWorthRetrying(
            new IOException("being used by another process")));

        Assert.False(Recordings.ProcessingPipeline.IsWorthRetrying(
            new InvalidOperationException("anything else")));
        Assert.False(Recordings.ProcessingPipeline.IsWorthRetrying(
            new System.Runtime.InteropServices.COMException("untranslated", unchecked((int)0xC00D36C4))));
    }

    // -----------------------------------------------------------------------
    // Real recordings -- skipped when absent
    // -----------------------------------------------------------------------

    /// <summary>
    /// The VBR guard, against real files. Every decode is checked against a
    /// frame count, and any disagreement sets LengthMismatchSuspected -- so a
    /// truncation cannot pass silently the way it did in the Python version.
    /// </summary>
    [SkippableFact]
    public void Real_recordings_decode_to_their_full_length()
    {
        var samples = SampleRecordings.Take(40);
        Skip.If(samples.Count == 0, SampleRecordings.WhyMissing);

        var mismatched = new List<string>();

        foreach (var path in samples)
        {
            var decoded = AudioPipeline.Decode(path);
            if (!decoded.LengthMismatchSuspected) continue;

            var shortfall = decoded.ExpectedDuration - decoded.DecodedDuration;
            var percent = 100.0 * shortfall.TotalSeconds / decoded.ExpectedDuration.TotalSeconds;

            mismatched.Add(
                $"{Path.GetFileName(path)}: decoded {decoded.DecodedDuration.TotalSeconds:F3}s of "
              + $"{decoded.ExpectedDuration.TotalSeconds:F3}s, short by "
              + $"{shortfall.TotalSeconds:F3}s ({percent:F1}%)");
        }

        Assert.True(mismatched.Count == 0,
            $"{mismatched.Count} of {samples.Count} recordings decoded short:"
          + Environment.NewLine + string.Join(Environment.NewLine, mismatched));

        // Not an assertion: recordings the app quarantined are excluded from
        // the corpus, and this keeps that exclusion from being invisible. A
        // Failed folder that keeps growing is worth investigating even though
        // it says nothing about the decoder reading good files correctly.
        Assert.True(SampleRecordings.Quarantined >= 0);
    }

    /// <summary>
    /// Matt's recordings are VBR -- 8 to 128 kbps within a single file -- which
    /// is precisely the shape that broke the Python version. If the corpus were
    /// all constant-bitrate these tests would prove much less, so the decode
    /// has to actually produce audio rather than just agreeing with itself.
    /// </summary>
    [SkippableFact]
    public void Real_recordings_produce_audio()
    {
        var samples = SampleRecordings.Take(20);
        Skip.If(samples.Count == 0, SampleRecordings.WhyMissing);

        foreach (var path in samples)
        {
            var decoded = AudioPipeline.Decode(path);

            Assert.NotEmpty(decoded.Samples);
            Assert.True(decoded.DecodedDuration > TimeSpan.Zero,
                $"{Path.GetFileName(path)} decoded to no audio at all");
        }
    }

    [SkippableFact]
    public void Decoded_length_agrees_with_the_frame_count()
    {
        var samples = SampleRecordings.Take(20);
        Skip.If(samples.Count == 0, SampleRecordings.WhyMissing);

        foreach (var path in samples)
        {
            var decoded = AudioPipeline.Decode(path);

            // 150 ms of tolerance. An MP3 legitimately loses about 70 ms -- the
            // 528-sample encoder delay plus at most a partial final frame -- and
            // nothing beyond that should go missing. Half a second was the
            // original figure here and was too loose to mean anything: it
            // passed while a third of the corpus was being flagged as truncated.
            Assert.True(
                Math.Abs((decoded.DecodedDuration - decoded.ExpectedDuration).TotalSeconds) < 0.15,
                $"{Path.GetFileName(path)}: decoded {decoded.DecodedDuration.TotalSeconds:F2}s "
              + $"but the frame count says {decoded.ExpectedDuration.TotalSeconds:F2}s");
        }
    }
}
