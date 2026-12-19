using System.Runtime.InteropServices;

namespace TarazedCad.Platform.Win32;

// Win32 interop declarations. Every struct is blittable with sequential layout so that it matches the C definition on
// both x86 and x64 (pointer-sized fields are IntPtr/nint/nuint/pointers). Every import names the explicit W entry point
// (ExactSpelling) so no ANSI/Unicode guessing is involved. Sizes are verified by Win32Native.LayoutProblems().

/// <summary>A point in pixels (screen or client coordinates, depending on the call).</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct POINT { public int X, Y; }

/// <summary>A rectangle in pixels; Right and Bottom are exclusive, so width = Right - Left.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct RECT { public int Left, Top, Right, Bottom; }

/// <summary>
/// Monitor geometry: rcMonitor is the whole screen, rcWork the part not covered by the taskbar. cbSize must be set
/// before the call.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal struct MONITORINFO { public int cbSize; public RECT rcMonitor, rcWork; public uint dwFlags; }

/// <summary>
/// A window class: the template windows are created from, chiefly the window procedure (the callback that receives
/// every message), class styles, icons and cursor. cbSize must be set.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal struct WNDCLASSEXW
{
    public uint cbSize;
    public uint style;
    public IntPtr lpfnWndProc;
    public int cbClsExtra;
    public int cbWndExtra;
    public IntPtr hInstance;
    public IntPtr hIcon;
    public IntPtr hCursor;
    public IntPtr hbrBackground;
    public IntPtr lpszMenuName;
    public IntPtr lpszClassName;
    public IntPtr hIconSm;
}

/// <summary>
/// One queued message: target window, message number, two message-specific parameters (wParam, lParam), the time and
/// the cursor position when it was posted.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal struct MSG
{
    public IntPtr hwnd;
    public uint message;
    public nuint wParam;
    public nint lParam;
    public uint time;
    public POINT pt;
}

/// <summary>
/// GDI's description of a window's frame buffer: colour, alpha, depth and stencil bits, double buffering, OpenGL
/// support. Used to request a format and to read one back.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal struct PIXELFORMATDESCRIPTOR
{
    public ushort nSize;
    public ushort nVersion;
    public uint dwFlags;
    public byte iPixelType;
    public byte cColorBits;
    public byte cRedBits;
    public byte cRedShift;
    public byte cGreenBits;
    public byte cGreenShift;
    public byte cBlueBits;
    public byte cBlueShift;
    public byte cAlphaBits;
    public byte cAlphaShift;
    public byte cAccumBits;
    public byte cAccumRedBits;
    public byte cAccumGreenBits;
    public byte cAccumBlueBits;
    public byte cAccumAlphaBits;
    public byte cDepthBits;
    public byte cStencilBits;
    public byte cAuxBuffers;
    public byte iLayerType;
    public byte bReserved;
    public uint dwLayerMask;
    public uint dwVisibleMask;
    public uint dwDamageMask;
}

/// <summary>Request for a WM_MOUSELEAVE message when the cursor leaves the window (TME_LEAVE).</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct TRACKMOUSEEVENT
{
    public uint cbSize;
    public uint dwFlags;
    public IntPtr hwndTrack;
    public uint dwHoverTime;
}

/// <summary>
/// In/out block of the classic Open / Save As dialogs. lpstrFilter is a list of NUL-terminated strings in
/// (description, pattern) pairs, ended by an extra NUL; lpstrFile receives the chosen path.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct OPENFILENAMEW
{
    public uint lStructSize;
    public IntPtr hwndOwner;
    public IntPtr hInstance;
    public char* lpstrFilter;
    public char* lpstrCustomFilter;
    public uint nMaxCustFilter;
    public uint nFilterIndex;
    public char* lpstrFile;
    public uint nMaxFile;
    public char* lpstrFileTitle;
    public uint nMaxFileTitle;
    public char* lpstrInitialDir;
    public char* lpstrTitle;
    public uint Flags;
    public ushort nFileOffset;
    public ushort nFileExtension;
    public char* lpstrDefExt;
    public IntPtr lCustData;
    public IntPtr lpfnHook;
    public char* lpTemplateName;
    public void* pvReserved;
    public uint dwReserved;
    public uint FlagsEx;
}

