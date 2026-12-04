# Session Notes

## 2026-12-04 - Renamed to dScribe: folder, GitHub repo, commit email

- GitHub repo `transcriber-cs` is now **mattdonker76-max/dScribe** (public; old URLs redirect).
- Local folder `C:\_RadiotoWeb\transcriber-cs` is now **`C:\_RadiotoWeb\dScribe`**. Code, namespaces,
  the exe and `%LOCALAPPDATA%\RadioTranscriber` keep the RadioTranscriber name.
- Moved with it: `settings.json` (`recordingsRoot`, `modelFolder`) and the 247 `transcriptions.audio_path`
  rows in `transcriptions.db` now point at the new folder. Pre-change copies sit next to each file as
  `*.before-rename.bak`.
- Every commit was rewritten from the personal Gmail to **info@donkercw.com** (repo-local `user.email`
  set; dates and content unchanged) and force-pushed to origin and the OneDrive remote. The old history
  is in `OneDrive\RadioTranscriber-backups\dScribe-before-email-change-2026-12-04.bundle`.
- Older entries below mention `transcriber-cs`; they describe the setup at the time.
## 2026-08-16 - The pickers were never miswired; elevation breaks them

Matt's live test hit "Browse... does nothing" with COMException 0x80004005 in
crash.log, and the obvious diagnosis - the Phase 4 InitializeWithWindow trap -
was **wrong**. The audit found all 8 picker sites and all 5 ContentDialogs
correctly owner-wired; that lesson had propagated fully. The real cause:
**the old UWP pickers (`Windows.Storage.Pickers`) throw E_FAIL for any
elevated process** - they broker through a per-user shell service that refuses
elevated callers. Proven by A/B under UI automation: same build, elevated
launch fails every picker, medium-integrity launch opens fine. (Matt had run
the exe as administrator; so does the agent's shell, which is why it
reproduced on demand here.)

Fix: all dialogs now go through `Services/Pickers.cs`, wrapping the Windows
App SDK pickers (`Microsoft.Windows.Storage.Pickers`, in our 2.3.1) - owning
WindowId in the constructor, work at any elevation, no `FileTypeFilter("*")`
hack. Callers get plain paths. A picker that still fails shows a ContentDialog
instead of silently feeding crash.log from an async void handler.
`tools/ui-tests/picker-test.ps1` clicks all ten picker buttons **from an
elevated shell on purpose** and asserts a real file dialog appeared and
crash.log did not grow: 10/10.

Also: **session-end handling** (`Services/SessionEnd.cs`). Windows
shutdown/restart/sign-out does not run the Closing/Closed pipeline; the app
now answers WM_QUERYENDSESSION with TRUE immediately (never delays shutdown,
no ShutdownBlockReasonCreate) and uses WM_ENDSESSION to protect data only:
stop schedulers, stop monitoring, close the database. Proven by A/B with real
messages: cold kill strands a 49 KB WAL; with WM_ENDSESSION delivered first
the WAL is folded to 0 bytes while the process is still alive. Everything
else survives a kill by design (WAL mode, one transaction per clip, recovery
sweep re-delivers the in-flight clip next launch).

failures.log vs failures table reconciled for Matt: five log lines = one
memory-proof run, one agent verification, three Retry-button clicks (each
click wipes the table via ClearAllFailures and the re-failure re-records
fresh). Table is state after the latest judgment, log is history - consistent
by design.

**Brand art shipped** (`tools/make-brand-art.ps1`): every placeholder in
Assets/ replaced, rendered from the DCW emblem geometry (arc/shield/eye,
lifted verbatim from the site SVG) with GDI+ - regenerating is one command.
Eye-only at small sizes (simplified to solid almond + punched pupil; the full
iris detail turned to three blobs under 32px on a pixel proof sheet), full
emblem at 48+/tiles, emblem + dScribe-in-Tektur lockup on wide tile and
splash. Ico hand-packed (PowerShell trap: byte[] return unrolled -> 125-byte
ico of pure header; comma-return fix commented). Nav pane header carries the
eye above the wordmark; the beside-layout was captured and rejected (crowds
the hamburger). Content items needed CopyToOutputDirectory - Content alone
reaches only the MSIX package, and unpackaged ms-appx resolves against the
loose output folder. MSIX rebuilt/signed/installed with the new art and
uninstalled again.

**crash.log capped** at 1 MB via `App.AppendCrashLog`, the single writer for
what were four independent uncapped AppendAllText sites. Trim keeps the
newest half, cut on an entry boundary. Proven live with `--test-crash-log`
(a diagnostic that exists precisely so this path can be run on demand):
1.24 MB file -> 621 KB after one real append, first line a full header.

Open next: clean-machine trip (cold install, VC++ presence, ONNX/DirectML
strip - one visit, three answers), VC++ app-local licence question, fresh
marketing captures once Matt approves the art.

## 2026-08-15/16 - Failure recovery closes the loop

