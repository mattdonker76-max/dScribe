// ---------------------------------------------------------------------------
// WindowPlacement.cs
//
// Remembers where the window was, and puts it back there next time -- but only
// after checking that "there" still exists.
//
// The check is the entire point. Saving a position and restoring it blindly is
// the classic way to make an app open completely invisible. A window remembered
// at x = -2540 on an external monitor is nowhere at all once that monitor is
// unplugged: the user gets a taskbar button and a tray icon with no window
// behind them, and the app looks broken rather than misconfigured. Windows does
// not rescue you either -- it relocates windows when a display disappears while
// the app is running, but restoring a saved position at startup is just a move
// to coordinates it has no reason to question.
//
// A laptop with external displays gets undocked routinely, so this is an
// everyday case rather than an edge case, and an invisible app is far worse
// than one that always opens on the laptop screen. Hence: validate, and fall
// back to the primary display when the remembered spot is gone.
//
// Two things that are less obvious than the disconnect case:
//
//   Coordinates are not identity. A display at (-2560, 77) is at those
//   coordinates because of how the desktop is arranged, not because of which
//   monitor it is. Rearranging displays in Settings, or using a different port,
//   can point the same numbers at a different screen or at nothing.
//
//   Size does not survive a scaling change. A window saved at 2250x1425 on a
//   150% display is 1.5x too large for a 100% one. The saved size is therefore
//   re-derived from the DPI it was captured at against the DPI of wherever it
//   is being restored to.
// ---------------------------------------------------------------------------

using System.Runtime.InteropServices;
using Microsoft.UI.Windowing;
using Windows.Graphics;

namespace RadioTranscriber.App.Services;

public static class WindowPlacement
{
    // The smallest slice of the window we are willing to call "still visible".
    // Below this the remembered position is treated as gone rather than nudged
    // back into view, because a window overlapping a surviving display by a few
    // pixels almost certainly belonged to a different one.
    private const int MinVisibleWidth = 200;
    private const int MinVisibleHeight = 120;

    /// <summary>
    /// Puts the window back where it was, if that place still exists.
    /// </summary>
    /// <returns>
    /// True if the window was positioned. False means the caller should fall
    /// back to its normal first-launch sizing on the primary display.
    /// </returns>
    public static bool TryRestore(AppWindow window, WindowBounds? saved)
    {
        if (saved is null || saved.Width <= 0 || saved.Height <= 0) return false;

        var display = FindDisplayFor(saved);
        if (display is null) return false;

        var work = display.WorkArea;

        // Re-derive the size for this display's scaling. A saved DPI of zero
        // means the value predates this field, so assume it was captured at
        // 96 and leave the size alone.
        var savedDpi = saved.Dpi == 0 ? 96u : saved.Dpi;
        var scale = DpiOf(work) / (double)savedDpi;

        var width = (int)(saved.Width * scale);
        var height = (int)(saved.Height * scale);

        // Same clamp as first launch: a window taller than the display is
        // worse than one that opens slightly small.
        width = Math.Min(width, (int)(work.Width * 0.95));
        height = Math.Min(height, (int)(work.Height * 0.95));

        // Pull it fully onto the display. Rescaling can push the far edge off,
        // and the saved position may itself have been partly off-screen.
        var x = Math.Max(work.X, Math.Min(saved.X, work.X + work.Width - width));
        var y = Math.Max(work.Y, Math.Min(saved.Y, work.Y + work.Height - height));

        // Move first, size second -- deliberately two calls, not MoveAndResize.
        //
        // Doing both at once applies the scaling twice. The move lands the
        // window on a display with different scaling, Windows raises
        // WM_DPICHANGED, and the app rescales itself by the same ratio that was
        // already applied to the size above. A window saved as 2250 wide at
        // 150% came back 1000 wide on a 100% display rather than 1500: the
        // ratio squared. Moving first lets that automatic rescale happen and
        // finish, so the explicit resize afterwards has the last word.
        window.Move(new PointInt32(x, y));
        window.Resize(new SizeInt32(width, height));

        if (saved.Maximized && window.Presenter is OverlappedPresenter presenter)
        {
            presenter.Maximize();
        }

        return true;
    }

    /// <summary>
    /// The connected display the saved rectangle still meaningfully sits on,
    /// or null if it does not overlap any of them enough to count.
    /// </summary>
    /// <remarks>
    /// Overlap rather than containment. Parking a window slightly off the edge
    /// of a screen is something users do deliberately, and demanding that the
    /// whole rectangle fit would move windows that were exactly where they were
    /// wanted. Where several displays overlap the rectangle, the one holding
    /// most of it wins.
    /// </remarks>
    private static DisplayArea? FindDisplayFor(WindowBounds saved)
    {
        DisplayArea? best = null;
        var bestArea = 0L;

        // Indexed, not foreach. DisplayArea.FindAll returns a WinRT collection
        // whose enumerator throws "ClassFactory cannot supply requested class"
        // through the C#/WinRT projection -- and because this runs inside the
        // MainWindow constructor, that took the whole app down before it had a
        // window. Reading by index never asks for the enumerator.
        var displays = DisplayArea.FindAll();

        for (var i = 0; i < displays.Count; i++)
        {
            var display = displays[i];
            var work = display.WorkArea;

            var overlapWidth = Math.Min(saved.X + saved.Width, work.X + work.Width)
                             - Math.Max(saved.X, work.X);
            var overlapHeight = Math.Min(saved.Y + saved.Height, work.Y + work.Height)
                              - Math.Max(saved.Y, work.Y);

            if (overlapWidth < MinVisibleWidth || overlapHeight < MinVisibleHeight) continue;

            var area = (long)overlapWidth * overlapHeight;
            if (area <= bestArea) continue;

            best = display;
            bestArea = area;
        }

        return best;
    }

    /// <summary>Effective DPI of the display holding this work area.</summary>
    private static uint DpiOf(RectInt32 work)
    {
        var centre = new Point { X = work.X + work.Width / 2, Y = work.Y + work.Height / 2 };

        var monitor = MonitorFromPoint(centre, MONITOR_DEFAULTTONEAREST);
        if (monitor == 0) return 96;

        // MDT_EFFECTIVE_DPI, which is the one that accounts for the user's
        // scaling setting rather than the panel's physical density.
        return GetDpiForMonitor(monitor, 0, out var dpiX, out _) == 0 ? dpiX : 96;
    }

    private const uint MONITOR_DEFAULTTONEAREST = 2;

    [StructLayout(LayoutKind.Sequential)]
    private struct Point
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll")]
    private static extern nint MonitorFromPoint(Point point, uint flags);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(nint monitor, int type, out uint dpiX, out uint dpiY);
}