internal static unsafe class Win32Native
{
    // DLL names; all ship with every Windows install.
    private const string User32 = "user32.dll", Kernel32 = "kernel32.dll", Gdi32 = "gdi32.dll",
        OpenGL32 = "opengl32.dll", Shell32 = "shell32.dll", Shcore = "shcore.dll", Comdlg32 = "comdlg32.dll", Wtsapi32 = "wtsapi32.dll";

    // ---- window styles / messages / misc constants
    // Class styles: CS_OWNDC gives each window a private device context (needed for OpenGL); H/VREDRAW repaint all of
    // the client area after a resize.
    public const uint CS_VREDRAW = 0x0001, CS_HREDRAW = 0x0002, CS_OWNDC = 0x0020;
    public const uint WS_OVERLAPPEDWINDOW = 0x00CF0000, WS_THICKFRAME = 0x00040000, WS_MAXIMIZEBOX = 0x00010000;
    public const uint WS_CLIPSIBLINGS = 0x04000000, WS_CLIPCHILDREN = 0x02000000, WS_POPUP = 0x80000000;
    public const uint WS_EX_APPWINDOW = 0x00040000;
    // Let Windows choose the window position or size.
    public const int CW_USEDEFAULT = unchecked((int)0x80000000);
    // ShowWindow commands.
    public const int SW_HIDE = 0, SW_SHOWNORMAL = 1, SW_SHOWMAXIMIZED = 3, SW_SHOW = 5, SW_RESTORE = 9;
    // SetWindowPos flags: which of position, size, z-order and activation to leave alone; FRAMECHANGED re-evaluates
    // the frame after a style change.
    public const uint SWP_NOSIZE = 0x1, SWP_NOMOVE = 0x2, SWP_NOZORDER = 0x4, SWP_NOACTIVATE = 0x10, SWP_FRAMECHANGED = 0x20;
    // Message pump: PM_REMOVE takes the message off the queue; QS_ALLINPUT / MWMO_INPUTAVAILABLE make
    // MsgWaitForMultipleObjectsEx wake for any input, even input already seen.
    public const uint PM_REMOVE = 0x0001;
    public const uint QS_ALLINPUT = 0x04FF;
    public const uint MWMO_INPUTAVAILABLE = 0x0004;
    public const uint INFINITE = 0xFFFFFFFF;

