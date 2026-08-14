# SDR Radio Traffic Transcriber — C# Rewrite

## What this project is
A commercial Windows 11 desktop app that transcribes P25 radio traffic recorded by SDR software (e.g., SDRTrunk). It watches a recordings folder, transcribes new audio with Whisper, maps talkgroup IDs to names, raises keyword alerts, and provides search, statistics, and daily digests. This is a ground-up C# rewrite of a working Python app, intended for sale.

## About the developer (important)
Matt is experienced with the problem domain and built the Python original, but is **new to C#, .NET, and commercial software development**. Therefore:
- Explain what you're doing and why, in plain language, as you go.
- Ask before making significant architectural decisions.
- Prefer simple, conventional solutions over clever ones.
- When something fails, explain the cause, not just the fix.

## Reference implementation
The working Python app lives at `C:\_RadiotoWeb\sdr_transcriber 2`. It is the source of truth for features and behavior. Key files:
- `sdr_transcriber_gui_v2.py` — main GUI, transcription engine, processing pipeline
- `talkgroup_manager.py` — Excel talkgroup import, auto-categorization
- `alert_manager.py` — keyword alerts (high/medium/low), sounds, notifications
- `stats_manager.py` — statistics, storage management
- `config.json`, `alerts_config.json` — settings shape

Do not modify the Python app. Read it for reference only.

## Agreed architecture (decided — do not relitigate without asking Matt)
- **UI:** WinUI 3 (Windows App SDK), **.NET 9** (changed from .NET 8 on 2026-08-11: .NET 8 support ends November 2026 and this is a product being built for sale; .NET 9 is what the installed SDK targets natively and WinUI 3 supports it fully)
- **Transcription:** Whisper.net (whisper.cpp bindings). GPU via **Vulkan** backend (Intel Arc — no CUDA). NPU support is intentionally dropped.
- **GPU is REQUIRED — decided 2026-08-11. There is no CPU fallback for shipping.** Benchmarks measured CPU at 0.3–0.4× real time on every model worth shipping, so a CPU-only machine falls permanently further behind the radio and never catches up. `small` would keep up but transcribed "El Paso County" as "Mail Paso County", so trading accuracy for CPU viability is not acceptable either.
  - The CPU backend still exists behind `--backend cpu`, but **only as a development and benchmarking tool.** It is not a supported way to run the app and must never be offered as a user-facing fallback.
  - `SystemCapabilities.Check()` gates startup and explains failures in user terms. Run `--check-system` for a diagnostic report.
  - **Sales-page system requirements (Phase 6) must state a Vulkan-capable GPU.**
- **Default model: large-v3-turbo.** Matches large-v3 accuracy at ~2× the speed. See `SESSION-NOTES.md` for the evidence and the quantization comparison.
- **Audio decode:** NAudio (WAV + MP3). This replaces ffmpeg deliberately to avoid GPL licensing issues. **Do not add ffmpeg.**
- **Storage:** SQLite via Microsoft.Data.Sqlite. Single DB file in app data. Replaces the JSON files of the Python version.
- **Packaging:** MSIX, auto-update. **Code signing via Certum, NOT Azure Trusted Signing — decided 2026-08-14.** Azure Trusted Signing requires a US/Canada organization with 3+ years of verifiable operating history; Donker Cyber Works LLC is brand-new (formed Aug 2026), so it cannot qualify until ~Aug 2029 (calendar note exists to revisit then). Certum OV code signing is ~$110–225/yr with SimplySign cloud signing included (no USB hardware token needed). Practical consequences:
  - The `Publisher` in `Package.appxmanifest` is still the placeholder `CN=RadioTranscriberTest` and must be changed to **exactly match the Certum certificate subject** once the cert is issued. Do not wire anything to an Azure Trusted Signing subject.
  - Since March 2026, code signing certs max out at 460 days validity — treat signing as an **annual renewal** cost/task regardless of vendor.
  - Even signed, SmartScreen reputation builds from download volume over weeks; early users may see a soft warning that fades. Expected, not a bug.
- **Licensing/sales:** Paddle or LemonSqueezy (merchant of record) — integration comes in the final phase.

