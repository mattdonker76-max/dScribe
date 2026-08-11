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

### Model selection — built this session
Matt chose Turbo as the default and asked how to future-proof against a future
v4. The answer implemented: **a model reference is a string, never an enum.**

Three ways to get a model, in increasing order of future-proofing:
```
--model large-v3-turbo            catalog id
--download large-v3-turbo-q8      fetch a catalog model
--model C:\path\to\ggml-v4.bin    ANY ggml file, catalog or not
```
The last is the real escape hatch — the day a v4 ships, a user downloads it and
points the app at it with no release from us. Verified: `ggml-small.bin` is
deliberately *not* in the catalog, yet the app finds it, reads its header, and
reports "Multilingual Whisper model (v1/v2 family)" correctly.

| File | Role |
|---|---|
| `Models/ModelCatalog.cs` | JSON-backed model list; compiled-in default, explicit (never background) refresh from a URL |
| `Models/ModelDownloader.cs` | Resumable, SHA-256 verified, atomic. Reports via `IProgress<T>` |
| `Models/ModelManager.cs` | Header validation, resolution, actionable errors |
| `ModelCommands.cs` | Console front-end — presentation only |

**Phase 4 note:** the WinUI model picker should bind to these same services.
`IProgress<DownloadProgress>` is the seam — swap the console progress bar for a
XAML one. Do not reimplement the logic behind the UI.

**Phase 5 note:** MSIX install directories are **read-only**, so models cannot
live next to the .exe and must not be bundled (nobody wants a 3 GB installer).
`ModelManager.DefaultModelFolder` puts them in `%LOCALAPPDATA%\RadioTranscriber\Models`.
This forces a first-run "download a model" step, which is wanted anyway.

**The one honest limit:** a genuinely new *architecture* may need a newer
whisper.cpp than the bundled one — large-v3-turbo needed exactly that when it
launched. Can't be prevented. `ModelManager.ExplainLoadFailure` turns it into
"this model needs a newer engine, please update the app" instead of a native
crash. Fix is a Whisper.net version bump.

### Quantization evidence
Both quantized Turbo variants were downloaded through our own downloader and
benchmarked on the same 25 clips.

| Model | Size | GPU xRT | Transcripts identical to full Turbo |
|---|---|---|---|
| Turbo (full) | 1.5 GB | 6.0× | — |
| Turbo q8_0 | 834 MB | 6.6× | **22 / 25** |
| Turbo q5_0 | 547 MB | 6.9× | 14 / 25 |

q8_0 is a genuinely cheap win — 46% smaller, slightly *faster*, near-identical
output. **q5_0 is not recommended**: it reintroduces the same failure that
disqualified `small`, splitting "Carefree Circle" into "Care Free Circle", which
breaks address search. Both catalog descriptions now state these numbers rather
than making vague claims.

Interesting: q5 was *better* on one clip — "Colorado Temp-Tag" where full Turbo
said "Temp Tech". On a traffic stop, temp tag is almost certainly correct.
Quantization damage is not uniformly downward, which is why per-clip comparison
matters more than a single accuracy score.

### Gotcha found and fixed
`.gitignore` had `models/` unanchored. Git applies such patterns at *every*
level, so it also matched `src/RadioTranscriber.EngineProto/Models/` and
silently excluded the three model-management source files. A fresh clone would
not have compiled. Fixed by anchoring to `/models/`; verified by cloning to a
temp folder and building clean. **Anchor directory ignores with a leading slash.**

### What's in the repo
```
src/RadioTranscriber.EngineProto/
  AudioPipeline.cs        decode → normalize → trim silence (librosa-matched)
  TranscriptionEngine.cs  Whisper.net wrapper, backend pinning, watchdog
  ModelCommands.cs        console front-end for model management
  Models/
    ModelCatalog.cs       the model list (data, not code)
    ModelDownloader.cs    resumable + verified downloads
    ModelManager.cs       validation, resolution, custom paths
  Program.cs              CLI + benchmark harness
tools/
  get-models.ps1          downloads models (~4.9 GB, gitignored)
  run-benchmark.ps1       runs the 6-way matrix, writes CSV
benchmark-results/        raw CSVs (gitignored)
```

Try the model management:
```
EngineProto --list-models
EngineProto --download large-v3-turbo-q8
EngineProto --model large-v3-turbo --input <folder> --count 25
```
Code is commented for a C# newcomer — it explains the C# idioms as well as the
domain reasoning.

Run it:
```
dotnet build RadioTranscriber.sln -c Release
.\tools\run-benchmark.ps1 -Count 25
```

### Next session — Phase 2 (engine complete)
1. Folder watcher over the recordings directory.
3. Filename parsing: `YYYYMMDD_HHMMSS<System>__TO_<tg>_FROM_<radio>.wav|mp3`,
   plus conventional/analog detection (no TO_/FROM_, identified by channel name).
4. Alert keyword matching (high/medium/low), ported from `alert_manager.py`.
5. Watchdog is already implemented in `TranscriptionEngine`; needs wiring to the
   "rough transcription" flag in the UI later.

### DECIDED: GPU required, no CPU fallback
Matt's call, 2026-08-11: **support PCs with GPUs only.** CPU measured 0.3–0.4×
real time on every shippable model, so a CPU-only machine falls permanently
behind and never recovers.

Implemented in `SystemCapabilities.cs`:
- Detects the Vulkan runtime and enumerates display adapters with a registered
  Vulkan ICD, reporting the GPU name and driver version.
- Gates startup when `--backend vulkan`, with an explanation in user terms.
- `--check-system` prints a full diagnostic — the thing to ask a user to paste
  when they report "it won't start".

Three distinct failure messages, because the fixes differ: no GPU at all
("requires a GPU"), GPU but no Vulkan runtime ("update your graphics driver"),
and GPU with no ICD registered ("install the latest driver").

This also fixed a message that was actively wrong. Before the check existed, a
Vulkan load failure surfaced as *"this model may need a newer engine"* — which
on a GPU-less machine would send the user chasing an app update that could never
help. `ModelManager.ExplainLoadFailure` now names both possible causes and
points at `--check-system`.

`--backend cpu` still works as a development and benchmarking tool and
deliberately skips the GPU gate. It must never become a user-facing fallback.

**Not yet verified:** the negative path (no GPU / no Vulkan) has not been
exercised on real hardware, since this machine has a working Arc GPU and I would
not alter the registry to fake it. The logic is straightforward but untested —
worth checking on a GPU-less VM before release.

**Phase 6:** sales-page system requirements must state a Vulkan-capable GPU.

### Open questions for Matt
- Should the catalog-refresh URL point somewhere real? The code supports it and
  it is wired to be explicit/user-triggered only, but no URL is configured yet.
  Not needed until there is a model worth adding mid-release.
- Minimum VRAM is unknown. Turbo is 1.5 GB of weights and the Arc 140V has 16 GB
  shared, so it is untested at the low end. If a 4 GB GPU is a target, q8 (834 MB)
  or q5 (547 MB) may be the real minimum-spec answer — worth testing before
  publishing requirements.
- Do you want to switch SDRTrunk back to CBR now that VBR is proven to work, or
  leave it? No longer a correctness issue either way.