The headline: **the two recordings quarantined by the 2026-08-14 close-crash
are now transcribed** ("Well, we'll do it for a few minutes." / "Never
forget."), recovered automatically by the new startup sweep. The genuinely
corrupt third file re-quarantined itself with an error that names the problem.
Verified live against the real backlog: 238 files drained in ~4.5 minutes,
exactly one returned to Failed.

How the pieces fit (each provable alone, designed to compose):

- **Failure classification** (`ProcessingPipeline.IsWorthRetrying`): the
  IOException family (truncated/half-written, sharing violations) retries;
  `InvalidDataException` (the translated `0xC00D36C4`, no MPEG frames) and
  anything unknown quarantines immediately.
- **Retry is re-delivery, not sleep**: file stays in Live, the watcher's new
  `Forget(path)` lets its 15-second sweep re-deliver through the normal path.
  The serial queue never waits. Checked first: the watchdog clock starts
  inside `TranscribeAsync`, so a queued clip is on no clock and the feared
  starvation mode cannot happen - the inline `Task.Delay` version cost latency
  only, and was replaced for that.
- **RecoverySweep at monitoring start**: moves everything in Failed, plus any
  Transcribed file with no database row (the move-before-save crash window),
  back to Live. Recovery is just a move - the watcher owns the one pipeline.
  Safe because Save is an upsert on filename.

Also this session: MSIX **installed and launched for the first time ever**
(test-signed via `tools/make-test-cert.ps1` + `build-signed-package.ps1`;
per-user TrustedPeople sufficed, no elevation). Package down to 118.7 MB:
strip-target fixed (`/macos-` + extension matching) and the CPU whisper
runtime moved off Core to EngineProto - the app is Vulkan-only by design and
shipped a backend it could never load. `CLAUDE.md` rewritten for free-dScribe
(licence: **undecided, Apache-2.0 intended, blocked on legal review of the
digests - no LICENSE file yet**). `tools/Installer` deleted. Square corners.
HTML exports carry embedded subset Tektur/Outfit (~38 KB/export), one file
adapting via `prefers-color-scheme`, print forces light, colours pinned to
Palette.xaml by test. Synthetic audio fixtures committed (real traffic stays
out of the repo); 141 tests. CI note: no test loads a model, so agents need no
GPU (see tests/README).

Open next: manual "retry failed" UI + surfacing the Failed count, the rotated
failure log (crash.log still unbounded, three writers), session-end handling
(WM_ENDSESSION), alert-config fail-loud, icons/splash/nav mark (assets still
placeholders), ONNX/DirectML question (now testable via clean-machine
install).

## 2026-08-11 — Phase 4: WinUI 3 interface

The app runs, in the Mockup A palette, showing real data. Six pages:
Dashboard, Transcripts, Alerts, Statistics, Unit Logbook, Settings.

### Solution restructured
```
RadioTranscriber.Core        engine: audio, transcription, watching, alerts, data
RadioTranscriber.EngineProto console tool (benchmarks, imports, diagnostics)
RadioTranscriber.App         WinUI 3 desktop app
```
Both front-ends reference Core, so they run identical engine code. Without this
they would drift, and the one users actually run would get less testing.

### Verified working
- **Dashboard** — stat cards, monitoring start/stop, live feed of transcript
  cards with category dots and unit IDs.
- **Statistics** — busiest talkgroups, category breakdown in palette colours,
  traffic by hour. Bars are hand-built from `Border` and `Grid`; a charting
  library would have been another dependency and another licence to vet.
- **All six pages** navigate without crashing (driven via UI Automation).
- **All 12 repository queries pass** against the real database.

Toolchain confirmed earlier: Visual Studio Community 2022 17.14 with the
Windows App SDK C# components. **No standalone Windows SDK is installed and
none is needed** — WinUI 3 for C# gets its targeting pack from the
`net9.0-windows10.0.19041.0` moniker and its build tools from NuGet.

### Three bugs found by running it, not by reading it
1. **`GetAlerts` produced invalid SQL.** Concatenating two raw string literals
   glued `t.talkgroup_id` to `ORDER BY`, because a raw string literal does not
   include the newline before its closing delimiter. It crashed the whole app
   on opening Alerts. Both this and `GetRecent` now interpolate a `{where}`
   placeholder instead of concatenating.
2. **Control text was nearly unreadable.** WinUI rendered its built-in controls
   with light-theme foregrounds over the dark palette. Fixed with
   `RequestedTheme="Dark"` on the Application — Mockup A is dark-only, so the
   app declares that rather than following the system setting.
3. **The window opened too small** for a sidebar plus a row of stat cards.

### Crash logging earns its place
A XAML exception kills the process leaving only "Exception code 0xc000027b" in
the Windows event log, which says nothing. `App.UnhandledException` now writes
the real exception to `%LOCALAPPDATA%\RadioTranscriber\crash.log` — that is what
identified bug 1 in one run, after a wrong guess from the event log alone.

Navigation is also now failure-tolerant: `Frame.NavigationFailed` is handled, so
one broken page costs the user that page rather than their monitoring session.

### WinUI notes worth keeping
- **No `Window.Current`** — that was UWP. WinUI 3 supports multiple windows, so
  `App.Main` holds the reference.
- **Pickers and dialogs need an explicit owner.** `FolderPicker` requires
  `InitializeWithWindow`, `ContentDialog` requires `XamlRoot`; without them they
  throw rather than appear.
- **Background events must be marshalled** to the UI thread with
  `DispatcherQueue.TryEnqueue`, or WinUI throws. `MonitoringService` does this.
- **WinUI 3 is x64-only** — output is under `bin\x64\`, not `bin\`.
- Cards are built in code rather than as `DataTemplate`s. A template would have
  needed four value converters for colour, duration, relative time and alert
  styling; one readable method is better value while the design moves.

### Phase 4 completion (same day)
All five remaining items are done.

**Conversation threading.** `ConversationGrouping.Group` in Core, per-talkgroup
with a 2-minute gap. Threads are per-talkgroup rather than a single pass over
time, because two talkgroups active at once interleave — it has to track the
last transmission on each independently. Verified: 500 transmissions → 49
conversations, every thread checked chronological and within the gap rule.
The Transcripts page has a "Group into conversations" toggle, on by default,
and search results are grouped too so a hit arrives with the exchange around it.

**Audio playback.** Play/stop on each card via NAudio — the same library the
engine decodes with, rather than adding WinUI's MediaPlayer as a second audio
stack. Cards whose audio retention has removed say "audio expired" instead of
offering a button that fails.

**Retention cleanup.** `CleanupAudio` deletes audio past the retention period
and marks rows expired; transcripts are never touched. Runs when new traffic
arrives rather than on a timer, rate-limited to once every five minutes so busy
traffic does not trigger it repeatedly. Locked files are skipped and retried
next run rather than being marked expired while still present.

**Alert sounds.** High priority only — medium and low would fire constantly and
train the user to ignore them. Uses a Windows system sound, which respects the
user's sound scheme and mute setting and ships nothing needing a licence.

**Model download in Settings**, with progress bar, speed and ETA. Uses the same
Core service as the console tool via `IProgress<DownloadProgress>` — which is
exactly the seam the model service was built around.

### Model folder is now configurable
Found while testing: the app looked only in `%LOCALAPPDATA%` while the 4.9 GB of
already-downloaded models sat in the repo folder, so it offered to download
Turbo again. Models are gigabytes and users reasonably keep them on another
drive. `AppSettings.ModelFolder` (blank = default) plus a folder picker that
re-scans immediately, so you can see what a folder contains before saving.

### Verified
- Dashboard, Statistics, Alerts, Settings and Transcripts all captured running.
- 16 repository/threading checks pass against the real database.
- Conversation view shows a real traffic stop reconstructed: "CSP Troop 2BE,
  40 transmissions, 5 units, over 4m 6s", each line attributed and in order.

### Gotcha for future sessions
**Do not edit source files with PowerShell 5.1 `Get-Content -Raw` /
`Set-Content`.** It reads UTF-8 as ANSI and silently corrupts non-ASCII
characters — a `·` became `Â·` in two strings here. Use the editing tools.


## 2026-08-11 — Phase 3: SQLite data layer

Transcriptions now persist, with talkgroup names, radio IDs, alerts and
full-text search. Verified against Matt's real data.

```
EngineProto --import --talkgroups <xlsx> --radios <xlsx> --import-history <json>
EngineProto --stats
EngineProto --search "structure fire"
```

### Verified import of the real Python data
| Source | Result |
|---|---|
| `trs_tg_329.xlsx` | **2,988 talkgroups** |
| `radio_ids.xlsx` | 156 radios (only 1 has a name — that file is nearly empty) |
| `transcriptions_data.json` | **1,000 transcriptions, 19 alerts** |

Names resolve correctly end to end — the busiest talkgroups report reads
"CSP Troop 2BE", "EPSO 3 S Disp", "Stratmoor Hil FD" rather than bare numbers.
Full-text search for *"structure fire"* returned the right call with its Medium
alert and source radio.

Live persistence verified separately: four recordings dated 08-09 (outside the
imported 08-10 history) were transcribed live and appeared in the database,
taking it from 1,000 to 1,004 rows. The watcher process was then **killed
abruptly and no data was lost**, which is the WAL journal doing its job.

### The talkgroup spreadsheet is not the format CLAUDE.md describes
CLAUDE.md says columns "Talk Group" and "Description". The real file is a
**RadioReference export**: `Decimal | Hex | Alpha Tag | Mode | Description |
Tag | Category`. Columns are therefore located by normalised name with
fallbacks, not by position.

One trap preserved from the Python version's comments: the fallback must
**exclude the Hex and Mode columns**. An earlier Python version grabbed the
first two columns, got Decimal + Hex, and displayed every talkgroup's name as
its hex code.

Categories come from the `Tag` column first (most reliable), then keyword
guessing. Sheriff and Police both tag as "Law Dispatch", so sheriff-specific
words are checked before defaulting to Police. The resulting spread —
820 Public Works, 557 Fire, 515 Government, 484 Police, 244 EMS, 228 Sheriff —
looked wrong at first but matches the source: "Public Works" is genuinely the
largest tag in the export (624, plus Transportation 108 and Utilities 85).

### Schema notes
- **FTS5 external-content table** for transcript search: the index stores no
  copy of the text, reading it from `transcriptions` instead. Three triggers
  keep it in step — without them the index silently goes stale, which is the
  classic FTS5 mistake.
- Search terms are wrapped in quotes before hitting FTS5, because its query
  syntax treats `"` and `*` as operators; a user typing an apostrophe would
  otherwise get a syntax error rather than results.
- **No stats tables.** The Python version kept `weekly_stats.json` and
  `stats_archive.json` because recomputing meant re-reading every record. In
  SQL these are indexed aggregates over one table, so there is nothing to drift
  out of sync.
- `journal_mode = WAL` so the UI can read while the pipeline writes.
- Unique `filename` with `ON CONFLICT` — the watcher legitimately sees the same
  file twice after a restart, and that must update rather than duplicate.
- Import uses `ON CONFLICT DO NOTHING`, so re-running it is safe and never
  overwrites a better C#-produced record with a legacy one.

### Dependency licence check (per the no-GPL rule)
- `Microsoft.Data.Sqlite` — MIT
- `ExcelDataReader` + `ExcelDataReader.DataSet` — MIT
- **`ClosedXML` was rejected.** It is MIT itself but depends on
  **SixLabors.Fonts**, which carries a revenue-based split licence rather than a
  plain permissive one — not something to build a product for sale on.
  ExcelDataReader is read-only, which is all we need.


## 2026-08-11 — Phase 2: engine complete

Watch a folder, transcribe what appears, raise keyword alerts. Verified live:
recordings copied into a watched folder were detected, parsed, transcribed at
10–15× and alerted on, with no manual step.

```
EngineProto --model large-v3-turbo --input <folder> --watch
EngineProto --parse-check <folder>
```

### Filename parsing — three variants the Python version gets wrong
Checked against all **5,860 real recordings: 100% parsed, zero unparsed, zero
missing timestamps.** That coverage turned up cases the documented format omits:

| Variant | Count | Python behaviour |
|---|---|---|
| `TO_P2522` — **patch** talkgroup | 125 | Regex needs digits after `TO_`, so these fall through to its conventional branch and are **misfiled as analog channels** |
| `TO_P4711_[4710__4712]` — patch with member list | 3 | Same |
| `FROM_16777215` | 1 | Recorded as a real radio ID |
| No `_FROM_` at all | 516 | Handled |
| `_V2` same-second collision | 29 | Handled |

`P` means a **patch** — several talkgroups temporarily combined — and the
bracketed list names the members. `16777215` is `0xFFFFFF`, the P25 all-ones
value meaning *source not reported*; it is mapped to null so it never appears in
the unit logbook as a radio that transmitted.

This dataset contains **no** conventional recordings (all 5,860 are trunked), so
the conventional path is implemented per the documented format but is untested
against real data.

### Folder watching
`FileSystemWatcher` alone is not enough, and the reasons are worth keeping:
- It fires on file **creation**, before the recorder has finished writing. We
  wait for the size to stop changing **and** for an exclusive open to succeed.
  Size alone is insufficient — a recorder can pause between writes.
- Its event buffer silently overflows during bursts, and it reports nothing for
  files that arrived while the app was closed. A periodic folder sweep (15 s)
  backstops both.
- Results flow through a `Channel`, so a burst of traffic queues instead of
  spawning unbounded concurrent work.

Transcription is deliberately **single-threaded**: the GPU is one resource and
parallel Whisper sessions make everything slower.

### Alerts
Ported from `alert_manager.py`, reading the same `alerts_config.json` shape so an
existing user's config imports unchanged.

One deliberate improvement: the Python alert matcher builds `\b + keyword + \b`,
which requires exact separators — `"code 3"` misses `"code-3"`, `"10-33"` misses
`"10 33"`. The *same Python codebase* already solves this in its radio-codes
matcher by joining tokens with `[\s\-]+`. Alerts now use that better approach.

**The default keyword list needs tuning.** Verified on real traffic: `"fire"`
(medium) fires on *"responding with Ellicott fire"* — a fire department's name,
not an incident. Worth revisiting once real alert volume is visible in the UI.

### Whisper hallucinates on short clips — and the obvious fix does not work
Real output from clips under ~1 second: `"you"` (0.3 s), `"Happiness."` (0.8 s),
`"Thank you."` (1.0 s). These are classic Whisper artifacts on near-silence.

`SegmentData.NoSpeechProbability` looks like the answer. **It is not usable.**
Measured across 30 real recordings it returns **0.00 for every segment**,
including every obvious hallucination, both with and without
`.WithProbabilities()`. A threshold on it would be a silent no-op. Recorded in
`TranscriptionEngine` as a comment so nobody builds on it without re-measuring.

This is hard because **legitimate short transmissions look identical**: `"Copy."`
(0.6 s) and `"54, go ahead."` (1.7 s) are real and worth keeping. Length alone
cannot separate them. Left as-is pending Matt's decision — see open questions.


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

## 2026-08-12 - Data loss during testing, and what changed because of it

**414 audio files were permanently deleted from `Radio-Data\Transcribed` while
verifying a fix.** The transcripts survived and the database was restored from a
snapshot; the audio was not recoverable, because `File.Delete` bypasses the
Recycle Bin.

What went wrong, in order:

1. `Clear traffic` and `Full reset` both read `DeleteAudioCheck.IsChecked` from
   *inside* a `Task.Run` lambda. XAML controls have thread affinity, so that
   throws on a threadpool thread before any work begins. The button reported a
   red failure and deleted nothing. Export and Import were unaffected because
   they capture their values into locals first.
2. The fix was verified by driving the real app against the real database. Only
   `%LOCALAPPDATA%\RadioTranscriber` was snapshotted first - which covers the
   database but not the audio, which lives under `Radio-Data`. **The backup
   covered half of what the action destroys.**
3. The `Also delete the audio files` checkbox shipped `IsChecked="True"`, so the
   destructive option was armed by default and was never checked before running.

**Lesson: never run a destructive action against live data to verify a fix.**
Test it against a copy, or hand it to Matt. If live data is genuinely the only
option, back up *everything the action can reach*, not just the obvious store -
and enumerate that list from the code being tested, not from memory.

### The design change that came out of it

Matt's call, and it is the right one: clearing traffic now always deletes the
audio, and the checkbox is gone. Half-deleting left orphaned files that nothing
referenced and that retention could never reclaim, since retention works from
database rows.

That is only safe because the escape hatch is real, so the escape hatch was
fixed to match:

- `Back up first` on either destructive dialog now forces `includeAudio: true`,
  regardless of the export checkbox. It is the backup taken moments before the
  audio becomes unrecoverable, so it is the one that must contain it.
- It is now awaited rather than fire-and-forget, so the user sees whether the
  export succeeded before choosing to delete.
- It still does not chain into the delete. Having taken a backup is not the same
  as having agreed to destroy the original.

The manual `Export backup...` keeps its audio checkbox - a routine backup that
stays small is the point there.

`Full reset` also stopped claiming it returns the app "to how it was on first
run". It clears the database, but `settings.json` and `radio_codes.json` live
outside it and survive.

### Verified 2026-08-13

Matt ran the whole round trip by hand: backed up, reset everything, imported
the backup. Everything came back as expected. The always-delete-audio wiring
and the forced-audio backup path are now proven, not just compiled.

## 2026-08-12 (evening) - The app was DPI unaware

Matt reported the mouse wheel scrolling nothing on his second monitor, while
the laptop touchpad scrolled fine on both displays. That asymmetry is the whole
diagnosis: touch panning goes through the compositor, but the wheel arrives as
a window message addressed by pointer position.

**Cause.** The project had no `app.manifest`. A process that does not declare
DPI awareness is classified UNAWARE, so Windows renders it at 96 DPI,
bitmap-stretches the output, and translates window and pointer coordinates
between the app's imaginary space and the real one. On the second display that
translation put the wheel messages outside the window. It was never a
mixed-scaling problem - both displays here run at 150%; unaware is simply wrong
everywhere and the second monitor is where it surfaced.

The file is missing because this project was hand-built with the `dotnet` CLI.
The Visual Studio WinUI template ships one, and VS is not installed here.
**Worth checking whether anything else the template provides is also absent.**

**Knock-on fix.** `AppWindow.Resize` works in physical pixels, while `1500x950`
described the layout in device-independent ones. While the app was being
stretched those coincided. Once it stopped being stretched, 1500 physical
pixels on a 150% display gave a window two thirds the intended size, so the
initial size is now scaled by the window's DPI and clamped to the work area.

### Lesson: test where the bug is, not where the app opens

Four full test runs concluded "works fine" before Matt pointed out that every
run had opened the window on the laptop display. The harness never touched the
monitor the bug was on. It now takes a `-Monitor` argument.

Three separate false alarms came from the harness rather than the app, all of
them coordinate-space errors:

- Resizing the HWND from outside with `SetWindowPos` does not relayout the XAML
  island. In that desynced state the wheel genuinely dies everywhere - a real
  WinUI behaviour, but not a state a user can create.
- UI Automation reports rectangles in physical pixels; a DPI-unaware script
  drives the cursor in a virtualised space. Aiming at the centre of a reported
  rectangle landed on the status bar or off the window edge.
- UIA reports an element's *unclipped* bounds, so a ScrollViewer taller than the
  window extends below it.

Each of these produced a confident, wrong "WHEEL DOES NOTHING". What finally
made the result trustworthy was an A/B on the same monitor with the same
script: build without the manifest, dead on all seven pages; build with it,
alive on all seven. **A UI test that cannot fail on demand is not evidence.**

## 2026-08-13 - Stop crashed the app, and only one copy now runs

### Stop disposed the engine underneath a running inference

Pressing **Stop** while a recording was being transcribed threw `Cannot dispose
while processing, please use DisposeAsync instead` out of the click handler.

`Stop` waited three seconds for the pipeline and then disposed the engine
regardless. A clip mid-transcription outlasts that, so the wait timed out and
the engine was torn down under a running inference. Whisper.net refuses that
rather than waiting, because freeing native state under an active inference
would take the process down.

The wait is now real and the teardown asynchronous:

- `TranscriptionEngine.DisposeAsync` lets the native side unwind first. The
  synchronous `Dispose` stays for the benchmark CLI, where nothing is ever in
  flight, and now documents that limit.
- `MonitoringService.StopAsync` awaits the pipeline instead of racing it. The
  60 second timeout that remains is a backstop against a genuine hang, not a
  routine path, and even then the engine is released asynchronously so that
  path cannot throw either.
- The Dashboard awaits it, disables both buttons and shows "Stopping...".
- `Stop()` remains for the window's `Closed` handler, which cannot await. It
  runs the async stop on a threadpool thread rather than blocking on it
  directly - awaiting from the UI thread and then blocking that thread is the
  classic deadlock, and a hang there would leave a process the user cannot
  close.

### Only one instance now

Two copies were found running during testing. Nothing prevented it, and two
would watch the same `Live` folder and write to one SQLite file. Easy to hit by
accident, because closing the window only hides the app to the tray, so the
"closed" app is still running when it is launched again.

A named mutex claimed at the top of `OnLaunched`, before the database is
opened. A second launch brings the running instance forward - including out of
the tray - and exits. Chosen over the Windows App SDK's activation redirection,
which wants to run before the XAML host starts and would mean hand-writing the
generated entry point.

### Both proven by A/B, not by inspection

The **Stop** fix: same test, which starts monitoring, waits until three clips
have been through so the pipeline is in steady state, then clicks Stop through
UI Automation. Unfixed, the click throws. Fixed, it does not, the app survives
and `crash.log` does not grow.

Note that the failure surfaced as an exception coming back out of the UIA
`Invoke` call, *not* as a crash log entry or a dead process. A test checking
only "did the app exit" reported the broken build as clean. Worth remembering:
**pick the failure signal from what the bug actually does.**

### Harness traps hit again

Two more coordinate and marshalling errors, on top of the three recorded
yesterday:

- `FindWindow(null, title)` from PowerShell finds nothing. PowerShell converts
  `$null` to an empty string when binding a `[string]` parameter, and an empty
  class name matches no window. Declare the parameter as `IntPtr` and pass
  `IntPtr::Zero`. This made a working guard look broken.
- Every wheel test ran on the laptop display until Matt pointed out that the
  app always opens there. The bug was on the second monitor. `wheel-pages.ps1`
  now takes `-Monitor`.

### Useful window identifiers

Main window: class `WinUIDesktopWin32WindowClass`, title `Radio Transcriber`.
`FindWindow` locates it even when hidden in the tray, which
`Process.MainWindowHandle` does not.

### The test scripts now live in the repo

`tools/ui-tests/`, with a README covering what each one proves and every trap
listed above. They were written in a temporary folder that gets cleaned up,
which would have thrown away the only way to reproduce any of these bugs.

---

## 2026-08-14 - Re-verified on a three-monitor, mixed-DPI setup

Matt changed hardware: the laptop panel plus a **new 2560x1440 at 100%** and a
2560x1600 at 150%. The primary is the laptop at 150%.

| Display | Panel | Scaling | Position |
|---|---|---|---|
| DISPLAY1 | 2560x1600 laptop | 150% | (0,0), primary |
| DISPLAY2 | 2560x1440 | **100%** | (-2560, 77) |
| DISPLAY3 | 2560x1600 | 150% | (2560, 77) |

This matters because the DPI fix was verified when **both** displays were at
150%, which was explicitly not a mixed-scaling test - the app never had to
change scale. A display at a different percentage means `WM_DPICHANGED` now
fires, and handling it is the promise the app makes by declaring per-monitor
awareness. That path had never run.

**Result: it works.** The wheel scrolls on all seven pages on all three
displays, after maximise, after restore, after the tray round trip, and after
the window crosses a scaling boundary in both directions. The app rescales
itself correctly on the crossing: 1500x950 <-> 2250x1425, exactly 1.5x.

### The 100% display is blind to this bug

The important finding, and a counter-intuitive one. A deliberately DPI-unaware
control build **passed** almost every page on the 100% monitor. With no scaling
mismatch there is nothing for Windows to translate, so an unaware app's
coordinates are already correct.

The same control build on a 150% display failed the rightmost test point on
every page. The rightmost point goes first because an unaware process's
coordinate error grows with distance from the window origin.

So: **wheel testing on a 100% display proves nothing about DPI awareness.**
Recorded in `tools/ui-tests/README.md`, since the natural instinct next time is
to test on the newest monitor - which is the one that cannot see the fault.

### A property override contaminated the Release build

Publishing the control build with `-p:ApplicationManifest=<unaware>` wrote into
the *shared* `obj\x64`. A subsequent ordinary `dotnet publish` did **not** undo
it: MSBuild saw nothing newer and kept the contaminated manifest, so the real
Release build silently stayed DPI-unaware. Caught only because `dpi-check.ps1`
was run afterwards and reported `0 UNAWARE`.

The fix is to delete `src\RadioTranscriber.App\obj\x64` and `bin\x64\Release`
and republish. The lesson is stronger: **an A/B experiment can leave the good
build broken, so re-verify the good build after running one.** This would
otherwise have shipped the exact bug that cost a day to find.

### Three harness faults found by reading before running

Each would have produced a confident wrong answer on the new layout.

- `wheel-pages.ps1` computed one global scale factor as
  `UIA desktop width / SM_CXSCREEN`. `SM_CXSCREEN` is the *primary* width while
  UIA's root can span the whole virtual desktop - across three monitors that
  ratio is about 3, which would have divided every target coordinate by three
  and reported DEAD everywhere. It is now 1, with a check that GetWindowRect
  and UIA agree.
- The same script **resized** the window despite its header saying it did not:
  flags `0x0040` is `SWP_SHOWWINDOW`, not `SWP_NOSIZE`. It survived only
  because every move crossed a DPI boundary and the relayout repaired the
  damage. Two displays at matching scaling remove that rescue.
- `dpi-check.ps1` reported every display as 96 DPI at 100% because the script
  itself was DPI-unaware. It was wrong about the one thing it measures, and
  wrong reassuringly - a mixed-DPI setup looked uniform.

### Single-instance hand-over

`SingleInstance.BringToFront` now retries `FindWindow` for up to 10 seconds
instead of looking once, so a second launch that starts while the first is
still building its window hands over instead of exiting silently.

Worth being honest about: **no user-visible symptom was demonstrated for this.**
The app always calls `_window.Activate()` on launch, so the winner of a
cold-start race shows its window regardless. This is defensive robustness, not
a proven fix. `single-instance-test.ps1` gained a case that launches two copies
with no gap between them; it passes, but it also passes without the retry.

## 2026-08-14 (later) - The window reopens where you left it

Matt asked what would happen if the app remembered its display and that display
was later disconnected. The answer is that it opens completely invisible, so
the feature was built with the check that prevents it.

`Services/WindowPlacement.cs` restores the saved rectangle only after
confirming it still overlaps a connected display by at least 200x120 pixels;
otherwise the app falls back to first-launch sizing on the primary. Overlap
rather than containment, because parking a window slightly off an edge is
deliberate and demanding a full fit would move windows that were exactly where
they were wanted.

**The danger is real, and was measured rather than assumed.** With the naive
restore -- save the rectangle, put it back -- the window sits at -12000,-9000
across every sample, permanently invisible. Windows does not clamp it. Raw
`SetWindowPos` places it there quite happily.

### Two things that bite even when the display is still there

`AppWindow.MoveAndResize` applies the scaling twice. Moving to a display with
different scaling raises `WM_DPICHANGED`, and the app rescales itself by the
same ratio already applied to the size. A window saved as 2250 wide at 150%
came back **1000** wide on a 100% display rather than 1500 -- the ratio
squared. Fixed by moving first and sizing second, so the automatic rescale
finishes before the explicit resize has the last word.

`DisplayArea.FindAll()` cannot be walked with `foreach`. Its enumerator throws
`ClassFactory cannot supply requested class` through the C#/WinRT projection,
and because this runs in the `MainWindow` constructor it took the whole app
down before it had a window. Read it by index instead.

Anything that does escape the placement code is now caught **and written to
crash.log**. The silent catch cost real time: the app fell back to first-launch
sizing and looked like it had merely ignored the saved position, with nothing
anywhere recording that an exception had happened.

### The test lied twice before it told the truth

Both failures are in `tools/ui-tests/README.md`, and both were false passes on
the safety-critical case.

`Set-SavedBounds -12000 -9000 ...` never wrote anything. PowerShell reads a
leading minus as a parameter name, so x and y went unbound, the app had no
off-screen position to restore, and the case passed against a build that opens
invisible. The giveaway was the reported position creeping between runs --
76,76 then 152,152 then 342,342 -- which is Windows cascading a default-placed
window, not a fallback doing its job. Negative literals need parentheses.

`Get-Bounds` also found the window by title, so a leftover instance or one the
single-instance guard handed over to could answer for the process under test.
It now matches on process id.

### Verified

All four cases pass on the Release build, and Cases 2 and 3 both fail on demand
against a deliberately naive restore:

| Case | Real build | Naive build |
|---|---|---|
| Reopens on the display it was closed on | PASS | PASS |
| Saved display gone (unplugged monitor) | PASS | **FAIL - opened invisible** |
| Saved size came from different scaling | PASS | **FAIL - 2250 wide, not 1500** |
| Closing records the position | PASS | PASS |

The wheel test on display 3 still passes after the change, and the Release
build still reports per-monitor DPI awareness.

## 2026-08-14 (later still) - Alert keywords are finally editable

The 33 starter keywords were hard-coded. `LoadAsync` would read
`alerts_config.json` if it existed, but **nothing in the app ever wrote it** and
there was no editor anywhere -- while `AlertsPage.xaml` told the user
"Keywords are configured on the Settings page", which was untrue. A scanner app
whose alert words cannot be changed is not sellable, so this was treated as
ship-blocking rather than a feature.

Now on the Settings page, under "Alert keywords": add, remove, retype the
priority, enable or disable each one, and restore the starter list behind a
confirmation. Matt's decisions: **only High keywords sound or notify** (Medium
and Low stay recorded and searchable), and edits must apply **without
restarting monitoring**.