    // Window message numbers (WM_*), from WinUser.h. Each message defines what its wParam and lParam carry.
    public const uint WM_NULL = 0x0000, WM_DESTROY = 0x0002, WM_SIZE = 0x0005, WM_SETFOCUS = 0x0007, WM_KILLFOCUS = 0x0008;
    public const uint WM_PAINT = 0x000F, WM_CLOSE = 0x0010, WM_QUIT = 0x0012, WM_ERASEBKGND = 0x0014, WM_SETCURSOR = 0x0020;
    public const uint WM_COPYDATA = 0x004A, WM_COPYGLOBALDATA = 0x0049;
    public const uint WM_KEYDOWN = 0x0100, WM_KEYUP = 0x0101, WM_CHAR = 0x0102, WM_SYSKEYDOWN = 0x0104, WM_SYSKEYUP = 0x0105;
    public const uint WM_SYSCHAR = 0x0106, WM_UNICHAR = 0x0109, WM_SYSCOMMAND = 0x0112;
    public const uint WM_MOUSEMOVE = 0x0200, WM_LBUTTONDOWN = 0x0201, WM_LBUTTONUP = 0x0202, WM_RBUTTONDOWN = 0x0204;
    public const uint WM_RBUTTONUP = 0x0205, WM_MBUTTONDOWN = 0x0207, WM_MBUTTONUP = 0x0208, WM_MOUSEWHEEL = 0x020A;
    public const uint WM_XBUTTONDOWN = 0x020B, WM_XBUTTONUP = 0x020C, WM_MOUSEHWHEEL = 0x020E;
    public const uint WM_CAPTURECHANGED = 0x0215, WM_ENTERSIZEMOVE = 0x0231, WM_EXITSIZEMOVE = 0x0232, WM_DROPFILES = 0x0233;
    public const uint WM_MOUSELEAVE = 0x02A3, WM_DPICHANGED = 0x02E0;
    // Activation, display, power and session (lock / unlock / remote connect) notifications, used to recover the
    // window and drop stuck keys after the screen was locked or the machine slept.
    public const uint WM_ACTIVATE = 0x0006, WM_DISPLAYCHANGE = 0x007E, WM_POWERBROADCAST = 0x0218, WM_WTSSESSION_CHANGE = 0x02B1;
    public const int WA_INACTIVE = 0;
    public const int WTS_CONSOLE_CONNECT = 0x1, WTS_REMOTE_CONNECT = 0x3, WTS_SESSION_LOCK = 0x7, WTS_SESSION_UNLOCK = 0x8;
    public const uint NOTIFY_FOR_THIS_SESSION = 0;
    public const int PBT_APMRESUMESUSPEND = 0x7, PBT_APMRESUMEAUTOMATIC = 0x12;
    // RedrawWindow flags: invalidate, erase, include the frame, include child windows.
    public const uint RDW_INVALIDATE = 0x1, RDW_ERASE = 0x4, RDW_ALLCHILDREN = 0x80, RDW_FRAME = 0x400;
    // Virtual-key codes of the mouse buttons, for GetAsyncKeyState.
    public const int VK_LBUTTON = 0x01, VK_RBUTTON = 0x02, VK_MBUTTON = 0x04, VK_XBUTTON1 = 0x05, VK_XBUTTON2 = 0x06;
    // WM_UNICHAR probe value: a window answering TRUE to it accepts UTF-32 characters.
    public const uint UNICODE_NOCHAR = 0xFFFF;
    // WM_SYSCOMMAND code for the keyboard opening the window menu (Alt or F10 pressed alone).
    public const int SC_KEYMENU = 0xF100;
    public const int SIZE_MAXIMIZED = 2, SIZE_MINIMIZED = 1;
    // WM_SETCURSOR hit-test code for the client area (as opposed to borders and title bar).
    public const int HTCLIENT = 1;
    // Wheel movement per notch in WM_MOUSEWHEEL / WM_MOUSEHWHEEL.
    public const int WHEEL_DELTA = 120;
    public const uint TME_LEAVE = 0x00000002;
    // ChangeWindowMessageFilterEx action: let this message through User Interface Privilege Isolation (UIPI) even
    // from a less privileged process.
    public const uint MSGFLT_ALLOW = 1;
    // Clipboard format for UTF-16 text, and the global-memory flag the clipboard requires.
    public const uint CF_UNICODETEXT = 13;
    public const uint GMEM_MOVEABLE = 0x0002;
    // GetDeviceCaps index of the horizontal DPI (fallback before per-window DPI existed).
    public const int LOGPIXELSX = 88;

    // VK_MENU is Alt; VK_SNAPSHOT is Print Screen; VK_PROCESSKEY means an input method editor (IME) has the key.
    public const int VK_SHIFT = 0x10, VK_CONTROL = 0x11, VK_MENU = 0x12, VK_SNAPSHOT = 0x2C, VK_PROCESSKEY = 0xE5;
    public const int VK_LSHIFT = 0xA0, VK_RSHIFT = 0xA1, VK_LWIN = 0x5B, VK_RWIN = 0x5C;

    // Standard system cursors and icon (integer resource ids for LoadCursorW / LoadIconW).
    public const int IDC_ARROW = 32512, IDC_IBEAM = 32513, IDC_CROSS = 32515, IDC_SIZEALL = 32646;
    public const int IDC_SIZEWE = 32644, IDC_SIZENS = 32645, IDC_NO = 32648, IDC_HAND = 32649, IDI_APPLICATION = 32512;

    // Per-monitor DPI awareness v2 (Windows 10 1703+): the window works in physical pixels, gets WM_DPICHANGED when
    // it moves between monitors, and Windows scales the title bar and borders itself.
    public static readonly IntPtr DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 = new(-4);
    public const int PROCESS_PER_MONITOR_DPI_AWARE = 2;

    // ---- pixel formats / WGL
    // Legacy GDI pixel-format flags and types.
    public const uint PFD_DOUBLEBUFFER = 0x1, PFD_DRAW_TO_WINDOW = 0x4, PFD_SUPPORT_OPENGL = 0x20, PFD_GENERIC_FORMAT = 0x40;
    public const byte PFD_TYPE_RGBA = 0, PFD_MAIN_PLANE = 0;

