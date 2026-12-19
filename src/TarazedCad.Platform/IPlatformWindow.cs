using System.Runtime.InteropServices;
using TarazedCad.Mathematics;

namespace TarazedCad.Platform;

/// <summary>Creation parameters for <see cref="PlatformWindowFactory.Create"/>.</summary>
public sealed record WindowOptions
{
    /// <summary>Initial window title.</summary>
    public string Title { get; init; } = "TarazedCad";
    /// <summary>Initial client width in logical pixels (scaled by the monitor's content scale).</summary>
    public int Width { get; init; } = 1280;
    /// <summary>Initial client height in logical pixels.</summary>
    public int Height { get; init; } = 800;
    /// <summary>Show the window on creation. False gives a hidden window usable for headless/offscreen rendering.</summary>
    public bool Visible { get; init; } = true;
    /// <summary>Start maximized.</summary>
    public bool Maximized { get; init; }
    /// <summary>Synchronise buffer swaps to the display refresh.</summary>
    public bool VSync { get; init; } = true;
    /// <summary>Requested MSAA samples for the default framebuffer. Falls back to 0 when unsupported.</summary>
    public int Samples { get; init; } = 4;
    /// <summary>Requested OpenGL major version (core profile).</summary>
    public int GLMajor { get; init; } = 3;
    /// <summary>Requested OpenGL minor version (core profile).</summary>
    public int GLMinor { get; init; } = 3;
    /// <summary>Allow the user to resize the window.</summary>
    public bool Resizable { get; init; } = true;
    /// <summary>Request a debug context (enables KHR_debug output where available).</summary>
    public bool DebugContext { get; init; }
    /// <summary>
    /// Window icon images (several sizes; the system picks). Used by the GLFW backend; the Win32 backend shows the
    /// icon resource of the executable (its Explorer icon) instead.
    /// </summary>
    public IReadOnlyList<WindowIcon>? Icon { get; init; }
}

/// <summary>A square-ish window icon image: straight-alpha RGBA8, top row first.</summary>
public sealed record WindowIcon(int Width, int Height, byte[] Rgba);

/// <summary>
/// A native top-level window with an OpenGL core-profile context (Blender's GHOST equivalent).
/// All members must be called from the thread that created the window, except <see cref="PostEmptyEvent"/>.
/// </summary>
public interface IPlatformWindow : IDisposable
{
    /// <summary>Name of the backend implementation ("Win32" or "GLFW").</summary>
    string BackendName { get; }
    /// <summary>Client-area width in logical pixels.</summary>
    int Width { get; }
    /// <summary>Client-area height in logical pixels.</summary>
    int Height { get; }
    /// <summary>Default framebuffer width in physical pixels.</summary>
    int FramebufferWidth { get; }
    /// <summary>Default framebuffer height in physical pixels.</summary>
    int FramebufferHeight { get; }
    /// <summary>Physical pixels per logical pixel (1.0 at 96 DPI, 1.5 at 144 DPI, 2.0 on Retina).</summary>
    float ContentScale { get; }
    /// <summary>Window title.</summary>
    string Title { get; set; }
    /// <summary>Set when the user requests closing the window; the application may clear it to veto.</summary>
    bool ShouldClose { get; set; }
    /// <summary>Whether the window is shown.</summary>
    bool Visible { get; set; }
    /// <summary>True while the window has keyboard focus.</summary>
    bool IsFocused { get; }
    /// <summary>True while the window is maximized.</summary>
    bool IsMaximized { get; }
    /// <summary>Last known cursor position in logical pixels (origin top-left of the client area).</summary>
    Vec2d MousePosition { get; }
    /// <summary>Currently held modifier keys.</summary>
    KeyModifiers Modifiers { get; }
    /// <summary>Seconds since the backend was initialised (monotonic, high resolution).</summary>
    double Time { get; }
    /// <summary>The OpenGL version actually obtained, e.g. (4, 5).</summary>
    (int Major, int Minor) GLVersion { get; }
    /// <summary>MSAA sample count actually obtained for the default framebuffer.</summary>
    int Samples { get; }

    /// <summary>True while the key is held down.</summary>
    bool IsKeyDown(Key key);
    /// <summary>True while the mouse button is held down.</summary>
    bool IsMouseDown(MouseButton button);