### Saved as you type, not behind the Save button

A list is edited one row at a time, and losing a row by navigating away is the
kind of thing that makes people stop trusting an app. Every change therefore
writes the file and pushes the rules straight into the running session, so the
reload path is exercised constantly rather than being a special case.

### Reload without restarting

`AlertRules` are read once at `MonitoringService.StartAsync` and compiled into
regexes, so edits did nothing until a stop/start -- with nothing saying so, the
worst kind of setting: one that appears to have been accepted.

`ProcessingPipeline.AlertRules` is now a swappable `volatile` field.
Replacing the whole object rather than mutating a list means no lock is needed:
recordings are processed on a background thread, and a reader sees either the
old rules or the new ones, never a half-rebuilt set of patterns.

### Writing the file exposed a bug in reading it

`LoadAsync` treated an empty keyword list as "no usable config, use the
defaults". Harmless while nothing could write the file. But the editor can now
empty it, and the summary line says "No keywords. Nothing will ever raise an
alert" -- so deleting everything and restarting silently brought all 33 back.

Empty is now honoured. The fallback still covers what actually means "no
configuration": no file, or one that will not parse. Both still verified.

The file is also written to a temporary path and moved into place, because
`LoadAsync` falls back to the defaults on a file it cannot parse -- so a write
interrupted by a crash or a full disk would have discarded the user's whole
list and looked like the app resetting itself.

