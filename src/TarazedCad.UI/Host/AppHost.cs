using TarazedCad.Core.Session;
using TarazedCad.Platform;
using TarazedCad.Platform.OpenGL;
using TarazedCad.UI.Host;

namespace TarazedCad.UI;

/// <summary>Command-line driven options for <see cref="AppHost.Run"/>.</summary>
public sealed class AppHostOptions
{
    /// <summary>
    /// Makes the session of a new tab (an empty design, set up as the first one was). Null: a plain session on the
    /// first one's kernel.
    /// </summary>
    public Func<CadSession>? NewSession { get; set; }
    /// <summary>When set, render <see cref="ScreenshotFrames"/> frames, save the window contents as PNG here and exit.</summary>
    public string? ScreenshotPath;
    /// <summary>Frames to render before the screenshot is taken (layout and first-fit need at least 2).</summary>
    public int ScreenshotFrames = 3;
    /// <summary>UI scale override (physical pixels per logical pixel); 0 uses the monitor's content scale.</summary>
    public float Scale;
    /// <summary>"light" or "dark"; empty keeps the saved preference.</summary>
    public string Theme = "";
    /// <summary>"design", "render" or "drawing"; null/empty keeps the default.</summary>
    public string? Workspace;
    /// <summary>Console lines (ops.* calls) run once the interface exists, e.g. to open a sketch for a screenshot.</summary>
    public List<string> StartupCommands = new();
    /// <summary>Description of the geometry kernel, printed at start-up.</summary>
    public string KernelDescription = "";
    /// <summary>Shown as a warning once the window is up (e.g. why a part of the program could not be loaded), if any.</summary>
    public string? KernelWarning;
    /// <summary>
    /// The window opens with nothing asked of it (no file, no script, no picture to take): show the Welcome dialog, if
    /// the preferences still want it. Off by default, so every test, script run and screenshot stays as it is.
    /// </summary>
    public bool Welcome;
    /// <summary>Log file of this session (shown in About), if any.</summary>
    public string? LogPath;
    /// <summary>
    /// Feature dialogs work their previews out apart from the window also in a screenshot run (an interactive window
    /// always does; a screenshot run otherwise does not, so that what it shoots is each preview done): for a picture
    /// of the window while a slow preview is still being worked out.
    /// </summary>
    public bool BackgroundPreviews;
}

/// <summary>
/// Opens the application window and runs the interface for a <see cref="CadSession"/> until the window is closed
/// (or, in screenshot mode, until the picture is saved).
/// </summary>
public static class AppHost
{
    /// <summary>Runs the UI. Returns the process exit code (0 on success).</summary>
    public static int Run(CadSession session, AppHostOptions options)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(options);
        try
        {
            using var host = new HostRuntime(session, options);
            return host.Run();
        }
        catch (PlatformException e)
        {
            Console.Error.WriteLine("TarazedCad cannot open a window: " + e.Message);
            return 1;
        }
        catch (GLException e)
        {
            Console.Error.WriteLine("TarazedCad needs OpenGL 3.3 or newer: " + e.Message);
            return 1;
        }
        catch (InvalidOperationException e) when (e.Message.StartsWith("No usable TrueType", StringComparison.Ordinal))
        {
            Console.Error.WriteLine(e.Message);
            return 1;
        }
    }
}
