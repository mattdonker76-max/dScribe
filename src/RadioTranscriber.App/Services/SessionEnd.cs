// ---------------------------------------------------------------------------
// SessionEnd.cs
//
// Notices Windows shutting down, restarting, or signing the user out while
// the app is running -- usually hidden in the tray, mid-monitoring.
//
// The window's normal Closing/Closed pipeline does not reliably run on
// session end: Windows sends WM_QUERYENDSESSION and WM_ENDSESSION, then
// terminates the process on a short grace clock. Anything that must happen
// has to happen inside WM_ENDSESSION, quickly.
//
// Two rules, decided deliberately:
//  - WM_QUERYENDSESSION is answered TRUE immediately. This app never holds
//    up a shutdown, so no ShutdownBlockReasonCreate, no veto, no dialog.
//    Everything it protects survives being killed anyway: SQLite runs in WAL
//    mode, writes are one transaction per clip, and a clip caught mid-flight
//    stays in Live where the recovery sweep re-delivers it next launch.
//  - WM_ENDSESSION only protects data. Closing the database cleanly folds
//    the write-ahead log back into the single file; stopping the schedulers
//    keeps a timer from firing into a disposed database during the grace
//    period. No UI work, nothing slow.
//
// Same SetWindowSubclass mechanism as TrayIcon, with its own subclass id so
// the two never collide.
// ---------------------------------------------------------------------------

using System.Runtime.InteropServices;

namespace RadioTranscriber.App.Services;

public sealed class SessionEnd : IDisposable
{
    private const uint WM_QUERYENDSESSION = 0x0011;
    private const uint WM_ENDSESSION = 0x0016;

    // TrayIcon subclasses the same window with id 1.
    private const nuint SubclassId = 2;

    private readonly nint _hwnd;
    private readonly SUBCLASSPROC _subclassProc;
    private bool _protected;

    /// <summary>Raised once when the session is really ending.</summary>
    public event Action? SessionEnding;

    public SessionEnd(nint windowHandle)
    {
        _hwnd = windowHandle;

        // Held in a field so the delegate is not collected while Windows still
        // holds a pointer to it.
        _subclassProc = HandleMessage;
        SetWindowSubclass(_hwnd, _subclassProc, SubclassId, 0);
    }

    private nint HandleMessage(nint hWnd, uint msg, nint wParam, nint lParam, nuint id, nint data)
    {
        switch (msg)
        {
            case WM_QUERYENDSESSION:
                // TRUE, unconditionally and at once. The question is "may the
                // session end?" and the answer is always yes.
                return 1;

            case WM_ENDSESSION when wParam != 0 && !_protected:
                // wParam of zero means some other program vetoed and the
                // session is not ending after all; there is nothing to do.
                // Guarded so a repeated message cannot run the steps twice.
                _protected = true;
                SessionEnding?.Invoke();
                return 0;
        }

        return DefSubclassProc(hWnd, msg, wParam, lParam);
    }

    public void Dispose() => RemoveWindowSubclass(_hwnd, _subclassProc, SubclassId);

    private delegate nint SUBCLASSPROC(nint hWnd, uint msg, nint wParam, nint lParam, nuint id, nint data);

    [DllImport("comctl32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowSubclass(nint hWnd, SUBCLASSPROC callback, nuint id, nint data);

    [DllImport("comctl32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RemoveWindowSubclass(nint hWnd, SUBCLASSPROC callback, nuint id);

    [DllImport("comctl32.dll")]
    private static extern nint DefSubclassProc(nint hWnd, uint msg, nint wParam, nint lParam);
}
