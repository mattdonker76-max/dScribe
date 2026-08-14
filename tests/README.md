# Automated tests

```
dotnet test
```

Roughly 50 tests, well under a second. Run them after any change to
`RadioTranscriber.Core`.

## What is here, and what is not

These cover **Core only** — the engine. Core has no window, no GPU and no user,
so its logic runs anywhere in milliseconds. That is what makes these worth
running on every change rather than occasionally.

They deliberately do **not** cover the WinUI app. Windows, monitors, mouse
input and DPI cannot be meaningfully faked, and every UI bug this project has
hit was found by driving the real thing. That is what `tools/ui-tests` is for.

**The two are complements, not alternatives.** Neither can do the other's job:

| | Automated tests | `tools/ui-tests` |
|---|---|---|
| Covers | Core logic | The running app |
| Speed | Under a second | Minutes, steals focus |
| Run | Every change | Before a release, or when hunting a UI bug |
| Catches | Regressions in rules and parsing | DPI, input, window and lifecycle faults |

Nothing here ships. The test project is never referenced by the app, so it is
not in the MSIX.

## Recordings are not in git

The audio tests need real MP3s. Those are the user's own radio traffic —
thousands of files, and not ours to redistribute — so they are not committed.

Tests that need them **skip** rather than pass, and skips show in the run
summary (`Skipped: 3`). A silent pass would claim the VBR guard had been
verified when it never ran, which is exactly the sort of false assurance this
repository keeps getting bitten by.

They are found automatically in `Radio-Data` under the repository. Point them
elsewhere with:

```
$env:RT_SAMPLE_AUDIO = "D:\some\folder\of\mp3s"
```

## Why these tests exist

Each one guards something that has actually broken, or a rule that breaks
silently:

- **`AudioPipelineTests`** — VBR MP3s decoding short was the worst bug the
  Python version ever had, and it was invisible: the transcript simply stopped
  early and looked like the traffic had. These tests found a real defect on the
  first run, described below.
- **`AlertRulesTests`** — mostly ported from a throwaway console program that
  caught an emptied keyword list being silently replaced with the 33 defaults.
  That program was deleted; nothing would have caught it twice.
- **`RecordingFilenameTests`** — a parsing mistake is not a crash, it is a log
  full of calls attributed to the wrong unit.
- **`GroupingAndExportTests`** — threads that split in the wrong place still
  render fine, and a CSV with a broken quote still opens, just with the columns
  shifted from that row onward.

### The first thing they found

On the very first run against real recordings, 13 of 40 were flagged as
truncated decodes. Every one was short by *exactly* 0.033 s regardless of
length — 528 samples, the MPEG encoder delay, which is padding and is correctly
discarded.

The decoding was fine. The **canary** was wrong: a flat 2% tolerance fires on
short clips, because 33 ms is 2.2% of a 1.5 s recording but 7.6% of a 0.4 s one.
Radio traffic is mostly short transmissions, so it was crying wolf on about a
third of everything. The tolerance now has an absolute floor as well as a
percentage.

## Adding tests

Prefer Core. If something in the app is worth testing, consider whether the
logic can move to Core first — that is usually the better change anyway.

Follow the existing naming: a sentence that states the rule, so a failure reads
as a claim that stopped being true (`An_emptied_list_stays_empty`) rather than
as the name of a method.
