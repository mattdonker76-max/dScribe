# dScribe — project status

**Audited 2026-08-15** against commit `2bc3ce3`, working tree clean, `master` in
sync with `origin`.

Every claim below was checked against the working tree or git history at that
commit. Evidence is a `file:line`, a commit hash, or a command and its output.
Anything that could not be verified says **unverified** and says why.

This file is meant to be edited in place. Update the entries; do not regenerate.

---

## 0. How this was checked

| Command | Used for |
|---|---|
| `git log --oneline -14`, `git status --short --branch` | commits, clean tree |
| `dotnet test tests\RadioTranscriber.Core.Tests` | suite state |
| `Select-String` over `src`, `tools`, `brand` | code claims |
| Read-only SQLite query against `%LOCALAPPDATA%\RadioTranscriber\transcriptions.db` | row counts, reconciliation |
| `Get-ChildItem` over `Radio-Data\*` | folder counts |
| `Get-Item` on build outputs | build freshness |

---

## 1. Done and verified

Test suite: **101 passed, 0 failed, 0 skipped** (`dotnet test`, 2026-08-15).

| Work | Commit | Evidence checked |
|---|---|---|
| Window reopens where it was, validated against live displays | `f80bdc2` | `App/Services/WindowPlacement.cs` present, with `TryRestore` and `FindDisplayFor` overlap validation |
| Alert keywords user-editable, with live reload | `83b3acb` | `AlertRules.SaveAsync` exists; `SettingsPage.xaml` "Alert keywords" panel; `MonitoringService.ReloadAlertRulesAsync` |
| Transcribe Files page | `54c631e` | `Pages/TranscribeFilesPage.xaml` + `.xaml.cs` present; nav entry `MainWindow.xaml.cs` Pages dict `["files"]` |
| Dashboard feed no longer repeats a call | `a4d905a` | `Core/Data/RecentFeed.cs` `PlaceFor`; `tests/RecentFeedTests.cs` 10 tests |
| Unit logbook CSV round trip | `a3bc3ec` | `Core/Export/CsvFile.cs`, `Core/Data/UnitLogbookImport.cs`, `CsvReport.UnitLogbook` |
| Automated test project | `1e23af8` | `tests/RadioTranscriber.Core.Tests`, in `RadioTranscriber.sln` |
| Daily digest time label alignment | `a1cbfef` | `SettingsPage.xaml` digest row uses a centred `TextBlock`, not `TimePicker.Header` |
| Rename to dScribe | `fa23989` | `Package.appxmanifest:32` `<DisplayName>dScribe`, `:54`, `:87`; `MainWindow.xaml:32`; no `Radio Transcriber` remains in `*.cs/*.xaml/*.ps1/*.csproj` |
| DCW dark palette | `fa23989` | `Themes/Palette.xaml` `WindowBackgroundColor #000000`, `AccentColor #C08449` |
| Stat cards neutral except Pending and Alerts | `a1058c5` | `DashboardPage.xaml.cs` + `StatisticsPage.xaml.cs`: Calls/Talkgroups/Units all `TextPrimaryBrush` |
| Category colours read from the palette | `a1058c5` | `UiHelpers.cs` `CategoryBrush` returns `Category*Brush`; no raw hex remains |
| Status bar reports the monitoring phase | `a1058c5` | `MonitoringPhase` enum in `MonitoringService.cs`; `MainWindow.ShowMonitoringStatus` |
| Crash on close fixed; database closes | `7d777fe` | `close-while-monitoring-test.ps1` PASS/PASS; WAL 0 bytes after close (was 774,592) |
| System font restored | `2bc3ce3` | `Themes/Styles.xaml` has no `FontFamily` setter; `Palette.xaml` has no `FontFamily` resource |

### Data state at audit time

| Measure | Value |
|---|---|
| Database rows | 2,634 |
| `Transcribed` files | 1,189 — **all 1,189 have a row** |
| `Live` files | 243 — none have rows (correct, unprocessed) |
| `Failed` files | 3 — none have rows (correct) |
| Rows claiming live audio | 1,634 |
| …of those, audio file missing | **445** — see debt |
| `PRAGMA integrity_check` | `ok` |
| Search index vs rows | 2,621 vs 2,621 when checked earlier on 2026-08-15. **Not re-checked at 2,634 rows** — unverified whether they are still in step |

