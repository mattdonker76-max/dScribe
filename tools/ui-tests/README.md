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
| `wheel-pages.ps1` | Mouse wheel scrolls every page, and still does after the window crosses a scaling boundary. Takes `-Monitor N`. |
| `wheel-transcripts.ps1` | Wheel works aimed at a real transcript card, not a computed point. |
| `stop-test.ps1` | Stopping mid-transcription does not throw or kill the app. |
| `single-instance-test.ps1` | A second launch hands over to the running instance instead of starting a rival. |
| `window-placement-test.ps1` | The window reopens where it was, and still opens somewhere visible when that display is gone. Backs up and restores `settings.json`. |
| `alert-keywords-test.ps1` | The keyword editor on Settings really writes `alerts_config.json`, and the file stays readable by the Python app. Backs up and restores it. |
| `dpi-check.ps1` | The app reports per-monitor DPI awareness, and lists each display's scaling. |
| `window-titles.ps1` | Diagnostic: lists the app's top-level windows with class and title. |

`dpi-check.ps1` is worth running after **every** Release build. Awareness comes
from `app.manifest`, and losing it silently breaks mouse input on secondary
monitors while everything still looks fine on the primary.

## Choosing a display to test on

Two rules, and the second one is not obvious.

1. **Test on the display the fault was reported on.** Four consecutive runs
   once concluded "works fine" while testing the display the bug was not on.
2. **A 100% display cannot detect a DPI-awareness regression.** Verified by
   experiment on 2026-08-14: a deliberately DPI-unaware build passed almost
   every page on a 100% monitor, because with no scaling mismatch there is
   nothing for Windows to translate and the coordinates are already correct.
   The same build on a 150% display failed on every page. Pick a scaled
   display, or the run proves nothing.

The current machine is laptop 2560x1600 @150% (primary), a 2560x1440 @100%,
and a 2560x1600 @150%. `dpi-check.ps1` prints the live layout; the numbering
`-Monitor` uses is `EnumDisplayMonitors` order, not the numbering in Windows
Settings.

> **That order is not stable.** On 2026-08-14 two runs an hour apart returned
> the displays as 1, 2, 3 and then as 1, 3, 2 — same hardware, nothing
> replugged. `EnumDisplayMonitors` makes no ordering guarantee. So
> `-Monitor 2` does not reliably mean the same screen twice, and a result
> recorded as "display 2 passed" may not describe the display you think.
> Run `dpi-check.ps1` immediately before a wheel test and pick the number from
> that run, and record the *scaling* alongside any result, since that is the
> property that actually matters.

## Proving the wheel test can still fail

The negative control is a build with DPI awareness removed. Recreate it with a
manifest whose `<dpiAware>` is `false` and no `<dpiAwareness>` element:

```
dotnet publish src\RadioTranscriber.App\RadioTranscriber.App.csproj `
  -c Release -r win-x64 -p:Platform=x64 `
  -p:ApplicationManifest=<path>\unaware.manifest -o <scratch>\unaware-build
```

Confirm it really is unaware with `dpi-check.ps1 -Exe <scratch>\unaware-build\...`
— it must report `0 UNAWARE`. Do not infer it from the manifest file: searching
the exe for the manifest text finds nothing, because the manifest lives in a
binary resource. `GetProcessDpiAwareness` is the only honest answer.

Expected result on a 150% display, which is what makes it a usable control:

| Build | Display at 150% |
|---|---|
| Aware (shipping) | WORKS at all three points, every page |
| Unaware (control) | DEAD at the rightmost point, every page |

The rightmost point fails first because an unaware process's coordinate error
grows with distance from the window origin, so the far edge leaves the real
window before the middle does.

> **Then rebuild Release properly, and check it.** Overriding
> `ApplicationManifest` writes into the *shared* `obj\x64` output. A later
> ordinary `dotnet publish` does **not** undo it — MSBuild sees nothing newer
> and keeps the contaminated manifest, so the Release build silently stays
> unaware. This actually happened. Delete `src\RadioTranscriber.App\obj\x64`
> and `bin\x64\Release`, republish, and re-run `dpi-check.ps1` until it says
> `2 Per-monitor aware`.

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
- **A diagnostic script must declare DPI awareness before it measures DPI.**
  `dpi-check.ps1` reported all three displays as 96 DPI at 100% scaling and
  gave virtualised sizes for two of them, because the script itself was
  unaware. It was wrong about exactly the thing it exists to measure, and it
  was wrong in the reassuring direction — a mixed-DPI setup looked uniform.
- **`wheel-pages.ps1` used to resize the window** despite its own header saying
  it did not: it passed a width and height with flags `0x0040`
  (`SWP_SHOWWINDOW`), not `SWP_NOSIZE`. It got away with it only because every
  move crossed a scaling boundary, and the `WM_DPICHANGED` relayout repaired
  the damage before anything was measured. With two displays at the same
  scaling there is no such rescue. It now passes `SWP_NOSIZE` and moves only.
- **`SetForegroundWindow` cannot succeed from a script.** Windows only grants
  it to a process with foreground rights — one the user has just interacted
  with. A process a test started has none, so Windows flashes the taskbar
  button instead of raising the window. On this machine
  `SPI_GETFOREGROUNDLOCKTIMEOUT` reads `2147483647`, so the lock is always on.
  `single-instance-test.ps1` asserted on this and reported a Windows policy as
  an app bug; it passed once only because a real keystroke had just landed.
  It now reports the result as informational. **Raising a window is not
  testable from a script — check it by hand.**
- **A plain `ItemsControl` has no UI Automation peer.** It lays out a panel
  rather than being a control in its own right, so searching for its
  `AutomationId` finds nothing whether or not the list rendered — a guaranteed
  false failure. Assert on a row that should be in it instead.
- **A negative number as the first argument to a PowerShell function binds as a
  parameter name.** `Set-SavedBounds -12000 -9000 1500 950 96` left x and y
  unbound, so the off-screen position was never written and the case reported
  PASS against a build that genuinely opens its window invisible. Wrap negative
  literals in parentheses: `Set-SavedBounds (-12000) (-9000) ...`. Same family
  as the `FindWindow` null trap below — PowerShell quietly binding an argument
  to something other than what it looks like.
- **Find the window by process id, not by title.** Any leftover instance, or
  one the single-instance guard handed over to, answers to the same title. A
  stale window in a perfectly ordinary position will happily report PASS for a
  build whose new window opened off-screen.
- **A creeping position between runs means a default-placed window.** The false
  pass above reported 76,76 then 152,152 then 342,342 across runs. That is
  Windows cascading a window it placed itself, which means the app never
  applied a position at all — not a fallback working correctly.
- **UIA reports offscreen elements as infinite rectangles.** Formatting one
  throws, and its computed area beats every real candidate — so a scrollable
  element with infinite bounds would be chosen as the target and the wheel
  aimed at nothing. Only the order of the format string and the area
  comparison kept that from happening. Such elements are now skipped
  explicitly.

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