### Two defects found while surveying, unrelated to the request

- A card whose audio file is simply *gone* (`audio_expired = 0` but the file
  missing -- exactly the state left by the test-file deletion) rendered
  **nothing at all**: no button, no label. Now says "audio missing", kept
  deliberately distinct from "audio expired", which means retention deleted it
  on purpose.
- The flat Transcripts view had no play-all; only conversation cards did.
  There is now a page-level "Play all (n)" that plays every listed result with
  audio, in both views.

### Verified

`tools/ui-tests/alert-keywords-test.ps1` drives the real UI: navigates to
Settings, confirms rows render, types a keyword, clicks Add, and reads the file
back. 33 keywords load, adding one writes 34, priority persists as lowercase
text, and `sound_enabled` / `notifications_enabled` survive so the Python app
can still read the file.

The save/load round trip, the empty-list case and both fallbacks were checked
against Core directly with a throwaway console app. **That check is not in the
repository, because there is no test project** -- see the open question below.

### Open question for Matt

**There are no automated tests in this project at all.** Everything is verified
by driving the running app or by throwaway console programs that get deleted.
That has caught real bugs, but it does not scale and none of it runs on a
rebuild. Adding a test project is an architectural decision (which framework,
what to cover first) and is worth deciding before Phase 6 rather than after.

