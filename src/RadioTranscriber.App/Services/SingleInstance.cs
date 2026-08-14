// ---------------------------------------------------------------------------
// SingleInstance.cs
//
// Ensures only one copy of the app runs at a time, and that launching it again
// brings the running one forward instead of starting a rival.
//
// This matters more here than in most apps. Two copies would watch the same
// Live folder and race each other for the same recordings, and both would write
// to one SQLite file. It is also easy to end up with two by accident, because
// closing the window only hides the app to the tray -- so the "closed" app is
// still running when the user launches it again.
// ---------------------------------------------------------------------------

using System.Runtime.InteropServices;

namespace RadioTranscriber.App.Services;

public static class SingleInstance
{
    // Held for the life of the process. A local variable would be collected and
    // release the mutex, which would silently undo the whole thing.
    private static Mutex? _mutex;

    // "Local\" scopes the name to the current login session rather than the
    // whole machine. Two users signed in at once each get their own instance,
    // which is right: their databases and settings are separate too.
    private const string MutexName = @"Local\RadioTranscriber.SingleInstance";

    /// <summary>
    /// Claims the right to be the running instance.
    /// </summary>
    /// <returns>
    /// True if this process should carry on starting. False if another instance
    /// already holds the claim, in which case that one has been brought to the
    /// front and this process should exit.
    /// </returns>
    /// <remarks>
    /// A named mutex rather than the Windows App SDK's activation redirection:
    /// redirection wants to run before the XAML host starts, which would mean
    /// hand-writing the entry point the framework currently generates. This is
    /// a few lines, needs no async plumbing, and Windows releases the mutex
    /// automatically if the first instance crashes, so a hard kill cannot leave
    /// the app permanently unable to start.
    /// </remarks>
    public static bool ClaimOrHandOver(string windowTitle)
    {
        _mutex = new Mutex(initiallyOwned: true, MutexName, out var isFirst);
        if (isFirst) return true;

        BringToFront(windowTitle);
        return false;
    }

    /// <summary>
    /// Restores and focuses the window belonging to the instance already running.
    /// </summary>
    /// <remarks>
    /// Found by title, because the running instance may be hidden in the tray
    /// and a hidden window is not reported as a process's main window.
    /// FindWindow sees it regardless.
    ///
    /// Both calls are needed: ShowWindow makes a tray-hidden or minimised window
    /// visible again, and SetForegroundWindow puts it in front of whatever the
    /// user is looking at. Windows grants this process the right to do that
    /// because it was itself just launched by the user.
    /// </remarks>
    private static void BringToFront(string windowTitle)
    {
        var existing = WaitForWindow(windowTitle);
        if (existing == 0) return;

        const int SW_SHOW = 5, SW_RESTORE = 9;

        if (IsIconic(existing)) ShowWindow(existing, SW_RESTORE);
        else ShowWindow(existing, SW_SHOW);

        SetForegroundWindow(existing);
    }

    // How long to keep looking for the first instance's window, and how often.
    private const int HandOverTimeoutMs = 10_000;
    private const int PollIntervalMs = 100;

    /// <summary>
    /// Looks for the window, retrying until it appears or the timeout expires.
    /// Returns 0 if it never appears.
    /// </summary>
    /// <remarks>
    /// The retry is the point. Double-clicking the icon twice in quick
    /// succession starts the second process while the first is still loading
    /// XAML and opening the database, so it has claimed the mutex but has no
    /// window yet. A single FindWindow finds nothing, and the second process
    /// exits without doing anything -- so from the user's side the app simply
    /// ignored them, which looks broken.
    ///
    /// Blocking here is safe: this process is on its way out and has no window
    /// of its own to keep responsive. Ten seconds is deliberately generous,
    /// covering a slow cold start. If it does expire the first instance is
    /// wedged rather than merely slow, and nothing this process can do would
    /// help anyway.
    /// </remarks>
    private static nint WaitForWindow(string windowTitle)
    {
        var deadline = Environment.TickCount64 + HandOverTimeoutMs;

        while (true)
        {
            var hwnd = FindWindow(null, windowTitle);
            if (hwnd != 0) return hwnd;
            if (Environment.TickCount64 >= deadline) return 0;
            Thread.Sleep(PollIntervalMs);
        }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint FindWindow(string? className, string windowName);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(nint hwnd, int cmd);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(nint hwnd);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(nint hwnd);
}
