using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using TarazedCad.Mathematics;
using static TarazedCad.Platform.Win32.Win32Native;

namespace TarazedCad.Platform.Win32;

/// <summary>
/// Native Win32 + WGL backend: needs nothing beyond the DLLs every Windows install ships with. Creates a per-monitor
/// DPI-aware window and an OpenGL core-profile context through the usual dummy-context bootstrap
/// (wglChoosePixelFormatARB / wglCreateContextAttribsARB).
/// </summary>
public sealed unsafe class Win32Window : IPlatformWindow
{
    private const string ClassName = "TarazedCadGLWindow";

    // Windows calls one static window procedure for every window; it finds the managed object through this map, keyed
    // by the window handle (HWND).
    private static readonly Dictionary<IntPtr, Win32Window> s_windows = new();
    // The window being constructed on this thread: Windows sends messages from inside CreateWindowExW, before the
    // handle has been returned and put in s_windows.
    [ThreadStatic] private static Win32Window? t_creating;
    private static bool s_classRegistered;
    private static bool s_dpiAwarenessSet;
    private static IntPtr s_opengl32;
    private static readonly Stopwatch s_clock = Stopwatch.StartNew();

    // WGL extension entry points (WINAPI = stdcall on x86; ignored on x64/ARM64).
    private static delegate* unmanaged[Stdcall]<IntPtr, int*, float*, uint, int*, uint*, int> s_wglChoosePixelFormatARB;
    private static delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int*, IntPtr> s_wglCreateContextAttribsARB;
    private static delegate* unmanaged[Stdcall]<int, int> s_wglSwapIntervalEXT;
    private static delegate* unmanaged[Stdcall]<IntPtr, byte*> s_wglGetExtensionsStringARB;
    private static string s_wglExtensions = string.Empty;
    private static bool s_wglBootstrapped;

    private IntPtr _hwnd;
    private IntPtr _hdc;
    private IntPtr _hglrc;
    private readonly List<InputEvent> _events = new();
    // Held keys and mouse buttons, indexed by Key / MouseButton.
    private readonly bool[] _keys = new bool[(int)Key.Menu + 1];
    private readonly bool[] _buttons = new bool[5];
    /// <summary>Virtual-key code that pressed each held key (to ask Windows whether it is still down).</summary>
    private readonly int[] _keyVk = new int[(int)Key.Menu + 1];
    /// <summary>Time of the last key or button message, and of the last check for keys and buttons Windows says are up.</summary>
    private double _lastInputTime, _lastResync, _lastSizeCheck;
    private bool _resyncSoon;
    private bool _sessionNotifications;
    private readonly IntPtr[] _cursorHandles = new IntPtr[(int)CursorShape.Hidden + 1];
    private CursorShape _cursorShape = CursorShape.Arrow;
    private string _title;
    private Vec2d _mouse;
    private int _clientW, _clientH;
    // Physical pixels per logical pixel: the monitor's DPI / 96 (1.5 at 144 DPI).
    private float _scale = 1f;
    private bool _shouldClose;
    private bool _focused;
    private bool _resizePending;
    // Inside Windows' modal move/resize loop (between WM_ENTERSIZEMOVE and WM_EXITSIZEMOVE). The application's own
    // loop does not run then, so resizes repaint from within WM_SIZE.
    private bool _inSizeMove;
    private bool _inRefresh;
    // First half of a UTF-16 surrogate pair: characters outside the Basic Multilingual Plane arrive as two WM_CHARs.
    private char _highSurrogate;
    private int _samples;
    // An exception thrown inside the window procedure must not unwind through Windows' native frames, so it is kept
    // here and rethrown from PollEvents.
    private Exception? _callbackException;
    private bool _disposed;

    /// <inheritdoc/>
    public event Action? RefreshRequested;

    /// <summary>Creates the window and a current OpenGL context.</summary>
    /// <exception cref="PlatformException">When the window or a 3.3+ core context cannot be created.</exception>
    public Win32Window(WindowOptions options)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformException("Win32Window requires Windows.");
        var layout = LayoutProblems();
        if (layout.Count > 0) throw new PlatformException("Win32 interop struct layout mismatch: " + string.Join("; ", layout));
        _title = options.Title;

        EnableDpiAwareness();
        var hInstance = GetModuleHandleW(null);
        RegisterWindowClass(hInstance);
        BootstrapWgl(hInstance);

        // WS_OVERLAPPEDWINDOW = title bar, sizing border, minimise/maximise buttons. OpenGL windows must clip their
        // siblings and children (WS_CLIPSIBLINGS | WS_CLIPCHILDREN) so the GL surface does not draw over other
        // windows.
        uint style = WS_OVERLAPPEDWINDOW | WS_CLIPSIBLINGS | WS_CLIPCHILDREN;
        if (!options.Resizable) style &= ~(WS_THICKFRAME | WS_MAXIMIZEBOX);
        // WS_EX_APPWINDOW: always give the window a taskbar button.
        const uint exStyle = WS_EX_APPWINDOW;

        t_creating = this;
        try
        {
            fixed (char* cls = ClassName)
            fixed (char* title = options.Title)
            {
                _hwnd = CreateWindowExW(exStyle, cls, title, style, CW_USEDEFAULT, CW_USEDEFAULT,
                    Math.Max(1, options.Width), Math.Max(1, options.Height), IntPtr.Zero, IntPtr.Zero, hInstance, IntPtr.Zero);
            }
        }
        finally
        {
            t_creating = null;
        }
        if (_hwnd == IntPtr.Zero) throw new PlatformException($"CreateWindowExW failed (error {Marshal.GetLastPInvokeError()}).");
        s_windows[_hwnd] = this;

        try
        {
            // Size the client area to the requested logical size at this monitor's DPI.
            _scale = QueryScale();
            var rc = new RECT { Left = 0, Top = 0, Right = (int)MathF.Round(options.Width * _scale), Bottom = (int)MathF.Round(options.Height * _scale) };
            // AdjustWindowRectEx grows the client rectangle by the title bar and borders to get the outer window
            // size; the ForDpi variant (Windows 10 1607+) sizes those frame parts for the given DPI.
            if (!TryAdjustForDpi(&rc, style, exStyle, (uint)MathF.Round(_scale * 96))) AdjustWindowRectEx(&rc, style, 0, exStyle);
            SetWindowPos(_hwnd, IntPtr.Zero, 0, 0, rc.Right - rc.Left, rc.Bottom - rc.Top, SWP_NOMOVE | SWP_NOZORDER | SWP_NOACTIVATE);
            CenterOnMonitor();
            UpdateClientSize();

            // With CS_OWNDC this device context belongs to the window for its whole life, which the GL context relies
            // on.
            _hdc = GetDC(_hwnd);
            if (_hdc == IntPtr.Zero) throw new PlatformException("GetDC failed.");
            CreateContext(options);

            ApplyIcons();
            DragAcceptFiles(_hwnd, 1);
            // Allow drag-and-drop from a non-elevated Explorer into an elevated app.
            try
            {
                ChangeWindowMessageFilterEx(_hwnd, WM_DROPFILES, MSGFLT_ALLOW, IntPtr.Zero);
                ChangeWindowMessageFilterEx(_hwnd, WM_COPYDATA, MSGFLT_ALLOW, IntPtr.Zero);
                ChangeWindowMessageFilterEx(_hwnd, WM_COPYGLOBALDATA, MSGFLT_ALLOW, IntPtr.Zero);
            }
            catch (EntryPointNotFoundException) { }

            // Lock/unlock notifications: the keys used to lock (Win+L, Ctrl+Alt+Del) are released on the lock screen, so
            // their key-ups never reach the window; after unlocking, input and the surface are resynchronised.
            try { _sessionNotifications = WTSRegisterSessionNotification(_hwnd, NOTIFY_FOR_THIS_SESSION) != 0; }
            catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { }

            SetVSync(options.VSync);
            if (options.Visible)
            {
                ShowWindow(_hwnd, options.Maximized ? SW_SHOWMAXIMIZED : SW_SHOWNORMAL);
                SetForegroundWindow(_hwnd);
                _focused = GetActiveWindow() == _hwnd;
            }
            else if (options.Maximized)
            {
                // Hidden + maximized: remember the intent; Visible=true later shows it maximized.
                _showMaximizedOnShow = true;
            }
            UpdateClientSize();
            POINT p;
            if (GetCursorPos(&p) != 0 && ScreenToClient(_hwnd, &p) != 0) _mouse = new Vec2d(p.X / _scale, p.Y / _scale);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private bool _showMaximizedOnShow;

    // ------------------------------------------------------------------ setup

    private static void EnableDpiAwareness()
    {
        if (s_dpiAwarenessSet) return;
        s_dpiAwarenessSet = true;
        // Windows 10 1703+: per-monitor v2 (scales non-client area, sends WM_DPICHANGED).
        try { if (SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2) != 0) return; }
        catch (EntryPointNotFoundException) { }
        // Windows 8.1+: per-monitor v1.
        try { if (SetProcessDpiAwareness(PROCESS_PER_MONITOR_DPI_AWARE) >= 0) return; }
        catch (EntryPointNotFoundException) { }
        catch (DllNotFoundException) { }
        // Vista+: system DPI aware.
        try { SetProcessDPIAware(); }
        catch (EntryPointNotFoundException) { }
    }

