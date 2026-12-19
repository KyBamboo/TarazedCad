using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace TarazedCad.Platform.Glfw;

/// <summary>
/// Minimal GLFW 3.3 binding resolved at runtime from libglfw.so.3 / libglfw.3.dylib / glfw3.dll through
/// <see cref="NativeLibrary"/>. All GLFW functions use the C (cdecl) calling convention on every platform.
/// Set the TARAZEDCAD_GLFW_PATH environment variable to load a specific library file.
/// </summary>
internal static unsafe class GlfwNative
{
    // Values from glfw3.h: booleans, key/button actions (REPEAT = key held down) and modifier-key bits.
    public const int TRUE = 1, FALSE = 0;
    public const int RELEASE = 0, PRESS = 1, REPEAT = 2;
    public const int MOD_SHIFT = 0x1, MOD_CONTROL = 0x2, MOD_ALT = 0x4, MOD_SUPER = 0x8;

    // Window, framebuffer and context hints for glfwWindowHint / glfwGetWindowAttrib (0x0002xxxx), input modes and
    // cursor shapes (0x0003xxxx) and macOS init hints (0x0005xxxx).
    public const int FOCUSED = 0x00020001, RESIZABLE = 0x00020003, VISIBLE = 0x00020004, MAXIMIZED = 0x00020008, FOCUS_ON_SHOW = 0x0002000C;
    public const int DEPTH_BITS = 0x00021005, STENCIL_BITS = 0x00021006, SAMPLES = 0x0002100D, DOUBLEBUFFER = 0x00021010;
    public const int CLIENT_API = 0x00022001, CONTEXT_VERSION_MAJOR = 0x00022002, CONTEXT_VERSION_MINOR = 0x00022003;
    public const int OPENGL_FORWARD_COMPAT = 0x00022006, OPENGL_DEBUG_CONTEXT = 0x00022007, OPENGL_PROFILE = 0x00022008;
    // SCALE_TO_MONITOR sizes the window by the monitor's content scale (Windows, X11); COCOA_RETINA_FRAMEBUFFER gives
    // a full-resolution framebuffer on Retina screens; the X11 names set the window's WM_CLASS.
    public const int SCALE_TO_MONITOR = 0x0002200C, COCOA_RETINA_FRAMEBUFFER = 0x00023001, X11_CLASS_NAME = 0x00024001, X11_INSTANCE_NAME = 0x00024002;
    public const int OPENGL_API = 0x00030001, OPENGL_CORE_PROFILE = 0x00032001;
    public const int CURSOR = 0x00033001, CURSOR_NORMAL = 0x00034001, CURSOR_HIDDEN = 0x00034002, CURSOR_DISABLED = 0x00034003;
    public const int ARROW_CURSOR = 0x00036001, IBEAM_CURSOR = 0x00036002, CROSSHAIR_CURSOR = 0x00036003, HAND_CURSOR = 0x00036004;
    public const int HRESIZE_CURSOR = 0x00036005, VRESIZE_CURSOR = 0x00036006;
    // macOS: do not change the working directory to the app bundle's Resources folder; create the default menu bar.
    public const int COCOA_CHDIR_RESOURCES = 0x00051001, COCOA_MENUBAR = 0x00051002;

    private static IntPtr s_lib;
    private static bool s_tried;
    private static string? s_loadError;

