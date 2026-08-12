// ---------------------------------------------------------------------------
// TrayIcon.cs
//
// A notification-area icon, so a tool that runs for hours does not hold a
// taskbar slot.
//
// Implemented with P/Invoke rather than a NuGet package. The Windows App SDK
// has no tray API, and the available wrappers would each need their licence
// vetting for a product being sold. Shell_NotifyIcon is a stable, decades-old
// API and this is about a hundred lines.
//
// Tray clicks arrive as window messages, so the main window is subclassed with
// SetWindowSubclass -- the documented way to add message handling without
// replacing WinUI's own window procedure.
// ---------------------------------------------------------------------------

using System.Runtime.InteropServices;

namespace RadioTranscriber.App.Services;

public sealed class TrayIcon : IDisposable
{
    // Our private message id for tray callbacks. WM_APP is the range Windows
    // reserves for application use.
    private const uint WM_APP = 0x8000;
    private const uint TrayCallbackMessage = WM_APP + 1;

    private const uint NIM_ADD = 0, NIM_MODIFY = 1, NIM_DELETE = 2;
    private const uint NIF_MESSAGE = 0x01, NIF_ICON = 0x02, NIF_TIP = 0x04;

    private const uint WM_LBUTTONUP = 0x0202, WM_RBUTTONUP = 0x0205, WM_COMMAND = 0x0111;

    private const uint TPM_RIGHTBUTTON = 0x0002, TPM_RETURNCMD = 0x0100;
    private const uint MF_STRING = 0x0000, MF_SEPARATOR = 0x0800, MF_GRAYED = 0x0001;

    // Menu command ids.
    private const uint CmdOpen = 1, CmdStart = 2, CmdStop = 3, CmdExit = 4;

    private readonly nint _hwnd;
    private readonly SUBCLASSPROC _subclassProc;
    private bool _added;

    /// <summary>Raised when the user asks to show the window.</summary>
    public event Action? OpenRequested;

    /// <summary>Raised when the user asks to start or stop monitoring.</summary>
    public event Action<bool>? MonitoringRequested;

    /// <summary>Raised when the user chooses Exit; the app should really quit.</summary>
    public event Action? ExitRequested;

    public TrayIcon(nint windowHandle)
    {
        _hwnd = windowHandle;

        // Held in a field so the delegate is not collected while Windows still
        // holds a pointer to it -- a classic P/Invoke crash.
        _subclassProc = HandleMessage;
        SetWindowSubclass(_hwnd, _subclassProc, 1, 0);
    }

    public void Show(string tooltip)
    {
        var data = CreateData(tooltip);
        Shell_NotifyIcon(_added ? NIM_MODIFY : NIM_ADD, ref data);
        _added = true;
    }

    /// <summary>
    /// Updates the tooltip, which is where the alert count is surfaced.
    /// </summary>
    /// <remarks>
    /// Windows offers no supported way to draw a number over a tray icon, so
    /// the count goes in the tooltip. Overlaying digits would mean rendering a
    /// bitmap per change, which is a lot of machinery for a number the user
    /// reads once.
    /// </remarks>
    public void UpdateTooltip(string tooltip)
    {
        if (!_added) return;
        var data = CreateData(tooltip);
        Shell_NotifyIcon(NIM_MODIFY, ref data);
    }

    private NOTIFYICONDATA CreateData(string tooltip) => new()
    {
        cbSize = Marshal.SizeOf<NOTIFYICONDATA>(),
        hWnd = _hwnd,
        uID = 1,
        uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP,
        uCallbackMessage = TrayCallbackMessage,
        hIcon = GetAppIcon(),

        // The tooltip field is a fixed 128-character buffer; anything longer is
        // truncated by the marshaller rather than rejected.
        szTip = tooltip.Length > 127 ? tooltip[..127] : tooltip,
    };

    /// <summary>
    /// The icon to show. Falls back to the stock application icon.
    /// </summary>
    /// <remarks>
    /// The executable currently carries no icon of its own; branding belongs
    /// with packaging in Phase 5. Until then the stock icon keeps this
    /// functional rather than blank.
    /// </remarks>
    private static nint GetAppIcon()
    {
        var exe = Environment.ProcessPath;
        if (!string.IsNullOrEmpty(exe))
        {
            var extracted = ExtractIcon(GetModuleHandle(null), exe, 0);
            if (extracted != 0 && extracted != 1) return extracted;
        }

        return LoadIcon(0, 32512); // IDI_APPLICATION
    }