---

## 2. Claimed but not confirmed

### 2.1 The Release build is four commits stale — **most important item here**

| | |
|---|---|
| Release `RadioTranscriber.App.dll` | 2026-08-14 22:39 |
| Debug `RadioTranscriber.App.dll` | 2026-08-15 01:51 |
| Newest source file | 2026-08-15 01:49 |

The Release build predates `fa23989`, `a1058c5`, `7d777fe` and `2bc3ce3`. It
therefore still has the old name, the old blue accent, the coloured stat cards,
the crash on close, and the brand fonts.

A screenshot supplied during this audit shows `Radio Transcriber` in the title
bar and a blue `CALLS` tile, which is consistent with that build and **not** with
the current source. Anything observed in the running Release app right now is
evidence about 2026-08-14, not about `2bc3ce3`.

### 2.2 Brand fonts: shipped, then reverted and moved

`fa23989` shipped Tektur and Outfit as packaged Content and used them throughout
the interface. `2bc3ce3` reverted the interface to the system font and moved the
files to `brand/fonts/`.

Verified: nothing in `src`, `tools` or `brand` references those files except two
explanatory comments (`Themes/Styles.xaml:16`, `RadioTranscriber.App.csproj:94`).
They are not packaged — confirmed absent from the Debug output after rebuild.

### 2.3 Session-end handling was agreed but is not built

Agreed in discussion (`WM_QUERYENDSESSION` returning TRUE, `WM_ENDSESSION`
protecting data only, no `ShutdownBlockReasonCreate`). Grep across all `.cs` for
`QUERYENDSESSION`, `ENDSESSION`, `0x0011`, `0x0016`, `ShutdownBlockReason`:
**no matches**. Not started.

### 2.4 "Settle before open" was described as outstanding; it partly exists

`RecordingWatcher.cs:35,38,41` already define `StableFor` (750 ms),
`PollInterval` (250 ms) and `StabilityTimeout` (60 s), and `:258` requires the
size to be unchanged for `StableFor` **and** greater than zero before a file is
released for processing. So a settle step exists.

What does **not** exist is any retry after a failure — see 3.1.

---

## 3. Ready to build — decision already made, nothing blocking

| # | Work | Size |
|---|---|---|
| 3.1 | Retry with backoff on decode failure before quarantining. No retry logic exists anywhere (`Select-String` for `retry\|attempt\|backoff` over `Core/Recordings` returns only a doc comment at `ProcessingPipeline.cs:47`) | small |
| 3.2 | Alert config: fail loudly instead of silently defaulting (`AlertRules.cs:192-195`) | small |
| 3.3 | Sweep `Failed` on startup and re-attempt; reconcile `Transcribed` against the database in the same pass | medium |
| 3.4 | Manual "retry failed" action, and surface the `Failed` count in the UI | small |
| 3.5 | Persist failures to their own rotated, size-capped log; stop mixing them into `crash.log` | small |
| 3.6 | Translate `0xC00D36C4` into an error naming the real problem | small |
| 3.7 | Digest scheduler: stop swallowing exceptions silently (`DigestScheduler.cs:70`) | trivial |
| 3.8 | Session-end handling, to the spec already agreed | small |
| 3.9 | Icons from the logo — eye-only for tray, small `.ico` sizes and `Square44`; full lockup where there is room | medium |
| 3.10 | Splash PNG set at 620x300 plus scale variants; manifest `BackgroundColor` already `#000000` (`Package.appxmanifest:56`) | small |
| 3.11 | Nav-header eye mark above the wordmark, dropping the wordmark when the pane is compact | small |
| 3.12 | `Package.appxmanifest` `Publisher` is still `CN=RadioTranscriberTest` (`:28`) | trivial, but gated on the certificate |
| 3.13 | Version is duplicated between `Package.appxmanifest:29` and the csproj | small |

