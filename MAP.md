# dScribe — map

Facts as at 2026-08-15, commit `2bc3ce3`. No plans, no history.

---

## 1. Where things live

**App data — `%LOCALAPPDATA%\RadioTranscriber\`** (`Core/Data/Database.cs:48`)

| File | Defined in |
|---|---|
| `transcriptions.db` | `Database.cs:50` |
| `settings.json` | `App/Services/AppSettings.cs:192` |
| `alerts_config.json` | `AppSettings.cs:196` — **absent on disk** |
| `radio_codes.json` | `Core/RadioCodes.cs:47` |
| `crash.log` | `App/App.xaml.cs:88` |

**Models** — default `%LOCALAPPDATA%\RadioTranscriber\Models` (`Core/Models/ModelManager.cs:64`) — **does not exist**.
In use: `C:\_RadiotoWeb\transcriber-cs\models`, 5 files, 6.3 GB. `models.json` is not present there, so `ModelCatalog.BuiltIn` is in force.

**Recordings** — default `Documents\dScribe` (`Core/Recordings/RecordingFolders.cs:64`) — **does not exist**.
In use: `C:\_RadiotoWeb\transcriber-cs\Radio-Data`, subfolders `Live`, `Transcribed`, `Failed`, `Daily Digest` (`RecordingFolders.cs:29-32`).

**Name split.** Everything under app data, the registry value `RadioTranscriber` (`StartupRegistration.cs:30`), the startup `TaskId`, the MSIX `Identity Name` and the assembly names all say **RadioTranscriber**. Only the recordings default root says **dScribe**.

**Nothing is stranded.** Neither `Documents\Radio Transcriber` nor `Documents\dScribe` exists, so the default-root change never applied to real data.

---

## 2. What ships

MSIX built 2026-08-15 from `2bc3ce3`, unsigned:
`AppPackages\RadioTranscriber.App_1.0.0.0_x64_Test\RadioTranscriber.App_1.0.0.0_x64.msix`

**122.8 MB packed, 328.4 MB expanded, 652 files.**

| Largest entries | MB |
|---|---|
| `runtimes\vulkan\win-x64\ggml-vulkan-whisper.dll` | 55.3 |
| `Microsoft.Windows.SDK.NET.dll` | 23.7 |
| `onnxruntime.dll` | 20.7 |
| `DirectML.dll` | 17.8 |
| `Microsoft.ui.xaml.dll` / `System.Private.CoreLib.dll` | 14.6 each |
| `System.Windows.Forms.dll` | 13.1 |

**Non-Windows binaries present:** `runtimes\macos-arm64` (2.8 MB, 6 `.dylib`), `runtimes\macos-x64` (2.3 MB, 5 `.dylib`), `ggml-metal.metal` (0.43 MB). The strip target (`Core.csproj:60-73`) matches `/linux-`, `/osx-`, `/android-`, `/ios-` and does not match `macos-`.

**Other platform runtimes present** on an x64 build: `win-arm64` 1.8 MB, `win-x86` 1.6 MB.

**No font files.** 13 placeholder tile/splash PNGs from `Assets`, all dated 2026-08-12.

**HTML reports** (`Core/Export/HtmlReport.cs:33`): `font-family:Segoe UI,Arial,sans-serif`. No `@font-face`, no embedded asset, no external URL — nothing is fetched when a report is opened.

**Models offered** (`Core/Models/ModelCatalog.cs`): `large-v3-turbo` (:102), `large-v3-turbo-q8` (:112), `large-v3-turbo-q5` (:121), `large-v3` (:132).
`small` is excluded by comment at `:90`. `SESSION-NOTES.md:397` states **"q5_0 is not recommended"**; `large-v3-turbo-q5` is offered.

---

## 3. What the data says

| Measure | Value |
|---|---|
| `transcriptions` rows | 2,634 |
| `transcription_search` rows | 2,634 — in step |
| `PRAGMA integrity_check` | `ok` |
| `Live` files | 243, none with rows |
| `Transcribed` files | 1,189, **all 1,189 have rows** |
| `Failed` files | 3, none with rows |
| Rows with `audio_expired = 1` | 1,000 |
| Rows with `audio_expired = 0` and file missing | **445** |
| …by recorded date | 08-09: 2 · 08-10: 3 · 08-11: 325 · 08-12: 115 |
| Mode | Trunked 2,634 · Conventional 0 · Unknown 0 |
| Patched talkgroups (`is_patch=1`) | 49 |
| Watchdog fired (`rough=1`) | 10 |
| Empty transcripts | 10 |
| Rows with no radio id | 199 |
| Alerts | High 14 · Medium 48 · Low 12 · acknowledged 2 |
| Talkgroups | 2,990 (2,989 categorised) |
| Named radios / with notes | 1 / 1 |
| Distinct systems | 2 |
| Transcripts containing non-ASCII | 4 |

**Pipeline state:** latest recording 2026-08-14 22:09:33; latest `processed_at` 2026-08-15 01:51:26; clock 2026-08-15 17:34.
The 243 files in `Live` were all written in a 13-minute window on 08-14. Nothing has been recorded for ~19 hours and monitoring is not running. The pipeline is **stopped, not behind**.

**Test suite:** 101 passed, 0 failed, 0 skipped.

---

## 4. What is unverified

**Never executed — with evidence**

| Path | Evidence |
|---|---|
| Conventional / analog recordings | 0 rows with mode `Conventional` |
| No-GPU / no-Vulkan startup gate | this machine reports a working Vulkan adapter |
| User-defined alert keywords | `alerts_config.json` absent; only built-in defaults have ever been in force |
| Size-based retention | `retentionMode = days` |
| Daily digest | `dailyDigestEnabled = false`; `Daily Digest` holds 0 files |
| Automatic backup | `autoBackupEnabled = false`; `Backups` folder does not exist |
| Auto-start monitoring | `autoStartMonitoring = false` |
| Start with Windows | no `Run` key entry for this app |
| Model download | default model folder does not exist; models were placed by hand |
| WAV input, stereo downmix, >2 channels | every recording is 16 kHz mono MP3 |
| MSIX install and first run | package built for the first time today, unsigned |
| Session-end handling | no `WM_QUERYENDSESSION` / `WM_ENDSESSION` code exists |

**Unknown — would need more information**

- Why 1,000 rows are marked `audio_expired = 1` when the setting is 30 days and the data spans six.
- Whether all 445 missing-audio rows come from the 2026-08-12 incident. Nothing records when or why audio was removed; retention sets `audio_expired = 1`, and these are `0`, so they were removed outside the app.
- What role `tools/Installer` now plays.

**Requires a human — no script covers these**

| Check | What the human does |
|---|---|
| Second launch raises the existing window | Launch twice and watch. `SetForegroundWindow` cannot succeed from a script; this machine's foreground lock timeout is 2147483647 |
| File pickers | Choose files on the Transcribe Files page; export and import the unit logbook |
| Toast notification and alert sound | Trigger a high-priority keyword and confirm both fire |
| Tray menu | Open, Start/Stop, Exit from the notification area |
| MSIX install | Install the package and launch the installed app |
| Layout and legibility | Look at it |
