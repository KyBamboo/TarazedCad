using System.Runtime.InteropServices;
using TarazedCad.Mathematics;
using static TarazedCad.Platform.Glfw.GlfwNative;

namespace TarazedCad.Platform.Glfw;

/// <summary>
/// GLFW 3.3 backend (Linux X11/Wayland, macOS; Windows when glfw3.dll is shipped). Callbacks are static
/// <see cref="UnmanagedCallersOnlyAttribute"/> functions (no delegates that could be collected) that find the window through
/// the GLFW user pointer, which holds a <see cref="GCHandle"/> to this instance.
/// </summary>
public sealed unsafe class GlfwWindow : IPlatformWindow
{
    // glfwInit / glfwTerminate are process-wide: windows are counted so GLFW is shut down with the last one.
    private static int s_liveWindows;
    private static bool s_initialized;
    private static readonly object s_initLock = new();

    private IntPtr _window;
    // Handle to this object; its IntPtr form is stored as the GLFW window's user pointer (freed in Dispose).
    private GCHandle _self;
    private readonly List<InputEvent> _events = new();
    private readonly bool[] _keys = new bool[(int)Key.Menu + 1];
    private readonly bool[] _buttons = new bool[8];
    private readonly IntPtr[] _cursors = new IntPtr[(int)CursorShape.Hidden + 1];
    private CursorShape _cursorShape = CursorShape.Arrow;
    private string _title;
    private Vec2d _mouse;
    private bool _resizePending;
    private bool _focused;
    private volatile bool _disposed;
    // Samples of the default framebuffer; -1 = not queried yet.
    private int _samples = -1;

    /// <summary>Creates the window and its GL context (the context is made current).</summary>
    /// <exception cref="PlatformException">When GLFW is missing or no suitable context can be created.</exception>
    public GlfwWindow(WindowOptions options)
    {
        EnsureLoaded();
        InitGlfw();
        _title = options.Title;

        IntPtr win = IntPtr.Zero;
        string lastError = string.Empty;
        // Try with MSAA first, then without (some drivers/visuals have no multisampled configs).
        foreach (var samples in options.Samples > 0 ? new[] { options.Samples, 0 } : new[] { 0 })
        {
            ApplyHints(options, samples);
            var titleBytes = Utf8(options.Title);
            // glfwCreateWindow(width, height, title, monitor = 0 (windowed, not full screen), share = 0 (no shared
            // context)).
            fixed (byte* t = titleBytes) win = glfwCreateWindow(Math.Max(1, options.Width), Math.Max(1, options.Height), t, IntPtr.Zero, IntPtr.Zero);
            if (win != IntPtr.Zero) break;
            lastError = LastError();
        }
        if (win == IntPtr.Zero)
        {
            ReleaseGlfw();
            throw new PlatformException($"glfwCreateWindow failed for an OpenGL {options.GLMajor}.{options.GLMinor} core context: {lastError}. " +
                                        "On Linux without a GPU try LIBGL_ALWAYS_SOFTWARE=1 (Mesa llvmpipe).");
        }
        _window = win;
        _self = GCHandle.Alloc(this);
        glfwSetWindowUserPointer(_window, GCHandle.ToIntPtr(_self));
        InstallCallbacks();

        SetIcon(options.Icon);
        CenterOnMonitor();
        // glfwSwapInterval applies to the current context, so make it current first.
        glfwMakeContextCurrent(_window);
        glfwSwapInterval(options.VSync ? 1 : 0);
        if (options.Maximized) glfwMaximizeWindow(_window);
        if (options.Visible) glfwShowWindow(_window);
        _focused = glfwGetWindowAttrib(_window, FOCUSED) != 0;
        double x, y;
        glfwGetCursorPos(_window, &x, &y);
        _mouse = ToLogical(x, y);
    }