    // Entry points filled in by Bind(). Cdecl function pointers, so calls need no marshalling stubs.
    public static delegate* unmanaged[Cdecl]<int> glfwInit;
    public static delegate* unmanaged[Cdecl]<void> glfwTerminate;
    public static delegate* unmanaged[Cdecl]<int, int, void> glfwInitHint;
    public static delegate* unmanaged[Cdecl]<int*, int*, int*, void> glfwGetVersion;
    public static delegate* unmanaged[Cdecl]<byte**, int> glfwGetError;
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr> glfwSetErrorCallback;
    public static delegate* unmanaged[Cdecl]<void> glfwDefaultWindowHints;
    public static delegate* unmanaged[Cdecl]<int, int, void> glfwWindowHint;
    public static delegate* unmanaged[Cdecl]<int, byte*, void> glfwWindowHintString;
    public static delegate* unmanaged[Cdecl]<int, int, byte*, IntPtr, IntPtr, IntPtr> glfwCreateWindow;
    public static delegate* unmanaged[Cdecl]<IntPtr, void> glfwDestroyWindow;
    public static delegate* unmanaged[Cdecl]<IntPtr, int> glfwWindowShouldClose;
    public static delegate* unmanaged[Cdecl]<IntPtr, int, void> glfwSetWindowShouldClose;
    public static delegate* unmanaged[Cdecl]<IntPtr, byte*, void> glfwSetWindowTitle;
    /// <summary>GLFW 3.2+; null when the library lacks it.</summary>
    public static delegate* unmanaged[Cdecl]<IntPtr, int, GlfwImage*, void> glfwSetWindowIcon;
    public static delegate* unmanaged[Cdecl]<IntPtr, int*, int*, void> glfwGetWindowSize;
    public static delegate* unmanaged[Cdecl]<IntPtr> glfwGetPrimaryMonitor;
    public static delegate* unmanaged[Cdecl]<IntPtr, int*, int*, int*, int*, void> glfwGetMonitorWorkarea;
    public static delegate* unmanaged[Cdecl]<IntPtr, int, int, void> glfwSetWindowPos;
    public static delegate* unmanaged[Cdecl]<IntPtr, int*, int*, int*, int*, void> glfwGetWindowFrameSize;
    public static delegate* unmanaged[Cdecl]<IntPtr, int*, int*, void> glfwGetFramebufferSize;
    public static delegate* unmanaged[Cdecl]<IntPtr, float*, float*, void> glfwGetWindowContentScale;
    public static delegate* unmanaged[Cdecl]<IntPtr, void> glfwShowWindow;
    public static delegate* unmanaged[Cdecl]<IntPtr, void> glfwHideWindow;
    public static delegate* unmanaged[Cdecl]<IntPtr, void> glfwMaximizeWindow;
    public static delegate* unmanaged[Cdecl]<IntPtr, void> glfwRestoreWindow;
    public static delegate* unmanaged[Cdecl]<IntPtr, int, int> glfwGetWindowAttrib;
    public static delegate* unmanaged[Cdecl]<void> glfwPollEvents;
    public static delegate* unmanaged[Cdecl]<void> glfwWaitEvents;
    public static delegate* unmanaged[Cdecl]<double, void> glfwWaitEventsTimeout;
    public static delegate* unmanaged[Cdecl]<void> glfwPostEmptyEvent;
    public static delegate* unmanaged[Cdecl]<IntPtr, void> glfwMakeContextCurrent;
    public static delegate* unmanaged[Cdecl]<IntPtr, void> glfwSwapBuffers;
    public static delegate* unmanaged[Cdecl]<int, void> glfwSwapInterval;
    public static delegate* unmanaged[Cdecl]<byte*, IntPtr> glfwGetProcAddress;
    public static delegate* unmanaged[Cdecl]<IntPtr, double*, double*, void> glfwGetCursorPos;
    public static delegate* unmanaged[Cdecl]<IntPtr, int, int> glfwGetKey;
    public static delegate* unmanaged[Cdecl]<IntPtr, int, int> glfwGetMouseButton;
    public static delegate* unmanaged[Cdecl]<int, IntPtr> glfwCreateStandardCursor;
    public static delegate* unmanaged[Cdecl]<IntPtr, void> glfwDestroyCursor;
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr, void> glfwSetCursor;
    public static delegate* unmanaged[Cdecl]<IntPtr, int, int, void> glfwSetInputMode;
    public static delegate* unmanaged[Cdecl]<IntPtr, byte*> glfwGetClipboardString;
    public static delegate* unmanaged[Cdecl]<IntPtr, byte*, void> glfwSetClipboardString;
    public static delegate* unmanaged[Cdecl]<double> glfwGetTime;
    // The user pointer stored with a GLFW window lets the static callbacks find the managed window object.
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr, void> glfwSetWindowUserPointer;
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr> glfwGetWindowUserPointer;
    // Callback setters: each takes a native function pointer (0 removes the callback) and returns the previous one.
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr> glfwSetKeyCallback;
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr> glfwSetCharCallback;
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr> glfwSetMouseButtonCallback;
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr> glfwSetCursorPosCallback;
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr> glfwSetScrollCallback;
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr> glfwSetWindowSizeCallback;
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr> glfwSetFramebufferSizeCallback;
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr> glfwSetWindowContentScaleCallback;
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr> glfwSetDropCallback;
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr> glfwSetWindowCloseCallback;
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr> glfwSetWindowFocusCallback;
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr> glfwSetWindowRefreshCallback;
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr> glfwSetCursorEnterCallback;