    // Attribute names of WGL_ARB_pixel_format, WGL_ARB_multisample and WGL_ARB_create_context(_profile). These are
    // extension functions, only reachable through wglGetProcAddress once a legacy context is current.
    public const int WGL_DRAW_TO_WINDOW_ARB = 0x2001, WGL_ACCELERATION_ARB = 0x2003, WGL_SUPPORT_OPENGL_ARB = 0x2010;
    public const int WGL_DOUBLE_BUFFER_ARB = 0x2011, WGL_PIXEL_TYPE_ARB = 0x2013, WGL_COLOR_BITS_ARB = 0x2014;
    public const int WGL_ALPHA_BITS_ARB = 0x201B, WGL_DEPTH_BITS_ARB = 0x2022, WGL_STENCIL_BITS_ARB = 0x2023;
    public const int WGL_FULL_ACCELERATION_ARB = 0x2027, WGL_TYPE_RGBA_ARB = 0x202B;
    public const int WGL_SAMPLE_BUFFERS_ARB = 0x2041, WGL_SAMPLES_ARB = 0x2042;
    public const int WGL_CONTEXT_MAJOR_VERSION_ARB = 0x2091, WGL_CONTEXT_MINOR_VERSION_ARB = 0x2092, WGL_CONTEXT_FLAGS_ARB = 0x2094;
    public const int WGL_CONTEXT_PROFILE_MASK_ARB = 0x9126, WGL_CONTEXT_CORE_PROFILE_BIT_ARB = 0x1;
    public const int WGL_CONTEXT_DEBUG_BIT_ARB = 0x1, WGL_CONTEXT_FORWARD_COMPATIBLE_BIT_ARB = 0x2;
    public const int ERROR_INVALID_VERSION_ARB = 0x2095, ERROR_INVALID_PROFILE_ARB = 0x2096;

    // ---- comdlg32
    // Open / Save dialog flags: ask before overwriting, hide "read only", do not change the process's current
    // directory, the folder or file must exist, Explorer-style dialog.
    public const uint OFN_OVERWRITEPROMPT = 0x2, OFN_HIDEREADONLY = 0x4, OFN_NOCHANGEDIR = 0x8, OFN_PATHMUSTEXIST = 0x800;
    public const uint OFN_FILEMUSTEXIST = 0x1000, OFN_EXPLORER = 0x80000;