    /// <summary>Puts the window in the middle of the primary monitor's work area (title bar and borders included).</summary>
    private void CenterOnMonitor()
    {
        if (glfwGetPrimaryMonitor == null || glfwGetMonitorWorkarea == null || glfwSetWindowPos == null) return;
        var mon = glfwGetPrimaryMonitor();
        if (mon == IntPtr.Zero) return;
        int mx, my, mw, mh, w, h, l = 0, t = 0, r = 0, b = 0;
        glfwGetMonitorWorkarea(mon, &mx, &my, &mw, &mh);
        glfwGetWindowSize(_window, &w, &h);
        if (glfwGetWindowFrameSize != null) glfwGetWindowFrameSize(_window, &l, &t, &r, &b);
        // l, t, r, b are the decoration widths around the client area. Centre the whole frame, then add the left /
        // top border because glfwSetWindowPos places the client area.
        int fw = w + l + r, fh = h + t + b;
        glfwSetWindowPos(_window, mx + Math.Max(0, (mw - fw) / 2) + l, my + Math.Max(0, (mh - fh) / 2) + t);
    }

    private static void InitGlfw()
    {
        lock (s_initLock)
        {
            if (!s_initialized)
            {
                // Installed before glfwInit so initialisation errors are reported too.
                glfwSetErrorCallback((IntPtr)(delegate* unmanaged[Cdecl]<int, byte*, void>)&OnError);
                // Keep the process's working directory (GLFW would otherwise change it to the app bundle's Resources
                // folder).
                if (OperatingSystem.IsMacOS()) glfwInitHint(COCOA_CHDIR_RESOURCES, FALSE);
                if (glfwInit() == 0) throw new PlatformException("glfwInit failed: " + LastError() + " (is a display available? set DISPLAY or use xvfb-run)");
                s_initialized = true;
            }
            s_liveWindows++;
        }
    }

    private static void ReleaseGlfw()
    {
        lock (s_initLock)
        {
            if (--s_liveWindows == 0 && s_initialized)
            {
                glfwTerminate();
                s_initialized = false;
            }
        }
    }

    private static void ApplyHints(WindowOptions o, int samples)
    {
        glfwDefaultWindowHints();
        // Desktop OpenGL (not OpenGL ES) of the requested version, core profile.
        glfwWindowHint(CLIENT_API, OPENGL_API);
        glfwWindowHint(CONTEXT_VERSION_MAJOR, o.GLMajor);
        glfwWindowHint(CONTEXT_VERSION_MINOR, o.GLMinor);
        glfwWindowHint(OPENGL_PROFILE, OPENGL_CORE_PROFILE);
        if (OperatingSystem.IsMacOS())
        {
            // macOS only offers 3.2+ core contexts as forward-compatible ones.
            glfwWindowHint(OPENGL_FORWARD_COMPAT, TRUE);
            glfwWindowHint(COCOA_RETINA_FRAMEBUFFER, TRUE);
        }
        if (o.DebugContext) glfwWindowHint(OPENGL_DEBUG_CONTEXT, TRUE);
        glfwWindowHint(SAMPLES, samples);
        glfwWindowHint(DEPTH_BITS, 24);
        glfwWindowHint(STENCIL_BITS, 8);
        glfwWindowHint(DOUBLEBUFFER, TRUE);
        glfwWindowHint(RESIZABLE, o.Resizable ? TRUE : FALSE);
        glfwWindowHint(VISIBLE, FALSE); // shown after the context is set up
        glfwWindowHint(SCALE_TO_MONITOR, TRUE);
        var cls = Utf8("TarazedCad");
        fixed (byte* c = cls)
        {
            // X11 WM_CLASS: lets the desktop match the window to TarazedCad's .desktop entry (icon, taskbar grouping).
            glfwWindowHintString(X11_CLASS_NAME, c);
            glfwWindowHintString(X11_INSTANCE_NAME, c);
        }
    }