## 2026-08-14 (later still) - Transcribe Files page

Transcribe recordings picked by hand: an archive, a clip someone sent, anything
not sitting in the watched folder. One or many files, one combined card, a Copy
button.

Matt's decisions: **nothing is saved to the database** (so call counts, airtime,
statistics and the digest are untouched -- a handful of archived clips must not
look like traffic that happened today), and when monitoring is running the
files **share the loaded model** rather than loading a second copy, with the
page saying so because a live call can wait behind a batch.

Nothing is moved, renamed or deleted either. `ProcessingPipeline` is built with
`folders: null`, which is precisely what that option exists for, and the check
below asserts the files are byte-identical afterwards.

### The engine gate I added, measured, and removed

Worth recording because the reasoning was wrong in an instructive way.

Sharing one engine between the watcher and this page seemed to need
serialisation -- the processor holds native state, so surely two clips at once
would break it. A `SemaphoreSlim` went in, with a careful note about acquiring
it *before* starting the watchdog.

Then it was measured. Twenty-four clips run concurrently through one engine:

| | Total |
|---|---|
| No gate | **36.5s** |
| With the gate | 43.3s |

No crash either way, no empty results, and no clip timing out while it waited.
The gate cost 19% and prevented nothing demonstrable, so it is gone. The
comment explaining why lives in `TranscriptionEngine` so it is not reinvented.

