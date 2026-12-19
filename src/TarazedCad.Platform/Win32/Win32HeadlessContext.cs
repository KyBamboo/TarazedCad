using System.Runtime.InteropServices;
using TarazedCad.Platform.OpenGL;
using static TarazedCad.Platform.Win32.Win32Native;

namespace TarazedCad.Platform.Win32;

/// <summary>
/// Hidden-window WGL context for compute work on a background thread. Its window class has no window procedure of its
/// own (DefWindowProcW), so it shares no state with <see cref="Win32Window"/>'s message handling on the UI thread. The
/// window is a never-shown popup; the owning thread pumps its messages through <see cref="ProcessMessages"/>.
/// When the driver offers WGL_ARB_create_context_robustness the context asks to be told about GPU resets (the Windows
/// watchdog, TDR), so a reset surfaces as glGetGraphicsResetStatus instead of undefined behaviour.
/// </summary>
internal sealed unsafe class Win32HeadlessContext : HeadlessGLContext
{
    private const string ClassName = "TarazedCadHeadlessGL";
    // WGL_ARB_create_context_robustness attributes: ask the driver to report a GPU reset (for example Windows'
    // timeout detection and recovery, TDR, restarting a GPU that stopped responding) instead of carrying on
    // undefined.
    private const int WGL_CONTEXT_RESET_NOTIFICATION_STRATEGY_ARB = 0x8256, WGL_LOSE_CONTEXT_ON_RESET_ARB = 0x8252;
    // Render threads may create contexts at the same time; registration of the shared class is serialised.
    private static readonly object s_classLock = new();
    private static bool s_classRegistered;
    private static IntPtr s_opengl32;

    private IntPtr _hwnd, _hdc, _hglrc;
    private readonly string _description;
    private bool _disposed;