    private void InstallCallbacks()
    {
        glfwSetKeyCallback(_window, (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, int, int, int, int, void>)&OnKey);
        glfwSetCharCallback(_window, (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, uint, void>)&OnChar);
        glfwSetMouseButtonCallback(_window, (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, int, int, int, void>)&OnMouseButton);
        glfwSetCursorPosCallback(_window, (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, double, double, void>)&OnCursorPos);
        glfwSetScrollCallback(_window, (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, double, double, void>)&OnScroll);
        glfwSetWindowSizeCallback(_window, (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, int, int, void>)&OnSize);
        // Framebuffer size also gets a callback: on macOS it changes without the window size when the window moves to
        // or from a Retina screen.
        glfwSetFramebufferSizeCallback(_window, (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, int, int, void>)&OnSize);
        glfwSetWindowContentScaleCallback(_window, (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, float, float, void>)&OnContentScale);
        glfwSetDropCallback(_window, (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, int, byte**, void>)&OnDrop);
        glfwSetWindowCloseCallback(_window, (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, void>)&OnClose);
        glfwSetWindowFocusCallback(_window, (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, int, void>)&OnFocus);
        glfwSetWindowRefreshCallback(_window, (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, void>)&OnRefresh);
    }

    /// <inheritdoc/>
    public event Action? RefreshRequested;

    private Exception? _callbackException;
    private bool _inRefresh;

    private void RethrowCallbackException()
    {
        var e = _callbackException;
        if (e == null) return;
        _callbackException = null;
        System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(e).Throw();
    }

    // ------------------------------------------------------------------ IPlatformWindow

    /// <inheritdoc/>
    public string BackendName => "GLFW";

    private (int W, int H) WindowSize()
    {
        int w, h;
        glfwGetWindowSize(_window, &w, &h);
        return (w, h);
    }

    /// <inheritdoc/>
    public int FramebufferWidth { get { int w, h; glfwGetFramebufferSize(_window, &w, &h); return w; } }
    /// <inheritdoc/>
    public int FramebufferHeight { get { int w, h; glfwGetFramebufferSize(_window, &w, &h); return h; } }

    /// <inheritdoc/>
    public float ContentScale
    {
        get
        {
            float x, y;
            glfwGetWindowContentScale(_window, &x, &y);
            return x > 0 ? x : 1f;
        }
    }

    /// <summary>
    /// Factor from GLFW screen coordinates to logical pixels. On macOS screen coordinates are already points
    /// (framebuffer/window ratio == content scale, factor 1); on X11/Win32 they are physical pixels (factor 1/scale).
    /// </summary>
    private double CoordScale
    {
        get
        {
            var (w, _) = WindowSize();
            int fw = FramebufferWidth;
            // Framebuffer pixels per window unit: 2 on a Retina Mac, 1 elsewhere. Dividing by the content scale gives
            // 1 on macOS and 1 / scale on the other systems.
            double ratio = w > 0 && fw > 0 ? (double)fw / w : 1.0;
            return ratio / ContentScale;
        }
    }

    private Vec2d ToLogical(double x, double y)
    {
        var s = CoordScale;
        return new Vec2d(x * s, y * s);
    }

    /// <inheritdoc/>
    public int Width => (int)Math.Round(WindowSize().W * CoordScale);
    /// <inheritdoc/>
    public int Height => (int)Math.Round(WindowSize().H * CoordScale);

    /// <inheritdoc/>
    public string Title
    {
        get => _title;
        set
        {
            _title = value ?? string.Empty;
            var b = Utf8(_title);
            fixed (byte* p = b) glfwSetWindowTitle(_window, p);
        }
    }

    /// <inheritdoc/>
    public bool ShouldClose
    {
        get => glfwWindowShouldClose(_window) != 0;
        set => glfwSetWindowShouldClose(_window, value ? TRUE : FALSE);
    }

    /// <inheritdoc/>
    public bool Visible
    {
        get => glfwGetWindowAttrib(_window, VISIBLE) != 0;
        set { if (value) glfwShowWindow(_window); else glfwHideWindow(_window); }
    }

