# dScribe

[![tests](https://github.com/mattdonker76-max/dScribe/actions/workflows/tests.yml/badge.svg)](https://github.com/mattdonker76-max/dScribe/actions/workflows/tests.yml) [![licence: Apache-2.0](https://img.shields.io/badge/licence-Apache--2.0-blue)](LICENSE)

**A Windows 11 desktop app that turns recorded radio traffic into searchable text, on the user's own GPU.**

![dScribe dashboard showing call counts, monitoring controls and a feed of recently transcribed radio traffic](docs/screenshot.png)

dScribe watches the folder where SDR software (such as SDRTrunk) saves analog and P25 radio recordings. It transcribes each new call with OpenAI's Whisper speech model running locally, labels it with the talkgroup's name, raises alerts on keywords, and builds search, statistics and daily digest reports from the results. Nothing is sent to the cloud.

It is a ground-up C# / .NET rewrite of a working Python tool I built earlier, published by Donker Cyber Works.

## Features

- **Hands-off monitoring.** It picks up new recordings as they land, transcribes them, and files each clip under Transcribed or Failed.
- **Local GPU transcription.** Whisper (via whisper.cpp / Whisper.net) runs on the Vulkan backend, so it works on Intel Arc, AMD and NVIDIA GPUs without CUDA.
- **Talkgroup and unit mapping.** Radio IDs become readable names, and a unit logbook can be imported and exported as CSV.
- **Keyword alerts.** Users can edit the keyword rules, and changes reload live without restarting.
- **Search and statistics.** Full-text search over every transcript, with per-talkgroup and per-unit counts.
- **Daily digests.** Self-contained HTML and CSV reports that make no external requests when opened.
- **Resilient processing.** A recovery sweep retries transient failures, quarantines files whose audio is actually corrupt, and reprocessing is idempotent (one transaction per clip, upsert by filename).
- **Transcribe Files page.** Batch-transcribe recordings outside the watched folder.

## Tech stack

| Area | Choice |
|---|---|
| UI | WinUI 3 (Windows App SDK), .NET 9, x64 |
| Speech-to-text | Whisper.net (whisper.cpp) on the Vulkan GPU backend; default model `large-v3-turbo` |
| Audio decoding | NAudio (WAV and MP3, including VBR) |
| Storage | SQLite (Microsoft.Data.Sqlite) in WAL mode, with a full-text search index |
| Tests | xUnit, 144 tests, under a second to run |
| Packaging | MSIX |

## Project layout

```
src/
  RadioTranscriber.Core/        engine, pipeline, data, alerts, export (no UI types)
  RadioTranscriber.App/         WinUI 3 interface; references Core
  RadioTranscriber.EngineProto/ CLI for system checks and model/backend benchmarks
tests/
  RadioTranscriber.Core.Tests/  unit tests for Core, with synthetic audio fixtures
tools/                          model download, benchmarks, packaging, UI test scripts
```

Every piece of logic that can live in Core does, so that `dotnet test` can cover it without a UI.

## Building

Requirements: Windows 11, the .NET 9 SDK, and a **Vulkan-capable GPU**. The CPU is deliberately not supported because it benchmarked at only 0.3–0.4× real time, which falls permanently behind live radio.

```powershell
# Whisper models (~4.9 GB, not stored in git)
tools\get-models.ps1

# Build and run (Debug, unpackaged)
dotnet build src\RadioTranscriber.App\RadioTranscriber.App.csproj -p:Platform=x64
src\RadioTranscriber.App\bin\x64\Debug\net9.0-windows10.0.19041.0\RadioTranscriber.App.exe

# Tests
dotnet test tests\RadioTranscriber.Core.Tests

# Check that this machine can run it
dotnet run --project src\RadioTranscriber.EngineProto -- --check-system
```

## Privacy

Real recordings are public-safety radio traffic and are never committed. The test suite uses synthetic audio fixtures only. All transcription and storage happen on the local machine.

## Development history

- **Before:** a working Python version of the tool, which this C# app replaces.
- **11-16 August 2026:** the C# / WinUI 3 rewrite began. The commits from those days cover the Whisper engine prototype and benchmark, model management, the dashboard, data protection at session end and the DCW branding.
- **Late August to November 2026:** development continued on my own PC without being pushed. That work, mainly the reworked recovery sweep and processing pipeline, was committed in one go on 2 December 2026.
- **December 2026:** published on GitHub. From here on, the commit history is complete.

## Licence

[Apache License 2.0](LICENSE). See [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) for the components it uses.