The trap that made it look attractive is real and is recorded there too: the
watchdog is a budget of 4x the clip's own length, so **anything that makes a
clip wait must happen before that clock starts**. Queue behind a gate afterwards
and a clip can time out having never been handed to Whisper, coming back empty
and flagged "rough" -- indistinguishable from one Whisper genuinely choked on.

Two harness lessons came out of chasing this:

- **Calling an async method twice in a row does not run it twice at once.** It
  runs synchronously up to its first real await, so the first call got deep
  into inference before the second was entered. That version of the check
  passed with the gate removed, which is the definition of proving nothing.
  Both calls now go through `Task.Run` and a release barrier.
- **Clip length matters as much as queue length.** A long clip's watchdog is 4x
  its own duration, generous enough to outlast any realistic queue, so a batch
  of long clips can never starve. The 30 second floor only binds on short
  clips -- which is what radio traffic mostly is.

### Verified

Against copies in a temp folder, never the real recordings, since a bug that
moves files must not be able to reach anything that matters:

- every file transcribed, real speech out
- no file disappeared, appeared, or changed size or timestamp
- no `Transcribed` or `Failed` subfolders created
- 24 concurrent clips through one engine, none starved

The page navigates and renders with Cancel and Copy correctly disabled until
there is something to cancel or copy. **The file picker itself is not
automated** -- choosing files, watching progress and pressing Copy still needs
a human, so that is the part to try by hand.

