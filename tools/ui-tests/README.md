# UI verification scripts

Scripts that drive the running app through UI Automation and synthetic input,
and **measure** the result rather than eyeballing it. They exist because three
separate UI bugs during testing could not be reproduced or proven fixed by
reading code, and because several confident "it's broken" conclusions turned out
to be faults in the test rather than the app.

They are PowerShell 5.1 and take a `-Exe` parameter, defaulting to the Debug
build. Point them at the Release build before shipping — the manifest and
packaging differ, and that is the copy the customer runs.

**They steal focus.** The app window will appear, jump to the front and vanish
repeatedly. Do not start one while doing something else on the machine.

## The scripts

| Script | Proves |
|---|---|
| `wheel-pages.ps1` | Mouse wheel scrolls every page. Takes `-Monitor N`. |
| `wheel-transcripts.ps1` | Wheel works aimed at a real transcript card, not a computed point. |
| `stop-test.ps1` | Stopping mid-transcription does not throw or kill the app. |
| `single-instance-test.ps1` | A second launch hands over to the running instance instead of starting a rival. |
| `dpi-check.ps1` | The app reports per-monitor DPI awareness, and lists each display's scaling. |
| `window-titles.ps1` | Diagnostic: lists the app's top-level windows with class and title. |

`dpi-check.ps1` is worth running after **every** Release build. Awareness comes
from `app.manifest`, and losing it silently breaks mouse input on secondary
monitors while everything still looks fine on the primary.

## Traps these scripts already hit

Every one of these produced a confident, wrong result before it was found. If a
script says the app is broken, suspect this list first.

- **Test on the display the bug is on.** Four full runs concluded "works fine"
  while the app opened on the laptop screen and the fault was on the second
  monitor. Hence `-Monitor`.
- **Never resize the window with `SetWindowPos`.** It resizes the HWND without
  relaying out the XAML island. In that desynced state the wheel genuinely does
  nothing anywhere — a real WinUI behaviour, but not a state a user can create.
- **UI Automation reports unclipped bounds.** A ScrollViewer taller than the
  window extends below it, so the centre of its rectangle can be the status bar
  or the desktop.
- **`FindWindow(null, title)` finds nothing from PowerShell.** `$null` binds to
  a `[string]` parameter as an empty string, and an empty class name matches no
  window. Declare the parameter as `IntPtr` and pass `IntPtr::Zero`.
- **Coordinate spaces.** UIA reports physical pixels; a DPI-unaware script
  drives the cursor in a virtualised space. On a 150% display that is a 1.5x
  error that puts every click outside the window. `wheel-pages.ps1` declares
  per-monitor awareness up front to keep both in the same space.
- **Pick the failure signal from what the bug does.** The Stop crash surfaced as
  an exception coming back out of the UIA `Invoke` call, not as a crash log
  entry or a dead process. A test checking only "did the app exit" passed the
  broken build.

## Rule

**A UI test that cannot fail on demand is not evidence.** Every fix here was
confirmed by building the code *without* the fix, running the same script, and
watching it fail — then restoring the fix and watching it pass. Do that before
believing a green result.

## Data safety

These run against the real database and the real recordings folder. That is
deliberate: the last attempt to verify against live data destroyed 414 audio
files, and the lesson recorded in `SESSION-NOTES.md` was to enumerate what an
action can reach from the code being tested, not from memory.

None of these scripts click a destructive control. `stop-test.ps1` does
transcribe whatever is waiting in `Live`, which is the app's normal job, but it
means the folder empties as you test. Take a backup from Settings first if that
matters.