    // ---------------------------------------------------------------- user32
    // SetLastError = true: the import saves GetLastError right after the call so Marshal.GetLastPInvokeError reads
    // the real error code.
    [DllImport(User32, ExactSpelling = true, SetLastError = true)] public static extern ushort RegisterClassExW(WNDCLASSEXW* wc);
    [DllImport(User32, ExactSpelling = true, SetLastError = true)] public static extern int UnregisterClassW(char* className, IntPtr hInstance);
    [DllImport(User32, ExactSpelling = true, SetLastError = true)]
    public static extern IntPtr CreateWindowExW(uint exStyle, char* className, char* windowName, uint style, int x, int y, int width, int height,
        IntPtr parent, IntPtr menu, IntPtr hInstance, IntPtr param);
    [DllImport(User32, ExactSpelling = true, SetLastError = true)] public static extern int DestroyWindow(IntPtr hwnd);
    public const uint MONITOR_DEFAULTTONEAREST = 2;
    [DllImport(User32, ExactSpelling = true)] public static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
    [DllImport(User32, ExactSpelling = true)] public static extern int GetMonitorInfoW(IntPtr monitor, MONITORINFO* info);
    [DllImport(User32, ExactSpelling = true, SetLastError = true)] public static extern int GetWindowRect(IntPtr hwnd, RECT* rect);
    // Default handling for every message the window procedure does not handle itself.
    [DllImport(User32, ExactSpelling = true)] public static extern nint DefWindowProcW(IntPtr hwnd, uint msg, nuint wParam, nint lParam);
    // PeekMessageW returns at once (0 = queue empty); WaitMessage and MsgWaitForMultipleObjectsEx block until
    // something arrives.
    [DllImport(User32, ExactSpelling = true)] public static extern int PeekMessageW(MSG* msg, IntPtr hwnd, uint min, uint max, uint remove);
    [DllImport(User32, ExactSpelling = true)] public static extern int TranslateMessage(MSG* msg);
    [DllImport(User32, ExactSpelling = true)] public static extern nint DispatchMessageW(MSG* msg);
    [DllImport(User32, ExactSpelling = true, SetLastError = true)] public static extern int WaitMessage();
    [DllImport(User32, ExactSpelling = true, SetLastError = true)]
    public static extern uint MsgWaitForMultipleObjectsEx(uint count, IntPtr* handles, uint milliseconds, uint wakeMask, uint flags);
    [DllImport(User32, ExactSpelling = true, SetLastError = true)] public static extern int PostMessageW(IntPtr hwnd, uint msg, nuint wParam, nint lParam);
    [DllImport(User32, ExactSpelling = true)] public static extern int ShowWindow(IntPtr hwnd, int cmd);
    [DllImport(User32, ExactSpelling = true)] public static extern int IsWindowVisible(IntPtr hwnd);
    [DllImport(User32, ExactSpelling = true)] public static extern int IsZoomed(IntPtr hwnd);
    [DllImport(User32, ExactSpelling = true)] public static extern int IsIconic(IntPtr hwnd);
    [DllImport(User32, ExactSpelling = true, SetLastError = true)] public static extern int SetWindowTextW(IntPtr hwnd, char* text);
    [DllImport(User32, ExactSpelling = true, SetLastError = true)] public static extern int GetClientRect(IntPtr hwnd, RECT* rect);
    [DllImport(User32, ExactSpelling = true, SetLastError = true)]
    public static extern int SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);
    [DllImport(User32, ExactSpelling = true, SetLastError = true)] public static extern int AdjustWindowRectEx(RECT* rect, uint style, int menu, uint exStyle);
    [DllImport(User32, ExactSpelling = true, SetLastError = true)] public static extern int AdjustWindowRectExForDpi(RECT* rect, uint style, int menu, uint exStyle, uint dpi);
    [DllImport(User32, ExactSpelling = true)] public static extern uint GetDpiForWindow(IntPtr hwnd);
    [DllImport(User32, ExactSpelling = true, SetLastError = true)] public static extern int SetProcessDpiAwarenessContext(IntPtr value);
    [DllImport(User32, ExactSpelling = true)] public static extern int SetProcessDPIAware();
    [DllImport(User32, ExactSpelling = true)] public static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport(User32, ExactSpelling = true)] public static extern int ReleaseDC(IntPtr hwnd, IntPtr hdc);
    [DllImport(User32, ExactSpelling = true, SetLastError = true)] public static extern IntPtr LoadCursorW(IntPtr hInstance, IntPtr name);
    [DllImport(User32, ExactSpelling = true, SetLastError = true)] public static extern IntPtr LoadIconW(IntPtr hInstance, IntPtr name);
    [DllImport(User32, ExactSpelling = true)] public static extern IntPtr SetCursor(IntPtr cursor);
    [DllImport(User32, ExactSpelling = true)] public static extern IntPtr SetCapture(IntPtr hwnd);
    [DllImport(User32, ExactSpelling = true)] public static extern int ReleaseCapture();
    [DllImport(User32, ExactSpelling = true)] public static extern IntPtr GetCapture();
    // GetKeyState: state as of the message being handled (high bit = down); GetAsyncKeyState below: state right now.
    [DllImport(User32, ExactSpelling = true)] public static extern short GetKeyState(int vk);
    [DllImport(User32, ExactSpelling = true)] public static extern int ScreenToClient(IntPtr hwnd, POINT* pt);
    [DllImport(User32, ExactSpelling = true)] public static extern int GetCursorPos(POINT* pt);
    [DllImport(User32, ExactSpelling = true)] public static extern int ClientToScreen(IntPtr hwnd, POINT* pt);
    [DllImport(User32, ExactSpelling = true)] public static extern int SetCursorPos(int x, int y);
    [DllImport(User32, ExactSpelling = true)] public static extern int TrackMouseEvent(TRACKMOUSEEVENT* tme);
    [DllImport(User32, ExactSpelling = true, SetLastError = true)] public static extern int OpenClipboard(IntPtr hwnd);
    [DllImport(User32, ExactSpelling = true, SetLastError = true)] public static extern int CloseClipboard();
    [DllImport(User32, ExactSpelling = true, SetLastError = true)] public static extern int EmptyClipboard();
    [DllImport(User32, ExactSpelling = true, SetLastError = true)] public static extern IntPtr GetClipboardData(uint format);
    [DllImport(User32, ExactSpelling = true, SetLastError = true)] public static extern IntPtr SetClipboardData(uint format, IntPtr mem);
    [DllImport(User32, ExactSpelling = true, SetLastError = true)] public static extern int ChangeWindowMessageFilterEx(IntPtr hwnd, uint msg, uint action, IntPtr filter);
    [DllImport(User32, ExactSpelling = true)] public static extern IntPtr GetActiveWindow();
    [DllImport(User32, ExactSpelling = true)] public static extern int ValidateRect(IntPtr hwnd, RECT* rect);
    [DllImport(User32, ExactSpelling = true)] public static extern int RedrawWindow(IntPtr hwnd, RECT* update, IntPtr region, uint flags);
    [DllImport(User32, ExactSpelling = true)] public static extern short GetAsyncKeyState(int vk);
    // Session change notifications (lock / unlock, remote connect) as WM_WTSSESSION_CHANGE.
    [DllImport(Wtsapi32, ExactSpelling = true)] public static extern int WTSRegisterSessionNotification(IntPtr hwnd, uint flags);
    [DllImport(Wtsapi32, ExactSpelling = true)] public static extern int WTSUnRegisterSessionNotification(IntPtr hwnd);
    [DllImport(User32, ExactSpelling = true)] public static extern int SetForegroundWindow(IntPtr hwnd);
    // Window icons
    public const uint WM_SETICON = 0x0080, IMAGE_ICON = 1, LR_DEFAULTCOLOR = 0;
    public const int ICON_SMALL = 0, ICON_BIG = 1, SM_CXICON = 11, SM_CXSMICON = 49;
    [DllImport(User32, ExactSpelling = true, SetLastError = true)] public static extern IntPtr LoadImageW(IntPtr hInstance, IntPtr name, uint type, int cx, int cy, uint flags);
    [DllImport(User32, ExactSpelling = true, SetLastError = true)] public static extern int DestroyIcon(IntPtr icon);
    [DllImport(User32, ExactSpelling = true)] public static extern int GetSystemMetrics(int index);
    [DllImport(User32, ExactSpelling = true)] public static extern int GetSystemMetricsForDpi(int index, uint dpi);
    [DllImport(User32, ExactSpelling = true)] public static extern nint SendMessageW(IntPtr hwnd, uint msg, nuint wParam, nint lParam);

    // ---------------------------------------------------------------- kernel32
    [DllImport(Kernel32, ExactSpelling = true, SetLastError = true)] public static extern IntPtr GetModuleHandleW(char* name);
    // Load a module only to read its resources (the application icon), without running any of its code.
    public const uint LOAD_LIBRARY_AS_DATAFILE = 0x2, LOAD_LIBRARY_AS_IMAGE_RESOURCE = 0x20;
    [DllImport(Kernel32, ExactSpelling = true, SetLastError = true)] public static extern IntPtr LoadLibraryExW(char* name, IntPtr file, uint flags);
    [DllImport(Kernel32, ExactSpelling = true, SetLastError = true)] public static extern uint GetModuleFileNameW(IntPtr module, char* buffer, uint size);
    // Global memory: the clipboard only accepts GMEM_MOVEABLE blocks, locked to a pointer while being read or
    // written.
    [DllImport(Kernel32, ExactSpelling = true, SetLastError = true)] public static extern IntPtr GlobalAlloc(uint flags, nuint bytes);
    [DllImport(Kernel32, ExactSpelling = true, SetLastError = true)] public static extern void* GlobalLock(IntPtr mem);
    [DllImport(Kernel32, ExactSpelling = true, SetLastError = true)] public static extern int GlobalUnlock(IntPtr mem);
    [DllImport(Kernel32, ExactSpelling = true, SetLastError = true)] public static extern IntPtr GlobalFree(IntPtr mem);
    [DllImport(Kernel32, ExactSpelling = true)] public static extern nuint GlobalSize(IntPtr mem);

    // ---------------------------------------------------------------- gdi32
    // ChoosePixelFormat returns the closest available format index (1-based) to a descriptor; SetPixelFormat can be
    // called only once per window.
    [DllImport(Gdi32, ExactSpelling = true, SetLastError = true)] public static extern int ChoosePixelFormat(IntPtr hdc, PIXELFORMATDESCRIPTOR* pfd);
    [DllImport(Gdi32, ExactSpelling = true, SetLastError = true)] public static extern int SetPixelFormat(IntPtr hdc, int format, PIXELFORMATDESCRIPTOR* pfd);
    [DllImport(Gdi32, ExactSpelling = true, SetLastError = true)] public static extern int DescribePixelFormat(IntPtr hdc, int format, uint bytes, PIXELFORMATDESCRIPTOR* pfd);
    [DllImport(Gdi32, ExactSpelling = true, SetLastError = true)] public static extern int SwapBuffers(IntPtr hdc);
    [DllImport(Gdi32, ExactSpelling = true)] public static extern int GetDeviceCaps(IntPtr hdc, int index);

    // ---------------------------------------------------------------- opengl32
    // The legacy WGL calls exported by opengl32.dll. wglGetProcAddress only knows extension and post-1.1 functions.
    [DllImport(OpenGL32, ExactSpelling = true, SetLastError = true)] public static extern IntPtr wglCreateContext(IntPtr hdc);
    [DllImport(OpenGL32, ExactSpelling = true, SetLastError = true)] public static extern int wglDeleteContext(IntPtr hglrc);
    [DllImport(OpenGL32, ExactSpelling = true, SetLastError = true)] public static extern int wglMakeCurrent(IntPtr hdc, IntPtr hglrc);
    [DllImport(OpenGL32, ExactSpelling = true)] public static extern IntPtr wglGetProcAddress(byte* name);
    [DllImport(OpenGL32, ExactSpelling = true)] public static extern IntPtr wglGetCurrentContext();

    // ---------------------------------------------------------------- shell32 / shcore / comdlg32
    // Shell drag and drop: after DragAcceptFiles, files dropped on the window arrive as WM_DROPFILES with an HDROP
    // handle to query and then free with DragFinish.
    [DllImport(Shell32, ExactSpelling = true)] public static extern void DragAcceptFiles(IntPtr hwnd, int accept);
    [DllImport(Shell32, ExactSpelling = true)] public static extern uint DragQueryFileW(IntPtr hDrop, uint index, char* file, uint cch);
    [DllImport(Shell32, ExactSpelling = true)] public static extern int DragQueryPoint(IntPtr hDrop, POINT* pt);
    [DllImport(Shell32, ExactSpelling = true)] public static extern void DragFinish(IntPtr hDrop);
    [DllImport(Shcore, ExactSpelling = true)] public static extern int SetProcessDpiAwareness(int value);
    [DllImport(Comdlg32, ExactSpelling = true, SetLastError = true)] public static extern int GetOpenFileNameW(OPENFILENAMEW* ofn);
    [DllImport(Comdlg32, ExactSpelling = true, SetLastError = true)] public static extern int GetSaveFileNameW(OPENFILENAMEW* ofn);
    [DllImport(Comdlg32, ExactSpelling = true)] public static extern uint CommDlgExtendedError();

    // ---------------------------------------------------------------- helpers
    // Low and high 16 bits of a message parameter, unsigned (sizes, codes).
    public static int LoWord(nint v) => (int)(v & 0xFFFF);
    public static int HiWord(nint v) => (int)((v >> 16) & 0xFFFF);
    public static int LoWord(nuint v) => (int)(v & 0xFFFF);
    public static int HiWord(nuint v) => (int)((v >> 16) & 0xFFFF);
    /// <summary>GET_X_LPARAM: signed low word.</summary>
    public static int XParam(nint v) => (short)(v & 0xFFFF);
    /// <summary>GET_Y_LPARAM: signed high word.</summary>
    public static int YParam(nint v) => (short)((v >> 16) & 0xFFFF);

    /// <summary>Checks struct sizes against the Windows SDK for the current pointer size; returns the mismatches.</summary>
    public static IReadOnlyList<string> LayoutProblems()
    {
        // A wrong struct declaration would corrupt memory silently, so window creation refuses to run when a size is
        // off.
        bool x64 = IntPtr.Size == 8;
        var expected = new (string Name, int Actual, int X64, int X86)[]
        {
            ("POINT", sizeof(POINT), 8, 8),
            ("RECT", sizeof(RECT), 16, 16),
            ("WNDCLASSEXW", sizeof(WNDCLASSEXW), 80, 48),
            ("MSG", sizeof(MSG), 48, 28),
            ("PIXELFORMATDESCRIPTOR", sizeof(PIXELFORMATDESCRIPTOR), 40, 40),
            ("TRACKMOUSEEVENT", sizeof(TRACKMOUSEEVENT), 24, 16),
            ("OPENFILENAMEW", sizeof(OPENFILENAMEW), 152, 88),
        };
        var problems = new List<string>();
        foreach (var (name, actual, e64, e86) in expected)
        {
            var e = x64 ? e64 : e86;
            if (actual != e) problems.Add($"{name}: sizeof = {actual}, expected {e}");
        }
        return problems;
    }
}