    /// <summary>Processes pending OS events without blocking; resulting events are queued for <see cref="DrainEvents"/>.</summary>
    void PollEvents();
    /// <summary>Blocks until at least one OS event arrives or the timeout elapses (negative = wait indefinitely), then processes events.</summary>
    void WaitEvents(double timeoutSeconds);
    /// <summary>Wakes a thread blocked in <see cref="WaitEvents"/>. Safe to call from any thread.</summary>
    void PostEmptyEvent();
    /// <summary>Returns and clears the queued input events, in arrival order.</summary>
    IReadOnlyList<InputEvent> DrainEvents();

    /// <summary>Presents the back buffer.</summary>
    void SwapBuffers();
    /// <summary>Makes this window's GL context current on the calling thread.</summary>
    void MakeCurrent();
    /// <summary>Resolves an OpenGL entry point (core or extension) for the current context; IntPtr.Zero when absent.</summary>
    IntPtr GetProcAddress(string name);
    /// <summary>Enables or disables vertical synchronisation of <see cref="SwapBuffers"/>.</summary>
    void SetVSync(bool enabled);
    /// <summary>Sets the cursor shape shown over the client area.</summary>
    void SetCursor(CursorShape shape);
    /// <summary>
    /// Turns the endless mouse on or off, for drags that must not stop at the edge of the screen (turning the view,
    /// dragging a number up or down). While it is on the cursor is hidden and held in place:
    /// <see cref="MousePosition"/> stays where it was and mouse-move events carry only how far the mouse travelled
    /// (<c>DeltaX</c>, <c>DeltaY</c>). Turning it off shows the cursor again where it was hidden. It turns on only
    /// while a mouse button is held in a focused window, and turns itself off when the buttons are let go or the
    /// window loses the focus.
    /// </summary>
    void SetEndlessMouse(bool on);
    /// <summary>Returns the clipboard as text, or null when it holds no text.</summary>
    string? GetClipboard();
    /// <summary>Places text on the clipboard.</summary>
    void SetClipboard(string text);
    /// <summary>Maximizes the window.</summary>
    void Maximize();
    /// <summary>Restores the window from the maximized/minimized state.</summary>
    void Restore();

    /// <summary>
    /// Raised when the contents must be redrawn while the OS blocks the caller's loop inside an event call
    /// (Win32/macOS live resize, expose). Handlers should render a frame and call <see cref="SwapBuffers"/>.
    /// Raised on the window thread from within <see cref="PollEvents"/>/<see cref="WaitEvents"/>.
    /// </summary>
    event Action? RefreshRequested;
}

/// <summary>Chooses and creates the platform window backend.</summary>
public static class PlatformWindowFactory
{
    /// <summary>
    /// Environment variable that forces a backend: "glfw" or "win32". By default Windows uses the native Win32
    /// backend (no extra DLLs needed) and every other OS uses GLFW.
    /// </summary>
    public const string BackendEnvironmentVariable = "TARAZEDCAD_WINDOW_BACKEND";

    /// <summary>Creates a window and its GL context, makes the context current and loads <see cref="OpenGL.GL"/>.</summary>
    /// <exception cref="PlatformException">When no backend can create a window/context.</exception>
    public static IPlatformWindow Create(WindowOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var forced = Environment.GetEnvironmentVariable(BackendEnvironmentVariable)?.Trim().ToLowerInvariant();
        IPlatformWindow window;
        if (forced == "glfw") window = new Glfw.GlfwWindow(options);
        else if (forced == "win32" || OperatingSystem.IsWindows())
        {
            if (!OperatingSystem.IsWindows()) throw new PlatformException("The Win32 backend is only available on Windows.");
            try { window = new Win32.Win32Window(options); }
            catch (PlatformException) when (forced != "win32" && Glfw.GlfwNative.IsAvailable())
            {
                // Native WGL context creation failed (e.g. a remote desktop session with only GDI generic GL):
                // fall back to GLFW if glfw3.dll happens to be present next to the app.
                window = new Glfw.GlfwWindow(options);
            }
        }
        else window = new Glfw.GlfwWindow(options);

        try
        {
            window.MakeCurrent();
            OpenGL.GL.Load(window.GetProcAddress);
        }
        catch
        {
            window.Dispose();
            throw;
        }
        return window;
    }

    /// <summary>A short description of the current OS/architecture for logs.</summary>
    public static string Describe() => $"{RuntimeInformation.OSDescription} ({RuntimeInformation.OSArchitecture})";
}

/// <summary>Raised when the windowing system or GL context cannot be initialised.</summary>
public sealed class PlatformException : Exception
{
    /// <summary>Creates the exception.</summary>
    public PlatformException(string message) : base(message) { }
    /// <summary>Creates the exception with an inner cause.</summary>
    public PlatformException(string message, Exception inner) : base(message, inner) { }
}