    public Win32HeadlessContext(int major, int minor)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformException("WGL contexts require Windows.");
        // Same opengl32.dll as the UI (a drop-in Mesa next to the executable wins), loaded before gdi32 needs it.
        if (s_opengl32 == IntPtr.Zero)
        {
            var local = Path.Combine(AppContext.BaseDirectory, "opengl32.dll");
            s_opengl32 = File.Exists(local) ? NativeLibrary.Load(local) : NativeLibrary.Load("opengl32.dll");
        }
        var hInstance = GetModuleHandleW(null);
        RegisterClass(hInstance);
        IntPtr legacy = IntPtr.Zero;
        try
        {
            fixed (char* cls = ClassName)
            fixed (char* title = "TarazedCad GPU render")
                _hwnd = CreateWindowExW(0, cls, title, WS_POPUP | WS_CLIPSIBLINGS | WS_CLIPCHILDREN, 0, 0, 16, 16, IntPtr.Zero, IntPtr.Zero, hInstance, IntPtr.Zero);
            if (_hwnd == IntPtr.Zero) throw new PlatformException($"CreateWindowExW failed for the hidden GL window (error {Marshal.GetLastPInvokeError()}).");
            _hdc = GetDC(_hwnd);
            if (_hdc == IntPtr.Zero) throw new PlatformException("GetDC failed for the hidden GL window.");
            // The window is never shown and nothing is drawn to it, so a minimal format without depth or stencil will
            // do.
            var pfd = new PIXELFORMATDESCRIPTOR
            {
                nSize = (ushort)sizeof(PIXELFORMATDESCRIPTOR), nVersion = 1,
                dwFlags = PFD_DRAW_TO_WINDOW | PFD_SUPPORT_OPENGL | PFD_DOUBLEBUFFER, iPixelType = PFD_TYPE_RGBA,
                cColorBits = 32, cAlphaBits = 8, iLayerType = PFD_MAIN_PLANE,
            };
            int fmt = ChoosePixelFormat(_hdc, &pfd);
            if (fmt == 0 || SetPixelFormat(_hdc, fmt, &pfd) == 0)
                throw new PlatformException($"No OpenGL pixel format (error {Marshal.GetLastPInvokeError()}). Is a GPU driver installed?");
            // A legacy context makes wglGetProcAddress work so wglCreateContextAttribsARB can be looked up (as in
            // Win32Window.BootstrapWgl). Both contexts use the same pixel format, so one window serves for both.
            legacy = wglCreateContext(_hdc);
            if (legacy == IntPtr.Zero || wglMakeCurrent(_hdc, legacy) == 0)
                throw new PlatformException($"wglCreateContext failed (error {Marshal.GetLastPInvokeError()}).");
            var create = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int*, IntPtr>)WglProc("wglCreateContextAttribsARB");
            if (create == null) throw new PlatformException("The OpenGL driver lacks WGL_ARB_create_context.");
            string extensions = "";
            var getExt = (delegate* unmanaged[Stdcall]<IntPtr, byte*>)WglProc("wglGetExtensionsStringARB");
            if (getExt != null) extensions = " " + (Marshal.PtrToStringAnsi((IntPtr)getExt(_hdc)) ?? "") + " ";
            bool robust = extensions.Contains(" WGL_ARB_create_context_robustness ", StringComparison.Ordinal);
            // With reset notification first; a driver that rejects that combination gets a plain request.
            foreach (bool withReset in robust ? new[] { true, false } : new[] { false })
            {
                var a = new List<int> { WGL_CONTEXT_MAJOR_VERSION_ARB, major, WGL_CONTEXT_MINOR_VERSION_ARB, minor, WGL_CONTEXT_PROFILE_MASK_ARB, WGL_CONTEXT_CORE_PROFILE_BIT_ARB };
                if (withReset) a.AddRange(new[] { WGL_CONTEXT_RESET_NOTIFICATION_STRATEGY_ARB, WGL_LOSE_CONTEXT_ON_RESET_ARB });
                a.Add(0);
                var arr = a.ToArray();
                fixed (int* p = arr) _hglrc = create(_hdc, IntPtr.Zero, p);
                if (_hglrc != IntPtr.Zero) { robust = withReset; break; }
            }
            if (_hglrc == IntPtr.Zero)
            {
                var err = Marshal.GetLastPInvokeError() & 0xFFFF;
                throw new PlatformException(err == ERROR_INVALID_VERSION_ARB
                    ? $"the driver offers no OpenGL {major}.{minor} core context"
                    : $"wglCreateContextAttribsARB failed for OpenGL {major}.{minor} core (error 0x{err:X})");
            }
            // The real context replaces the legacy one.
            wglMakeCurrent(IntPtr.Zero, IntPtr.Zero);
            wglDeleteContext(legacy);
            legacy = IntPtr.Zero;
            if (wglMakeCurrent(_hdc, _hglrc) == 0) throw new PlatformException($"wglMakeCurrent failed (error {Marshal.GetLastPInvokeError()}).");
            _description = robust ? "WGL hidden window, reset notification" : "WGL hidden window";
        }
        catch
        {
            if (legacy != IntPtr.Zero) { wglMakeCurrent(IntPtr.Zero, IntPtr.Zero); wglDeleteContext(legacy); }
            Release();
            throw;
        }
    }

    private static void RegisterClass(IntPtr hInstance)
    {
        lock (s_classLock)
        {
            if (s_classRegistered) return;
            var user32 = NativeLibrary.Load("user32.dll");
            fixed (char* cls = ClassName)
            {
                var wc = new WNDCLASSEXW
                {
                    cbSize = (uint)sizeof(WNDCLASSEXW), style = CS_OWNDC,
                    // user32's own DefWindowProcW as the window procedure: no managed callback runs for these
                    // windows, whatever thread they live on.
                    lpfnWndProc = NativeLibrary.GetExport(user32, "DefWindowProcW"), hInstance = hInstance, lpszClassName = (IntPtr)cls,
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
    }

    private static IntPtr WglProc(string name)
    {
        var b = GL.NullTerminated(name);
        IntPtr p;
        fixed (byte* n = b) p = wglGetProcAddress(n);
        return p == 0 || p == 1 || p == 2 || p == 3 || p == -1 ? IntPtr.Zero : p;
    }

    public override string Description => _description;

    public override IntPtr GetProcAddress(string name)
    {
        var p = WglProc(name);
        if (p != IntPtr.Zero) return p;
        // OpenGL 1.0/1.1 functions are only exported from opengl32.dll itself.
        return NativeLibrary.TryGetExport(s_opengl32, name, out var e) ? e : IntPtr.Zero;
    }

    public override void MakeCurrent()
    {
        if (wglMakeCurrent(_hdc, _hglrc) == 0) throw new PlatformException($"wglMakeCurrent failed (error {Marshal.GetLastPInvokeError()}).");
    }

    public override void ProcessMessages()
    {
        // Windows also sends broadcast messages to hidden top-level windows; a thread that never empties its queue
        // would keep such senders waiting.
        if (_hwnd == IntPtr.Zero) return;
        MSG msg;
        while (PeekMessageW(&msg, IntPtr.Zero, 0, 0, PM_REMOVE) != 0)
        {
            TranslateMessage(&msg);
            DispatchMessageW(&msg);
        }
    }

    private void Release()
    {
        if (_hglrc != IntPtr.Zero) { wglMakeCurrent(IntPtr.Zero, IntPtr.Zero); wglDeleteContext(_hglrc); _hglrc = IntPtr.Zero; }
        if (_hdc != IntPtr.Zero) { ReleaseDC(_hwnd, _hdc); _hdc = IntPtr.Zero; }
        if (_hwnd != IntPtr.Zero) { DestroyWindow(_hwnd); _hwnd = IntPtr.Zero; }
    }

    public override void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Release();
    }
}