    /// <summary>True when a GLFW 3.3+ shared library can be loaded.</summary>
    public static bool IsAvailable()
    {
        try { EnsureLoaded(); return true; }
        catch (PlatformException) { return false; }
    }

    /// <summary>Loads the library and resolves all entry points.</summary>
    /// <exception cref="PlatformException">When GLFW cannot be found or is older than 3.3.</exception>
    public static void EnsureLoaded()
    {
        if (s_lib != IntPtr.Zero) return;
        if (s_tried) throw new PlatformException(s_loadError ?? "GLFW unavailable.");
        s_tried = true;
        var tried = new List<string>();
        foreach (var candidate in Candidates())
        {
            tried.Add(candidate);
            // First next to the application and in the system's safe directories, then wherever the OS loader looks
            // by default.
            if (NativeLibrary.TryLoad(candidate, typeof(GlfwNative).Assembly, DllImportSearchPath.SafeDirectories | DllImportSearchPath.AssemblyDirectory, out var h)
                || NativeLibrary.TryLoad(candidate, out h))
            {
                s_lib = h;
                break;
            }
        }
        if (s_lib == IntPtr.Zero)
        {
            s_loadError = "Could not load the GLFW 3.3 shared library (tried: " + string.Join(", ", tried) +
                          "). Install GLFW (e.g. 'apt install libglfw3' or 'brew install glfw') or set TARAZEDCAD_GLFW_PATH.";
            throw new PlatformException(s_loadError);
        }
        try
        {
            Bind();
        }
        catch (EntryPointNotFoundException e)
        {
            // A missing function means a GLFW older than 3.3; unload it rather than run with half the entry points.
            NativeLibrary.Free(s_lib);
            s_lib = IntPtr.Zero;
            s_loadError = "The GLFW library found is too old (3.3 or newer required): " + e.Message;
            throw new PlatformException(s_loadError, e);
        }
    }

    private static IEnumerable<string> Candidates()
    {
        var env = Environment.GetEnvironmentVariable("TARAZEDCAD_GLFW_PATH");
        if (!string.IsNullOrWhiteSpace(env)) yield return env;
        var baseDir = AppContext.BaseDirectory;
        if (OperatingSystem.IsWindows())
        {
            yield return Path.Combine(baseDir, "glfw3.dll");
            yield return "glfw3.dll";
            yield return "glfw.dll";
        }
        else if (OperatingSystem.IsMacOS())
        {
            yield return Path.Combine(baseDir, "libglfw.3.dylib");
            yield return "libglfw.3.dylib";
            yield return "libglfw.dylib";
            yield return "/opt/homebrew/lib/libglfw.3.dylib";
            yield return "/usr/local/lib/libglfw.3.dylib";
            yield return "/opt/local/lib/libglfw.3.dylib";
        }
        else
        {
            yield return Path.Combine(baseDir, "libglfw.so.3");
            yield return "libglfw.so.3";
            yield return "libglfw.so";
            yield return "/usr/lib/x86_64-linux-gnu/libglfw.so.3";
            yield return "/usr/lib/aarch64-linux-gnu/libglfw.so.3";
            yield return "/usr/lib64/libglfw.so.3";
            yield return "/usr/local/lib/libglfw.so.3";
        }
    }

    // Address of an exported function; throws EntryPointNotFoundException when the library lacks it.
    private static IntPtr E(string name) => NativeLibrary.GetExport(s_lib, name);

