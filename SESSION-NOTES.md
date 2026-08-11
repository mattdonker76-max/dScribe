# Session Notes

## 2026-08-11 — Phase 1 engine prototype: **GO**

### Outcome
The Whisper.net + NAudio pipeline works, Vulkan runs on the Arc 140V, and every
model tested is comfortably faster than real time on the GPU. Phase 1's go/no-go
milestone is met.

### Environment (verified, not assumed)
| Thing | Status |
|---|---|
| .NET SDK | 9.0.302 — **no .NET 8 SDK installed**, so we target net9.0 |
| git | 2.52.0 |
| Visual Studio 2022 | **Not installed.** Not needed until Phase 4 (XAML). CLI builds fine. |
| Vulkan | Loader 1.4.313, Intel Arc ICD registered, confirmed loading at runtime |
| Sample recordings | 5,890 MP3s in `sdr_transcriber 2\Process\Transcribed` |

Vulkan gotcha for future reference: the legacy registry key
`HKLM\SOFTWARE\Khronos\Vulkan\Drivers` is **empty on this machine**, which looks
like a broken install but isn't. Modern drivers register via the display-class
key `...\Control\Class\{4d36e968-...}\0000\VulkanDriverName`. Check there.

### Decisions made this session
- **.NET 8 → .NET 9.** .NET 8 support ends November 2026; this is a product being
  built for sale, and WinUI 3 supports .NET 9 fully. CLAUDE.md updated.
- **Backend is pinned to exactly one native library, with no CPU fallback.**
  A silent fallback would report CPU timings as GPU results and invalidate the
  whole benchmark. A failed Vulkan load should be loud.
- Repo-local git identity set (Matt Donker / mattdonker76@gmail.com). Not global.

### Benchmark results
25 identical clips, 181.5 s of real radio traffic, Release build, warm.
"xRT" = audio seconds ÷ processing seconds. Higher is better; 1.0× keeps pace.

| Model | GPU (Vulkan) | CPU | GPU speedup | Model load |
|---|---|---|---|---|
| small | **13.9×** | 1.9× | 7.3× | 0.7 s |
| large-v3-turbo | **6.0×** | 0.4× | 15× | 2.2 s |
| large-v3 | **3.2×** | 0.3× | 10.7× | 5.2 s |

Zero clips hit the watchdog in any run.

Other observations:
- **Transcription dominates utterly.** Decode 0.3 s vs 13–57 s of inference;
  silence trimming under 0.05 s. No reason to optimise the audio path, and the
  NAudio-instead-of-ffmpeg decision costs nothing in speed.
- **Median < aggregate** on every run (e.g. 11.3× vs 13.9× for small) because
  short transmissions carry proportionally more fixed overhead — and short
  transmissions are the common case. Aggregate is the right number for
  throughput; median is the right number for UI latency on a single new clip.
- **CPU-only is not viable at any model size.** Even small drops to 0.6× on its
  worst clip. Relevant when setting a minimum spec to sell against.

### Quality comparison — the more decisive result
`small` is disqualified for this domain, not on speed but on accuracy:
- Renders street numbers digit-by-digit ("2-3-7-1-5" vs "23715"), which breaks
  address search.
- Got **"Mail Paso County"** for *El Paso County* — the county this product
  serves.
- "hurt her head" where the audio says *hip*; invented "general rescue call".

`large-v3-turbo` and `large-v3` are near-identical in quality on this sample, and
turbo is arguably **better** on one clip (large-v3 garbled "I've been jumping
frequencies" into "already heard this of in jumping frequencies"). Turbo is 1.9×
faster and half the size.

**Recommendation: default to large-v3-turbo**, keep large-v3 selectable for users
who want it. Not yet confirmed with Matt.

### Hard-won finding: the VBR bug does not reproduce
The Python version's worst bug (VBR MP3s silently truncating at ~10 s) **does not
happen with NAudio**. Verified against MP3 frame counts, which are exact ground
truth:

| File | Frame-count truth | NAudio decoded | NAudio `TotalTime` |
|---|---|---|---|
| ...TO_4770 | 15.37 s | 15.38 s ✓ | 23.81 s ✗ |
| ...TO_4895 | 19.69 s | 19.70 s ✓ | 25.40 s ✗ |

Two things follow:
1. **Matt's recordings are VBR**, not the CBR 32 kbps his notes recommend —
   8–128 kbps within a single file, 16 kHz mono. NAudio handles them completely.
   The CBR recommendation may no longer be necessary, though changing it is not
   urgent since VBR now works.
2. **Never trust NAudio's `TotalTime` on MP3.** It is derived from an average
   bitrate and overestimates badly on VBR. Use `AudioPipeline.ExpectedDurationOf`,
   which counts frames. Every decode is now verified against it, so a truncation
   can never pass silently again.

### What's in the repo
```
src/RadioTranscriber.EngineProto/
  AudioPipeline.cs        decode → normalize → trim silence (librosa-matched)
  TranscriptionEngine.cs  Whisper.net wrapper, backend pinning, watchdog
  Program.cs              CLI + benchmark harness
tools/
  get-models.ps1          downloads the 3 models (~4.9 GB, gitignored)
  run-benchmark.ps1       runs the 6-way matrix, writes CSV
benchmark-results/        raw CSVs (gitignored)
```
Code is commented for a C# newcomer — it explains the C# idioms as well as the
domain reasoning.

Run it:
```
dotnet build RadioTranscriber.sln -c Release
.\tools\run-benchmark.ps1 -Count 25
```

### Next session — Phase 2 (engine complete)
1. **Confirm the default model** (recommendation: large-v3-turbo).
2. Folder watcher over the recordings directory.
3. Filename parsing: `YYYYMMDD_HHMMSS<System>__TO_<tg>_FROM_<radio>.wav|mp3`,
   plus conventional/analog detection (no TO_/FROM_, identified by channel name).
4. Alert keyword matching (high/medium/low), ported from `alert_manager.py`.
5. Watchdog is already implemented in `TranscriptionEngine`; needs wiring to the
   "rough transcription" flag in the UI later.

### Open questions for Matt
- **Which model ships as the default?** (see recommendation above)
- Should the app expose a model picker in Settings, or decide automatically from
  detected hardware? A machine with no usable GPU would need `small` to keep up
  at all — but `small` gets county names wrong, which may make "no GPU" simply
  unsupported. Worth deciding before Phase 4.
- Do you want to switch SDRTrunk back to CBR now that VBR is proven to work, or
  leave it? No longer a correctness issue either way.