---

## 4. Blocked on Matt

| # | Decision needed | Options | Recommendation |
|---|---|---|---|
| 4.1 | Do the HTML exports keep Tektur and Outfit? | Keep — the reports become the only place the brand exists as type, and they are what goes to other people. Drop — then delete `brand/fonts/` and the font section of `THIRD-PARTY-NOTICES.md` | **Keep.** The argument for it is stronger now the app is Segoe |
| 4.2 | Square corners and unfilled buttons — two defining brand traits not applied | Apply both — matches the site, but changes how prominent every action looks and needs a `ControlTemplate` for the hover colour. Apply neither. Apply corners only | **Corners only**, for now. Cheap, no template work, most of the visual shift |
| 4.3 | Pinned test corpus | Commit a small fixed set of known-good recordings. Snapshot the tests copy from. Leave the live-directory scan with the `Failed` exclusion | **Commit a small fixed set** — a handful of clips, a few hundred KB, removes the dependency on what the pipeline did that afternoon |
| 4.4 | `CLAUDE.md` is now wrong in several places (see 6) | Rewrite it as part of this work. Leave it and rely on `SESSION-NOTES.md` | **Rewrite.** It is the file a new session reads first, and it currently describes a paid product |
| 4.5 | The `tools/Installer` project | Keep and maintain. Delete in favour of MSIX | **Unverified** what role it now plays. Needs a decision, not a guess |

---

## 5. Debt found during this audit

### 5.1 Single failure, terminal outcome, no recovery path

The pattern that has come up repeatedly. Instances still live in the code:

| Where | What happens | Recovery |
|---|---|---|
| `ProcessingPipeline.cs:110` | One decode failure moves the file to `Failed` | **None.** Nothing ever reads that folder |
| `AlertRules.cs:192-195` | A corrupt `alerts_config.json` silently returns the 33 built-in defaults | **None.** No message, no log, no marker. Every alert rule is silently wrong |
| `DigestScheduler.cs:70` | `catch (Exception) { }` with only a comment | Retried next tick, but a permanently failing digest never surfaces |
| `MainWindow.xaml.cs:87` | Window placement failure is caught and logged, then falls back | Acceptable — it does log |
| `App.xaml.cs` shutdown steps | Now isolated per step (`7d777fe`) | Fixed today |

### 5.2 Audio move happens before the database write

`ProcessingPipeline.cs:152` moves the file out of `Live` into `Transcribed`, and
the row is written afterwards by the caller (`MonitoringService.cs:221`). A kill
between the two leaves audio in `Transcribed` with no row, and nothing ever
revisits that folder.

**Measured impact today: zero.** All 1,189 files in `Transcribed` have a row.
The window is real but has not bitten.

### 5.3 445 rows point at audio that is not there

Rows with `audio_expired = 0` and a non-empty `audio_path` whose file does not
exist: **445 of 1,634**. Almost certainly the recordings deleted during the
2026-08-12 data-loss incident. They render as "audio missing" since `a1058c5`,
but nothing reconciles or clears them.

### 5.4 `crash.log` is one unbounded file with three writers

`App.xaml.cs:68,71` (unhandled), `:87,102,105` (shutdown steps),
`MainWindow.xaml.cs:87` (placement). Written with `File.AppendAllText`, no
rotation, no cap. It now mixes "the process died" with "a cleanup step failed",
and item 3.5 would add every decode failure to the same file.

### 5.5 `synchronous = NORMAL` understates the power-loss window

`Database.cs:87` sets it, and the comment at `:83-86` says the cost of an OS
crash is "one radio transmission". With WAL and `NORMAL`, commits are not
fsynced, so a power loss can lose more than the in-flight clip — bounded by OS
write-back rather than by one transaction. Safe against app crashes, as stated.

### 5.6 No application log

There is no log of normal operation anywhere — only `crash.log`. Failures raise
an event that shows a transient message in the status bar and persists nothing.
The three quarantined recordings were only noticed because they broke an
unrelated test.

### 5.7 Placeholder art