    /// <inheritdoc/>
    public bool IsFocused => _focused;
    /// <inheritdoc/>
    public bool IsMaximized => glfwGetWindowAttrib(_window, MAXIMIZED) != 0;
    /// <inheritdoc/>
    public Vec2d MousePosition => _mouse;
    /// <inheritdoc/>
    public KeyModifiers Modifiers => ModsFromKeys();
    /// <inheritdoc/>
    public double Time => glfwGetTime();

    /// <inheritdoc/>
    public (int Major, int Minor) GLVersion => OpenGL.GL.IsLoaded
        ? OpenGL.GL.Version
        : (glfwGetWindowAttrib(_window, CONTEXT_VERSION_MAJOR), glfwGetWindowAttrib(_window, CONTEXT_VERSION_MINOR));

    /// <inheritdoc/>
    public int Samples
    {
        get
        {
            if (_samples < 0 && OpenGL.GL.IsLoaded)
            {
                // GL_SAMPLES describes the bound draw framebuffer, so query the window's own (0) and restore the
                // binding.
                var prev = OpenGL.GL.GetInteger(OpenGL.GL.DRAW_FRAMEBUFFER_BINDING);
                OpenGL.GL.BindFramebuffer(OpenGL.GL.DRAW_FRAMEBUFFER, 0);
                _samples = OpenGL.GL.GetInteger(OpenGL.GL.SAMPLES);
                OpenGL.GL.BindFramebuffer(OpenGL.GL.DRAW_FRAMEBUFFER, (uint)prev);
            }
            return Math.Max(0, _samples);
        }
    }

    /// <inheritdoc/>
    public bool IsKeyDown(Key key) => key > Key.Unknown && (int)key < _keys.Length && _keys[(int)key];
    /// <inheritdoc/>
    public bool IsMouseDown(MouseButton button) => (int)button < _buttons.Length && _buttons[(int)button];

    /// <inheritdoc/>
    public void PollEvents()
    {
        glfwPollEvents();
        FlushResize();
        RethrowCallbackException();
    }

    /// <inheritdoc/>
    public void WaitEvents(double timeoutSeconds)
    {
        // GLFW: wait indefinitely, poll without waiting, or wait at most the timeout.
        if (timeoutSeconds < 0) glfwWaitEvents();
        else if (timeoutSeconds == 0) glfwPollEvents();
        else glfwWaitEventsTimeout(timeoutSeconds);
        FlushResize();
        RethrowCallbackException();
    }