    private static void RegisterWindowClass(IntPtr hInstance)
    {
        if (s_classRegistered) return;
        fixed (char* cls = ClassName)
        {
            var wc = new WNDCLASSEXW
            {
                cbSize = (uint)sizeof(WNDCLASSEXW),
                // CS_OWNDC: a private device context per window (the GL pixel format and context are bound to it).
                // CS_HREDRAW | CS_VREDRAW: repaint the whole client area after a resize.
                style = CS_OWNDC | CS_HREDRAW | CS_VREDRAW,
                // A raw function pointer to the [UnmanagedCallersOnly] WndProc below; no delegate needs to be kept
                // alive.
                lpfnWndProc = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint, nuint, nint, nint>)&WndProc,
                hInstance = hInstance,
                hIcon = AppIconOrDefault(GetSystemMetrics(SM_CXICON)),
                hCursor = IntPtr.Zero, // set per WM_SETCURSOR
                // No background brush: Windows never erases the client area (GL paints all of it).
                hbrBackground = IntPtr.Zero,
                lpszClassName = (IntPtr)cls,
                hIconSm = AppIconOrDefault(GetSystemMetrics(SM_CXSMICON)),
            };
            if (RegisterClassExW(&wc) == 0)
            {
                const int ERROR_CLASS_ALREADY_EXISTS = 1410;
                var err = Marshal.GetLastPInvokeError();
                if (err != ERROR_CLASS_ALREADY_EXISTS) throw new PlatformException($"RegisterClassExW failed (error {err}).");
            }
        }
        s_classRegistered = true;
    }

    /// <summary>
    /// The classic pixel format request: double-buffered RGBA with 32 colour bits (8 of them alpha), a 24-bit depth
    /// buffer and an 8-bit stencil buffer, drawable to a window by OpenGL.
    /// </summary>
    private static PIXELFORMATDESCRIPTOR LegacyPfd() => new()
    {
        nSize = (ushort)sizeof(PIXELFORMATDESCRIPTOR),
        nVersion = 1,
        dwFlags = PFD_DRAW_TO_WINDOW | PFD_SUPPORT_OPENGL | PFD_DOUBLEBUFFER,
        iPixelType = PFD_TYPE_RGBA,
        cColorBits = 32,
        cAlphaBits = 8,
        cDepthBits = 24,
        cStencilBits = 8,
        iLayerType = PFD_MAIN_PLANE,
    };

    /// <summary>Which opengl32.dll the process uses (the system one, or a drop-in such as Mesa next to the exe).</summary>
    private static string OpenGlModuleInfo()
    {
        IntPtr h;
        fixed (char* n = "opengl32.dll") h = GetModuleHandleW(n);
        if (h == IntPtr.Zero) return "opengl32.dll not loaded";
        var buf = stackalloc char[1024];
        var len = GetModuleFileNameW(h, buf, 1024);
        return "opengl32 = " + new string(buf, 0, (int)len);
    }

    /// <summary>Creates a throwaway window + legacy context to obtain the WGL ARB entry points.</summary>
    /// <remarks>
    /// wglCreateContextAttribsARB, the only way to get a core-profile 3.3+ context, is an extension function:
    /// wglGetProcAddress returns it only while some OpenGL context is current. A window's pixel format can be set
    /// only once, so a hidden 16 x 16 window carries the legacy context, and the real window is set up afterwards.
    /// </remarks>
    private static void BootstrapWgl(IntPtr hInstance)
    {
        if (s_wglBootstrapped) return;
        // Load opengl32.dll ourselves before gdi32 needs it. gdi32's ChoosePixelFormat/SetPixelFormat load it on
        // demand from System32, while the wgl* P/Invokes resolve next to the application first: with a drop-in
        // implementation there (Mesa's llvmpipe, used for software rendering and CI) the two halves would talk to
        // different OpenGL libraries and wglCreateContext fails. A module already loaded by name is reused.
        if (s_opengl32 == IntPtr.Zero)
        {
            var local = Path.Combine(AppContext.BaseDirectory, "opengl32.dll");
            s_opengl32 = File.Exists(local) ? NativeLibrary.Load(local) : NativeLibrary.Load("opengl32.dll");
        }
        IntPtr hwnd = IntPtr.Zero, hdc = IntPtr.Zero, rc = IntPtr.Zero;
        try
        {
            fixed (char* cls = ClassName)
            fixed (char* title = "TarazedCad WGL bootstrap")
                hwnd = CreateWindowExW(0, cls, title, WS_POPUP | WS_CLIPSIBLINGS | WS_CLIPCHILDREN, 0, 0, 16, 16, IntPtr.Zero, IntPtr.Zero, hInstance, IntPtr.Zero);
            if (hwnd == IntPtr.Zero) throw new PlatformException($"Could not create the WGL bootstrap window (error {Marshal.GetLastPInvokeError()}).");
            hdc = GetDC(hwnd);
            var pfd = LegacyPfd();
            int fmt = ChoosePixelFormat(hdc, &pfd);
            if (fmt == 0 || SetPixelFormat(hdc, fmt, &pfd) == 0)
                throw new PlatformException($"No OpenGL pixel format available (error {Marshal.GetLastPInvokeError()}). Is a GPU driver installed?");
            rc = wglCreateContext(hdc);
            if (rc == IntPtr.Zero)
                throw new PlatformException($"wglCreateContext failed (error {Marshal.GetLastPInvokeError()}, pixel format {fmt}, {OpenGlModuleInfo()}).");
            if (wglMakeCurrent(hdc, rc) == 0)
                throw new PlatformException($"wglMakeCurrent failed (error {Marshal.GetLastPInvokeError()}, pixel format {fmt}, {OpenGlModuleInfo()}).");
            if (Environment.GetEnvironmentVariable("TARAZEDCAD_GL_DEBUG") == "1") Console.Error.WriteLine("WGL bootstrap: " + OpenGlModuleInfo());

            // The WGL extension list (space separated) says which ARB features the driver has (multisampling,
            // profiles).
            s_wglGetExtensionsStringARB = (delegate* unmanaged[Stdcall]<IntPtr, byte*>)WglProc("wglGetExtensionsStringARB");
            if (s_wglGetExtensionsStringARB != null)
                s_wglExtensions = Marshal.PtrToStringAnsi((IntPtr)s_wglGetExtensionsStringARB(hdc)) ?? string.Empty;
            else
            {
                var ext = (delegate* unmanaged[Stdcall]<byte*>)WglProc("wglGetExtensionsStringEXT");
                if (ext != null) s_wglExtensions = Marshal.PtrToStringAnsi((IntPtr)ext()) ?? string.Empty;
            }
            s_wglChoosePixelFormatARB = (delegate* unmanaged[Stdcall]<IntPtr, int*, float*, uint, int*, uint*, int>)WglProc("wglChoosePixelFormatARB");
            s_wglCreateContextAttribsARB = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int*, IntPtr>)WglProc("wglCreateContextAttribsARB");
            s_wglSwapIntervalEXT = (delegate* unmanaged[Stdcall]<int, int>)WglProc("wglSwapIntervalEXT");
            s_wglBootstrapped = true;
        }
        finally
        {
            wglMakeCurrent(IntPtr.Zero, IntPtr.Zero);
            if (rc != IntPtr.Zero) wglDeleteContext(rc);
            if (hdc != IntPtr.Zero) ReleaseDC(hwnd, hdc);
            if (hwnd != IntPtr.Zero) DestroyWindow(hwnd);
        }
        if (s_wglCreateContextAttribsARB == null)
            throw new PlatformException("The OpenGL driver lacks WGL_ARB_create_context, so no 3.3 core context is possible. " +
                                        "Install the GPU vendor's driver (the Microsoft Basic Display Adapter only offers OpenGL 1.1).");
    }

    /// <summary>
    /// Address of a WGL or OpenGL extension function, or 0. Some drivers return 1, 2, 3 or -1 instead of NULL for a
    /// name they do not know, so those count as missing too.
    /// </summary>
    private static IntPtr WglProc(string name)
    {
        var b = OpenGL.GL.NullTerminated(name);
        IntPtr p;
        fixed (byte* n = b) p = wglGetProcAddress(n);
        return p == 0 || p == 1 || p == 2 || p == 3 || p == -1 ? IntPtr.Zero : p;
    }

    // Padded with spaces so a name cannot match as a prefix of a longer one.
    private static bool HasWglExtension(string name) =>
        (" " + s_wglExtensions + " ").Contains(" " + name + " ", StringComparison.Ordinal);

    /// <summary>
    /// Chooses the window's pixel format (multisampled when asked for and supported, else without; the legacy chooser
    /// as a last resort), sets it, and creates and makes current a core-profile context of the requested version,
    /// falling back to 3.3.
    /// </summary>
    private void CreateContext(WindowOptions options)
    {
        int format = 0;
        _samples = 0;
        if (s_wglChoosePixelFormatARB != null)
        {
            bool msaa = options.Samples > 0 && HasWglExtension("WGL_ARB_multisample");
            foreach (var samples in msaa ? new[] { options.Samples, 0 } : new[] { 0 })
            {
                // Attribute list: (name, value) pairs ending with 0, as WGL_ARB_pixel_format expects.
                var attribs = new List<int>
                {
                    WGL_DRAW_TO_WINDOW_ARB, 1,
                    WGL_SUPPORT_OPENGL_ARB, 1,
                    WGL_DOUBLE_BUFFER_ARB, 1,
                    WGL_ACCELERATION_ARB, WGL_FULL_ACCELERATION_ARB,
                    WGL_PIXEL_TYPE_ARB, WGL_TYPE_RGBA_ARB,
                    WGL_COLOR_BITS_ARB, 24,
                    WGL_ALPHA_BITS_ARB, 8,
                    WGL_DEPTH_BITS_ARB, 24,
                    WGL_STENCIL_BITS_ARB, 8,
                };
                if (samples > 0) attribs.AddRange(new[] { WGL_SAMPLE_BUFFERS_ARB, 1, WGL_SAMPLES_ARB, samples });
                attribs.Add(0);
                var arr = attribs.ToArray();
                int fmt = 0;
                uint count = 0;
                // Arguments: device context, integer attributes, float attributes (none), room for 1 result, the
                // format, the count.
                fixed (int* a = arr)
                    if (s_wglChoosePixelFormatARB(_hdc, a, null, 1, &fmt, &count) != 0 && count > 0 && fmt > 0)
                    {
                        format = fmt;
                        _samples = samples;
                        break;
                    }
            }
        }
        PIXELFORMATDESCRIPTOR pfd;
        if (format == 0)
        {
            pfd = LegacyPfd();
            format = ChoosePixelFormat(_hdc, &pfd);
            if (format == 0) throw new PlatformException($"ChoosePixelFormat failed (error {Marshal.GetLastPInvokeError()}).");
        }
        // SetPixelFormat wants the descriptor of the chosen format, so read it back first.
        if (DescribePixelFormat(_hdc, format, (uint)sizeof(PIXELFORMATDESCRIPTOR), &pfd) == 0)
            throw new PlatformException($"DescribePixelFormat failed (error {Marshal.GetLastPInvokeError()}).");
        if (SetPixelFormat(_hdc, format, &pfd) == 0)
            throw new PlatformException($"SetPixelFormat failed (error {Marshal.GetLastPInvokeError()}).");

        int flags = options.DebugContext ? WGL_CONTEXT_DEBUG_BIT_ARB : 0;
        bool hasProfile = HasWglExtension("WGL_ARB_create_context_profile");
        // Ask for the requested version; if the driver refuses (e.g. 4.x requested on a 3.3 GPU), step down to 3.3.
        var versions = new List<(int, int)> { (options.GLMajor, options.GLMinor) };
        if (options.GLMajor > 3 || (options.GLMajor == 3 && options.GLMinor > 3)) versions.Add((3, 3));
        foreach (var (maj, min) in versions)
        {
            var attribs = new List<int>
            {
                WGL_CONTEXT_MAJOR_VERSION_ARB, maj,
                WGL_CONTEXT_MINOR_VERSION_ARB, min,
            };
            if (hasProfile) attribs.AddRange(new[] { WGL_CONTEXT_PROFILE_MASK_ARB, WGL_CONTEXT_CORE_PROFILE_BIT_ARB });
            if (flags != 0) attribs.AddRange(new[] { WGL_CONTEXT_FLAGS_ARB, flags });
            attribs.Add(0);
            var arr = attribs.ToArray();
            // The second argument is a context to share objects with; none here.
            fixed (int* a = arr) _hglrc = s_wglCreateContextAttribsARB(_hdc, IntPtr.Zero, a);
            if (_hglrc != IntPtr.Zero) break;
        }
        if (_hglrc == IntPtr.Zero)
        {
            // Some drivers report the ARB errors as 0xC007xxxx; the code itself is in the low word.
            var err = Marshal.GetLastPInvokeError() & 0xFFFF;
            var why = err == ERROR_INVALID_VERSION_ARB ? "the driver does not support that version"
                : err == ERROR_INVALID_PROFILE_ARB ? "the driver does not support the core profile" : $"error 0x{err:X}";
            throw new PlatformException($"wglCreateContextAttribsARB failed for OpenGL {options.GLMajor}.{options.GLMinor} core ({why}). " +
                                        "Update the GPU driver; TarazedCad needs OpenGL 3.3.");
        }
        if (wglMakeCurrent(_hdc, _hglrc) == 0)
            throw new PlatformException($"wglMakeCurrent failed (error {Marshal.GetLastPInvokeError()}).");
    }

    /// <summary>
    /// The window's DPI scale (DPI / 96). GetDpiForWindow needs Windows 10 1607; before that the system DPI is used.
    /// </summary>
    private float QueryScale()
    {
        uint dpi = 0;
        try { dpi = GetDpiForWindow(_hwnd); }
        catch (EntryPointNotFoundException) { }
        if (dpi == 0)
        {
            var dc = GetDC(IntPtr.Zero);
            dpi = (uint)GetDeviceCaps(dc, LOGPIXELSX);
            ReleaseDC(IntPtr.Zero, dc);
        }
        return dpi > 0 ? dpi / 96f : 1f;
    }

    private static bool TryAdjustForDpi(RECT* rc, uint style, uint exStyle, uint dpi)
    {
        try { return AdjustWindowRectExForDpi(rc, style, 0, exStyle, dpi) != 0; }
        catch (EntryPointNotFoundException) { return false; }
    }

    private void UpdateClientSize()
    {
        RECT r;
        if (GetClientRect(_hwnd, &r) != 0)
        {
            _clientW = r.Right - r.Left;
            _clientH = r.Bottom - r.Top;
        }
    }

    // ------------------------------------------------------------------ IPlatformWindow

    /// <inheritdoc/>
    public string BackendName => "Win32";
    /// <inheritdoc/>
    public int Width => (int)MathF.Round(_clientW / _scale);
    /// <inheritdoc/>
    public int Height => (int)MathF.Round(_clientH / _scale);
    /// <inheritdoc/>
    public int FramebufferWidth => _clientW;
    /// <inheritdoc/>
    public int FramebufferHeight => _clientH;
    /// <inheritdoc/>
    public float ContentScale => _scale;

    /// <inheritdoc/>
    public string Title
    {
        get => _title;
        set
        {
            _title = value ?? string.Empty;
            fixed (char* t = _title) SetWindowTextW(_hwnd, t);
        }
    }

    /// <inheritdoc/>
    public bool ShouldClose { get => _shouldClose; set => _shouldClose = value; }

    /// <inheritdoc/>
    public bool Visible
    {
        get => IsWindowVisible(_hwnd) != 0;
        set
        {
            if (value)
            {
                ShowWindow(_hwnd, _showMaximizedOnShow ? SW_SHOWMAXIMIZED : SW_SHOW);
                _showMaximizedOnShow = false;
            }
            else ShowWindow(_hwnd, SW_HIDE);
        }
    }

    /// <inheritdoc/>
    public bool IsFocused => _focused;
    /// <inheritdoc/>
    public bool IsMaximized => IsZoomed(_hwnd) != 0;
    /// <inheritdoc/>
    public Vec2d MousePosition => _mouse;
    /// <inheritdoc/>
    public KeyModifiers Modifiers => ModsFromKeys();
    /// <inheritdoc/>
    public double Time => s_clock.Elapsed.TotalSeconds;
    /// <inheritdoc/>
    public (int Major, int Minor) GLVersion => OpenGL.GL.IsLoaded ? OpenGL.GL.Version : (0, 0);
    /// <inheritdoc/>
    public int Samples => _samples;

    /// <inheritdoc/>
    public bool IsKeyDown(Key key) => key > Key.Unknown && (int)key < _keys.Length && _keys[(int)key];
    /// <inheritdoc/>
    public bool IsMouseDown(MouseButton button) => (int)button < _buttons.Length && _buttons[(int)button];

    /// <inheritdoc/>
    public void PollEvents()
    {
        MSG msg;
        // Drain every queued message of this thread: TranslateMessage turns key presses into WM_CHAR messages and
        // DispatchMessageW calls WndProc. WM_QUIT is never sent to a window, so it is handled here.
        while (PeekMessageW(&msg, IntPtr.Zero, 0, 0, PM_REMOVE) != 0)
        {
            if (msg.message == WM_QUIT)
            {
                _shouldClose = true;
                _events.Add(InputEvent.CloseEvent());
                continue;
            }
            TranslateMessage(&msg);
            DispatchMessageW(&msg);
        }
        RecoverSize();
        ResyncInput(force: false);
        FlushResize();
        RethrowCallbackException();
    }

    /// <summary>
    /// A window left at a zero client size (some display changes while the screen is locked report one) would never be
    /// drawn again until it is resized: while it is not minimised, its real size is read back.
    /// </summary>
    private void RecoverSize()
    {
        if (_clientW > 0 && _clientH > 0) return;
        double t = Time;
        if (t - _lastSizeCheck < 0.25) return;
        _lastSizeCheck = t;
        if (IsIconic(_hwnd) != 0) return;
        UpdateClientSize();
        if (_clientW > 0 && _clientH > 0) _resizePending = true;
    }

    /// <summary>
    /// Releases keys and mouse buttons the window still holds down but Windows says are up: their key-up or button-up
    /// went elsewhere (the lock screen, a system shortcut), and a held button or modifier would leave every click
    /// starting a drag or changing meaning. Checked when the window is activated and after a moment without input.
    /// Returns how many were released.
    /// </summary>
    private int ResyncInput(bool force)
    {
        if (!force && !_resyncSoon)
        {
            double t = Time;
            if (t - _lastInputTime < 0.3 || t - _lastResync < 0.25) return 0;
            _lastResync = t;
        }
        _resyncSoon = false;
        int released = 0;
        for (int i = 1; i < _keys.Length; i++)
        {
            if (!_keys[i]) continue;
            int vk = _keyVk[i];
            // High bit of GetAsyncKeyState: the key is physically down right now (not as of the last message).
            if (vk != 0 && (GetAsyncKeyState(vk) & 0x8000) != 0) continue;
            _keys[i] = false;
            _events.Add(InputEvent.KeyEvent(false, (Key)i, KeyModifiers.None, false));
            released++;
        }
        if (Array.IndexOf(_buttons, true) >= 0)
        {
            bool physical = false;
            foreach (var vk in new[] { VK_LBUTTON, VK_RBUTTON, VK_MBUTTON, VK_XBUTTON1, VK_XBUTTON2 })
                physical |= (GetAsyncKeyState(vk) & 0x8000) != 0;
            if (!physical)
            {
                for (int b = 0; b < _buttons.Length; b++)
                    if (_buttons[b]) { _buttons[b] = false; _events.Add(InputEvent.MouseButtonEvent(false, (MouseButton)b, ModsFromKeys(), _mouse.X, _mouse.Y)); released++; }
                SetEndlessMouse(false);
                if (GetCapture() == _hwnd) ReleaseCapture();
            }
        }
        return released;
    }

    /// <summary>
    /// After unlocking, waking from sleep or a display change: rereads the size, drops stuck input and makes Windows
    /// redraw the window so the OpenGL surface is shown again (moving the window used to be the only way back).
    /// </summary>
    private void Wake(string reason)
    {
        UpdateClientSize();
        _resizePending = true;
        int released = ResyncInput(force: true);
        // SWP_FRAMECHANGED without moving or sizing makes Windows recompute and redraw the frame; RedrawWindow then
        // invalidates everything so a WM_PAINT follows.
        SetWindowPos(_hwnd, IntPtr.Zero, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
        RedrawWindow(_hwnd, null, IntPtr.Zero, RDW_INVALIDATE | RDW_ERASE | RDW_FRAME | RDW_ALLCHILDREN);
        Console.WriteLine($"{DateTime.Now:HH:mm:ss} window: {reason} ({_clientW}x{_clientH}{(released > 0 ? $", released {released} stuck key(s)/button(s)" : "")})");
    }

    /// <inheritdoc/>
    public void WaitEvents(double timeoutSeconds)
    {
        if (timeoutSeconds != 0)
        {
            uint ms = timeoutSeconds < 0 ? INFINITE : (uint)Math.Clamp(timeoutSeconds * 1000.0, 1.0, INFINITE - 1.0);
            // Sleep until any message or input arrives, or the timeout passes. With no handles this only waits on the
            // queue; MWMO_INPUTAVAILABLE also returns for input that is queued but has already been seen.
            MsgWaitForMultipleObjectsEx(0, null, ms, QS_ALLINPUT, MWMO_INPUTAVAILABLE);
        }
        PollEvents();
    }

    /// <inheritdoc/>
    public void PostEmptyEvent()
    {
        var h = _hwnd;
        // WM_NULL does nothing; posting it only wakes a thread blocked in WaitEvents (this may be called from any
        // thread).
        if (h != IntPtr.Zero) PostMessageW(h, WM_NULL, 0, 0);
    }

    /// <inheritdoc/>
    public IReadOnlyList<InputEvent> DrainEvents()
    {
        if (_events.Count == 0) return Array.Empty<InputEvent>();
        var arr = _events.ToArray();
        _events.Clear();
        return arr;
    }

    /// <inheritdoc/>
    public void SwapBuffers() => Win32Native.SwapBuffers(_hdc);

    /// <inheritdoc/>
    public void MakeCurrent()
    {
        if (wglMakeCurrent(_hdc, _hglrc) == 0)
            throw new PlatformException($"wglMakeCurrent failed (error {Marshal.GetLastPInvokeError()}).");
    }

    /// <inheritdoc/>
    public IntPtr GetProcAddress(string name)
    {
        var p = WglProc(name);
        if (p != IntPtr.Zero) return p;
        // OpenGL 1.0/1.1 functions are only exported from opengl32.dll itself.
        if (s_opengl32 == IntPtr.Zero) s_opengl32 = NativeLibrary.Load("opengl32.dll");
        return NativeLibrary.TryGetExport(s_opengl32, name, out var e) ? e : IntPtr.Zero;
    }

    /// <inheritdoc/>
    public void SetVSync(bool enabled)
    {
        // Swap interval 1: SwapBuffers waits for the display's vertical blank (no tearing); 0: swap at once.
        if (s_wglSwapIntervalEXT != null) s_wglSwapIntervalEXT(enabled ? 1 : 0);
    }

    /// <inheritdoc/>
    public void SetCursor(CursorShape shape)
    {
        _cursorShape = shape;
        // Apply immediately if the cursor is over our client area; WM_SETCURSOR keeps it applied afterwards.
        POINT p;
        RECT r;
        if (GetCursorPos(&p) != 0 && ScreenToClient(_hwnd, &p) != 0 && GetClientRect(_hwnd, &r) != 0 &&
            p.X >= 0 && p.Y >= 0 && p.X < r.Right && p.Y < r.Bottom)
            Win32Native.SetCursor(CursorHandle(shape));
    }

    /// <inheritdoc/>
    public void SetEndlessMouse(bool on)
    {
        if (on == _endless) return;
        if (on)
        {
            POINT p;
            RECT r;
            if (!_focused || Array.IndexOf(_buttons, true) < 0) return;
            if (GetCursorPos(&p) == 0 || GetClientRect(_hwnd, &r) == 0 || r.Right < 2 || r.Bottom < 2) return;
            // Remember where the cursor is (screen pixels) to put it back there, hide it, and park it in the middle
            // of the window: from there it has the most room to travel between two messages.
            _endlessBack = p;
            _endlessPark = new POINT { X = r.Right / 2, Y = r.Bottom / 2 };
            _endless = true;
            Win32Native.SetCursor(IntPtr.Zero);
            ParkCursor();
        }
        else
        {
            _endless = false;
            SetCursorPos(_endlessBack.X, _endlessBack.Y);
            // While a button is held Windows sends no WM_SETCURSOR, so the shape is put back here.
            Win32Native.SetCursor(CursorHandle(_cursorShape));
        }
    }

    /// <summary>Endless mouse: puts the hidden cursor back in the middle of the window.</summary>
    private void ParkCursor()
    {
        var c = _endlessPark;
        if (ClientToScreen(_hwnd, &c) != 0) SetCursorPos(c.X, c.Y);
    }

    private bool _endless;
    /// <summary>Endless mouse: the screen point the cursor returns to, and the client point it is parked at (both in device pixels).</summary>
    private POINT _endlessBack, _endlessPark;

    private IntPtr CursorHandle(CursorShape shape)
    {
        if (shape == CursorShape.Hidden || _endless) return IntPtr.Zero;
        ref var h = ref _cursorHandles[(int)shape];
        if (h == IntPtr.Zero)
        {
            int id = shape switch
            {
                CursorShape.IBeam => IDC_IBEAM,
                CursorShape.Crosshair => IDC_CROSS,
                CursorShape.Hand => IDC_HAND,
                CursorShape.ResizeH => IDC_SIZEWE,
                CursorShape.ResizeV => IDC_SIZENS,
                CursorShape.ResizeAll => IDC_SIZEALL,
                CursorShape.NotAllowed => IDC_NO,
                _ => IDC_ARROW,
            };
            h = LoadCursorW(IntPtr.Zero, id); // shared system cursors: never destroyed
        }
        return h;
    }

    /// <inheritdoc/>
    public string? GetClipboard()
    {
        if (!OpenClipboardRetrying()) return null;
        try
        {
            var h = GetClipboardData(CF_UNICODETEXT);
            if (h == IntPtr.Zero) return null;
            var p = (char*)GlobalLock(h);
            if (p == null) return null;
            try
            {
                // GlobalSize is in bytes; the text should end with a NUL, but the scan is bounded in case it does
                // not.
                int max = (int)Math.Min(int.MaxValue, (long)GlobalSize(h) / 2);
                int len = 0;
                while (len < max && p[len] != '\0') len++;
                return new string(p, 0, len).Replace("\r\n", "\n");
            }
            finally
            {
                GlobalUnlock(h);
            }
        }
        finally
        {
            CloseClipboard();
        }
    }

    /// <inheritdoc/>
    public void SetClipboard(string text)
    {
        // Windows text uses CRLF line ends; the application uses LF only.
        text = (text ?? string.Empty).Replace("\r\n", "\n").Replace("\n", "\r\n");
        var bytes = (nuint)((text.Length + 1) * sizeof(char));
        // The clipboard takes ownership of a moveable global memory block once SetClipboardData succeeds.
        var mem = GlobalAlloc(GMEM_MOVEABLE, bytes);
        if (mem == IntPtr.Zero) return;
        var dst = (char*)GlobalLock(mem);
        if (dst == null) { GlobalFree(mem); return; }
        fixed (char* src = text) Buffer.MemoryCopy(src, dst, (long)bytes, text.Length * sizeof(char));
        dst[text.Length] = '\0';
        GlobalUnlock(mem);
        if (!OpenClipboardRetrying()) { GlobalFree(mem); return; }
        try
        {
            EmptyClipboard();
            if (SetClipboardData(CF_UNICODETEXT, mem) == IntPtr.Zero) GlobalFree(mem); // on success the system owns it
        }
        finally
        {
            CloseClipboard();
        }
    }

    private bool OpenClipboardRetrying()
    {
        // Another process (clipboard managers, RDP) may hold the clipboard briefly.
        for (int i = 0; i < 10; i++)
        {
            if (OpenClipboard(_hwnd) != 0) return true;
            Thread.Sleep(5);
        }
        return false;
    }

    /// <inheritdoc/>
    public void Maximize() => ShowWindow(_hwnd, SW_SHOWMAXIMIZED);

    /// <summary>Puts the window in the middle of its monitor's work area (the screen without the taskbar), clamped so the title bar stays on screen.</summary>
    private void CenterOnMonitor()
    {
        var mon = MonitorFromWindow(_hwnd, MONITOR_DEFAULTTONEAREST);
        var mi = new MONITORINFO { cbSize = sizeof(MONITORINFO) };
        RECT wr;
        if (mon == IntPtr.Zero || GetMonitorInfoW(mon, &mi) == 0 || GetWindowRect(_hwnd, &wr) == 0) return;
        int w = wr.Right - wr.Left, h = wr.Bottom - wr.Top;
        var work = mi.rcWork;
        int x = work.Left + Math.Max(0, (work.Right - work.Left - w) / 2);
        int y = work.Top + Math.Max(0, (work.Bottom - work.Top - h) / 2);
        SetWindowPos(_hwnd, IntPtr.Zero, x, y, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
    }
    /// <inheritdoc/>
    public void Restore() => ShowWindow(_hwnd, SW_RESTORE);

    /// <inheritdoc/>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_hglrc != IntPtr.Zero)
        {
            // A context cannot be deleted while current on this thread.
            if (wglGetCurrentContext() == _hglrc) wglMakeCurrent(IntPtr.Zero, IntPtr.Zero);
            wglDeleteContext(_hglrc);
            _hglrc = IntPtr.Zero;
        }
        if (_hdc != IntPtr.Zero)
        {
            ReleaseDC(_hwnd, _hdc);
            _hdc = IntPtr.Zero;
        }
        if (_hwnd != IntPtr.Zero)
        {
            var h = _hwnd;
            if (_sessionNotifications) { WTSUnRegisterSessionNotification(h); _sessionNotifications = false; }
            DestroyWindow(h);
            s_windows.Remove(h);
            _hwnd = IntPtr.Zero;
        }
        if (_iconBig != IntPtr.Zero) { DestroyIcon(_iconBig); _iconBig = IntPtr.Zero; }
        if (_iconSmall != IntPtr.Zero) { DestroyIcon(_iconSmall); _iconSmall = IntPtr.Zero; }
    }

    // ------------------------------------------------------------------ icons

    /// <summary>Resource id of the application icon group: what the C# compiler gives &lt;ApplicationIcon&gt;.</summary>
    private const int AppIconResource = 32512;
    private static IntPtr s_iconModule;
    private static bool s_iconModuleSearched;
    private IntPtr _iconBig, _iconSmall;

    /// <summary>
    /// The module holding the application icon: the executable (the apphost carries the managed assembly's Win32
    /// resources), else the entry assembly loaded as a resource file (when run as "dotnet TarazedCad.dll"); 0 if none.
    /// </summary>
    private static IntPtr IconModule()
    {
        if (s_iconModuleSearched) return s_iconModule;
        s_iconModuleSearched = true;
        var exe = GetModuleHandleW(null);
        if (HasAppIcon(exe)) return s_iconModule = exe;
        var path = System.Reflection.Assembly.GetEntryAssembly()?.Location;
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return IntPtr.Zero;
        IntPtr dll;
        fixed (char* p = path) dll = LoadLibraryExW(p, IntPtr.Zero, LOAD_LIBRARY_AS_DATAFILE | LOAD_LIBRARY_AS_IMAGE_RESOURCE);
        return s_iconModule = HasAppIcon(dll) ? dll : IntPtr.Zero;
    }

    private static bool HasAppIcon(IntPtr module)
    {
        if (module == IntPtr.Zero) return false;
        // 32512 is passed as the resource "name" (an integer id in a pointer, the MAKEINTRESOURCE convention).
        var h = LoadImageW(module, AppIconResource, IMAGE_ICON, 16, 16, LR_DEFAULTCOLOR);
        if (h == IntPtr.Zero) return false;
        DestroyIcon(h);
        return true;
    }

    /// <summary>The application icon at <paramref name="size"/> pixels (shared by the window class), else Windows' default.</summary>
    private static IntPtr AppIconOrDefault(int size)
    {
        var module = IconModule();
        var h = module != IntPtr.Zero ? LoadImageW(module, AppIconResource, IMAGE_ICON, size, size, LR_DEFAULTCOLOR) : IntPtr.Zero;
        return h != IntPtr.Zero ? h : LoadIconW(IntPtr.Zero, IDI_APPLICATION);
    }

    /// <summary>Title-bar and taskbar icons at the window's DPI (again after a DPI change).</summary>
    private void ApplyIcons()
    {
        var module = IconModule();
        if (module == IntPtr.Zero || _hwnd == IntPtr.Zero) return;
        uint dpi = (uint)MathF.Round(_scale * 96);
        int Metric(int index)
        {
            try { int v = GetSystemMetricsForDpi(index, dpi); if (v > 0) return v; }
            catch (EntryPointNotFoundException) { }
            return (int)MathF.Round(GetSystemMetrics(index) * _scale);
        }
        void Set(int which, int size, ref IntPtr current)
        {
            var h = LoadImageW(module, AppIconResource, IMAGE_ICON, size, size, LR_DEFAULTCOLOR);
            if (h == IntPtr.Zero) return;
            // WM_SETICON: wParam = ICON_BIG or ICON_SMALL, lParam = the icon. The previous one is ours and is
            // destroyed.
            SendMessageW(_hwnd, WM_SETICON, (nuint)which, h);
            if (current != IntPtr.Zero) DestroyIcon(current);
            current = h;
        }
        Set(ICON_BIG, Metric(SM_CXICON), ref _iconBig);
        Set(ICON_SMALL, Metric(SM_CXSMICON), ref _iconSmall);
    }

    // ------------------------------------------------------------------ message handling

    private void RethrowCallbackException()
    {
        var e = _callbackException;
        if (e == null) return;
        _callbackException = null;
        System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(e).Throw();
    }

    private void FlushResize()
    {
        if (!_resizePending) return;
        _resizePending = false;
        _events.Add(InputEvent.ResizeEvent(Width, Height, _clientW, _clientH));
    }

    private KeyModifiers ModsFromKeys()
    {
        var m = KeyModifiers.None;
        if (_keys[(int)Key.LeftShift] || _keys[(int)Key.RightShift]) m |= KeyModifiers.Shift;
        if (_keys[(int)Key.LeftControl] || _keys[(int)Key.RightControl]) m |= KeyModifiers.Control;
        if (_keys[(int)Key.LeftAlt] || _keys[(int)Key.RightAlt]) m |= KeyModifiers.Alt;
        if (_keys[(int)Key.LeftSuper] || _keys[(int)Key.RightSuper]) m |= KeyModifiers.Super;
        return m;
    }

    private void ReleaseAllInput()
    {
        SetEndlessMouse(false);
        for (int i = 1; i < _keys.Length; i++)
            if (_keys[i]) { _keys[i] = false; _events.Add(InputEvent.KeyEvent(false, (Key)i, KeyModifiers.None, false)); }
        for (int b = 0; b < _buttons.Length; b++)
            if (_buttons[b]) { _buttons[b] = false; _events.Add(InputEvent.MouseButtonEvent(false, (MouseButton)b, KeyModifiers.None, _mouse.X, _mouse.Y)); }
    }

    private void InvokeRefresh()
    {
        if (_inRefresh || RefreshRequested == null) return;
        _inRefresh = true;
        try
        {
            FlushResize();
            RefreshRequested.Invoke();
        }
        finally
        {
            _inRefresh = false;
        }
    }

    // Called directly by Windows (stdcall) for every message of every TarazedCad window.
    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    private static nint WndProc(IntPtr hwnd, uint msg, nuint wParam, nint lParam)
    {
        Win32Window? w = null;
        try
        {
            if (!s_windows.TryGetValue(hwnd, out w))
            {
                // Messages sent during CreateWindowExW (WM_NCCREATE, WM_CREATE, WM_SIZE...) arrive before the
                // constructor can register the handle.
                if (t_creating != null && t_creating._hwnd == IntPtr.Zero)
                {
                    w = t_creating;
                    w._hwnd = hwnd;
                    s_windows[hwnd] = w;
                }
                else return DefWindowProcW(hwnd, msg, wParam, lParam);
            }
            return w.HandleMessage(hwnd, msg, wParam, lParam);
        }
        catch (Exception e)
        {
            if (w != null) w._callbackException ??= e;
            return DefWindowProcW(hwnd, msg, wParam, lParam);
        }
    }

    private nint HandleMessage(IntPtr hwnd, uint msg, nuint wParam, nint lParam)
    {
        switch (msg)
        {
            // WM_CLOSE: the close button or Alt+F4. DefWindowProc would destroy the window at once; returning 0
            // instead leaves the decision to the application.
            case WM_CLOSE:
                _shouldClose = true;
                _events.Add(InputEvent.CloseEvent());
                return 0; // the application decides whether to really close (Dispose)

            case WM_SETFOCUS:
                _focused = true;
                _resyncSoon = true;
                _events.Add(InputEvent.FocusEvent(true));
                return 0;

            case WM_ACTIVATE:
                // Low word of wParam is WA_INACTIVE when the window loses activation, another value when it gains it.
                if (LoWord(wParam) != WA_INACTIVE) _resyncSoon = true;
                break; // DefWindowProc gives the window keyboard focus

            case WM_WTSSESSION_CHANGE:
                switch ((int)wParam)
                {
                    case WTS_SESSION_LOCK:
                        // The keys that locked the screen are let go on the lock screen.
                        ReleaseAllInput();
                        if (GetCapture() == hwnd) ReleaseCapture();
                        Console.WriteLine($"{DateTime.Now:HH:mm:ss} window: session locked");
                        break;
                    case WTS_SESSION_UNLOCK: Wake("session unlocked"); break;
                    case WTS_CONSOLE_CONNECT or WTS_REMOTE_CONNECT: Wake("session connected"); break;
                }
                return 0;

            case WM_DISPLAYCHANGE:
                Wake("display changed");
                break;

            case WM_POWERBROADCAST:
                if ((int)wParam is PBT_APMRESUMEAUTOMATIC or PBT_APMRESUMESUSPEND) Wake("resumed from sleep");
                break;

            case WM_KILLFOCUS:
                SetEndlessMouse(false);
                _focused = false;
                ReleaseAllInput();
                _events.Add(InputEvent.FocusEvent(false));
                return 0;

            case WM_SYSCOMMAND:
                // Do not let a lone Alt press activate the (non-existent) window menu and swallow the next key.
                if (((int)wParam & 0xFFF0) == SC_KEYMENU && (int)lParam == 0) return 0;
                break;

            case WM_ERASEBKGND:
                return 1; // GL paints everything; avoids flicker

            case WM_PAINT:
                InvokeRefresh();
                // Mark the client area as painted, or Windows keeps sending WM_PAINT.
                ValidateRect(hwnd, null);
                return 0;

            case WM_ENTERSIZEMOVE:
                _inSizeMove = true;
                break;

            case WM_EXITSIZEMOVE:
                _inSizeMove = false;
                break;

            case WM_SIZE:
            {
                // WM_SIZE: client width and height in physical pixels in lParam's low and high words; wParam says why
                // (minimised, maximised, restored).
                int w = LoWord(lParam), h = HiWord(lParam);
                // A zero size that is not a minimise (display changes while locked) is not the window's real size.
                if ((int)wParam != SIZE_MINIMIZED && w > 0 && h > 0 && (w != _clientW || h != _clientH))
                {
                    _clientW = w;
                    _clientH = h;
                    _resizePending = true;
                    if (_inSizeMove) InvokeRefresh();
                }
                return 0;
            }

            case WM_DPICHANGED:
            {
                // WM_DPICHANGED: the window has moved to a monitor with another DPI. The high word of wParam is the
                // new DPI and lParam points to a suggested window rectangle that keeps the window the same logical
                // size there.
                _scale = HiWord(wParam) / 96f;
                ApplyIcons();
                var suggested = (RECT*)lParam;
                SetWindowPos(hwnd, IntPtr.Zero, suggested->Left, suggested->Top, suggested->Right - suggested->Left,
                    suggested->Bottom - suggested->Top, SWP_NOZORDER | SWP_NOACTIVATE);
                UpdateClientSize();
                _resizePending = true;
                return 0;
            }

            case WM_KEYDOWN:
            case WM_SYSKEYDOWN:
            case WM_KEYUP:
            case WM_SYSKEYUP:
                HandleKey(hwnd, msg, (int)wParam, lParam);
                break; // DefWindowProc still runs (Alt+F4, Alt+Space)

            case WM_CHAR:
            {
                // wParam is one UTF-16 code unit.
                char c = (char)(int)wParam;
                if (char.IsHighSurrogate(c)) { _highSurrogate = c; return 0; }
                int cp;
                if (char.IsLowSurrogate(c))
                {
                    if (_highSurrogate == 0) return 0;
                    cp = char.ConvertToUtf32(_highSurrogate, c);
                }
                else cp = c;
                _highSurrogate = '\0';
                // Control characters (Enter, Tab, Backspace, Ctrl+letter) and DEL are left to the key events.
                if (cp >= 32 && cp != 127) _events.Add(InputEvent.CharEvent(cp, ModsFromKeys()));
                return 0;
            }

            case WM_SYSCHAR:
                return 0; // Alt+key: handled as a key event; suppress the default "ding"

            case WM_UNICHAR:
                if ((uint)wParam == UNICODE_NOCHAR) return 1; // announce WM_UNICHAR support
                if ((uint)wParam >= 32 && (uint)wParam != 127 && (uint)wParam <= 0x10FFFF)
                    _events.Add(InputEvent.CharEvent((int)wParam, ModsFromKeys()));
                return 0;

            case WM_MOUSEMOVE:
            {
                // Signed client coordinates: negative when the mouse is captured and outside the window. Converted to
                // logical pixels.
                if (_endless)
                {
                    // Endless mouse: the travel is measured from where the cursor is parked, and the cursor is parked
                    // again. Parking it makes Windows send one more move, at the parking point itself, which is
                    // travel of zero and is dropped here. Where the cursor is, is asked for now rather than read
                    // from the message: a message from before the cursor was last parked would carry the place it
                    // had then, and count that travel a second time.
                    POINT now;
                    if (GetCursorPos(&now) == 0 || ScreenToClient(hwnd, &now) == 0) return 0;
                    int tx = now.X - _endlessPark.X, ty = now.Y - _endlessPark.Y;
                    if (tx == 0 && ty == 0) return 0;
                    _events.Add(InputEvent.MouseMoveEvent(ModsFromKeys(), _mouse.X, _mouse.Y, tx / _scale, ty / _scale));
                    ParkCursor();
                    return 0;
                }
                var p = new Vec2d(XParam(lParam) / _scale, YParam(lParam) / _scale);
                var d = p - _mouse;
                _mouse = p;
                _events.Add(InputEvent.MouseMoveEvent(ModsFromKeys(), p.X, p.Y, d.X, d.Y));
                return 0;
            }

            case WM_LBUTTONDOWN: case WM_LBUTTONUP:
            case WM_RBUTTONDOWN: case WM_RBUTTONUP:
            case WM_MBUTTONDOWN: case WM_MBUTTONUP:
            case WM_XBUTTONDOWN: case WM_XBUTTONUP:
            {
                MouseButton b = msg switch
                {
                    WM_LBUTTONDOWN or WM_LBUTTONUP => MouseButton.Left,
                    WM_RBUTTONDOWN or WM_RBUTTONUP => MouseButton.Right,
                    WM_MBUTTONDOWN or WM_MBUTTONUP => MouseButton.Middle,
                    // For X buttons the high word of wParam is 1 (XBUTTON1, usually back) or 2 (XBUTTON2, usually forward).
                    _ => HiWord(wParam) == 1 ? MouseButton.Button4 : MouseButton.Button5,
                };
                bool down = msg is WM_LBUTTONDOWN or WM_RBUTTONDOWN or WM_MBUTTONDOWN or WM_XBUTTONDOWN;
                bool anyDown = Array.IndexOf(_buttons, true) >= 0;
                if (down && !anyDown) SetCapture(hwnd); // keep receiving moves/up while dragging outside the window
                // (With the endless mouse the cursor is parked elsewhere; the position stays where it was hidden.)
                if (!_endless) _mouse = new Vec2d(XParam(lParam) / _scale, YParam(lParam) / _scale);
                _buttons[(int)b] = down;
                _lastInputTime = Time;
                // The keys held with the click, as Windows itself reports them with the message (MK_SHIFT 4, MK_CONTROL 8)
                // and by the keys' state as of this message, on top of the keys this window saw go down: a key pressed
                // while another window had the keyboard, or sent by a program without a left/right scan code, is not
                // among those, and a Ctrl+click would be read as a plain click.
                var held = ModsFromKeys();
                long flags = (long)wParam;
                if ((flags & 0x0004) != 0 || GetKeyState(0x10) < 0) held |= KeyModifiers.Shift;
                if ((flags & 0x0008) != 0 || GetKeyState(0x11) < 0) held |= KeyModifiers.Control;
                if (GetKeyState(0x12) < 0) held |= KeyModifiers.Alt;
                _events.Add(InputEvent.MouseButtonEvent(down, b, held, _mouse.X, _mouse.Y));
                if (!down && Array.IndexOf(_buttons, true) < 0) { SetEndlessMouse(false); ReleaseCapture(); }
                // Windows asks for TRUE from WM_XBUTTONDOWN / UP, 0 from the other button messages.
                return msg is WM_XBUTTONDOWN or WM_XBUTTONUP ? 1 : 0;
            }

            case WM_CAPTURECHANGED:
                // Capture stolen (e.g. Alt+Tab, a modal dialog): release buttons so drags end cleanly.
                // lParam is the window that now has the capture.
                if (lParam != hwnd) SetEndlessMouse(false);
                if (lParam != hwnd)
                    for (int i = 0; i < _buttons.Length; i++)
                        if (_buttons[i]) { _buttons[i] = false; _events.Add(InputEvent.MouseButtonEvent(false, (MouseButton)i, ModsFromKeys(), _mouse.X, _mouse.Y)); }
                return 0;

            case WM_MOUSEWHEEL:
                // The high word of wParam is the signed wheel movement, WHEEL_DELTA (120) per notch, positive away
                // from the user; smooth wheels and touchpads send fractions. lParam holds screen coordinates, so the
                // last client position is used.
                _events.Add(InputEvent.ScrollEvent(ModsFromKeys(), _mouse.X, _mouse.Y, 0, (short)HiWord(wParam) / (double)WHEEL_DELTA));
                return 0;

            case WM_MOUSEHWHEEL:
                // Positive = tilted right; our convention is +X = scroll right.
                _events.Add(InputEvent.ScrollEvent(ModsFromKeys(), _mouse.X, _mouse.Y, (short)HiWord(wParam) / (double)WHEEL_DELTA, 0));
                return 0;

            case WM_SETCURSOR:
                // The low word of lParam is the hit-test area under the cursor; over the borders DefWindowProc shows
                // resize arrows.
                if (LoWord(lParam) == HTCLIENT)
                {
                    Win32Native.SetCursor(CursorHandle(_cursorShape));
                    return 1;
                }
                break;

            case WM_DROPFILES:
            {
                var hDrop = (IntPtr)(nint)wParam;
                try
                {
                    // Index 0xFFFFFFFF asks for the number of files; a null buffer asks for one name's length
                    // (without the NUL).
                    uint count = DragQueryFileW(hDrop, 0xFFFFFFFF, null, 0);
                    var paths = new string[count];
                    for (uint i = 0; i < count; i++)
                    {
                        uint len = DragQueryFileW(hDrop, i, null, 0);
                        var buf = new char[len + 1];
                        fixed (char* b = buf) DragQueryFileW(hDrop, i, b, len + 1);
                        paths[i] = new string(buf, 0, (int)len);
                    }
                    POINT pt;
                    DragQueryPoint(hDrop, &pt);
                    _events.Add(InputEvent.FileDropEvent(paths, pt.X / _scale, pt.Y / _scale, ModsFromKeys()));
                }
                finally
                {
                    DragFinish(hDrop);
                }
                return 0;
            }
        }
        return DefWindowProcW(hwnd, msg, wParam, lParam);
    }

    private void HandleKey(IntPtr hwnd, uint msg, int vk, nint lParam)
    {
        bool down = msg is WM_KEYDOWN or WM_SYSKEYDOWN;
        // Key message lParam: bits 16-23 = scan code, bit 24 = extended key (right Ctrl / Alt, the separate arrow and
        // navigation block, keypad Enter), bit 30 = the key was already down (auto-repeat).
        bool extended = (lParam & (1 << 24)) != 0;
        int scan = (int)((lParam >> 16) & 0xFF);
        bool wasDown = (lParam & (1 << 30)) != 0;

        if (vk == VK_PROCESSKEY) return; // IME composition in progress

        if (vk == VK_CONTROL && !extended && down)
        {
            // AltGr sends a fake left Ctrl immediately followed by right Alt with the same timestamp; drop the Ctrl.
            MSG next;
            if (PeekMessageW(&next, IntPtr.Zero, 0, 0, 0) != 0 &&
                next.message is WM_KEYDOWN or WM_SYSKEYDOWN && (int)next.wParam == VK_MENU && (next.lParam & (1 << 24)) != 0)
                return;
        }

        var key = KeyMap.FromWin32(vk, extended, scan);
        if (key == Key.Unknown) return;

        if (!down && vk == VK_SHIFT)
        {
            // With both Shifts held, Windows only reports one release: release both.
            foreach (var s in new[] { Key.LeftShift, Key.RightShift })
                if (_keys[(int)s]) { _keys[(int)s] = false; _events.Add(InputEvent.KeyEvent(false, s, ModsFromKeys(), false)); }
            return;
        }
        if (!down && key == Key.LeftControl && !_keys[(int)Key.LeftControl]) return; // fake AltGr Ctrl release

        if (vk == VK_SNAPSHOT)
        {
            // Print Screen only produces a key-up.
            _events.Add(InputEvent.KeyEvent(true, key, ModsFromKeys(), false));
            _events.Add(InputEvent.KeyEvent(false, key, ModsFromKeys(), false));
            return;
        }

        _keys[(int)key] = down;
        if (down) _keyVk[(int)key] = vk;
        _lastInputTime = Time;
        _events.Add(InputEvent.KeyEvent(down, key, ModsFromKeys(), down && wasDown));
    }
}