All 14 files in `src/RadioTranscriber.App/Assets` are dated 2026-08-12 and are
the Visual Studio template placeholders, including `SplashScreen.png` and every
tile. No logo asset exists in the repository at all — the DCW mark lives only in
`C:\Users\moot3\Downloads\dcw_website_5.html`.

---

## 6. Contradictions

| # | Conflict | Evidence |
|---|---|---|
| 6.1 | `CLAUDE.md:4` "intended for sale", `:24` "a product being built for sale", `:37` Paddle/LemonSqueezy, `:45` Phase 6 licence keys and trial mode — **dScribe is now free** | decided in session 2026-08-15; `CLAUDE.md` not updated |
| 6.2 | `ModelCatalog.cs:94` justifies excluding the `small` model because users would "quietly get worse results in a product they paid for" | same — the reasoning still holds, the wording does not |
| 6.3 | `Package.appxmanifest:27` `Identity Name="RadioTranscriber"` and `:28` `Publisher="CN=RadioTranscriberTest"` against `:32` `DisplayName dScribe` | Identity was deliberately left alone; the Publisher placeholder is genuinely outstanding (3.12) |
| 6.4 | `THIRD-PARTY-NOTICES.md` says the font notices "apply to the exported reports" — the exports do not use those fonts yet (`HtmlReport.cs:33` is `Segoe UI,Arial,sans-serif`) | the notice currently describes something that does not exist |
| 6.5 | Instruction to subset WOFF2 for the HTML exports predates the instruction to revert the fonts | unresolved; this is 4.1 |
| 6.6 | `tools/Installer` builds "Install dScribe" while packaging is specified as MSIX | `tools/Installer/Installer.csproj`; role **unverified** |
| 6.7 | `CLAUDE.md:34` still describes the Publisher as needing to match "the Certum certificate subject" — correct, but `SESSION-NOTES.md` had to be corrected separately for the same claim | both now say Certum; noted because the two files drifted once already |

---

## 7. Recommended order

Reasoning first: the highest-value work is not the largest. Two things are
currently *wrong in the field* — the Release build is stale, and the app silently
loses recordings. Everything else is either cosmetic or additive.

1. **Rebuild and verify Release.** Nothing else can be evaluated until the build
   Matt runs matches the source. One command plus `dpi-check.ps1`.
2. **Alert config fails loudly** (3.2). Smallest item on the list, and the one
   whose silent failure costs the most: a corrupt config means every alert rule
   is wrong with nothing saying so. Alerts are the product.
3. **Retry with backoff, then sweep `Failed` and reconcile `Transcribed`**
   (3.1, 3.3). These belong together and share the idempotency that already
   exists — `Save` is `ON CONFLICT (filename) DO UPDATE`
   (`TranscriptionRepository.cs:92`), so re-processing is safe by construction.
4. **Failure log, rotated and separate** (3.5), plus surfacing the `Failed`
   count (3.4). Without this the next silent loss is equally invisible.
5. **Translate `0xC00D36C4`** (3.6) and **stop the digest swallowing** (3.7).
   Both trivial, both bought cheaply while in the area.
6. **Brand work** (3.9–3.11) — icons, splash, nav-header mark.
7. **Packaging gates** (3.12, 3.13) and the `CLAUDE.md` rewrite (4.4).
8. **Session-end handling** (3.8) — genuinely last. It cannot help with power
   loss or Modern Standby, which is what actually killed this machine, and the
   sweep in step 3 covers the same ground more completely.

### Where this differs from the stated priority

The stated order was: settle/retry, alert config, sweep, logging, `0xC00D36C4`,
brand.

Two changes recommended:

- **Rebuild Release first.** Not previously on any list. The screenshot supplied
  during this audit is of a four-commit-old binary, which means recent visual
  feedback has been about code that no longer exists.
- **Alert config before retry.** Already agreed in principle; stated here as the
  first code change rather than the second, because it is smaller than the retry
  work and its silent failure is more expensive.

Session-end handling was agreed to be built. It is placed last deliberately: it
is a nicety sitting on top of a gap that step 3 closes, and building it earlier
would create the impression that the durability question is handled.
