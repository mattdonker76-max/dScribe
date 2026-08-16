# Generates the synthetic audio fixtures committed under
# tests/RadioTranscriber.Core.Tests/Fixtures.
#
# Real recordings cannot be committed: they are real public-safety traffic with
# real voices and incident details, and that should not live in a repository or
# travel with the codebase. These are tones, shaped like real SDRTrunk output -
# VBR MP3, 16 kHz mono, trunked filename format - so the decode tests have a
# stable corpus that carries nobody's voice.
#
# Requires ffmpeg on PATH. That is a BUILD-TIME TOOL for the person
# regenerating fixtures, not a dependency: the outputs are committed, tests
# read the committed files, and nothing here ships or is linked. The encoder's
# licence does not cover its output.
#
# Two deliberately broken files are made alongside the good ones:
#   *TruncatedWrite*  - a valid file cut mid-stream, the shape a recorder
#                       killed mid-write leaves behind
#   *FramelessHeader* - a plausible ID3v2.4 header followed by bytes that are
#                       not MPEG frames, matching the real corrupt file of
#                       2026-08-14 that Media Foundation rejected with
#                       0xC00D36C4 ("byte stream type unsupported")

$out = Join-Path $PSScriptRoot "..\tests\RadioTranscriber.Core.Tests\Fixtures"
New-Item -ItemType Directory -Force $out | Out-Null

$ffmpeg = Get-Command ffmpeg -ErrorAction Stop

function Make($name, $filter, $seconds) {
    $path = Join-Path $out $name
    # -q:a 7 selects VBR; the varying signal content is what makes the frame
    # bitrates actually vary within the file, like real SDRTrunk output does.
    & $ffmpeg -y -v error -f lavfi -i "$filter" -t $seconds -ar 16000 -ac 1 -codec:a libmp3lame -q:a 7 $path
    "  wrote {0}  ({1:N0} bytes)" -f $name, (Get-Item $path).Length
}

# Three good clips: a sweep, a short one (under the 1 s minimum-length pad),
# and a two-tone. Amplitude and frequency movement keep the VBR encoder busy.
Make "20260101_120000TestSystem__TO_100_FROM_200.mp3" "aevalsrc=0.6*sin(2*PI*(300+150*t)*t)" 3.0
Make "20260101_120001TestSystem__TO_100_FROM_201.mp3" "sine=frequency=440" 0.6
Make "20260101_120002TestSystem__TO_101_FROM_202.mp3" "aevalsrc=0.4*sin(2*PI*350*t)+0.4*sin(2*PI*440*t)*abs(sin(2*PI*t))" 2.0

# Truncated: a full 3-second clip cut at 45% of its bytes, mid-stream.
$full = Join-Path $out "20260101_120000TestSystem__TO_100_FROM_200.mp3"
$bytes = [System.IO.File]::ReadAllBytes($full)
$cut = [int]($bytes.Length * 0.45)
[System.IO.File]::WriteAllBytes((Join-Path $out "20260101_120003TruncatedWrite__TO_102_FROM_203.mp3"), $bytes[0..($cut-1)])
"  wrote truncated fixture ({0:N0} of {1:N0} bytes)" -f $cut, $bytes.Length

# Frameless: ID3v2.4 header claiming 256 bytes of tag, then deterministic junk
# with the MPEG sync pattern (0xFF Ex/Fx) scrubbed out so no decoder can find
# two consecutive frames. Deterministic so regenerating produces the same file.
$header = [byte[]](0x49, 0x44, 0x33, 0x04, 0x00, 0x00, 0x00, 0x00, 0x02, 0x00)   # "ID3" v2.4, syncsafe size 256
$rng = New-Object System.Random(20260814)
$junk = New-Object byte[] 4096
$rng.NextBytes($junk)
for ($i = 0; $i -lt $junk.Length; $i++) { if ($junk[$i] -eq 0xFF) { $junk[$i] = 0x7F } }
[System.IO.File]::WriteAllBytes((Join-Path $out "20260101_120004FramelessHeader__TO_103_FROM_204.mp3"), $header + $junk)
"  wrote frameless fixture ({0:N0} bytes)" -f ($header.Length + $junk.Length)