    private nint HandleMessage(nint hWnd, uint msg, nint wParam, nint lParam, nuint id, nint data)
    {
        if (msg == TrayCallbackMessage)
        {
            switch ((uint)lParam)
            {
                case WM_LBUTTONUP:
                    OpenRequested?.Invoke();
                    return 0;

                case WM_RBUTTONUP:
                    ShowMenu();
                    return 0;
            }
        }

        return DefSubclassProc(hWnd, msg, wParam, lParam);
    }

    private void ShowMenu()
    {
        var menu = CreatePopupMenu();
        if (menu == 0) return;

        try
        {
            var running = MonitoringService.Instance.IsRunning;

            AppendMenu(menu, MF_STRING, CmdOpen, "Open Radio Transcriber");
            AppendMenu(menu, MF_SEPARATOR, 0, null);
            AppendMenu(menu, MF_STRING | (running ? MF_GRAYED : 0), CmdStart, "Start monitoring");
            AppendMenu(menu, MF_STRING | (running ? 0 : MF_GRAYED), CmdStop, "Stop monitoring");
            AppendMenu(menu, MF_SEPARATOR, 0, null);
            AppendMenu(menu, MF_STRING, CmdExit, "Exit");

            GetCursorPos(out var point);

            // Required by the API: without it the menu stays open when the user
            // clicks elsewhere.
            SetForegroundWindow(_hwnd);

            var choice = TrackPopupMenu(menu, TPM_RIGHTBUTTON | TPM_RETURNCMD,
                point.X, point.Y, 0, _hwnd, 0);

            switch ((uint)choice)
            {
                case CmdOpen: OpenRequested?.Invoke(); break;
                case CmdStart: MonitoringRequested?.Invoke(true); break;
                case CmdStop: MonitoringRequested?.Invoke(false); break;
                case CmdExit: ExitRequested?.Invoke(); break;
            }
        }
        finally
        {
            DestroyMenu(menu);
        }
    }

    public void Dispose()
    {
        if (_added)
        {
            var data = CreateData("");
            Shell_NotifyIcon(NIM_DELETE, ref data);
            _added = false;
        }

        RemoveWindowSubclass(_hwnd, _subclassProc, 1);
    }

    // -----------------------------------------------------------------------
    // Interop
    // -----------------------------------------------------------------------

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATA
    {
        public int cbSize;
        public nint hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public nint hIcon;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szTip;

        public uint dwState;
        public uint dwStateMask;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string szInfo;

        public uint uTimeoutOrVersion;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string szInfoTitle;

        public uint dwInfoFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    private delegate nint SUBCLASSPROC(nint hWnd, uint msg, nint wParam, nint lParam, nuint id, nint data);

    // DllImport rather than the newer LibraryImport: the LibraryImport source
    // generator emits unsafe code, which would mean enabling AllowUnsafeBlocks
    // for the whole project. That is a poor trade for a dozen interop calls,
    // and the marshalling performance difference is irrelevant for a tray icon.

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Shell_NotifyIcon(uint message, ref NOTIFYICONDATA data);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern nint ExtractIcon(nint hInst, string exeFileName, int iconIndex);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern nint GetModuleHandle(string? moduleName);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint LoadIcon(nint hInstance, nint iconName);

    [DllImport("user32.dll")]
    private static extern nint CreatePopupMenu();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AppendMenu(nint hMenu, uint flags, uint idNewItem, string? newItem);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyMenu(nint hMenu);

    [DllImport("user32.dll")]
    private static extern int TrackPopupMenu(nint hMenu, uint flags, int x, int y, int reserved, nint hWnd, nint rect);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out POINT point);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(nint hWnd);

    [DllImport("comctl32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowSubclass(nint hWnd, SUBCLASSPROC callback, nuint id, nint data);

    [DllImport("comctl32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RemoveWindowSubclass(nint hWnd, SUBCLASSPROC callback, nuint id);

    [DllImport("comctl32.dll")]
    private static extern nint DefSubclassProc(nint hWnd, uint msg, nint wParam, nint lParam);
}