    /// <inheritdoc/>
    public void PostEmptyEvent()
    {
        // glfwPostEmptyEvent may be called from any thread; it wakes a thread blocked in glfwWaitEvents.
        if (!_disposed && s_initialized) glfwPostEmptyEvent();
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
    public void SwapBuffers() => glfwSwapBuffers(_window);
    /// <inheritdoc/>
    public void MakeCurrent() => glfwMakeContextCurrent(_window);

    /// <inheritdoc/>
    public IntPtr GetProcAddress(string name)
    {
        var b = Utf8(name);
        fixed (byte* p = b) return glfwGetProcAddress(p);
    }

    /// <inheritdoc/>
    public void SetVSync(bool enabled) => glfwSwapInterval(enabled ? 1 : 0);

    /// <inheritdoc/>
    public void SetCursor(CursorShape shape)
    {
        if (shape == _cursorShape) return;
        _cursorShape = shape;
        // While the mouse is endless the cursor is hidden whatever its shape; the shape is put on when that ends.
        if (!_endless) ApplyCursor();
    }

    /// <inheritdoc/>
    public void SetEndlessMouse(bool on)
    {
        if (on == _endless) return;
        if (on)
        {
            if (!_focused || Array.IndexOf(_buttons, true) < 0) return;
            _endless = true;
            // GLFW's "disabled" cursor: hidden, kept inside the window, and its reported position is no longer
            // bounded by the screen. Only the travel between two reports is passed on.
            glfwSetInputMode(_window, CURSOR, CURSOR_DISABLED);
            double x, y;
            glfwGetCursorPos(_window, &x, &y);
            _endlessAt = ToLogical(x, y);
        }
        else
        {
            _endless = false;
            // Back to a normal cursor, in the shape asked for meanwhile: GLFW puts it where it was when it was hidden.
            ApplyCursor();
        }
    }

    /// <summary>GLFW's unbounded cursor position at the last report while the mouse is endless.</summary>
    private Vec2d _endlessAt;
    private bool _endless;

    private void ApplyCursor()
    {
        var shape = _cursorShape;
        if (shape == CursorShape.Hidden)
        {
            glfwSetInputMode(_window, CURSOR, CURSOR_HIDDEN);
            return;
        }
        glfwSetInputMode(_window, CURSOR, CURSOR_NORMAL);
        if (shape == CursorShape.Arrow)
        {
            // A null cursor means the system's default arrow.
            glfwSetCursor(_window, IntPtr.Zero);
            return;
        }
        ref var c = ref _cursors[(int)shape];
        if (c == IntPtr.Zero)
        {
            // GLFW 3.4 adds RESIZE_ALL (0x36009) and NOT_ALLOWED (0x3600A); with 3.3 fall back to similar shapes.
            int[] ids = shape switch
            {
                CursorShape.IBeam => new[] { IBEAM_CURSOR },
                CursorShape.Crosshair => new[] { CROSSHAIR_CURSOR },
                CursorShape.Hand => new[] { HAND_CURSOR },
                CursorShape.ResizeH => new[] { HRESIZE_CURSOR },
                CursorShape.ResizeV => new[] { VRESIZE_CURSOR },
                CursorShape.ResizeAll => new[] { 0x00036009, CROSSHAIR_CURSOR },
                CursorShape.NotAllowed => new[] { 0x0003600A, ARROW_CURSOR },
                _ => new[] { ARROW_CURSOR },
            };
            foreach (var id in ids)
            {
                c = glfwCreateStandardCursor(id);
                if (c != IntPtr.Zero) break;
                LastError(); // clear GLFW_INVALID_ENUM from probing 3.4-only shapes
            }
        }
        glfwSetCursor(_window, c);
    }

    /// <inheritdoc/>
    public string? GetClipboard()
    {
        var p = glfwGetClipboardString(_window);
        // No text on the clipboard also records a GLFW error; clear it.
        if (p == null) { LastError(); return null; }
        return Marshal.PtrToStringUTF8((IntPtr)p);
    }

    /// <inheritdoc/>
    public void SetClipboard(string text)
    {
        var b = Utf8(text ?? string.Empty);
        fixed (byte* p = b) glfwSetClipboardString(_window, p);
    }

    /// <inheritdoc/>
    public void Maximize() => glfwMaximizeWindow(_window);
    /// <inheritdoc/>
    public void Restore() => glfwRestoreWindow(_window);

    /// <inheritdoc/>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        foreach (ref var c in _cursors.AsSpan())
        {
            if (c != IntPtr.Zero) glfwDestroyCursor(c);
            c = IntPtr.Zero;
        }
        if (_window != IntPtr.Zero)
        {
            // Clear the user pointer first so a callback arriving during destruction finds no window.
            glfwSetWindowUserPointer(_window, IntPtr.Zero);
            glfwDestroyWindow(_window);
            _window = IntPtr.Zero;
        }
        if (_self.IsAllocated) _self.Free();
        ReleaseGlfw();
    }

    // ------------------------------------------------------------------ event plumbing