## 2026-08-14 - The project has automated tests

`dotnet test` — 48 tests, under half a second. See `tests/README.md`.

They cover **Core only**, and that is deliberate. Core has no window, no GPU and
no user, so its logic runs anywhere in milliseconds. The app's behaviour needs
the real thing, which is what `tools/ui-tests` already does. The two are
complements: neither can do the other's job, and the scripts stay.

Nothing here ships — the test project is never referenced by the app.

### It found a real bug on the first run

Thirteen of forty real recordings came back flagged as truncated decodes. Every
one was short by **exactly 0.033 s** regardless of clip length, which is the
tell: 528 samples, the MPEG encoder delay, correctly discarded as padding.

The decoding was fine. The **canary was wrong.** A flat 2% tolerance fires on
short clips — 33 ms is 2.2% of a 1.5 s recording but 7.6% of a 0.4 s one — and
radio traffic is mostly short transmissions, so it was crying wolf on about a
third of everything. `AudioPipeline` now allows a percentage *or* a fixed
100 ms, whichever is larger. A real truncation of the kind it guards against
loses far more: the Python VBR bug produced 15.4 s of a 23.8 s file.

Only the benchmark CLI consumes that flag today, printing "TRUNCATED DECODE", so
nothing user-facing was affected — but it would have been the moment anyone
wired it to a warning.

### Recordings stay out of git

The audio tests need real MP3s, which are Matt's own traffic and not ours to
redistribute. Tests that need them **skip** rather than pass, and skips are
visible in the summary (`Skipped: 3`). A silent pass would claim the VBR guard
had been checked when it never ran.

