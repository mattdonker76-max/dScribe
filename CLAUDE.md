# dScribe — SDR Radio Traffic Transcriber

## What this project is
**dScribe** is a **free** Windows 11 desktop app that transcribes analog and P25 radio traffic recorded by SDR software (e.g., SDRTrunk). It watches a recordings folder, transcribes new audio with Whisper on the user's GPU, maps talkgroup IDs to names, raises keyword alerts, and provides search, statistics, and daily digests. It is a ground-up C# rewrite of a working Python app, published by **Donker Cyber Works** (donkercw.com) to build the company's credibility — adoption is the goal, not revenue.

Working references at the repo root: `STATUS.md` (audited project state), `MAP.md` (where things live, what ships, what's unverified), `SESSION-NOTES.md` (session-by-session log — read it first).

## About the developer (important)
Matt is experienced with the problem domain and built the Python original, but is **new to C# and .NET**. Therefore:
- Explain what you're doing and why, in plain language, as you go.
- Discuss a new feature before writing it; once agreed, build without check-ins.
- Prefer simple, conventional solutions over clever ones.
- When something fails, explain the cause, not just the fix.

## Commands
- **Build & run the app (Debug, unpackaged):** `dotnet build src\RadioTranscriber.App\RadioTranscriber.App.csproj -p:Platform=x64`, then run `src\RadioTranscriber.App\bin\x64\Debug\net9.0-windows10.0.19041.0\RadioTranscriber.App.exe`. Debug is deliberately unpackaged so it launches straight from `bin\`; packaged-only behaviour (StartupTask, package identity) only exists in the installed Release MSIX.
- **Tests:** `dotnet test tests\RadioTranscriber.Core.Tests`. One class or test: add `--filter "FullyQualifiedName~RecentFeedTests"`. Tests that need real recordings **skip visibly** unless clips exist under `Radio-Data\` (or `RT_SAMPLE_AUDIO` points at some) — a skip is not a pass.
- **Release build + MSIX:** `dotnet publish src\RadioTranscriber.App\RadioTranscriber.App.csproj -c Release -r win-x64 -p:Platform=x64 -p:GenerateAppxPackageOnBuild=true` — output under `bin\x64\Release\...\win-x64\`, package under `AppPackages\`. `tools\build-signed-package.ps1` does the same and test-signs it (run `tools\make-test-cert.ps1` once first). After **every** Release build, run `tools\ui-tests\dpi-check.ps1` — DPI awareness can be lost silently (a stale `obj\x64` after a manifest override will do it) and the symptom is dead mouse input on scaled monitors only.
- **UI verification:** scripts in `tools\ui-tests\` — read its README before running or writing one; they steal focus and the README's trap list is long and hard-won. They default to the Debug exe; pass `-Exe` to test Release.
- **Engine diagnostics / benchmarks:** `RadioTranscriber.EngineProto` is a CLI (`--check-system`, `--backend cpu|vulkan`); `tools\run-benchmark.ps1` runs the full model×backend matrix (one process per combination — whisper.cpp holds its native backend for the life of the process).
- **Whisper models:** `tools\get-models.ps1` (~4.9 GB, not in git; this repo uses `models\` at the root, not the app default).

## Project layout
Four projects in `RadioTranscriber.sln`: **Core** (all engine, pipeline, and data logic — no UI types), **App** (WinUI 3 interface only; references Core), **EngineProto** (standalone benchmark/diagnostic CLI), and the test project (covers Core only). If logic can live in Core, it should — that is what makes it testable by `dotnet test`.

## Licence — not yet chosen; the repository is PUBLIC
The GitHub repository was made public on 2026-12-02 (Matt's decision, so it can be linked from a resume). It no longer waits on a lawyer. Apache-2.0 is still the intended licence, chosen over MIT for the explicit patent grant and over GPL because GPL triggers legal review at exactly the organisations dScribe exists to reach. Until Matt picks one, there is no LICENSE file, so the code is all rights reserved. Because the repo is public, never commit real recordings, transcripts, digests, databases or anything else carrying names, addresses or incident details from public-safety radio, and never commit secrets.

## Agreed architecture (decided — do not relitigate without asking Matt)
- **UI:** WinUI 3 (Windows App SDK), **.NET 9**, x64. Dark only, DCW palette (`Themes/Palette.xaml` — every colour the product shows anywhere lives there, including the HTML reports' light scheme). System font, deliberately: the brand faces (Tektur/Outfit) were tried in the UI and reverted for legibility; they live in `brand/fonts/` and appear only in the exported HTML reports, embedded as subset WOFF2.
- **Transcription:** Whisper.net (whisper.cpp bindings), GPU via **Vulkan** (Intel Arc — no CUDA). NPU support intentionally dropped.
- **GPU is REQUIRED — no CPU fallback for shipping.** CPU benchmarked at 0.3–0.4× real time on every model worth shipping, so a CPU-only machine falls permanently behind the radio. The CPU backend exists only in `EngineProto` (`--backend cpu`) as a benchmarking tool; the app ships only `Whisper.net.Runtime.Vulkan`. `SystemCapabilities.Check()` gates startup; `--check-system` prints a diagnostic. Anywhere system requirements are stated, they must say a Vulkan-capable GPU.
- **Default model: large-v3-turbo.** Matches large-v3 accuracy at ~2× speed. The `small` model is deliberately not offered (transcribed "El Paso County" as "Mail Paso County"). See `SESSION-NOTES.md` for benchmarks. Note: the catalog also offers `large-v3-turbo-q5`, which SESSION-NOTES marks "not recommended" — an open inconsistency.
- **Audio decode:** NAudio (WAV + MP3). **Do not add ffmpeg** — and the reason is capability, not licensing: when three real recordings were quarantined, ffprobe read two of them fine (so did NAudio, on retry conditions) and refused the third with the same no-valid-frames verdict NAudio gave. ffmpeg would have fixed zero of the three. NAudio decodes Matt's real VBR files completely, verified against MP3 frame counts.
- **Storage:** SQLite via Microsoft.Data.Sqlite, WAL, single DB file in `%LOCALAPPDATA%\RadioTranscriber\`. Writes are one transaction per clip, upsert-by-filename, so reprocessing is idempotent.
- **Tests:** `tests/RadioTranscriber.Core.Tests`, xUnit, `dotnet test`, sub-second. Core logic only; the running app is covered by the scripts in `tools/ui-tests` (see its README for the hard-won harness traps). Committed synthetic audio fixtures in `tests/.../Fixtures` (real recordings are real public-safety traffic and are never committed). **Every fix is proven by watching the test fail without it.**
- **Packaging: MSIX only.** `tools/Installer` is retired. The package is built unsigned today; **code signing via Certum** (not Azure Trusted Signing — DCW LLC is too new to qualify until ~Aug 2029) happens when distribution from donkercw.com begins. The manifest `Publisher` is still the placeholder `CN=RadioTranscriberTest` and must exactly match the Certum certificate subject when issued. Certs max out at 460 days, so signing is an annual task. SmartScreen reputation builds over weeks after launch; early soft warnings are expected.
- **Distribution:** free download from **donkercw.com** (site not yet published), with a published SHA-256 per release. No store, no licence keys, no trial mode, no payment processor.

## Where the project stands
Phases 1–4 of the original roadmap (engine, watcher, data layer, WinUI UI) are **done**. Phase 5 (packaging) is partly done: the MSIX builds and is inventoried, signing and auto-update remain. There is no Phase 6 licensing work — dScribe is free. Current work is hardening (failure recovery, logging) and brand assets (icons, splash, nav mark are still placeholder art). `STATUS.md` §3–4 lists what's ready to build and what's blocked on Matt.

## Domain knowledge / hard-won lessons
- **SDRTrunk filename format:** `YYYYMMDD_HHMMSS<SystemName>__TO_<talkgroupID>_FROM_<radioID>.wav|mp3`. Conventional/analog recordings lack TO_/FROM_ and are identified by channel name. A version suffix (`_V2`) appears when two calls land in the same second. `RecordingFilename.Parse` never throws — an unrecognised name is still a file worth transcribing.
- **Never trust an MP3's reported length.** NAudio's `TotalTime` is derived from average bitrate and overestimates badly on VBR (measured: claimed 23.8 s for 15.4 s of audio). `AudioPipeline` counts frames and verifies every decode against them. The decode-length canary needs an absolute tolerance floor (~100 ms), not just a percentage — the MPEG encoder delay is a constant 528 samples and flat percentages false-alarm on short clips.
- **Pipeline order:** decode → trim silence → normalize → transcribe. Clips under ~1 s are padded (Whisper hallucinates on very short input).
- **Watchdog:** per-clip timeout at max(30 s, 4× clip length), partial results flagged "rough". Anything that makes a clip *wait* must happen before that clock starts.
- **Failure signatures differ and want opposite handling:** `EndOfStreamException` from the frame counter = truncated/half-written file → worth retrying with backoff. Media Foundation `0xC00D36C4` = no valid MPEG frames = real corruption → quarantine immediately with an error naming the problem.
- **Conversation threading:** group by talkgroup/channel with a 2-minute gap rule.
- **Talkgroup Excel import:** columns "Talk Group" and "Description"; auto-categorize by keywords. Alert keywords are user-editable (Settings), matched word-bounded and separator-flexible ("code 3" finds "code-3"); only High priority makes noise.
- **Audio retention:** by days or by size cap, cleanup only touches `Transcribed`; transcripts note expired audio. "Expired" (retention did it) and "missing" (something else did) are shown as different states.
- **WinUI traps that cost real time:** a hand-built project gets no `app.manifest` and is DPI-unaware (dead mouse wheel on secondary monitors); `Unloaded` is not reliably paired with subscription (leaked handlers duplicated feed cards); events raised off-thread crash unmarshalled UI subscribers (`RPC_E_WRONG_THREAD` on close) — subscribers marshal themselves; `DisplayArea.FindAll()` cannot be `foreach`ed; XML comments (XAML, csproj) cannot contain `--`.

## Legal/IP constraints (non-negotiable)
- Do **not** bundle, embed, or ship any RadioReference data. Users import their own talkgroup files.
- Do **not** use "SDRTrunk" in the product name, namespace, or marketing copy. Compatibility references in docs are fine.
- Radio codes (10-codes etc.) must be user-supplied/editable, not shipped as licensed content.
- **No GPL/LGPL dependencies.** Flag any new dependency's licence before adding it. (Bundled fonts are SIL OFL 1.1 — permissive, notices in `THIRD-PARTY-NOTICES.md`, currently scoped to the HTML exports.)
- All processing stays local — no cloud transcription, no telemetry. Privacy is a core property, and the exported digests carry third-party personal data from public-safety radio; treat anything that moves them off-machine as a decision for Matt.

## Development environment
- Dell laptop: Core Ultra 9 288V, Intel Arc 140V (16 GB), 32 GB RAM, Windows 11 Home. Three monitors, mixed DPI (150/100/150%) — display enumeration order is not stable between runs.
- .NET SDK 9.x, git, Vulkan loader with Intel ICD. No Visual Studio — everything builds with the `dotnet` CLI. **Always pass `-p:Platform=x64`** or output lands in the wrong folder tree.
- Whisper models are not in git: `tools\get-models.ps1` (~4.9 GB). Matt's live data is under `Radio-Data\` (gitignored) and settings point at repo-local folders, not the defaults.

## Working style
- Small, verifiable steps. Build and run frequently; commit after each working milestone; push to both remotes (`origin` = private GitHub, `onedrive` = bare repo backup).
- A UI test that cannot fail on demand is not evidence. Prove fixes by A/B.
- End each session by updating `SESSION-NOTES.md` — the next session starts by reading it.