## Roadmap phases
1. **Engine prototype (CURRENT PHASE):** Whisper.net + NAudio pipeline. Decode a sample recording, trim silence, normalize, transcribe, print timing. **Benchmark on the Arc 140V GPU vs CPU** — this is the go/no-go milestone. Target: comfortably faster than real time.
2. **Engine complete:** folder watcher, SDRTrunk filename parsing, trunked vs conventional auto-detect, watchdog timeout/cancel, alert keyword matching.
3. **Data layer:** SQLite schema (transcriptions, talkgroups, radio IDs, alerts, stats), migration importer for the Python app's JSON data.
4. **UI:** WinUI 3 pages mirroring v2 — Dashboard, Transcripts (conversation threads + cards), Alerts, Statistics, Settings, Unit Logbook. Muted "Mockup A" styling.
5. **Packaging:** MSIX, signing, auto-update.
6. **Licensing:** Paddle/LemonSqueezy license keys, trial mode.

Optional later: RadioReference SOAP API integration (users supply their own premium credentials; app key required; keep Excel import as fallback).

## Domain knowledge / hard-won lessons from the Python version
- **SDRTrunk filename format:** `YYYYMMDD_HHMMSS<SystemName>__TO_<talkgroupID>_FROM_<radioID>.wav|mp3`. Conventional/analog recordings lack TO_/FROM_ and are identified by channel name instead.
- **Audio input:** Handle both WAV and MP3. In the Python app, VBR MP3 caused silent decode truncation — the single worst bug — because libsndfile estimated length from the first frame's bitrate; the workaround was CBR 32 kbps plus an ffmpeg decode path.
  - **Verified 2026-08-11 (C# rewrite):** this does *not* reproduce with NAudio. Matt's actual recordings are VBR (8–128 kbps within a single file, 16 kHz mono) and NAudio decodes them completely. Confirmed against MP3 frame counts, which are exact ground truth. The C# pipeline reads to end-of-stream and never trusts a reported length, and verifies every decode against a frame count so a truncation can't pass silently again.
  - **Do not trust NAudio's `TotalTime` on MP3** — it is derived from an average bitrate and overestimates badly on VBR (observed: claimed 23.8 s for a file holding 15.4 s). Use `AudioPipeline.ExpectedDurationOf`, which counts frames.
- **Pipeline order that works:** decode → trim leading/trailing silence → normalize → transcribe.
- **Watchdog:** transcriptions occasionally hang or produce garbage on noisy clips; a per-file timeout with cancel, plus flagging "rough" transcriptions, is required behavior.
- **Conversation threading:** group transcriptions into threads by talkgroup/channel with a 2-minute gap rule.
- **Talkgroup Excel format:** columns "Talk Group" and "Description"; auto-categorize by keywords (sheriff/police/fire/public works/other).
- **Audio retention:** configurable (0/1/7/14/30 days) with cleanup; transcripts note when audio has expired.

## Legal/IP constraints (non-negotiable)
- Do **not** bundle, embed, or ship any RadioReference data. Users import their own talkgroup files or (later) use their own RR subscription via the API.
- Do **not** use "SDRTrunk" in the product name, namespace, or marketing copy. Referring to compatibility ("works with SDRTrunk recordings") in docs is fine.
- Radio codes (10-codes etc.) must be user-supplied/editable, not shipped as licensed content.
- Keep all dependencies MIT/BSD/Apache-licensed. No GPL/LGPL. Flag any new dependency's license before adding it.
- All processing stays local on the user's machine — no cloud transcription, no telemetry without explicit opt-in. Privacy is a selling point.

## Development environment
- Dell laptop: Intel Core Ultra 9 288V (Lunar Lake), Intel Arc 140V GPU (16GB), 32GB RAM, Windows 11 Home.
- **Verified installed (2026-08-11):** .NET SDK 9.0.302, git 2.52.0, Vulkan loader 1.4.313 with the Intel Arc ICD registered (via the display-class registry key `VulkanDriverName`, not the legacy `HKLM\SOFTWARE\Khronos\Vulkan\Drivers` key, which is empty on this machine and is *not* a sign of a problem).
- **Not installed:** Visual Studio 2022. Not needed until Phase 4 (WinUI/XAML) — Phases 1–3 build fine with the `dotnet` CLI.
- Whisper models are not in git. Run `tools\get-models.ps1` on a fresh clone (~4.9 GB).

## Working style
- Small, verifiable steps. Build and run frequently.
- Commit to git after each working milestone with clear messages.
- At the end of each session, update `SESSION-NOTES.md` in this folder with what was done, what's next, and any open questions — the next session starts by reading it.