Found automatically under `Radio-Data`; override with `RT_SAMPLE_AUDIO`.

### New dependency, flagged per the licence rule

`Xunit.SkippableFact` is **MS-PL**, not MIT/BSD/Apache. Flagged because
CLAUDE.md requires it. Mitigating facts: it is permissive and OSI-approved, it
is test-only, and it is never referenced by the app so it is never distributed
at all. It exists to make the skip above visible instead of silent. **Matt's
call whether to keep it.**

xUnit itself is Apache 2.0 and fine.

### Suggested addition to CLAUDE.md

Not made unilaterally, since that file is Matt's: a line under the architecture
section recording that tests live in `tests/RadioTranscriber.Core.Tests`, run
with `dotnet test`, and cover Core only.

## 2026-08-14 - Unit logbook round trip

Export every unit to CSV, edit the names and notes in a spreadsheet, import it
back. Both buttons are on Settings, under "Unit logbook".

Half of this already existed and was not obvious: "Import radio IDs (.xlsx)"
has always read a spreadsheet and upserted name **and** notes. What was missing
was **export** - there was no way to get out what you already had, only to
overwrite it from an external file. That is also why `notes` looked unused: it
was being imported and stored all along, with nothing anywhere to display it.

### Decisions Matt made

- **Export everything you have**, not just units heard on the air. Vindicated
  by the data: of 478 units, **77 are named but never heard**. An export built
  on the old `GetRadioActivity` would have silently omitted every one of them,
  so the user would edit a file missing their own earlier work.
- **A blank cell clears the value**, with a summary shown before anything is
  written: renamed, added, *removed*, unchanged, skipped. Clears are counted
  separately because that is the number that reveals an accident.
- **CSV only.** ExcelDataReader cannot write, so xlsx export would need a new
  dependency, and Excel opens CSV natively.

### Only two columns come back

The logbook is a view, not a table. Calls, airtime, first and last heard and
usual talkgroup are derived from the traffic and are exported as context only -
deciding what to call a unit means knowing how often it talks and where. A test
asserts that a file with all of those edited to nonsense still changes nothing.

### A CSV reader, written rather than imported

There was no CSV reader anywhere. `Core/Export/CsvFile.cs` is about 200 lines
and avoids another licence conversation. Traps covered, all of which fail
silently rather than loudly:

- a leading byte order mark, which Excel writes, and which otherwise becomes
  part of the first column name so nothing matches
- quoted fields containing the delimiter, newlines, or doubled quotes
- either line ending
- **a semicolon delimiter** - Excel uses the list separator from the user's
  locale, so across much of Europe its CSV is semicolon separated, and parsed
  as commas it yields one giant column and an import that does nothing

Columns are matched by name, not position, and the spellings the existing xlsx
importer accepts work here too. IDs mangled by a spreadsheet into "426506.00"
or "426,506" are understood.

### Verified

101 tests, including 21 for the CSV reader and the import planner. Against a
**copy** of the real database: an unedited export proposed zero changes across
all 478 units, and a realistic edit wrote exactly two rows and altered nothing
else.

Honest gap: only one unit currently has a name, so the *clear* path passed
vacuously in the live check. It is covered properly by unit tests.

## Where things stand - 2026-08-13 (paused here)

Everything is committed and the working tree is clean. The Release build at
`src\RadioTranscriber.App\bin\x64\Release\net9.0-windows10.0.19041.0\win-x64\`
is current and was verified directly, not just built: per-monitor DPI aware,
Stop clean mid-transcription, wheel working on both monitors.

Two recordings are waiting in `Radio-Data\Live`.

### Fixed and proven during Matt's testing

| Bug | Commit |
|---|---|
| Clear traffic / Full reset failed on a background thread | `987cb77` |
| Clearing left orphaned audio; backup now forced to include it | `0c7f687` |
| Mouse wheel dead on the second monitor (app was DPI unaware) | `421d76a` |
| Stop crashed the app mid-transcription | `5c14ef8` |
| Several copies of the app could run at once | `1db832e` |

Matt also confirmed the backup / reset / import round trip by hand.

### Next, in the order that matters

1. **Check what else the Visual Studio template would have given us.** The
   missing `app.manifest` cost a day of debugging. This project was hand-built
   with the `dotnet` CLI, so other template files may be absent too.
2. **Phase 5 leftovers**: auto-update (`.appinstaller`, which can now be hosted
   from GitHub releases); the manifest `Publisher` is still the placeholder
   `CN=RadioTranscriberTest` and must match the real **Certum** certificate
   subject — *not* Azure Trusted Signing, which was ruled out on 2026-08-14
   because it requires a US/Canada organisation with 3+ years of operating
   history and Donker Cyber Works LLC was formed this month; the version is
   duplicated between
   `Package.appxmanifest` and the csproj and should be generated from one place;
   the `mspdbcmf.exe` symbols warning; whether the Windows App SDK's ONNX
   Runtime and DirectML (38 MB) can be excluded.
3. **Phase 6**: licensing via Paddle or LemonSqueezy, trial mode, and the sales
   page - whose system requirements must state a Vulkan-capable GPU.

### Backups - set up 2026-08-13

The repo was local-only until now. Two remotes:

- `origin` - <https://github.com/mattdonker76-max/transcriber-cs>, **private**.
  `master` tracks it, so plain `git push` goes here. Authentication is via the
  GitHub CLI acting as git's credential helper (`gh auth setup-git`).
- `onedrive` - a bare repo at
  `C:\Users\moot3\OneDrive\RadioTranscriber-backups\transcriber-cs.git`.
  Needs `git push onedrive master` explicitly. A bare repo inside a syncing
  folder is fragile if two machines ever push to it, so treat this as the
  second copy, not the primary.

There is also a one-file snapshot of the full history beside it,
`transcriber-cs-backup-2026-08-13.bundle`, restorable with `git clone`.

None of this covers user data - the database, `settings.json` and
`radio_codes.json` live in `%LOCALAPPDATA%\RadioTranscriber` and are the app's
own Export backup to protect. Models and recordings are excluded on purpose.