    private static void Bind()
    {
        glfwInit = (delegate* unmanaged[Cdecl]<int>)E(nameof(glfwInit));
        glfwTerminate = (delegate* unmanaged[Cdecl]<void>)E(nameof(glfwTerminate));
        glfwInitHint = (delegate* unmanaged[Cdecl]<int, int, void>)E(nameof(glfwInitHint));
        glfwGetVersion = (delegate* unmanaged[Cdecl]<int*, int*, int*, void>)E(nameof(glfwGetVersion));
        glfwGetError = (delegate* unmanaged[Cdecl]<byte**, int>)E(nameof(glfwGetError));
        glfwSetErrorCallback = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr>)E(nameof(glfwSetErrorCallback));
        glfwDefaultWindowHints = (delegate* unmanaged[Cdecl]<void>)E(nameof(glfwDefaultWindowHints));
        glfwWindowHint = (delegate* unmanaged[Cdecl]<int, int, void>)E(nameof(glfwWindowHint));
        glfwWindowHintString = (delegate* unmanaged[Cdecl]<int, byte*, void>)E(nameof(glfwWindowHintString));
        glfwCreateWindow = (delegate* unmanaged[Cdecl]<int, int, byte*, IntPtr, IntPtr, IntPtr>)E(nameof(glfwCreateWindow));
        glfwDestroyWindow = (delegate* unmanaged[Cdecl]<IntPtr, void>)E(nameof(glfwDestroyWindow));
        glfwWindowShouldClose = (delegate* unmanaged[Cdecl]<IntPtr, int>)E(nameof(glfwWindowShouldClose));
        glfwSetWindowShouldClose = (delegate* unmanaged[Cdecl]<IntPtr, int, void>)E(nameof(glfwSetWindowShouldClose));
        glfwSetWindowTitle = (delegate* unmanaged[Cdecl]<IntPtr, byte*, void>)E(nameof(glfwSetWindowTitle));
        glfwSetWindowIcon = NativeLibrary.TryGetExport(s_lib, nameof(glfwSetWindowIcon), out var setIcon)
            ? (delegate* unmanaged[Cdecl]<IntPtr, int, GlfwImage*, void>)setIcon : null;
        glfwGetWindowSize = (delegate* unmanaged[Cdecl]<IntPtr, int*, int*, void>)E(nameof(glfwGetWindowSize));
        // Window placement (GLFW 3.3); missing entry points just leave the window where the system puts it.
        glfwGetPrimaryMonitor = NativeLibrary.TryGetExport(s_lib, nameof(glfwGetPrimaryMonitor), out var pm) ? (delegate* unmanaged[Cdecl]<IntPtr>)pm : null;
        glfwGetMonitorWorkarea = NativeLibrary.TryGetExport(s_lib, nameof(glfwGetMonitorWorkarea), out var wa) ? (delegate* unmanaged[Cdecl]<IntPtr, int*, int*, int*, int*, void>)wa : null;
        glfwSetWindowPos = NativeLibrary.TryGetExport(s_lib, nameof(glfwSetWindowPos), out var sp) ? (delegate* unmanaged[Cdecl]<IntPtr, int, int, void>)sp : null;
        glfwGetWindowFrameSize = NativeLibrary.TryGetExport(s_lib, nameof(glfwGetWindowFrameSize), out var fs) ? (delegate* unmanaged[Cdecl]<IntPtr, int*, int*, int*, int*, void>)fs : null;
        glfwGetFramebufferSize = (delegate* unmanaged[Cdecl]<IntPtr, int*, int*, void>)E(nameof(glfwGetFramebufferSize));
        glfwGetWindowContentScale = (delegate* unmanaged[Cdecl]<IntPtr, float*, float*, void>)E(nameof(glfwGetWindowContentScale));
        glfwShowWindow = (delegate* unmanaged[Cdecl]<IntPtr, void>)E(nameof(glfwShowWindow));
        glfwHideWindow = (delegate* unmanaged[Cdecl]<IntPtr, void>)E(nameof(glfwHideWindow));
        glfwMaximizeWindow = (delegate* unmanaged[Cdecl]<IntPtr, void>)E(nameof(glfwMaximizeWindow));
        glfwRestoreWindow = (delegate* unmanaged[Cdecl]<IntPtr, void>)E(nameof(glfwRestoreWindow));
        glfwGetWindowAttrib = (delegate* unmanaged[Cdecl]<IntPtr, int, int>)E(nameof(glfwGetWindowAttrib));
        glfwPollEvents = (delegate* unmanaged[Cdecl]<void>)E(nameof(glfwPollEvents));
        glfwWaitEvents = (delegate* unmanaged[Cdecl]<void>)E(nameof(glfwWaitEvents));
        glfwWaitEventsTimeout = (delegate* unmanaged[Cdecl]<double, void>)E(nameof(glfwWaitEventsTimeout));
        glfwPostEmptyEvent = (delegate* unmanaged[Cdecl]<void>)E(nameof(glfwPostEmptyEvent));
        glfwMakeContextCurrent = (delegate* unmanaged[Cdecl]<IntPtr, void>)E(nameof(glfwMakeContextCurrent));
        glfwSwapBuffers = (delegate* unmanaged[Cdecl]<IntPtr, void>)E(nameof(glfwSwapBuffers));
        glfwSwapInterval = (delegate* unmanaged[Cdecl]<int, void>)E(nameof(glfwSwapInterval));
        glfwGetProcAddress = (delegate* unmanaged[Cdecl]<byte*, IntPtr>)E(nameof(glfwGetProcAddress));
        glfwGetCursorPos = (delegate* unmanaged[Cdecl]<IntPtr, double*, double*, void>)E(nameof(glfwGetCursorPos));
        glfwGetKey = (delegate* unmanaged[Cdecl]<IntPtr, int, int>)E(nameof(glfwGetKey));
        glfwGetMouseButton = (delegate* unmanaged[Cdecl]<IntPtr, int, int>)E(nameof(glfwGetMouseButton));
        glfwCreateStandardCursor = (delegate* unmanaged[Cdecl]<int, IntPtr>)E(nameof(glfwCreateStandardCursor));
        glfwDestroyCursor = (delegate* unmanaged[Cdecl]<IntPtr, void>)E(nameof(glfwDestroyCursor));
        glfwSetCursor = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, void>)E(nameof(glfwSetCursor));
        glfwSetInputMode = (delegate* unmanaged[Cdecl]<IntPtr, int, int, void>)E(nameof(glfwSetInputMode));
        glfwGetClipboardString = (delegate* unmanaged[Cdecl]<IntPtr, byte*>)E(nameof(glfwGetClipboardString));
        glfwSetClipboardString = (delegate* unmanaged[Cdecl]<IntPtr, byte*, void>)E(nameof(glfwSetClipboardString));
        glfwGetTime = (delegate* unmanaged[Cdecl]<double>)E(nameof(glfwGetTime));
        glfwSetWindowUserPointer = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, void>)E(nameof(glfwSetWindowUserPointer));
        glfwGetWindowUserPointer = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr>)E(nameof(glfwGetWindowUserPointer));
        glfwSetKeyCallback = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr>)E(nameof(glfwSetKeyCallback));
        glfwSetCharCallback = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr>)E(nameof(glfwSetCharCallback));
        glfwSetMouseButtonCallback = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr>)E(nameof(glfwSetMouseButtonCallback));
        glfwSetCursorPosCallback = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr>)E(nameof(glfwSetCursorPosCallback));
        glfwSetScrollCallback = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr>)E(nameof(glfwSetScrollCallback));
        glfwSetWindowSizeCallback = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr>)E(nameof(glfwSetWindowSizeCallback));
        glfwSetFramebufferSizeCallback = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr>)E(nameof(glfwSetFramebufferSizeCallback));
        glfwSetWindowContentScaleCallback = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr>)E(nameof(glfwSetWindowContentScaleCallback));
        glfwSetDropCallback = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr>)E(nameof(glfwSetDropCallback));
        glfwSetWindowCloseCallback = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr>)E(nameof(glfwSetWindowCloseCallback));
        glfwSetWindowFocusCallback = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr>)E(nameof(glfwSetWindowFocusCallback));
        glfwSetWindowRefreshCallback = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr>)E(nameof(glfwSetWindowRefreshCallback));
        glfwSetCursorEnterCallback = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr>)E(nameof(glfwSetCursorEnterCallback));
    }

    /// <summary>Returns and clears the last GLFW error description ("" when none).</summary>
    public static string LastError()
    {
        byte* desc = null;
        // The description string belongs to GLFW and stays valid only until the next error, so it is copied at once.
        var code = glfwGetError(&desc);
        if (code == 0) return string.Empty;
        return $"0x{code:X}: " + (desc != null ? Marshal.PtrToStringUTF8((IntPtr)desc) : "");
    }

    /// <summary>Marshals a managed string to a pinned UTF-8 buffer (null-terminated).</summary>
    public static byte[] Utf8(string s) => OpenGL.GL.NullTerminated(s);
}

/// <summary>GLFWimage: width, height, RGBA8 pixels (top row first).</summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct GlfwImage
{
    public int Width;
    public int Height;
    public byte* Pixels;
}
