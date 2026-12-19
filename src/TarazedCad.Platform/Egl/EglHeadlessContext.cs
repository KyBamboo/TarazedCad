using System.Runtime.InteropServices;
using TarazedCad.Platform.OpenGL;

namespace TarazedCad.Platform.Egl;

/// <summary>
/// EGL context without a surface for compute work on a background thread (Linux). Tries Mesa's surfaceless platform,
/// then the first EGL device (EGL_EXT_platform_device: NVIDIA and Mesa without a display server), then the default
/// display, and makes the context current with no surface (EGL_KHR_surfaceless_context) or a 1×1 pbuffer. EGL contexts
/// may be created on any thread, so this needs neither the UI's GLFW window nor an X server. libEGL.so.1 is loaded at
/// run time; it ships with every Mesa and NVIDIA driver (libglvnd).
/// </summary>
internal sealed unsafe class EglHeadlessContext : HeadlessGLContext
{
    // Enum values from the Khronos headers egl.h and eglext.h.
    private const int EGL_NONE = 0x3038, EGL_SURFACE_TYPE = 0x3033, EGL_PBUFFER_BIT = 0x0001, EGL_RENDERABLE_TYPE = 0x3040, EGL_OPENGL_BIT = 0x0008;
    private const int EGL_WIDTH = 0x3057, EGL_HEIGHT = 0x3056, EGL_EXTENSIONS = 0x3055, EGL_VENDOR = 0x3053;
    private const int EGL_OPENGL_API = 0x30A2;
    private const int EGL_CONTEXT_MAJOR_VERSION = 0x3098, EGL_CONTEXT_MINOR_VERSION = 0x30FB;
    private const int EGL_CONTEXT_OPENGL_PROFILE_MASK = 0x30FD, EGL_CONTEXT_OPENGL_CORE_PROFILE_BIT = 0x1;
    private const int EGL_PLATFORM_SURFACELESS_MESA = 0x31DD, EGL_PLATFORM_DEVICE_EXT = 0x313F;

    private static IntPtr s_lib, s_libGL;
    // EGL entry points resolved at run time from libEGL (Cdecl, the C calling convention).
    private static delegate* unmanaged[Cdecl]<byte*, IntPtr> eglGetProcAddress;
    private static delegate* unmanaged[Cdecl]<IntPtr, int, byte*> eglQueryString;
    private static delegate* unmanaged[Cdecl]<IntPtr, IntPtr> eglGetDisplay;
    private static delegate* unmanaged[Cdecl]<IntPtr, int*, int*, uint> eglInitialize;
    private static delegate* unmanaged[Cdecl]<IntPtr, uint> eglTerminate;
    private static delegate* unmanaged[Cdecl]<int, uint> eglBindAPI;
    private static delegate* unmanaged[Cdecl]<IntPtr, int*, IntPtr*, int, int*, uint> eglChooseConfig;
    private static delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr, int*, IntPtr> eglCreateContext;
    private static delegate* unmanaged[Cdecl]<IntPtr, IntPtr, uint> eglDestroyContext;
    private static delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr, IntPtr, uint> eglMakeCurrent;
    private static delegate* unmanaged[Cdecl]<IntPtr, IntPtr, int*, IntPtr> eglCreatePbufferSurface;
    private static delegate* unmanaged[Cdecl]<IntPtr, IntPtr, uint> eglDestroySurface;
    private static delegate* unmanaged[Cdecl]<int> eglGetError;

    private IntPtr _display, _context, _surface;
    private readonly string _description;
    private bool _disposed;

    public EglHeadlessContext(int major, int minor)
    {
        LoadLibrary();
        var tried = new List<string>();
        foreach (var (display, name) in Displays())
        {
            if (display == IntPtr.Zero) continue;
            int maj, min;
            // eglInitialize also reports the EGL version (unused).
            if (eglInitialize(display, &maj, &min) == 0) { tried.Add($"{name}: eglInitialize 0x{eglGetError():X}"); continue; }
            if (TryCreate(display, major, minor, out var why))
            {
                _display = display;
                var vendor = Marshal.PtrToStringAnsi((IntPtr)eglQueryString(display, EGL_VENDOR)) ?? "";
                _description = $"EGL {name}" + (vendor.Length > 0 ? $" ({vendor})" : "");
                return;
            }
            tried.Add($"{name}: {why}");
            eglTerminate(display);
        }
        throw new PlatformException($"no OpenGL {major}.{minor} core context through EGL ({(tried.Count > 0 ? string.Join("; ", tried) : "no display")})");
    }

