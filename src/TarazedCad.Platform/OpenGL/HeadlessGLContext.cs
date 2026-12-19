namespace TarazedCad.Platform.OpenGL;

/// <summary>
/// An OpenGL core-profile context without a visible window, for GPU compute on a background thread (the path tracer's
/// render thread), independent of the UI's context. Windows: a hidden window with a WGL context; Linux: an EGL context
/// without a surface (Mesa's surfaceless platform or an EGL device, so it needs neither X11 nor a window). A context
/// belongs to the thread that created it: create, use and dispose it on one thread.
/// </summary>
public abstract class HeadlessGLContext : IDisposable
{
    /// <summary>
    /// Creates a context of at least OpenGL <paramref name="major"/>.<paramref name="minor"/> core and makes it current on
    /// the calling thread. Does not load <see cref="GL"/>; call <see cref="GL.LoadCompute"/> with <see cref="GetProcAddress"/>.
    /// </summary>
    /// <exception cref="PlatformException">When no such context can be created (no driver, too old a driver, no EGL, macOS).</exception>
    public static HeadlessGLContext Create(int major, int minor)
    {
        if (OperatingSystem.IsWindows()) return new Win32.Win32HeadlessContext(major, minor);
        if (OperatingSystem.IsLinux() || OperatingSystem.IsFreeBSD()) return new Egl.EglHeadlessContext(major, minor);
        throw new PlatformException("Headless OpenGL contexts are not implemented on this platform.");
    }

    /// <summary>How the context was made (e.g. "WGL hidden window", "EGL surfaceless").</summary>
    public abstract string Description { get; }

    /// <summary>Address of a GL entry point for this context (0 when unknown).</summary>
    public abstract IntPtr GetProcAddress(string name);

    /// <summary>Makes the context current on the calling thread (which must be the creating thread).</summary>
    public abstract void MakeCurrent();

    /// <summary>Handles pending window messages of the hidden window (Windows); call it regularly from the owning thread. No-op elsewhere.</summary>
    public virtual void ProcessMessages() { }

    /// <summary>Releases the context (on the creating thread).</summary>
    public abstract void Dispose();
}
