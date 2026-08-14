// ---------------------------------------------------------------------------
// RecordingFilenameTests.cs
//
// Filename parsing decides the timestamp, talkgroup and unit for every call the
// app records. A mistake here is not a crash -- it is a log full of calls
// attributed to the wrong unit, which is worse, because nothing looks broken.
// ---------------------------------------------------------------------------

using RadioTranscriber.Core.Recordings;
using Xunit;

namespace RadioTranscriber.Core.Tests;

public class RecordingFilenameTests
{
    [Fact]
    public void Trunked_name_yields_every_field()
    {
        var meta = RecordingFilename.Parse(
            "20260814_143207State_of_Colorado_DTRS_El_Paso_T-Control__TO_4553_FROM_427200.mp3");

        Assert.Equal(RecordingMode.Trunked, meta.Mode);
        Assert.Equal(4553, meta.TalkgroupId);
        Assert.Equal(427200, meta.RadioId);
        Assert.Equal(new DateTime(2026, 8, 14, 14, 32, 7), meta.Timestamp);
    }

    /// <summary>
    /// The timestamp is local, because the recorder writes local time and the
    /// user reads it against their own clock. Treating it as UTC would shift
    /// every call in the log by the timezone offset.
    /// </summary>
    [Fact]
    public void Timestamp_is_local_time()
    {
        var meta = RecordingFilename.Parse("20260814_143207System__TO_1_FROM_2.mp3");

        Assert.Equal(DateTimeKind.Local, meta.Timestamp!.Value.Kind);
    }

    [Fact]
    public void Conventional_name_has_a_channel_but_no_talkgroup()
    {
        var meta = RecordingFilename.Parse("20260814_143207Fire_Dispatch.wav");

        Assert.Equal(RecordingMode.Conventional, meta.Mode);
        Assert.Null(meta.TalkgroupId);
        Assert.Null(meta.RadioId);
        Assert.Equal(new DateTime(2026, 8, 14, 14, 32, 7), meta.Timestamp);
    }

    /// <summary>
    /// An unrecognised name must still come back usable. The Transcribe Files
    /// page depends on this: a file picked off a desktop has no timestamp and
    /// no talkgroup, and is still a file worth transcribing.
    /// </summary>
    [Theory]
    [InlineData("voice memo.mp3")]
    [InlineData("recording (3).wav")]
    [InlineData("20260814-143207-not-the-format.mp3")]
    public void Unrecognised_name_parses_as_unknown_without_throwing(string name)
    {
        var meta = RecordingFilename.Parse(name);

        Assert.Equal(RecordingMode.Unknown, meta.Mode);
        Assert.Null(meta.Timestamp);
        Assert.Equal(name, meta.FileName);
    }

    [Fact]
    public void Parsing_accepts_a_full_path_not_just_a_name()
    {
        var meta = RecordingFilename.Parse(
            @"D:\archive\2026\20260814_143207System__TO_4553_FROM_427200.mp3");

        Assert.Equal(4553, meta.TalkgroupId);
        Assert.Equal("20260814_143207System__TO_4553_FROM_427200.mp3", meta.FileName);
    }

    [Fact]
    public void Both_extensions_are_accepted()
    {
        Assert.Equal(RecordingMode.Trunked,
            RecordingFilename.Parse("20260814_143207S__TO_1_FROM_2.wav").Mode);
        Assert.Equal(RecordingMode.Trunked,
            RecordingFilename.Parse("20260814_143207S__TO_1_FROM_2.mp3").Mode);
    }

    /// <summary>
    /// The recorder appends a counter when two calls land in the same second.
    /// Without this the second call would fail to parse and be treated as an
    /// unknown file.
    /// </summary>
    [Fact]
    public void Version_suffix_is_understood()
    {
        var meta = RecordingFilename.Parse("20260814_143207System__TO_4553_FROM_427200_V2.mp3");

        Assert.Equal(RecordingMode.Trunked, meta.Mode);
        Assert.Equal(4553, meta.TalkgroupId);
        Assert.Equal(2, meta.Version);
    }
}
