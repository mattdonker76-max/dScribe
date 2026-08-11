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
- **UI:** WinUI 3 (Windows App SDK), .NET 8
- **Transcription:** Whisper.net (whisper.cpp bindings). GPU via **Vulkan** backend (Intel Arc — no CUDA), CPU fallback. NPU support is intentionally dropped.
- **Audio decode:** NAudio (WAV + MP3). This replaces ffmpeg deliberately to avoid GPL licensing issues. **Do not add ffmpeg.**
- **Storage:** SQLite via Microsoft.Data.Sqlite. Single DB file in app data. Replaces the JSON files of the Python version.
- **Packaging:** MSIX, code signing via Azure Trusted Signing, auto-update.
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
- **Audio input:** SDRTrunk should record CBR 32 kbps MP3 (VBR caused silent decode truncation in the Python app — the single worst bug). Handle both WAV and MP3.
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
- Check for .NET 8 SDK and Visual Studio 2022 with the Windows App SDK / WinUI workload; help Matt install anything missing before starting Phase 1.

## Working style
- Small, verifiable steps. Build and run frequently.
- Commit to git after each working milestone with clear messages.
- At the end of each session, update `SESSION-NOTES.md` in this folder with what was done, what's next, and any open questions — the next session starts by reading it.