    private static void LoadLibrary()
    {
        if (s_lib != IntPtr.Zero) return;
        // libEGL.so.1 is the runtime name (the libglvnd dispatcher on current distributions); libEGL.so is the
        // development symlink.
        if (!NativeLibrary.TryLoad("libEGL.so.1", out var lib) && !NativeLibrary.TryLoad("libEGL.so", out lib))
            throw new PlatformException("libEGL.so.1 not found (install the GPU driver's EGL library, e.g. libegl1).");
        IntPtr F(string n) => NativeLibrary.TryGetExport(lib, n, out var p) ? p : throw new PlatformException($"libEGL lacks {n}.");
        eglGetProcAddress = (delegate* unmanaged[Cdecl]<byte*, IntPtr>)F("eglGetProcAddress");
        eglQueryString = (delegate* unmanaged[Cdecl]<IntPtr, int, byte*>)F("eglQueryString");
        eglGetDisplay = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr>)F("eglGetDisplay");
        eglInitialize = (delegate* unmanaged[Cdecl]<IntPtr, int*, int*, uint>)F("eglInitialize");
        eglTerminate = (delegate* unmanaged[Cdecl]<IntPtr, uint>)F("eglTerminate");
        eglBindAPI = (delegate* unmanaged[Cdecl]<int, uint>)F("eglBindAPI");
        eglChooseConfig = (delegate* unmanaged[Cdecl]<IntPtr, int*, IntPtr*, int, int*, uint>)F("eglChooseConfig");
        eglCreateContext = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr, int*, IntPtr>)F("eglCreateContext");
        eglDestroyContext = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, uint>)F("eglDestroyContext");
        eglMakeCurrent = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr, IntPtr, uint>)F("eglMakeCurrent");
        eglCreatePbufferSurface = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, int*, IntPtr>)F("eglCreatePbufferSurface");
        eglDestroySurface = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, uint>)F("eglDestroySurface");
        eglGetError = (delegate* unmanaged[Cdecl]<int>)F("eglGetError");
        s_lib = lib;
    }

    private static IntPtr Proc(string name)
    {
        var b = GL.NullTerminated(name);
        fixed (byte* n = b) return eglGetProcAddress(n);
    }

    private static bool HasExtension(IntPtr display, string name)
    {
        var p = eglQueryString(display, EGL_EXTENSIONS);
        var s = p == null ? "" : Marshal.PtrToStringAnsi((IntPtr)p) ?? "";
        return (" " + s + " ").Contains(" " + name + " ", StringComparison.Ordinal);
    }

    /// <summary>Candidate displays in order of preference (client extensions decide which platforms exist).</summary>
    private static List<(IntPtr Display, string Name)> Displays()
    {
        var list = new List<(IntPtr, string)>();
        // An EGL_EXT_platform_base function: picks a display by platform instead of by native display handle.
        var getPlatformDisplay = (delegate* unmanaged[Cdecl]<int, IntPtr, int*, IntPtr>)Proc("eglGetPlatformDisplayEXT");
        // Client extensions are queried on EGL_NO_DISPLAY (0), before any display exists.
        if (getPlatformDisplay != null && HasExtension(IntPtr.Zero, "EGL_MESA_platform_surfaceless"))
            list.Add((getPlatformDisplay(EGL_PLATFORM_SURFACELESS_MESA, IntPtr.Zero, null), "surfaceless"));
        var queryDevices = (delegate* unmanaged[Cdecl]<int, IntPtr*, int*, uint>)Proc("eglQueryDevicesEXT");
        if (getPlatformDisplay != null && queryDevices != null && HasExtension(IntPtr.Zero, "EGL_EXT_platform_device"))
        {
            // Up to 8 GPUs; each becomes a candidate display.
            var devices = stackalloc IntPtr[8];
            int n = 0;
            if (queryDevices(8, devices, &n) != 0)
                for (int i = 0; i < n; i++) list.Add((getPlatformDisplay(EGL_PLATFORM_DEVICE_EXT, devices[i], null), $"device {i}"));
        }
        // The default display usually needs X11 or Wayland, but some drivers also offer it without.
        list.Add((eglGetDisplay(IntPtr.Zero), "default display"));
        return list;
    }

    private bool TryCreate(IntPtr display, int major, int minor, out string why)
    {
        why = "";
        // EGL defaults to OpenGL ES; switch this thread to desktop OpenGL.
        if (eglBindAPI(EGL_OPENGL_API) == 0) { why = "no desktop OpenGL API"; return false; }
        bool surfaceless = HasExtension(display, "EGL_KHR_surfaceless_context");
        // Any config that can render desktop OpenGL; a pbuffer-capable one when a surface is needed (0 = no
        // requirement).
        var cfgAttribs = stackalloc int[] { EGL_RENDERABLE_TYPE, EGL_OPENGL_BIT, EGL_SURFACE_TYPE, surfaceless ? 0 : EGL_PBUFFER_BIT, EGL_NONE };
        IntPtr config;
        int count;
        if (eglChooseConfig(display, cfgAttribs, &config, 1, &count) == 0 || count < 1) { why = "no OpenGL config"; return false; }
        var ctxAttribs = stackalloc int[]
        {
            EGL_CONTEXT_MAJOR_VERSION, major, EGL_CONTEXT_MINOR_VERSION, minor,
            EGL_CONTEXT_OPENGL_PROFILE_MASK, EGL_CONTEXT_OPENGL_CORE_PROFILE_BIT, EGL_NONE,
        };
        _context = eglCreateContext(display, config, IntPtr.Zero, ctxAttribs);
        if (_context == IntPtr.Zero) { why = $"eglCreateContext 0x{eglGetError():X}"; return false; }
        if (!surfaceless)
        {
            var pb = stackalloc int[] { EGL_WIDTH, 1, EGL_HEIGHT, 1, EGL_NONE };
            _surface = eglCreatePbufferSurface(display, config, pb);
            if (_surface == IntPtr.Zero) { why = "no pbuffer surface"; eglDestroyContext(display, _context); _context = IntPtr.Zero; return false; }
        }
        // With EGL_KHR_surfaceless_context _surface stays 0 (EGL_NO_SURFACE) for both draw and read.
        if (eglMakeCurrent(display, _surface, _surface, _context) == 0)
        {
            why = $"eglMakeCurrent 0x{eglGetError():X}";
            if (_surface != IntPtr.Zero) eglDestroySurface(display, _surface);
            eglDestroyContext(display, _context);
            _context = _surface = IntPtr.Zero;
            return false;
        }
        return true;
    }

    public override string Description => _description;

    public override IntPtr GetProcAddress(string name)
    {
        var p = Proc(name);
        if (p != IntPtr.Zero) return p;
        // eglGetProcAddress may only return extension functions (before EGL 1.5); the core ones are exported by the
        // libglvnd OpenGL library or the classic libGL.
        if (s_libGL == IntPtr.Zero && !NativeLibrary.TryLoad("libOpenGL.so.0", out s_libGL)) NativeLibrary.TryLoad("libGL.so.1", out s_libGL);
        return s_libGL != IntPtr.Zero && NativeLibrary.TryGetExport(s_libGL, name, out var e) ? e : IntPtr.Zero;
    }

    public override void MakeCurrent()
    {
        if (eglMakeCurrent(_display, _surface, _surface, _context) == 0) throw new PlatformException($"eglMakeCurrent failed (0x{eglGetError():X}).");
    }

    public override void Dispose()
    {
        if (_disposed || _display == IntPtr.Zero) return;
        _disposed = true;
        eglMakeCurrent(_display, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        if (_surface != IntPtr.Zero) eglDestroySurface(_display, _surface);
        if (_context != IntPtr.Zero) eglDestroyContext(_display, _context);
        // The display is left initialised: other contexts of the process may share it (eglTerminate is per display, not per context).
        _context = _surface = IntPtr.Zero;
    }
}