    private void FlushResize()
    {
        if (!_resizePending) return;
        _resizePending = false;
        int fw, fh;
        glfwGetFramebufferSize(_window, &fw, &fh);
        _events.Add(InputEvent.ResizeEvent(Width, Height, fw, fh));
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

    private static KeyModifiers ModsFromGlfw(int mods)
    {
        var m = KeyModifiers.None;
        if ((mods & MOD_SHIFT) != 0) m |= KeyModifiers.Shift;
        if ((mods & MOD_CONTROL) != 0) m |= KeyModifiers.Control;
        if ((mods & MOD_ALT) != 0) m |= KeyModifiers.Alt;
        if ((mods & MOD_SUPER) != 0) m |= KeyModifiers.Super;
        return m;
    }

    private static bool IsModifierKey(Key k) => k is >= Key.LeftShift and <= Key.RightSuper;

    private static GlfwWindow? From(IntPtr win)
    {
        var p = glfwGetWindowUserPointer(win);
        if (p == IntPtr.Zero) return null;
        return GCHandle.FromIntPtr(p).Target as GlfwWindow;
    }

    /// <summary>Window icon (X11; Wayland and macOS ignore it: the desktop file or bundle provides theirs).</summary>
    private void SetIcon(IReadOnlyList<WindowIcon>? icon)
    {
        if (icon == null || icon.Count == 0 || glfwSetWindowIcon == null) return;
        // A pure Wayland session (no X server for X11 apps) does not support window icons.
        if (OperatingSystem.IsMacOS() || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY")) && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY"))) return;
        // Pin the pixel arrays so GLFW can read them through raw pointers.
        var handles = icon.Select(i => GCHandle.Alloc(i.Rgba, GCHandleType.Pinned)).ToArray();
        try
        {
            var images = stackalloc GlfwImage[icon.Count];
            for (int i = 0; i < icon.Count; i++)
                images[i] = new GlfwImage { Width = icon[i].Width, Height = icon[i].Height, Pixels = (byte*)handles[i].AddrOfPinnedObject() };
            glfwSetWindowIcon(_window, icon.Count, images); // GLFW copies the pixels
        }
        finally { foreach (var h in handles) h.Free(); }
    }

    // Every callback below catches all exceptions: an exception unwinding into GLFW's native code would crash the
    // process.
    [UnmanagedCallersOnly(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    private static void OnError(int code, byte* description)
    {
        // Errors are retrieved explicitly with glfwGetError where they matter; keep a trace for diagnostics.
        try
        {
            if (Environment.GetEnvironmentVariable("TARAZEDCAD_GLFW_TRACE") == "1")
                Console.Error.WriteLine($"[GLFW 0x{code:X}] {Marshal.PtrToStringUTF8((IntPtr)description)}");
        }
        catch { /* never unwind into native code */ }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    private static void OnKey(IntPtr win, int key, int scancode, int action, int mods)
    {
        try
        {
            var w = From(win);
            if (w == null) return;
            var k = KeyMap.FromGlfw(key);
            // PRESS and REPEAT both mean the key is down.
            bool down = action != RELEASE;
            if (k != Key.Unknown) w._keys[(int)k] = down;
            var m = ModsFromGlfw(mods);
            if (IsModifierKey(k)) m = w.ModsFromKeys(); // X11 reports mods from before the modifier changed
            w._events.Add(InputEvent.KeyEvent(down, k, m, action == REPEAT));
        }
        catch { }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    private static void OnChar(IntPtr win, uint codepoint)
    {
        try
        {
            var w = From(win);
            // Skip control characters, DEL, values beyond Unicode and lone surrogate halves (not valid characters).
            if (w == null || codepoint < 32 || codepoint == 127 || codepoint > 0x10FFFF || codepoint is >= 0xD800 and <= 0xDFFF) return;
            w._events.Add(InputEvent.CharEvent((int)codepoint, w.ModsFromKeys()));
        }
        catch { }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    private static void OnMouseButton(IntPtr win, int button, int action, int mods)
    {
        try
        {
            var w = From(win);
            // GLFW buttons 0-4 are left, right, middle, then buttons 4 and 5 (usually back and forward), as in MouseButton.
            if (w == null || button < 0 || button > 4) return;
            bool down = action == PRESS;
            w._buttons[button] = down;
            w._events.Add(InputEvent.MouseButtonEvent(down, (MouseButton)button, ModsFromGlfw(mods) | w.ModsFromKeys(), w._mouse.X, w._mouse.Y));
            // The endless mouse ends with the last button let go, so the cursor is back at once.
            if (!down && Array.IndexOf(w._buttons, true) < 0) w.SetEndlessMouse(false);
        }
        catch { }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    private static void OnCursorPos(IntPtr win, double x, double y)
    {
        try
        {
            var w = From(win);
            if (w == null) return;
            var p = w.ToLogical(x, y);
            if (w._endless)
            {
                // Endless mouse: the position stays put, only the travel is reported.
                var travel = p - w._endlessAt;
                w._endlessAt = p;
                w._events.Add(InputEvent.MouseMoveEvent(w.ModsFromKeys(), w._mouse.X, w._mouse.Y, travel.X, travel.Y));
                return;
            }
            var d = p - w._mouse;
            w._mouse = p;
            w._events.Add(InputEvent.MouseMoveEvent(w.ModsFromKeys(), p.X, p.Y, d.X, d.Y));
        }
        catch { }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    private static void OnScroll(IntPtr win, double dx, double dy)
    {
        try
        {
            var w = From(win);
            if (w == null) return;
            // GLFW: +y = scroll up and +x = scroll left on every platform (X11 button 6 -> +1, Win32
            // WM_MOUSEHWHEEL is negated). Our convention is +x = scroll right.
            w._events.Add(InputEvent.ScrollEvent(w.ModsFromKeys(), w._mouse.X, w._mouse.Y, -dx, dy));
        }
        catch { }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    private static void OnSize(IntPtr win, int width, int height)
    {
        try { var w = From(win); if (w != null) w._resizePending = true; }
        catch { }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    private static void OnContentScale(IntPtr win, float sx, float sy)
    {
        try { var w = From(win); if (w != null) w._resizePending = true; }
        catch { }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    private static void OnDrop(IntPtr win, int count, byte** paths)
    {
        try
        {
            var w = From(win);
            if (w == null || count <= 0) return;
            var list = new string[count];
            for (int i = 0; i < count; i++) list[i] = Marshal.PtrToStringUTF8((IntPtr)paths[i]) ?? string.Empty;
            w._events.Add(InputEvent.FileDropEvent(list, w._mouse.X, w._mouse.Y, w.ModsFromKeys()));
        }
        catch { }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    private static void OnRefresh(IntPtr win)
    {
        GlfwWindow? w = null;
        try
        {
            w = From(win);
            if (w == null || w._inRefresh || w.RefreshRequested == null) return;
            w._inRefresh = true;
            w.FlushResize();
            w.RefreshRequested.Invoke();
        }
        catch (Exception e)
        {
            if (w != null) w._callbackException ??= e;
        }
        finally
        {
            if (w != null) w._inRefresh = false;
        }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    private static void OnClose(IntPtr win)
    {
        try { From(win)?._events.Add(InputEvent.CloseEvent()); }
        catch { }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    private static void OnFocus(IntPtr win, int focused)
    {
        try
        {
            var w = From(win);
            if (w == null) return;
            w._focused = focused != 0;
            if (!w._focused)
            {
                w.SetEndlessMouse(false);
                // Release everything held so keys/buttons cannot get stuck while another window has focus.
                for (int i = 1; i < w._keys.Length; i++)
                    if (w._keys[i]) { w._keys[i] = false; w._events.Add(InputEvent.KeyEvent(false, (Key)i, KeyModifiers.None, false)); }
                for (int b = 0; b < 5; b++)
                    if (w._buttons[b]) { w._buttons[b] = false; w._events.Add(InputEvent.MouseButtonEvent(false, (MouseButton)b, KeyModifiers.None, w._mouse.X, w._mouse.Y)); }
            }
            w._events.Add(InputEvent.FocusEvent(w._focused));
        }
        catch { }
    }
}
